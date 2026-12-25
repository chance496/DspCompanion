using System;
using System.Collections.Generic;
using System.Linq;
using Cell = DspLayoutPlanner.BeltRouting.Cell;
using Grid = DspLayoutPlanner.BeltSurfaceGrid;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfaceSupply
    {
        // Work on an unpaid plan. A port or a sorter contact is fixed. An
        // obstacle between contacts can be bypassed on the real planet grid.
        // Commit links only when every replacement has a complete route.
        internal IEnumerable<int> RerouteSectionBelts(BuildPreview[] layout, Func<BuildPreview, bool> fits, RoutedFeed result)
        {
            return RouteBetweenContacts(layout, fits, null, result);
        }

        // Local surveys use a cheap ground search first. Before buying the
        // winning plan, compare any long detours to a route above the obstacle.
        internal IEnumerable<int> ShortenConnections(BuildPreview[] layout, Func<BuildPreview[],bool> reachable, RoutedFeed result)
        {
            result.Parts = layout;
            return RouteBetweenContacts(layout, null, reachable, result);
        }

        private IEnumerable<int> RouteBetweenContacts(BuildPreview[] layout, Func<BuildPreview,bool> fits,
            Func<BuildPreview[],bool> reachable, RoutedFeed result)
        {
            bool shorten = reachable != null;
            if (shorten && BeltLevels() == 0) yield break;
            var blocked = shorten ? new HashSet<BuildPreview>() : new HashSet<BuildPreview>(layout.Where(p => !fits(p)));
            if (!shorten && blocked.Count == 0) { result.Parts = layout; yield break; }
            if (blocked.Any(p => !p.desc.isBelt)) yield break;
            var fixedTiles = new HashSet<BuildPreview>(layout.Where(p => p.desc.isInserter)
                .SelectMany(p => new[] { p.input, p.output }).Where(p => p != null && p.desc.isBelt));
            var incoming = new HashSet<BuildPreview>(layout.Where(p => p.desc.isBelt && p.output != null).Select(p => p.output));
            foreach (var p in layout.Where(p => p.desc.isBelt && (!incoming.Contains(p) || p.output == null ||
                !p.output.desc.isBelt || p.paramCount > 0 || p.inputObjId != 0 || p.outputObjId != 0))) fixedTiles.Add(p);
            if (fixedTiles.Overlaps(blocked)) yield break;

            var proposal = new List<BuildPreview>(layout);
            var changed = new Dictionary<BuildPreview, BuildPreview>();
            int height = 0;
            foreach (var start in layout.Where(p => p.output != null && p.output.desc.isBelt && fixedTiles.Contains(p)))
            {
                var run = new List<BuildPreview>();
                var end = start.output;
                while (end != null && !fixedTiles.Contains(end))
                {
                    if (!end.desc.isBelt || run.Count >= layout.Length) yield break;
                    run.Add(end);
                    end = end.output;
                }
                if (shorten)
                {
                    if (end == null || run.Count < 7 || run.Any(p => p.lpos.magnitude > planet.realRadius + 0.5f)) continue;
                }
                else if (!run.Any(blocked.Contains)) continue;
                if (end == null || run.Count < 3) yield break;
                var replace = new HashSet<BuildPreview>(run);
                var occupied = proposal.Where(p => !replace.Contains(p)).ToList();
                var path = new RoutedFeed();
                foreach (var step in SectionBypass(start, end, run, occupied, blocked, path)) yield return step;
                if (shorten && (path.Parts == null || path.Parts.Length >= run.Count)) continue;
                if (path.Parts == null || !shorten && !path.Parts.All(fits)) yield break;
                proposal = occupied;
                proposal.AddRange(path.Parts);
                if (!shorten && proposal.Count > LayoutPlanner.ConstructionObjectLimit) yield break;
                height = Math.Max(height, path.Height);
                changed.Add(start, path.Parts[0]);
                blocked.ExceptWith(run);
            }
            if (blocked.Count != 0 || changed.Count == 0) yield break;
            var original = changed.Keys.ToDictionary(p => p, p => p.output);
            bool accepted = false;
            try
            {
                foreach (var pair in changed) pair.Key.output = pair.Value;
                var revised = proposal.ToArray();
                if (shorten && !reachable(revised)) yield break;
                result.Parts = revised;
                result.Height = height;
                accepted = true;
            }
            finally
            {
                if (!accepted) foreach (var pair in original) pair.Key.output = pair.Value;
            }
        }

        private IEnumerable<int> SectionBypass(BuildPreview start, BuildPreview end, List<BuildPreview> run,
            List<BuildPreview> occupied, HashSet<BuildPreview> blocked, RoutedFeed result)
        {
            // Keep the first and last tile adjacent to each contact straight.
            var first = run[0];
            var last = run[run.Count - 1];
            var grid = new Grid(planet, last.lpos, end.lpos - last.lpos, true, 96);
            Cell origin = grid.Cell(first.lpos), goal = grid.Cell(last.lpos);
            Cell before = grid.Cell(start.lpos), after = grid.Cell(end.lpos);
            if (blocked.Count == 0 && run.Count - origin.Distance(goal) - 1 < 4) yield break;
            if (before.Distance(origin) != 1 || after.Distance(goal) != 1 ||
                !grid.Neighbors(before, origin) || !grid.Neighbors(goal, after) ||
                (grid.World(origin) - first.lpos).sqrMagnitude > 0.25f ||
                (grid.World(goal) - last.lpos).sqrMagnitude > 0.25f) yield break;
            int heading = grid.Heading(origin, first.lpos - start.lpos);
            var unavailable = new HashSet<Cell>(blocked.Select(p => grid.Cell(p.lpos)));
            // Arm sockets are close to the assembler's rectangular footprint.
            // The generic circular exclusion for new tiles is more conservative
            // than the full clearance check the original belt already passed.
            var reusable = new HashSet<Cell>(run.Where(p => !blocked.Contains(p) &&
                (grid.World(grid.Cell(p.lpos)) - p.lpos).sqrMagnitude < 0.05f).Select(p => grid.Cell(p.lpos)));
            var free = new Dictionary<Cell, bool>();
            Func<Cell, bool> open = cell => !unavailable.Contains(cell) && (reusable.Contains(cell) ||
                IsOpen(cell, grid, free, occupied, first.lpos, float.PositiveInfinity));
            if (!open(origin) || !open(goal)) yield break;
            var path = new BeltRouting.HeightRoute();
            var starts = new[] { new KeyValuePair<Cell,int>(origin, heading) };
            foreach (var step in FindProfile(grid, occupied, open, starts, new BeltRouting.HeightGoals(goal,0), 2400, path)) yield return step;
            if (path.Cells == null || path.Cells.Length < 2) yield break;
            result.Parts = MakeProfile(start.item, end, grid, path);
            result.Height = path.Rise.Max() / LearnedPatterns.RampSteps;
        }
    }
}
