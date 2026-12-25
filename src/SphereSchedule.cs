using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // Single construction crew, parallel production. The forecast supplies net
    // requirements all the way through the last rocket and shell cell. Resolve a
    // small window exactly, commit only its first job, then measure again.
    internal sealed class SphereSchedule
    {
        // A paid workshop may enqueue its own components. After each such job,
        // let the foreground order run unless research is already advancing.
        internal sealed class SupplierTurn
        {
            private long returned=-1, hashes;
            private int topic;

            internal bool Due(long tick,int current,long uploaded)
            {
                return returned<0 || tick<returned || tick-returned>=600 ||
                    current!=topic || hashes!=uploaded;
            }

            internal void ReturnToStudy(long tick,int current,long uploaded)
            {
                topic=current;
                hashes=uploaded;
                returned=tick;
            }
        }

        // Launch actions are indexed by quote identity. Multiple actions can
        // concern the same ammo (for example its producer and its launcher).
        internal static int[] ChooseBundle(int count,Func<int[],double> finish)
        {
            return PhaseCPolicy.BestBundle(count,finish);
        }

        internal static bool FasterAbsorption(long sp,long cp,double rockets,double sails,
            int nodes,int longest,int interval,int after,double minutes)
        {
            if (minutes<=0 || interval<=after || after<=0 || nodes<=0 || cp<=0) return false;
            double before=PhaseCPolicy.Finish(sp,cp,rockets,sails,.9,nodes,interval,longest,0);
            // Conservative serial comparison. No accelerated slots before payment.
            return minutes+PhaseCPolicy.Finish(sp,cp,rockets,sails,.9,nodes,after,longest,0)+.0001<before;
        }

        // price receives the current total non-rocket burn and returns the
        // incremental generation portfolio, total revised burn and net margin.
        internal static bool SolveFuel(double existing,Func<double,Tuple<int,double,double>> price,out double rods)
        {
            int prior=-1;
            rods=existing;
            for (int i=0;i<8;i++)
            {
                var step=price(rods);
                if (step==null || step.Item1<0 || !(step.Item2>=existing) || double.IsInfinity(step.Item2) ||
                    !(step.Item3>0)) break;
                if (step.Item1==prior && Math.Abs(rods-step.Item2)<=.0001)
                { rods=step.Item2; return true; }
                prior=step.Item1;
                rods=step.Item2;
            }
            rods=existing;
            return false;
        }

        internal sealed class Line
        {
            internal readonly int Item;
            internal readonly double Remaining, Existing, Addition, Minutes, Held;
            internal readonly Dictionary<int,double> Bill=new Dictionary<int,double>();
            internal Line(int item,double remaining,double existing,double addition,double minutes,double held)
            {
                Item=item;
                Remaining=Math.Max(0,remaining);
                Existing=Math.Max(0,existing);
                Addition=Math.Max(0,addition);
                Minutes=Math.Max(0,minutes);
                Held=Math.Max(0,held);
            }
            internal void Cost(int item,int count)
            {
                if(count<=0) return;
                double before;
                Bill.TryGetValue(item,out before);
                Bill[item]=before+count;
            }
        }

        private readonly Line[] all;
        private readonly double[] spent, commissioned;
        private readonly double[,] cost;
        private readonly int[] prefix, winner;
        private readonly int window;
        private double total;
        internal double Finish { get; private set; }
        internal int Trials { get; private set; }

        internal SphereSchedule(IEnumerable<Line> lines)
        {
            all=lines.ToArray();
            window=Math.Min(6,all.Length);
            prefix=new int[window];
            winner=new int[window];
            commissioned=new double[window];
            spent=new double[window];
            cost=new double[window,window];
            for(int i=0;i<window;i++)
                for(int j=0;j<window;j++)
                    all[i].Bill.TryGetValue(all[j].Item,out cost[i,j]);
        }

        internal int[] Order()
        {
            Finish=total=double.PositiveInfinity;
            Trials=0;
            Search(0,0,0);
            if(Trials==0) return all.Select(p=>p.Item).ToArray();
            return winner.Select(i=>all[i].Item).Concat(all.Skip(window).Select(p=>p.Item)).ToArray();
        }

        private void Search(int depth,int mask,double time)
        {
            if(depth==window)
            {
                Trials++;
                double end=time, sum=0;
                for(int j=0;j<window;j++)
                {
                    var line=all[j];
                    double rate=line.Existing+line.Addition;
                    if(rate<=0) return;
                    // Existing suppliers keep producing before and during setup.
                    double due=(line.Remaining+spent[j]+line.Addition*commissioned[j])/rate;
                    end=Math.Max(end,due);
                    sum+=due;
                }
                if(end>Finish+1e-7 || end>=Finish-1e-7 && sum>=total-1e-7) return;
                Finish=end;
                total=sum;
                Array.Copy(prefix,winner,window);
                return;
            }
            for(int i=0;i<window;i++)
            {
                if((mask&(1<<i))!=0) continue;
                double ready=time;
                for(int j=0;j<window;j++)
                {
                    if(cost[i,j]<=0) continue;
                    var source=all[j];
                    double missing=spent[j]+cost[i,j]-source.Held;
                    if(missing<=0) continue;
                    double added=(mask&(1<<j))==0?0:source.Addition;
                    if(source.Existing+added<=0) { ready=double.PositiveInfinity; break; }
                    ready=Math.Max(ready,(missing+added*commissioned[j])/(source.Existing+added));
                }
                double done=ready+all[i].Minutes;
                if(double.IsInfinity(done) || done>Finish+1e-7) continue;
                commissioned[i]=done;
                prefix[depth]=i;
                for(int j=0;j<window;j++) spent[j]+=cost[i,j];
                Search(depth+1,mask|(1<<i),done);
                for(int j=0;j<window;j++) spent[j]-=cost[i,j];
            }
        }
    }
}
