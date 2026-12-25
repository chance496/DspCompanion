using System;

namespace DspLayoutPlanner
{
    internal sealed class CargoProgress
    {
        internal const long StallTicks = 7200;
        private int entity, item;
        private long deadline;
        private int observed;
        private long lastChange;
        private const long CollectionWindow = 120;
        private bool finishing;
        private long beganPickup;

        // A walk to a lab resets the belt observation window. Give the worker
        // time to take cargo already under its feet before yielding to a lab.
        internal bool FinishingPickup(long tick)
        {
            return finishing && tick >= lastChange && tick - lastChange <= CollectionWindow + 60 &&
                tick >= beganPickup && tick - beganPickup < 5 * CollectionWindow;
        }

        internal bool BatchReady(int buffered, int target, double perMinute, long transitTicks, long tick, bool constructionPickup = false)
        {
            if (tick < lastChange || tick - lastChange > CollectionWindow + 60) finishing=false;
            if (observed != buffered)
            {
                observed = buffered;
                lastChange = tick;
            }
            if (buffered == 0) { finishing=false; return false; }
            long wait = transitTicks + (long)Math.Ceiling(7200 / Math.Max(0.01, perMinute));
            // A nominal one-per-minute steel line can have a shorter reachable
            // tail than its belt length suggests. Take that physical cargo
            // before a parallel research trip can restart the entire wait.
            if (constructionPickup) wait = Math.Min(wait,CollectionWindow);
            bool ready = buffered >= target || tick - lastChange >= wait;
            if (!finishing) beganPickup=tick;
            finishing=constructionPickup && !ready;
            return ready;
        }

        internal bool Stalled(int source, int product, long tick, bool received)
        {
            if (entity != source || item != product || received)
            {
                entity = source;
                item = product;
                deadline = tick + StallTicks;
                observed = 0;
                finishing = false;
                lastChange = tick;
            }
            return tick >= deadline;
        }

        internal void Reset()
        {
            finishing = false;
            entity = 0;
            item = 0;
        }
    }

    internal static class ProductionSimulation
    {
        internal static double MiningPerMinute(int period, float speedScale, int veins)
        {
            return period <= 0 || veins <= 0 ? 0 : 3600.0 * (int)(10000f * speedScale * veins) / period;
        }

        internal static long SharedVeinReserve(int amount, int competingMiners)
        {
            return Math.Max(0, (long)amount) / (1 + Math.Max(0, (long)competingMiners));
        }

        // A vein has four native miner references. Reward both previously
        // uncovered ore and additional extraction speed on a shared deposit.
        internal const int MinerSockets=4;

        private static int Gain(int[] patch,int[] used)
        {
            int value=0;
            foreach(int id in patch)
            {
                if(used[id]>=MinerSockets) return 0;
                value+=used[id]==0 ? 4 : 1;
            }
            return value;
        }

        // Two-site lookahead catches a common greedy trap: placing one large
        // miner in the middle can close both high-yield edge positions.
        internal static int[] MineCluster(int[][] pads,int[] occupied,Func<int,int,bool> separate,int limit)
        {
            var result=new int[Math.Max(0,Math.Min(pads.Length,limit))];
            var used=(int[])occupied.Clone();
            var allowed=new bool[pads.Length];
            for(int i=0;i<allowed.Length;i++) allowed[i]=Gain(pads[i],used)>0;
            int count=0;
            while(count<result.Length)
            {
                int best=-1,score=0,first=0;
                for(int i=0;i<pads.Length;i++)
                {
                    if(!allowed[i]) continue;
                    int reward=Gain(pads[i],used);
                    if(reward==0) { allowed[i]=false; continue; }
                    int extra=0;
                    if(count+1<result.Length)
                    {
                        foreach(int id in pads[i]) ++used[id];
                        for(int j=0;j<pads.Length;j++)
                            if(i!=j && allowed[j] && separate(i,j)) extra=Math.Max(extra,Gain(pads[j],used));
                        foreach(int id in pads[i]) --used[id];
                    }
                    if(reward+extra>score || reward+extra==score && reward>first)
                    {
                        best=i; score=reward+extra; first=reward;
                    }
                }
                if(best<0) break;
                result[count++]=best;
                foreach(int id in pads[best]) ++used[id];
                for(int j=0;j<allowed.Length;j++)
                    if(allowed[j] && (j==best || !separate(best,j))) allowed[j]=false;
            }
            if(count!=result.Length) Array.Resize(ref result,count);
            return result;
        }

        internal static double OilPerMinute(int period, float speedScale, int reserve, float multiplier, float miningCost, long output)
        {
            // Native wells decline per item extracted and cease declining at 2,500 reserves.
            double minimum = Math.Min(reserve, Math.Max(2500.0, reserve - Math.Ceiling(Math.Max(0, miningCost) * (double)output)));
            return period <= 0 || minimum <= 0 ? 0 : 3600.0 * (int)(10000f * speedScale * ((float)minimum * multiplier) + 0.5f) / period;
        }

        internal static long CoProductForOutput(long output, int outputPerCycle, int otherPerCycle)
        {
            long cycles = output / outputPerCycle + (output % outputPerCycle == 0 ? 0 : 1);
            return checked(cycles * otherPerCycle);
        }

