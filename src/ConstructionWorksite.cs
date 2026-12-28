using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class ConstructionWorksite
    {
        internal const float BeltWorkRadius = 6f;
        internal sealed class Choice
        {
            internal Vector3 Position;
            internal SurfaceWalkMap.Path Path;
            internal double WalkSeconds, DroneSeconds;
            internal Func<SurfaceWalkMap.Path, bool> WorthDetour;
        }

        internal static bool CanBuild(Vector3 point, BuildPreview[] parts, float range)
        {
            return parts.All(p => (p.lpos - point).sqrMagnitude <= range * range &&
                (!p.desc.isInserter || (p.lpos2 - point).sqrMagnitude <= range * range) &&
                (p.desc.isBelt || p.desc.isInserter || SurfaceSupply.OutsideFacility(point, p, 0.8f)));
        }

        internal static bool WorkClose(BuildPreview part)
        {
            return part.desc.isBelt || part.desc.windForcedPower && part.desc.isPowerGen;
        }

        internal static float CloseRange(BuildPreview part)
        {
            if (part.desc.isBelt) return BeltWorkRadius;
            var collider = part.desc.buildCollider;
            return Math.Max(4f, new Vector2(collider.pos.x, collider.pos.z).magnitude +
                new Vector2(collider.ext.x, collider.ext.z).magnitude + 2f);
        }

        // A stocked field of independent turbines is ordered in circles.
        // One stand serves the whole circle and the drones fly side by side.
        private const float FieldRange = 30f, FieldRadius = 25f;
        private const int FieldLot = 11;
        private static bool Field(BuildPreview[] parts)
        {
            return parts.Length > 1 && parts[0].desc.windForcedPower && parts[0].desc.isPowerGen;
        }

        internal static float CloseRange(BuildPreview[] parts)
        {
            return Field(parts) ? FieldRange : CloseRange(parts[0]);
        }

        private static Vector3 Centre(IEnumerable<BuildPreview> parts, float radius)
        {
            return parts.Aggregate(Vector3.zero, (sum, p) => sum + p.lpos).normalized * radius;
        }

        internal static BuildPreview[][] WindField(BuildPreview[] layout)
        {
            if (!AutomationActor.IsCompanion || layout.Length <= PlanetPowerSites.MaxAdditions ||
                layout.Any(p => p.item.ID != 2203 || !p.desc.windForcedPower) ||
                AutomationActor.Current.package.GetItemCount(2203) < layout.Length) return null;
            float radius = layout[0].lpos.magnitude;
            for (int k = (layout.Length + FieldLot - 1) / FieldLot; k <= layout.Length; k++)
            {
                // Spread the first centres, then settle them on the sites.
                var centres = new List<Vector3> { layout[0].lpos };
                while (centres.Count < k)
                    centres.Add(layout.OrderByDescending(p => centres.Min(c => (p.lpos - c).sqrMagnitude)).First().lpos);
                IGrouping<int, BuildPreview>[] lots = null;
                for (int round = 0; round < 12; round++)
                {
                    lots = layout.GroupBy(p => {
                        int best = 0;
                        for (int i = 1; i < centres.Count; i++)
                            if ((p.lpos - centres[i]).sqrMagnitude < (p.lpos - centres[best]).sqrMagnitude) best = i;
                        return best;
                    }).ToArray();
                    centres = lots.Select(g => Centre(g, radius)).ToList();
                }
                if (lots.Any(g => { var c = Centre(g, radius); return g.Any(p => (p.lpos - c).sqrMagnitude > FieldRadius * FieldRadius); })) continue;
                // The first circle holds the site next to the live grid. Each
                // later one touches a circle already ordered.
                var left = lots.Select(g => g.ToArray()).ToList();
                var result = new List<BuildPreview[]>();
                var last = left.First(g => g.Contains(layout[0]));
                while (true)
                {
                    result.Add(last);
                    left.Remove(last);
                    if (left.Count == 0) return result.ToArray();
                    var at = Centre(last, radius);
                    last = left.OrderBy(g => result.Any(r => r.Any(a => g.Any(b => (a.lpos - b.lpos).sqrMagnitude < 14.5f * 14.5f))) ? 0 : 1)
                        .ThenBy(g => (Centre(g, radius) - at).sqrMagnitude).First();
                }
            }
            return null;
        }

        internal static Choice ApproachClose(Player player, BuildPreview[] parts, float reach)
        {
            var here = player.position;
            var nearest = parts.OrderBy(p => (p.lpos - here).sqrMagnitude).First();
            bool field = Field(parts);
            float range = Math.Min(reach, field ? FieldRange : CloseRange(nearest));
            Func<Vector3, bool> fits = p => CanBuild(p, parts, range);
            if (fits(here)) return new Choice { Position = here };
            var map = SurfaceGround.Survey(player.planetData, here);
            var path = map.FindWorkArea(field ? Centre(parts, nearest.lpos.magnitude) : nearest.lpos, range, fits);
            if (path == null && parts.Length > 1)
                path = map.FindWorkArea(parts[parts.Length / 2].lpos, range, fits);
            if (path == null) return null;
            return new Choice { Position = path.Points.Last(), Path = path, WalkSeconds = path.Length / CompanionTransit.WalkSpeed(player),
                WorthDetour = route => !fits(player.position) };
        }

        // An expedition may return to a different island. Walking was
        // possible at quotation, but a dry path from the landing may not
        // exist. Preserve the previous quote if a powered hop can reach it.
        internal static SurfaceWalk ReachByFlight(Player worker, BuildPreview[] parts, float reach)
        {
            if (!AutomationActor.IsCompanion || worker != AutomationActor.Current || reach <= 0 ||
                CanBuild(worker.position,parts,reach)) return null;
            var center = parts[parts.Length / 2].lpos;
            Func<Vector3,bool> canBuild = point => CanBuild(point,parts,reach);
            var path = SurfaceGround.FlightPath(worker,center,reach,canBuild);
            if (path == null) return null;
            var choice = new Choice { Position = path.Points.Last(), Path = path };
            return SurfaceWalk.ToWorksite(worker,choice,center,canBuild);
        }

        private static Vector3 Delivery(BuildPreview part)
        {
            return part.desc.isInserter ? (part.lpos + part.lpos2) * 0.5f : part.lpos;
        }

        // A later paid group is released after construction of the preceding one.
        // Its first free drone can depart even while another drone is returning.
        internal static double FlightSeconds(Vector3 stand, Vector3[][] groups, int count, int movement, float speed)
        {
            var free = new double[count];
            double release = 0;
            foreach (var group in groups)
            {
                double built = release;
                for (int i = 0; i < group.Length;)
                {
                    int drone = 0;
                    for (int d = 1; d < free.Length; d++) if (free[d] < free[drone]) drone = d;
                    double arrival = Math.Max(release, free[drone]);
                    Vector3 last = stand;
                    int end = Math.Min(group.Length, i + movement);
                    while (i < end)
                    {
                        arrival += Vector3.Distance(last, group[i]) / speed;
                        last = group[i++];
                    }
                    built = Math.Max(built, arrival);
                    free[drone] = arrival + Vector3.Distance(last, stand) / speed;
                }
                release = built;
            }
            return free.Max();
        }

        internal static double BatchSeconds(Player player, BuildPreview[] parts)
        {
            float speed = GameMain.history.constructionDroneSpeed;
            int count = player.mecha.constructionModule.droneAliveCount;
            if (speed <= 0 || count <= 0) return 0;
            return FlightSeconds(player.position, new[] { parts.Select(Delivery).ToArray() }, count,
                Math.Max(1, Math.Min(4, GameMain.history.constructionDroneMovement)), speed);
        }

        internal static double PowerDispatchMinutes(Player player, Vector3 stand, BuildPreview[] parts)
        {
            var module = player.mecha.constructionModule;
            float speed = GameMain.history.constructionDroneSpeed;
            if (parts.Length == 0 || module == null || module.droneAliveCount <= 0 || speed <= 0) return 0;
            // AutoBuilder schedules each power node and fuel sorter as an individual group.
            var groups = parts.Select(p => new[] { Delivery(p) }).ToArray();
            return FlightSeconds(stand, groups, module.droneAliveCount, 1, speed) / 60;
        }

        internal static Choice Find(Player player, BuildPreview[][] steps, int index, Vector3 plannedStand)
        {
            return Select(player, steps, index, plannedStand, true);
        }

        private static Choice Select(Player player, BuildPreview[][] steps, int index, Vector3 plannedStand, bool includeNearby)
        {
            int count;
            return Select(player,steps,index,plannedStand,includeNearby,player.position,out count);
        }

        internal static bool TryRoute(Player player, BuildPreview[][] steps, Vector3 stand,
            out double walking,out double flying)
        {
            walking=flying=0;
            var here=player.position;
            for (int index=0; index<steps.Length;)
            {
                int count;
                var choice=Select(player,steps,index,stand,true,here,out count);
                if (choice==null || count<=0) return false;
                walking+=choice.WalkSeconds;
                flying+=choice.DroneSeconds;
                here=choice.Position;
                index+=count;
            }
            return true;
        }

        private static Choice Select(Player player,BuildPreview[][] steps,int index,Vector3 plannedStand,
            bool includeNearby,Vector3 here,out int count)
        {
            count=0;
            float reach = player.mecha.buildArea - 1, speed = GameMain.history.constructionDroneSpeed;
            int drones = player.mecha.constructionModule.droneAliveCount;
            if (speed <= 0 || player.mecha.walkSpeed <= 0 || drones <= 0) return null;
            int movement = Math.Max(1, Math.Min(4, GameMain.history.constructionDroneMovement));
            var first = steps[index];
            Vector3 focus = first.Aggregate(Vector3.zero, (sum, p) => sum + Delivery(p)) / first.Length;
            var batches = new List<BuildPreview[]> { first };
            bool canStay = CanBuild(here, first, reach);
            for (int i = index + 1; includeNearby && i < steps.Length; i++)
            {
                var group = steps[i];
                // A remote part of the line gets its own worksite once construction reaches it.
                if (group.Any(p => (Delivery(p) - focus).sqrMagnitude > reach * reach * 0.25f) ||
                    canStay && !CanBuild(here, group, reach)) break;
                batches.Add(group);
            }
            var stops = batches.Select(g => g.Select(Delivery).ToArray()).ToArray();
            var all = stops.SelectMany(g => g).ToArray();
            Vector3 middle = all.Aggregate(Vector3.zero, (sum, p) => sum + p) / all.Length;
            var points = new List<Vector3> { here, plannedStand, focus, middle };
            foreach (float along in new[] { 0.25f, 0.5f, 0.75f })
                points.Add(Vector3.Slerp(here, middle, along));
            var rotation = Maths.SphericalRotation(middle, 0);
            foreach (float offset in new[] { 3f, 6f, 12f })
                for (int i = 0; i < 8; i++)
                    points.Add(middle + Quaternion.AngleAxis(i * 45, middle.normalized) * rotation.Forward() * offset);
            var choices = new List<Choice>();
            var seen = new HashSet<Vector3>();
            foreach (var sample in points)
            {
                Vector3 stand = here;
                if (!sample.Equals(here) && !SurfaceGround.TryStand(player.planetData, sample, out stand)) continue;
                if (!seen.Add(stand) || batches.Any(batch => !CanBuild(stand, batch, reach))) continue;
                choices.Add(new Choice { Position = stand, WalkSeconds = CompanionTransit.TravelSeconds(player, Vector3.Distance(here, stand)),
                    DroneSeconds = FlightSeconds(stand, stops, drones, movement, speed) });
            }
            Choice best = null;
            var map = SurfaceGround.Survey(player.planetData, here);
            foreach (var trial in choices.OrderBy(c => c.WalkSeconds + c.DroneSeconds).ThenBy(c => c.DroneSeconds))
            {
                if (best != null && trial.WalkSeconds + trial.DroneSeconds >= best.WalkSeconds + best.DroneSeconds) break;
                if (!trial.Position.Equals(here))
                {
                    trial.Path = map.Find(trial.Position);
                    if (trial.Path == null) continue;
                    trial.WalkSeconds = CompanionTransit.TravelSeconds(player, trial.Path.Length);
                }
                if (best == null || trial.WalkSeconds + trial.DroneSeconds < best.WalkSeconds + best.DroneSeconds) best = trial;
            }
            if (best != null && best.Path != null)
                best.WorthDetour = route =>
                {
                    var from = player.position;
                    if (batches.Any(batch => !CanBuild(from, batch, reach))) return true;
                    var end = route.Points[route.Points.Length - 1];
                    return route.Length / CompanionTransit.WalkSpeed(player) + FlightSeconds(end, stops, drones, movement, speed)
                        < FlightSeconds(from, stops, drones, movement, speed);
                };
            if (best==null && batches.Count>1) return Select(player,steps,index,plannedStand,false,here,out count);
            count=batches.Count;
            return best;
        }
    }
}
