using System;

namespace DspLayoutPlanner
{
    internal static class ThermalFuelBudget
    {
        internal const int Coal = 1006, Graphite = 1109, Plant = 2204;
        internal const int DeuteronRod = 1802, FusionPlant = 2211;
        internal const int ArtificialStar = 2210, AntimatterRod = 1803, AnnihilationRod = 1804;

        internal static readonly int[] ThermalFuels = { Graphite, Coal };
        private static readonly int[] FusionFuels = { DeuteronRod };
        private static readonly int[] StarFuels = { AntimatterRod, AnnihilationRod };
        private static readonly int[] NoFuels = new int[0];

        internal static int[] Fuels(int generator)
        {
            return generator == Plant ? ThermalFuels : generator == FusionPlant ? FusionFuels :
                generator == ArtificialStar ? StarFuels : NoFuels;
        }

        internal static bool Accepts(int generator, int fuel)
        {
            // Oil is admitted only on surveyed tank lanes, never as a general fuel purchase.
            return generator==Plant && fuel==1114 || Array.IndexOf(Fuels(generator), fuel) >= 0;
        }

        internal static int FuelFor(int generator)
        {
            switch (generator)
            {
                case Plant: return Coal;
                case FusionPlant: return DeuteronRod;
                case ArtificialStar: return AntimatterRod;
                default: return 0;
            }
        }

        internal static double FullLoad(long burnPerTick, long heat)
        {
            return heat > 0 ? 3600.0 * burnPerTick / heat : 0;
        }

        internal static bool FundedFeed(int generator,long burn,long heat,double freeRate,long stock)
        {
            double need=FullLoad(burn,heat);
            if(need<=0 || FuelFor(generator)==0 || !(freeRate+0.000001>=need)) return false;
            // Cold starts must not depend on the next rod arriving just in time.
            return BufferedUnits(generator,need,stock,freeRate)>0;
        }

        internal static int BufferedUnits(int generator,double need,long stock,double freeRate)
        {
            if(FuelFor(generator)==0 || !(need>0) || !(freeRate>0) || stock<1) return 0;
            double buffer=Math.Ceiling(generator==Plant ? need : Math.Max(2,2*need));
            return (int)Math.Min(int.MaxValue,Math.Floor(Math.Min(stock/buffer,(freeRate+0.000001)/need)));
        }

        internal static double RefiningGain(long rawHeat, long refinedHeat, double rawUnits, long generation, long burn,
            double processingJoules)
        {
            return burn <= 0 ? 0 : (refinedHeat - rawHeat * rawUnits) * generation / burn - processingJoules;
        }

        internal static long Capacity(long nominal, long burnPerTick, long heat, double itemsPerMinute)
        {
            double required = FullLoad(burnPerTick, heat);
            return required <= 0 ? 0 : (long)Math.Floor(nominal * Math.Max(0, Math.Min(1, itemsPerMinute / required)));
        }

        // Reserve part of the next production row, bounded by one paid unit.
        // A small local turbine is preferable when it also replaces a pole.
        internal static long DistrictDemand(long draw,long available,long net,long wind)
        {
            if(draw<=0 || available<=0 || net<=0) return 0;
            long growth=Math.Min(draw/5,net);
            long useful=Math.Min(net,draw+growth-available);
            return useful>2*Math.Max(0,wind) ? useful : 0;
        }

        // An offered fuel socket is not a site. If no connected plant or row fits
        // and demand exceeds capacity, size a new feed in units of full-load plants.
        internal static int NewDistrictPlants(long draw,long available,long net,long wind,int feeds,int sites)
        {
            if (sites>0 || draw<=net || available<=0 || net<=0 || net<=2*Math.Max(0,wind)) return 0;
            double deficit=(double)draw-available;
            if (feeds>0 && deficit<=Math.Max(2.0*wind,net/2.0)) return 0;
            if (feeds==0 && DistrictDemand(draw,available,net,wind)<=0) return 0;
            return (int)Math.Max(2,Math.Min(6,Math.Ceiling(deficit/net)));
        }

        internal static double DistrictFuelRate(long burn,long heat,double ceiling,int plants=2)
        {
            return Math.Max(0,Math.Min(plants*FullLoad(burn,heat),ceiling));
        }

        // One minute in the depot covers the cold start. Each extra arm must also
        // have a full minute of recurring production after existing commitments.
        internal static int DistrictSize(long draw,long available,long net,long wind,
            double surplus,int stored,double burn,int spaces=2)
        {
            if(!(burn>0) || !(surplus>0) || stored<1 || draw<=0 || available<=0 || net<=0) return 0;
            double units=Math.Floor((Math.Min(surplus,stored)+0.000001)/burn);
            if(spaces<=0) return 0;
            double used=Math.Min(draw*0.2,net*(double)spaces)+draw-available;
            if(used<=2.0*Math.Max(wind,0) || units<1) return 0;
            return (int)Math.Min(spaces,Math.Min(units,Math.Ceiling((used-2.0*Math.Max(wind,0))/net)));
        }
    }
}
