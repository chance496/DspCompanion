using System;
using System.Collections.Generic;

namespace DspLayoutPlanner
{
    internal static partial class BeltRouting
    {
        internal struct Cell : IEquatable<Cell>
        {
            internal readonly int X, Y;
            internal Cell(int x, int y) { X = x; Y = y; }
            public bool Equals(Cell other) { return X == other.X && Y == other.Y; }
            public override bool Equals(object obj) { return obj is Cell && Equals((Cell)obj); }
            public override int GetHashCode() { return unchecked(X * 397 ^ Y); }
            internal int Distance(Cell other) { return Math.Abs(X - other.X) + Math.Abs(Y - other.Y); }
        }

        private sealed class PortComparer : IEqualityComparer<KeyValuePair<Cell,int>>
        {
            public bool Equals(KeyValuePair<Cell,int> a, KeyValuePair<Cell,int> b)
            {
                return a.Value == b.Value && a.Key.Equals(b.Key);
            }
            public int GetHashCode(KeyValuePair<Cell,int> port)
            {
                return unchecked(port.Key.GetHashCode() * 397 ^ port.Value);
            }
        }
        internal static readonly IEqualityComparer<KeyValuePair<Cell,int>> PortKeys = new PortComparer();

        internal static Cell Rotate(Cell cell, int quarterTurns)
        {
            switch (quarterTurns & 3)
            {
                case 0: return cell;
                case 1: return new Cell(-cell.Y, cell.X);
                case 2: return new Cell(-cell.X, -cell.Y);
                default: return new Cell(cell.Y, -cell.X);
            }
        }

        internal static int Heading(float east, float north)
        {
            return Math.Abs(east) >= Math.Abs(north) ? (east >= 0 ? 0 : 2) : (north >= 0 ? 1 : 3);
        }

        // First-feasible search for long supply runs. The ordinary minimum-cost
        // search spends most of its budget on equally cheap cells behind a
        // crossing. Bias the queue toward the inlet, but use the same ramp,
        // projection, heading and socket checks as the exact search.
        internal static IEnumerable<int> Bridge(IEnumerable<KeyValuePair<Cell,int>> ports,
            HeightGoals goals, Func<Cell,int,bool> open, Func<Cell,Cell,bool> adjacent,
            int levels, int run, int budget, HeightRoute result)
        {
            foreach(int step in new BridgeSearch().Steps(ports,goals,open,adjacent,levels,run,budget,result))
                yield return step;
        }

