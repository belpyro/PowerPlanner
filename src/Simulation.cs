using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerPlanner
{
    internal enum Schedule { Off, Always, Light, Shadow, Interval, LightWindow, ShadowWindow }
    internal enum Kind { Avionics, Antenna, Experiment, Solar, System, Generator, Manual }

    internal sealed class Load
    {
        internal string Id, Name, Note;
        internal Kind Kind;
        internal double? Idle, Active;
        internal Schedule Mode;
        internal double Start, Length = 1200;

        internal Load Copy() => (Load)MemberwiseClone();

        internal bool IsActive(double time, bool light, double phaseStart)
        {
            switch (Mode)
            {
                case Schedule.Always: return true;
                case Schedule.Light: return light;
                case Schedule.Shadow: return !light;
                case Schedule.Interval: return time >= Start && time < Start + Length;
                case Schedule.LightWindow: return light && time < phaseStart + Length;
                case Schedule.ShadowWindow: return !light && time < phaseStart + Length;
                default: return false;
            }
        }
    }

    internal sealed class Phase
    {
        internal double Start, End, Flux;
        internal bool Light;
    }

    internal sealed class Segment
    {
        internal double Start, End, Consumption, Solar, Other;
        internal bool Light, Transmitting;
        internal double Net => Solar + Other - Consumption;
    }

    internal sealed class Sample
    {
        internal double Time, Charge;
        internal Sample(double time, double charge) { Time = time; Charge = charge; }
    }

    internal sealed class Result
    {
        internal readonly List<Sample> Samples = new List<Sample>();
        internal double Minimum, EndCharge, PeakLoad, PeakSolar, Balance, Dawn = double.NaN;
        internal double? Loss, FullAfterDawn, ExtraCapacity, ExtraSolar, DarkRuntime, ShadowCapacity, MinimumShadowStorage, MinimumCycleStorage;
        internal bool RepeatingLoss, Incomplete;
    }

    internal static class Simulation
    {
        private const double Epsilon = 1e-8;

        internal static List<Segment> Build(List<Phase> phases, List<Load> loads, double orientation, out bool incomplete)
        {
            incomplete = false;
            var segments = new List<Segment>();
            var phaseStart = phases[0].Start;
            var previousLight = phases[0].Light;
            foreach (var phase in phases)
            {
                if (previousLight != phase.Light) phaseStart = phase.Start;
                previousLight = phase.Light;
                var cuts = new SortedSet<double> { phase.Start, phase.End };
                foreach (var load in loads)
                {
                    if (load.Mode == Schedule.Interval)
                    {
                        AddCut(cuts, phase, load.Start);
                        AddCut(cuts, phase, load.Start + load.Length);
                    }
                    if ((load.Mode == Schedule.LightWindow && phase.Light) ||
                        (load.Mode == Schedule.ShadowWindow && !phase.Light))
                        AddCut(cuts, phase, phaseStart + load.Length);
                }
                var times = cuts.ToArray();
                for (var i = 1; i < times.Length; ++i)
                {
                    var segment = new Segment { Start = times[i - 1], End = times[i], Light = phase.Light };
                    var midpoint = (segment.Start + segment.End) / 2;
                    foreach (var load in loads)
                    {
                        if (load.Kind == Kind.Solar && !phase.Light) continue;
                        var active = load.IsActive(midpoint, phase.Light, phaseStart);
                        var rate = active ? load.Active : load.Idle;
                        if (!rate.HasValue) { incomplete = true; continue; }
                        switch (load.Kind)
                        {
                            case Kind.Solar: segment.Solar += rate.Value * phase.Flux * orientation; break;
                            case Kind.Generator: segment.Other += rate.Value; break;
                            default: segment.Consumption += rate.Value; break;
                        }
                        if (load.Kind == Kind.Antenna && active && rate.Value > 0) segment.Transmitting = true;
                    }
                    segments.Add(segment);
                }
            }
            return segments;
        }

        private static void AddCut(SortedSet<double> cuts, Phase phase, double time)
        {
            if (time > phase.Start && time < phase.End) cuts.Add(time);
        }

        internal static Result Run(List<Segment> segments, double capacity, double initialFraction, int orbits)
        {
            var result = new Result();
            var period = segments[segments.Count - 1].End;
            var charge = capacity * initialFraction;
            result.Minimum = charge;
            result.Samples.Add(new Sample(0, charge));
            result.PeakLoad = segments.Max(s => s.Consumption);
            result.PeakSolar = segments.Max(s => s.Solar);
            result.Balance = segments.Sum(s => s.Net * (s.End - s.Start) / 3600);
            var dark = segments.Where(s => !s.Light).Select(s => s.Consumption - s.Other).DefaultIfEmpty().Max();
            if (dark > Epsilon) result.DarkRuntime = capacity * 3600 / dark;
            var shadowDrawdown = 0d;
            var shadowMaximum = 0d;
            var hasShadow = segments.Any(s => !s.Light);
            var hasLight = segments.Any(s => s.Light);
            for (var cycle = 0; cycle < (hasLight ? 2 : 1); ++cycle)
            foreach (var s in segments)
            {
                shadowDrawdown = s.Light ? 0 : Math.Max(0, shadowDrawdown - s.Net * (s.End - s.Start) / 3600);
                shadowMaximum = Math.Max(shadowMaximum, shadowDrawdown);
            }
            if (hasShadow)
            {
                result.MinimumShadowStorage = shadowMaximum;
                result.ShadowCapacity = Math.Max(0, shadowMaximum - capacity);
            }
            var sunlight = segments.Where(s => s.Light).Sum(s => s.End - s.Start);
            if (sunlight > 0) result.ExtraSolar = Math.Max(0, -result.Balance * 3600 / sunlight);
            var drawdown = CyclicDrawdown(segments, result.ExtraSolar ?? 0);
            if (result.Balance >= -Epsilon || result.ExtraSolar.HasValue)
            {
                result.MinimumCycleStorage = drawdown;
                result.ExtraCapacity = Math.Max(0, drawdown - capacity);
            }
            result.RepeatingLoss = result.Balance < -Epsilon || CyclicDrawdown(segments, 0) > capacity + Epsilon;

            for (var orbit = 0; orbit < orbits; ++orbit)
            {
                var dawnTime = hasShadow ? double.NaN : 0;
                var wasLight = segments[0].Light;
                var trackingRecharge = !hasShadow;
                foreach (var s in segments)
                {
                    var offset = orbit * period;
                    var change = s.Net / 3600;
                    if (orbit == 0 && s.Light && !wasLight && double.IsNaN(dawnTime))
                    {
                        dawnTime = s.Start;
                        result.Dawn = charge;
                        trackingRecharge = true;
                    }
                    if (!s.Light) trackingRecharge = false;
                    var projected = charge + change * (s.End - s.Start);
                    if (change < 0 && projected <= Epsilon)
                    {
                        var time = s.Start + charge / -change;
                        if (!result.Loss.HasValue) result.Loss = offset + Math.Min(time, s.End);
                        if (time > s.Start && time < s.End) result.Samples.Add(new Sample(offset + time, 0));
                    }
                    if (change > 0 && projected >= capacity)
                    {
                        var time = s.Start + (capacity - charge) / change;
                        if (time > s.Start && time < s.End) result.Samples.Add(new Sample(offset + time, capacity));
                    }
                    if (orbit == 0 && s.Light && trackingRecharge && !result.FullAfterDawn.HasValue)
                    {
                        if (charge >= capacity - Epsilon) result.FullAfterDawn = s.Start - dawnTime;
                        else if (change > 0 && projected >= capacity - Epsilon)
                            result.FullAfterDawn = Math.Min(s.End, s.Start + (capacity - charge) / change) - dawnTime;
                    }
                    charge = Math.Max(0, Math.Min(capacity, projected));
                    result.Minimum = Math.Min(result.Minimum, charge);
                    result.Samples.Add(new Sample(offset + s.End, charge));
                    wasLight = s.Light;
                }
                if (orbit == 0) result.EndCharge = charge;
            }
            return result;
        }

        internal static double AvionicsTargetKj(double minimumStorage, double capacity, double avionicsCapacity) =>
            RoundUpKj(Math.Max(0, minimumStorage - Math.Max(0, capacity - avionicsCapacity)));

        internal static double RoundUpKj(double wattHours) =>
            Math.Ceiling(Math.Max(0, wattHours * 3.6 - Epsilon));

        private static double CyclicDrawdown(List<Segment> segments, double extraSolar)
        {
            // Each minimum occurs at a rate change. A doubled cycle includes dips that straddle its seam.
            var drawdown = 0d;
            var peakDrawdown = 0d;
            for (var cycle = 0; cycle < 2; ++cycle)
            foreach (var segment in segments)
            {
                var net = segment.Net + (segment.Light ? extraSolar : 0);
                drawdown = Math.Max(0, drawdown - net * (segment.End - segment.Start) / 3600);
                peakDrawdown = Math.Max(peakDrawdown, drawdown);
            }
            return peakDrawdown;
        }
    }
}
