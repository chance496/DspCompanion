using System;

namespace DspLayoutPlanner
{
    // A disposed virtual trip has no controller left to bring its worker home.
    // Record only the remaining return time and price. Cargo stays in the bag.
    internal sealed class FlightReturn
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player,FlightReturn> pilots=
            new System.Runtime.CompilerServices.ConditionalWeakTable<Player,FlightReturn>();
        private object source;
        private double left,rate;
        private long last=-1;
        internal bool Away { get { return left>0; } }
        internal bool Detached { get { return Away && source==null; } }
        internal void AttachPilot(Player p)
        {
            pilots.Remove(p);
            pilots.Add(p,this);
        }
        internal static FlightReturn ForPilot(Player p) { return pilots.GetOrCreateValue(p); }
        internal static bool Owed(Player p)
        {
            FlightReturn bill;
            return p!=null && pilots.TryGetValue(p,out bill) && bill.Away;
        }
        internal static double Remaining(double spent,double transit)
        {
            return Math.Max(0,Math.Min(spent,transit-spent));
        }
        internal void TrackFlight(object job,double ticks,double price)
        {
            if(Detached || source!=null && source!=job && !(source is BlockRecord)) return;
            left=ticks;
            rate=price;
            source=Away ? job : null;
        }
        internal void DropJob(object job)
        {
            if(source==job) source=null;
        }
        internal bool PayReturn(Player p,long tick)
        {
            if(!Detached) return last==tick;
            if(last!=tick)
            {
                last=tick;
                AdvanceReturn(p);
            }
            return true; // The landing tick also belongs to this flight.
        }
        // Standalone ore controllers advance one simulation step per Tick call,
        // just like their normal trip. The live scheduler gates by game tick above.
        internal bool AdvanceReturn(Player p)
        {
            if(!Detached) return false;
            left-=FlyBack(p,left,rate);
            return true;
        }

        internal static double FlyBack(Player worker,double remaining,double price)
        {
            double step=Math.Min(1,remaining);
            if(GameMain.gameTick%300==0 && worker.package!=null) ReactorFuel.LoadForTravel(worker);
            return step*EnergyLedger.Pay(worker.mecha,step*price,4);
        }