        // Borrow only within one serial set of attempts. A suspension or
        // cancellation must never lend a live frontier to another route.
        internal sealed class BridgeSearch
        {
            private readonly Frontier pending=new Frontier();
            private HashSet<Cell>[] closed;
            // Start of the ramp, direction, floor before and after it.
            internal Func<Cell,Cell,int,int,bool> Ramp;
            internal IEnumerable<int> Steps(IEnumerable<KeyValuePair<Cell,int>> ports,
                HeightGoals goals,Func<Cell,int,bool> open,Func<Cell,Cell,bool> adjacent,
                int levels,int run,int budget,HeightRoute result)
            {
                pending.Clear();
                if(closed==null || closed.Length!=4*(levels+1))
                {
                    closed=new HashSet<Cell>[4*(levels+1)];
                    for(int i=0;i<closed.Length;i++) closed[i]=new HashSet<Cell>();
                }
                else foreach(var set in closed) set.Clear();
                pending.Ramp=Ramp;
                return BridgeSteps(ports,goals,open,adjacent,levels,run,budget,result,pending,closed);
            }
        }
        private static IEnumerable<int> BridgeSteps(IEnumerable<KeyValuePair<Cell,int>> ports,
            HeightGoals goals, Func<Cell,int,bool> open, Func<Cell,Cell,bool> adjacent,
            int levels,int run,int budget,HeightRoute result,Frontier pending,HashSet<Cell>[] closed)
        {
            result.Cells=null;
            result.Rise=null;
            foreach (var port in ports)
                if (open(port.Key,0))
                    pending.Push(new Step { Cell=port.Key, Direction=port.Value, Previous=-1,
                        Estimate=2*goals.Estimate(port.Key) });
            int visits=0;
            while (pending.Count>0 && budget>0)
            {
                // About 20 microseconds of work, so a caller that reads the
                // clock at every pause spends its slice on routing.
                if (++visits%256==0) yield return 0;
                int id=pending.Pop();
                Step at=pending.Steps[id];
                int state=at.Direction, heading=state&3, floor=state>>2;
                if (closed[state].Contains(at.Cell)) continue;
                if (at.Previous>=0)
                {
                    Step prev=pending.Steps[at.Previous];
                    int from=prev.Direction>>2;
                    if (from!=floor)
                    {
                        if (!RampFits(prev.Cell,Directions[heading],from,floor,levels,run,
                            goals,open,adjacent)) continue;
                        if (pending.Ramp!=null && !pending.Ramp(prev.Cell,Directions[heading],from,floor)) continue;
                    }
                    else if (!adjacent(prev.Cell,at.Cell) || !open(at.Cell,floor*run)) continue;
                }
                closed[state].Add(at.Cell);
                budget--;
                if (goals.Accepts(at.Cell,state,at.Previous>=0))
                {
                    ExpandProfile(pending,id,run,result);
                    if (result.Cells!=null) yield break;
                    continue;
                }
                for (int d=0;d<4;d++)
                {
                    if ((heading^2)==d || at.Previous<0 && d!=heading) continue;
                    var step=Directions[d];
                    // A change in elevation is one uninterrupted straight run.
                    for (int z=0;z<=levels;z++)
                    {
                        if (z!=floor && (at.Previous<0 || heading!=d || floor!=0 && z!=0)) continue;
                        int length=z==floor ? 1 : 1+Math.Max(z,floor)*run;
                        var next=new Cell(at.Cell.X+step.X*length,at.Cell.Y+step.Y*length);
                        int target=z*4+d;
                        if (closed[target].Contains(next) || goals.Reserved(next) && !goals.Accepts(next,target)) continue;
                        int cost=at.Travel+4*length+(d==heading ? 0 : 2)+(z!=floor ? 6 : z>0 ? 1 : 0);
                        pending.Push(new Step { Cell=next, Direction=target, Travel=cost, Previous=id,
                            Estimate=cost+2*goals.Estimate(next,z,run,1) });
                    }
                }
            }
        }

        private struct Step
        {
            internal Cell Cell;
            internal int Direction, Travel, Estimate, Previous;
        }

        // A planner evaluates many short belt runs back-to-back. Store the
        // search tree in insertion order, and only move its indices in the
        // heap. Equal estimates keep the original FIFO tie break.
        private sealed class Frontier
        {
            internal readonly Dictionary<Cell,int>[] Best = {
                new Dictionary<Cell,int>(), new Dictionary<Cell,int>(),
                new Dictionary<Cell,int>(), new Dictionary<Cell,int>() };
            internal Step[] Steps = new Step[64];
            internal Func<Cell,Cell,int,int,bool> Ramp;
            private int[] heap = new int[64];
            internal int Count;
            private int used;
            // Only planar Seed and Explore use these methods. Best remains the height engine's dictionary.
            private struct Visit { internal int Generation, Cost; }
            internal bool Near;
            private int allocated;
            private Visit[][] tiles;
            private int generation = 1;
            internal bool ReadCost(Cell c,int heading,out int cost)
            {
                int x=unchecked(c.X+256), y=unchecked(c.Y+256);
                if (!Near || (uint)(x|y)>=512) return Best[heading].TryGetValue(c,out cost);
                var tile=tiles==null ? null : tiles[(y>>4)*32+(x>>4)];
                if (tile==null) { cost=0; return false; }
                Visit v=tile[(((y&15)*16+(x&15))*4)+heading];
                cost=v.Cost;
                return v.Generation==generation;
            }
            internal void SaveCost(Cell c,int heading,int cost)
            {
                int x=unchecked(c.X+256), y=unchecked(c.Y+256);
                if (!Near || (uint)(x|y)>=512) { Best[heading][c]=cost; return; }
                if (tiles==null) tiles=new Visit[1024][];
                int slot=(y>>4)*32+(x>>4);
                var tile=tiles[slot];
                if (tile==null) { ++allocated; tiles[slot]=tile=new Visit[1024]; }
                tile[(((y&15)*16+(x&15))*4)+heading]=new Visit { Generation=generation, Cost=cost };
            }

