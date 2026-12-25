using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // Rebuild from saved station settings and connected factory components. Docked inventory alone has no production rate.
    internal sealed class FreightNetwork
    {
        private readonly PlanetFactory home;
        private readonly GameHistoryData history;
        private readonly StationComponent[] stations;
        private readonly int stationCount;
        private readonly Func<StationComponent, int, bool> temporary;
        internal Func<StationComponent,int,StationComponent,bool> SharedExporter { get; set; }
        internal Func<PlanetFactory,StationComponent,int,bool> IsProcessor { get; set; }
        internal Func<StationComponent,int> AssemblyProduct { get; set; }
        private readonly Dictionary<PlanetFactory, FactorySurvey> exporters = new Dictionary<PlanetFactory, FactorySurvey>();
        private readonly Dictionary<StationComponent,double[]> refined = new Dictionary<StationComponent,double[]>();

        internal FreightNetwork(PlanetFactory home, GameHistoryData history, StationComponent[] stations, int count,
            Func<StationComponent, int, bool> temporary)
        {
            this.home = home;
            this.history = history;
            this.stations = stations ?? new StationComponent[0];
            stationCount = Math.Min(count, this.stations.Length);
            this.temporary = temporary;
        }

        private IEnumerable<StationComponent> Suppliers(int item)
        {
            for (int i = 1; i < stationCount; i++)
            {
                var s = stations[i];
                if (s != null && s.gid == i && s.isStellar && s.planetId != home.planet.id && s.planetId / 100 == home.planet.id / 100 &&
                    s.storage != null && s.storage.Any(v => v.itemId == item && v.remoteLogic == ELogisticStorage.Supply && v.max > 0))
                    yield return s;
            }
        }

        internal PlanetData Supplier(int item)
        {
            return Suppliers(item).Select(s => new { Station = s, World = home.planet.galaxy.PlanetById(s.planetId) })
                .Where(p => p.World != null && Production(p.Station, p.World, item) > 0)
                .OrderBy(p => (p.World.uPosition - home.planet.uPosition).sqrMagnitude)
                .Select(p => p.World).FirstOrDefault();
        }

        // Guard the pools of exporting worlds while a sliced survey is pending.
        internal Action<PlanetFactory> Watch;

        private double Production(StationComponent station, PlanetData world, int item)
        {
            double result=0;
            foreach(int step in ProductionSteps(station,world,item,q=>result=q)) { }
            return result;
        }

        private IEnumerable<int> ProductionSteps(StationComponent station, PlanetData world, int item,Action<double> finish)
        {
            if (station.isCollector)
            {
                int index = station.collectionIds == null ? -1 : Array.IndexOf(station.collectionIds, item);
                int gas = world.gasItems == null ? -1 : Array.IndexOf(world.gasItems, item);
                if (index < 0 || gas < 0 || station.collectionPerTick == null || index >= station.collectionPerTick.Length ||
                    station.collectionPerTick[index] <= 0 || world.gasSpeeds == null || gas >= world.gasSpeeds.Length) yield break;
                var collector = LDB.items.Select(ItemProto.stationCollectorId).prefabDesc;
                finish(LogisticsSimulation.CollectorPerMinute(world.gasSpeeds[gas], collector.stationCollectSpeed,
                    world.gasTotalHeat, collector.workEnergyPerTick, history.miningSpeedScale));
                yield break;
            }
            var factory = world.factory;
            if (factory == null || factory.transport == null || station.id <= 0 || station.id >= factory.transport.stationCursor ||
                factory.transport.stationPool[station.id] != station || factory.cargoTraffic == null || factory.factorySystem == null ||
                factory.powerSystem == null || station.storage.Any(s => s.itemId == item && s.localLogic == ELogisticStorage.Supply)) yield break;
            bool selfFed=IsProcessor!=null && IsProcessor(factory,station,item);
            if(!selfFed && HasOutlet(station,item)) yield break;
            FactorySurvey survey;
            if (!exporters.TryGetValue(factory, out survey))
            {
                if(Watch!=null) Watch(factory);
                exporters.Add(factory, survey = new FactorySurvey(factory) { RecurringMining=managedOwner!=null });
                // A remote import returning to this planet must not count as fresh extraction.
                foreach(int step in survey.PortSteps(history.miningSpeedScale,null,null)) yield return step;
            }
            double rate;
            if(selfFed)
            {
                int ore=station.storage[0].itemId;
                // Only the measured mine inlet can feed this smelter. The
                // station's own output is not another source of raw ore.
                int assembled=AssemblyProduct==null ? 0 : AssemblyProduct(station);
                double[] free;
                if(!refined.TryGetValue(station,out free))
                {
                    int bar=station.storage[1].itemId;
                    double raw,made,direct;
                    survey.StationInputs.TryGetValue(Tuple.Create(station.id,bar),out direct);
                    // An inline furnace may consume the whole ore lane before it reaches
                    // the station. Its bar output was already paid for in the first pass.
                    survey.StationInputs.TryGetValue(Tuple.Create(station.id,ore),out raw);
                    made=direct;
                    if(raw>0)
                    {
                        var local=new FactorySurvey(factory);
                        foreach(int step in local.PortSteps(history.miningSpeedScale,
                            (s,id)=>s==station && id==ore?Partition(station,id,raw):0,null)) yield return step;
                        local.StationInputs.TryGetValue(Tuple.Create(station.id,bar),out made);
                    }
                    else if(direct<=0) yield break;
                    var r=LDB.items.Select(bar).maincraft;
                    double cost=(double)r.ItemCounts[0]/r.ResultCounts[0];
                    // A mill on the mine's inlet already paid its ore before
                    // the station. Only the station-fed mills draw from raw.
                    made=Math.Min(made,direct+raw/cost);
                    double finished=0;
                    if(assembled>0)
                    {
                        // Trace a single import from the receiving colony's
                        // coordinates. The supplying smelter cannot recurse
                        // into this assembly. Its demand occupies one ship.
                        int copper=station.storage[2].itemId;
                        var fleet=new FreightNetwork(factory,history,stations,stationCount,temporary){IsProcessor=IsProcessor,Watch=Watch};
                        double imported=0;
                        if(managedOwner!=null)
                        {
                            foreach(int step in CopperSteps(fleet,station,copper,q=>imported=q)) yield return step;
                        }
                        else if(station.storage.Count(s=>s.itemId!=0 && s.remoteLogic==ELogisticStorage.Demand)==1)
                            foreach(int step in fleet.ImportSteps(station,copper,true,q=>imported=q)) yield return step;
                        if(imported>0 && made>0)
                        {
                            var workshop=new FactorySurvey(factory);
                            foreach(int step in workshop.PortSteps(history.miningSpeedScale,
                                (s,id)=>s!=station?0:Partition(station,id,id==bar?made:id==copper?imported:0),null)) yield return step;
                            workshop.StationInputs.TryGetValue(Tuple.Create(station.id,assembled),out finished);
                        }
                    }
                    double excess=made;
                    if(finished>0)
                    {
                        var process=LDB.items.Select(assembled).maincraft;
                        int index=Array.IndexOf(process.Items,bar);
                        excess=Math.Max(0,made-finished*process.ItemCounts[index]/process.ResultCounts[0]);
                    }
                    refined[station]=free=new[]{Math.Max(0,raw-Math.Max(0,made-direct)*cost),excess,finished};
                }
                finish(free[item==ore?0:item==assembled?2:1]);
                yield break;
            }
            finish(survey.StationInputs.TryGetValue(Tuple.Create(station.id, item), out rate) ? rate : 0);
        }

        internal static bool HasOutlet(StationComponent station, int item)
        {
            return station.slots != null && station.storage != null && station.slots.Any(s => s.beltId > 0 && s.dir == IODir.Output &&
                s.storageIdx > 0 && s.storageIdx <= station.storage.Length && station.storage[s.storageIdx - 1].itemId == item);
        }

        internal static bool StandingDemand(StationComponent station, int item)
        {
            return HasOutlet(station, item) && station.storage.Any(s => s.itemId == item && s.remoteLogic == ELogisticStorage.Demand);
        }

        // A steady units/minute rate does not capture the wait for the first vessel.
        // Follow the actual input belts to this box before extending its commissioning window.
        internal static bool CanWarp(StationComponent hub,double distance,GameHistoryData h)
        {
            return h.logisticShipWarpDrive && hub.warperCount>=2 && distance>=hub.warpEnableDist &&
                h.logisticShipWarpSpeedModified>h.logisticShipSailSpeedModified+1;
        }

        internal static long Travel(PlanetData world,StationComponent from,StationComponent to,float sail,float warp)
        {
            if(from.shipDiskPos==null || from.shipDiskPos.Length==0 || to.shipDiskPos==null ||
                to.shipDiskPos.Length==0 || world.galaxy.astrosData==null) return 0;
            var poses=world.galaxy.astrosData;
            return (long)from.CalcRemoteSingleTripTime(poses,to,sail,warp,warp>sail+1,1,0)+
                from.CalcRemoteSingleTripTime(poses,to,sail,warp,warp>sail+1,-1,0);
        }

        internal static double FlightSeconds(PlanetData home,PlanetData world,StationComponent receiver,int item,GameHistoryData h)
        {
            float sail=Math.Max(1,h.logisticShipSailSpeedModified);
            double distance=(home.uPosition-world.uPosition).magnitude+home.realRadius+world.realRadius;
            float warp=CanWarp(receiver,distance,h) ? h.logisticShipWarpSpeedModified : 0;
            var ports=world.factory==null ? null : world.factory.transport;
            for(int i=1;ports!=null && i<ports.stationCursor;i++)
            {
                var source=ports.stationPool[i];
                if(source==null || source.id!=i || !source.isStellar || source.storage==null ||
                    !source.storage.Any(s=>s.itemId==item && s.remoteLogic==ELogisticStorage.Supply)) continue;
                long ticks=Travel(home,receiver,source,sail,warp);
                if(ticks>0) return ticks/60d;
            }
            return 2*distance/sail;
        }

        internal long FirstShipmentTicks(int boxEntity, int item)
        {
            var pickups = new HashSet<int>();
            var arms = home.factorySystem;
            if (arms == null || arms.inserterPool == null || home.entityPool == null ||
                home.transport == null || home.transport.stationPool == null) return 0;
            for (int i = 1; i < arms.inserterCursor; i++)
            {
                var arm = arms.inserterPool[i];
                if (arm.id != i || arm.insertTarget != boxEntity || arm.pickTarget <= 0 ||
                    arm.pickTarget >= home.entityCursor || arm.filter != 0 && arm.filter != item) continue;
                var entity = home.entityPool[arm.pickTarget];
                if (entity.id == arm.pickTarget && entity.beltId > 0) pickups.Add(entity.beltId);
            }
            if (pickups.Count == 0) return 0;
            var receivers = new HashSet<StationComponent>(home.transport.stationPool.Take(home.transport.stationCursor)
                .Where(s => s != null && s.id > 0 && s.isStellar && StandingDemand(s, item) && FeedsPickups(s, item, pickups)));
            if (receivers.Count == 0) return 0;
            long earliest = long.MaxValue;
            for (int gid = 1; gid < stationCount; gid++)
            {
                var owner = stations[gid];
                if (owner == null || owner.gid != gid) continue;
                for (int s = 0; s < owner.workShipCount; s++)
                {
                    var ship = owner.workShipDatas[s];
                    if (ship.itemId != item || ship.itemCount <= 0 || ship.otherGId <= 0 || ship.otherGId >= stationCount) continue;
                    var other = stations[ship.otherGId];
                    if (other == null || other.gid != ship.otherGId || !receivers.Contains(ship.direction > 0 ? other : owner)) continue;
                    bool warp=history.logisticShipWarpDrive && (ship.warperCnt>0 || ship.warpState>0);
                    long ticks = owner.CalcRemoteSingleTripTime(home.planet.galaxy.astrosData, other,
                        history.logisticShipSailSpeedModified, warp ? history.logisticShipWarpSpeedModified : 0,
                        warp, ship.direction, 0);
                    if (ticks > 0) earliest = Math.Min(earliest, ticks);
                }
            }
            return earliest == long.MaxValue ? 0 : earliest;
        }

        internal StationComponent ReceiverForBelt(int entityId,int item)
        {
            if(home.transport==null || entityId<=0 || entityId>=home.entityCursor || home.entityPool[entityId].id!=entityId) return null;
            int belt=home.entityPool[entityId].beltId;
            if(belt<=0) return null;
            var targets=new HashSet<int>{belt};
            for(int i=1;i<home.transport.stationCursor;i++)
            {
                var station=home.transport.stationPool[i];
                if(station!=null && station.id==i && station.isStellar && !station.isCollector && StandingDemand(station,item) &&
                    FeedsPickups(station,item,targets)) return station;
            }
            return null;
        }

        internal bool IdleDischarge(int entity,int item)
        {
            var dock=ReceiverForBelt(entity,item);
            if (dock==null || home.factorySystem==null) return false;
            var belts=home.cargoTraffic;
            var path=new HashSet<int>();
            int head=home.entityPool[entity].beltId;
            while (head>0 && head<belts.beltCursor && belts.beltPool[head].id==head &&
                path.Add(belts.beltPool[head].entityId))
            {
                if (dock.slots.Any(s=>s.beltId==head && s.dir==IODir.Output))
                {
                    var sys=home.factorySystem;
                    for (int i=1;i<sys.inserterCursor;i++)
                    {
                        var arm=sys.inserterPool[i];
                        if (arm.id==i && (path.Contains(arm.pickTarget) ||
                            arm.bidirectional && path.Contains(arm.insertTarget))) return false;
                    }
                    return true;
                }
                head=belts.beltPool[head].mainInputId;
            }
            return false;
        }

        private bool FeedsPickups(StationComponent receiver, int item, HashSet<int> pickups)
        {
            var traffic = home.cargoTraffic;
            var seen = new HashSet<int>();
            foreach (var port in receiver.slots)
            {
                if (port.dir != IODir.Output || port.storageIdx <= 0 || port.storageIdx > receiver.storage.Length) continue;
                var slot = receiver.storage[port.storageIdx - 1];
                if (slot.itemId != item || slot.remoteLogic != ELogisticStorage.Demand) continue;
                for (int belt = port.beltId; belt > 0 && belt < traffic.beltCursor && seen.Add(belt); belt = traffic.beltPool[belt].outputId)
                {
                    if (traffic.beltPool[belt].id != belt) break;
                    if (pickups.Contains(belt)) return true;
                }
            }
            return false;
        }

        private bool Contested(StationComponent exporter, StationComponent receiver, int item)
        {
            for (int id = 1; id < stationCount; id++)
            {
                var other = stations[id];
                if (managedOwner!=null && other!=null && other.gid==id && other.planetId==home.planet.id &&
                    managedOwner.Owns(home.planet,other) && StandingDemand(other,item) &&
                    (temporary==null || !temporary(other,item))) continue;
                if (other == null || other.gid != id || other == receiver || other.planetId == exporter.planetId || !other.isStellar ||
                    other.storage == null || !other.storage.Any(s => s.itemId == item && s.max > 0 && s.remoteLogic == ELogisticStorage.Demand)) continue;
                var world = home.planet.galaxy.PlanetById(other.planetId);
                var source = home.planet.galaxy.PlanetById(exporter.planetId);
                if (world == null || source == null) continue;
                double distance = (world.uPosition - source.uPosition).magnitude;
                if (other.idleShipCount + other.workShipCount > 0 && distance <= other.tripRangeShips &&
                    (!exporter.isCollector || other.includeOrbitCollector) ||
                    exporter.idleShipCount + exporter.workShipCount > 0 && distance <= exporter.tripRangeShips) return true;
            }
            return false;
        }

        private bool Trip(StationComponent receiver, StationComponent exporter, int item, int minimum, float sail,
            out PlanetData world, out double flightSeconds, out long energy)
        {
            world = home.planet.galaxy.PlanetById(exporter.planetId);
            flightSeconds = 0;
            energy = 0;
            if (world == null || exporter.isCollector && !receiver.includeOrbitCollector ||
                !exporter.storage.Any(s => s.itemId == item && s.remoteLogic == ELogisticStorage.Supply && s.max >= minimum)) return false;
            double distance = (world.uPosition - home.planet.uPosition).magnitude;
            if (distance > receiver.tripRangeShips) return false;
            double metres=distance+world.realRadius+home.planet.realRadius;
            bool warp=CanWarp(receiver,metres,history);
            if(receiver.warperNecessary && metres>=receiver.warpEnableDist && !warp) return false;
            // DetermineDispatch charges the distance surcharge when the drive
            // is unlocked even if a non-mandatory vessel has run out of fuel.
            energy = receiver.CalcTripEnergyCost(metres, sail, history.logisticShipWarpDrive);
            if (energy <= 0 || energy > receiver.energyMax) return false;
            flightSeconds = Travel(home.planet,receiver,exporter,sail,warp ? history.logisticShipWarpSpeedModified : 0)/60d;
            return flightSeconds > 0;
        }

        private double SharedImport(StationComponent receiver,int item,int minimum,float sail,double shipSeconds,double charge)
        {
            double result=0;
            foreach(int step in SharedSteps(receiver,item,minimum,sail,shipSeconds,charge,q=>result=q)) { }
            return result;
        }

        private IEnumerable<int> SharedSteps(StationComponent receiver,int item,int minimum,float sail,double shipSeconds,double charge,Action<double> finish)
        {
            if (SharedExporter==null || minimum<=0) yield break;
            double time=0,energy=0,rate=0;
            foreach(var slot in receiver.storage)
            {
                if (slot.itemId<=0 || slot.remoteLogic==ELogisticStorage.None) continue;
                if (slot.remoteLogic!=ELogisticStorage.Demand || slot.max<minimum ||
                    slot.localLogic==ELogisticStorage.Supply || temporary!=null && temporary(receiver,slot.itemId)) yield break;
                var ports=Suppliers(slot.itemId).Take(2).ToArray();
                if (ports.Length!=1 || !SharedExporter(receiver,slot.itemId,ports[0]) || Contested(ports[0],receiver,slot.itemId))
                    yield break;
                PlanetData world; double seconds; long cost;
                int dispatch=Math.Min(minimum,ports[0].storage.First(v=>v.itemId==slot.itemId &&
                    v.remoteLogic==ELogisticStorage.Supply && v.max>0).max);
                if (!Trip(receiver,ports[0],slot.itemId,dispatch,sail,out world,out seconds,out cost)) yield break;
                double production=0;
                foreach(int step in ProductionSteps(ports[0],world,slot.itemId,q=>production=q)) yield return step;
                if (production<=0) yield break;
                time+=production/dispatch*seconds;
                energy+=production/dispatch*cost;
                if (slot.itemId==item) rate=production;
            }
            finish(LogisticsSimulation.SharedRate(rate,shipSeconds,charge,time,energy));
        }

        private double ColonyImport(StationComponent receiver,int item)
        {
            if(receiver.storage.Count(s=>s.itemId!=0 && s.remoteLogic==ELogisticStorage.Demand)!=1) return 0;
            return ImportRate(receiver,item,true);
        }

        internal double ImportRate(StationComponent receiver, int item)
        {
            if (PortRate!=null && receiver!=null && receiver.slots!=null)
                return Enumerable.Range(0,receiver.slots.Length).Sum(i=>PortRate(receiver,item,i,receiver.slots[i].beltId));
            return ImportRate(receiver,item,false);
        }

        private double ImportRate(StationComponent receiver, int item,bool processing)
        {
            double result=0;
            foreach(int step in ImportSteps(receiver,item,processing,q=>result=q)) { }
            return result;
        }

        internal IEnumerable<int> ImportSteps(StationComponent receiver, int item,bool processing,Action<double> finish)
        {
            if (item <= 0 || receiver.storage == null || receiver.slots == null || receiver.planetId != home.planet.id ||
                receiver.gid <= 0 || receiver.gid >= stationCount || stations[receiver.gid] != receiver || !receiver.isStellar ||
                receiver.isCollector || temporary != null && temporary(receiver, item)) yield break;
            int store = Array.FindIndex(receiver.storage, s => s.itemId == item && s.remoteLogic == ELogisticStorage.Demand);
            if (store < 0 || receiver.storage[store].localLogic == ELogisticStorage.Supply ||
                receiver.slots.Count(s => s.beltId > 0 && s.dir == IODir.Output && s.storageIdx == store + 1) != 1) yield break;
            int ships = receiver.idleShipCount + receiver.workShipCount, cargo = Math.Min(history.logisticShipCarries, receiver.storage[store].max);
            int minimum = LogisticsSimulation.LoadMinimum(history.logisticShipCarries, receiver.deliveryShips);
            // Unlike a production machine, an ILS accumulates energy even below 10% supply.
            double power = FactorySurvey.NetworkFraction(home.powerSystem, receiver.pcId, receiver.entityId, 0);
            if (ships <= 0 || cargo < minimum || power <= 0 || receiver.energyPerTick <= 0 || receiver.shipDiskPos == null || receiver.shipDiskPos.Length == 0) yield break;
            float sail = history.logisticShipSailSpeedModified;
            if (sail <= 0) yield break;
            double shipSeconds = 60.0 * ships, energyPerMinute = 3600.0 * receiver.energyPerTick * power;
            double dedicated=0;
            foreach(int step in SharedSteps(receiver,item,minimum,sail,shipSeconds,energyPerMinute,q=>dedicated=q)) yield return step;
            if (dedicated>0) { finish(dedicated); yield break; }
            // Reserve vessel time and charging energy for other products at their supplying factories' full output.
            // An unknown supplier or outbound shipping job has no defensible spare-capacity estimate.
            foreach (var other in receiver.storage.Where(s => s.itemId > 0 && s.itemId != item && s.max > 0))
            {
                if (other.remoteLogic == ELogisticStorage.Supply && !processing) yield break;
                if (other.remoteLogic != ELogisticStorage.Demand || other.max < minimum) continue;
                foreach (var source in Suppliers(other.itemId))
                {
                    PlanetData world; double seconds; long energy;
                    if (!Trip(receiver, source, other.itemId, minimum, sail, out world, out seconds, out energy)) continue;
                    double production=0;
                    foreach(int step in ProductionSteps(source,world,other.itemId,q=>production=q)) yield return step;
                    if (production <= 0) yield break;
                    double tripsPerMinute = production / minimum;
                    shipSeconds -= tripsPerMinute * seconds;
                    energyPerMinute -= tripsPerMinute * energy;
                }
            }
            if (shipSeconds <= 0 || energyPerMinute <= 0) yield break;
            double best = 0;
            foreach (var source in Suppliers(item))
            {
                PlanetData world; double seconds; long energy;
                if (Contested(source, receiver, item) || !Trip(receiver, source, item, minimum, sail, out world, out seconds, out energy)) continue;
                double shipping = minimum * Math.Min(shipSeconds / seconds, energyPerMinute / energy);
                double production=0;
                foreach(int step in ProductionSteps(source,world,item,q=>production=q)) yield return step;
                best = Math.Max(best, Math.Min(production, shipping));
            }
            finish(best);
        }

        private RemoteIndustry managedOwner;
        private readonly Dictionary<int,double> copperTaken=new Dictionary<int,double>();
        private readonly Dictionary<int,double> assigned=new Dictionary<int,double>();
        private readonly Dictionary<Tuple<int,int>,double> exported=new Dictionary<Tuple<int,int>,double>();
        internal double ReservedSource(int gid,int item)
        {
            double units;
            return exported.TryGetValue(Tuple.Create(gid,item),out units) ? units : 0;
        }
        private readonly Dictionary<int,double> availableSource=new Dictionary<int,double>();
        private readonly Dictionary<int,double> transportRoom=new Dictionary<int,double>();
        private readonly Dictionary<int,int> shipsRequired=new Dictionary<int,int>();
        private readonly HashSet<Tuple<int,int>> outletBound=new HashSet<Tuple<int,int>>();
        internal bool OutletBound(int gid,int item) { return outletBound.Contains(Tuple.Create(gid,item)); }
        internal double Assigned(int item) { double q; return assigned.TryGetValue(item,out q)?q:0; }
        internal double SourceRate(int item) { double q; return availableSource.TryGetValue(item,out q)?q:0; }
        internal double TransportRate(int item) { double q; return transportRoom.TryGetValue(item,out q)?q:0; }
        internal int RequiredShips(int gid) { int n; return shipsRequired.TryGetValue(gid,out n)?n:0; }

        private static double Partition(StationComponent station,int item,double total)
        {
            if (RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling || total<=0) return total;
            int count=station.slots.Count(s=>s.beltId>0 && s.dir==IODir.Output && s.storageIdx>0 &&
                s.storageIdx<=station.storage.Length && station.storage[s.storageIdx-1].itemId==item);
            return count==0 ? 0 : total/count;
        }

        // Allocate an assembly's copper before offering residual copper to home.
        // This fleet belongs to the colony, not to a second copy of the home ILS.
        private double ReserveCopper(FreightNetwork colony,StationComponent port,int copper)
        {
            double result=0;
            foreach(int step in CopperSteps(colony,port,copper,q=>result=q)) { }
            return result;
        }

        private IEnumerable<int> CopperSteps(FreightNetwork colony,StationComponent port,int copper,Action<double> finish)
        {
            var f=colony.home;
            if (port.workShipCount+port.idleShipCount<=0 || !StandingDemand(port,copper) ||
                port.storage.Count(s=>s.remoteLogic==ELogisticStorage.Demand)!=1) yield break;
            double power=FactorySurvey.NetworkFraction(f.powerSystem,port.pcId,port.entityId,0);
            double seconds=48d*(port.workShipCount+port.idleShipCount), energy=2880d*power*port.energyPerTick;
            int load=LogisticsSimulation.LoadMinimum(history.logisticShipCarries,port.deliveryShips);
            if (load<=0 || port.storage[2].max<load) yield break;
            double total=0;
            var sources=managedOwner.Exporters(f.planet,copper,true);
            foreach (var source in Watch==null ? sources : sources.ToArray())
            {
                PlanetData world; double flight; long cost;
                if (!colony.Trip(port,source,copper,load,history.logisticShipSailSpeedModified,out world,out flight,out cost)) continue;
                double prior;
                copperTaken.TryGetValue(source.gid,out prior);
                double production=0;
                foreach(int step in colony.ProductionSteps(source,world,copper,v=>production=v)) yield return step;
                double q=Math.Min(production-prior,load*Math.Min(seconds/flight,energy/cost));
                if (q<=0) continue;
                copperTaken[source.gid]=prior+q;
                seconds-=flight*q/load; energy-=cost*q/load; total+=q;
            }
            finish(total);
        }

        private sealed class Leg
        {
            internal int Receiver, Source, Item, Port, Belt, Slot, Grid, Cargo;
            internal double Production, Seconds, Capacity, GridEnergy, Charge;
            internal long Energy;
            internal int[] Segments;
        }

        private bool Path(int first,out int[] segments,out double capacity)
        {
            var path=new Leg();
            foreach(int step in PathSteps(first,path)) { }
            segments=path.Segments;
            capacity=path.Capacity;
            return segments!=null && segments.Length>0 && capacity>0;
        }

        private IEnumerable<int> PathSteps(int first,Leg path)
        {
            var traffic=home.cargoTraffic;
            path.Capacity=double.MaxValue;
            var seen=new HashSet<int>();
            for (int belt=first;belt>0;belt=traffic.beltPool[belt].outputId)
            {
                if (belt>=traffic.beltCursor || !seen.Add(belt) || traffic.beltPool[belt].id!=belt)
                    yield break;
                var b=traffic.beltPool[belt];
                path.Capacity=Math.Min(path.Capacity,360d*b.speed);
                if ((seen.Count & 255)==0) yield return 0;
            }
            path.Segments=seen.ToArray();
        }

        internal void AllocateHome(RemoteIndustry industry)
        {
            foreach(int step in AllocateSteps(industry)) { }
        }

        internal IEnumerable<int> AllocateSteps(RemoteIndustry industry)
        {
            if (industry==null || !industry.Scaling || AutomationActor.Planet!=home.planet) yield break;
            managedOwner=industry;
            var ports=new Dictionary<Tuple<int,int,int,int>,double>();
            var legs=new List<Leg>();
            var grid=home.powerSystem;
            var knownSources=new Dictionary<Tuple<int,int>,double>();
            var receivers=stations.Take(stationCount).Where(r=>r!=null && industry.Owns(home.planet,r) &&
                r.storage!=null && r.slots!=null).OrderBy(r=>r.gid).ToArray();
            var consumerIds=new HashSet<int>(receivers.Select(r=>r.pcId));
            foreach (var hub in receivers)
            {
                yield return 0;
                if (hub.pcId<=0 || hub.pcId>=grid.consumerCursor || hub.workShipDatas==null ||
                    hub.shipDiskPos==null || hub.shipDiskPos.Length==0 || history.logisticShipSailSpeedModified<=0) continue;
                var pc=grid.consumerPool[hub.pcId];
                double service=FactorySurvey.NetworkFraction(grid,hub.pcId,hub.entityId,0);
                if (service<=0 || pc.networkId<=0 || pc.networkId>=grid.netCursor || pc.workEnergyPerTick<=0) continue;
                var network=grid.netPool[pc.networkId];
                if (network==null || network.consumers==null) continue;
                long capacity=network.energyCapacity, load=0;
                int seen=0;
                IEnumerable<int> consumers=network.consumers;
                if(Watch!=null) consumers=consumers.ToArray();
                foreach(int id in consumers)
                {
                    if(!consumerIds.Contains(id))
                        load=checked(load+Math.Max(grid.consumerPool[id].workEnergyPerTick,grid.consumerPool[id].idleEnergyPerTick));
                    if ((++seen & 255)==0) yield return 0;
                }
                double spare=capacity-load;
                double charge=2880d*pc.workEnergyPerTick*service;
                int minimum=LogisticsSimulation.LoadMinimum(history.logisticShipCarries,hub.deliveryShips);
                if (minimum<=0 || hub.storage.Any(t=>t.remoteLogic==ELogisticStorage.Supply ||
                    t.itemId>0 && temporary(hub,t.itemId))) continue;
                for (int index=0;index<hub.slots.Length;index++)
                {
                    var socket=hub.slots[index];
                    int slot=socket.storageIdx-1;
                    if (socket.beltId<=0 || socket.dir!=IODir.Output || slot<0 || slot>=hub.storage.Length) continue;
                    var store=hub.storage[slot];
                    int item=store.itemId;
                    if (item<=0 || store.max<minimum || store.keepMode!=0 || store.remoteLogic!=ELogisticStorage.Demand ||
                        store.localLogic==ELogisticStorage.Supply && !industry.LocalRoutes.LocalImport(hub,item) ||
                        temporary(hub,item)) continue;
                    var path=new Leg();
                    foreach(int step in PathSteps(socket.beltId,path)) yield return step;
                    if(path.Segments==null || path.Segments.Length==0 || path.Capacity<=0) continue;
                    foreach (var source in Suppliers(item))
                    {
                        if (!(source.isCollector || SharedExporter!=null && SharedExporter(hub,item,source)) ||
                            Contested(source,hub,item)) continue;
                        PlanetData world; double seconds; long cost;
                        if (!Trip(hub,source,item,minimum,history.logisticShipSailSpeedModified,out world,out seconds,out cost)) continue;
                        double production;
                        var key=Tuple.Create(source.gid,item);
                        if (!knownSources.TryGetValue(key,out production))
                        {
                            foreach(int step in ProductionSteps(source,world,item,q=>production=q)) yield return step;
                            knownSources[key]=production;
                            yield return 0;
                        }
                        if (production<=0) continue;
                        legs.Add(new Leg { Receiver=hub.gid,Source=source.gid,Item=item,Port=index,Belt=socket.beltId,Slot=slot,
                            Grid=pc.networkId,GridEnergy=Math.Max(0,spare)*2880,Charge=charge,Seconds=seconds,Energy=cost,
                            Production=production,Capacity=path.Capacity,Cargo=minimum,Segments=path.Segments });
                    }
                }
            }

            var graph=new Snapshot();
            var keys=new Dictionary<Tuple<string,int,int>,int>();
            Func<string,int,int,double,int> handle=(kind,a,b,limit)=>{
                var key=Tuple.Create(kind,a,b);
                int id;
                if (keys.TryGetValue(key,out id)) return id;
                keys[key]=id=keys.Count+1;
                graph.Limits[id]=limit;
                return id;
            };
            var ordered=legs.OrderBy(l=>industry.Deadline(l.Item)).ThenBy(l=>l.Receiver).ThenBy(l=>l.Source)
                .ThenBy(l=>l.Item).ThenBy(l=>l.Port).ToArray();
            foreach (var l in ordered)
            {
                yield return 0;
                var hub=stations[l.Receiver];
                double held=0;
                if (l.Item==RemoteAssembly.Copper) copperTaken.TryGetValue(l.Source,out held);
                double production=Math.Max(0,l.Production-held);
                // Never shrink an installed science outlet to the *net* shortfall
                // after subtracting a full receiver. Stock is a buffer, not flow.
                double demand=industry.Rate(l.Item);
                if (l.Item==1004 || l.Item==1003)
                    demand=Math.Max(demand,history.TechUnlocked(1312) ? (l.Item==1004 ? 300 : 600) :
                        (l.Item==1004 ? 240 : 360));
                int fleet=hub.workShipCount+hub.idleShipCount;
                var edge=new Edge(graph.Routes.Count+1,industry.Deadline(l.Item),
                    handle("source",l.Source,l.Item,production),handle("tower",l.Receiver,l.Slot,hub.storage[l.Slot].max),
                    handle("port",l.Receiver,l.Port,l.Capacity),handle("fleet",l.Receiver,0,48d*fleet),
                    handle("energy",l.Receiver,0,l.Charge),handle("demand",l.Item,0,demand>0 ? demand : 1e9),
                    l.Cargo,l.Seconds,l.Energy);
                edge.Cost.Add(handle("grid",l.Grid,0,l.GridEnergy),(double)l.Energy/l.Cargo);
                foreach (int segment in l.Segments)
                {
                    if ((edge.Cost.Count & 127)==0) yield return 0;
                    edge.Cost.Add(handle("belt",segment,0,360d*home.cargoTraffic.beltPool[segment].speed),1);
                }
                graph.Routes.Add(edge);
            }
            // Protect a fair share on each independent ore outlet before
            // allocating the remaining ship seconds in deadline order.
            int[] ore=Enumerable.Range(0,ordered.Length).Where(i=>ordered[i].Item==1003 ||
                ordered[i].Item==1004).Select(i=>i+1).ToArray();
            // The Purple CPU and crystal-silicon branches use 16 and 4
            // ore per matrix. Their two physical outlets need unequal
            // shares of one source, not two copies of its production.
            var weights=new Dictionary<int,int>();
            foreach(var group in ore.GroupBy(id=>ordered[id-1].Receiver))
            {
                var portsSi=group.Where(id=>ordered[id-1].Item==1003)
                    .Select(id=>ordered[id-1].Port).Distinct().OrderBy(id=>id).ToArray();
                if (!history.TechUnlocked(1312) || portsSi.Length==0) continue;
                int silicon=group.Count(id=>ordered[id-1].Item==1003);
                int titanium=group.Count()-silicon;
                foreach (int id in group)
                {
                    var leg=ordered[id-1];
                    weights[id]=OreWeight(leg.Item,leg.Port==portsSi[0],portsSi.Length,silicon,titanium);
                }
            }
            // A full dock is still capable of future deliveries. Once both
            // gases have a physical path, reserve their share of ship time
            // and charge in the SAME constrained allocation as the ore.
            if (history.TechUnlocked(1606) && ordered.Any(l=>l.Item==1120 || l.Item==1121))
            {
                foreach (var group in Enumerable.Range(1,ordered.Length)
                    .Where(id=>ScienceWeight(ordered[id-1].Item)>0).GroupBy(id=>ordered[id-1].Receiver))
                {
                    foreach (var item in group.GroupBy(id=>ordered[id-1].Item))
                    {
                        int sum=item.Sum(id=>weights.ContainsKey(id) ? weights[id] : 1);
                        foreach (int id in item)
                        {
                            int split=weights.ContainsKey(id) ? weights[id] : 1;
                            weights[id]=Math.Max(1,(int)Math.Round(10000.0*ScienceWeight(item.Key)*split/sum));
                        }
                    }
                }
                ore=Enumerable.Range(1,ordered.Length).Where(id=>ScienceWeight(ordered[id-1].Item)>0).ToArray();
            }
            // Budget the new ore bank and both hydrogen consumers as a
            // single set of routes. Weights only divide the existing limits.
            // The port, exporter, ship time, grid and charge edges still bind.
            if (history.TechUnlocked(1705) && ordered.Any(l=>l.Item==1120))
            {
                // Do not divide a spare feed across several empty belt tails.
                // Observe physical pickers, including reverse-capable arms.
                var pickups=new HashSet<int>();
                if (industry.GreenReceipt>0 && DysonResearch.StressShift(GameMain.gameTick,history.currentTech))
                {
                    var sys=home.factorySystem;
                    for (int i=1;i<sys.inserterCursor;i++)
                    {
                        if ((i & 255)==0) yield return 0;
                        var arm=sys.inserterPool[i];
                        if (arm.id!=i) continue;
                        pickups.Add(arm.pickTarget);
                        if (arm.bidirectional) pickups.Add(arm.insertTarget);
                    }
                }
                foreach (var group in ore.GroupBy(i=>ordered[i-1].Receiver))
                foreach (var material in group.GroupBy(i=>ordered[i-1].Item))
                {
                    var outlets=material.GroupBy(i=>ordered[i-1].Belt).OrderBy(g=>g.Key).ToArray();
                    int[] priorities=Enumerable.Range(0,outlets.Length)
                        .Select(i=>BankWeight(material.Key,i,outlets.Length)).ToArray();
                    if (pickups.Count>0 && outlets.Length>1)
                        PoolSpare(priorities,outlets.Select(g=>ordered[g.First()-1].Segments
                            .Any(b=>pickups.Contains(home.cargoTraffic.beltPool[b].entityId))).ToArray());
                    for (int i=0;i<outlets.Length;i++)
                    {
                        int weight=priorities[i];
                        if (weight>0)
                            foreach (int edge in outlets[i]) weights[edge]=Math.Max(1,1000*weight/outlets[i].Count());
                    }
                }
            }
            yield return 0;
            var values=ScienceShares(graph,ore,weights);
            // Give each tower only its own attainable ship-seconds. An
            // infinite first fleet would absorb the second tower's work.
            var fleetSlots=keys.Where(p=>p.Key.Item1=="fleet").ToDictionary(p=>p.Value,
                p=>stations[p.Key.Item2].workShipDatas.Length);
            yield return 0;
            var purchase=AllocateFleetTargets(graph,fleetSlots);
            foreach (var p in keys.Where(p=>p.Key.Item1=="source"))
            {
                int item=p.Key.Item3;
                availableSource[item]=SourceRate(item)+graph.Limits[p.Value];
                graph.Limits[p.Value]=1e9;
            }
            yield return 0;
            var room=ScienceShares(graph,ore,weights);
            var work=new Dictionary<int,double>();
            for (int i=0;i<ordered.Length;i++)
            {
                var l=ordered[i];
                var key=Tuple.Create(l.Receiver,l.Item,l.Port,l.Belt);
                double prior;
                ports.TryGetValue(key,out prior);
                ports[key]=prior+values[i+1];
                assigned[l.Item]=Assigned(l.Item)+values[i+1];
                exported[Tuple.Create(l.Source,l.Item)]=ReservedSource(l.Source,l.Item)+values[i+1];
                transportRoom[l.Item]=TransportRate(l.Item)+room[i+1];
                work.TryGetValue(l.Receiver,out prior);
                work[l.Receiver]=prior+purchase[i+1]*l.Seconds/l.Cargo;
            }
            foreach (var p in work) shipsRequired[p.Key]=StationSupply.ShipsNeeded(p.Value,1,1,.8);
            foreach (var path in ordered.GroupBy(l=>Tuple.Create(l.Receiver,l.Item)))
            {
                if (path.All(l=>ports[Tuple.Create(l.Receiver,l.Item,l.Port,l.Belt)]+.01>=l.Capacity))
                    outletBound.Add(path.Key);
            }
            // Retain C5 for disjoint, unowned or unsupported single paths.
            foreach (var hub in stations.Take(stationCount).Where(h=>h!=null && h.planetId==home.planet.id &&
                h.storage!=null && h.slots!=null))
                for (int i=0;i<hub.slots.Length;i++)
                {
                    var port=hub.slots[i];
                    if (port.dir!=IODir.Output || port.beltId<=0 || port.storageIdx<=0 || port.storageIdx>hub.storage.Length) continue;
                    int item=hub.storage[port.storageIdx-1].itemId;
                    if (!StandingDemand(hub,item) || industry.Owns(home.planet,hub) && industry.ManagedItem(item)) continue;
                    double rate=0;
                    foreach(int step in ImportSteps(hub,item,false,q=>rate=q)) yield return step;
                    ports[Tuple.Create(hub.gid,item,i,port.beltId)]=rate;
                    yield return 0;
                }
            UsePortRates(ports);
        }

        internal Func<StationComponent,int,int,int,double> PortRate { get; private set; }
        internal void UsePortRates(Dictionary<Tuple<int,int,int,int>,double> rates)
        {
            var copy=new Dictionary<Tuple<int,int,int,int>,double>(rates);
            PortRate=(hub,item,port,head)=>{
                double q;
                if(hub==null || hub.gid<=0 || hub.gid>=stationCount || stations[hub.gid]!=hub ||
                    hub.planetId!=home.planet.id || hub.slots==null || port<0 || port>=hub.slots.Length ||
                    hub.slots[port].beltId!=head || hub.slots[port].dir!=IODir.Output ||
                    temporary!=null && temporary(hub,item) || !StandingDemand(hub,item)) return 0;
                int slot=hub.slots[port].storageIdx-1;
                if(slot<0 || slot>=hub.storage.Length || hub.storage[slot].itemId!=item ||
                    hub.storage[slot].remoteLogic!=ELogisticStorage.Demand ||
                    !copy.TryGetValue(Tuple.Create(hub.gid,item,port,head),out q)) return 0;
                if (hub.storage[slot].localLogic!=ELogisticStorage.Supply) return q;
                if (managedOwner==null || !managedOwner.LocalRoutes.LocalImport(hub,item)) return 0;
                return PlanetaryFreight.BeltShare(q,PlanetaryFreight.Outputs(hub,item));
            };
        }

        // Resource handles are unique across ALL resource types within one snapshot.
        internal sealed class Snapshot
        {
            internal readonly Dictionary<int,double> Limits=new Dictionary<int,double>();
            internal readonly List<Edge> Routes=new List<Edge>();
        }
        internal sealed class Edge
        {
            internal readonly int Id;
            internal readonly long Due;
            internal readonly Dictionary<int,double> Cost=new Dictionary<int,double>();
            internal Edge(int id,long due,int source,int tower,int outlet,int ships,int energy,int demand,
                int cargo,double seconds,long joules)
            {
                Id=id; Due=due;
                Cost.Add(source,1); Cost.Add(tower,1); Cost.Add(outlet,1); Cost.Add(demand,1);
                Cost.Add(ships,cargo>0?seconds/cargo:0);
                Cost.Add(energy,cargo>0?(double)joules/cargo:0);
            }
        }
        internal static Dictionary<int,double> AllocateFleetTargets(Snapshot snapshot,Dictionary<int,int> slots)
        {
            var plan=new Snapshot();
            foreach (var limit in snapshot.Limits)
            {
                int count;
                plan.Limits.Add(limit.Key,slots.TryGetValue(limit.Key,out count)
                    ? 48d*Math.Max(0,Math.Min(10,count)) : limit.Value);
            }
            plan.Routes.AddRange(snapshot.Routes);
            return AllocateRoutes(plan);
        }
        internal static Dictionary<int,double> AllocateOutlets(Snapshot snapshot,int[] ore)
        {
            return ScienceShares(snapshot,ore,null);
        }

        // Weight the material once. A fifth exporter into the same Si
        // outlet must not consume five times the shared vessel budget.
        internal static int OreWeight(int item,bool first,int ports,int silicon,int titanium)
        {
            int split=ports==2 ? (first ? 8 : 2) : 5;
            return item==1003 ? 2*split*Math.Max(1,titanium) : 5*Math.Max(1,silicon);
        }

        internal static int ScienceWeight(int item)
        {
            return item==1003 ? 6 : item==1004 ? 3 : item==1120 ? 3 : item==1121 ? 1 : 0;
        }

        // Preserve each working leg and the sum of this receiver's
        // weights. Keep a positive probe share on every other tail.
        internal static void PoolSpare(int[] priorities,bool[] busy)
        {
            if (priorities.Length!=busy.Length || !busy.Any(b=>b)) return;
            int spare=-1;
            for(int i=0;i<busy.Length;i++)
                if (!busy[i] && priorities[i]>0 &&
                    (spare<0 || priorities[i]>=priorities[spare])) spare=i;
            if (spare<0) return;
            for(int i=0;i<busy.Length;i++)
            {
                if (busy[i] || i==spare || priorities[i]<=1) continue;
                priorities[spare]+=priorities[i]-1;
                priorities[i]=1;
            }
        }

        internal static int BankWeight(int item,int index,int count)
        {
            if (index<0 || index>=count) return 0;
            if (item==1004) return index==count-1 ? 85 : 40;
            if (item==1003) return index==0 ? 150 : index==1 ? 40 : 65;
            if (item==1120) return index==0 ? 90 : 75;
            return item==1121 ? 10 : 0;
        }

        internal static Dictionary<int,double> ScienceShares(Snapshot snapshot,int[] ore,Dictionary<int,int> weights)
        {
            if (ore.Length<2) return AllocateRoutes(snapshot);
            Func<int,int> weight=id=>{
                int count;
                return weights!=null && weights.TryGetValue(id,out count) && count>0 ? count : 1;
            };
            var reserved=new HashSet<int>(ore);
            var routes=snapshot.Routes.Where(e=>reserved.Contains(e.Id)).ToArray();
            var shares=new Dictionary<int,double>();
            foreach (var e in routes)
                foreach (var cost in e.Cost)
                {
                    double value;
                    shares.TryGetValue(cost.Key,out value);
                    shares[cost.Key]=value+weight(e.Id)*cost.Value;
                }
            var rest=new Snapshot();
            foreach (var p in snapshot.Limits) rest.Limits[p.Key]=p.Value;
            rest.Routes.AddRange(snapshot.Routes);
            var floor=new Dictionary<int,double>();
            foreach (var e in routes)
            {
                double grant=e.Cost.Count==0 ? 0 : e.Cost.Min(c=>c.Value>0 && snapshot.Limits.ContainsKey(c.Key)
                    ? weight(e.Id)*snapshot.Limits[c.Key]/shares[c.Key] : 0);
                if (!(grant>0) || double.IsInfinity(grant)) continue;
                floor[e.Id]=grant;
                foreach (var c in e.Cost) rest.Limits[c.Key]=Math.Max(0,rest.Limits[c.Key]-grant*c.Value);
            }
            var result=AllocateRoutes(rest);
            foreach (var p in floor) result[p.Key]+=p.Value;
            return result;
        }

        internal static Dictionary<int,double> AllocateRoutes(Snapshot snapshot)
        {
            var remaining=new Dictionary<int,double>(snapshot.Limits);
            var result=new Dictionary<int,double>();
            foreach(var e in snapshot.Routes.OrderBy(x=>x.Due).ThenBy(x=>x.Id)) {
                double q=double.PositiveInfinity;
                foreach(var use in e.Cost) {
                    double capacity;
                    if(use.Key<=0 || !remaining.TryGetValue(use.Key,out capacity) || !(capacity>0) ||
                        !(use.Value>0) || double.IsInfinity(capacity) || double.IsInfinity(use.Value)) { q=0; break; }
                    q=Math.Min(q,capacity/use.Value);
                }
                if(double.IsInfinity(q)) q=0;
                result.Add(e.Id,q);
                if(q>0) foreach(var use in e.Cost)
                    remaining[use.Key]=Math.Max(0,remaining[use.Key]-q*use.Value);
            }
            return result;
        }
    }
}
