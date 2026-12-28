using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;
using Grid = DspLayoutPlanner.BeltSurfaceGrid;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfaceSupply
    {
        internal sealed class RoutedFeed
        {
            internal BuildPreview[] Parts;
            internal int Height;
        }

        // Keep the head and every pickup in place. If the normal two
        // straight approach tiles are occupied, turn on the last new tile
        // or, for a free contact, at the head itself. The final joint is
        // always level. A pinned sorter must see its original direction.
        private static BeltRouting.HeightGoals InletApproach(Grid grid, BuildPreview head,
            List<BuildPreview> occupied, Func<Cell,bool> open)
        {
            var target = new Cell(0,0);
            var before = new Cell(-1,0);
            bool front = grid.Neighbors(before,target) && open(before);
            var straight = new Cell(-2,0);
            if (front && grid.Neighbors(straight,before) && open(straight))
                return new BeltRouting.HeightGoals(before,0);
            if (!AutomationActor.IsCompanion) return null;
            var contacts = new List<KeyValuePair<Cell,int>>();
            bool pinned = occupied.Any(p => p.desc.isInserter && (p.input == head || p.output == head));
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int heading = sign == 1 ? 3 : 1;
                var corner = new Cell(-1,sign);
                if (front && grid.Neighbors(corner,before) && open(corner))
                    contacts.Add(new KeyValuePair<Cell,int>(before,heading));
                var side = new Cell(0,sign);
                var start = new Cell(0,2*sign);
                if (!pinned && grid.Neighbors(side,target) && grid.Neighbors(start,side) && open(side) && open(start))
                    contacts.Add(new KeyValuePair<Cell,int>(side,heading));
            }
            return contacts.Count == 0 ? null : new BeltRouting.HeightGoals(contacts);
        }

        private const float BeltFloor = 4f / 3f;

        private static bool CanLift
        {
            get { return AutomationActor.IsCompanion && GameMain.history!=null && GameMain.history.beltVerticalConstruction; }
        }

        private static int BeltLevels()
        {
            if (!AutomationActor.IsCompanion || GameMain.history == null) return 0;
            // BuildTool_Path tests the centre at radius + 0.2 against
            // the unlocked height plus a 0.5 m construction tolerance.
            return Math.Max(0, Math.Min(4, Mathf.FloorToInt((GameMain.history.buildMaxHeight + 0.3f) / BeltFloor)));
        }

        private static Vector3 Above(Vector3 ground, int rise)
        {
            return rise == 0 ? ground : ground + ground.normalized * (rise * BeltFloor / LearnedPatterns.RampSteps);
        }

        // A research tower grows upwards. A belt led across its first floor
        // would take the room of every further one.
        private struct TowerRoom
        {
            internal Vector3 At;
            internal Quaternion Inside;
            internal float X, Z;
        }
        private List<TowerRoom> towerRooms;
        private long towerRoomsAt;
        private bool OverTower(Vector3 point)
        {
            if(!AutomationActor.IsCompanion || planet.factory==null) return false;
            if(towerRooms==null || GameMain.gameTick-towerRoomsAt>=300)
            {
                towerRooms=new List<TowerRoom>();
                towerRoomsAt=GameMain.gameTick;
                var f=planet.factory;
                var sys=f.factorySystem;
                for(int i=1;sys!=null && sys.labPool!=null && i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    if(lab.id!=i || !lab.researchMode) continue;
                    var e=f.entityPool[lab.entityId];
                    var item=LDB.items.Select(e.protoId);
                    if(e.id!=lab.entityId || item==null || item.prefabDesc==null || !item.prefabDesc.multiLevel) continue;
                    var inside=Quaternion.Inverse(e.rot);
                    if(towerRooms.Any(t=>{ var d=t.Inside*(e.pos-t.At); return d.x*d.x+d.z*d.z<.25f; })) continue;
                    var box=item.prefabDesc.buildCollider;
                    towerRooms.Add(new TowerRoom { At=e.pos, Inside=inside,
                        X=Math.Max(2.8f,box.ext.x)+.6f, Z=Math.Max(2.8f,box.ext.z)+.6f });
                }
            }
            foreach(var t in towerRooms)
            {
                var d=point-t.At;
                if(d.sqrMagnitude>1600f) continue;
                d=t.Inside*d;
                if(d.y>1f && Mathf.Abs(d.x)<t.X && Mathf.Abs(d.z)<t.Z) return true;
            }
            return false;
        }

        private Func<Cell, int, bool> FreeAtHeight(Grid grid, Func<Cell,bool> ground,
            List<BuildPreview> occupied, int levels)
        {
            var cache = new Dictionary<Cell,bool>[1 + levels * LearnedPatterns.RampSteps];
            var area=new PlanArea(occupied);
            var refused=refusedOn==grid ? refusedRise : null;
            var slopes=refusedOn==grid ? refusedSlope : null;
            return (cell, rise) =>
            {
                if (rise == 0) return ground(cell);
                if (rise >= cache.Length || !grid.Contains(cell) || refused!=null && refused.Contains(cell) ||
                    slopes!=null && rise%LearnedPatterns.RampSteps!=0 && slopes.Contains(cell)) return false;
                var layer = cache[rise] ?? (cache[rise] = new Dictionary<Cell,bool>());
                bool clear;
                if (layer.TryGetValue(cell, out clear)) return clear;
                var point = Above(grid.World(cell), rise);
                clear = area.Clear(point) && !OverTower(point) && BeltCellClear(point + 0.4f * point.normalized, 0);
                layer.Add(cell, clear);
                return clear;
            };
        }

        private static BuildPreview[] MakeProfile(ItemProto item, BuildPreview output, Grid grid, BeltRouting.HeightRoute route)
        {
            if (route.Cells == null || route.Cells.Length == 0) return null;
            int refused;
            var belt=RaiseBelt(item,output,grid,route,out refused);
            return refused<0 ? belt : null;
        }

        // The belt at its real heights and the first step that the game would refuse, or -1.
        private static BuildPreview[] RaiseBelt(ItemProto item, BuildPreview output, Grid grid, BeltRouting.HeightRoute route, out int refused)
        {
            refused=-1;
            var belt = MakeBelt(item, output, route.Cells, grid);
            for (int i = 0; i < belt.Length; i++)
                belt[i].lpos2 = belt[i].lpos = Above(belt[i].lpos, route.Rise[i]);
            bool vertical=CanLift;
            for(int i=1;i<belt.Length;i++)
            {
                if(!route.Cells[i-1].Equals(route.Cells[i])) continue;
                int from=i-2;
                while(i<belt.Length && route.Cells[i-1].Equals(route.Cells[i]))i++;
                if(!vertical || from<0 || i>=belt.Length || !SnapLift(grid.Aux,belt,from,i))
                { refused=Math.Min(i,belt.Length-1); return belt; }
            }
            // Check real metres on the sphere. Equal grid steps at different
            // latitudes do not necessarily have equal horizontal lengths.
            for (int i = 1; i < belt.Length; i++)
            {
                if (route.Rise[i-1] == route.Rise[i]) continue;
                if (route.Cells[i-1].Equals(route.Cells[i]))
                {
                    if (!vertical || i<2 || i+1>=belt.Length ||
                        Maths.SphericalAngleAOBInRAD(belt[i-1].lpos,belt[i-2].lpos,belt[i].lpos)<2.5f ||
                        Maths.SphericalAngleAOBInRAD(belt[i].lpos,belt[i-1].lpos,belt[i+1].lpos)<2.5f) { refused=i; return belt; }
                    continue;
                }
                if (!vertical && Math.Abs(Maths.SphericalSlopeRatio(belt[i-1].lpos, belt[i].lpos)) > 0.8f) { refused=i; return belt; }
                if (i < 2 || i + 1 >= belt.Length || !Straight(belt[i-2], belt[i-1], belt[i]) ||
                    !Straight(belt[i-1], belt[i], belt[i+1])) { refused=i; return belt; }
            }
            return belt;
        }

        // The ground grid shifts sideways where the number of tiles around the
        // planet changes. A ramp across such a seam passes the grid search and
        // fails on the real positions. Name its raised cells, so that the next
        // search of the same grid stays away from them.
        private HashSet<Cell> refusedRise;
        private HashSet<Cell> refusedSlope;
        private Grid refusedOn;
        private void ForgetRefusals(Grid grid)
        {
            refusedOn=grid;
            refusedRise=new HashSet<Cell>();
            refusedSlope=new HashSet<Cell>();
        }
        // A flat bridge over the shift is legal. Close only the sloping cells first, and every
        // raised belt there only when that was not the cause.
        private bool AvoidRamp(ItemProto item, Grid grid, BeltRouting.HeightRoute route)
        {
            var cells=RefusedRamp(item,grid,route);
            return cells.Count(c=>refusedSlope.Add(c))>0 || cells.Count(c=>refusedRise.Add(c))>0;
        }
        // The rules of RaiseBelt for one ramp, asked while the search still can turn aside.
        private static Func<Cell,Cell,int,int,bool> RealRamp(Grid grid)
        {
            bool vertical=CanLift;
            return (start,forward,from,to)=>
            {
                int steps=LearnedPatterns.RampSteps, slope=Math.Max(from,to)*steps;
                Vector3 a=Vector3.zero, b=Vector3.zero;
                for (int k=-1;k<=slope+1;k++)
                {
                    int rise=k<=0 ? from*steps : to>0 ? Math.Min(k,slope) : Math.Max(0,slope-k);
                    var point=Above(grid.World(new Cell(start.X+forward.X*k,start.Y+forward.Y*k)),rise);
                    if (k>=1 && (!InLine(a,b,point) ||
                        !vertical && k<=slope && Math.Abs(Maths.SphericalSlopeRatio(b,point))>0.8f)) return false;
                    a=b; b=point;
                }
                return true;
            };
        }
        private static bool InLine(Vector3 a, Vector3 b, Vector3 c)
        {
            var up=b.normalized;
            return Vector3.Dot(Vector3.ProjectOnPlane(b-a,up).normalized,Vector3.ProjectOnPlane(c-b,up).normalized)>0.94f;
        }
        private static Cell[] RefusedRamp(ItemProto item, Grid grid, BeltRouting.HeightRoute route)
        {
            if (route.Cells == null || route.Cells.Length == 0) return new Cell[0];
            int refused;
            var belt = RaiseBelt(item, null, grid, route, out refused);
            if (refused < 0) return new Cell[0];
            int low = Math.Max(0, refused-2), high = Math.Min(belt.Length-1, refused+1);
            return Enumerable.Range(low, high-low+1).Where(k => route.Rise[k] > 0).Select(k => route.Cells[k]).ToArray();
        }

        // Match the game's slight tangential displacement on a vertical
        // section. Never coerce a different grid path to the desired sockets.
        private static bool SnapLift(PlanetAuxData aux,BuildPreview[] belt,int from,int to)
        {
            int count=to-from+1;
            var points=new Vector3[count+32];
            float slope=0f;
            int n=aux.SnapLineNonAlloc(belt[from].lpos,belt[to].lpos,0,false,true,points,true,ref slope,false);
            if(n!=count)return false;
            for(int j=0;j<count;j++)
                if(!((belt[from+j].lpos-points[j]).sqrMagnitude<=.0004f))return false;
            for(int j=0;j<count;j++)belt[from+j].lpos=belt[from+j].lpos2=points[j];
            return true;
        }

        private static bool Straight(BuildPreview a, BuildPreview b, BuildPreview c)
        {
            var up = b.lpos.normalized;
            var enter = Vector3.ProjectOnPlane(b.lpos - a.lpos, up).normalized;
            var exit = Vector3.ProjectOnPlane(c.lpos - b.lpos, up).normalized;
            return Vector3.Dot(enter, exit) > 0.94f;
        }

        // Existing labs and machines have fixed sockets. Preserve the arm
        // rate and check the whole bridge from the quoted drone position.
        private BuildPreview[] ConnectInlet(Grid grid, ItemProto belt, IEnumerable<ResearchPort.Endpoint> outputs,
            ResearchPort.Endpoint[] inputs, double rate, double armRate, Func<Cell,bool> clear,
            List<BuildPreview> pending, Vector3 stand, float reach, bool existing, bool requireFullRate,
            out ResearchPort.Route route)
        {
            var sources = outputs.ToArray();
            route = ResearchPort.Connect(sources, inputs, rate, armRate, clear);
            int levels = existing ? BeltLevels() : 0;
            if (levels > 0 && (route == null || route.Rate + 0.0001 < rate ||
                route.Cells.Length > route.Source.Tile.Distance(route.Lab.Tile) + 4))
            {
                var free = FreeAtHeight(grid, clear, pending, levels);
                Func<Cell,int,bool> open = (tile,z) => free(tile,z) && (z == 0 ||
                    (Above(grid.World(tile),z) - stand).sqrMagnitude <= reach * reach);
                var starts = sources.Where(p => clear(p.Tile)).OrderBy(p => p.Span).ToArray();
                var ends = inputs.Where(p => clear(p.Tile)).OrderBy(p => p.Span).ToArray();
                if (starts.Length == 0 || ends.Length == 0) return null;
                var speeds = starts.Concat(ends).Select(p => p.Span == 0 ? rate : Math.Min(rate,armRate/p.Span))
                    .Distinct().OrderByDescending(v => v);
                int budget = 1800;
                foreach (double speed in speeds)
                {
                    if (budget <= 0 || requireFullRate && speed + 0.0001 < rate ||
                        route != null && speed + 0.0001 < route.Rate) break;
                    var from = EligiblePorts(starts, speed, armRate);
                    var to = EligiblePorts(ends, speed, armRate);
                    if (from.Count == 0 || to.Count == 0) continue;
                    var profile = new BeltRouting.HeightRoute();
                    foreach (int step in BeltRouting.FindHeights(from.Keys, new BeltRouting.HeightGoals(to.Keys),
                        open, grid.Neighbors, levels, LearnedPatterns.CrossingLevel, LearnedPatterns.RampSteps, budget, profile, CanLift))
                        budget -= 12;
                    var cells = profile.Cells;
                    if (cells == null || cells.Length < 2 || cells.Length > 64 ||
                        route != null && speed <= route.Rate && cells.Length >= route.Cells.Length) continue;
                    var parts = MakeProfile(belt, null, grid, profile);
                    if (parts == null) continue;
                    int last = cells.Length - 1;
                    int firstDir = BeltRouting.Heading(cells[1].X - cells[0].X, cells[1].Y - cells[0].Y);
                    int lastDir = BeltRouting.Heading(cells[last].X - cells[last-1].X, cells[last].Y - cells[last-1].Y);
                    route = new ResearchPort.Route { Cells = cells, Rate = speed,
                        Source = from[new KeyValuePair<Cell,int>(cells[0],firstDir)],
                        Lab = to[new KeyValuePair<Cell,int>(cells[last],lastDir)] };
                    return parts;
                }
            }
            return route == null ? null : MakeBelt(belt, null, route.Cells, grid);
        }

        private static Dictionary<KeyValuePair<Cell,int>,ResearchPort.Endpoint> EligiblePorts(
            ResearchPort.Endpoint[] ports, double speed, double armRate)
        {
            var selected = new Dictionary<KeyValuePair<Cell,int>,ResearchPort.Endpoint>(BeltRouting.PortKeys);
            foreach (var port in ports)
            {
                if (port.Span > 0 && armRate / port.Span + 0.0001 < speed) continue;
                var key = new KeyValuePair<Cell,int>(port.Tile, port.Heading);
                if (!selected.ContainsKey(key)) selected.Add(key, port);
            }
            return selected;
        }

        // A new extractor need not share a drone stand with its consumer.
        // Reuse the normal vein/shoreline survey and reserve the selected
        // deposits only after a complete path has been found.
        private IEnumerable<int> ConnectExtraction(Grid grid, BuildPreview head, int item, double rate, long amount,
            List<BuildPreview> occupied, HashSet<int> used, Func<Cell,bool> open, BeltRouting.HeightGoals goals, RoutedFeed result)
        {
            ItemProto equipment;
            List<MinerSite> candidates;
            if (miner != null && HasOre(item))
            {
                equipment = miner;
                candidates = OreSites(grid, new Cell(-1, 0), head.lpos, item, rate, amount, used, head.lpos, 180f);
            }
            else if (oilExtractor != null && HasOil(item))
            {
                equipment = oilExtractor;
                candidates = OilSites(grid, item, rate, amount, used, head.lpos, 180f);
            }
            else if (waterPump != null && HasWater(item) &&
                ProductionSimulation.MiningPerMinute(waterPump.prefabDesc.minerPeriod, miningSpeed, 1) >= rate)
            {
                equipment = waterPump;
                candidates = WaterSites(grid, head.lpos, 90f, 31);
            }
            else yield break;

            var desc = equipment.prefabDesc;
            var ports = new Dictionary<KeyValuePair<Cell,int>,Func<BuildPreview[],BuildPreview[]>>(BeltRouting.PortKeys);
            foreach (var site in candidates.OrderBy(s => s.Distance).ThenByDescending(s => s.Reserve).Take(48))
            {
                yield return 0;
                if (desc.minerType != EMinerType.Water && !Dry(site.Position) ||
                    !FreeForFacility(site.Position, site.Rotation, desc, occupied)) continue;
                for (int i = 0; i < desc.portPoses.Length; i++)
                {
                    int slot = i;
                    var pose = desc.portPoses[slot];
                    Cell start;
                    int heading;
                    if (!grid.TryPort(site.Position + site.Rotation * pose.position, site.Rotation * pose.forward,
                        out start, out heading) || !open(start)) continue;
                    var key = new KeyValuePair<Cell,int>(start, heading);
                    if (ports.ContainsKey(key)) continue;
                    ports.Add(key, lane =>
                    {
                        var machine = Preview(equipment, site.Position, site.Rotation);
                        machine.parameters = site.Veins;
                        machine.paramCount = site.Veins.Length;
                        lane[0].input = machine;
                        lane[0].inputFromSlot = slot;
                        return new[] { machine }.Concat(lane).ToArray();
                    });
                }
            }
            foreach (var step in ConnectOverGround(grid, head, occupied, ports, open, goals, result)) yield return step;
        }

        private IEnumerable<int> ConnectOverGround(Grid grid, BuildPreview head, List<BuildPreview> occupied,
            IDictionary<KeyValuePair<Cell,int>,Func<BuildPreview[],BuildPreview[]>> ports,
            Func<Cell,bool> open, BeltRouting.HeightGoals goals, RoutedFeed result)
        {
            if (ports.Count == 0) yield break;
            var profile = new BeltRouting.HeightRoute();
            if (JointRouting)
            {
                int levels=BeltLevels();
                foreach (var slice in new BeltRouting.BridgeSearch { Ramp=RealRamp(grid) }.Steps(ports.Keys,goals,
                    FreeAtHeight(grid,open,occupied,levels),grid.Neighbors,levels,
                    LearnedPatterns.RampSteps,ExtendedRouting && DistantAttempts<=24 ? 24000 : 3200,profile)) yield return slice;
                if (levels!=BeltLevels()) profile.Cells=null;
            }
            if (profile.Cells==null && (!JointRouting || ExtendedRouting && DistantAttempts<=24 || ports.Keys.Any(k=>goals.Estimate(k.Key)<260)))
                foreach (var step in FindProfile(grid, occupied, open, ports.Keys, goals, ExtendedRouting && DistantAttempts<=24 ? 18000 : JointRouting ? 2500 : 12000, profile))
                    yield return step;
            // Point clearance does not prove that a swept curve and
            // its export sorter fit. Keep earlier lanes in the collision
            // test and try a height profile, then a different socket.
            for (int attempt=0;profile.Cells!=null && attempt<3;attempt++)
            {
                var path=profile.Cells;
                var parts=MakeProfile(head.item,head,grid,profile);
                int direction=path.Length==1 ? 0 :
                    BeltRouting.Heading(path[1].X-path[0].X,path[1].Y-path[0].Y);
                var key=new KeyValuePair<Cell,int>(path[0],direction);
                Func<BuildPreview[],BuildPreview[]> attach;
                var joined=parts!=null && ports.TryGetValue(key,out attach) ? attach(parts) : null;
                if (joined!=null && (!GravityRouting ||
                    LandingGround.Fits(planet.factory,joined.Concat(occupied).ToArray())))
                {
                    if (attempt>0) reroutedSpans++;
                    result.Parts=joined;
                    result.Height=profile.Rise.Max()/LearnedPatterns.RampSteps;
                    yield break;
                }
                if (!GravityRouting) yield break;
                rejectedSpans++;
                if (attempt==2) yield break;
                if (attempt==1 && (!ports.Remove(key) || ports.Count==0)) yield break;
                profile=new BeltRouting.HeightRoute();
                foreach (var step in FindProfile(grid,occupied,open,ports.Keys,goals,5000,profile))
                    yield return step;
            }
        }

        private IEnumerable<int> FindProfile(Grid grid, List<BuildPreview> occupied, Func<Cell,bool> open,
            IEnumerable<KeyValuePair<Cell,int>> starts, BeltRouting.HeightGoals goals, int limit, BeltRouting.HeightRoute path)
        {
            // Only a suspended height search depends on this rule. Discard
            // its clearance cache and frontier if research changes mid-search.
            for(int pauses=0;;)
            {
                int levels=BeltLevels();
                bool vertical=CanLift;
                foreach(int slice in BeltRouting.FindHeights(starts,goals,FreeAtHeight(grid,open,occupied,levels),grid.Neighbors,
                    levels,LearnedPatterns.CrossingLevel,LearnedPatterns.RampSteps,limit,path,vertical))
                {
                    if((++pauses&7)!=0) continue;
                    yield return slice;
                    if(vertical!=CanLift || levels!=BeltLevels()) break;
                }
                if(vertical==CanLift && levels==BeltLevels())yield break;
            }
        }
    }
}