            internal void Clear()
            {
                Count = used = 0;
                foreach (var costs in Best) costs.Clear();
                if (generation==int.MaxValue || allocated>64) { tiles=null; allocated=0; generation=1; }
                else ++generation;
            }

            private bool Earlier(int a, int b)
            {
                int x = Steps[a].Estimate, y = Steps[b].Estimate;
                return x < y || x == y && a < b;
            }

            internal void Push(Step step)
            {
                if (used == Steps.Length) Array.Resize(ref Steps, Steps.Length * 2);
                if (Count == heap.Length) Array.Resize(ref heap, heap.Length * 2);
                int id = used++, i = Count++;
                Steps[id] = step;
                while (i != 0)
                {
                    int p = (i - 1) / 2;
                    if (!Earlier(id,heap[p])) break;
                    heap[i] = heap[p];
                    i = p;
                }
                heap[i] = id;
            }

            internal int Pop()
            {
                int first = heap[0], last = heap[--Count], i = 0;
                while (i * 2 + 1 < Count)
                {
                    int child = i * 2 + 1;
                    if (child + 1 < Count && Earlier(heap[child + 1],heap[child])) child++;
                    if (!Earlier(heap[child],last)) break;
                    heap[i] = heap[child];
                    i = child;
                }
                heap[i] = last;
                return first;
            }

            internal Cell[] Path(int last)
            {
                int length = 0;
                for (int i = last; i >= 0; i = Steps[i].Previous) length++;
                var cells = new Cell[length];
                for (int i = last; i >= 0; i = Steps[i].Previous) cells[--length] = Steps[i].Cell;
                return cells;
            }
        }

        [ThreadStatic] private static Frontier spare;

        internal static Cell[] Find(Cell origin, int heading, Cell goal, int arrival, Func<Cell, bool> open, int limit,
            Func<Cell, Cell, bool> connected = null)
        {
            return FindFrom(new[] { new KeyValuePair<Cell, int>(origin, heading) }, goal, arrival, open, limit, connected);
        }

        private static readonly Cell[] Directions = { new Cell(1, 0), new Cell(0, 1), new Cell(-1, 0), new Cell(0, -1) };

        // Suspend the frontier, not a restart from the first belt at each tick.
        // A null yield means more work is pending. Failure exhausts the iterator without a result.
        internal static IEnumerable<Cell[]> FindSteps(Cell origin,int heading,Cell goal,int arrival,
            Func<Cell,bool> open,int limit,Func<Cell,Cell,bool> connected,int slice)
        {
            if(slice<1) throw new ArgumentOutOfRangeException("slice");
            var pending=spare ?? new Frontier();
            spare=null;
            pending.Near=RouteOptions.NearBelt && RouteOptions.Active;
            try
            {
                Seed(pending,new[]{new KeyValuePair<Cell,int>(origin,heading)},goal);
                int visited=0;
                while(limit>0 && pending.Count>0)
                {
                    int budget=Math.Min(limit,slice);
                    var cells=Explore(pending,goal,arrival,open,budget,connected,int.MaxValue,null,ref visited);
                    if(cells!=null) { yield return cells; yield break; }
                    limit-=budget;
                    if(limit>0 && pending.Count>0) yield return null;
                }
            }
            finally { Recycle(pending); }
        }

