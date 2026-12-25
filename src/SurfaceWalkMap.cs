using System;
using System.Collections.Generic;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed class SurfaceWalkMap
    {
        internal delegate bool GroundProbe(Vector3 position, out Vector3 ground);

        internal sealed class Path
        {
            internal Vector3[] Points;
            internal float Length;
            internal bool ExitingOverlap;
            internal float FlightAltitude;
            internal double FlightSeconds;
        }

        private const float ProbeStep = 0.45f;
        internal bool DirectBody;
        private readonly float mapStep;
        private readonly bool wide;
        private static readonly Cell Origin = new Cell(0, 0);
        private readonly float radius;
        private readonly GroundProbe probe;
        private readonly Vector3 from, up, east, north;
        private readonly Dictionary<Cell, Vector3> ground = new Dictionary<Cell, Vector3>();
        private readonly HashSet<Cell> blocked = new HashSet<Cell>();
        private readonly Dictionary<Edge, bool> edges = new Dictionary<Edge, bool>();
        private readonly Dictionary<Vector3, bool> linesFromOrigin = new Dictionary<Vector3, bool>();
        private readonly Dictionary<Vector3, float> walkedLengths = new Dictionary<Vector3, float>();
        private readonly Dictionary<Edge, bool> shortcuts = new Dictionary<Edge, bool>();
        private WalkRouting.Workspace search;
        private long surveyTick = -1;
        private WorkSurvey workSurvey;

        private struct Edge : IEquatable<Edge>
        {
            private readonly Cell first, last;

            internal Edge(Cell first, Cell last) { this.first = first; this.last = last; }
            internal static Edge Undirected(Cell a, Cell b)
            {
                return a.X < b.X || (a.X == b.X && a.Y < b.Y) ? new Edge(a, b) : new Edge(b, a);
            }
            public bool Equals(Edge other) { return first.Equals(other.first) && last.Equals(other.last); }
            public override bool Equals(object other) { return other is Edge && Equals((Edge)other); }
            public override int GetHashCode() { return unchecked(first.GetHashCode() * 1000033 ^ last.GetHashCode()); }
        }

        // A depot quote or a time-sliced construction survey can compare many
        // layouts on the same surface. Recheck the reach of each layout separately.
        internal void BeginWorkSurvey() { workSurvey = new WorkSurvey(this); }

        private sealed class WorkSurvey
        {
            private readonly SurfaceWalkMap map;
            // Repeated A* walks touch the same small neighbourhood. Cache the
            // actual result of each ground check and each of the eight edges.
            // The map dictionaries remain authoritative for distant cells,
            // for the reachability flood and when starting another survey.
            private readonly int[][] flags=new int[256][];
            internal int[] Row(Cell cell)
            {
                int x=cell.X+128,y=cell.Y+128;
                if ((uint)(x|y)>=256) return null;
                return flags[y] ?? (flags[y]=new int[256]);
            }
            internal readonly Dictionary<Vector3, Path> Paths = new Dictionary<Vector3, Path>();
            internal readonly Dictionary<Tuple<Vector3,float,float>,Path> Pickups =
                new Dictionary<Tuple<Vector3,float,float>,Path>();
            internal readonly Dictionary<Vector3, Approach> Transfers = new Dictionary<Vector3, Approach>();
            internal readonly Dictionary<Tuple<Vector3, float, bool>, List<Vector3>> Stands =
                new Dictionary<Tuple<Vector3, float, bool>, List<Vector3>>();
            internal readonly WalkRouting.Batch Batch = RouteOptions.Active && RouteOptions.SharedWalk
                ? new WalkRouting.Batch() : null;
            internal int Misses;
            private int west, east, south, north;
            // Bits 0..19 describe terrain and terrain edges in this survey.
            // Carry a flood generation in the high bits so changing the
            // search bounds leaves all terrain and edge results intact.
            private const int TerrainMask = (1 << 20) - 1;
            private int reached;
            private readonly HashSet<Cell> farReached = new HashSet<Cell>();
            private readonly Queue<Cell> frontier = new Queue<Cell>();

            internal WorkSurvey(SurfaceWalkMap map) { this.map = map; }

            private bool Seen(Cell point)
            {
                var row = Row(point);
                return row == null ? farReached.Contains(point) : (row[point.X + 128] & ~TerrainMask) == reached;
            }

            private void Visit(Cell point)
            {
                var row = Row(point);
                if (row == null) farReached.Add(point);
                else row[point.X + 128] = (row[point.X + 128] & TerrainMask) | reached;
                frontier.Enqueue(point);
            }

            private void Restart()
            {
                reached = unchecked(reached + (1 << 20));
                if (reached == 0)
                {
                    foreach (var row in flags)
                        if (row != null)
                            for (int i = 0; i < row.Length; i++) row[i] &= TerrainMask;
                    reached = 1 << 20;
                }
                farReached.Clear();
                frontier.Clear();
                Visit(Origin);
            }

            // A* treats the destination's exact position specially, even when the centre
            // of its cell is blocked (including diagonal corner checks). Every route
            // must first reach an ordinary cell in its 3x3 neighbourhood. Flood a superset
            // of the search rectangle once; only a proved disconnection can skip A*.
            internal bool? MayReach(Cell goal, int left, int right, int bottom, int top, int budget)
            {
                if (Misses < 3) return true;
                if (reached == 0 || left < west || right > east || bottom < south || top > north)
                {
                    const int padding = 20;
                    west = left - padding; east = right + padding;
                    south = bottom - padding; north = top + padding;
                    Restart();
                }
                if (Touches(goal)) return true;
                while (frontier.Count != 0)
                {
                    if (budget-- <= 0) return null;
                    var current = frontier.Dequeue();
                    bool touches = false;
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            var next = new Cell(current.X + dx, current.Y + dy);
                            if (next.X < west || next.X > east || next.Y < south || next.Y > north ||
                                Seen(next) || !map.DryCell(next)) continue;
                            if (dx != 0 && dy != 0 && (!map.DryCell(new Cell(next.X, current.Y)) ||
                                !map.DryCell(new Cell(current.X, next.Y)))) continue;
                            // Exclude only edges already proved impassable by this scan.
                            // Unknown segments stay open, so this is still a superset of A*.
                            bool open;
                            if (map.edges.TryGetValue(Edge.Undirected(current, next), out open) && !open) continue;
                            Visit(next);
                            if (Math.Abs(next.X - goal.X) <= 1 && Math.Abs(next.Y - goal.Y) <= 1) touches = true;
                        }
                    if (touches) return true;
                }
                return false;
            }

            private bool Touches(Cell goal)
            {
                for (int x = goal.X - 1; x <= goal.X + 1; x++)
                    for (int y = goal.Y - 1; y <= goal.Y + 1; y++)
                        if (Seen(new Cell(x, y))) return true;
                return false;
            }
        }

        internal SurfaceWalkMap(float radius, Vector3 from, GroundProbe probe, float mapStep = 3f, bool wide = false)
        {
            this.radius = radius;
            this.mapStep = mapStep;
            this.wide = wide;
            this.probe = probe;
            this.from = from;
            up = from.normalized;
            east = Vector3.Cross(Vector3.up, up).normalized;
            if (east.sqrMagnitude < 0.1f)
                east = Vector3.Cross(Vector3.forward, up).normalized;
            north = Vector3.Cross(up, east).normalized;
            ground.Add(Origin, from);
        }

        internal Path Find(Vector3 to)
        {
            return workSurvey == null ? FindRoute(to, false) : SurveyPath(to);
        }

        // A stand reached from a different grid can become an isolated origin.
        // Only use a finer grid when the normal one cannot leave a small area.
        // Both searches check all the same terrain and collision segments.
        internal Path LeavePocket()
        {
            Vector3 origin;
            if (!probe(from, out origin))
                return ExitOverlap(radius, from, from + north, probe);
            if (NearbyExit() != null) return null;
            var fine = new SurfaceWalkMap(radius, from, probe, 1f);
            return fine.NearbyExit();
        }

        // A local back-up before giving up a pickup. Unlike an approach to a
        // fixed target, any reachable patch with room for a turn is useful.
        internal Path BackUp(Vector3 blockedTarget,int attempt)
        {
            Vector3 groundAtStart;
            if(!probe(from,out groundAtStart)) return ExitOverlap(radius,from,2*from-blockedTarget,probe);
            Vector3 reverse=Vector3.ProjectOnPlane(from-blockedTarget,up).normalized;
            if(reverse.sqrMagnitude<0.1f) reverse=north;
            for(int i=0;i<12;i++)
            {
                int turn=i==0 ? 0 : ((i+1)/2)*(i%2==0 ? 1 : -1);
                Vector3 along=Quaternion.AngleAxis(30f*turn+90f*(attempt%4),up)*reverse;
                Vector3 end;
                if(!probe(from+along*6f,out end) || (end-from).sqrMagnitude<16 ||
                    !SegmentOpen(radius,probe,from,end)) continue;
                return new Path{Points=new[]{end},Length=ArcLength(radius,from,end)};
            }
            return LeavePocket();
        }

        private Path NearbyExit()
        {
            var seen = new HashSet<Cell> { Origin };
            var front = new Queue<Cell>();
            front.Enqueue(Origin);
            while (front.Count != 0 && seen.Count <= 700)
            {
                var current = front.Dequeue();
                for (int i = -1; i <= 1; i++)
                    for (int j = -1; j <= 1; j++)
                    {
                        var cell = new Cell(current.X + i, current.Y + j);
                        if (seen.Contains(cell) || !DryCell(cell) ||
                            i != 0 && j != 0 && (!DryCell(new Cell(current.X,cell.Y)) || !DryCell(new Cell(cell.X,current.Y))) ||
                            !EdgeOpen(current,cell)) continue;
                        seen.Add(cell);
                        if ((ground[cell] - from).sqrMagnitude >= 100)
                        {
                            var path = Find(ground[cell]);
                            if (path != null) return path;
                        }
                        else front.Enqueue(cell);
                    }
            }
            return null;
        }

        private Path FindRoute(Vector3 to, bool survey)
        {
            Path result = null;
            foreach (var step in RouteSteps(to, survey, false, path => result = path)) { }
            return result;
        }

        private IEnumerable<int> RouteSteps(Vector3 to, bool survey, bool sliced, Action<Path> accept)
        {
            Vector3 end;
            if (!probe(to, out end))
                yield break;
            float distance = ArcLength(radius, from, end);
            if (DirectBody || (survey ? LineFromOrigin(end) : SegmentOpen(radius, probe, from, end)))
            {
                accept(new Path { Points = new[] { end }, Length = distance });
                yield break;
            }
            var goal = Project(end, distance);
            if (goal.Equals(Origin))
                yield break;

            int steps = Math.Max(Math.Abs(goal.X), Math.Abs(goal.Y));
            int margin = wide ? 32 : Math.Min(32, Math.Max(9, steps + 3));
            int west = Math.Min(0, goal.X) - margin, eastBound = Math.Max(0, goal.X) + margin;
            int south = Math.Min(0, goal.Y) - margin, northBound = Math.Max(0, goal.Y) + margin;
            int limit = Math.Min(4500, (eastBound - west + 1) * (northBound - south + 1));
            if (survey && workSurvey != null)
            {
                bool? reachable;
                while (!(reachable = workSurvey.MayReach(goal, west, eastBound, south, northBound,
                    sliced ? 96 : int.MaxValue)).HasValue) yield return 0;
                if (!reachable.Value) yield break;
            }
            Func<Cell, Vector3> position = cell => cell.Equals(goal) ? end : ground[cell];
            Func<Cell,bool> open = cell => cell.Equals(goal) ||
                (cell.X >= west && cell.X <= eastBound && cell.Y >= south && cell.Y <= northBound && DryCell(cell));
            Cell[] cells=null;
            var owner=survey ? workSurvey : null;
            foreach (var step in VerifiedRoute(goal,open,null,end,limit,sliced,route=>cells=route,
                owner==null ? null : owner.Batch,
                c=>c.X>=west && c.X<=eastBound && c.Y>=south && c.Y<=northBound))
            {
                yield return step;
                if (owner!=null && owner!=workSurvey) yield break;
            }
            if (cells == null)
            {
                if (survey && workSurvey != null) workSurvey.Misses++;
                yield break;
            }

            foreach (var step in BuildPathSteps(cells, position, survey, sliced, accept)) yield return step;
        }

        private Cell Project(Vector3 point, float distance)
        {
            Vector3 tangent = Vector3.ProjectOnPlane(point.normalized, up).normalized * (distance / mapStep);
            return new Cell(Mathf.RoundToInt(Vector3.Dot(tangent, east)), Mathf.RoundToInt(Vector3.Dot(tangent, north)));
        }

        private IEnumerable<int> BuildPathSteps(Cell[] cells, Func<Cell, Vector3> position, bool survey, bool sliced,
            Action<Path> accept)
        {
            var waypoints = new List<Vector3>();
            float length = 0;
            for (int i = 0; i < cells.Length - 1;)
            {
                int next = Math.Min(cells.Length - 1, i + 8);
                while (next > i + 1 && !(survey && next < cells.Length - 1
                    ? ShortcutOpen(cells[i], cells[next])
                    : SegmentOpen(radius, probe, position(cells[i]), position(cells[next]))))
                {
                    next--;
                    if (sliced) yield return 0;
                }
                Vector3 point = position(cells[next]);
                length += ArcLength(radius, position(cells[i]), point);
                waypoints.Add(point);
                i = next;
                if (sliced) yield return 0;
            }
            accept(new Path { Points = waypoints.ToArray(), Length = length });
        }

        private bool LineFromOrigin(Vector3 to)
        {
            if(DirectBody) return true;
            bool open;
            if (!linesFromOrigin.TryGetValue(to, out open))
                linesFromOrigin.Add(to, open = SegmentOpen(radius, probe, from, to));
            return open;
        }

        private bool ShortcutOpen(Cell first, Cell last)
        {
            var key = new Edge(first, last);
            bool open;
            if (!shortcuts.TryGetValue(key, out open))
                shortcuts.Add(key, open = SegmentOpen(radius, probe, ground[first], ground[last]));
            return open;
        }

        private struct PickupStand
        {
            internal Cell Cell;
            internal Vector3 Position;
        }

        // One depot can have several valid interaction points. Search the ordinary
        // grid once and test the exact final segment from adjacent cells. A blocked
        // centre is never treated as an open cell on the way to another stand.
        internal Path FindPickup(Vector3 facility, float preferred, float range = 0)
        {
            Path result = null;
            foreach (var step in PickupSteps(facility, preferred, range, false, route => result = route)) { }
            return result;
        }

        internal IEnumerable<int> PickupSteps(Vector3 facility, float preferred, float range, bool sliced, Action<Path> accept)
        {
            RefreshTick();
            var survey=workSurvey;
            var key=survey==null ? null : Tuple.Create(facility,preferred,range);
            Path route=null;
            if(survey==null || !survey.Pickups.TryGetValue(key,out route))
            {
                foreach(int step in SearchPickup(facility,preferred,range,sliced,p=>route=p))
                    yield return step;
                // Publish only a completed search. Canceled slices must leave
                // no negative result for the next visit to the same depot.
                if(survey!=null && survey==workSurvey && survey.Pickups.Count<256)
                    survey.Pickups[key]=route;
            }
            if(route!=null) accept(route);
        }

        private IEnumerable<int> SearchPickup(Vector3 facility, float preferred, float range, bool sliced, Action<Path> accept)
        {
            var stands = new List<Vector3>(CandidateStands(facility, preferred, false));
            if (range > 0) stands.RemoveAll(p => (p - facility).sqrMagnitude > range * range);
            stands.Sort((a,b) => (a - from).sqrMagnitude.CompareTo((b - from).sqrMagnitude));
            foreach (var point in stands)
            {
                if (LineFromOrigin(point))
                {
                    accept(new Path { Points = new[] { point }, Length = ArcLength(radius, from, point) });
                    yield break;
                }
                if (sliced) yield return 0;
            }
            if (range > 0)
                foreach (var point in CandidateStands(facility,range,true))
                    if ((point - facility).sqrMagnitude <= range * range)
                    {
                        if (LineFromOrigin(point))
                        {
                            accept(new Path { Points = new[] { point }, Length = ArcLength(radius, from, point) });
                            yield break;
                        }
                        if (!stands.Contains(point)) stands.Add(point);
                        if (sliced) yield return 0;
                    }
            // Discrete approach rings can all fall inside a dense building cluster.
            // Only probe its outer rim on failure, still inside the real pickup range.
            if (range > 0 && stands.Count == 0)
            {
                var normal = facility.normalized;
                var toward = Vector3.ProjectOnPlane(from - facility, normal).normalized;
                if (toward.sqrMagnitude < .1f) toward = Maths.SphericalRotation(normal,0).Forward();
                for (int i = 0; i < 24; i++)
                {
                    Vector3 rim;
                    var ray = Quaternion.AngleAxis(i * 15, normal) * toward;
                    if (probe(facility + ray * (range * .975f), out rim) &&
                        (rim - facility).sqrMagnitude <= range * range)
                    {
                        if (LineFromOrigin(rim))
                        {
                            accept(new Path { Points = new[] { rim }, Length = ArcLength(radius, from, rim) });
                            yield break;
                        }
                        stands.Add(rim);
                    }
                    if (sliced) yield return 0;
                }
            }
            if (stands.Count == 0) yield break;

            var adjacent = new Dictionary<Cell,List<PickupStand>>();
            int west = 0, right = 0, south = 0, top = 0;
            foreach (var point in stands)
            {
                var goal = Project(point, ArcLength(radius, from, point));
                west = Math.Min(west, goal.X); right = Math.Max(right, goal.X);
                south = Math.Min(south, goal.Y); top = Math.Max(top, goal.Y);
                for (int x = goal.X - 1; x <= goal.X + 1; x++)
                    for (int y = goal.Y - 1; y <= goal.Y + 1; y++)
                    {
                        var near = new Cell(x,y);
                        List<PickupStand> list;
                        if (!adjacent.TryGetValue(near, out list))
                            adjacent.Add(near, list = new List<PickupStand>());
                        list.Add(new PickupStand { Cell = goal, Position = point });
                    }
            }
            int steps = Math.Max(Math.Max(right,-west), Math.Max(top,-south));
            int margin = wide ? 32 : Math.Min(32, Math.Max(9, steps + 3));
            Vector3 landing = Vector3.zero;
            Func<Cell,bool> reached = cell =>
            {
                // A validated grid point can itself serve as a stand on a narrow shore.
                if (range > 0 && (ground[cell] - facility).sqrMagnitude <= range * range)
                {
                    landing = ground[cell];
                    return true;
                }
                List<PickupStand> options;
                if (!adjacent.TryGetValue(cell, out options)) return false;
                foreach (var option in options)
                {
                    if (option.Cell.X != cell.X && option.Cell.Y != cell.Y &&
                        (!DryCell(new Cell(option.Cell.X,cell.Y)) || !DryCell(new Cell(cell.X,option.Cell.Y)))) continue;
                    if (!SegmentOpen(radius,probe,ground[cell],option.Position)) continue;
                    landing = option.Position;
                    return true;
                }
                return false;
            };
            var center = Project(facility, ArcLength(radius,from,facility));
            Func<Cell,bool> open = cell =>
                cell.X >= west - margin && cell.X <= right + margin && cell.Y >= south - margin &&
                cell.Y <= top + margin && DryCell(cell);
            Cell[] cells=null;
            foreach (var step in VerifiedRoute(center,open,reached,Vector3.zero,4500,sliced,route=>cells=route)) yield return step;
            if (cells==null) yield break;

            var last = ground[cells[cells.Length - 1]];
            Path result = null;
            foreach (var step in BuildPathSteps(cells, c => ground[c], true, sliced, path => result = path)) yield return step;
            if ((last - landing).sqrMagnitude >= 0.0001f || cells.Length == 1)
            {
                Array.Resize(ref result.Points, result.Points.Length + 1);
                result.Points[result.Points.Length - 1] = landing;
                result.Length += ArcLength(radius, last, landing);
            }
            accept(result);
        }

        // A narrow isthmus can fall between every 1.5 m sample. Only refine
        // failed local deliveries and accept a reachable point in the pickup
        // disk. Both the graph edges and any later shortcuts are validated.
        internal IEnumerable<int> ShorePickup(Vector3 facility,float reach,DetourPlan result)
        {
            float distance=ArcLength(radius,from,facility);
            if(result.Route!=null || reach<=0 || distance>112f) yield break;
            // A short chord can span a bay. A larger, coarser graph explores
            // both shores beyond the fine grid without increasing its density.
            foreach(float stride in new[]{1f,5f})
            {
                yield return 0;
                var grid=new SurfaceWalkMap(radius,from,probe,stride);
                foreach(var step in grid.ReachDisk(facility,distance,reach,stride==1f?64:72,result)) yield return step;
                if(result.Route!=null) yield break;
            }
        }

        private IEnumerable<int> ReachDisk(Vector3 facility,float distance,float reach,int margin,DetourPlan result)
        {
            BeginWorkSurvey();
            var goal=Project(facility,distance);
            int west=Math.Min(0,goal.X)-margin,eastEnd=Math.Max(0,goal.X)+margin;
            int south=Math.Min(0,goal.Y)-margin,northEnd=Math.Max(0,goal.Y)+margin;
            float max=radius*2.6f/mapStep;
            Func<Cell,bool> open=c=> c.X>=west && c.X<=eastEnd && c.Y>=south && c.Y<=northEnd &&
                c.X*c.X+c.Y*c.Y<=max*max && DryCell(c);
            Func<Cell,bool> reached=c=>(ground[c]-facility).sqrMagnitude<=reach*reach;
            Cell[] cells=null;
            foreach(var step in VerifiedRoute(goal,open,reached,Vector3.zero,11520,true,path=>cells=path))
                yield return step;
            if(cells==null || cells.Length<2) yield break;
            foreach(var step in BuildPathSteps(cells,c=>ground[c],true,true,path=>result.Route=path))
                yield return step;
        }

        internal static Vector3 BlockedAhead(Vector3 from, Vector3 toward)
        {
            Vector3 forward = Vector3.ProjectOnPlane(toward - from, from.normalized).normalized;
            return (from + forward * 2.65f).normalized * from.magnitude;
        }

        internal static Path Detour(float radius, Vector3 from, Vector3 target, GroundProbe probe, List<Vector3> blockedAhead,
            float approachRadius = 0, bool wide = false, Func<Vector3, bool> canWork = null, float pickupRange = 0)
        {
            var result = new DetourPlan();
            foreach (var step in DetourSteps(radius, from, target, probe, blockedAhead, approachRadius, wide, canWork,
                pickupRange, result, false, true)) { }
            return result.Route;
        }

        internal sealed class DetourPlan
        {
            internal Path Route;
        }

        // Every candidate has its own workspace. A suspended recovery never
        // shares the mutable frontier with another builder or a pickup quote.
        internal static IEnumerable<int> DetourSteps(float radius, Vector3 from, Vector3 target, GroundProbe probe,
            List<Vector3> blockedAhead, float approachRadius, bool wide, Func<Vector3, bool> canWork,
            float pickupRange, DetourPlan result, bool sliced, bool exploreExits)
        {
            result.Route = null;
            var obstacles = new Vector3[blockedAhead.Count];
            for (int i = 0; i < obstacles.Length; i++) obstacles[i] = blockedAhead[i].normalized * radius;
            GroundProbe avoid = (Vector3 position, out Vector3 ground) =>
            {
                if (!probe(position, out ground)) return false;
                if (obstacles.Length == 0) return true;
                var here = ground.normalized * radius;
                foreach (Vector3 obstacle in obstacles)
                    if ((obstacle - here).sqrMagnitude < 1.95f * 1.95f)
                        return false;
                return true;
            };
            // A route planned on the ordinary 3 m lattice can enter a narrow passage from one
            // direction but miss its return edge. Recover on a finer lattice after an obstruction.
            foreach (var grid in DetourGrids(radius, from, target, avoid, obstacles.Length == 0, wide, exploreExits))
            {
                if (sliced) yield return 0;
                grid.BeginWorkSurvey();
                foreach (var step in grid.ConnectSteps(target, approachRadius, canWork, pickupRange, result, sliced))
                    yield return step;
                var rest = result.Route;
                if (rest == null) continue;
                if (!grid.from.Equals(from))
                {
                    Vector3 ground;
                    Vector3[] points = new Vector3[rest.Points.Length + 1];
                    points[0] = grid.from;
                    rest.Points.CopyTo(points, 1);
                    result.Route = new Path { Points = points, Length = ArcLength(radius, from, grid.from) + rest.Length,
                        ExitingOverlap = !avoid(from, out ground) };
                }
                yield break;
            }
        }

        private static IEnumerable<SurfaceWalkMap> DetourGrids(float radius, Vector3 from, Vector3 target,
            GroundProbe avoid, bool ordinary, bool wide, bool exploreExits)
        {
            if (wide) yield return new SurfaceWalkMap(radius, from, avoid, 6f, true);
            if (ordinary) yield return new SurfaceWalkMap(radius, from, avoid);
            yield return new SurfaceWalkMap(radius, from, avoid, 1.5f);
            if (!wide) yield return new SurfaceWalkMap(radius, from, avoid, 6f, true);
            if (!exploreExits) yield break;
            Vector3 startGround;
            bool overlapping = !avoid(from, out startGround);
            // Between a building and a vein the first open heading can fall between lattice edges.
            // Leave that pocket before searching the ordinary walking grid.
            foreach (Vector3 exit in Exits(radius, from, target, avoid, overlapping))
            {
                yield return new SurfaceWalkMap(radius, exit, avoid, 1.5f);
                if (wide) yield return new SurfaceWalkMap(radius, exit, avoid, 6f, true);
            }
        }

        private static IEnumerable<Vector3> Exits(float radius, Vector3 from, Vector3 target, GroundProbe probe, bool overlapping)
        {
            Vector3 forward = Vector3.ProjectOnPlane(target - from, from.normalized).normalized;
            if (forward.sqrMagnitude < 0.1f) forward = Maths.SphericalRotation(from, 0).Forward();
            for (int i = 0; i < 16; i++)
            {
                Vector3 direction = Quaternion.AngleAxis(90 + 22.5f * i, from.normalized) * forward;
                Vector3 near, exit;
                if ((probe(from + 1.35f * direction, out near) || overlapping && probe(from + 2.25f * direction, out near)) &&
                    probe(from + 3f * direction, out exit) && SegmentOpen(radius, probe, overlapping ? near : from, exit))
                    yield return exit;
            }
        }

        internal static Path ExitOverlap(float radius, Vector3 from, Vector3 toward, GroundProbe probe)
        {
            foreach (Vector3 exit in Exits(radius, from, toward, probe, true))
                return new Path { Points = new[] { exit }, Length = ArcLength(radius, from, exit), ExitingOverlap = true };
            return null;
        }

        private IEnumerable<int> ConnectSteps(Vector3 target, float approachRadius, Func<Vector3, bool> canWork,
            float pickupRange, DetourPlan result, bool sliced)
        {
            if (pickupRange > 0)
            {
                foreach (var step in PickupSteps(target, approachRadius, pickupRange, sliced, path => result.Route = path))
                    yield return step;
                yield break;
            }
            if (canWork != null)
            {
                foreach (var stand in WorkStands(target, approachRadius, canWork))
                {
                    foreach (var step in RouteSteps(stand, true, sliced, path => result.Route = path)) yield return step;
                    if (result.Route != null) yield break;
                    if (sliced) yield return 0;
                }
                yield break;
            }
            if (approachRadius <= 0)
            {
                foreach (var step in RouteSteps(target, true, sliced, path => result.Route = path)) yield return step;
                if (result.Route != null) yield break;
            }
            var approach = new Approach();
            foreach (var step in AssessApproach(target, approachRadius > 0 ? approachRadius : 1.9f, null, approach, sliced))
                yield return step;
            if (approach.Stand.sqrMagnitude > 0) result.Route = SurveyPath(approach.Stand);
        }

        internal Path FindInteraction(Vector3 target, float preferredDistance, float range)
        {
            var path = FindWorkArea(target, range, p => (p - target).sqrMagnitude <= range * range);
            return path ?? Detour(radius, from, target, probe, new List<Vector3>(), preferredDistance);
        }

        private bool DryCell(Cell cell)
        {
            if (workSurvey!=null)
            {
                var row=workSurvey.Row(cell);
                if (row!=null)
                {
                    int index=cell.X+128;
                    if ((row[index]&1)==0) row[index]|=ReadCell(cell) ? 3 : 1;
                    return (row[index]&2)!=0;
                }
            }
            return ReadCell(cell);
        }

        private bool ReadCell(Cell cell)
        {
            if (ground.ContainsKey(cell))
                return true;
            if (blocked.Contains(cell))
                return false;
            Vector3 tangent = mapStep * (east * cell.X + north * cell.Y);
            float angle = tangent.magnitude / radius;
            Vector3 position = up * Mathf.Cos(angle) + tangent.normalized * Mathf.Sin(angle);
            Vector3 point;
            if (!probe(position, out point))
            {
                blocked.Add(cell);
                return false;
            }
            ground.Add(cell, point);
            return true;
        }

        private bool EdgeOpen(Cell a, Cell b)
        {
            if (workSurvey!=null && Math.Abs(b.X-a.X)<=1 && Math.Abs(b.Y-a.Y)<=1)
            {
                var row=workSurvey.Row(a);
                if (row!=null)
                {
                    int key=4+(b.X-a.X)+3*(b.Y-a.Y);
                    int bit=1<<(2+key*2),index=a.X+128;
                    if ((row[index]&bit)!=0) return (row[index]&(bit<<1))!=0;
                    int flags=ReadEdge(a,b) ? 3 : 1;
                    row[index]|=flags*bit;
                    var reverse=workSurvey.Row(b);
                    if (reverse!=null) reverse[b.X+128]|=flags<<(2+(8-key)*2);
                    return flags==3;
                }
            }
            return ReadEdge(a,b);
        }

        private bool ReadEdge(Cell a, Cell b)
        {
            var edge = Edge.Undirected(a, b);
            bool open;
            if (!edges.TryGetValue(edge, out open))
                edges.Add(edge, open = SegmentOpen(radius, probe, ground[a], ground[b]));
            return open;
        }

        // LazySP with whole-path verification and a bounded fallback to eager A*.
        // A single off-grid endpoint is not the centre of its cell. Its final
        // edge must be checked at the actual destination, never shared.
        private IEnumerable<int> VerifiedRoute(Cell goal,Func<Cell,bool> open,Func<Cell,bool> reached,
            Vector3 end,int limit,bool sliced,Action<Cell[]> accept,WalkRouting.Batch batch=null,Func<Cell,bool> bounds=null)
        {
            var workspace=search ?? new WalkRouting.Workspace();
            search=null;
            try
            {
                foreach (int step in Replay(goal,open,reached,end,limit,sliced,accept,batch,bounds,workspace))
                    yield return step;
            }
            finally { if (search==null) search=workspace; }
        }

        private IEnumerable<int> Replay(Cell goal,Func<Cell,bool> open,Func<Cell,bool> reached,
            Vector3 end,int limit,bool sliced,Action<Cell[]> accept,WalkRouting.Batch batch,Func<Cell,bool> bounds,
            WalkRouting.Workspace workspace)
        {
            bool exact=false;
            Func<Cell,Cell,bool> valid=(a,b)=>reached==null && b.Equals(goal)
                ? SegmentOpen(radius,probe,ground[a],end)
                : exact ? EdgeOpen(a,b) : PossiblyOpen(a,b);
            for (int attempt=0; ; attempt++)
            {
                exact=attempt>=4;
                var route=new WalkRouting.Search(Origin,goal,open,valid,limit,workspace,reached,false,batch,bounds,exact);
                while (!route.Advance(sliced ? 256 : int.MaxValue)) yield return 0;
                var cells=route.Path;
                if (cells==null)
                {
                    if (!exact && workspace.Count>0) { attempt=3; continue; }
                    yield break;
                }
                bool verified=true;
                if (!exact)
                    for (int i=1;i<cells.Length-(reached==null?1:0);i++)
                    {
                        if (!EdgeOpen(cells[i-1],cells[i])) verified=false;
                        if (sliced && i%16==0) yield return 0;
                    }
                if (verified) { accept(cells); yield break; }
                if (sliced) yield return 0;
            }
        }

        private bool PossiblyOpen(Cell a, Cell b)
        {
            bool open;
            return !edges.TryGetValue(Edge.Undirected(a,b),out open) || open;
        }

        private void RefreshTick()
        {
            // Rotations test the same stands and nearby routes share most of their walking segments.
            // Explicit construction surveys own a single terrain snapshot over
            // several frames. Other callers reuse only within this game tick.
            long tick = GameMain.gameTick;
            if (surveyTick != tick && workSurvey == null)
            {
                linesFromOrigin.Clear();
                walkedLengths.Clear();
                shortcuts.Clear();
                surveyTick = tick;
            }
        }

        // Stock forecasting only needs proof that one stand is accessible.
        // Route ranking and the final live movement check still use TryApproach.
        internal bool HasApproach(Vector3 facility, float distance)
        {
            if (AutomationActor.IsCompanion) return FindPickup(facility, distance) != null;
            RefreshTick();
            var candidates = CandidateStands(facility, distance, false);
            foreach (var point in candidates)
                if (LineFromOrigin(point)) return true;
            foreach (var point in candidates)
                if (SurveyPath(point) != null) return true;
            return false;
        }

        private Path SurveyPath(Vector3 point)
        {
            if (workSurvey == null) return FindRoute(point, true);
            Path route;
            if (!workSurvey.Paths.TryGetValue(point, out route))
                workSurvey.Paths.Add(point, route = FindRoute(point, true));
            return route;
        }

        internal bool TryApproach(Vector3 facility, float distance, out Vector3 stand, out float walkLength,
            Func<Vector3, bool> allowed = null)
        {
            var result = new Approach();
            foreach (var step in AssessApproach(facility, distance, allowed, result, false)) { }
            stand = result.Stand;
            walkLength = result.Length;
            return stand.sqrMagnitude > 0;
        }

        internal sealed class Approach
        {
            internal Vector3 Stand;
            internal float Length = float.PositiveInfinity;
        }

        // Relay sizing needs one walkable stop, not a separate optimal path to every side.
        // Cache only a completed quote in the construction survey that owns this map.
        internal IEnumerable<int> AssessTransfer(Vector3 facility, Approach result, bool sliced)
        {
            Approach quote;
            if (workSurvey == null || !workSurvey.Transfers.TryGetValue(facility, out quote))
            {
                quote = new Approach();
                foreach (var step in PickupSteps(facility, 4f, 0, sliced, path =>
                {
                    quote.Stand = path.Points[path.Points.Length - 1];
                    quote.Length = path.Length;
                })) yield return step;
                if (workSurvey != null) workSurvey.Transfers[facility] = quote;
            }
            result.Stand = quote.Stand;
            result.Length = quote.Length;
        }

        internal IEnumerable<int> AssessApproach(Vector3 facility, float distance, Func<Vector3, bool> allowed,
            Approach result, bool sliced)
        {
            RefreshTick();
            var candidates = new List<Vector3>();
            foreach (Vector3 ground in CandidateStands(facility, distance, false))
            {
                if (allowed != null && !allowed(ground)) continue;
                candidates.Add(ground);
                float length = ArcLength(radius, from, ground);
                if (length < result.Length && LineFromOrigin(ground))
                {
                    result.Stand = ground;
                    result.Length = length;
                }
                if (sliced) yield return 0;
            }
            foreach (var step in RouteBatch(candidates,sliced,result)) yield return step;
        }

        private IEnumerable<int> RouteBatch(List<Vector3> candidates,bool sliced,Approach result)
        {
            var owner=workSurvey;
            foreach (Vector3 ground in candidates)
            {
                if (owner!=workSurvey) yield break;
                if (ArcLength(radius, from, ground) >= result.Length)
                    continue;
                float length;
                if (!walkedLengths.TryGetValue(ground, out length))
                {
                    Path route;
                    if (!sliced || workSurvey == null) route = SurveyPath(ground);
                    else if (!workSurvey.Paths.TryGetValue(ground, out route))
                    {
                        foreach (var step in RouteSteps(ground, true, true, path => route = path)) yield return 0;
                        if (owner!=workSurvey) yield break;
                        owner.Paths[ground]=route;
                    }
                    walkedLengths[ground]=length=route==null ? float.PositiveInfinity : route.Length;
                }
                if (length < result.Length)
                {
                    result.Stand = ground;
                    result.Length = length;
                }
                if (sliced) yield return 0;
            }
        }

        private List<Vector3> WorkStands(Vector3 center, float reach, Func<Vector3, bool> canWork)
        {
            var candidates = new List<Vector3>();
            foreach (var ground in CandidateStands(center, reach, true))
                if (canWork(ground)) candidates.Add(ground);
            candidates.Sort((a, b) => (a - from).sqrMagnitude.CompareTo((b - from).sqrMagnitude));
            return candidates;
        }

        internal Path FindWorkArea(Vector3 center, float reach, Func<Vector3, bool> canWork)
        {
            foreach (var point in WorkStands(center, reach, canWork))
            {
                Path path = workSurvey == null ? Find(point) : SurveyPath(point);
                if (path != null) return path;
            }
            return null;
        }

        private List<Vector3> CandidateStands(Vector3 center, float distance, bool area)
        {
            var key = workSurvey == null ? null : Tuple.Create(center, distance, area);
            List<Vector3> points;
            if (workSurvey != null && workSurvey.Stands.TryGetValue(key, out points)) return points;
            points = new List<Vector3>(area ? 25 : 8);
            Vector3 up = center.normalized;
            Vector3 toward = Vector3.ProjectOnPlane(from - center, up).normalized;
            if (toward.sqrMagnitude < 0.1f) toward = Maths.SphericalRotation(center, 0).Forward();
            Vector3 ground;
            if (area && probe(center, out ground)) points.Add(ground);
            foreach (float fraction in area ? WorkRings : ApproachRing)
                for (int i = 0; i < 8; i++)
                {
                    Vector3 direction = Quaternion.AngleAxis(i * 45, up) * toward;
                    if (probe(center + direction * (distance * fraction), out ground)) points.Add(ground);
                }
            if (workSurvey != null) workSurvey.Stands.Add(key, points);
            return points;
        }

        private static readonly float[] WorkRings = { 0.85f, 0.55f, 0.25f };
        private static readonly float[] ApproachRing = { 1f };

        internal static bool SegmentOpen(float radius, GroundProbe probe, Vector3 from, Vector3 to)
        {
            int samples = Math.Max(1, Mathf.CeilToInt(ArcLength(radius, from, to) / ProbeStep));
            for (int i = 1; i <= samples; i++)
            {
                Vector3 ground;
                if (!probe(Vector3.Slerp(from, to, i / (float)samples), out ground))
                    return false;
            }
            return true;
        }

        internal static float ArcLength(float radius, Vector3 from, Vector3 to)
        {
            return Vector3.Angle(from, to) * Mathf.Deg2Rad * radius;
        }
    }
}
