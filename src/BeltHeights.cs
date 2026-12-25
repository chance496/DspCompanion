using System;
using System.Collections.Generic;

namespace DspLayoutPlanner
{
    internal static partial class BeltRouting
    {
        internal sealed class HeightRoute
        {
            internal Cell[] Cells;
            // Height in fractions of a normal floor. The ramp run is the
            // denominator. Ground is zero at both ends of a new connection.
            internal int[] Rise;
        }

        // A fixed inlet reserves its final tile. A bank of sorter sockets
        // can be approached from either side, but pickup and delivery must
        // use distinct belt tiles. Search all eligible sockets together.
        internal sealed class HeightGoals
        {
            private readonly HashSet<KeyValuePair<Cell,int>> ports;
            private readonly Cell goal;
            private readonly int arrival, left, right, bottom, top;

            internal HeightGoals(Cell cell, int direction)
            {
                goal = cell;
                arrival = direction;
            }

            internal HeightGoals(IEnumerable<KeyValuePair<Cell,int>> inputs)
            {
                ports = new HashSet<KeyValuePair<Cell,int>>(inputs, PortKeys);
                if (ports.Count == 0) throw new ArgumentException("An inlet is required.");
                left = bottom = int.MaxValue;
                right = top = int.MinValue;
                foreach (var port in ports)
                {
                    left = Math.Min(left, port.Key.X);
                    right = Math.Max(right, port.Key.X);
                    bottom = Math.Min(bottom, port.Key.Y);
                    top = Math.Max(top, port.Key.Y);
                }
            }

            internal bool Reserved(Cell at) { return ports == null && goal.Equals(at); }
            internal int Approaches { get { return ports==null ? 1 : ports.Count; } }

            internal bool Accepts(Cell at, int state, bool moved = true)
            {
                return ports == null ? state == arrival && goal.Equals(at) :
                    moved && state < 4 && ports.Contains(new KeyValuePair<Cell,int>(at, state));
            }

            internal int Estimate(Cell at)
            {
                if (ports == null) return at.Distance(goal) * 4;
                int dx = Math.Max(0, Math.Max(left - at.X, at.X - right));
                int dy = Math.Max(0, Math.Max(bottom - at.Y, at.Y - top));
                return 4 * (dx + dy);
            }

            private static int QuarterTurns(int from,int to)
            {
                int delta=Math.Abs(from-to);
                return delta==3 ? 1 : delta;
            }

            // A single inlet fixes the last edge. Relax the map to an empty
            // plane and count the minimum direction changes through the axes
            // required to reach its predecessor. Ramps cannot turn, so their
            // unavoidable extra distance and this turn penalty do not overlap.
            internal int ApproachCost(Cell at,int heading,int floor,int run,int preferred)
            {
                int direct=Estimate(at,floor,run,preferred);
                if(ports!=null || at.Equals(goal)) return direct;
                var last=Directions[arrival];
                int dx=goal.X-last.X-at.X,dy=goal.Y-last.Y-at.Y;
                int x=dx<0 ? 2 : 0,y=dy<0 ? 3 : 1;
                int turns;
                if(dx!=0 && dy!=0)
                    turns=1+Math.Min(QuarterTurns(heading,x)+QuarterTurns(y,arrival),
                                     QuarterTurns(heading,y)+QuarterTurns(x,arrival));
                else if(dx==0 && dy==0) turns=QuarterTurns(heading,arrival);
                else
                {
                    int axis=dx==0 ? y : x;
                    turns=QuarterTurns(heading,axis)+QuarterTurns(axis,arrival);
                }
                int via=4*(1+Math.Abs(dx)+Math.Abs(dy));
                if(floor>0) via+=4+Math.Abs(floor-preferred);
                return Math.Max(via,direct)+turns;
            }

            internal int Estimate(Cell at,int floor,int run,int preferred)
            {
                if(floor==0) return Estimate(at);
                // Every elevated path descends in one uninterrupted cardinal run.
                // Maximal separation along one axis bounds how much of that run
                // can be spent approaching any of the available input sockets.
                int farX=ports==null ? Math.Abs(at.X-goal.X) : Math.Max(at.X-left,right-at.X);
                int farY=ports==null ? Math.Abs(at.Y-goal.Y) : Math.Max(at.Y-bottom,top-at.Y);
                int excess=Math.Max(0,1+floor*run-Math.Max(farX,farY));
                return Estimate(at)+8*excess+4+Math.Abs(floor-preferred);
            }
        }

        // Each state is on a flat tile with a heading and a level. A ramp is
        // one straight move with a flat exit. Price it on insertion, then
        // validate its tiles when it reaches the front of the search queue.
        // Minimum remaining values. These lists are short (normally two or
        // three lanes). Equal choices keep their original blueprint order.
        internal static int[] RequiredInlets(HeightGoals[] goals,Action<int> blocked,Func<int,bool> hasSupply=null)
        {
            var order=new int[goals.Length];
            bool viable=true;
            for(int i=0;i<goals.Length;i++)
            {
                if(goals[i]==null) { blocked(i); viable=false; continue; }
                if(!viable) continue;
                int next=i;
                while(next>0 && goals[order[next-1]].Approaches>goals[i].Approaches)
                {
                    order[next]=order[next-1];
                    next--;
                }
                order[next]=i;
            }
            // A route must have both endpoints. Discard impossible layouts
            // before searching any of their (potentially long) middle sections.
            if(viable && hasSupply!=null)
                for(int i=0;i<goals.Length;i++)
                    if(!hasSupply(i)) { blocked(i); viable=false; }
            return viable ? order : new int[0];
        }

