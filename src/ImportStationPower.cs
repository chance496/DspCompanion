using System;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class ImportStationPower
    {
        // UIStationWindow uses 3 MW slider steps and the range prefab work/2 through work*5.
        private const long Step=50000;

        // Keep zero for a closed slot. Round positive quotas up to a slider step.
        internal static int SlotLimit(int units)
        {
            return units<=0 ? 0 : (units+99)/100*100;
        }

        // Round up to the next setting in UIStationWindow's vessel and warper controls.
        internal static double ShipRange(double metres)
        {
            double ly=Math.Max(1,Math.Ceiling(metres/2400000));
            return 2400000*(ly<=20 ? ly : ly<=60 ? 2*Math.Ceiling(ly/2) : 10000);
        }

        // A warp bid needs a threshold the quoted lane will actually cross.
        internal static double WarpThreshold(double metres)
        {
            double au=Math.Max(.5,metres/40000);
            return 40000*(au<=3 ? Math.Floor(2*au)/2 : au<=12 ? Math.Floor(au) :
                au<60 ? Math.Min(20,2*Math.Floor(au/2)) : 60);
        }

        internal static double WarpDistance(double metres)
        {
            double au=Math.Max(.5,metres/40000);
            return 40000*(au<=3 ? Math.Ceiling(2*au)/2 : au<=12 ? Math.Ceiling(au) :
                au<=20 ? 2*Math.Ceiling(au/2) : 60);
        }

        internal static long MinimumCharge(PrefabDesc desc) { return Math.Max(Step,desc.workEnergyPerTick/2/Step*Step); }
        internal static long FeedArmLoad()
        {
            var arm=LDB.items.Select(2011);
            return arm!=null && arm.prefabDesc!=null ? arm.prefabDesc.workEnergyPerTick : 0;
        }

        // Called only for a station that just completed this builder's own paid construction.
        internal static void Commission(PlanetFactory f,StationComponent station)
        {
            var power=f.powerSystem;
            if(station.pcId<=0 || station.pcId>=power.consumerCursor) return;
            var consumer=power.consumerPool[station.pcId];
            var desc=LDB.items.Select(f.entityPool[station.entityId].protoId).prefabDesc;
            if(consumer.id!=station.pcId || consumer.entityId!=station.entityId || consumer.networkId<=0 ||
                consumer.networkId>=power.netCursor || consumer.workEnergyPerTick!=desc.workEnergyPerTick) return;
            var net=power.netPool[consumer.networkId];
            if(net==null || net.consumers==null || net.id!=consumer.networkId || net.energyCapacity<=0) return;
            long other=net.consumers.Where(id=>id!=station.pcId).Sum(id=>Math.Max(power.consumerPool[id].workEnergyPerTick,power.consumerPool[id].idleEnergyPerTick));
            long available=Math.Max(0,net.energyCapacity-other-FeedArmLoad());
            long maximum=desc.workEnergyPerTick*5/Step*Step;
            power.consumerPool[station.pcId].workEnergyPerTick=Math.Max(MinimumCharge(desc),Math.Min(maximum,available/Step*Step));
            station.SetPCState(power.consumerPool);
        }
    }

    internal sealed partial class SurfacePower
    {
        // An ILS on its own circuit can charge and unload at the same time with partial
        // service. Use the worst case (empty station battery) and the installed arm spans.
        internal bool ServesImportBox(StationComponent station,BuildPreview[] layout,double requested,out double service,out double rate)
        {
            service=1; rate=0;
            if(station==null || station.pcId<=0) return false;
            var sys=factory.powerSystem;
            if(station.pcId>=sys.consumerCursor) return false;
            var con=sys.consumerPool[station.pcId];
            long capacity;
            if(con.id!=station.pcId || con.entityId!=station.entityId || !firm.TryGetValue(con.networkId,out capacity) || capacity<=0) return false;
            var net=sys.netPool[con.networkId];
            if(net==null || net.consumers==null || net.consumers.Any(i=>i!=station.pcId && sys.consumerPool[i].workEnergyPerTick>0)) return false;
            var arms=layout.Where(p=>p.desc.isInserter).ToArray();
            if(arms.Length==0 || arms.Any(p=>!existing.Any(n=>n.Network==con.networkId &&
                n.Position.DistanceSquared(Position(p.lpos))<=n.Cover*n.Cover))) return false;
            return PowerSimulation.DepotService(capacity,demand[con.networkId],
                arms.Sum(p=>Math.Max(p.desc.workEnergyPerTick,p.desc.idleEnergyPerTick)),
                arms.Sum(p=>LayoutPlanner.SorterPerMinute(p.item,p.parameters[0])),requested,out service,out rate);
        }

        // Use this only for an intake at the end of an existing belt. Other
        // consumers still require a separately priced production network.
        internal bool ServesExistingDepot(BuildPreview[] layout,double requested,out double service,out double rate)
        {
            service=rate=0;
            if(!AutomationActor.IsCompanion) return false;
            int grid=0;
            long work=0;
            double nominal=0;
            foreach(var arm in layout)
            {
                if(!arm.desc.isPowerConsumer) continue;
                if(!arm.desc.isInserter || arm.parameters==null || arm.paramCount<1) return false;
                var at=Position(LabStack.PowerPosition(factory,arm));
                int covered=0;
                foreach(var node in existing)
                {
                    if(node.Position.DistanceSquared(at)>node.Cover*node.Cover) continue;
                    // On a network boundary leave a merge to the ordinary power planner.
                    if(grid!=0 && grid!=node.Network) return false;
                    grid=covered=node.Network;
                }
                if(covered<=0) return false;
                work+=Math.Max(arm.desc.workEnergyPerTick,arm.desc.idleEnergyPerTick);
                nominal+=LayoutPlanner.SorterPerMinute(arm.item,arm.parameters[0]);
            }
            return grid>0 && PowerSimulation.DepotService(firm[grid],demand[grid],work,nominal,
                requested,out service,out rate);
        }
    }
}
