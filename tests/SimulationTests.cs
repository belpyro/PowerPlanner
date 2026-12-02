using System;
using System.Collections.Generic;
using System.Linq;
using PowerPlanner;

internal static class SimulationTests
{
    private static void Main()
    {
        var phases = new List<Phase>
        {
            new Phase { Start = 0, End = 2160 },
            new Phase { Start = 2160, End = 5580, Light = true, Flux = 1 }
        };
        var avionics = new Load { Kind = Kind.Avionics, Idle = 5, Active = 30, Mode = Schedule.Always };
        var radio = new Load { Kind = Kind.Antenna, Idle = 2, Active = 112, Length = 1200 };
        var loads = new List<Load>
        {
            avionics, radio, new Load { Kind = Kind.System, Active = 10, Mode = Schedule.Always },
            new Load { Kind = Kind.Solar, Active = 135, Mode = Schedule.Always }
        };
        var nominal = Run(phases, loads);
        Near(nominal.Dawn, 29.8);
        Near(nominal.EndCharge, 55);
        Near(nominal.FullAfterDawn.Value, 25.2 * 3600 / 93);
        Near(nominal.MinimumShadowStorage.Value, 25.2);
        Near(nominal.MinimumCycleStorage.Value, 25.2);
        Near(Simulation.RoundUpKj(nominal.MinimumShadowStorage.Value), 91);
        Near(Simulation.AvionicsTargetKj(nominal.MinimumShadowStorage.Value, 55, 40), 37);
        Near(Simulation.AvionicsTargetKj(nominal.MinimumShadowStorage.Value, 55, 20), 0);
        Near(Simulation.RoundUpKj(50d / 3.6), 50);

        radio.Mode = Schedule.ShadowWindow;
        var transmitsInShadow = Run(phases, loads);
        Near(transmitsInShadow.Loss.Value, 1200 + (55 - 152d / 3) * 3600 / 42);
        Near(transmitsInShadow.ExtraCapacity.Value, 152d / 3 + 42d * 16 / 60 - 55);
        Near(Simulation.AvionicsTargetKj(transmitsInShadow.MinimumCycleStorage.Value, 55, 40), 169);

        avionics.Mode = Schedule.Light;
        Near(Run(phases, loads).Dawn, 55 - 127d / 3 - 17d * 16 / 60);
        radio.Mode = Schedule.LightWindow;
        Near(Run(phases, loads).Dawn, 44.8);

        loads.Add(new Load { Kind = Kind.Experiment, Mode = Schedule.Always, Idle = 0, Active = 58 });
        var repeated = Run(phases, loads, 100, 1, 5);
        if (!repeated.RepeatingLoss || !repeated.Loss.HasValue || repeated.ExtraSolar.GetValueOrDefault() <= 0)
            throw new Exception("Recurring deficit should eventually cause a loss");

        if (!repeated.MinimumCycleStorage.HasValue)
            throw new Exception("A storage target is available after the modeled solar upgrade");
        var darkOnly = new List<Segment> { new Segment { Start = 0, End = 3600, Consumption = 42 } };
        var darkResult = Simulation.Run(darkOnly, 55, 1, 1);
        Near(darkResult.MinimumShadowStorage.Value, 42);
        if (darkResult.MinimumCycleStorage.HasValue)
            throw new Exception("Batteries alone cannot sustain a permanent power deficit");

        var scheduled = new Load { Kind = Kind.Experiment, Mode = Schedule.Interval, Idle = 0, Active = 60, Start = 60, Length = 60 };
        var cuts = Simulation.Build(phases, new List<Load> { scheduled }, 1, out _);
        Near(cuts.Single(s => s.Consumption == 60).End, 120);
        Near(Simulation.Run(cuts, 1, 1, 1).Loss.Value, 120);
        scheduled.Active = null;
        Simulation.Build(phases, new List<Load> { scheduled }, 1, out var missing);
        if (!missing) throw new Exception("Unknown active power must be reported");

        var branches = StageGraph.AfterStages(new[] { -1, 0, 1, 0, 3 }, new[]
        {
            new Separation(4, 0, 3), new Separation(3, 0, 1), new Separation(2, 3, 4)
        }).ToArray();
        if (!branches.Any(b => b.Stage == 4 && b.Parts.SequenceEqual(new[] { 3, 4 })) ||
            !branches.Any(b => b.Stage == 3 && b.Parts.SequenceEqual(new[] { 1, 2 })) ||
            !branches.Any(b => b.Stage == 2 && b.Parts.SequenceEqual(new[] { 4 })))
            throw new Exception("Separated payload must keep its attached parts");
        Console.WriteLine("Power Planner simulation and staging checks passed.");
    }

    private static Result Run(List<Phase> phases, List<Load> loads, double capacity = 55, double initial = 1, int orbits = 1)
    {
        var segments = Simulation.Build(phases, loads, 1, out var incomplete);
        if (incomplete) throw new Exception("Unexpected unknown load");
        return Simulation.Run(segments, capacity, initial, orbits);
    }

    private static void Near(double actual, double expected)
    {
        if (Math.Abs(actual - expected) > 1e-6)
            throw new Exception("Expected " + expected + ", got " + actual);
    }
}