        internal static IEnumerable<int> FindHeights(IEnumerable<KeyValuePair<Cell, int>> starts, Cell goal, int arrival,
            Func<Cell, int, bool> open, Func<Cell, Cell, bool> connected, int levels, int preferred, int run,
            int limit, HeightRoute result)
        {
            return FindHeights(starts, new HeightGoals(goal, arrival), open, connected, levels, preferred, run, limit, result);
        }

        internal static IEnumerable<int> FindHeights(IEnumerable<KeyValuePair<Cell, int>> starts, HeightGoals goals,
            Func<Cell, int, bool> open, Func<Cell, Cell, bool> connected, int levels, int preferred, int run,
            int limit, HeightRoute result,bool vertical=false)
        {
            return SearchHeights(starts,goals,open,connected,levels,preferred,run,limit,result,true,vertical);
        }

        private static IEnumerable<int> SearchHeights(IEnumerable<KeyValuePair<Cell, int>> starts, HeightGoals goals,
            Func<Cell, int, bool> open, Func<Cell, Cell, bool> connected, int levels, int preferred, int run,
            int limit, HeightRoute result,bool directed,bool vertical)
        {
            if (run < 2 || levels < 0 || preferred < 1) throw new ArgumentOutOfRangeException();
            int budget=limit;
            bool crossed=false;
            result.Cells = null;
            result.Rise = null;
            var pending = new Frontier();
            var best = new Dictionary<Cell,int>[4 * (levels + 1)];
            for (int i = 0; i < best.Length; i++)
                best[i] = i < 4 ? pending.Best[i] : new Dictionary<Cell,int>();
            foreach (var start in starts)
            {
                if (best[start.Value].ContainsKey(start.Key) || !open(start.Key, 0)) continue;
                best[start.Value].Add(start.Key, 0);
                pending.Push(new Step { Cell = start.Key, Direction = start.Value,
                    Estimate = directed && !vertical ? goals.ApproachCost(start.Key,start.Value,0,run,preferred) :
                        goals.Estimate(start.Key), Previous = -1 });
            }
            int visits = 0;
            while (pending.Count > 0 && limit > 0)
            {
                if (++visits % 12 == 0) yield return 0;
                int index = pending.Pop();
                Step here = pending.Steps[index];
                int lower;
                var costs=best[here.Direction];
                if(costs.TryGetValue(here.Cell,out lower) && lower<here.Travel) continue;
                int heading = here.Direction & 3, floor = here.Direction >> 2;
                if(here.Previous>=0)
                {
                    var before=pending.Steps[here.Previous];
                    if((before.Direction>>2)!=floor)
                    {
                        if(vertical && before.Cell.Distance(here.Cell)==1)
                        {
                            if(!ColumnFits(before.Cell,here.Cell,before.Direction>>2,floor,run,goals,open,connected))
                                continue;
                        }
                        else if(!RampFits(before.Cell,Directions[heading],before.Direction>>2,floor,levels,run,
                            goals,open,connected)) continue;
                    }
                    // All approaches with this heading must pay for this cell.
                    // Check the live terrain only when it reaches the front of the queue.
                    else if(!open(here.Cell,floor*run) || !connected(before.Cell,here.Cell)) continue;
                }
                // A Manhattan step costs at least four even on a ramp. This
                // consistent heuristic settles a state at its first valid pop.
                // A rejected ramp must never close its exit to a flat arrival.
                costs[here.Cell]=-1;
                limit--;
                if (goals.Accepts(here.Cell, here.Direction, here.Previous >= 0))
                {
                    ExpandProfile(pending, index, run, result);
                    if (result.Cells != null) yield break;
                    crossed=true;
                    continue;
                }
                for (int direction = 0; direction < 4; direction++)
                {
                    if ((direction ^ 2) == heading || here.Previous < 0 && direction != heading) continue;
                    var offset = Directions[direction];
                    var next = new Cell(here.Cell.X + offset.X, here.Cell.Y + offset.Y);
                    int state = floor * 4 + direction;
                    if (goals.Reserved(next) && !goals.Accepts(next, state)) continue;
                    int cost = here.Travel + (direction == heading ? 4 : 5) + (floor > 0 ? 1 : 0);
                    int old;
                    if (best[state].TryGetValue(next, out old) && cost >= old) continue;
                    best[state][next] = cost;
                    pending.Push(new Step { Cell = next, Direction = state, Travel = cost, Previous = index,
                        Estimate = cost + (vertical ? goals.Estimate(next) : directed ? goals.ApproachCost(next,direction,floor,run,preferred) :
                            goals.Estimate(next,floor,run,preferred)) });
                }
                if (levels == 0 || here.Previous < 0) continue;
                var forward = Directions[heading];
                for (int target = floor == 0 ? 1 : 0; target <= (floor == 0 ? levels : 0); target++)
                {
                    int height = Math.Max(target, floor), slope = height * run;
                    int state = target * 4 + heading;
                    // Column and ramp both leave one flat exit. A column
                    // consumes one actual belt per floor at the entry tile.
                    if(vertical)
                    {
                        var exit=new Cell(here.Cell.X+forward.X,here.Cell.Y+forward.Y);
                        int columnCost=here.Travel+4*(height+1)+5+Math.Abs(height-preferred);
                        int known;
                        if((!goals.Reserved(exit) || goals.Accepts(exit,state)) &&
                            (!best[state].TryGetValue(exit,out known) || known>columnCost))
                            pending.Push(new Step { Cell=exit,Direction=state,Previous=index,Travel=columnCost,
                                Estimate=columnCost+goals.Estimate(exit) });
                    }
                    var next = new Cell(here.Cell.X + forward.X * (slope + 1), here.Cell.Y + forward.Y * (slope + 1));
                    if (goals.Reserved(next) && !goals.Accepts(next, state)) continue;
                    int cost = here.Travel + 4 * (slope + 1) + 4 + Math.Abs(height - preferred);
                    int old;
                    if (best[state].TryGetValue(next, out old) && old <= cost) continue;
                    pending.Push(new Step { Cell = next, Direction = state, Travel = cost, Previous = index,
                        Estimate = cost + (vertical ? goals.Estimate(next) : directed ? goals.ApproachCost(next,heading,target,run,preferred) :
                            goals.Estimate(next,target,run,preferred)) });
                }
            }
            // A shortest 3-D path may cross its own projection. The original
            // tie order can reach that port with a different valid predecessor.
            if(directed && crossed && goals.Approaches==1)
                foreach(int slice in SearchHeights(starts,goals,open,connected,levels,preferred,run,budget,result,false,vertical))
                    yield return slice;
        }