        // Unlike a round trip, oreLeg prices only the current direction.
        private static double Balance(BlockRecord r)
        {
            if(r.Key!="oreLeg") return Remaining(r.D[1],r.D[0]);
            var stop=r.Get("stop");
            return stop!=null && stop.I!=null && stop.I.Length>1 && stop.I[1]!=0 ? r.D[0]-r.D[1] : r.D[1];
        }
        // All job records use the same first three doubles.
        private static BlockRecord Partial(BlockRecord parent,string name,bool remove)
        {
            var r=parent==null ? null : parent.Get(name);
            if(r==null || r.D==null || r.D.Length<3 || !(r.D[2]>0 && r.D[0]>0 && r.D[1]>=0 && r.D[1]<=r.D[0] && Balance(r)>0) ||
                double.IsInfinity(r.D[0]+r.D[2])) return null;
            if(remove) parent.Children.Remove(r);
            return r;
        }
        private static BlockRecord FindFlight(BlockRecord root,bool remove)
        {
            if(root==null) return null;
            var rows=root.Get("blocks");
            var imports=rows==null ? null : rows.Get("imports");
            var carried=root.Get("carried");
            var ore=carried==null ? null : carried.Get("oreLeg");
            // Between pickup and the new quote only turnback knows the last price.
            if(ore!=null && ore.D!=null && ore.D.Length>=3 && ore.D[0]==0 && ore.D[1]==0)
            {
                if(remove) carried.Children.Remove(ore);
                return ore;
            }
            return Partial(carried,"oreLeg",remove) ?? Partial(carried,"commission",remove) ??
                Partial(root,"commission",remove) ?? Partial(imports,"trip",remove) ??
                (imports==null ? null : Partial(imports.Get("courier"),"commission",remove) ??
                 Partial(imports.Get("orbit"),"carrier",remove));
        }
        internal void CancelFlight(BlockRecord snapshot)
        {
            if(!Away) return;
            // The local record may already have been swapped with another home.
            snapshot=source as BlockRecord ?? snapshot;
            source=null;
            // Never also resume the old trip after paying an independent return.
            FindFlight(snapshot,true);
        }
        internal void SaveReturn(BlockRecord root)
        {
            if(Away && root.Get("turnback")==null)
                root.Add("turnback").D=new[]{left,rate};
        }
        internal void ReadReturn(BlockRecord root)
        {
            var r=FindFlight(root,false);
            var bill=root.Get("turnback");
            if(bill!=null) root.Children.Remove(bill);
            if(r!=null && r.D[0]>0)
                TrackFlight(root,Balance(r),r.D[2]/r.D[0]);
            else if(bill!=null && bill.D!=null && bill.D.Length==2 &&
                bill.D[0]>0 && bill.D[1]>0 && !double.IsInfinity(bill.D[0]+bill.D[1]))
                TrackFlight(r==null ? null : root,bill.D[0],bill.D[1]);
        }
        internal void ClaimStop(object job)
        {
            if(source is BlockRecord) source=job;
        }
        internal bool PendingFlight(BlockRecord root) { return source==root; }
        internal void CheckRestore(BlockRecord root)
        {
            // A successfully restored trip has already claimed its own flight.
            if(source==root) CancelFlight(root);
        }
    }

    internal static class ExpeditionSimulation
    {
        internal static bool NeedsBulkFreight(long required, long carryingCapacity)
        {
            return carryingCapacity > 0 && required > carryingCapacity && required - carryingCapacity > carryingCapacity;
        }

        internal static double MiningMinutes(int framesPerItem, long count, double nativeSpeed)
        {
            if (count <= 0)
                return 0;
            int progress = (int)(Math.Max(0, nativeSpeed) * 10000 + 0.49);
            return progress > 0 ? (double)framesPerItem * count * 10000 / (progress * 3600.0) : double.PositiveInfinity;
        }

        internal static double ApproachSpeed(double altitude, double cruise, double deceleration)
        {
            const double landing = 22;
            return Math.Min(cruise, Math.Sqrt(landing * landing + 2 * deceleration * Math.Max(0, altitude - 32)));
        }

        internal static double CruiseFromEnergy(double energy, double reserve, double energyPerDelta, double limit)
        {
            if (energy <= reserve || energyPerDelta <= 0)
                return 0;
            // An outbound and a return leg each require acceleration and braking.
            return Math.Min(limit, (energy - reserve) / (4 * energyPerDelta));
        }

        // The native solid-world probes at 24 kJ/(m/s) and 500 kW walking
        // recorded 129.8–165.4 MJ in Fly across both legs on the home seed.
        // The 86 MJ Fly and 800 m/s steering allowances are per leg. Orbit,
        // gravity and landing geometry vary; a separate core reserve stays aboard.
        internal static double SolidLegOverhead(double thrustCost, double walkingWatts, double consumption)
        {
            double fly = 86000000 * Math.Max(thrustCost / 24000, walkingWatts / 500000);
            return consumption * (fly + 800 * 3 * thrustCost);
        }

        internal static double SolidCruise(double energy, double work, double leg, double perDelta,
            double takeoff, double groundReserve, double limit)
        {
            if (perDelta <= 0) return 0;
            // On the second launch the native lift controller requires 85% core
            // charge. At home retain usable power for the next terrestrial job.
            double relaunch = (energy - leg - work - takeoff) / (2 * perDelta);
            double returned = (energy - 2 * leg - work - groundReserve) / (4 * perDelta);
            return Math.Max(0, Math.Min(limit, Math.Min(relaunch, returned)));
        }

        internal static double SolidTripEnergy(double speed, double work, double leg, double perDelta,
            double takeoff, double groundReserve)
        {
            double outbound = leg + 2 * perDelta * speed;
            return outbound + work + Math.Max(takeoff, outbound + groundReserve);
        }

        // The sail leg starts above 49 m (PlayerMove_Fly). Use the surface hop's lift rate
        // for both atmosphere crossings and allow one soft landing per leg.
        internal static double AtmosphereSeconds(float walkSpeed)
        {
            return 2*50*1.5/(2.5*Math.Max(.1f,walkSpeed))+.7;
        }

        internal static double TransitSeconds(double distance, double cruise, double acceleration)
        {
            if (distance < 0 || cruise <= 0 || acceleration <= 0)
                return double.PositiveInfinity;
            if (distance <= cruise * cruise / acceleration)
                return 2 * Math.Sqrt(distance / acceleration);
            return distance / cruise + cruise / acceleration;
        }

        // A paid trip ends when its distance is flown and its energy is paid.
        // A cruise that core and reactor cannot feed drains the core and then
        // crawls, so take the one at which both ends come together.
        internal static double ThriftyCruise(double distance, double limit, double acceleration, int legs,
            double fixedSeconds, double fixedEnergy, double energyPerSpeed, double core, double watts)
        {
            if (!(distance > 0 && limit > 0 && acceleration > 0 && energyPerSpeed > 0)) return limit;
            if (!(watts > 0)) return Math.Min(limit, Math.Max(0, (core - fixedEnergy) / energyPerSpeed));
            double best = limit, least = double.PositiveInfinity;
            for (int i = 0; i < 60; i++)
            {
                double cruise = limit * (1 - i * 0.02);
                if (i > 0 && cruise < 75) break;
                double seconds = Math.Max(fixedSeconds + legs * TransitSeconds(distance, cruise, acceleration),
                    (fixedEnergy + energyPerSpeed * cruise - Math.Max(0, core)) / watts);
                // Prefer the faster cruise unless the slower one really arrives earlier.
                if (seconds < least - 1)
                {
                    least = seconds;
                    best = cruise;
                }
            }
            // The coarse minimum can land on the charging side of the crossing.
            double low = 0, high = best;
            for (int i = 0; i < 24; i++)
            {
                double available = Math.Max(0, core) + watts * (fixedSeconds + legs * TransitSeconds(distance, best, acceleration));
                if (fixedEnergy + energyPerSpeed * best <= available)
                {
                    if (i == 0) return best;
                    low = best;
                }
                else high = best;
                best = (low + high) / 2;
            }
            return low;
        }

        internal static double InterceptSeconds(Func<double, double> distanceAt, double cruise, double acceleration)
        {
            double lower = 0;
            double upper = TransitSeconds(distanceAt(0), cruise, acceleration);
            for (int i = 0; i < 10 && TransitSeconds(distanceAt(upper), cruise, acceleration) > upper; i++)
            {
                lower = upper;
                upper *= 1.5;
            }
            for (int i = 0; i < 12; i++)
            {
                double middle = (lower + upper) * 0.5;
                if (TransitSeconds(distanceAt(middle), cruise, acceleration) <= middle)
                    upper = middle;
                else
                    lower = middle;
            }
            return upper;
        }

        internal static double ThrustStep(double required, double gameLimit, double acceleration)
        {
            return Math.Min(required, Math.Min(gameLimit, acceleration / 60));
        }

        internal static bool Obstructs(double forward, double length, double distanceSquared, double radius)
        {
            double onSegment = Math.Max(0, Math.Min(length, forward));
            return distanceSquared + onSegment * (onSegment - 2 * forward) < radius * radius;
        }

        internal static int RequiredItems(int inventory, int stillNeeded)
        {
            return checked(Math.Max(0, inventory) + Math.Max(0, stillNeeded));
        }

        internal static bool BoundedSupply(long requested, long stock, long storage)
        {
            return requested > 0 && requested <= stock && requested <= storage;
        }

        internal static int DepotBatch(long required, long storage, long carrying, int inputPerCycle)
        {
            long batch = Math.Min(required, Math.Min(storage, Math.Min(carrying, int.MaxValue)));
            return inputPerCycle > 0 && batch >= inputPerCycle ? (int)batch : 0;
        }

        internal static int ProcurementBatch(int immediate, long outstanding, int held, int room)
        {
            if (room <= 0)
                return immediate;
            return (int)Math.Min(room, Math.Max(immediate, outstanding - Math.Max(held, 0)));
        }
    }
}
