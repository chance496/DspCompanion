using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // All rates are expressed in finished units/minute. Quote the breakpoints
    // where a new machine, a longer feed or a faster inlet changes the result.
    internal sealed class RestockPlan
    {
        // Five minutes of real demand. A full buffer cannot cancel a sustained deficit.
        internal const int Horizon = 5;
        internal static double Narrower(double target,double perMachine)
        {
            if(!(target>perMachine+0.0001) || !(perMachine>0) || double.IsInfinity(target)) return 0;
            return (Math.Ceiling((target-0.0001)/perMachine)-1)*perMachine;
        }
        internal static double Shortfall(double production, double demand, long held, int reserve)
        {
            return Math.Max(0, demand - production + Math.Max(0L, reserve - held) / (double)Horizon);
        }

        internal static bool CoversSupplierWindow(double production,double demand,long held,int reserve,int ordered)
        {
            // Even if the current supplier stops, the accessible stock covers
            // every connected consumer at full speed through this planning window.
            return ordered==0 && production>0 && demand>production &&
                held-reserve>=Horizon*demand;
        }

        // Charge construction materials to the same order. Output during construction
        // is still useful, but the new capacity starts earning only after commissioning.
        internal static bool Repays(long missing, double current, double extra, double setup, int spent)
        {
            if (missing<=0 || current<=0 || extra<=0 || setup<0 || spent<0 || ! (setup<missing/current)) return false;
            double finish = setup + (missing + (double)spent - current * setup) / (current + extra);
            return finish + 1d / 3600 < missing / current;
        }

        // The quote covers parts and placement. A completed run also measured
        // detours, drone travel and the trip of the first item along the belt.
        internal static double LeadMinutes(double quoted,int lastParts,long lastTicks,int parts)
        {
            if(lastParts<=0 || lastTicks<=0 || parts<=0) return quoted;
            return Math.Max(quoted, lastTicks/3600d * parts/lastParts);
        }

        internal struct Input
        {
            internal readonly double Rate, Minutes;
            internal Input(double rate, double minutes) { Rate = rate; Minutes = minutes; }
        }

        internal sealed class Choice
        {
            internal double Rate, Finish;
            internal int Machines;
        }

        private readonly double perMachine, limit;
        private readonly int machines;
        private readonly List<Input[]> inputs = new List<Input[]>();
        private readonly SortedSet<double> rates = new SortedSet<double>();

        internal RestockPlan(double perMachine, int machines, double inlet)
        {
            this.perMachine = perMachine;
            this.machines = machines;
            limit = Math.Min(inlet, machines * perMachine);
            for (int i = 1; i <= machines && limit > 0; i++)
            {
                rates.Add(Math.Min(i * perMachine,limit));
                if (i * perMachine >= limit) break;
            }
        }

        internal void Require(IEnumerable<Input> sources)
        {
            var quotes = sources.Where(s => s.Rate > 0 && s.Minutes >= 0 && !double.IsInfinity(s.Minutes))
                .OrderBy(s => s.Minutes).ToArray();
            foreach (var source in quotes) rates.Add(Math.Min(limit,source.Rate));
            inputs.Add(quotes);
        }

        internal Choice Fastest(int needed, double existing, Func<int,double> setup)
        {
            if (needed <= 0 || existing < 0 || perMachine <= 0 || inputs.Count == 0) return null;
            double best = existing > 0 ? needed / existing : double.PositiveInfinity;
            Choice winner = null;
            foreach (double rate in rates)
            {
                if (rate < 1) continue;
                int count = Math.Max(1, (int)Math.Ceiling(rate / perMachine - 1e-7));
                if (count > machines) continue;
                double minutes = setup(count);
                if (minutes < 0 || double.IsInfinity(minutes)) continue;
                foreach (var group in inputs)
                {
                    var feed = group.FirstOrDefault(s => s.Rate + 0.0001 >= rate);
                    if (feed.Rate <= 0) { minutes = double.PositiveInfinity; break; }
                    minutes += feed.Minutes;
                }
                if (double.IsInfinity(minutes)) continue;
                double end = BootstrapPolicy.FillMinutes(needed,existing,rate,minutes);
                if (end + 0.0001 >= best) continue;
                best = end;
                winner = new Choice { Rate = rate, Finish = end, Machines = count };
            }
            return winner;
        }
    }
}
