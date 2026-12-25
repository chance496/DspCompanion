using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class ResearchSupply
    {
        internal const int DeliveryBatch = 40;
        internal const int ReloadLots = 4;

        // One paid trip and its committed reloads can use the measured load.
        // Longer orders will restart machines that the 30 s meter can no longer see.
        internal const int OneLoadWindow = (1 + ReloadLots) * DeliveryBatch;

        internal static long GreenTripSavings(long green, int openSlots, int addedSlots, int stackSize)
        {
            if (green <= 0 || addedSlots <= 0 || stackSize <= 0) return 0;
            // H2 goes to two separate receivers (deuterium and Casimir crystals).
            // A full bag can already be emptied one slot at a time. Do not price it as a deadlock.
            int before = Math.Max(1, openSlots);
            int after = before + addedSlots;
            Func<int, int, int> trips = (units, slots) =>
                (int)Math.Ceiling(units / ((double)slots * stackSize));
            Func<int, int> saving = units => trips(units, before) - trips(units, after);
            Func<int, int> perLot = cubes => saving(10 * cubes) + saving(12 * cubes);
            return green / DeliveryBatch * perLot(DeliveryBatch) + perLot((int)(green % DeliveryBatch));
        }

        // A trip during construction may use an upstream output, never a kit already in the pack.
        internal static double MinutesUntilEmpty(int batch,int stock,double rate,int carried,int room)
        {
            if (batch<=0 || rate<=0 || carried!=0 || room<batch) return double.PositiveInfinity;
            return stock/rate;
        }

        internal static int OpeningShipment(int batch,int picked,int perCycle)
        {
            if(perCycle<=0 || picked<perCycle || picked>=batch) return batch;
            return picked-picked%perCycle;
        }

        // Receipts cover unfinished intermediate goods taken for this study only.
        internal sealed class CollectedInputs
        {
            private readonly Dictionary<int,int> paid=new Dictionary<int,int>();
            private int study;

            internal void Add(int topic,int item,int quantity)
            {
                if(topic<=0 || item<=0 || quantity<=0) return;
                if(study!=topic) { paid.Clear(); study=topic; }
                int held;
                paid.TryGetValue(item,out held);
                paid[item]=(int)Math.Min(int.MaxValue,(long)quantity+held);
            }

            internal int Returnable(int topic,int item,int held,int required,int served)
            {
                int units;
                if(topic!=study || served<0 || required<=served || !paid.TryGetValue(item,out units)) return 0;
                units=Math.Min(units,Math.Max(0,held));
                paid[item]=units;
                return Math.Min(units,required-served);
            }

            internal void Spent(int item,int quantity)
            {
                int held;
                if(quantity>0 && paid.TryGetValue(item,out held)) paid[item]=Math.Max(0,held-quantity);
            }
        }

        internal sealed class FinishWindow
        {
            private int study, matrix;
            private long best, since;

            internal bool PreferDelivery(int tech,int color,long missing,long required,long available,long tick)
            {
                if(tech<=0 || color<=0 || missing<=0 || missing>2*DeliveryBatch || required<=0 || available<required)
                    return false;
                if(tech!=study || color!=matrix || tick<since || missing<best)
                {
                    study=tech;
                    matrix=color;
                    best=missing;
                    since=tick;
                }
                return tick-since<10800;
            }
        }

        // A split can strand fractional cubes in both labs when the tech changes.
        // Protect the last independent delivery only if one worker can finish now.
        internal static bool KeepFundedLot(long remaining,long paid,int colors,Func<int,long> stored,Func<int,bool> renewed)
        {
            if(remaining<=0 || paid<remaining) return false;
            for(int i=0;i<colors;i++)
            {
                long count=stored(i);
                if(count>0 && count<=DeliveryBatch && !renewed(i)) return true;
            }
            return false;
        }
        internal static bool HasPartialCube(IEnumerable<int> points)
        {
            foreach(int credit in points) if(credit%3600!=0) return true;
            return false;
        }
        internal static int LastColorPickup(long remaining,int[] costs,long[] depot,Func<int,long> held,out int slot)
        {
            slot=-1;
            if(remaining<=0 || depot.Length!=costs.Length || costs.Length<2) return 0;
            int count=0;
            for(int i=0;i<costs.Length;i++)
            {
                if(costs[i]<=0) return 0;
                long need=ItemsNeeded(remaining,costs[i],depot[i])-held(i)/3600;
                if(need<=0) continue;
                if(slot>=0 || need>DeliveryBatch) return 0;
                slot=i;
                count=(int)need;
            }
            return count;
        }
        internal static int SingleShortage(long remaining,int[] costs,Func<int,long> points)
        {
            if(remaining<=0 || costs==null || costs.Length<2) return -1;
            int scarce=-1;
            for(int i=0;i<costs.Length;i++)
            {
                if(costs[i]<=0) return -1;
                if(points(i)/costs[i]>=Math.Min(remaining,3600L*DeliveryBatch/costs[i])) continue;
                if(scarce>=0) return -1;
                scarce=i;
            }
            return scarce;
        }

        internal static int ReplenishTo(long cubes,double perCube,int stock,int cargo,int space,int stack=0)
        {
            if(cubes<=0 || !(perCube>0)) return 0;
            long capacity=stock+(long)Math.Max(0,Math.Min(cargo,space));
            double requested=Math.Ceiling(perCube*Math.Min(cubes,DeliveryBatch));
            // After the first receipt, round high-frequency trips to a stack
            // but cap the commitment at four lots and the remaining demand.
            if(stack>1 && cubes>DeliveryBatch)
                requested=Math.Min(Math.Ceiling(requested/stack)*stack,
                    Math.Ceiling(perCube*Math.Min(cubes,4L*DeliveryBatch)));
            return (int)Math.Min(int.MaxValue,Math.Min(requested,capacity));
        }

        internal static long PickupWindow(long remaining,int[] costs,Func<int,long> held)
        {
            return Math.Min(remaining,FundedHashes(costs,i=>held(i)+3600L*DeliveryBatch));
        }

        // A whole common cycle contains a whole number of cubes of every color.
        // Each individual cycle divides 3600, so their LCM also divides 3600.
        private static int Gcd(int a,int b)
        {
            while(b!=0) { int r=a%b; a=b; b=r; }
            return a;
        }

        // For a stopped worker, its residual points impose a congruence on the
        // hashes it can finish. Solve within one cube cycle. Never move fractions.
        internal const int LabInputLimit=11*3600;

        internal static int[][] RedistributeIdle(long remaining,int[] costs,long[][] held,bool withMecha=false)
        {
            if(remaining<=0 || held.Length<2 || costs.Length<2) return null;
            int period=Cycle(costs);
            if(period==0 || remaining>period*(long)held.Length) return null;
            foreach(var row in held)
                if(row.Length!=costs.Length || FundedHashes(costs,i=>row[i])>0) return null;
            var quota=new int[held.Length];
            long needed=remaining;
            for(int n=0;n<held.Length;n++)
            {
                long[] row=held[n];
                int hashes=0;
                while(hashes<period)
                {
                    int c=0;
                    while(c<costs.Length && (row[c]-(long)hashes*costs[c])%3600==0) c++;
                    if(c==costs.Length) break;
                    hashes++;
                }
                // Remainders from earlier technologies need not line up with this
                // recipe. They can stay put if a single idle lab can finish using
                // only whole cubes from the others.
                if(hashes==period) return FinishAtOne(remaining,costs,held,withMecha);
                quota[n]=hashes;
                needed-=hashes;
            }
            // A surplus color can leave fractional points at several idle labs.
            // Only the outstanding hashes must be covered. Keep the fractions
            // where they are and move the fewest whole cubes that finish now.
            if(needed<0) return FinishAtOne(remaining,costs,held,withMecha);
            long feasible=FundedHashes(costs,c=>{
                long total=0;
                foreach(var row in held) total+=row[c];
                return total;
            });
            needed-=Math.Max(0,remaining-feasible);
            if(needed<0) return FinishAtOne(remaining,costs,held,withMecha);
            needed-=needed%period;
            if(remaining<=0 || feasible==0 || needed==0 && Array.TrueForAll(quota,q=>q==0)) return null;
            // Keep each worker's fractional remainder in place. A complete
            // cycle is interchangeable, but may overflow a partially funded lab.
            for(int i=0;needed>0 && i<quota.Length;i++)
            {
                int target=quota[i]+period;
                bool fits=true;
                if(!withMecha || i!=quota.Length-1)
                    for(int c=0;c<costs.Length;c++)
                        if((long)target*costs[c]>Math.Max(held[i][c],LabInputLimit)) { fits=false; break; }
                if(!fits) continue;
                quota[i]=target;
                needed-=period;
            }
            if(needed>0) return null;
            var shift=new int[held.Length][];
            for(int i=0;i<held.Length;i++) shift[i]=new int[costs.Length];
            for(int c=0;c<costs.Length;c++)
            {
                long demand=0;
                for(int i=0;i<held.Length;i++)
                {
                    long shortage=(long)quota[i]*costs[c]-held[i][c];
                    if(shortage>0) demand+=shift[i][c]=(int)(shortage/3600);
                }
                for(int i=0;i<held.Length && demand>0;i++)
                {
                    long spare=(held[i][c]-(long)quota[i]*costs[c])/3600;
                    if(spare<=0) continue;
                    int give=(int)Math.Min(spare,demand);
                    shift[i][c]=-give;
                    demand-=give;
                }
                if(demand!=0) return null;
            }
            return shift;
        }

        private static int[][] FinishAtOne(long remaining,int[] costs,long[][] held,bool withMecha)
        {
            int[][] best=null;
            long moved=long.MaxValue;
            for(int target=0;target<held.Length;target++)
            {
                var plan=new int[held.Length][];
                for(int i=0;i<plan.Length;i++) plan[i]=new int[costs.Length];
                long weight=0;
                for(int c=0;c<costs.Length;c++)
                {
                    long missing=remaining*costs[c]-held[target][c];
                    if(missing<=0) continue;
                    long units=1+(missing-1)/3600;
                    if(units>int.MaxValue || (!withMecha || target<held.Length-1) && held[target][c]+3600L*units>LabInputLimit)
                    { weight=long.MaxValue; break; }
                    weight+=units;
                    plan[target][c]=(int)units;
                    for(int i=0;i<plan.Length && units>0;i++)
                    {
                        if(i==target) continue;
                        int give=(int)Math.Min(units,held[i][c]/3600);
                        plan[i][c]=-give;
                        units-=give;
                    }
                    if(units>0) { weight=long.MaxValue; break; }
                }
                if(weight>0 && weight<moved) { moved=weight; best=plan; }
            }
            return best;
        }

        internal static int[] MatchPaid(long remaining,int[] costs,long[] held,long[] depot)
        {
            var units=new int[costs.Length];
            if(remaining<=0) return units;
            long active=Math.Min(remaining,FundedHashes(costs,i=>held[i]));
            long local=FundedHashes(costs,i=>depot[i]);
            long capacity=FundedHashes(costs,i=>depot[i]+3600*((held[i]-active*costs[i])/3600));
            long match=Math.Min(remaining-active,capacity);
            if(match>local)
                for(int i=0;i<costs.Length;i++)
                    units[i]=(int)ItemsNeeded(match,costs[i],depot[i]);
            return units;
        }

        internal static int StageColor(long remaining,long paid,long deposited,int workers,int cost)
        {
            if(remaining<=0 || paid<7200 || deposited<0 || workers<1 || cost<=0) return 0;
            long total=Math.Min(remaining,(paid+deposited)/cost);
            long target=total-(total+workers)/(workers+1L);
            long reserve=Math.Max(3600L,((remaining+workers)/(workers+1L))*cost);
            long points=Math.Min(paid-reserve,target*cost-deposited);
            return (int)Math.Min(int.MaxValue/3600,Math.Max(0,points)/3600);
        }

        private static int Cycle(int[] costs)
        {
            int cycle=1;
            foreach(int cost in costs)
            {
                if(cost<=0) return 0;
                int period=3600/Gcd(3600,cost);
                cycle=cycle/Gcd(cycle,period)*period;
            }
            return cycle;
        }

        internal static long Redistribute(long remaining,long mecha,long labs,int workers,int[] costs,long capacity=long.MaxValue)
        {
            if(remaining<=0 || workers<1 || mecha<=0 || labs<0 || costs==null || costs.Length<2) return 0;
            int cycle=Cycle(costs);
            if(cycle==0) return 0;
            if(mecha<cycle*2 || labs>=remaining) return 0;
            long total=labs+Math.Min(remaining-labs,mecha);
            // One last incomplete load can strand a different color at
            // each unfiltered arm. Keep the matched sets in the mecha
            // until the missing color arrives or the bill is covered.
            if(workers>1 && total<remaining && remaining-labs<=DeliveryBatch*3600L/costs.Max()) return 0;
            long target=total-(1+(total-1)/(1L+workers));
            return Math.Max(0,Math.Min(capacity,Math.Min(target-labs,mecha-cycle)))/cycle*cycle;
        }

        // A sorter moving input out of storage does not create new demand.
        // Keep in-process material on the bill until outstanding study falls.
        internal sealed class PickupSurvey
        {
            private long start;
            private int item;
            internal void Clear() { item=0; }
            internal int First(long tick,int product,int candidates)
            {
                if(product!=item || tick<start) { start=tick; item=product; }
                return candidates<=1 ? 0 : (int)(((tick-start)/60)%Math.Min(4,candidates));
            }
            internal bool Yield(long tick) { return item!=0 && tick-start>=600; }
        }

        internal struct InputClaim
        {
            private readonly double perCube;
            private readonly long covered;
            internal InputClaim(double perUnit,long paid)
            {
                perCube=perUnit;
                covered=paid;
            }

            internal long Due(long sets)
            {
                return Math.Max(0,(long)Math.Ceiling(sets*perCube)-covered);
            }
        }

        // Weighted max-min allocation in complete cube sets. Count parts
        // already paid to an inlet even after they move into an assembler.
        internal static long BalancedLoad(long remaining,long free,InputClaim[] claims,int chosen)
        {
            long lo=0,hi=remaining;
            while(lo<hi)
            {
                long mid=hi-(hi-lo)/2;
                long left=free;
                foreach(var claim in claims)
                {
                    left-=claim.Due(mid);
                    if(left<0) break;
                }
                if(left<0) hi=mid-1;
                else lo=mid;
            }
            return claims[chosen].Due(lo);
        }

        internal sealed class BufferBill
        {
            private int topic=-1;
            private long demand,paid;
            private long lastReceipt=-1;
            private long drySince=-1;
            private int dryStock;
            internal bool HasReceipt { get { return lastReceipt>=0; } }
            internal bool Settled(int current)
            {
                return HasReceipt && (current!=topic || demand>0 && paid>=demand);
            }
            internal bool Supplying(int tech,long tick)
            {
                return topic==tech && lastReceipt>=0 && tick>=lastReceipt && tick-lastReceipt<7200;
            }
            private long Pending(int tech,long remaining,int stock)
            {
                long covered=tech!=topic ? 0 : Math.Max(0,paid-Math.Max(0,demand-remaining));
                return Math.Max(covered,stock);
            }

            internal long Reserved(int tech,long missing,double perUnit,int stock)
            {
                long remaining=(long)Math.Ceiling(Math.Max(0,missing)*perUnit);
                return Math.Max(0,remaining-Pending(tech,remaining,stock));
            }

            internal InputClaim Claim(int tech,long missing,double perUnit,int stock)
            {
                long remaining=(long)Math.Ceiling(Math.Max(0,missing)*perUnit);
                return new InputClaim(perUnit,Pending(tech,remaining,stock));
            }

            internal long Open(int tech,long missing,double perUnit,int stock)
            {
                if(topic!=tech) lastReceipt=-1;
                long remaining=(long)Math.Ceiling(Math.Max(0,missing)*perUnit);
                paid=Pending(tech,remaining,stock);
                // When making a finite lot outside active research, the target
                // falls as each cube arrives. A productive downstream lab is
                // evidence against reopening the already paid upstream bill.
                if(topic!=tech || remaining>demand || tech==0 && remaining<demand ||
                    stock>0 || remaining<=dryStock || paid<remaining) drySince=-1;
                topic=tech;
                demand=remaining;
                return Math.Max(0,remaining-paid);
            }

            // A receipt proves delivery, not continued availability. Reconcile only
            // after the same stalled input has been seen on two separate surveys.
            // A negative number means the inspection did not prove a shortage.
            internal long Recheck(int tech,long tick,int physicallyHeld)
            {
                if(tech!=topic || physicallyHeld<0 || physicallyHeld>=paid || paid<demand || tick<lastReceipt)
                {
                    drySince=-1;
                    return 0;
                }
                if(drySince<0 || dryStock!=physicallyHeld || tick<drySince)
                {
                    drySince=tick; dryStock=physicallyHeld;
                    return 0;
                }
                if(tick-drySince<(tech==0 ? 1800 : 600)) return 0;
                drySince=-1;
                // No cargo is on the verified route. The expired shipment
                // can neither satisfy a claim nor suppress rescue as in transit.
                lastReceipt=-1;
                paid=physicallyHeld;
                return demand-paid;
            }

            internal void Deposit(int delivered,long tick=-1)
            {
                if(delivered<=0) return;
                drySince=-1;
                paid+=delivered;
                lastReceipt=tick;
            }
        }

        // A remote trip may carry several small insertions. The lab itself still
        // accepts only what it can process with the other ingredients on hand.
        internal static int InputPickup(int immediate,long remaining,int input,int output,int served,
            double perMinute,int stack,bool separateTrip)
        {
            if(immediate<=0 || remaining<=0 || input<=0 || output<=0 || stack<=0) return 0;
            long cycles=1+(remaining-1)/output;
            int limit=Math.Min(stack,DeliveryBatch);
            if(separateTrip) immediate=Math.Max(immediate,(int)Math.Min(limit,Math.Ceiling(perMinute)));
            long need=Math.Min(cycles,(long)limit+served)*input-served;
            return (int)Math.Min(Math.Min(limit,immediate),Math.Max(0,need));
        }

        // After the first receipt a finite line still has ingredients committed
        // to its belts. Keep collecting its output while the study moves, with
        // both a stall timeout and a hard upper bound on the batch.
        internal sealed class StudyBatch
        {
            internal readonly int Topic, Item;
            private readonly long first, target, timeout, deadline;
            private long latest, pulse, waitUntil;
            private bool allowedDawn;

            internal StudyBatch(int topic, int item, long hashes, long quantity, int cost, double rate, long tick,
                long startHashes = -1, long pairWindow = 0)
            {
                Topic = topic;
                Item = item;
                latest = hashes;
                first = startHashes >= 0 && startHashes <= hashes ? startHashes : hashes;
                pulse = tick;
                target = quantity * 3600L / Math.Max(1,cost);
                timeout = Math.Max(pairWindow,Math.Max(3600L,(long)Math.Ceiling(10800 / Math.Max(1,rate))));
                double flow = Math.Max(pairWindow > 0 ? 0.01 : 1,rate);
                deadline = tick + timeout + (long)Math.Ceiling(7200.0 * quantity / flow);
                waitUntil = tick + timeout;
            }

            // A batch can have its entire payment on the belts before sunset.
            // Forecast only at the timeout boundary. One dawn per new hash
            // receipt keeps a disconnected or permanently dark belt finite.
            internal bool CheckDaylight(long tick)
            {
                return !allowedDawn && tick >= waitUntil && tick < deadline;
            }

            internal void AllowDawn(long tick, long dawn)
            {
                if (dawn <= tick || !CheckDaylight(tick)) return;
                allowedDawn = true;
                waitUntil = Math.Min(deadline, Math.Min(dawn, tick + 90000L) + timeout);
            }

            internal bool Delivering(int topic, long hashes, long tick)
            {
                if (topic != Topic || tick < pulse || tick >= deadline || hashes < latest ||
                    hashes - first >= target) return false;
                if (hashes > latest)
                {
                    latest = hashes;
                    pulse = tick;
                    waitUntil = tick + timeout;
                    allowedDawn = false;
                }
                return tick < waitUntil;
            }
        }

        // A failed paid route is worth surveying again when actual receipts
        // can fund it. Count each item across all stores, never a box transfer.
        internal sealed class ShipmentReview
        {
            private readonly Dictionary<int,Dictionary<int,long>> receipts =
                new Dictionary<int,Dictionary<int,long>>();

            internal void Clear() { receipts.Clear(); }
            internal bool Tried(int color) { return receipts.ContainsKey(color); }

            internal bool Claim(int color,IDictionary<int,long> bill,Func<int,long> stock)
            {
                Dictionary<int,long> seen;
                if (!receipts.TryGetValue(color,out seen)) seen=new Dictionary<int,long>();
                var payable=new Dictionary<int,long>();
                bool newLoad=false;
                foreach (var input in bill)
                {
                    if (input.Value<=0) continue;
                    long held=stock(input.Key);
                    if (held<input.Value) return false;
                    long high;
                    seen.TryGetValue(input.Key,out high);
                    if (held-high>=input.Value) newLoad=true;
                    payable.Add(input.Key,Math.Max(high,held));
                }
                if (!newLoad) return false;
                foreach (var input in payable) seen[input.Key]=input.Value;
                receipts[color]=seen;
                return true;
            }
        }

        internal sealed class StudyProgress
        {
            private int topic;
            private long lastTick, lastHashes, lastSample;

            internal void SaveWindow(BlockRecord r)
            {
                r.I=new[]{topic};
                r.T=new[]{lastTick,lastHashes,lastSample};
            }
            internal void LoadWindow(BlockRecord r)
            {
                topic=r.I[0]; lastTick=r.T[0]; lastHashes=r.T[1]; lastSample=r.T[2];
            }

            internal bool Stalled(int tech, long hashes, long tick)
            {
                bool rewind = tick < lastSample;
                lastSample = tick;
                if (tech == 0 || topic != tech || hashes != lastHashes || rewind)
                {
                    topic = tech;
                    lastHashes = hashes;
                    lastTick = tick;
                    return false;
                }
                return tick - lastTick >= 600;
            }
        }

        internal sealed class Reserve
        {
            internal int Item;
            internal double Stock, Flow, Draw, Remaining, Current;
            internal long Funded;
        }

        // Hashes available before each individual input runs out. The first
        // shortage caps the whole study even when another color has no producer.
        internal static int[] DeliveryOrder(int[] colors,int[] costs,Func<int,long> points)
        {
            int[] order=(int[])colors.Clone();
            if(costs==null || costs.Length!=order.Length || order.Length<2) return order;
            var hashes=new long[order.Length];
            for(int i=0;i<order.Length;i++)
            {
                long credit=costs[i]<=0 ? long.MaxValue : Math.Max(0,points(colors[i]))/costs[i];
                int j=i;
                while(j>0 && (credit<hashes[j-1] || credit==hashes[j-1] && colors[i]>order[j-1]))
                {
                    hashes[j]=hashes[j-1];
                    order[j]=order[j-1];
                    --j;
                }
                order[j]=colors[i];
                hashes[j]=credit;
            }
            return order;
        }

        // A forecast is useful for planning the next technology. If the active
        // study has actually stopped, its empty buffers set the critical path.
        // Compare time to the next usable unit, then the remaining processing
        // time. A single delivered cube returns control to regular dispatch.
        internal static int BlockingMaterial(IEnumerable<Reserve> colors,bool stalled,out double rate)
        {
            rate=0;
            if(!stalled) return 0;
            int selected=0;
            double worst=-1,work=-1;
            long shortest=long.MaxValue;
            foreach(var c in colors)
            {
                if(c.Current<=0 || c.Stock!=0 || c.Draw<=0 || c.Flow<0) continue;
                double arrival=c.Flow>0 ? 1.0/c.Flow : double.PositiveInfinity;
                double remaining=c.Current/c.Draw;
                if(c.Funded>shortest || c.Funded==shortest &&
                   (arrival<worst || arrival==worst && remaining<=work)) continue;
                shortest=c.Funded;
                worst=arrival; work=remaining;
                rate=Math.Max(1,Math.Min(c.Current,Math.Ceiling(c.Draw)));
                selected=c.Item;
            }
            return selected;
        }

        // Future campaigns can call for thousands of blue/red cubes while
        // the current technology has already paid their cost into the mecha.
        // Cap every color at the current bill if one of them will run out.
        internal static bool FocusOnCurrent(IEnumerable<Reserve> colors)
        {
            bool shortage=false;
            foreach (var c in colors)
                if (c.Draw>0 && c.Flow>=0 && c.Current>c.Stock &&
                    (c.Draw-c.Flow)*c.Current > c.Stock*c.Draw+0.0001)
                { shortage=true; break; }
            if (shortage)
                foreach (var c in colors) c.Remaining=Math.Min(c.Current,c.Remaining);
            return shortage;
        }

        // Stock and remaining demand are both gross units. A projected shortfall
        // during the active study always wins over filling a future study's buffer.
        internal static int Replenish(IEnumerable<Reserve> colors, out double additional)
        {
            int selected = 0;
            double first = double.PositiveInfinity;
            additional = 0;
            foreach (var c in colors)
            {
                if (c.Draw <= 0 || c.Remaining <= c.Stock || c.Flow < 0 || c.Stock < 0) continue;
                double net = c.Draw - c.Flow;
                double untilEmpty = net > 0 ? c.Stock / net : double.PositiveInfinity;
                double duration = c.Remaining / c.Draw;
                bool interrupted = untilEmpty < duration - 0.0001;
                // Refill a two-minute reserve over five minutes. Leave a dead band
                // so rounding noise and normal sorter pulses do not open another line.
                double reserve = Math.Min(c.Remaining, 2 * c.Draw);
                double gap = net + Math.Max(0, reserve - c.Stock) / 5;
                if (!interrupted && (duration < 2 || c.Stock >= c.Draw || gap < Math.Max(1,0.1*c.Draw))) continue;
                if (gap <= 0.0001) continue;
                double priority = interrupted ? untilEmpty : double.PositiveInfinity;
                double needed = Math.Min(c.Remaining - c.Stock, Math.Ceiling(gap));
                if (priority > first || priority == first && needed <= additional) continue;
                first = priority;
                additional = Math.Max(1,needed);
                selected = c.Item;
            }
            return selected;
        }

        internal sealed class BeltProgress
        {
            private long lastHash = -1, progressTick;
            internal bool Delivering { get; private set; }

            internal void Reset() { lastHash = -1; Delivering = false; }

            internal bool Active(long tick, long uploaded, double[] rates)
            {
                double slowest = double.PositiveInfinity;
                foreach (double rate in rates) if (rate > 0) slowest = Math.Min(slowest, rate);
                if (double.IsPositiveInfinity(slowest)) { Reset(); return false; }
                if (uploaded != lastHash || tick < progressTick)
                {
                    Delivering = lastHash >= 0 && uploaded > lastHash && tick >= progressTick;
                    lastHash = uploaded;
                    progressTick = tick;
                }
                // Allow initial belt travel and two matrix deliveries at the measured supply capacity.
                if (tick < progressTick + 3600 + Math.Ceiling(7200 / slowest)) return true;
                Delivering = false;
                return false;
            }
        }

        // An inexpensive stock bound can disprove a shipment. Reaching that
        // bound still requires a real pickup path for each missing color.
        internal static bool CanShipWindow(long hashes,int[] costs,Func<int,long> mecha,Func<int,long> lab,
            Func<int,long> ceiling,Func<int,long> reachable)
        {
            bool worker=mecha!=null, facility=lab!=null;
            if(hashes<=0 || costs==null || costs.Length==0 || !(worker || facility)) return false;
            for(int pass=0;pass<2;pass++)
            {
                for(int i=0;i<costs.Length;i++)
                {
                    if(costs[i]<=0 || hashes>long.MaxValue/costs[i]) return false;
                    long needed=hashes*costs[i];
                    long a=worker ? needed-mecha(i) : 0;
                    long b=facility ? needed-lab(i) : 0;
                    if(a<=0 && b<=0) continue;
                    long offered=pass==0 ? ceiling(i) : reachable(i);
                    if(a>offered) worker=false;
                    if(b>offered) facility=false;
                    if(!worker && !facility) return false;
                }
            }
            return true;
        }

        internal static long FundedHashes(int[] costs, Func<int, long> points)
        {
            long funded = long.MaxValue;
            for (int i = 0; i < costs.Length; i++)
                if (costs[i] > 0)
                    funded = Math.Min(funded, Math.Max(0, points(i)) / costs[i]);
            return funded == long.MaxValue ? 0 : funded;
        }

        internal static long DepotLimit(long remaining,long mechaFunded,int[] costs,IEnumerable<long[]> labs)
        {
            long left=Math.Max(0,remaining-mechaFunded);
            foreach(var paid in labs)
            {
                left-=Math.Min(left,FundedHashes(costs,i=>paid[i]));
                if(left==0) break;
            }
            return left;
        }

        internal static long ArrivalHashes(long departureGoal,long remaining,long mechaFunded,int[] costs,long[] inLab,Func<int,int> carried)
        {
            long limit=Math.Min(departureGoal,Math.Max(0,remaining-mechaFunded));
            long affordable=Math.Min(limit,FundedHashes(costs,i=>inLab[i]+3600L*carried(i)));
            return affordable>FundedHashes(costs,i=>inLab[i]) ? affordable : 0;
        }

        // Half a stack, or what a short row can hold on its own belt end.
        internal static int UsefulParcel(int due,int stack,int makers)
        {
            int load=Math.Max(1,stack/2);
            if(makers>0) load=Math.Min(load,8+16*makers);
            return Math.Max(1,Math.Min(due,load));
        }

        internal static int DepotUnits(int requested,long remaining,long mechaFunded,int cost,long committed)
        {
            long unpaid=Math.Max(0,remaining-mechaFunded);
            return (int)Math.Min(requested,ItemsNeeded(unpaid,cost,committed));
        }

        internal static long LabBatchHashes(long remaining, long mechaFunded, int maximumCost)
        {
            if (remaining <= 0 || maximumCost <= 0)
                return 0;
            return Math.Min((long)DeliveryBatch * 3600 / maximumCost,
                Math.Min(remaining / 2 + remaining % 2, Math.Max(0, remaining - mechaFunded)));
        }

        internal static double ExtraMatrixRate(int pointsPerHash, int techSpeed, double researchers, double existing)
        {
            // There are 3,600 ticks per minute and 3,600 points per matrix.
            return Math.Max(0, pointsPerHash * (double)techSpeed * researchers - existing);
        }

        internal static double AdditionalLabMinutes(long hashes, int techSpeed, double workers, int readers)
        {
            // Time with N labs minus time with N + 1, before any trips or construction.
            double prior = Math.Max(1, Math.Max(workers, readers));
            return Math.Max(0, hashes) / (3600.0 * Math.Max(1, techSpeed) * prior * (prior + 1));
        }

        internal sealed class MatrixNeed
        {
            internal readonly int Item;
            internal readonly long Units;
            internal readonly double Supply;
            internal MatrixNeed(int item, long units, double supply) { Item = item; Units = units; Supply = supply; }
            internal double FinishMinutes { get { return Units <= 0 ? 0 : Supply > 0 ? Units / Supply : double.PositiveInfinity; } }
        }

        // All colors are consumed for the same uploaded hashes. Stock can bridge a slow
        // feed until the current level finishes. A tied missing color still needs a line.
        internal static int LimitingMatrix(MatrixNeed[] colors, double hashMinutes, out double extra)
        {
            extra = 0;
            if (hashMinutes <= 0 || double.IsInfinity(hashMinutes)) return 0;
            MatrixNeed slowest = null;
            double otherMinutes = hashMinutes;
            foreach (var color in colors)
            {
                if (color.FinishMinutes <= hashMinutes + 0.0001) continue;
                if (slowest == null || color.FinishMinutes > slowest.FinishMinutes ||
                    color.FinishMinutes == slowest.FinishMinutes && color.Units > slowest.Units)
                {
                    if (slowest != null) otherMinutes = Math.Max(otherMinutes, slowest.FinishMinutes);
                    slowest = color;
                }
                else otherMinutes = Math.Max(otherMinutes, color.FinishMinutes);
            }
            if (slowest == null) return 0;
            // One action cannot break a tie. Fund the common compute target first and
            // resurvey after commissioning, so the other missing color is selected next.
            if (double.IsInfinity(otherMinutes) || otherMinutes >= slowest.FinishMinutes - 0.0001)
                otherMinutes = hashMinutes;
            extra = Math.Max(0, slowest.Units / otherMinutes - slowest.Supply);
            return extra > 0.0001 ? slowest.Item : 0;
        }

        internal static long ReserveItems(long hashes, long pointsPerHash, ref long points)
        {
            long required = ItemsNeeded(hashes, pointsPerHash, points);
            points += required * 3600 - hashes * pointsPerHash;
            return required;
        }

        internal static long SpendPaidHashes(long remaining, int[] items, int[] costs, int[] matrixIds, long[] points)
        {
            long funded = Math.Min(remaining, FundedHashes(costs, i => {
                int k = Array.IndexOf(matrixIds, items[i]);
                return k < 0 || k >= points.Length ? 0 : points[k];
            }));
            if (funded > 0)
                for (int i = 0; i < items.Length; i++)
                    if (costs[i] > 0) points[Array.IndexOf(matrixIds, items[i])] -= funded * costs[i];
            return funded;
        }

        internal static long LabShare(long hashes, int[] costs, long[] mecha, long[] lab)
        {
            // A hash must spend all its colors in one researcher. Compare the points
            // where either local account runs out of each color, plus both endpoints.
            long best = 0, least = long.MaxValue;
            Action<long> compare = share => {
                share = Math.Max(0, Math.Min(hashes, share));
                long units = 0;
                for (int i = 0; i < costs.Length; i++)
                    units += ItemsNeeded(share, costs[i], lab[i]) + ItemsNeeded(hashes - share, costs[i], mecha[i]);
                if (units < least) { least = units; best = share; }
            };
            compare(hashes / 2);
            compare(0);
            compare(hashes);
            for (int i = 0; i < costs.Length; i++)
            {
                if (costs[i] <= 0) continue;
                long first = lab[i] / costs[i], last = hashes - mecha[i] / costs[i];
                compare(first); compare(first + 1); compare(last); compare(last - 1);
            }
            return best;
        }

        internal static double ProductionFinish(double units, double existing, double addition, double setup)
        {
            if (units <= 0) return 0;
            if (existing > 0 && units <= existing * setup) return units / existing;
            return existing + addition > 0 ? setup + Math.Max(0, units - existing * setup) / (existing + addition) : double.PositiveInfinity;
        }

        internal static double LaunchAfterResearch(long total, double finalRate, long open, double earlyRate, double availableMinutes,
            double setupMinutes = 0, long existingOpen = 0, double existingRate = 0)
        {
            if (total <= 0) return 0;
            double window = Math.Max(0, availableMinutes);
            double setup = Math.Min(window, Math.Max(0, setupMinutes));
            double before = Math.Min(existingOpen, setup * existingRate);
            double launched = Math.Min(open, Math.Floor(before + (window - setup) * earlyRate));
            double left = Math.Max(0, total - launched);
            return left == 0 ? 0 : finalRate > 0 ? left / finalRate : double.PositiveInfinity;
        }

        internal static double SphereFinish(double research, double launch, double production)
        {
            // Construction cannot start the full layer until the latitude gate opens.
            // Unlocked manufacturing continues both during research and during launches.
            return Math.Max(research + launch, production);
        }

        internal static double ProjectFinish(double fullResearch, double remainingLaunch, Dictionary<int,double> production,
            Dictionary<int,double> unlockedAt)
        {
            double latest = 0;
            foreach (var load in production)
            {
                double start;
                if (load.Key == 0) start = 0;
                else if (!unlockedAt.TryGetValue(load.Key, out start)) start = fullResearch;
                latest = Math.Max(latest, start + load.Value);
            }
            return SphereFinish(fullResearch, remainingLaunch, latest);
        }

        internal sealed class Study
        {
            internal readonly int Tech, Level;
            internal long Hashes { get; set; }
            internal readonly double Minutes;
            internal readonly Dictionary<int, long> Materials;
            internal readonly Dictionary<int, double> Gross;
            internal Study(int tech, double minutes, Dictionary<int, long> materials, Dictionary<int,double> gross = null, int level = 1)
            { Tech = tech; Level = level; Minutes = minutes; Materials = materials; Gross = gross; }
        }

        internal sealed class ColorFeed
        {
            internal readonly int Item, Unlock;
            internal readonly double Stock, Capacity, Supply, LineRate, Setup;
            internal ColorFeed(int item, int unlock, double stock, double capacity, double supply, double lineRate, double setup)
            { Item = item; Unlock = unlock; Stock = stock; Capacity = capacity; Supply = supply; LineRate = lineRate; Setup = setup; }
        }

        internal static double StudyMinutes(List<Study> queue, List<ColorFeed> colors,
            int earlier = 0, double addition = 0, double construction = 0,
            IDictionary<int,double> completedAt = null, Action<int,int> blocked = null,
            IDictionary<Tuple<int,int>,double> completedLevels = null)
        {
            int n = colors.Count;
            var balance = new double[n];
            var lineStart = new double[n];
            var line = new double[n];
            var opened = new bool[n];
            var unlocked = new HashSet<int> { 0 };
            double now = 0;
            for (int i = 0; i < n; i++)
            {
                var color = colors[i];
                balance[i] = color.Stock;
                lineStart[i] = double.PositiveInfinity;
                if (earlier == color.Item && color.Unlock == 0)
                { lineStart[i] = construction + 1 / addition; line[i] = addition; }
            }
            foreach (var study in queue)
            {
                if (double.IsInfinity(study.Minutes))
                { if (blocked != null) blocked(study.Tech, 0); return double.PositiveInfinity; }
                var required = new double[n];
                var paid = new double[n];
                for (int i = 0; i < n; i++)
                {
                    var c = colors[i];
                    long units;
                    if (!study.Materials.TryGetValue(c.Item, out units)) continue;
                    double gross = 0;
                    if (study.Gross != null) study.Gross.TryGetValue(c.Item, out gross);
                    required[i] = Math.Max(gross, units);
                    paid[i] = required[i] - units;
                    if (units <= balance[i]) continue;
                    if (c.Supply == 0 && line[i] == 0 && unlocked.Contains(c.Unlock))
                    { line[i] = c.LineRate; lineStart[i] = line[i] > 0 ? now + c.Setup + 1 / line[i] : double.PositiveInfinity; }
                }
                double work = study.Minutes == 0 ? 0 : 1;
                const double tolerance = 0.00000001;
                while (work > tolerance)
                {
                    double speed = 1 / study.Minutes;
                    double dt = double.PositiveInfinity;
                    int bottleneck = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var c = colors[i];
                        if (!opened[i] && now + tolerance >= lineStart[i])
                        { opened[i] = true; balance[i] = Math.Min(c.Capacity, balance[i] + 1); }
                        if (!opened[i]) dt = Math.Min(dt, lineStart[i] - now);
                        double inbound = c.Supply + (opened[i] ? line[i] : 0);
                        if (required[i] > 0 && balance[i] + paid[i] <= tolerance && inbound / required[i] < speed)
                        { speed = inbound / required[i]; bottleneck = c.Item; }
                    }
                    if (speed > 0) dt = Math.Min(dt, work / speed);
                    for (int i = 0; speed > 0 && i < n; i++)
                    {
                        double use = required[i] * speed;
                        if (use <= 0) continue;
                        if (paid[i] > tolerance) dt = Math.Min(dt, paid[i] / use);
                        else
                        {
                            double drain = use - colors[i].Supply - (opened[i] ? line[i] : 0);
                            if (balance[i] > tolerance && drain > tolerance) dt = Math.Min(dt, balance[i] / drain);
                        }
                    }
                    if (double.IsInfinity(dt))
                    { if (blocked != null) blocked(study.Tech, bottleneck); return double.PositiveInfinity; }
                    for (int i = 0; i < n; i++)
                    {
                        double use = required[i] * speed * dt;
                        double credit = Math.Min(paid[i], use);
                        paid[i] -= credit;
                        double inbound = colors[i].Supply + (opened[i] ? line[i] : 0);
                        balance[i] = Math.Max(0, Math.Min(colors[i].Capacity, balance[i] + dt * inbound - (use - credit)));
                    }
                    work -= dt * speed;
                    now += dt;
                }
                unlocked.Add(study.Tech);
                if (completedLevels != null) completedLevels.Add(Tuple.Create(study.Tech, study.Level), now);
                if (completedAt != null && !completedAt.ContainsKey(study.Tech)) completedAt.Add(study.Tech, now);
            }
            return now;
        }

        internal static long RemainingHashes(long expected, long activeBudget, long uploaded)
        {
            return Math.Max(0, (activeBudget > 0 ? activeBudget : expected) - Math.Max(0, uploaded));
        }

        // Native research consumes item points in units of 3,600 per inventory item.
        internal static long ItemsNeeded(long hashesRemaining, long pointsPerHash, long bufferedPoints)
        {
            long remaining = Math.Max(0, hashesRemaining * pointsPerHash - bufferedPoints);
            return remaining / 3600 + (remaining % 3600 == 0 ? 0 : 1);
        }

        internal sealed class AwayWindow
        {
            internal long Next;
            internal bool Home, Mining, Edited, Boundary;
            internal int Queue;
        }
        internal sealed class AwayStudy
        {
            internal int Previous,Tech,Level,Speed;
            internal long Left;
            internal bool Mandatory,Explicit,Implicit,CanEnqueue;
            internal int[] Costs;
            // Each row is the guaranteed points at one powered lab over the tested horizon.
            internal readonly List<long[]> Powered=new List<long[]>();
        }
        internal static string AwayDecision(AwayWindow w,AwayStudy a,long now)
        {
            if(w.Edited || w.Queue!=0) return "manualQueue";
            if(!w.Home) return "travel";
            if(w.Mining || a==null || a.Tech<=0 || !a.Mandatory || !a.Explicit || !a.Implicit ||
                !a.CanEnqueue || a.Left<=0 || a.Speed<=0) return "actorPrerequisite";
            long horizon=Math.Min(a.Left,300L*a.Speed);
            if(a.Costs==null || a.Costs.Length==0 || a.Costs.Any(c=>c<=0) ||
                !a.Powered.Any(row=>row.Length==a.Costs.Length && FundedHashes(a.Costs,i=>row[i])>=horizon))
                return "dryLab";
            return !w.Boundary && now<w.Next ? "fundedIdle" : "enqueue";
        }

        // Arrival.At is relative to this sample, measured before the next consumption tick.
        internal static long GuaranteedPoints(long served,int cost,int speed,long hashes,IEnumerable<Arrival> feed)
        {
            long points=served;
            var seen=new HashSet<long>();
            foreach(var a in feed.OrderBy(x=>x.At)) {
                if(a.Id<=0 || a.At<0 || a.Units<=0 || !seen.Add(a.Id)) continue;
                if((decimal)a.At*speed>=hashes || points<(decimal)a.At*speed*cost) break;
                points=checked(points+3600*a.Units);
            }
            return points;
        }
        internal sealed class GapClock
        {
            long since=-1, last=-1;
            internal bool Sample(long tick,string kind)
            {
                if(kind!="fundedIdle" || tick<last) since=-1;
                if(kind=="fundedIdle" && since<0) since=tick;
                last=tick;
                return since>=0 && tick-since>300;
            }
        }
        // Versions belong to one run, monotonic per product. Bind a new instance after reload.
        internal sealed class RestoreGate
        {
            readonly Dictionary<int,long> used=new Dictionary<int,long>();
            internal bool Take(int item,long failed,long current,int refills,bool consumed,bool busy)
            {
                long seen;
                if(busy || current<failed || current==failed && (refills<2 || !consumed) ||
                    used.TryGetValue(item,out seen) && current<=seen) return false;
                used[item]=current;
                return true;
            }
        }

        internal sealed class Due
        {
            internal readonly int Tech, Level;
            internal readonly long Tick;
            internal readonly Dictionary<int,long> Net;
            internal Due(int tech, int level, long tick, Dictionary<int,long> net)
            { Tech=tech; Level=level; Tick=tick; Net=net; }
        }
        // One item per call. Id follows the cargo across all representations.
        internal sealed class Arrival
        {
            internal readonly long Id, At, Units;
            internal Arrival(long id,long at,long units) {Id=id; At=at; Units=units;}
        }
        internal sealed class Deadline
        {
            internal int Tech, Level;
            internal double NeedRate, ContinuousGap;
            internal bool Overdue;
        }
        // All intervals use absolute ticks [start,end). Each is already deduplicated by resource and owner.
        internal sealed class Interval
        {
            internal readonly long Start,End;
            internal readonly double Rate;
            internal Interval(long start,long end,double rate)
            {
                if(end<=start || !(rate>=0) || double.IsInfinity(rate)) throw new ArgumentOutOfRangeException();
                Start=start; End=end; Rate=rate;
            }
        }
        internal static Deadline PrefixRate(int item,long now,long lead,long free,IEnumerable<Due> bills,
            IEnumerable<Arrival> shipments,double verified,Interval[] claims)
        { return DeadlineRate(item,now,lead,free,bills,shipments,verified,0,claims); }
        static double Residual(long start,long end,double verified,Interval[] claims)
        {
            if(end<=start) return 0;
            if(claims==null || claims.Length==0) return verified;
            var cuts=claims.SelectMany(c=>new[]{c.Start,c.End}).Where(t=>t>start && t<end)
                .Concat(new[]{end}).Distinct().OrderBy(t=>t);
            long cursor=start;
            double sum=0;
            foreach(long cut in cuts) {
                double tied=claims.Where(c=>c.Start<=cursor && cursor<c.End).Sum(c=>c.Rate);
                sum+=(cut-cursor)*Math.Max(0,verified-tied);
                cursor=cut;
            }
            return sum/(end-start);
        }
        internal static Deadline DeadlineRate(int item,long now,long lead,long free,IEnumerable<Due> bills,
            IEnumerable<Arrival> shipments,double verified,double reserved,Interval[] claims=null)
        {
            if (lead<0 || free<0 || !(verified>=0 && reserved>=0) || double.IsInfinity(verified+reserved))
                throw new ArgumentOutOfRangeException();
            var arrivals=new Dictionary<long,Arrival>();
            foreach(var a in shipments) {
                Arrival prior;
                if(a.Id<=0 || a.Units<=0 || (arrivals.TryGetValue(a.Id,out prior) &&
                    (a.At!=prior.At || a.Units!=prior.Units))) throw new ArgumentException("Ambiguous cargo");
                arrivals[a.Id]=a;
            }
            var result=new Deadline();
            long unpaid=0;
            var seen=new HashSet<Tuple<int,int>>();
            foreach(var stage in bills.OrderBy(b=>b.Tick)) {
                if(!seen.Add(Tuple.Create(stage.Tech,stage.Level))) throw new ArgumentException("Duplicate study");
                long units;
                if(!stage.Net.TryGetValue(item,out units) || units==0) continue;
                if(units<0) throw new ArgumentException("Negative debt");
                unpaid=checked(unpaid+units);
                long debt=Math.Max(0L,unpaid-free);
                foreach(var a in arrivals.Values) if(a.At<=stage.Tick) debt=Math.Max(0L,debt-a.Units);
                if(debt==0) continue;
                long ticks=checked(stage.Tick-now-lead);
                double rate=ticks<=0 ? double.PositiveInfinity : debt*3600d/ticks;
                double available=Residual(checked(now+lead),stage.Tick,Math.Max(0,verified-reserved),claims);
                result.ContinuousGap=Math.Max(result.ContinuousGap,rate-available);
                if(rate<=result.NeedRate) continue;
                result.Tech=stage.Tech; result.Level=stage.Level;
                result.NeedRate=rate; result.Overdue=ticks<=0;
            }

            return result;
        }
        internal static int Floors(double target,double one,double uptime)
        {
            if(!(one>0 && uptime>0 && uptime<=1 && target>=0)) throw new ArgumentOutOfRangeException();
            return checked((int)Math.Ceiling(target/(one*uptime)));
        }
        internal static long Cycles(long units,int yield)
        { return units<=0 ? 0 : checked(1+(units-1)/yield); }
        // One constant-cost interval. For a level transition add actual points by interval first.
        internal static bool Sustained(int rate,long hashes,int[] costs,long[] made,long ticks)
        {
            return ticks==36000 && costs.Length==5 && made.Length==5 && rate>0 &&
                Enumerable.Range(0,5).All(i=>made[i]>=10L*rate && costs[i]>0 &&
                    (decimal)hashes*costs[i]>=36000m*rate);
        }
        internal static bool Cold(double target,double first,double second,long consecutiveDemandTicks,bool saturated)
        { return !saturated && consecutiveDemandTicks>=7200 && first<.8*target && second<.8*target; }
        internal static bool CanFeedFloor(int[] costs,double[] verified,double totalResearchSpeed)
        {
            return totalResearchSpeed>0 && costs.Length>0 && costs.Length==verified.Length &&
                Enumerable.Range(0,costs.Length).All(i=>costs[i]>0 && verified[i]>=costs[i]*totalResearchSpeed);
        }
    }

    internal static class PhaseADecisions
    {
        internal enum Failure { NoConnection, NoPower, NoStorage, NoAccess, SiteConflict }
        internal static Failure Classify(int connected,int dryPower,int powered,int storage,int route,int access)
        {
            // Counters refer to disjoint terminal reasons after preflight.
            if(powered>0) return Failure.SiteConflict;
            if(connected>0 && dryPower>0) return Failure.NoPower;
            if(storage>0) return Failure.NoStorage;
            if(connected==0 && route>0) return Failure.NoConnection;
            return access>0 ? Failure.NoAccess : Failure.SiteConflict;
        }

        internal enum Stage { Wait, Observe, Replan }
        internal sealed class Watch
        {
            long last=-1, start, identity, progress, arrival;
            internal Stage Sample(long now,long generation,long evidence,long confirmedArrival)
            {
                if(last<0 || now<last || generation!=identity || evidence!=progress)
                {
                    identity=generation; progress=evidence; start=now; arrival=-1;
                }
                last=now;
                if(arrival<0 && confirmedArrival>=now) arrival=confirmedArrival;
                if(now-start<600) return Stage.Wait;
                if(now-start<3600 || (arrival>=0 && now-arrival<600)) return Stage.Observe;
                return Stage.Replan;
            }
        }

        // One factory and one snapshot generation per dictionary. An unresolved edge is unsafe.
        internal sealed class Consumer
        {
            internal readonly int Entity,Recipe,Output;
            internal readonly int[] Items,Counts,Served,Producer,Incoming;
            internal bool Ready=true,Safe=true;
            internal Consumer(int entity,int recipe,int output,int[] items,int[] counts,int[] served,int[] producer)
            {
                Entity=entity; Recipe=recipe; Output=output;
                Items=items; Counts=counts; Served=served; Producer=producer; Incoming=new int[items.Length];
            }
        }
        internal sealed class Gap
        {
            internal readonly int Entity,Recipe,Slot,Item,Count;
            internal Gap(Consumer c,int i,int n)
            { Entity=c.Entity; Recipe=c.Recipe; Slot=i; Item=c.Items[i]; Count=n; }
        }
        internal static Gap[] Cycle(Consumer c)
        {
            if(!c.Ready || !c.Safe) return new Gap[0];
            var gaps=new List<Gap>();
            for(int i=0;i<c.Items.Length;i++)
            {
                int need=c.Counts[i]-Math.Min(c.Counts[i],c.Served[i])-c.Incoming[i];
                if(need>0) gaps.Add(new Gap(c,i,need));
            }
            return gaps.ToArray();
        }
        internal static bool Funded(Gap[] gaps,Func<int,int> available)
        {
            return gaps.Length>0 && gaps.GroupBy(g=>g.Item).All(g=>g.Sum(x=>(long)x.Count)<=available(g.Key));
        }
        internal static Gap FirstGap(IDictionary<int,Consumer> nodes,int root)
        {
            return Walk(nodes,root,0,new HashSet<Tuple<int,int,int>>(),0);
        }
        static Gap Walk(IDictionary<int,Consumer> nodes,int id,int item,HashSet<Tuple<int,int,int>> visited,int depth)
        {
            Consumer c;
            if(depth>96 || !nodes.TryGetValue(id,out c) || c.Entity!=id || (item>0 && c.Output!=item)) return null;
            foreach(var g in Cycle(c))
            {
                if(!visited.Add(Tuple.Create(id,c.Recipe,g.Slot))) continue;
                int source=c.Producer[g.Slot];
                if(source==0) return g;
                var leaf=Walk(nodes,source,g.Item,visited,depth+1);
                if(leaf!=null) return leaf;
            }
            return null;
        }
        internal static int Direct(Gap gap,int carried,int stack,int room,double metres,bool parity,bool owned,bool live)
        {
            if(gap==null || !(metres>=0 && metres<=8) || !parity || !owned || !live) return 0;
            return Math.Max(0,Math.Min(ResearchSupply.DeliveryBatch,Math.Min(gap.Count,
                Math.Min(stack,Math.Min(carried,room)))));
        }
        // A mismatch quarantines the receipt. This check grants no inventory credit.
        internal static int BagAfter(int initial,int taken,int accepted,int returned,int inc,int remainder)
        {
            if(taken<0 || taken>initial || accepted<0 || accepted>taken || returned!=taken-accepted ||
                inc<0 || remainder<0 || remainder>inc || (accepted==0 && remainder!=inc) ||
                (returned==0 && remainder!=0)) return -1;
            return initial-accepted;
        }
        internal sealed class Verification
        {
            readonly long initialHash;
            readonly int units,output;
            long lastId,total;
            internal Verification(long hash,int unitsPerCycle=10,int outputPerCycle=2)
            { initialHash=hash; units=unitsPerCycle; output=outputPerCycle; }
            // One ordered token per settled transfer. Each accepted refill is capped by current need.
            internal void Receipt(long id,int accepted)
            {
                if(id<=lastId || accepted<0 || accepted>units) return;
                lastId=id; total+=accepted;
            }
            internal bool Restored(long consumedCycles,long downstreamUnits,long hashes)
            {
                return units>0 && output>0 && total>=2L*units && consumedCycles>=2 &&
                    downstreamUnits>=2L*output && hashes>initialHash;
            }
        }

        // Token is a unique physical load or generator within one simultaneous snapshot.
        internal sealed class GridQuote
        {
            readonly int network;
            readonly Dictionary<long,long> load=new Dictionary<long,long>(), firm=new Dictionary<long,long>();
            internal GridQuote(int grid)
            {
                if(grid<=0) throw new ArgumentOutOfRangeException("grid");
                network=grid;
            }
            internal void Load(int grid,long token,long j)
            {
                if(grid!=network) return;
                if(j<0) throw new ArgumentOutOfRangeException("j");
                long prior;
                load.TryGetValue(token,out prior);
                load[token]=Math.Max(prior,j);
            }
            internal void Supply(int grid,long token,long j)
            {
                if(grid!=network) return;
                long prior;
                firm[token]=Math.Max(0,firm.TryGetValue(token,out prior)?Math.Min(prior,j):j);
            }
            internal static long Required(long n)
            {
                if(n<0) throw new ArgumentOutOfRangeException("n");
                return checked(n+n/5+(n%5==0?0:1));
            }
            internal long Shortage { get { return Math.Max(0L,Required(load.Values.Sum())-firm.Values.Sum()); } }
            internal static long Fuel(long rated,double full,double dedicated)
            {
                return full>0 && rated>0 && dedicated>0 && !double.IsInfinity(dedicated)
                    ? (long)Math.Floor(rated*Math.Min(1,dedicated/full)) : 0;
            }
            internal static long Solar(long[][] samples)
            {
                if(samples.Length==0 || samples[0].Length==0 || samples.Any(x=>x.Length!=samples[0].Length)) return 0;
                return Enumerable.Range(0,samples[0].Length).Min(t=>samples.Sum(x=>Math.Max(0,x[t])));
            }
        }
        internal static bool StageWind(bool allowed,int missing,bool possible,bool large,bool walks,bool continuous,long qty)
        { return allowed && missing==0 && possible && (large || walks && (continuous || qty>0)); }
        internal enum Step { Fuel, District, Outskirt, Row, Park }
        internal sealed class Option
        {
            internal readonly int Target;
            internal readonly Step Action;
            internal readonly long FirstOutput;
            internal readonly bool Feasible;
            internal Option(int target,Step action,long firstOutput,bool feasible)
            { Target=target; Action=action; FirstOutput=firstOutput; Feasible=feasible; }
        }
        internal static Step NextStep(int target,IEnumerable<Option> offers)
        {
            return offers.Where(x=>x.Target==target && x.Feasible && x.FirstOutput>=0 && x.FirstOutput<long.MaxValue)
                .OrderBy(x=>x.FirstOutput).ThenBy(x=>x.Action).Select(x=>x.Action).DefaultIfEmpty(Step.Park).First();
        }
        internal static bool Restored(int target,int grid,long netGain,bool restarted)
        { return target>0 && grid==target && netGain>0 && restarted; }

        internal static bool KitItem(int id)
        { return BootstrapPolicy.RecurringPart(id) || id==2307 || id==2308 || id==2309 || id==1204; }
        internal sealed class Kits
        {
            readonly Dictionary<Tuple<long,int>,int> bills=new Dictionary<Tuple<long,int>,int>();
            internal void Bill(long job,int item,int remaining)
            {
                var key=Tuple.Create(job,item);
                if(remaining<=0) bills.Remove(key);
                else if(KitItem(item)) bills[key]=remaining;
            }
            internal long Due(int item)
            { return bills.Where(p=>p.Key.Item2==item).Sum(p=>(long)p.Value); }
            // Forecast already contains near-term bills. free excludes other owners only.
            internal long Order(int item,long free,int low,int high,long forecast,long confirmed,bool filling,
                long room=long.MaxValue)
            {
                long due=Due(item), stock=checked(free+confirmed);
                if(!filling && stock>=Math.Max(checked(due+low),forecast)) return 0;
                return Math.Max(0,Math.Min(room,Math.Max(checked(due+high),forecast)-stock));
            }
        }

        // Feasible deliveries over a finite window for vanilla r5,6,50,84,85,9.
        // Each cap is already net of machine, verified inlet, arm, sink and grid limits.
        // Circuit lines for blue and sorters are separate. No transfer of leftover half batches.
        internal static int[] Runway(int fe,int cu,int magnets,int beltCap,int sorterCap,int blueCap)
        {
            if(new[]{fe,cu,magnets,beltCap,sorterCap,blueCap}.Any(x=>x<0)) throw new ArgumentOutOfRangeException();
            int blue=Math.Min(blueCap,Math.Min(fe,Math.Min(cu,magnets))/2*2);
            fe-=blue; cu-=blue; magnets-=blue;
            int belt=Math.Min(beltCap,fe)/3*3;
            fe-=belt;
            int sorter=Math.Min(sorterCap,Math.Min(fe/4,cu)*2);
            fe-=sorter*2; cu-=sorter/2;
            return new[]{belt,sorter,blue,fe,cu,magnets};
        }
        internal static long ActorTicks(int objects,double walk,double drone,double preparation,double pickup)
        {
            if(objects<0 || !(walk>=0 && drone>=0 && preparation>=0 && pickup>=0)) return long.MaxValue;
            double t=objects*6.0+Math.Ceiling(60*(walk+drone+preparation+pickup));
            return t>=long.MaxValue ? long.MaxValue : (long)t;
        }
        internal static bool Slack(long left,long committed,long mandatory,long optional)
        {
            return committed>=0 && mandatory>=0 && optional>=0 && optional<long.MaxValue &&
                left>=committed && left-committed>=mandatory && left-committed-mandatory>=optional;
        }

        internal static readonly int[] Roots={1605,2902,4102,1703,1302,1131,1124,1403,1412};
        static readonly int[] Rank={
            1001,1601,1401,1201,1002,1412,1402,1411,1120,1101,1102,1111,
            1805,2101,2901,2102,2902,4101,4102,1112,1113,1413,
            1121,1122,1123,1124,1403,1131,1311,1302,
            1701,1702,1703,1602,1603,3701,1604,1114,1414,1605
        };
        // Standard extra edges. Feed Close the actual selected route's additional gates as well.
        internal static int[] StandardInputs(int id)
        {
            switch(id)
            {
                case 2901: return new[]{1805}; // 1407
                case 1111: return new[]{1002,1402,1411}; // blue, graphite, oil plant steel
                case 1124: return new[]{1403,1413}; // diamond, titanium refining
                default: return new int[0];
            }
        }
        internal static long Scheduled(long offset)
        {
            var industry=RemoteIndustry.Current;
            long epoch=industry==null ? 0 : industry.Epoch;
            return offset>=long.MaxValue-epoch ? long.MaxValue : epoch+offset;
        }
        internal static long Deadline(int id)
        {
            int rank=Priority(id);
            return Scheduled(rank<5 ? 162000L : rank<12 ? 648000L : rank<22 ? 1296000L :
                rank<30 ? 1620000L : rank<40 ? 2051999L : long.MaxValue);
        }
        internal static double PrefixRate(long unpaid,long free,long confirmed,long due,long now,long setup,long arrival)
        {
            double debt=Math.Max(0.0,unpaid-(double)free-confirmed);
            long left=due-now-setup-arrival;
            return debt==0 ? 0 : left<=0 ? double.PositiveInfinity : debt*3600/left;
        }

        static int Priority(int id)
        { int n=Array.IndexOf(Rank,id); return n<0 ? int.MaxValue : n; }
        internal static int[] Close(IEnumerable<int> roots,Func<int,bool> exists,Func<int,int[]> pre,
            Func<int,int[]> implicitPre,Func<int,int[]> materials)
        {
            var todo=new Stack<int>(roots);
            var edges=new Dictionary<int,int[]>();
            while(todo.Count>0)
            {
                int id=todo.Pop();
                if(id==1 || edges.ContainsKey(id)) continue;
                if(!exists(id)) return null;
                int[] needs=pre(id).Concat(implicitPre(id)).Concat(materials(id)).Where(p=>p!=1).Distinct().ToArray();
                edges.Add(id,needs);
                foreach(int n in needs) todo.Push(n);
            }
            var order=new List<int>();
            while(edges.Count>0)
            {
                int next=edges.Where(e=>e.Value.All(order.Contains)).Select(e=>e.Key)
                    .OrderBy(Priority).ThenBy(id=>id).FirstOrDefault();
                if(next<=0) return null;
                order.Add(next); edges.Remove(next);
            }
            return order.ToArray();
        }
        internal static int Select(IEnumerable<int> fundedReady,bool manual,bool yellowViable)
        {
            if(manual) return 0;
            return fundedReady.Where(id=>Priority(id)<int.MaxValue && (yellowViable || (id!=1414 && id!=1605)))
                .OrderBy(Priority).FirstOrDefault();
        }
        internal static long[] Yellow(long available,long firstDebt,long secondDebt)
        {
            long first=Math.Min(available,firstDebt),second=Math.Min(available-first,secondDebt);
            return new[]{first,second,available-first-second};
        }
        internal static bool OnTime(long elapsed)
        { return elapsed>=0 && elapsed<2052000L; }
    }
}