        // Search all available export sockets together. A shared frontier pays for a detour just once.
        internal static Cell[] FindFrom(IEnumerable<KeyValuePair<Cell, int>> starts, Cell goal, int arrival,
            Func<Cell, bool> open, int limit, Func<Cell, Cell, bool> connected)
        {
            return Search(starts, goal, arrival, open, limit, connected, int.MaxValue, null);
        }

        internal static Cell[] FindDepotRoute(ICollection<KeyValuePair<Cell, int>> sockets, Cell goal, int arrival,
            Func<Cell, bool> open, Func<Cell, Cell, bool> connected, int maxTiles)
        {
            if (sockets.Count == 0 || maxTiles < 1) return null;
            var direct = new KeyValuePair<Cell, int>(goal, arrival);
            if (sockets.Contains(direct)) return new[] { goal };
            var approach = Directions[arrival];
            var previous = new Cell(goal.X - approach.X, goal.Y - approach.Y);
            if (maxTiles == 1 || !open(goal) || !open(previous) || connected != null && !connected(previous, goal)) return null;

            var remaining = new List<KeyValuePair<Cell, int>>(sockets);
            HashSet<KeyValuePair<Cell, int>> possible = null;
            Func<bool> mayReach = () =>
            {
                if (possible == null) possible = ReachableSockets(sockets, goal, previous, arrival, maxTiles, open, connected);
                return remaining.Exists(possible.Contains);
            };
            int maxCost = 5 * (maxTiles - 1); // one edge costs four, or five with a turn
            while (remaining.Count > 0)
            {
                if (possible != null && !remaining.Exists(possible.Contains)) break;
                var route = Search(remaining, goal, arrival, open, 720 * remaining.Count, connected, maxCost, mayReach);
                if (route == null) break;
                if (route.Length <= maxTiles && new HashSet<Cell>(route).Count == route.Length) return route;
                var root = route[0];
                int heading = Heading(route[1].X - root.X, route[1].Y - root.Y);
                remaining.Remove(new KeyValuePair<Cell, int>(root, heading));
            }
            return null;
        }

        // After a costly search, rule out physically disconnected ports or paths longer than
        // the accepted belt. The reverse wave deliberately allows turns in either direction.
        // All positive decisions, costs and tie breaks still come from the original forward A*.
        private static HashSet<KeyValuePair<Cell, int>> ReachableSockets(ICollection<KeyValuePair<Cell, int>> sockets,
            Cell goal, Cell previous, int arrival, int maxTiles, Func<Cell, bool> open, Func<Cell, Cell, bool> connected)
        {
            var possible = new HashSet<KeyValuePair<Cell, int>>(PortKeys);
            var leads = new Dictionary<Cell, List<KeyValuePair<Cell, int>>>();
            int west = int.MaxValue, east = int.MinValue, south = int.MaxValue, north = int.MinValue;
            foreach (var port in sockets)
            {
                var step = Directions[port.Value];
                var first = new Cell(port.Key.X + step.X, port.Key.Y + step.Y);
                if (first.Distance(goal) + 2 > maxTiles || !open(first) || connected != null && !connected(port.Key, first)) continue;
                if (first.Equals(goal)) { if (port.Value == arrival) possible.Add(port); continue; }
                List<KeyValuePair<Cell, int>> ports;
                if (!leads.TryGetValue(first, out ports)) leads.Add(first, ports = new List<KeyValuePair<Cell, int>>());
                ports.Add(port);
                west = Math.Min(west, first.X); east = Math.Max(east, first.X);
                south = Math.Min(south, first.Y); north = Math.Max(north, first.Y);
            }
            var reached = new HashSet<Cell> { previous, goal };
            var queue = new Queue<Cell>();
            queue.Enqueue(previous);
            for (int distance = 1; distance + 2 <= maxTiles && queue.Count > 0 && leads.Count > 0; distance++)
            {
                for (int count = queue.Count; count > 0; count--)
                {
                    var current = queue.Dequeue();
                    List<KeyValuePair<Cell, int>> ports;
                    if (leads.TryGetValue(current, out ports)) { possible.UnionWith(ports); leads.Remove(current); }
                    if (distance + 2 == maxTiles || leads.Count == 0) continue;
                    foreach (var step in Directions)
                    {
                        var next = new Cell(current.X + step.X, current.Y + step.Y);
                        int toPort = Math.Max(0, Math.Max(west - next.X, next.X - east)) + Math.Max(0, Math.Max(south - next.Y, next.Y - north));
                        if (distance + 3 + toPort > maxTiles || reached.Contains(next) || !open(next) ||
                            connected != null && !connected(next, current)) continue;
                        reached.Add(next);
                        queue.Enqueue(next);
                    }
                }
            }
            return possible;
        }

