using System;

namespace DspLayoutPlanner
{
    internal static class LaunchSimulation
    {
        // A ship may deliver several cycles of fuel at once. Judge a dry
        // belt against the observed interval, not only the silo's fire rate.
        internal sealed class FeedClock
        {
            private long committed=-1, last=-1, gap, inspect;

            internal bool Resumed(long launched,long loaded)
            {
                return loaded>0 || committed>=0 && launched>committed;
            }

            internal long Observe(long tick,long launched,long loaded,double rate)
            {
                if (tick<last || launched<committed) { last=committed=-1; gap=0; }
                if (launched!=committed || loaded>0)
                {
                    if (last>=0)
                        gap=Math.Max(gap*31/32,Math.Min(28800,tick-last));
                    last=tick;
                    committed=launched;
                    inspect=tick+Math.Max(3600,Math.Max(gap*3/2,(long)Math.Ceiling(10800/Math.Max(0.01,rate))));
                }
                return tick<inspect ? -1 : tick-inspect;
            }

            internal void Refilled(long tick) { inspect=Math.Max(inspect,tick+3600); }
        }

        internal sealed class PortReview
        {
            private int layout=-1;
            private long next,earliest;
            internal bool Begin(long tick,int revision,long demand,int loaded,int refill)
            {
                if(refill<=0 || loaded<refill/2 || demand-loaded<=refill || tick<earliest ||
                    tick<next && layout==revision) return false;
                layout=revision;
                earliest=tick+90;
                next=tick+3600;
                return true;
            }
        }

        internal sealed class Progress
        {
            private long deadline, lastDelivered, lastFlight;

            internal void Reset() { deadline = 0; }
            internal void Extend(long ticks) { if (deadline != 0) deadline += ticks; }

            internal bool Stalled(long tick, long demand, long delivered, long flight, long grace)
            {
                if (demand <= 0) { Reset(); return false; }
                if (deadline == 0 || lastDelivered != delivered || lastFlight != flight)
                {
                    lastDelivered = delivered;
                    lastFlight = flight;
                    deadline = tick + grace;
                }
                return tick >= deadline;
            }
        }

        internal static bool ServiceRockets(long rocketNeed, long sailNeed, bool siloBank, bool ejectorBank,
            long siloOverdue, long ejectorOverdue)
        {
            if (rocketNeed <= 0) return false;
            if (sailNeed <= 0) return true;
            if (siloBank && siloOverdue >= 0 && siloOverdue >= ejectorOverdue) return true;
            if (ejectorBank && ejectorOverdue >= 0) return false;
            return !siloBank;
        }

        internal static long Uncommitted(long remaining, long inFlight, long loaded)
        {
            return Math.Max(0, remaining - Math.Max(0, inFlight) - Math.Max(0, loaded));
        }

        internal static bool ShellComplete(long structure, long deliveredStructure, long cells, long deliveredCells, long layerEnergy)
        {
            return structure > 0 && cells > 0 && deliveredStructure == structure && deliveredCells == cells && layerEnergy > 0;
        }

        internal static bool CanAim(double sine)
        {
            // Limits used by EjectorComponent.InternalUpdate when checking the selected orbit.
            return sine >= 0.08715574 && sine <= 0.8660254;
        }

        internal static double FinishMinutes(long remaining, double incoming, double launcherRate, double setupMinutes)
        {
            double throughput = Math.Min(incoming, launcherRate);
            return throughput > 0 ? Math.Max(0, setupMinutes) + remaining / throughput : double.PositiveInfinity;
        }

        internal static bool ShortensLaunch(long remaining, double active, double addition, double setup, double otherMinutes)
        {
            if (remaining <= 0 || addition <= 0) return false;
            double before = active > 0 ? remaining / active : double.PositiveInfinity;
            double after = ResearchSupply.ProductionFinish(remaining, active, addition, setup);
            return Math.Max(after, otherMinutes) + 0.0001 < Math.Max(before, otherMinutes);
        }

