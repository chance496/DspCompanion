using System;
using System.Collections.Generic;
using System.Linq;
using Cell = DspLayoutPlanner.BeltRouting.Cell;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal struct ResearchPort
    {
        internal Vector3 Storage, Start, End, Direction;
        internal Quaternion Facing;
        internal int Span;

        internal sealed class Endpoint
        {
            internal int Slot, Span, Heading;
            internal Cell Tile;
            internal Vector3 Socket;
        }

        internal sealed class Route
        {
            internal Endpoint Source, Lab;
            internal Cell[] Cells;
            internal double Rate;
        }

        internal static IEnumerable<Endpoint> Sockets(BeltSurfaceGrid grid, Vector3 center, Quaternion rotation,
            Pose[] poses, Func<int, bool> free, PlanetData planet = null)
        {
            for (int slot = 0; slot < poses.Length; slot++)
            {
                if (!free(slot)) continue;
                Vector3 socket = center + rotation * poses[slot].position;
                foreach (var port in BoxFeedPort.Candidates(grid, socket, rotation * poses[slot].forward, planet, center))
                    yield return new Endpoint { Slot = slot, Span = port.Span, Heading = port.Heading, Tile = port.Tile, Socket = socket };
            }
        }

        internal static Route Connect(IEnumerable<Endpoint> sources, IEnumerable<Endpoint> targets, double rate,
            double armRate, Func<Cell, bool> clear)
        {
            var terrain = new Dictionary<Cell, bool>();
            Func<Cell, bool> open = cell => {
                bool allowed;
                if (!terrain.TryGetValue(cell, out allowed)) terrain[cell] = allowed = clear(cell);
                return allowed;
            };
            var starts = sources.Where(p => open(p.Tile)).OrderBy(p => p.Span).ToArray();
            var ends = targets.Where(p => open(p.Tile)).OrderBy(p => p.Span).ToArray();
            if (starts.Length == 0 || ends.Length == 0) return null;
            foreach (double speed in starts.Concat(ends).Select(p => p.Span == 0 ? rate : Math.Min(rate, armRate / p.Span))
                .Distinct().OrderByDescending(v => v))
            {
                var eligible = ends.Where(p => armRate / p.Span + 0.0001 >= speed).ToArray();
                if (eligible.Length == 0) continue;
                var goals = Enumerable.Range(0, 4).Select(i => eligible.Where(p => p.Heading == i).GroupBy(p => p.Tile)
                    .ToDictionary(g => g.Key, g => g.First())).ToArray();
                var seen = Enumerable.Range(0, 4).Select(i => new HashSet<Cell>()).ToArray();
                var pending = new Queue<Path>();
                foreach (var start in starts.Where(p => p.Span == 0 || armRate / p.Span + 0.0001 >= speed))
                {
                    var first = new Path { Cell = start.Tile, Heading = start.Heading, Source = start, Length = 1 };
                    // Use distinct pickup and deposit tiles so the source and research intake have independent cargo positions.
                    var next = BeltSurfaceGrid.Step(start.Tile, start.Heading);
                    if (open(next) && seen[start.Heading].Add(next))
                        pending.Enqueue(new Path { Cell = next, Heading = start.Heading, Previous = first, Source = start, Length = 2 });
                }
                while (pending.Count > 0)
                {
                    Path step = pending.Dequeue();
                    Endpoint goal;
                    if (goals[step.Heading].TryGetValue(step.Cell, out goal))
                    {
                        var cells = new Cell[step.Length];
                        for (var node = step; node != null; node = node.Previous) cells[node.Length - 1] = node.Cell;
                        return new Route { Source = step.Source, Lab = goal, Cells = cells, Rate = speed };
                    }
                    if (step.Length >= 64) continue;
                    for (int turn = -1; turn <= 1; turn++)
                    {
                        int heading = (step.Heading + turn + 4) & 3;
                        Cell next = BeltSurfaceGrid.Step(step.Cell, heading);
                        if (seen[heading].Contains(next) || !open(next) || step.Contains(next)) continue;
                        seen[heading].Add(next);
                        pending.Enqueue(new Path { Cell = next, Heading = heading, Previous = step, Source = step.Source, Length = step.Length + 1 });
                    }
                }
            }
            return null;
        }

        private sealed class Path
        {
            internal Endpoint Source;
            internal Path Previous;
            internal Cell Cell;
            internal int Length, Heading;

            internal bool Contains(Cell cell)
            {
                for (Path p = this; p != null; p = p.Previous) if (p.Cell.Equals(cell)) return true;
                return false;
            }
        }

        internal static bool TryConnect(PlanetData planet, Vector3 center, Quaternion rotation, Pose input, Pose output,
            float gap, out ResearchPort link)
        {
            link = new ResearchPort();
            Vector3 outward = rotation * input.forward;
            if (Vector3.Dot(rotation * output.forward, outward) > -0.95f)
                return false;
            link.End = center + rotation * input.position;
            link.Storage = planet.aux.Snap(link.End + outward * gap - rotation * output.position, true);
            link.Facing = Maths.SphericalRotation(link.Storage, 0);
            link.Start = link.Storage + link.Facing * output.position;
            Vector3 delta = link.End - link.Start;
            link.Direction = Vector3.ProjectOnPlane(delta, center.normalized).normalized;
            return Vector3.Dot(link.Direction, outward) <= -0.94f &&
                Vector3.Dot(link.Direction, link.Facing * output.forward) >= 0.94f &&
                TryFacilitySpan(planet, center, link.Storage, link.Start, link.End, out link.Span);
        }

        internal static IEnumerable<float> FacilityGaps(PlanetData planet, Vector3 center, Vector3 outward)
        {
            // Try the local snapped placements over the whole legal facility-to-
            // facility range. TryConnect validates the resulting two real sockets.
            float tile = planet.aux.mainGrid.CalcLocalGridSize(center,outward);
            for (int halves = 2; halves <= 8; halves++) yield return tile * halves * 0.5f;
        }

        internal static bool TryFacilitySpan(PlanetData planet, Vector3 first, Vector3 second, Vector3 start, Vector3 end, out int span)
        {
            // BuildTool_Inserter uses the grid at the midpoint of two buildings.
            // A metre-based estimate can accept a sorter that native placement rejects as TooClose.
            span = 0;
            float lengthSquared = (end - start).sqrMagnitude;
            if (lengthSquared < 1f || lengthSquared > 7.5f * 7.5f) return false;
            float segments = planet.aux.mainGrid.CalcSegmentsAcross((first + second) * 0.5f, start, end);
            float height = (end.magnitude - start.magnitude) / 0.2f;
            if (segments > 3.799f || segments * segments + height * height < 1.451f * 1.451f) return false;
            span = Mathf.RoundToInt(Mathf.Clamp(segments - 0.3f, 1f, 3f));
            return true;
        }
    }
}
