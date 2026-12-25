using System;
using System.Collections.Generic;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // A physical sphere job lends this scope only for its own synchronous turn.
    // No global world references, timing allocations or per-cell logging.
    internal static class RouteOptions
    {
        [ThreadStatic] internal static bool Active;
        internal static bool SharedWalk = true, NearBelt = true, PrunePlots = true, Skyline = true, Profile;
        internal static bool Counting { get { return Active && Profile; } }
        [ThreadStatic] internal static long WalkPops, Reused, BeltPops, Pairs, Prunes, Patches, Uniform;
    }

    internal static class WalkRouting
    {
        // A new waypoint is not proof of movement. Retain one position for
        // the pickup across detours and count only actively scheduled time.
        internal struct ApproachProgress
        {
            private int depot;
            private long observed,blocked;
            private double x,y,z;

            internal bool Stalled(int destination,long tick,double px,double py,double pz)
            {
                double dx=px-x,dy=py-y,dz=pz-z;
                if(destination<=0 || depot!=destination || tick<observed || dx*dx+dy*dy+dz*dz>=4)
                {
                    x=px; y=py; z=pz;
                    depot=destination;
                    blocked=0;
                }
                else blocked+=Math.Min(60L,tick-observed);
                observed=tick;
                return blocked>=900;
            }
        }

        // Actor-wide progress across replans. Count only observed movement
        // attempts. Long intervals spent on a machine are not a blocked walk.
        internal struct EscapeProgress
        {
            private long last,elapsed,local;
            private double x,y,z,startX,startY,startZ;
            private int tries;
            private bool started;

            internal int Recovery(long tick,double px,double py,double pz)
            {
                double dx=x-px,dy=y-py,dz=z-pz;
                double sx=startX-px,sy=startY-py,sz=startZ-pz;
                if(!started || tick<last || tick-last>600 || sx*sx+sy*sy+sz*sz>=144)
                {
                    x=startX=px; y=startY=py; z=startZ=pz;
                    local=elapsed=tries=0;
                    started=true;
                }
                else
                {
                    long delta=Math.Min(60L,tick-last);
                    local+=delta;
                    if(dx*dx+dy*dy+dz*dz>=4)
                    {
                        x=px; y=py; z=pz; elapsed=0;
                    }
                    else elapsed+=delta;
                }
                last=tick;
                // The six metre retreat itself cannot reset the longer window.
                if(elapsed<900 && local<3600) return 0;
                local=elapsed=0;
                return ++tries;
            }
        }

        internal struct Step : IComparable<Step>
        {
            internal Cell Cell;
            internal int Travel, Estimate, Sequence;

            public int CompareTo(Step other)
            {
                int byEstimate = Estimate.CompareTo(other.Estimate);
                if (byEstimate != 0)
                    return byEstimate;
                int byDistance = other.Travel.CompareTo(Travel);
                return byDistance != 0 ? byDistance : Sequence.CompareTo(other.Sequence);
            }
        }

        // Candidate stands in one terrain scan share scratch storage only. Costs,
        // predecessors and the sequence tie-breaker start afresh for every goal.
        internal sealed class Workspace
        {
            internal struct Visit
            {
                internal Cell Parent;
                internal int Cost;
                internal int Search;
            }

            private readonly Dictionary<Cell, Visit> distant = new Dictionary<Cell, Visit>();
            // One survey can ask for thousands of adjacent routes. Reuse a
            // sparse grid near the origin, invalidating all costs in O(1).
            // Cells outside it retain the ordinary dictionary implementation.
            private readonly Visit[][] tiles = new Visit[32*32][];
            private int generation;

            internal void Begin()
            {
                Count=0;
                distant.Clear();
                if (generation==int.MaxValue)
                {
                    Array.Clear(tiles,0,tiles.Length);
                    generation=0;
                }
                generation++;
            }

            internal int Cost(Cell cell)
            {
                int x=cell.X+256,y=cell.Y+256;
                if ((uint)(x|y)<512)
                {
                    var tile=tiles[((y>>4)<<5)+(x>>4)];
                    if (tile==null) return int.MaxValue;
                    int index=((y&15)<<4)+(x&15);
                    return tile[index].Search==generation ? tile[index].Cost : int.MaxValue;
                }
                Visit visit;
                return distant.TryGetValue(cell,out visit) ? visit.Cost : int.MaxValue;
            }

            internal void Record(Cell cell, Cell parent, int cost)
            {
                var entry=new Visit { Parent=parent, Cost=cost, Search=generation };
                int x=cell.X+256,y=cell.Y+256;
                if ((uint)(x|y)>=512) { distant[cell]=entry; return; }
                int key=((y>>4)<<5)+(x>>4);
                var tile=tiles[key] ?? (tiles[key]=new Visit[256]);
                tile[((y&15)<<4)+(x&15)]=entry;
            }

            internal Cell Parent(Cell cell)
            {
                int x=cell.X+256,y=cell.Y+256;
                return (uint)(x|y)<512 ? tiles[((y>>4)<<5)+(x>>4)][((y&15)<<4)+(x&15)].Parent :
                    distant[cell].Parent;
            }
            private Step[] heap = new Step[32];
            internal int Count;

            internal void Push(Step step)
            {
                if (Count == heap.Length) Array.Resize(ref heap, heap.Length * 2);
                int slot = Count++;
                while (slot != 0)
                {
                    int parent = (slot - 1) / 2;
                    if (heap[parent].CompareTo(step) <= 0) break;
                    heap[slot] = heap[parent];
                    slot = parent;
                }
                heap[slot] = step;
            }

            internal Step Pop()
            {
                var first = heap[0];
                var tail = heap[--Count];
                int slot = 0;
                while (slot * 2 + 1 < Count)
                {
                    int child = slot * 2 + 1;
                    if (child + 1 < Count && heap[child + 1].CompareTo(heap[child]) < 0) child++;
                    if (heap[child].CompareTo(tail) >= 0) break;
                    heap[slot] = heap[child];
                    slot = child;
                }
                heap[slot] = tail;
                return first;
            }
        }

        private static readonly Cell[] Directions =
        {
            new Cell(1, 0), new Cell(0, 1), new Cell(-1, 0), new Cell(0, -1),
            new Cell(1, 1), new Cell(1, -1), new Cell(-1, 1), new Cell(-1, -1)
        };

        internal static Cell[] Find(Cell origin, Cell goal, Func<Cell, bool> walkable, Func<Cell, Cell, bool> crosses,
            int cellLimit, Workspace workspace = null, Func<Cell, bool> reached = null)
        {
            var route = new Search(origin, goal, walkable, crosses, cellLimit, workspace, reached);
            route.Advance(int.MaxValue);
            return route.Path;
        }

        // A construction survey can span frames. Preserve the exact frontier,
        // travel costs and tie-breaking order between slices of one A* search.
        // Ordinary edges only. A negative result under lazy evaluation is final
        // (blocked terrain or a known blocked edge). Unknown positives stay lazy.
        internal sealed class Batch
        {
            private readonly Dictionary<Cell,ushort> fans=new Dictionary<Cell,ushort>();
            internal bool Try(Cell parent,int move,out bool open)
            {
                ushort bits;
                fans.TryGetValue(parent,out bits);
                open=(bits & (256<<move))!=0;
                return (bits & (1<<move))!=0;
            }
            internal void Remember(Cell parent,int move,bool open)
            {
                ushort bits;
                fans.TryGetValue(parent,out bits);
                fans[parent]=(ushort)(bits | ((open ? 257 : 1)<<move));
            }
        }

        internal sealed class Search
        {
            private readonly Cell origin, goal;
            private readonly Func<Cell, bool> walkable, reached;
            private readonly Func<Cell, Cell, bool> crosses;
            private readonly Workspace pending;
            private int remaining, sequence;
            private readonly Batch batch;
            private readonly bool eager;
            private readonly Func<Cell,bool> inBounds;
            private readonly bool weighted;
            private int Priority(Cell cell, int g)
            {
                int h=Estimate(cell,goal);
                return weighted ? checked(5*g+6*h) : g+h;
            }
            internal Cell[] Path { get; private set; }

            internal Search(Cell origin, Cell goal, Func<Cell, bool> walkable, Func<Cell, Cell, bool> crosses,
                int cellLimit, Workspace workspace = null, Func<Cell, bool> reached = null)
                : this(origin,goal,walkable,crosses,cellLimit,workspace,reached,false) { }
            internal Search(Cell origin, Cell goal, Func<Cell,bool> walkable, Func<Cell,Cell,bool> crosses,
                int cellLimit, Workspace workspace, Func<Cell,bool> reached, bool weighted,
                Batch batch=null, Func<Cell,bool> inBounds=null, bool eager=false)
            {
                this.batch=batch; this.inBounds=inBounds; this.eager=eager;
                this.weighted=weighted && reached==null; this.origin=origin;
                this.goal = goal;
                this.walkable = walkable;
                this.reached = reached;
                this.crosses = crosses;
                pending = workspace ?? new Workspace();
                if (cellLimit < 1 || reached == null && !walkable(goal)) return;
                remaining = cellLimit;
                pending.Begin();
                pending.Record(origin, origin, 0);
                pending.Push(new Step { Cell = origin, Estimate = Priority(origin,0) });
            }

            internal bool Advance(int budget)
            {
                if (Path != null) return true;
                while (pending.Count > 0 && remaining > 0)
                {
                    if (budget-- <= 0) return false;
                    if (RouteOptions.Counting) ++RouteOptions.WalkPops;
                    Step current = pending.Pop();
                    if (pending.Cost(current.Cell) != current.Travel)
                        continue;
                    if (reached == null ? current.Cell.Equals(goal) : reached(current.Cell))
                    {
                        Path = Trace(origin, current.Cell, pending);
                        return true;
                    }
                    remaining--;
                    for (int i = 0; i < Directions.Length; i++)
                    {
                        Cell move = Directions[i];
                        var next = new Cell(current.Cell.X + move.X, current.Cell.Y + move.Y);
                        bool diagonal = move.X != 0 && move.Y != 0;
                        int travel = current.Travel + (diagonal ? 14 : 10);
                        if (pending.Cost(next) <= travel) continue;
                        var side1=new Cell(next.X,current.Cell.Y);
                        var side2=new Cell(current.Cell.X,next.Y);
                        // Both diagonal flanks are within the same rectangle as the endpoints.
                        bool share=batch!=null && !next.Equals(goal) && inBounds(next) &&
                            (!diagonal || !side1.Equals(goal) && !side2.Equals(goal));
                        bool allowed;
                        if (share && batch.Try(current.Cell,i,out allowed))
                        {
                            if (RouteOptions.Counting) ++RouteOptions.Reused;
                        }
                        else
                        {
                            allowed=walkable(next) && (!diagonal || walkable(side1) && walkable(side2)) &&
                                crosses(current.Cell,next);
                            if (share && (eager || !allowed)) batch.Remember(current.Cell,i,allowed);
                        }
                        if (!allowed) continue;
                        pending.Record(next,current.Cell,travel);
                    pending.Push(new Step { Cell = next, Travel = travel, Estimate = Priority(next,travel), Sequence = ++sequence });
                    }
                }
                return true;
            }
        }

        private static int Estimate(Cell from, Cell goal)
        {
            int x = Math.Abs(from.X - goal.X), y = Math.Abs(from.Y - goal.Y);
            return 10 * Math.Max(x, y) + 4 * Math.Min(x, y);
        }

        private static Cell[] Trace(Cell origin, Cell goal, Workspace visits)
        {
            var path = new List<Cell> { goal };
            for (Cell cell = goal; !cell.Equals(origin);)
            {
                cell = visits.Parent(cell);
                path.Add(cell);
            }
            path.Reverse();
            return path.ToArray();
        }
    }
}
