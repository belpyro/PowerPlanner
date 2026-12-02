using System;
using System.Collections.Generic;

namespace PowerPlanner
{
    internal sealed class OrbitPlan
    {
        internal List<Phase> Phases;
        internal double Period, Shadow, Epoch;
        internal bool Exact;

        internal static OrbitPlan Calculate(CelestialBody body, CelestialBody star, double peri, double apo,
            bool exact, double inclination, double node, double argument, double epoch)
        {
            var rp = body.Radius + peri * 1000;
            var ra = body.Radius + apo * 1000;
            var a = (rp + ra) / 2;
            var e = (ra - rp) / (ra + rp);
            var period = 2 * Math.PI * Math.Sqrt(a * a * a / body.gravParameter);
            if (peri < 0 || apo < peri || !Finite(period) || period <= 0 || star == null || star == body)
                throw new ArgumentException("Задайте орбиту вокруг планеты или спутника с апоцентром не ниже перицентра.");

            var elements = new Orbit(inclination, e, a, node, argument, 0, epoch, body);
            Func<double, Vector3d> orbit = t => elements.getRelativePositionAtUT(epoch + t).xzy;
            Func<double, Vector3d> starVector = t => star.getTruePositionAtUT(epoch + t) - body.getTruePositionAtUT(epoch + t);
            var home = FlightGlobals.GetHomeBody();
            var homeReference = home == null ? 0 : home.orbit.semiMajorAxis;
            if (!Finite(homeReference) || homeReference <= 0)
                throw new InvalidOperationException("Не удалось определить эталонное расстояние от Земли до Солнца.");

            var starAtEpoch = starVector(0);
            var apocenter = orbit(period / 2);
            var quickDirection = -apocenter.normalized;
            Func<double, Vector3d> sun = exact ? starVector : _ => quickDirection * starAtEpoch.magnitude;
            Func<double, double> clearance = t =>
            {
                var position = orbit(t);
                var toSun = sun(t) - position;
                var alongRay = -Vector3d.Dot(position, toSun.normalized);
                if (alongRay <= 0 || alongRay >= toSun.magnitude) return position.magnitude - body.Radius;
                return (position + toSun.normalized * alongRay).magnitude - body.Radius;
            };

            // Move the quick scenario's time zero to eclipse ingress. Exact geometry
            // retains periapsis at the specified epoch so schedules have a fixed origin.
            var start = 0d;
            if (!exact && clearance(period / 2) < 0 && clearance(0) >= 0)
                start = Crossing(clearance, 0, period / 2);
            var plan = new OrbitPlan { Phases = new List<Phase>(), Period = period, Epoch = epoch, Exact = exact };
            const int subdivisions = 360;
            var last = start;
            var lit = clearance(start + period * 1e-8) >= 0;
            for (var i = 1; i <= subdivisions; ++i)
            {
                var end = start + period * i / subdivisions;
                var nextLit = clearance(end) >= 0;
                if (nextLit != lit)
                {
                    var boundary = Crossing(clearance, last, end, lit);
                    if (boundary > last) AddPhase(plan, last, boundary, start, lit, orbit, sun, homeReference);
                    last = boundary;
                    lit = nextLit;
                }
                if (end > last) AddPhase(plan, last, end, start, lit, orbit, sun, homeReference);
                last = end;
            }
            return plan;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static double Crossing(Func<double, double> clearance, double first, double last, bool? firstLit = null)
        {
            var lit = firstLit ?? clearance(first) >= 0;
            for (var i = 0; i < 35; ++i)
            {
                var mid = (first + last) / 2;
                if ((clearance(mid) >= 0) == lit) first = mid;
                else last = mid;
            }
            return (first + last) / 2;
        }

        private static void AddPhase(OrbitPlan plan, double a, double b, double origin, bool light,
            Func<double, Vector3d> orbit, Func<double, Vector3d> sun, double reference)
        {
            var mid = (a + b) / 2;
            var distance = (sun(mid) - orbit(mid)).magnitude;
            var flux = light ? Math.Pow(reference / distance, 2) : 0;
            plan.Phases.Add(new Phase { Start = a - origin, End = b - origin, Light = light, Flux = flux });
            if (!light) plan.Shadow += b - a;
        }
    }
}