        internal static int RelayBatch(double perMinute, double travelSeconds, int inputPerCycle, long remaining, int capacity)
        {
            if (inputPerCycle <= 0 || capacity < inputPerCycle || perMinute <= 0 || travelSeconds < 0)
                return 0;
            double steady = Math.Max(inputPerCycle, Math.Ceiling(perMinute * travelSeconds / 60) + inputPerCycle);
            double batch = remaining > 0 ? Math.Min(remaining, steady) : steady;
            return batch <= capacity ? (int)batch : 0;
        }

        internal static int PendingRelayDelivery(int batch, int stock, long? outstanding, long tick, long lastDelivery)
        {
            if (stock > batch / 4 || tick - lastDelivery < 300)
                return 0;
            return (int)Math.Max(0, Math.Min(batch, outstanding ?? batch));
        }

        private const int TicksPerMinute = 3600;
        private const int Warmup = TicksPerMinute;
        private const int Sample = 2 * TicksPerMinute;
        private const double Precision = 1e-8;

        internal struct Channel
        {
            internal int PerCycle;
            internal double SorterPerMinute;
            internal int BeltPerMinute;
            internal bool Input;
            internal long? SinkCapacity { get; set; }
        }

        // Flow model, independent of Unity. Each row starts empty, runs one minute to
        // prime its machines, then counts actual belt departures over two game minutes.
        // External supply and power are assumed sufficient, with one item per belt slot.
        internal static double Measure(int machines, double cyclesPerMinute, Channel[] channels, int trackedOutput, double? lastCyclesPerMinute = null)
        {
            if (machines <= 0 || cyclesPerMinute <= 0 || channels[trackedOutput].Input)
                throw new ArgumentException("Invalid production simulation parameters.");

            var stock = new int[machines, channels.Length];
            var belts = new double[channels.Length];
            var sink = new long[channels.Length];
            for (int lane = 0; lane < channels.Length; lane++)
                sink[lane] = channels[lane].SinkCapacity ?? long.MaxValue;
            var sorters = new double[machines, channels.Length];
            var time = new double[machines];
            var working = new bool[machines];
            double cycleStep = cyclesPerMinute / TicksPerMinute;
            double lastStep = (lastCyclesPerMinute ?? cyclesPerMinute) / TicksPerMinute;
            int exported = 0;
            for (int tick = 0; tick < Warmup + Sample; tick++)
            {
                for (int lane = 0; lane < channels.Length; lane++)
                {
                    Channel channel = channels[lane];
                    belts[lane] = Math.Min(2, belts[lane] + channel.BeltPerMinute / (double)TicksPerMinute);
                    for (int offset = 0; offset < machines; offset++)
                    {
                        int machine = (offset + tick) % machines;
                        Transfer(lane, machine, channel, tick >= Warmup && lane == trackedOutput,
                            stock, belts, sorters, sink, ref exported);
                    }
                }

                for (int machine = 0; machine < machines; machine++)
                {
                    if (!working[machine] && !StartCycle(machine, channels, stock))
                        continue;
                    working[machine] = true;
                    time[machine] += machine == machines - 1 ? lastStep : cycleStep;
                    while (time[machine] + Precision >= 1)
                    {
                        time[machine] = Math.Max(0, time[machine] - 1);
                        for (int lane = 0; lane < channels.Length; lane++)
                            if (!channels[lane].Input)
                                stock[machine, lane] += channels[lane].PerCycle;
                        working[machine] = StartCycle(machine, channels, stock);
                        if (!working[machine])
                        {
                            time[machine] = 0;
                            break;
                        }
                    }
                }
            }
            return exported * (double)TicksPerMinute / Sample;
        }

        private static void Transfer(int lane, int machine, Channel channel, bool measure, int[,] stock,
            double[] belts, double[,] sorters, long[] sink, ref int exported)
        {
            sorters[machine, lane] = Math.Min(2, sorters[machine, lane] + channel.SorterPerMinute / TicksPerMinute);
            int available = channel.Input ? channel.PerCycle * 6 - stock[machine, lane] : stock[machine, lane];
            if (!channel.Input)
                available = (int)Math.Min(available, sink[lane]);
            int count = Math.Min(available, (int)(Math.Min(belts[lane], sorters[machine, lane]) + Precision));
            if (count <= 0)
                return;
            sorters[machine, lane] -= count;
            belts[lane] -= count;
            stock[machine, lane] += channel.Input ? count : -count;
            if (!channel.Input)
                sink[lane] -= count;
            if (measure)
                exported += count;
        }

        private static bool StartCycle(int machine, Channel[] channels, int[,] stock)
        {
            for (int i = 0; i < channels.Length; i++)
            {
                Channel channel = channels[i];
                if (channel.Input ? stock[machine, i] < channel.PerCycle : stock[machine, i] >= 6 * channel.PerCycle)
                    return false;
            }
            for (int i = 0; i < channels.Length; i++)
                if (channels[i].Input)
                    stock[machine, i] -= channels[i].PerCycle;
            return true;
        }
    }
}
