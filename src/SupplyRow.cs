using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // A warehouse export or open belt feeding a row of machines. Quotes are
    // independent so later extensions cannot change an already selected tap.
    internal static class SupplyRow
    {
        internal static bool FreeTile(PlanetData planet,Vector3 belt,List<BuildPreview> machines)
        {
            Vector3 ground;
            var probe=belt+belt.normalized*0.4f;
            const int mask=(1<<(int)Layer.BuildingCollider)|(1<<(int)Layer.BuildPreview)|
                (1<<(int)Layer.Prebuild)|(1<<(int)Layer.Vein);
            return SurfaceGround.TryDry(planet,belt,out ground) && machines.All(m=>SurfaceSupply.OutsideFacility(belt,m)) &&
                ConstructionClearance.BeltFits(planet.factory,probe,0) &&
                !ConstructionClearance.CheckSphere(probe,0.48f,mask,QueryTriggerInteraction.Collide);
        }

        internal static bool TryPair(PlanetData planet,ItemProto unit,ItemProto sorter,int product,
            Vector3 belt, Vector3 side, List<Cell> cells, BeltSurfaceGrid grid, List<BuildPreview> machines,
            out BuildPreview machine, out BuildPreview arm)
        {
            return TryLanePair(planet,unit,sorter,product,belt,side,cells,grid,machines,null,null,out machine,out arm);
        }

        internal static bool TryLanePair(PlanetData planet,ItemProto unit,ItemProto sorter,int product,
            Vector3 belt,Vector3 side,List<Cell> cells,BeltSurfaceGrid grid,List<BuildPreview> machines,
            BuildPreview tower,SiteRecovery recovery,out BuildPreview machine,out BuildPreview arm)
        {
            machine = arm = null;
            Pose[] slots = unit.prefabDesc.slotPoses;
            // Try the gaps in order within each pass. Leave room for the opposite gun first.
            for(int pass=0;pass<(tower==null ? 1 : 2);pass++)
            for (int quarter = 0; quarter < 4; quarter++)
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    // Reject a wrong-facing socket once for all six gaps.
                    if(tower!=null && Vector3.Dot(Maths.SphericalRotation(belt,quarter*90)*slots[slot].forward,side)<.93f) continue;
                    foreach (float gap in Gaps)
                    {
                        LaunchFeedPort port;
                        if (!LaunchFeedPort.TryPlaceOnGrid(planet, belt, side, slots[slot], quarter * 90, gap, out port)) continue;
                        if(tower!=null && ((Vector3.Dot(belt-port.Center,side)>=5.325f)!=(pass==0) ||
                            !grid.Contains(grid.Cell(port.Center)) || LayoutPlanner.SorterPerMinute(sorter,port.Span)<20 ||
                            !MuzzleClearance.Apart(planet.factory,port.Center,tower.desc,tower.lpos,tower.lrot))) continue;
                        if(unit.prefabDesc.isEjector && machines.Any(m=>
                            !MuzzleClearance.Apart(planet.factory,port.Center,m.desc,m.lpos,m.lrot))) continue;
                        var option = Preview(unit, port.Center, port.Rotation);
                        float separation = 2 * Math.Max(option.desc.buildCollider.ext.x, option.desc.buildCollider.ext.z) + 0.6f;
                        if (machines.Any(m => (m.lpos - port.Center).sqrMagnitude < separation * separation) ||
                            cells.Any(c => !SurfaceSupply.OutsideFacility(grid.World(c), option)) ||
                            !(recovery==null ? LaunchFeed.GroundFits(planet, option.desc, port.Center, port.Rotation) :
                                recovery.Facility(option.desc,port.Center,port.Rotation))) continue;
                        machine = option;
                                arm = Preview(sorter, belt, Quaternion.LookRotation(port.Direction, belt.normalized));
                        arm.lpos2 = port.End;
                        arm.output = machine;
                        arm.outputToSlot = slot;
                        arm.inputFromSlot = -1;
                        arm.inputToSlot = 1;
                        arm.filterId = product;
                        arm.parameters = new[] { port.Span };
                        arm.paramCount = 1;
                        return true;
                    }
                }
            return false;
        }

        private static readonly float[] Gaps = { 1.4f, 2.5f, 3f, 3.8f, 4.4f, 5f };

        internal static BuildPreview[] Layout(BeltSurfaceGrid grid,List<Cell> cells,ItemProto belt,int product,
            List<BuildPreview> machines,List<BuildPreview> arms,List<int> taps,int outlet,int box,
            ResearchPort.Endpoint port,ItemProto exportSorter,out Vector3 center)
        {
            var belts = SurfaceSupply.MakeBelt(belt, null, cells.ToArray(), grid);
            if (outlet>0) belts[0].inputObjId=outlet;
            if (belts.Length > 1)
            {
                var tail = belts[belts.Length - 1];
                tail.lrot = tail.lrot2 = Quaternion.LookRotation(Vector3.ProjectOnPlane(
                    tail.lpos - belts[belts.Length - 2].lpos, tail.lpos.normalized), tail.lpos.normalized);
            }
            var sortersForPlan = new BuildPreview[arms.Count];
            for (int i = 0; i < arms.Count; i++)
            {
                // Keep saved candidates independent when evaluating a longer extension of the same belt.
                var arm = arms[i];
                var copy = Preview(arm.item, arm.lpos, arm.lrot);
                copy.lpos2 = arm.lpos2;
                copy.input = belts[taps[i]];
                copy.output = arm.output;
                copy.inputFromSlot = -1;
                copy.inputToSlot = 1;
                copy.outputToSlot = arm.outputToSlot;
                copy.filterId = product;
                copy.parameters = arm.parameters;
                copy.paramCount = 1;
                sortersForPlan[i] = copy;
            }
            var layout = machines.Concat(belts).Concat(sortersForPlan).ToArray();
            if (box>0)
            {
                var export = BoxFeedPort.Export(box, port.Slot, port.Socket, port.Span, exportSorter, product, belts[0]);
                layout = layout.Concat(new[] { export }).ToArray();
            }
            center=belts[belts.Length/2].lpos;
            return layout;
        }

        private static BuildPreview Preview(ItemProto item, Vector3 point, Quaternion rotation)
        {
            return new BuildPreview { item = item, desc = item.prefabDesc, lpos = point, lpos2 = point, lrot = rotation,
                lrot2 = rotation, condition = EBuildCondition.Ok, parameters = new int[0] };
        }
    }
}
