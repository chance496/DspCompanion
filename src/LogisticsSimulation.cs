using System;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class LogisticsSimulation
    {
        internal static long SerialTicks(int cells,long capacity,long input,long surplus)
        {
            var remaining = Enumerable.Repeat(capacity, cells).ToArray();
            var rates = new long[cells];
            long ticks = 0;
            while (true)
            {
                long budget = surplus, interval = long.MaxValue;
                for (int i = 0; i < cells; i++)
                {
                    rates[i] = Math.Min(budget, Math.Min(remaining[i], input));
                    if (rates[i] == 0) continue;
                    interval = Math.Min(interval, remaining[i] / rates[i]);
                    budget -= rates[i];
                }
                if (interval == long.MaxValue) return ticks;
                ticks += interval;
                for (int i = 0; i < cells; i++) remaining[i] -= rates[i] * interval;
            }
        }

        internal const long WarpSurcharge=100000000;
        internal static double WarpGain(double coast,double warp,int ships,long joules,double charge)
        {
            if(ships<=0 || !(charge>0) || joules<=0 || !(warp>0 && warp<coast)) return 0;
            double normal=Math.Max(coast/ships,joules/charge);
            double fast=Math.Max(warp/ships,(joules+(double)WarpSurcharge)/charge);
            return Math.Max(0,normal-fast);
        }

        internal static double CollectorPerMinute(double speed, double collectorSpeed, double heat, double workPerTick, double miningScale)
        {
            double grossEnergy = collectorSpeed * heat / 60;
            if (grossEnergy <= workPerTick || speed <= 0 || collectorSpeed <= 0 || miningScale <= 0)
                return 0;
            // Mining speed scales gross gathering. The station deducts its own fuel at the
            // original rate in both PlanetTransport initialization and collection ticks.
            return Math.Max(0, speed * collectorSpeed * (miningScale - workPerTick / grossEnergy) * 60);
        }

        internal static long ShipTripEnergy(double metres, double speed)
        {
            double capped = Math.Min(3000, Math.Min(speed, metres * 0.03 + 100));
            return (long)(6000000 + metres * 30 + capped * 200000);
        }

        internal static int LoadMinimum(int shipCapacity, int dispatchPercent)
        {
            return Math.Max(1, (int)((long)Math.Max(0, shipCapacity - 1) * dispatchPercent / 100 + 1));
        }

        internal static int DemandCapacity(int requested, int maxStorage, int shipCapacity, int dispatchPercent)
        {
            return Math.Min(maxStorage, Math.Max(requested, LoadMinimum(shipCapacity, dispatchPercent)));
        }

        internal static int RecurringBuffer(int capacity, int shipLoad, int ships)
        {
            return (int)Math.Min(capacity, (Math.Max(1L, ships) + 1) * shipLoad);
        }

        internal static int Backlog(int requested, int inventoryAdded, int docked, int ordered)
        {
            return (int)Math.Max(0, (long)requested - Math.Max(0, inventoryAdded) - Math.Max(0, docked) - Math.Max(0, ordered));
        }

        internal static int BeltFeedLimit(long requested, long exported, int docked, int inbound, int maximum, int minShipment)
        {
            long remaining = Math.Max(0, requested - Math.Max(0, exported));
            if (remaining <= (long)Math.Max(0, docked) + Math.Max(0, inbound) || maximum <= 0)
                return 0;
            return (int)Math.Min(maximum, Math.Max(Math.Max(1, minShipment), remaining));
        }

        internal static bool BatteryReady(long energy, long capacity) { return capacity > 0 && energy == capacity; }

        internal static double MiningLaneRate(double extractionPerMinute, double beltPerMinute, double powerFraction)
        {
            return Math.Min(Math.Max(0, beltPerMinute), Math.Max(0, extractionPerMinute) * Math.Max(0, Math.Min(1, powerFraction)));
        }

        internal static double ExportRate(double miningPerMinute, int ships, int cargo, double roundTripSeconds, double chargeSeconds)
        {
            double seconds = Math.Max(roundTripSeconds, chargeSeconds * Math.Max(1, ships));
            if (miningPerMinute <= 0 || ships <= 0 || cargo <= 0 || seconds <= 0)
                return 0;
            return Math.Min(miningPerMinute, (double)ships * cargo * 60 / seconds);
        }

        // Uniformly scale the requested extraction rates by whichever
        // resource is exhausted first. Both routes use the same divisor.
        internal static double SharedRate(double output, double shipSeconds, double charge, double totalTime, double totalEnergy)
        {
            if (!(output>0 && shipSeconds>0 && charge>0 && totalTime>0 && totalEnergy>0)) return 0;
            return output*Math.Min(1,Math.Min(shipSeconds/totalTime,charge/totalEnergy));
        }

        internal static int TripsNeeded(long count, int cargo)
        {
            if (cargo <= 0)
                return int.MaxValue;
            if (count <= 0)
                return 0;
            return (int)Math.Min(int.MaxValue, (count - 1) / cargo + 1);
        }

        internal static double DeliveryMinutes(int requested, double collectionPerMinute, int shipCapacity, double tripMetres, double sailSpeed)
        {
            if (requested <= 0)
                return 0;
            if (collectionPerMinute <= 0 || shipCapacity <= 0 || sailSpeed <= 0)
                return double.PositiveInfinity;
            double fill = double.IsPositiveInfinity(collectionPerMinute) ? 0 : requested / collectionPerMinute;
            return Math.Max(fill, Math.Ceiling(requested / (double)shipCapacity) * tripMetres * 2 / (sailSpeed * 60));
        }

        internal static int CollectorsNeeded(double deficit,double effective)
        {
            return deficit>0 && effective>0 && !double.IsInfinity(deficit+effective)
                ? checked((int)Math.Ceiling(deficit/effective)) : 0;
        }
        internal static bool LocalFirst(double local,double beforeShipment,double delivery)
        { return local>=0 && local<beforeShipment+delivery; }
        internal static double MillRate(double ore,double protectedOre,double inArm,double outArm,double nominal,double cost)
        {
            if(!(ore>protectedOre && protectedOre>=0 && inArm>0 && outArm>0 && nominal>0 && cost>0)) return 0;
            return Math.Min(Math.Min(nominal,outArm),Math.Min(ore-protectedOre,inArm)/cost);
        }

        internal sealed class Rack
        {
            internal readonly int Slots;
            internal readonly long Surplus,Setup,Recovery;
            internal readonly bool Contested;
            internal Rack(int slots,long surplus,long setup,long recovery,bool contested)
            {Slots=slots; Surplus=surplus; Setup=setup; Recovery=recovery; Contested=contested;}
        }
        internal static double ChargeTicks(long missing,int slots,long capacity,long input,long surplus)
        {
            if(missing==0) return 0;
            if(missing<0 || slots<1 || slots>8 || surplus<=0 || capacity<=0 || input<=0) return double.PositiveInfinity;
            return (double)(missing/slots)*SerialTicks(slots,capacity,input,surplus)+
                SerialTicks((int)(missing%slots),capacity,input,surplus);
        }
        internal static int BestRack(int missing,long capacity,long input,Rack[] options)
        {
            double best=double.PositiveInfinity;
            int choice=-1;
            for(int i=0;missing>0 && i<options.Length;i++) {
                var r=options[i];
                if(r.Contested || r.Slots<1 || r.Setup<0 || r.Recovery<0) continue;
                double time=ChargeTicks(missing,r.Slots,capacity,input,r.Surplus)+
                    Math.Ceiling((double)missing/r.Slots)*r.Setup+(double)missing*r.Recovery;
                if(time<best){best=time;choice=i;}
            }
            return choice;
        }
        internal static bool CollectorPaid(int recoveredInBag,int protectedUnits,bool otherParts)
        {return otherParts && protectedUnits>=0 && recoveredInBag-(long)protectedUnits>=20;}
    }
}
