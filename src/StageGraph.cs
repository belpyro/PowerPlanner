using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerPlanner
{
    internal struct Separation
    {
        internal int Stage, A, B;
        internal Separation(int stage, int a, int b) { Stage = stage; A = a; B = b; }
    }

    internal sealed class Branch
    {
        internal int? Stage;
        internal int[] Parts;
    }

    internal static class StageGraph
    {
        internal static IEnumerable<Branch> AfterStages(int[] parents, IEnumerable<Separation> events)
        {
            var edges = parents.Select((parent, child) => new { parent, child })
                .Where(x => x.parent >= 0).ToDictionary(x => x.child, x => x.parent);
            yield return new Branch { Parts = Enumerable.Range(0, parents.Length).ToArray() };
            foreach (var group in events.GroupBy(e => e.Stage).OrderByDescending(g => g.Key))
            {
                var affectedRoots = new HashSet<int>();
                var cuts = new HashSet<int>();
                foreach (var edge in group)
                {
                    if (edge.A < 0 || edge.B < 0 || edge.A >= parents.Length || edge.B >= parents.Length) continue;
                    if (edges.TryGetValue(edge.A, out var parentA) && parentA == edge.B) cuts.Add(edge.A);
                    if (edges.TryGetValue(edge.B, out var parentB) && parentB == edge.A) cuts.Add(edge.B);
                }
                foreach (var child in cuts) affectedRoots.Add(RootOf(child, edges));
                if (cuts.Count == 0) continue;

                var affectedParts = Enumerable.Range(0, parents.Length)
                    .Where(part => affectedRoots.Contains(RootOf(part, edges))).ToArray();
                foreach (var child in cuts) edges.Remove(child);
                foreach (var component in affectedParts.GroupBy(part => RootOf(part, edges)))
                    yield return new Branch { Stage = group.Key, Parts = component.ToArray() };
            }
        }

        private static int RootOf(int part, Dictionary<int, int> edges)
        {
            while (edges.TryGetValue(part, out var parent)) part = parent;
            return part;
        }
    }
}