        private static Cell[] Search(IEnumerable<KeyValuePair<Cell, int>> starts, Cell goal, int arrival,
            Func<Cell, bool> open, int limit, Func<Cell, Cell, bool> connected, int maxCost, Func<bool> mayReach)
        {
            // Callbacks can request another route. Only lend an idle buffer,
            // and discard atypically large multi-socket frontiers after use.
            var pending = spare ?? new Frontier();
            spare = null;
            pending.Near=RouteOptions.NearBelt && RouteOptions.Active;
            try
            {
                int visited=0;
                Seed(pending,starts,goal);
                return Explore(pending,goal,arrival,open,limit,connected,maxCost,mayReach,ref visited);
            }
            finally { Recycle(pending); }
        }

        private static void Recycle(Frontier pending)
        {
            if (pending.Steps.Length <= 4096)
            {
                pending.Clear();
                spare = pending;
            }
        }

        private static void Seed(Frontier pending,IEnumerable<KeyValuePair<Cell,int>> starts,Cell goal)
        {
            int ignored;
            foreach (var start in starts)
            {
                if (pending.ReadCost(start.Key,start.Value,out ignored)) continue;
                pending.SaveCost(start.Key,start.Value,0);
                pending.Push(new Step { Cell = start.Key, Direction = start.Value, Estimate = start.Key.Distance(goal) * 4,
                    Previous = -1 });
            }
        }

        private static Cell[] Explore(Frontier pending,Cell goal,int arrival,Func<Cell,bool> open,int limit,
            Func<Cell,Cell,bool> connected,int maxCost,Func<bool> mayReach,ref int visited)
        {
            int stored;
            while (pending.Count > 0 && limit-- > 0)
            {
                int index = pending.Pop();
                Step current = pending.Steps[index];
                if (current.Estimate > maxCost || mayReach != null && ++visited == 256 && !mayReach()) return null;
                if (RouteOptions.Counting) ++RouteOptions.BeltPops;
                if (!pending.ReadCost(current.Cell,current.Direction,out stored) || current.Travel!=stored)
                    continue;
                if (current.Cell.Equals(goal) && current.Direction == arrival)
                    return pending.Path(index);
                for (int direction = 0; direction < Directions.Length; direction++)
                {
                    if ((direction ^ 2) == current.Direction || (current.Previous < 0 && direction != current.Direction))
                        continue;
                    Cell offset = Directions[direction];
                    var next = new Cell(current.Cell.X + offset.X, current.Cell.Y + offset.Y);
                    if (next.Equals(goal) && direction != arrival)
                        continue;
                    int travel = current.Travel + (direction == current.Direction ? 4 : 5);
                    int known;
                    if ((pending.ReadCost(next,direction,out known) && known<=travel) || !open(next) ||
                        connected != null && !connected(current.Cell, next))
                        continue;
                    pending.SaveCost(next,direction,travel);
                    pending.Push(new Step
                    {
                        Cell = next, Direction = direction, Travel = travel, Estimate = travel + next.Distance(goal) * 4,
                        Previous = index
                    });
                }
            }
            return null;
        }
    }
}