        // Other launchers have independent supplies. The existing and new launchers on
        // this warehouse share one opening balance and one physical replenishment rate.
        // Revalidate an already quoted export. A gap between receipts does not
        // sever a working inlet. Keep forecasts on the measured rate below.
        internal static bool ExportReady(long units,long stock,double measured,bool connected,double draw)
        {
            return units>0 && (stock>=units || measured>0 ||
                connected && stock>=Math.Max(1,Math.Ceiling(draw)));
        }

        internal static double WarehouseFinish(long units, double other, double shared, double addition,
            double setup, long stock, double inlet)
        {
            if (units <= 0) return 0;
            double baseline = other + shared > 0 ? units / (other + shared) : double.PositiveInfinity;
            if (units > stock) baseline = Math.Max(baseline, other + inlet > 0 ? (units-stock)/(other+inlet) : double.PositiveInfinity);
            if (baseline <= setup || addition <= 0) return baseline;
            double shipped = shared * setup;
            if (shipped > stock + inlet * setup) shipped = stock + inlet * setup;
            double left = Math.Max(0, units - other * setup - shipped);
            // Do not presume a full warehouse banked any excess inlet during construction.
            double balance = Math.Max(0, stock - Math.Max(0, shipped - inlet * setup));
            double minutes = left / (other + shared + addition);
            if (left > balance) minutes = Math.Max(minutes, other + inlet > 0 ? (left-balance)/(other+inlet) : double.PositiveInfinity);
            return setup + minutes;
        }

        internal static double AbsorptionMinutes(int longestUnreserved, int interval)
        {
            // The first order can occur immediately. The common final travel time follows both schedules.
            return Math.Max(0, longestUnreserved - 1) * (double)Math.Max(0,interval) / 3600;
        }

        internal static long SailHeadroom(int unreserved, int ordered, double lifeSeconds, int absorbInterval)
        {
            if (absorbInterval <= 0 || lifeSeconds <= 0) return Math.Max(0, ordered);
            long opportunities = (long)Math.Floor(lifeSeconds * 60 / absorbInterval);
            return Math.Max(0, ordered) + Math.Min(Math.Max(0, unreserved), opportunities);
        }

        internal static int Simulate(bool[] visible, int sampleTicks, int chargeFrames, int coolFrames, double power)
        { return Simulate(visible,sampleTicks,chargeFrames,coolFrames,power,null); }

        internal static int Simulate(bool[] visible,int sampleTicks,int chargeFrames,int coolFrames,
                                     double power,int[] firedBySample)
        {
            if (firedBySample!=null)
            {
                if (firedBySample.Length!=visible.Length) throw new ArgumentException("horizon mismatch");
                Array.Clear(firedBySample,0,firedBySample.Length);
            }
            int sample=-1;
            if (sampleTicks<=0 || chargeFrames<=0 || coolFrames<=0 || power<0.1)
                return 0;
            int speed = (int)(power * 10000 + 0.1);
            int charge = chargeFrames * 10000, cool = coolFrames * 10000;
            int progress = 0, fired = 0;
            bool cooling = false;
            foreach (bool window in visible)
            {
                ++sample; int ticks=sampleTicks;
                if (!window && !cooling && progress > 0)
                {
                    progress = (int)((long)progress * cool / charge);
                    cooling = true;
                }
                while (ticks > 0)
                {
                    if (cooling)
                    {
                        int spent = Math.Min(ticks, Math.Max(1, (progress + speed - 1) / speed));
                        ticks -= spent;
                        progress -= speed * spent;
                        if (progress <= 0)
                        {
                            progress = 0;
                            cooling = false;
                        }
                        continue;
                    }
                    if (!window)
                        break;
                    int work = Math.Min(ticks, (charge - progress + speed - 1) / speed);
                    ticks -= work;
                    progress += speed * work;
                    if (progress >= charge)
                    {
                        ++fired; if (firedBySample!=null) ++firedBySample[sample];
                        cooling = true;
                        progress = cool;
                    }
                }
            }
            return fired;
        }
    }
}

