using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed class MinerSite
    {
        internal Vector3 Position;
        internal Quaternion Rotation;
        internal int Yaw, Distance;
        internal int[] Veins;
        internal long Reserve;
    }

    // Work in the building's local ground plane. The miner's outer feet in
    // particular extend well past its collision box and can cover a vein.
    internal struct GroundFootprint
    {
        private float left, right, front, back, rangeSquared;
        private bool oil;

        internal GroundFootprint(PrefabDesc desc)
        {
            left = front = float.MaxValue;
            right = back = float.MinValue;
            rangeSquared = 0;
            oil = desc.oilMiner;
            Include(desc.buildCollider);
            if (desc.buildColliders != null)
                foreach (var box in desc.buildColliders) Include(box);
            if (desc.landPoints != null && desc.landPoints.Length != 0)
            {
                foreach (Vector3 point in desc.landPoints)
                    Include(point.x, point.z, 0.35f, 0.35f);
            }
            else if (desc.veinMiner && !desc.isVeinCollector)
            {
                // Standard miner dimensions for a stripped-down model descriptor.
                Include(0, -0.375f, 3f, 4.325f);
            }
            if (left > right) Include(0, 0, 0.35f, 0.35f);
            float x = Math.Max(-left, right), z = Math.Max(-front, back);
            rangeSquared = (x + 1.5f) * (x + 1.5f) + (z + 1.5f) * (z + 1.5f) + 16f;
        }

        internal float Range { get { return Mathf.Sqrt(rangeSquared); } }

        private void Include(float x, float z, float rx, float rz)
        {
            left = Math.Min(left, x - rx); right = Math.Max(right, x + rx);
            front = Math.Min(front, z - rz); back = Math.Max(back, z + rz);
        }

        private void Include(ColliderData box)
        {
            if (box.ext.sqrMagnitude <= 0) return;
            Vector3 x = box.q * Vector3.right, y = box.q * Vector3.up, z = box.q * Vector3.forward;
            Include(box.pos.x, box.pos.z,
                Math.Abs(x.x) * box.ext.x + Math.Abs(y.x) * box.ext.y + Math.Abs(z.x) * box.ext.z,
                Math.Abs(x.z) * box.ext.x + Math.Abs(y.z) * box.ext.y + Math.Abs(z.z) * box.ext.z);
        }

        internal bool Overlaps(Vector3 position, Quaternion rotation, VeinData[] veins, int count)
        {
            if (veins == null) return false;
            Vector3 across = rotation * Vector3.right, along = rotation * Vector3.forward;
            int end = Math.Min(count, veins.Length);
            for (int i = 0; i < end; i++)
            {
                if (Overlaps(position, across, along, ref veins[i])) return true;
            }
            return false;
        }

        internal bool Overlaps(Vector3 position, Vector3 across, Vector3 along, ref VeinData vein)
        {
            if (vein.id <= 0 || vein.amount <= 0) return false;
            Vector3 v = vein.pos - position;
            if (v.sqrMagnitude > rangeSquared) return false;
            // Only the well at the extractor's snap point is its own input.
            if (oil && vein.type == EVeinType.Oil && v.sqrMagnitude <= 2.25f * 2.25f) return false;
            float x = Vector3.Dot(v, across), z = Vector3.Dot(v, along);
            float dx = Math.Max(0, Math.Max(left - x, x - right));
            float dz = Math.Max(0, Math.Max(front - z, z - back));
            float radius = vein.type == EVeinType.Oil ? 1.5f : 1f;
            return dx * dx + dz * dz <= radius * radius;
        }
    }

    internal static class MiningPlacement
    {
        private static readonly float[] Offsets = { 6.25f, 7.5f, 8.5f };

        // A different miner can exhaust a shared vein while Icarus walks to the
        // site or while the construction drone is flying. Native miners prune
        // exhausted slots on an operating tick, sometimes after commissioning.
        internal static int[] LiveTargets(PlanetFactory factory, int[] planned, int plannedCount,
            int[] selected, int selectedCount)
        {
            if (planned == null || plannedCount <= 0 || plannedCount > planned.Length ||
                selectedCount < 0 || selectedCount > (selected == null ? 0 : selected.Length)) return null;
            var expected = new HashSet<int>(planned.Take(plannedCount));
            if (expected.Any(id => id <= 0 || id >= factory.veinCursor)) return null;
            var actual = selectedCount == 0 ? new int[0] : selected.Take(selectedCount).ToArray();
            if (actual.Any(id => !expected.Contains(id))) return null;
            expected.RemoveWhere(id => factory.veinPool[id].id != id || factory.veinPool[id].amount <= 0);
            var active = actual.Where(expected.Contains).Distinct().ToArray();
            return expected.SetEquals(active) ? active : null;
        }

        // Post-build validation uses LiveTargets too. Only pending orders
        // need a further socket. A commissioned fourth miner is legitimate.
        internal static bool HasSockets(PlanetFactory factory,int[] active)
        {
            return active!=null && active.Length>0 && active.All(id=>
                factory.veinPool[id].minerCount<ProductionSimulation.MinerSockets);
        }

        internal static Cell[] OutputSpur(BeltSurfaceGrid grid, Vector3 center, Quaternion rotation, Pose[] ports,
            Func<int, bool> freePort, Func<Cell, bool> clearStart, Func<Cell, bool> clearEnd, out int slot)
        {
            for (slot = 0; slot < ports.Length; slot++)
            {
                if (!freePort(slot)) continue;
                Pose port = ports[slot];
                Cell start; int heading;
                if (!grid.TryPort(center + rotation * port.position, rotation * port.forward, out start, out heading)) continue;
                Cell end = BeltSurfaceGrid.Step(start, heading);
                if (clearStart(start) && clearEnd(end)) return new[] { start, end };
            }
            slot = -1;
            return null;
        }

        internal sealed class BootstrapSite
        {
            internal BeltSurfaceGrid Grid;
            internal MinerSite Site;
            internal double Rate, LowerSeconds;
        }

        internal static IEnumerable<BootstrapSite> BootstrapSites(PlanetData planet, PrefabDesc desc, VeinData[] veins,
            int item, int quantity, float miningSpeed, float miningCost, Vector3 origin, float reach, float standDistance, float walkSpeed)
        {
            var tested = new HashSet<Tuple<Vector3, int>>();
            var used = new HashSet<int>();
            foreach (VeinData deposit in veins.Where(vein => vein.productId == item && vein.type != EVeinType.Oil)
                .GroupBy(vein => vein.groupIndex).Select(group => group.OrderBy(vein => (vein.pos - origin).sqrMagnitude).First())
                .OrderBy(vein => (vein.pos - origin).sqrMagnitude).Take(8))
            {
                var grid = new BeltSurfaceGrid(planet, deposit.pos);
                foreach (MinerSite site in Survey(planet, desc, veins, grid, grid.Cell(origin), deposit.pos, item, 1, quantity,
                    miningSpeed, miningCost, used, deposit.pos, reach))
                {
                    if (!tested.Add(Tuple.Create(site.Position, site.Yaw)))
                        continue;
                    double rate = ProductionSimulation.MiningPerMinute(desc.minerPeriod, miningSpeed, site.Veins.Length);
                    float shortest = Math.Max(0f, SurfaceWalkMap.ArcLength(planet.realRadius, origin, site.Position) - standDistance - 3f);
                    yield return new BootstrapSite { Grid = grid, Site = site, Rate = rate,
                        LowerSeconds = Seconds(quantity, rate, shortest, walkSpeed) };
                }
            }
        }

        internal static double Seconds(int quantity, double perMinute, float walked, float walkSpeed)
        {
            return walked / Math.Max(1, walkSpeed) + 60.0 * quantity / perMinute;
        }

        internal static bool TryApproach(SurfaceWalkMap map, MinerSite site, float distance, float reach, out Vector3 stand, out float walked)
        {
            Func<Vector3, bool> nearEnough = point => (point - site.Position).sqrMagnitude < reach * reach;
            if (map.TryApproach(site.Position, distance, out stand, out walked, nearEnough))
                return true;
            return map.TryApproach(site.Position, distance + 3f, out stand, out walked, nearEnough);
        }

        // Enumerate snapped points in each vein's annulus, including lateral
        // offsets and oblique miners. A shared vein needs a real free socket.
        internal static IEnumerable<int> PadSites(PlanetData planet, PrefabDesc desc, VeinData[] bank,
            VeinData[] nearby, BeltSurfaceGrid grid, List<MinerSite> sites)
        {
            foreach(int step in PadBearings(planet,desc,bank,nearby,grid,sites,15)) yield return step;
            // On a narrow coast the dry angular interval may be very short.
            if(sites.Count<320)
                foreach(int step in PadBearings(planet,desc,bank,nearby,grid,sites,sites.Count<32 ? 1 : 5)) yield return step;
        }

        private static IEnumerable<int> PadBearings(PlanetData planet,PrefabDesc desc,VeinData[] bank,
            VeinData[] nearby,BeltSurfaceGrid grid,List<MinerSite> sites,int interval)
        {
            var cells=new HashSet<Cell>();
            var feet=new GroundFootprint(desc);
            var turns=new Quaternion[360];
            for(int i=0;i<360;i+=interval) turns[i]=Quaternion.Euler(0,i,0);
            int work=0;
            foreach(var seed in bank)
            {
                if(seed.minerCount>=ProductionSimulation.MinerSockets) continue;
                var origin=grid.Cell(seed.pos);
                for(int x=-9;x<=9;x++)
                for(int y=-8;y<=8;y++)
                {
                    var cell=new Cell(origin.X+x,origin.Y+y);
                    if(!grid.Contains(cell) || cells.Contains(cell)) continue;
                    var pos=grid.World(cell);
                    float r=(seed.pos-pos).sqrMagnitude;
                    if(r>83 || r<25) continue;
                    cells.Add(cell);
                    if(++work%(interval*2)==0) yield return work;
                    var local=nearby.Where(v=>(v.pos-pos).sqrMagnitude<121).ToArray();
                    var baseRotation=Maths.SphericalRotation(pos,0);
                    for(int yaw=0;yaw<360;yaw+=interval)
                    {
                        if(interval<15 && yaw%15==0) continue;
                        var rot=baseRotation*turns[yaw];
                        if(feet.Overlaps(pos,rot,local,local.Length)) continue;
                        var pose=new Pose(pos,rot);
                        List<int> hits=null;
                        bool own=false;
                        long reserve=0;
                        foreach(var v in local)
                        {
                            if(v.type==EVeinType.Oil || !MinerComponent.IsTargetVeinInRange(v.pos,pose,desc)) continue;
                            if(v.productId!=seed.productId || v.minerCount>=ProductionSimulation.MinerSockets)
                            { hits=null; break; }
                            if(hits==null) hits=new List<int>();
                            hits.Add(v.id);
                            own|=v.groupIndex==seed.groupIndex;
                            reserve+=ProductionSimulation.SharedVeinReserve(v.amount,v.minerCount);
                        }
                        if(!own || hits==null || !SurfaceGround.FacilityFits(planet,desc,pos,rot)) continue;
                        sites.Add(new MinerSite { Position=pos,Rotation=rot,Yaw=yaw,Veins=hits.ToArray(),Reserve=reserve });
                    }
                }
            }
        }

        internal static List<MinerSite> Survey(PlanetData planet, PrefabDesc desc, IEnumerable<VeinData> veins,
            BeltSurfaceGrid grid, BeltRouting.Cell goal, Vector3 destination, int item, double rate, long quantity,
            float miningSpeed, float miningCost, HashSet<int> used, Vector3 approach, float reach)
        {
            var candidates = new List<MinerSite>();
            double required = Math.Ceiling(Math.Max(0, miningCost) * (double)quantity);
            var footprint = new GroundFootprint(desc);
            VeinData[] deposits = veins.Where(vein => vein.id > 0 && vein.amount > 0 &&
                (approach - vein.pos).sqrMagnitude <= (reach + 12f) * (reach + 12f)).ToArray();
            var tested = new HashSet<Tuple<BeltRouting.Cell, int>>();
            foreach (VeinData seed in deposits.Where(vein => vein.type != EVeinType.Oil && vein.productId == item && !used.Contains(vein.id))
                .OrderBy(vein => (destination - vein.pos).sqrMagnitude).Take(38))
            {
                for (int angle = 0; angle < 360; angle += 90)
                {
                    Quaternion bearing = Maths.SphericalRotation(seed.pos, angle);
                    foreach (float offset in Offsets)
                    {
                        Vector3 position = planet.aux.Snap(seed.pos + offset * bearing.Forward(), true);
                        BeltRouting.Cell cell = grid.Cell(position);
                        if ((position - approach).sqrMagnitude > reach * reach || !grid.Contains(cell) || !tested.Add(Tuple.Create(cell, angle)))
                            continue;
                        Quaternion rotation = Maths.SphericalRotation(position, angle);
                        if (footprint.Overlaps(position, rotation, deposits, deposits.Length)) continue;
                        var pose = new Pose(position, rotation);
                        VeinData[] covered = deposits.Where(vein => vein.type != EVeinType.Oil && (vein.pos - position).sqrMagnitude <= 120 &&
                            MinerComponent.IsTargetVeinInRange(vein.pos, pose, desc)).ToArray();
                        if (covered.Length == 0 || covered.Any(vein => vein.productId != item || used.Contains(vein.id) ||
                            vein.minerCount>=ProductionSimulation.MinerSockets) ||
                            ProductionSimulation.MiningPerMinute(desc.minerPeriod, miningSpeed, covered.Length) < rate)
                            continue;
                        long reserve = covered.Sum(vein => ProductionSimulation.SharedVeinReserve(vein.amount, vein.minerCount));
                        if (reserve >= required)
                            candidates.Add(new MinerSite { Position = position, Rotation = rotation, Yaw = angle,
                                Veins = covered.Select(vein => vein.id).ToArray(), Distance = cell.Distance(goal), Reserve = reserve });
                    }
                }
            }
            return candidates;
        }
    }
}