        private static bool ColumnFits(Cell at,Cell exit,int floor,int target,int run,HeightGoals goals,
            Func<Cell,int,bool> open,Func<Cell,Cell,bool> connected)
        {
            if(goals.Reserved(at) || !connected(at,exit) || !open(exit,target*run)) return false;
            int step=target>floor?1:-1;
            for(int layer=floor;layer!=target;)
            {
                layer+=step;
                if(!open(at,layer*run)) return false;
            }
            return true;
        }

        private static bool RampFits(Cell start,Cell forward,int floor,int target,int levels,int run,
            HeightGoals goals,Func<Cell,int,bool> open,Func<Cell,Cell,bool> connected)
        {
            if(floor==0)
            {
                bool blocked=false;
                for(int k=1;k<=run*levels+2;k++)
                    if(!open(new Cell(start.X+forward.X*k,start.Y+forward.Y*k),0)) { blocked=true; break; }
                if(!blocked) return false;
            }
            else if(!open(start,0)) return false;
            int slope=Math.Max(floor,target)*run;
            var prior=start;
            for(int k=1;k<=slope+1;k++)
            {
                var point=new Cell(prior.X+forward.X,prior.Y+forward.Y);
                int z=target>0 ? Math.Min(k,slope) : Math.Max(0,slope-k);
                if(!connected(prior,point) || !open(point,z) || k<=slope &&
                    (z<=run && !open(point,0) || goals.Reserved(point))) return false;
                prior=point;
            }
            return true;
        }

        private static void ExpandProfile(Frontier pending, int last, int run, HeightRoute result)
        {
            var cells = new List<Cell>();
            var rises = new List<int>();
            var used = new HashSet<Cell>();
            for (int id = last; id >= 0; id = pending.Steps[id].Previous)
            {
                var step = pending.Steps[id];
                var offset = Directions[step.Direction & 3];
                int height = (step.Direction >> 2) * run;
                int distance = step.Previous < 0 ? 1 : step.Cell.Distance(pending.Steps[step.Previous].Cell);
                if(distance==1 && step.Previous>=0)
                {
                    var previous=pending.Steps[step.Previous];
                    int from=previous.Direction>>2, to=step.Direction>>2;
                    if(from!=to)
                    {
                        if(!used.Add(step.Cell))return;
                        cells.Add(step.Cell);rises.Add(height);
                        for(int z=to;z!=from;z+=from>to?1:-1)
                        {
                            cells.Add(previous.Cell);
                            rises.Add(z*run);
                        }
                        continue;
                    }
                }
                for (int j = 0; j < distance; j++)
                {
                    var cell = new Cell(step.Cell.X - j * offset.X, step.Cell.Y - j * offset.Y);
                    if (!used.Add(cell)) return;
                    cells.Add(cell);
                    int delta = Math.Max(0, j - 1);
                    rises.Add(height > 0 ? height - delta : delta);
                }
            }
            cells.Reverse();
            rises.Reverse();
            result.Cells = cells.ToArray();
            result.Rise = rises.ToArray();
        }
    }
}
