using System;
using System.Collections.Generic;

namespace DspLayoutPlanner
{
    // Values are joules per simulation tick. Neither a storage discharge
    // nor a clear instant at noon can be used to retire permanent generation.
    internal static class GridReserve
    {
        internal static long RetainedCapacity(long demand,long supply,long wind,long owned)
        {
            if(supply<=0 || demand<=0 || owned<=0 || wind<=0) return supply;
            long restart=(long)Math.Ceiling(demand*0.15);
            long replaceable=Math.Min(owned,Math.Max(0,wind-restart));
            return Math.Max(1,supply-replaceable);
        }

        internal static bool Prefer(double cost,int turbines,double incumbent,int previousTurbines)
        {
            return cost>=0 && !double.IsInfinity(cost) &&
                (double.IsPositiveInfinity(incumbent) || turbines<previousTurbines ||
                    turbines==previousTurbines && cost<incumbent);
        }

        internal static bool CanRetire(long firm,long selfStarting,long wind,long design,long peak,long live,long renewable=0)
        {
            long load=Math.Max(design,peak);
            if(wind<=0 || load<=0 || firm<=selfStarting || selfStarting<wind || live<wind) return false;
            long margin=Math.Max(wind,(long)Math.Ceiling(load*0.15));
            // Preserve passive boot power above the 10% inserter cutout, even
            // after a supply disruption, and retain headroom on the live grid.
            return renewable>=0 && renewable<=firm-selfStarting && selfStarting-wind+renewable>=Math.Ceiling(load*0.15) &&
                Math.Min(firm,live)-wind-load>=margin;
        }

        internal static bool ConnectedWithout(int count,int removed,Func<int,IEnumerable<int>> adjacent)
        {
            if(count<2 || removed<0 || removed>=count) return false;
            int start=removed==0 ? 1 : 0;
            var queue=new int[count];
            var seen=new bool[count];
            seen[removed]=seen[start]=true;
            queue[0]=start;
            int last=1;
            for(int index=0;index<last;index++)
            {
                var links=adjacent(queue[index]);
                if(links==null) return false;
                foreach(int next in links)
                {
                    if(next<0 || next>=count) return false;
                    if(seen[next]) continue;
                    seen[next]=true;
                    queue[last++]=next;
                }
            }
            return last==count-1;
        }
    }
}