namespace DspLayoutPlanner
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    internal static class PhaseCPolicy
    {

        internal struct Bill { internal double Sails, Cpu, Silicon, D2; }
        // Standard r70/r81/r83 path only. Fractional per-minute rates stay unrounded.
        internal static Bill Roots(double r, double e, double p, double g, double f)
        {
            double chips = 2*r + g/2, cpu = 6*r + 2*chips + 2*p;
            return new Bill { Sails = e + 6*r, Cpu = cpu, Silicon = 4*cpu + 2*p + 6*r,
                              D2 = 10*(4*r + f) + 5*g };
        }
        internal static long SailBill(long r, long cells, int efficiency)
        {
            if (r < 0 || cells < 0 || efficiency < 1 || efficiency > 100)
                throw new ArgumentOutOfRangeException();
            return checked(6*r + (100*cells + efficiency - 1)/efficiency);
        }
        internal static long Kits(int target, int installed, long held, int pending)
        {
            if (target < 0 || installed < 0 || held < 0 || pending < 0)
                throw new ArgumentOutOfRangeException();
            return Math.Max(0L, (long)target - installed - pending - Math.Min(held, target));
        }

        // Stable candidate indices, never item IDs. score sees a complete ordered subset.
        internal static int[] BestBundle(int count, Func<int[],double> score)
        {
            if (count < 0 || count > 6) throw new ArgumentOutOfRangeException("count");
            int[] best = new int[0];
            double before = score(best), time = before;
            for (int size=1; size<=Math.Min(count,3); ++size)
            {
                int[] prefix = new int[size];
                Action<int,int> visit = null;
                visit = (depth, mask) => {
                    if (depth == prefix.Length)
                    {
                        var order = (int[])prefix.Clone();
                        double finish = score(order);
                        if (finish >= 0 && finish + 0.0001 < before && finish < time)
                        { best = order; time = finish; }
                        return;
                    }
                    for (int i=0; i<count; ++i)
                        if ((mask & (1<<i)) == 0)
                        {
                            prefix[depth] = i;
                            visit(depth+1, mask | (1<<i));
                        }
                };
                visit(0,0);
            }
            return best;
        }

        // Gross includes live absorptions. eligible sums ONLY unreserved slots at SP-complete nodes.
        internal static long OpenCells(long cells, long absorbed, long ordered, long eligible, long gross, long other)
        {
            if (other < 0 || gross < other || ordered < 0 || gross-other < ordered ||
                cells < 0 || absorbed < 0 || cells-absorbed < ordered || eligible <= 0) return 0;
            long free = gross-other-ordered;
            return LaunchSimulation.Uncommitted(Math.Min(cells-absorbed-ordered,eligible),free,0);
        }

        internal sealed class Preparation
        {
            private long poll = -1, review = -1, revision;
            private int latitude;
            internal bool Poll(long tick, bool home)
            {
                if (!home || (poll >= 0 && tick >= poll && tick-poll < 6)) return false;
                poll = tick;
                return true;
            }
            internal bool Review(long tick, int lat, long rev)
            {
                if (review >= 0 && tick >= review && tick-review < 1800 &&
                    latitude == lat && revision == rev) return false;
                review = tick;
                latitude = lat;
                revision = rev;
                return true;
            }
        }
        internal static bool CanHandoff(int latitude, bool same, bool closed, bool busy)
        {
            return latitude >= 75 && same && closed && !busy;
        }

        internal static double Rate(int count, double per, double production, double feed)
        {
            return Math.Max(0, Math.Min(count*per, Math.Min(production,feed)));
        }

        // Constant-window screening estimate only. flight is the CP terminal lag in minutes.
        // The event evaluator handles staggered gates, ordered arrivals and changing visibility.
        internal static double Finish(long sp, long cp, double r, double e, double eta,
                                      int nodes, int interval, int longest, double flight)
        {
            if (sp > 0 && !(r > 0) || cp > 0 && (!(e > 0) || !(eta > 0 && eta <= 1) ||
                interval <= 0 || nodes <= 0)) return double.PositiveInfinity;
            double spTime = sp == 0 ? 0 : sp/r;
            double bulk = cp == 0 ? 0 : cp/Math.Min(e*eta, nodes*3600.0/interval);
            return Math.Max(spTime, flight + Math.Max(bulk,
                LaunchSimulation.AbsorptionMinutes(longest,interval)));
        }

        internal static int GapShots(int[] active, int[] candidate)
        {
            if (active.Length != candidate.Length) throw new ArgumentException("different horizon");
            int shots = 0;
            for (int i=0; i<active.Length; ++i) if (active[i]==0) shots += candidate[i];
            return shots;
        }

        // Synchronous parity harness for ranking experiments. The sliced adapter uses the
        // same comparison after the exact iterator completes, never on a pending yield.
        internal static T[] VerifyRoute<T>(T[] hint, Func<T[]> exact, Action mismatch)
        {
            T[] route=exact();
            if (hint==null ? route!=null : route==null || !hint.SequenceEqual(route)) mismatch();
            return route;
        }

        [Flags] internal enum Fault
        {
            None=0, JointCannotLift=1, SorterConflict=2, ElevatedConflict=4, StackConflict=8,
            ForeignOwner=16, MissingRecipe=32, InvalidPort=64, Unfunded=128, Unreachable=256,
            InvalidBody=512, MissingProof=1024
        }
        internal static bool CanQuote(int[] expected, int[] live, long[] claims, long[] current,
                                      Fault failure, int objects, int width, int height)
        {
            if (failure!=0 || objects<1 || objects>320 || width<1 || height<1 || width>36 || height>24 ||
                expected==null || live==null || claims==null || current==null || expected.Length==0 ||
                expected.Length!=live.Length || live.Length!=claims.Length || live.Length!=current.Length)
                return false;
            for (int i=0; i<live.Length; ++i)
            {
                int j=live[i];
                if (j<0 || j>=live.Length || j==i || expected[i]!=j || live[j]!=i ||
                    claims[i]<=0 || claims[i]!=current[i]) return false;
            }
            return true;
        }

        internal struct Load
        {
            internal readonly int Planet, Entity, Ammo, Purpose, Count;
            internal readonly bool Verified;
            internal Load(int planet,int entity,int ammo,int purpose,int count,bool verified)
            {
                Planet=planet; Entity=entity; Ammo=ammo; Purpose=purpose; Count=count; Verified=verified;
            }
        }

        internal static long Credit(IEnumerable<Load> rows, int planet, int ammo, int purpose)
        {
            // Pass observations of a single coherent revision only. Disagreeing aliases
            // require a live resurvey, never choose the most favorable observation.
            long total=0;
            foreach (var launcher in rows.Where(r=>r.Planet==planet && r.Entity>0).GroupBy(r=>r.Entity))
            {
                int n=launcher.First().Count;
                if (n>0 && launcher.All(r=>r.Verified && r.Ammo==ammo && r.Purpose==purpose && r.Count==n))
                    total=checked(total+n);
            }
            return total;
        }

        // True only when every free cell is part of the same flat rectangular strip.
        // An empty or irregular patch is forwarded to the existing MaxRects scan.
        internal static bool Uniform(uint[] rows, int width, out FreePlots.Rect result)
        {
            result=default(FreePlots.Rect);
            if (rows==null || width<1 || width>31) return false;
            int y=0;
            while (y<rows.Length && rows[y]==0) ++y;
            if (y==rows.Length) return false;
            uint mask=rows[y];
            if ((mask>>width)!=0) return false;
            int x=0, w=0, top=y;
            while ((mask&1u)==0) { ++x; mask>>=1; }
            while ((mask&1u)!=0) { ++w; mask>>=1; }
            if (mask!=0) return false;
            while (top<rows.Length && rows[top]==rows[y]) ++top;
            for (int i=top;i<rows.Length;++i) if (rows[i]!=0) return false;
            result=new FreePlots.Rect(x,y,w,top-y);
            return true;
        }

    }

}
