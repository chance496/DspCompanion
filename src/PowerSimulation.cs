using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class PowerSimulation
    {
        // Inserters still move at partial power. Price the whole arm load against
        // guaranteed generation and cap the promised flow by the slowest connection.
        internal static bool DepotService(long capacity,long existing,long additional,double nominal,
            double requested,out double service,out double rate)
        {
            service=rate=0;
            if(capacity<=0 || existing<0 || additional<=0 || nominal<=0 || requested<0) return false;
            service=Math.Min(1,capacity/((double)existing+additional));
            if(service<0.1) return false;
            rate=service*nominal;
            return rate+1e-6>=requested;
        }

        internal struct Point
        {
            internal readonly float X, Y, Z;

            internal Point(float x, float y, float z) { X = x; Y = y; Z = z; }

            internal float DistanceSquared(Point other)
            {
                float x = X - other.X, y = Y - other.Y, z = Z - other.Z;
                return x * x + y * y + z * z;
            }
        }

        // Gonzalez farthest-first traversal. The input is already ordered by
        // the cost of the factory, which breaks ties and selects the first site.
        internal static int[] DiverseSites(Point[] sites,int budget)
        {
            var order=new int[Math.Max(0,Math.Min(sites.Length,budget))];
            var distance=Enumerable.Repeat(float.MaxValue,sites.Length).ToArray();
            int next=0;
            for(int i=0;i<order.Length;i++)
            {
                int picked=order[i]=next;
                distance[picked]=-1;
                float best=-1;
                for(int j=0;j<sites.Length;j++)
                {
                    if(distance[j]<0) continue;
                    distance[j]=Math.Min(distance[j],sites[j].DistanceSquared(sites[picked]));
                    if(distance[j]>best) { best=distance[j]; next=j; }
                }
            }
            return order;
        }

        internal sealed class Node
        {
            internal Point Position;
            internal float Connect, Cover, Clearance;
            internal int Network, Cost, FuelSource;
            internal long Generation;
            internal bool Wind;
        }

        internal sealed class Load
        {
            internal Point Position;
            internal long Work;
            internal bool NewConstruction;
        }

        private sealed class State
        {
            internal List<Margin> Margins;
            internal bool StartingFuel;
            internal int[] Sites;
            internal int Cost;
            internal long Unserved;
            internal long ExistingDeficit;
            internal double ReachPenalty;
        }

        // Candidate arrays dominate the cost of dense industrial grids. Keep
        // only the best distinct sets and reuse the discarded state's storage.
        private static bool Extend(State next,State prior,int index,Node[] candidates)
        {
            int slot=0;
            for(int i=0;i<prior.Sites.Length;i++)
            {
                int current=prior.Sites[i];
                if(current==index || Conflicts(candidates[current],candidates[index])) return false;
                if(current<index) next.Sites[slot++]=current;
                else next.Sites[i+1]=current;
            }
            next.Sites[slot]=index;
            next.Cost=prior.Cost+candidates[index].Cost;
            next.Unserved=next.ExistingDeficit=0;
            next.ReachPenalty=0;
            return true;
        }

        private static int Compare(State a,State b)
        {
            int order=a.Unserved.CompareTo(b.Unserved);
            if(order==0) order=a.ExistingDeficit.CompareTo(b.ExistingDeficit);
            if(order==0) order=a.ReachPenalty.CompareTo(b.ReachPenalty);
            if(order==0) order=a.Cost.CompareTo(b.Cost);
            return order;
        }

        private static State Keep(List<State> beam,State trial,int width)
        {
            int pos=beam.Count;
            for(;pos>0;pos--)
            {
                State other=beam[pos-1];
                int order=Compare(trial,other);
                if(order>0) break;
                if(order==0)
                {
                    // Equal scores retain visit order. An evicted duplicate
                    // cannot outrank the survivors of a fixed-width beam.
                    for(int i=pos-1;i>=0 && Compare(trial,beam[i])==0;i--)
                    {
                        int j=0;
                        while(j<trial.Sites.Length && trial.Sites[j]==beam[i].Sites[j]) j++;
                        if(j==trial.Sites.Length) return trial;
                    }
                    break;
                }
            }
            if(pos>=width) return trial;
            State recycled=null;
            if(beam.Count==width)
            {
                recycled=beam[width-1];
                beam.RemoveAt(width-1);
            }
            beam.Insert(pos,trial);
            return recycled;
        }
        // BuildTool_Click checks the distance between node centres separately
        // from the model colliders, also for a pole next to a generator.
        internal const float NodeSpacing = 3.5f, WindSpacing = 10.5f, GeothermalSpacing = 12f;

        internal static bool Conflicts(Node first, Node second)
        {
            if (first.FuelSource > 0 && first.FuelSource == second.FuelSource) return true;
            float clearance = Math.Max(first.Wind && second.Wind ? WindSpacing : NodeSpacing,
                first.Clearance + second.Clearance);
            return first.Position.DistanceSquared(second.Position) < clearance * clearance;
        }

        // Upper bound only. A new load already in an old grid's coverage is
        // assigned to that grid or a lower numbered one. An isolated generator
        // cannot take it away. Count each physical fuel outlet at most once.
        internal static bool EnoughGeneration(Node[] existing,IDictionary<int,long> spare,Load[] loads,
            Node[] candidates,int maxAdditions)
        {
            long demand=0,positive=0;
            foreach(var pair in spare) if(pair.Value>0) positive+=pair.Value;
            int forced=int.MaxValue;
            foreach(var load in loads)
            {
                if(!load.NewConstruction || load.Work<=0) continue;
                demand+=load.Work;
                foreach(var node in existing)
                    if(node.Network>0 && node.Network<forced &&
                        node.Position.DistanceSquared(load.Position)<=node.Cover*node.Cover)
                        forced=node.Network;
            }
            if(forced<int.MaxValue)
            {
                long least=long.MaxValue;
                foreach(var pair in spare)
                    if(pair.Key>0 && pair.Key<=forced) least=Math.Min(least,Math.Max(0L,-pair.Value));
                if(least<long.MaxValue) demand+=least;
            }
            if(positive>=demand) return true;
            int limit=Math.Min(maxAdditions,candidates.Length);
            if(limit<=0) return false;
            var best=new long[limit];
            Dictionary<int,long> fuel=null;
            foreach(var node in candidates)
            {
                if(node.Generation<=0) continue;
                if(node.FuelSource<=0) AddGeneration(best,node.Generation);
                else
                {
                    if(fuel==null) fuel=new Dictionary<int,long>();
                    long prior;
                    if(!fuel.TryGetValue(node.FuelSource,out prior) || prior<node.Generation)
                        fuel[node.FuelSource]=node.Generation;
                }
            }
            if(fuel!=null) foreach(long output in fuel.Values) AddGeneration(best,output);
            foreach(long output in best) positive+=output;
            return positive>=demand;
        }

        private static void AddGeneration(long[] best,long output)
        {
            int i=best.Length-1;
            if(output<=best[i]) return;
            while(i>0 && output>best[i-1]) { best[i]=best[i-1]; --i; }
            best[i]=output;
        }

        internal static int[] Find(Node[] existing, IDictionary<int, long> spare, Load[] loads,
            Node[] candidates, int maxAdditions, int beamWidth)
        {
            var baseline = new State { Sites = new int[0] };
            Evaluate(baseline, existing, spare, loads, candidates);
            if (baseline.Unserved == 0)
                return baseline.Sites;
            if(!EnoughGeneration(existing,spare,loads,candidates,maxAdditions)) return null;
            var survey = maxAdditions>0 && candidates.Length>0 && (long)loads.Length*candidates.Length<=1000000 &&
                existing.All(n=>n.Network>0) && candidates.All(n=>n.Network==0)
                ? new PowerSurvey(existing,spare,loads,candidates,Math.Min(maxAdditions,candidates.Length)) : null;
            var frontier = new List<State> { baseline };
            State best = null;
            for (int depth = 0; depth < maxAdditions && frontier.Count > 0; depth++)
            {
                var following = new List<State>();
                State next=null;
                do
                {
                    following.Clear();
                    foreach(State state in frontier)
                    for(int index=0;index<candidates.Length;index++)
                    {
                        if(best!=null && state.Cost+candidates[index].Cost>=best.Cost) continue;
                        if(next==null) next=new State { Sites=new int[depth+1] };
                        if(!Extend(next,state,index,candidates)) continue;
                        if(survey!=null) survey.Score(next);
                        else Evaluate(next,existing,spare,loads,candidates);
                        if(next.Unserved==0)
                        {
                            best=next;
                            next=null;
                        }
                        else if(depth+1<maxAdditions) next=Keep(following,next,beamWidth);
                    }
                    // A cheaper complete plan found late can invalidate a
                    // survivor. Replay this depth with the final cost ceiling
                    // so cheap alternatives are not lost on the next pass.
                } while(best!=null && following.Any(p=>p.Cost>=best.Cost));
                frontier=following;
            }
            return best == null ? null : best.Sites;
        }

        internal static bool CanServe(Node[] existing, IDictionary<int, long> spare, Load[] loads, Node[] planned)
        {
            var state = new State { Sites = Enumerable.Range(0,planned.Length).ToArray() };
            Evaluate(state,existing,spare,loads,planned);
            return state.Unserved == 0;
        }

        // The same poles and consumers are evaluated for every subset in this
        // search. Collapse each existing network once and cache exact distances.
        // Only the selected new nodes can join networks or change load coverage.
        private sealed class PowerSurvey
        {
            private readonly int[] networks, parents, priority;
            private readonly long[] spare, available, requested, reserved;
            private readonly Load[] loads;
            private readonly Node[] candidates;
            private readonly int[][] joins, covers;
            private readonly double[] initialGap, gaps;
            private readonly bool[] covered;

            internal PowerSurvey(Node[] existing,IDictionary<int,long> power,Load[] demand,Node[] options,int depth)
            {
                candidates=options;
                loads=demand;
                networks=existing.Select(n=>n.Network).Distinct().ToArray();
                spare=networks.Select(id=>power[id]).ToArray();
                int size=networks.Length+depth;
                parents=new int[size];
                priority=new int[size];
                available=new long[size];
                requested=new long[size];
                reserved=new long[size];
                var index=new Dictionary<int,int>();
                for (int i=0;i<networks.Length;i++) index.Add(networks[i],i);
                var groups=existing.Select(n=>index[n.Network]).ToArray();
                var touched=new List<int>();
                var seen=new bool[networks.Length];
                joins=new int[options.Length][];
                for (int i=0;i<options.Length;i++)
                {
                    touched.Clear();
                    for (int j=0;j<existing.Length;j++)
                    {
                        int group=groups[j];
                        if (seen[group]) continue;
                        float reach=Math.Max(options[i].Connect,existing[j].Connect);
                        if (options[i].Position.DistanceSquared(existing[j].Position)>reach*reach) continue;
                        touched.Add(group);
                        seen[group]=true;
                    }
                    joins[i]=touched.ToArray();
                    foreach (int group in touched) seen[group]=false;
                }
                covers=new int[demand.Length][];
                initialGap=new double[demand.Length];
                gaps=new double[demand.Length*options.Length];
                covered=new bool[gaps.Length];
                for (int i=0;i<demand.Length;i++)
                {
                    touched.Clear();
                    var point=demand[i].Position;
                    double gap=double.PositiveInfinity;
                    for (int j=0;j<existing.Length;j++)
                    {
                        int group=groups[j];
                        if (seen[group]) continue;
                        float distance=existing[j].Position.DistanceSquared(point), cover=existing[j].Cover;
                        if (distance<=cover*cover)
                        {
                            touched.Add(group);
                            seen[group]=true;
                        }
                        else if (touched.Count==0 && demand[i].NewConstruction)
                            gap=Math.Min(gap,Math.Max(0,Math.Sqrt(distance)-cover));
                    }
                    covers[i]=touched.ToArray();
                    foreach (int group in touched) seen[group]=false;
                    initialGap[i]=gap;
                    for (int j=0;j<options.Length;j++)
                    {
                        int k=i*options.Length+j;
                        float distance=options[j].Position.DistanceSquared(point), cover=options[j].Cover;
                        covered[k]=distance<=cover*cover;
                        if (touched.Count==0 && demand[i].NewConstruction && !covered[k])
                            gaps[k]=Math.Max(0,Math.Sqrt(distance)-cover);
                    }
                }
            }

            internal void Score(State state)
            {
                int start=networks.Length, count=start+state.Sites.Length;
                for (int i=0;i<count;i++)
                {
                    parents[i]=i;
                    available[i]=requested[i]=reserved[i]=0;
                    priority[i]=int.MaxValue;
                }
                for (int i=0;i<state.Sites.Length;i++)
                {
                    int option=state.Sites[i];
                    foreach (int group in joins[option]) Join(parents,group,start+i);
                    var node=candidates[option];
                    for (int j=0;j<i;j++)
                    {
                        var prior=candidates[state.Sites[j]];
                        float reach=Math.Max(prior.Connect,node.Connect);
                        if (node.Position.DistanceSquared(prior.Position)<=reach*reach)
                            Join(parents,start+j,start+i);
                    }
                }
                for (int i=0;i<start;i++)
                {
                    int root=Root(parents,i);
                    available[root]+=spare[i];
                    priority[root]=Math.Min(priority[root],networks[i]);
                }
                for (int i=0;i<state.Sites.Length;i++)
                    available[Root(parents,start+i)]+=candidates[state.Sites[i]].Generation;
                for (int i=0;i<loads.Length;i++)
                {
                    int group=-1;
                    foreach (int existing in covers[i])
                    {
                        int root=Root(parents,existing);
                        if (group<0 || priority[root]<priority[group]) group=root;
                    }
                    int offset=i*candidates.Length;
                    double gap=initialGap[i];
                    for (int j=0;j<state.Sites.Length;j++)
                    {
                        int k=offset+state.Sites[j];
                        if (!covered[k])
                        {
                            if (group<0) gap=Math.Min(gap,gaps[k]);
                            continue;
                        }
                        int root=Root(parents,start+j);
                        if (group<0 || priority[root]<priority[group]) group=root;
                    }
                    var load=loads[i];
                    if (group>=0)
                    {
                        if (load.NewConstruction) requested[group]+=load.Work;
                        else reserved[group]+=load.Work;
                    }
                    else if (load.NewConstruction)
                    {
                        state.Unserved+=load.Work;
                        state.ReachPenalty+=double.IsInfinity(gap)?1000:gap;
                    }
                }
                for (int i=0;i<count;i++)
                {
                    state.Unserved+=Math.Max(0,requested[i]-Math.Max(0,available[i]-reserved[i]));
                    if (requested[i]>0) state.ExistingDeficit+=Math.Max(0L,reserved[i]-available[i]);
                }
            }
        }

        // A fuel builder can use the standing reserve to light the plant.
        // Charge all committed consumers, including other work already in progress.
        internal static bool StartingCircuit(Node[] existing, IDictionary<int,long> firm, IDictionary<int,long> demand,
            Load[] loads, Node[] planned,List<Margin> margins)
        {
            var state=new State { Sites=Enumerable.Range(0,planned.Length).ToArray(), StartingFuel=true, Margins=margins };
            Evaluate(state,existing,firm,loads,planned,demand);
            return state.Unserved==0;
        }

        internal static bool WithMargin(Node[] existing, IDictionary<int,long> firm, IDictionary<int,long> demand,
            Load[] loads, Node[] planned)
        {
            return WithMargin(existing,firm,demand,loads,planned,null);
        }

        internal sealed class Margin
        {
            internal int[] Grids;
            internal long Design,Firm,Draw,Generation,Shortage;
            // Price against the live generators. Unbuilt wind in the rejected
            // preview cannot be sold a second time as part of a district.
            internal long LiveGap
            {
                get { return Math.Max(0,PhaseADecisions.GridQuote.Required(Design+Draw)-Firm); }
            }
            internal bool Fundable
            {
                get { return Draw>0 && Shortage>0 && LiveGap>0 && Grids!=null && Grids.Length>0; }
            }
            public override string ToString()
            {
                return string.Join("+",Grids)+":"+Design+"/"+Firm+"/"+Draw+"/"+Generation+"/"+Shortage;
            }
        }

        internal static bool WithMargin(Node[] existing, IDictionary<int,long> firm, IDictionary<int,long> demand,
            Load[] loads, Node[] planned,List<Margin> margins)
        {
            var state = new State { Sites = Enumerable.Range(0,planned.Length).ToArray() };
            state.Margins=margins;
            Evaluate(state, existing, firm, loads, planned, demand);
            return state.Unserved == 0;
        }

        private static void Evaluate(State state, Node[] existing, IDictionary<int, long> spare, Load[] loads,
            Node[] candidates, IDictionary<int,long> design = null)
        {
            var nodes = new Node[existing.Length + state.Sites.Length];
            Array.Copy(existing, nodes, existing.Length);
            for (int i = 0; i < state.Sites.Length; i++)
                nodes[existing.Length + i] = candidates[state.Sites[i]];

            var parents = new int[nodes.Length];
            var networks = new Dictionary<int, int>();
            for (int i = 0; i < nodes.Length; i++)
            {
                parents[i] = i;
                Node node = nodes[i];
                if (node.Network > 0)
                {
                    int representative;
                    if (networks.TryGetValue(node.Network, out representative))
                        Join(parents, representative, i);
                    else
                        networks.Add(node.Network, i);
                    continue;
                }
                for (int j = 0; j < i; j++)
                {
                    float reach = Math.Max(nodes[j].Connect, node.Connect);
                    if (node.Position.DistanceSquared(nodes[j].Position) <= reach * reach)
                        Join(parents, j, i);
                }
            }

            var available = new long[nodes.Length];
            var requested = new long[nodes.Length];
            var reserved = new long[nodes.Length];
            var priority = new int[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
                priority[i] = int.MaxValue;
            foreach (KeyValuePair<int, int> entry in networks)
            {
                int root = Root(parents, entry.Value);
                available[root] += spare[entry.Key];
                if (design != null) reserved[root] += design[entry.Key];
                priority[root] = Math.Min(priority[root], entry.Key);
            }
            for (int i = existing.Length; i < nodes.Length; i++)
                available[Root(parents, i)] += nodes[i].Generation;

            foreach (Load load in loads)
            {
                int group = -1;
                double gap = double.PositiveInfinity;
                for (int i = 0; i < nodes.Length; i++)
                {
                    Node node = nodes[i];
                    float distance = node.Position.DistanceSquared(load.Position);
                    gap = Math.Min(gap, Math.Max(0, Math.Sqrt(distance) - node.Cover));
                    if (distance > node.Cover * node.Cover)
                        continue;
                    int root = Root(parents, i);
                    if (group < 0 || priority[root] < priority[group])
                        group = root;
                }
                if (group >= 0)
                {
                    if (load.NewConstruction)
                        requested[group] += load.Work;
                    else
                        reserved[group] += load.Work;
                }
                else if (load.NewConstruction)
                {
                    state.Unserved += load.Work;
                    state.ReachPenalty += double.IsInfinity(gap) ? 1000 : gap;
                }
            }
            if (design != null)
            {
                // Only touched components owe reserve. Priority and coverage are identical to CanServe.
                var touched = new HashSet<int>();
                for (int i=existing.Length; i<nodes.Length; ++i) touched.Add(Root(parents,i));
                for (int i=0; i<nodes.Length; ++i)
                {
                    if (requested[i]==0 && !touched.Contains(i)) continue;
                    var quote = new PhaseADecisions.GridQuote(i+1);
                    quote.Load(i+1,1,reserved[i]);
                    quote.Load(i+1,2,requested[i]);
                    quote.Supply(i+1,1,available[i]);
                    long shortfall=state.StartingFuel ? Math.Max(0,reserved[i]+requested[i]-available[i]) : quote.Shortage;
                    state.Unserved += shortfall;
                    if (state.Margins!=null)
                    {
                        var ids=networks.Where(n=>Root(parents,n.Value)==i).Select(n=>n.Key).OrderBy(id=>id).ToArray();
                        long live=ids.Sum(id=>spare[id]);
                        state.Margins.Add(new Margin { Grids=ids,Design=reserved[i],Firm=live,Draw=requested[i],
                            Generation=available[i]-live,Shortage=shortfall });
                    }
                }
                return;
            }
            for (int i = 0; i < nodes.Length; i++)
            {
                state.Unserved += Math.Max(0, requested[i] - Math.Max(0, available[i] - reserved[i]));
                // A turbine can pay down an existing deficit before any power reaches the new load.
                if (requested[i] > 0)
                    state.ExistingDeficit += Math.Max(0L, reserved[i] - available[i]);
            }
        }

        private static void Join(int[] parents, int first, int second)
        {
            parents[Root(parents, second)] = Root(parents, first);
        }

        private static int Root(int[] parents, int node)
        {
            while (node != parents[node])
            {
                parents[node] = parents[parents[node]];
                node = parents[node];
            }
            return node;
        }
    }
}
