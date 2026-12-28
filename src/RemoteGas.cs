using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class OreBalance
    {
        internal sealed class Shortage
        {
            public int Item,Percent,Planet;
        }
        private static readonly Shortage[] Empty=new Shortage[0];
        private static OreBalance current;
        internal static Shortage[] Shortages
        {
            get { return current==null ? Empty : current.view; }
        }
        internal static bool Preferred(int item,int planet)
        {
            return Shortages.Any(s=>s.Item==item && s.Planet==planet);
        }
        private Shortage[] view=Empty;
        private readonly HashSet<int> warned=new HashSet<int>(),solar=new HashSet<int>();
        private long next;
        private int homeId;
        internal bool FireVein;
        internal void Bind(PlanetData home)
        {
            current=this;
            if(home!=null && homeId!=home.id)
            {
                next=0; homeId=home.id;
                view=Empty; FireVein=false;
            }
            Poll(GameMain.data);
        }
        internal void Detach() { if(current==this) current=null; }
        internal void Save(BlockRecord root)
        {
            root.Add("oreWarning",warned.ToArray()).Add("solar",solar.ToArray());
        }
        internal void Load(BlockRecord root)
        {
            var r=root.Get("oreWarning");
            if(r==null) return;
            warned.UnionWith(r.I);
            if(r.Get("solar")!=null) solar.UnionWith(r.Get("solar").I);
        }
        internal void Solar(PlanetData planet)
        {
            if(planet!=null && planet.type!=EPlanetType.Gas && planet.windStrength<=0 && solar.Add(planet.id))
            {
                CompanionNews.Tell("solar.site",2205,0,planet.id);
                Debug.Log("Remote solar site planet="+planet.id+" luminosity="+planet.luminosity);
            }
        }
        internal void Poll(GameData game)
        {
            if(game==null || game!=GameMain.data || GameMain.gameTick<next || homeId<=0) return;
            next=GameMain.gameTick+3600;
            try
            {
                var home=game.galaxy.PlanetById(homeId);
                if(home==null || home.star==null || home.factory==null || game.history==null) return;
                bool infinite=game.gameDesc.isInfiniteResource;
                long[] stock=new long[6],largest=new long[6];
                int[] best=new int[6];
                bool pending=false,fire=false;
                foreach(var p in home.star.planets)
                {
                    if(p==null || p.type==EPlanetType.Gas || p!=home && p.windStrength<=0 && p.luminosity<=0) continue;
                    if(p.loading || p.factoryLoading) { pending=true; continue; }
                    if(!p.runtimeVeinGroupsScanned || p.scanning)
                    {
                        if(!p.scanned && !p.scanning && p.factory==null) p.RunScanThread();
                        if(!p.scanned || p.scanning) pending=true;
                        continue;
                    }
                    var local=new long[6];
                    lock(p.veinGroupsLock)
                    {
                        var groups=p.runtimeVeinGroups;
                        if(groups==null) { pending=true; continue; }
                        foreach(var g in groups)
                        {
                            if(g.type==EVeinType.Fireice && p!=home && g.amount>0) fire=true;
                            int i=(int)g.type-1;
                            if(i<0 || i>=(p==home ? 6 : 4) || g.amount<=0 || g.pos.sqrMagnitude<=.1f) continue;
                            local[i]+=g.amount;
                        }
                    }
                    for(int i=0;i<6;i++)
                    {
                        stock[i]+=local[i];
                        if(local[i]>largest[i]) { largest[i]=local[i]; best[i]=p.id; }
                    }
                }
                if(pending) { next=GameMain.gameTick+60; return; }
                FireVein=fire;
                if(infinite) { view=Empty; next=GameMain.gameTick+432000; return; }
                // Finished-run envelope. Rockets consumed about 42% of silicon.
                // Approximate the other work by labs, installed buildings and shell fill.
                var sphere=game.dysonSpheres==null || home.star.index>=game.dysonSpheres.Length ? null :
                    game.dysonSpheres[home.star.index];
                double rockets=sphere==null ? 0 : Math.Min(1,sphere.totalConstructedStructurePoint/7560d);
                double cells=sphere==null || sphere.totalCellPoint<=0 ? 0 :
                    Math.Min(1,(double)sphere.totalConstructedCellPoint/sphere.totalCellPoint);
                var h=game.history;
                double study=(new[]{1104,1131,1606,1705,1416}.Count(h.TechUnlocked)+
                    5*Math.Min(1,(double)h.dysonNodeLatitude/FullSpherePlan.RequiredLatitude))/10;
                double built=Math.Min(1,home.factory.entityCount/20000d);
                double left=.42*(1-rockets)+.13*(1-cells)+.25*(1-study)+.20*(1-built);
                var costs=new[]{2500000,950000,1450000,1100000,1600000,4900000};
                var result=new List<Shortage>();
                for(int i=0;i<6;i++)
                {
                    double need=costs[i]*left*Math.Min(1,h.miningCostRate/(.94*.94));
                    int item=1001+i;
                    Debug.Log("Remote ore balance item="+item+" stock="+stock[i]+" need="+Math.Ceiling(need)+" planet="+best[i]);
                    if(stock[i]>=need) continue;
                    int percent=(int)(100*stock[i]/need);
                    result.Add(new Shortage { Item=item,Percent=percent,Planet=best[i] });
                    if(warned.Add(item))
                    {
                        CompanionNews.Tell("ore.short",item,percent,best[i]);
                        Debug.Log("Remote ore short item="+item+" percent="+percent+" planet="+best[i]);
                    }
                }
                view=result.ToArray();
                next=GameMain.gameTick+432000;
            }
            catch(Exception ex) { Debug.LogWarning("Remote ore scan deferred "+ex.Message); }
        }
    }

    internal sealed partial class RemoteIndustry
    {
        private readonly Dictionary<int,int> lastGasStock=new Dictionary<int,int>();
        private readonly Dictionary<int,long> drawUntil=new Dictionary<int,long>();
        internal double GreenReceipt;

        internal static bool CollectorPressure(int deployed,bool live,int held,int maximum,
            bool drawing,double bill,double yield)
        {
            if (deployed==0) return true;
            return live && deployed<14 && maximum>0 && held>=0 && 10L*held<7L*maximum &&
                bill>0 && (drawing || bill>yield+.01);
        }

        // A single vessel lot runs the collider for only part of an
        // import cycle. A survey on its empty tick must still see that
        // withdrawal. Discard evidence on rollback or replacement.
        private long colliderSurvey, colliderTick=-1, colliderGeneration;
        private int colliderId;
        internal static bool RecentCollider(long now,long stamp,long generation,long live)
        {
            return stamp>=0 && now>=stamp && now-stamp<=36000 && generation>0 && generation==live;
        }

        internal void ObserveCollider(PlanetData home,long tick)
        {
            if (GreenReceipt<=0 || home==null || home.factory==null || worker.factory!=home.factory) return;
            if (tick<colliderTick || tick<colliderSurvey-300) colliderSurvey=colliderTick=-1;
            if (tick<colliderSurvey) return;
            colliderSurvey=tick+300;
            var f=home.factory;
            var sys=f.factorySystem;
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                if (m.id!=i || m.recipeId!=104 || !m.replicating || m.recipeExecuteData==null ||
                    !FactoryStock.MatrixPart(f,m.entityId) ||
                    FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,m.entityId)<.95) continue;
                long generation=FactoryStock.Generation(f,m.entityId);
                if (generation<=0) continue;
                colliderId=m.entityId;
                colliderGeneration=generation;
                colliderTick=tick;
                return;
            }
        }

        // The same collector supplies both gases. Charge H2 spent by r40
        // only once, and credit naturally shipped D2 before conversion.
        internal static double HydrogenBill(double direct,double deuterium,double shipped)
        {
            return Math.Max(0,direct)+2*Math.Max(0,deuterium-Math.Max(0,shipped));
        }

        internal static double ExpansionHydrogen(double paid,int collectors,bool converting,double natural)
        {
            // Two working stacks need direct H2 and enough feedstock to
            // convert the D2 deficit. This schedules kits, never cargo.
            if (!(paid>0) || collectors<1 || !converting || !(natural>=0)) return 0;
            double target=paid<15 && collectors<2 ? 15 : Math.Min(30,Math.Max(15,2*paid));
            return HydrogenBill(12*target,5*target,natural);
        }

        internal bool GasExpansion(PlanetData home)
        {
            if (!Scaling) return true;
            int count=RemoteGas.Installed(home);
            if (count==0) return true;
            if (worker.factory!=home.factory || game.history.techQueueLength!=1) return false;
            var f=home.factory;
            var sys=f.factorySystem;
            bool launch=Launch!=null && (Launch.Installed(2312)>0 || Launch.Installed(2311)>0);
            int limit=ScalingSupply && Workload!=null ? 40 : launch ? 14 : GreenReceipt>=15 ? 10 : 6;
            if (count>=limit || GreenReceipt<=0 && !launch) return false;
            var bills=new Dictionary<int,double>{{1120,0},{1121,0}};
            var freight=FactoryStock.Freight(f);
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                if (m.id!=i || m.recipeExecuteData==null) continue;
                long live=FactoryStock.Generation(f,m.entityId);
                bool recent=GreenReceipt>0 && m.recipeId==104 && m.entityId==colliderId &&
                    RecentCollider(GameMain.gameTick,colliderTick,colliderGeneration,live) &&
                    FactoryStock.MatrixPart(f,m.entityId);
                if ((!m.replicating && !recent) || live<=0 ||
                    FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,m.entityId)<.95) continue;
                var data=m.recipeExecuteData;
                double cycles=3600.0*m.speed/Math.Max(1,data.timeSpend);
                for (int j=0;j<data.requires.Length;j++)
                    if (bills.ContainsKey(data.requires[j])) bills[data.requires[j]]+=cycles*data.requireCounts[j];
                if (m.recipeId==40) bills[1120]-=cycles*data.requireCounts[0];
            }
            // A stalled line may not be replicating on the survey tick.
            // Count paid demand as a floor, never as a second consumer.
            double rate=GreenReceipt;
            // A starter quote can buy several floors. Use the live load
            // only as a demand signal, never to grant a production receipt.
            if (GreenReceipt>0 && colliderId>0 &&
                RecentCollider(GameMain.gameTick,colliderTick,colliderGeneration,FactoryStock.Generation(f,colliderId)))
            {
                int floors=0;
                for (int i=1;i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    if (lab.id==i && !lab.researchMode && lab.recipeId==102 &&
                        FactoryStock.MatrixPart(f,lab.entityId) &&
                        FactorySurvey.NetworkFraction(f.powerSystem,lab.pcId,lab.entityId)>=.95) floors++;
                }
                rate=Math.Max(rate,5*Math.Min(floors,6));
            }
            double direct=Math.Max(bills[1120],12*rate);
            double deuterium=Math.Max(bills[1121],5*rate);
            if (ScalingSupply && Workload!=null && game.history.RecipeUnlocked(40))
            {
                double h=freight.SourceRate(1120)/count,d=freight.SourceRate(1121)/count;
                int needed=Workload.Collectors(h,d,1);
                if (needed>count && Standing(home,1120).Any() && Standing(home,1121).Any()) return true;
            }
            double equivalent=HydrogenBill(direct,deuterium,freight.SourceRate(1121));
            if (DysonResearch.StressShift(GameMain.gameTick,game.history.currentTech) &&
                Standing(home,1120).Any() && Standing(home,1121).Any() &&
                ExpansionHydrogen(GreenReceipt,count,game.history.RecipeUnlocked(40),freight.SourceRate(1121))>
                freight.SourceRate(1120)+.01) return true;
            if (equivalent<=freight.SourceRate(1120)+.01) return false;
            bills[1120]=equivalent;
            bills[1121]=deuterium;
            long now=GameMain.gameTick;
            bool grow=false;
            foreach (int item in new[]{1120,1121})
            {
                var slots=Standing(home,item).SelectMany(s=>s.storage).Where(s=>s.itemId==item &&
                    s.remoteLogic==ELogisticStorage.Demand && s.localLogic==ELogisticStorage.None).ToArray();
                int held=slots.Sum(s=>s.count),max=slots.Sum(s=>s.max),previous;
                if (lastGasStock.TryGetValue(item,out previous) && held<previous) drawUntil[item]=now+7200;
                lastGasStock[item]=held;
                long until;
                bool drawing=drawUntil.TryGetValue(item,out until) && now<=until;
                double source=FactoryStock.Freight(f).SourceRate(item);
                grow|=CollectorPressure(count,GreenReceipt>0 || launch,held,max,drawing,bills[item],source);
            }
            return grow;
        }

        private IEnumerable<Intent> GasOffers(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known,FreightNetwork freight)
        {
            if (!game.history.ItemUnlocked(ItemProto.stationCollectorId)) yield break;
            foreach (int item in new[]{1120,1121,1011})
            {
                long units;
                if (!demand.TryGetValue(item,out units) || units<=0 || Waiting(item)) continue;
                var paths=Standing(home,item).ToArray();
                double local=FactoryExpansion.Available(item,known.Where(o=>o.SelfFed && !o.Finite &&
                    freight.ReceiverForBelt(o.EntityId,item)==null).ToArray(),home.factory);
                double target=Math.Max(0,Rate(item)-local);
                if (target<=0) continue;
                if (freight.Supplier(item)!=null && paths.Length==0)
                {
                    if (StationSupply.CanStartRecurring(home.factory,item))
                        yield return new Intent { Kind=ActionKind.Receiver,Rank=2,Item=item,Units=units,Rate=target };
                    continue;
                }
                double deficit=target;
                if (paths.Length>0)
                {
                    if (!paths.Any(h=>Serving(h,item))) continue;
                    deficit=(ScalingSupply && Workload!=null ? target : Math.Min(target,freight.TransportRate(item)))-freight.SourceRate(item);
                    if (deficit<=.01) continue;
                }
                var gas=RemoteGas.Plan(home,item,units);
                if (gas==null) continue;
                var world=gas.World;
                var prefab=LDB.items.Select(ItemProto.stationCollectorId).prefabDesc;
                double net=LogisticsSimulation.CollectorPerMinute(world.gasSpeeds[Array.IndexOf(world.gasItems,item)],
                    prefab.stationCollectSpeed,world.gasTotalHeat,prefab.workEnergyPerTick,game.history.miningSpeedScale);
                int count=RemoteGas.CollectorGap(deficit,net,0,0);
                if (count<=0) continue;
                long lot=Math.Min(units,game.history.logisticShipCarries);
                if (paths.Length==0 && local>0)
                {
                    // Keep using the faster local starter lot. A consuming
                    // factory need not stockpile a full vessel load before an
                    // economical longer-term gas order can start.
                    double arrival=StationSupply.EstimateGasMinutes(home,item,lot);
                    if (LogisticsSimulation.LocalFirst(lot/local,0,arrival) && units/local<=arrival) continue;
                }
                // Stage batteries for the next pair, but repay and recheck
                // the equatorial site and gas balance on every flight.
                gas.Planned=count;
                yield return new Intent { Kind=ActionKind.Collector,Item=item,Units=units,Gas=gas,World=world,Rank=3,Quantity=count };
            }
        }

        internal IAutomaticConstruction CommissionGas(PlanetData home,SurfaceOutlet[] known,long cubes)
        {
            if (cubes<=0 || !ReadyForRoute(home) || !game.history.TechUnlocked(1606) ||
                !game.history.RecipeUnlocked(111) || !game.history.ItemUnlocked(ItemProto.stationCollectorId)) return null;
            var freight=FactoryStock.Freight(home.factory);
            scheduledBranch=null;
            // Connect both products of one dual-gas station before buying
            // more collection capacity. Never count the same collector twice.
            foreach (int item in new[]{1120,1121})
            {
                if (Deferred(item) || Standing(home,item).Any() || freight.Supplier(item)==null ||
                    !StationSupply.CanStartRecurring(home.factory,item)) continue;
                long units=cubes*(item==1120 ? 12 : 5);
                return Schedule(item,()=>StationSupply.Connect(item,units,known,item==1120 ? 360 : 150));
            }
            bool dual=home.star.planets.Any(p=>p.type==EPlanetType.Gas && p.gasItems!=null &&
                p.gasItems.Contains(1120) && p.gasItems.Contains(1121));
            double hydrogen=Math.Max(0,Math.Min(30,cubes)*(dual ? 12 : 22)+80-
                FactoryExpansion.Available(1120,known.Where(o=>o.SelfFed && !o.Finite &&
                    freight.ReceiverForBelt(o.EntityId,1120)==null).ToArray(),home.factory));
            bool convert=GreenReceipt>0 && game.history.RecipeUnlocked(40);
            if (convert) hydrogen=HydrogenBill(hydrogen,5*Math.Min(30,cubes),freight.SourceRate(1121));
            if (DysonResearch.StressShift(GameMain.gameTick,game.history.currentTech))
                hydrogen=Math.Max(hydrogen,ExpansionHydrogen(GreenReceipt,RemoteGas.Installed(home),convert,freight.SourceRate(1121)));
            if (ScalingSupply && Workload!=null && convert)
                hydrogen=Math.Max(hydrogen,Workload.Hydrogen(freight.SourceRate(1121)));
            int gap=RemoteGas.Forecast(home,game.history,hydrogen,dual && !convert ? 5*Math.Min(30,cubes) : 0);
            if (gap<1 || Deferred(1120)) return null;
            var gas=RemoteGas.Plan(home,1120,Math.Max(2000L,cubes*(dual ? 12 : 22)));
            if (gas==null) return null;
            // One actual kit per trip. Size the next trip from the live fleet.
            return Schedule(1120,()=>new RemoteProject(gas,known));
        }

        private IAutomaticConstruction NextGas(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known)
        {
            if(!game.history.ItemUnlocked(ItemProto.stationCollectorId)) return null;
            foreach(int item in new[]{1120,1121,1011})
            {
                long needed;
                if(!demand.TryGetValue(item,out needed) || needed<=0 || Deferred(item)) continue;
                var factory=home.factory;
                if(FactoryStock.Freight(factory).Supplier(item)!=null)
                {
                    if(factory.transport==null || factory.transport.stationPool==null) continue;
                    if(factory.transport.stationPool.Take(factory.transport.stationCursor).Any(s=>s!=null &&
                        s.id>0 && Owns(home,s) && FreightNetwork.StandingDemand(s,item) && FreightNetwork.HasOutlet(s,item))) continue;
                    if(StationSupply.CanStartRecurring(factory,item))
                        return Schedule(item,()=>StationSupply.Recurring(new MissingFactoryFeed(item,needed),known));
                    continue;
                }
                var project=RemoteGas.Plan(home,item,needed);
                if(project!=null) return Schedule(item,()=>new RemoteProject(project,known));
            }
            return null;
        }
    }

    // A gas giant has no land, veins or assembly footprints to generate. The
    // native transport owns extraction and logistics once the station exists.
    internal sealed class RemoteGas
    {
        internal PlanetData World;
        internal int Item;
        internal long Quantity;
        private Vector3 position;
        internal Vector3 Position { get { return position; } }
        internal int Planned=1;

        internal static int CollectorGap(double hydrogen,double hRate,double deuterium,double dRate)
        {
            // One station supplies both products on a dual-gas giant.
            return Math.Min(40,Math.Max(LogisticsSimulation.CollectorsNeeded(hydrogen,hRate),
                LogisticsSimulation.CollectorsNeeded(deuterium,dRate)));
        }

        internal static double Hydrogen(PlanetData home,out int count)
        {
            count=0;
            double rate=0;
            foreach(var p in home.star.planets)
            {
                if(p.type!=EPlanetType.Gas || p.factory==null || p.factory.transport==null ||
                    p.gasItems==null || p.gasSpeeds==null) continue;
                int slot=Array.IndexOf(p.gasItems,1120);
                if(slot<0 || slot>=p.gasSpeeds.Length) continue;
                var f=p.factory;
                for(int i=1;i<f.transport.stationCursor;i++)
                {
                    var s=f.transport.stationPool[i];
                    if(s==null || s.id!=i || s.planetId!=p.id || !s.isCollector || s.entityId<=0 ||
                        s.entityId>=f.entityCursor || f.entityPool[s.entityId].id!=s.entityId ||
                        f.entityPool[s.entityId].stationId!=i || s.storage==null) continue;
                    bool supplies=false;
                    foreach(var slotData in s.storage)
                        if(slotData.itemId==1120 && slotData.remoteLogic==ELogisticStorage.Supply) { supplies=true; break; }
                    if(!supplies) continue;
                    var d=LDB.items.Select(ItemProto.stationCollectorId).prefabDesc;
                    rate+=LogisticsSimulation.CollectorPerMinute(p.gasSpeeds[slot],d.stationCollectSpeed,
                        p.gasTotalHeat,d.workEnergyPerTick,GameMain.history.miningSpeedScale);
                    count++;
                }
            }
            return rate;
        }

        internal static int Installed(PlanetData home)
        {
            return home.star.planets.Where(p=>p.type==EPlanetType.Gas && p.factory!=null &&
                p.factory.transport!=null && p.gasItems!=null && p.gasItems.Contains(1120))
                .Sum(p=>p.factory.transport.stationPool.Take(p.factory.transport.stationCursor)
                    .Count(s=>s!=null && s.id>0 && s.isCollector && s.planetId==p.id));
        }

        internal static int Forecast(PlanetData home,GameHistoryData history,double hydrogen,double deuterium)
        {
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            if (proto==null || proto.prefabDesc==null) return 0;
            var desc=proto.prefabDesc;
            int best=0;
            foreach (var gas in home.star.planets.Where(p=>p.type==EPlanetType.Gas && p.gasItems!=null && p.gasSpeeds!=null))
            {
                Func<int,double> rate=id=>{
                    int index=Array.IndexOf(gas.gasItems,id);
                    return index<0 || index>=gas.gasSpeeds.Length ? 0 :
                        LogisticsSimulation.CollectorPerMinute(gas.gasSpeeds[index],desc.stationCollectSpeed,
                            gas.gasTotalHeat,desc.workEnergyPerTick,history.miningSpeedScale);
                };
                int installed=gas.factory==null || gas.factory.transport==null ? 0 :
                    gas.factory.transport.stationPool.Take(gas.factory.transport.stationCursor)
                        .Count(s=>s!=null && s.id>0 && s.isCollector && s.planetId==gas.id);
                int gap=Math.Max(0,CollectorGap(hydrogen,rate(1120),deuterium,rate(1121))-installed);
                if (gap>0 && (best==0 || gap<best)) best=gap;
            }
            return best;
        }

        internal static bool Available(PlanetData p)
        {
            if(p==null || p.type!=EPlanetType.Gas || p==AutomationActor.Planet || p.loading || p.factoryLoading ||
                p.scanning || p.factory!=null && p.factory.transport==null) return false;
            if(p!=GameMain.localPlanet)
            {
                if(parkedGiant==p) parkedGiant=null;
                return !p.factoryLoaded && p.physics==null;
            }
            return p.loaded && p.factoryLoaded && p.physics!=null && p.factory!=null &&
                GameMain.mainPlayer!=null && GameMain.mainPlayer.planetData==p && parkedGiant!=p;
        }

        private static PlanetData parkedGiant;
        internal static void ResetGiant() { parkedGiant=null; }
        internal static void Park(PlanetData p)
        {
            if(p==GameMain.localPlanet) parkedGiant=p;
            Debug.Log("Remote gas deferred planet="+p.id);
        }

        internal static bool ClearOfPlayer(PlanetData p,Vector3 pos)
        {
            if(p!=GameMain.localPlanet) return true;
            var box=LDB.items.Select(ItemProto.stationCollectorId).prefabDesc.buildCollider;
            float radius=1.5f+box.pos.magnitude+box.ext.magnitude;
            return GameMain.mainPlayer!=null && (GameMain.mainPlayer.position-pos).sqrMagnitude>radius*radius;
        }

        private static float Height(PlanetData p) { return p.realRadius*1.025f+0.2f; }

        internal static bool CanBuild(PlanetFactory f,Vector3 pos)
        {
            var game=GameMain.data;
            if(!AutomationActor.IsCompanion || game==null || f==null || f.gameData!=game || f.index<0 ||
                f.index>=game.factoryCount || game.factories[f.index]!=f || !Available(f.planet) ||
                f.planet.factory!=f || Math.Abs(pos.y)>0.1f || Math.Abs(pos.magnitude-Height(f.planet))>0.1f) return false;
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            return proto!=null && proto.BuildInGas && proto.prefabDesc.isCollectStation && ClearOfPlayer(f.planet,pos) && GasCollectorTrip.Clear(f.planet,proto,pos);
        }

        internal static RemoteGas Plan(PlanetData home,int item,long needed)
        {
            var owner=RemoteIndustry.Current;
            if ((item==1120 || item==1121) && owner!=null && !owner.GasExpansion(home)) return null;
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            if(proto==null || proto.prefabDesc==null || !proto.BuildInGas || !proto.prefabDesc.isCollectStation) return null;
            foreach(var gas in home.star.planets.Where(Available))
            {
                int slot=gas.gasItems==null ? -1 : Array.IndexOf(gas.gasItems,item);
                if(slot<0 || gas.gasSpeeds==null || gas.gasSpeeds.Length<=slot ||
                    LogisticsSimulation.CollectorPerMinute(gas.gasSpeeds[slot],proto.prefabDesc.stationCollectSpeed,
                        gas.gasTotalHeat,proto.prefabDesc.workEnergyPerTick,GameMain.history.miningSpeedScale)<=0) continue;
                for(int i=0;i<40;i++)
                {
                    float longitude=i*(2f*Mathf.PI/40);
                    var pos=new Vector3(Mathf.Sin(longitude),0,Mathf.Cos(longitude))*Height(gas);
                    if(ClearOfPlayer(gas,pos) && GasCollectorTrip.Clear(gas,proto,pos))
                        return new RemoteGas { World=gas,Item=item,Quantity=needed,position=pos };
                }
            }
            return null;
        }

        // The catalog's r111 uses reinforced thrusters (1406). The trip
        // requires a separate ordinary thruster (1405), even after this craft.
        internal static int MissingCells(Player actor,RecipeProto recipe)
        {
            int cell=recipe==null || recipe.Items==null ? -1 : Array.IndexOf(recipe.Items,2207);
            if (cell<0 || recipe.ID!=111 || recipe.ItemCounts[cell]!=20 || recipe.Results.Length!=1 ||
                recipe.Results[0]!=ItemProto.stationCollectorId || recipe.ResultCounts[0]!=1)
                throw new ProductionSiteUnavailable("Orbital collector bill changed");
            long reserved=FactoryStock.InstallationNeeds(actor.factory).Due(2207);
            return (int)Math.Min(20,Math.Max(0,20L+reserved-actor.package.GetItemCount(2207)));
        }

        internal static bool CanSubmit(Player actor,RecipeProto recipe)
        {
            if (MissingCells(actor,recipe)>0) return false;
            bool ready=Enumerable.Range(0,recipe.Items.Length).All(i=>
                actor.package.GetItemCount(recipe.Items[i])>=recipe.ItemCounts[i]);
            return LogisticsSimulation.CollectorPaid(actor.package.GetItemCount(2207),
                (int)Math.Min(int.MaxValue,FactoryStock.InstallationNeeds(actor.factory).Due(2207)),ready);
        }

        internal Dictionary<int,int> Bill(PlanetData home)
        {
            var bill=new Dictionary<int,int>{{ItemProto.stationCollectorId,1}};
            if(!StationSupply.HasOwnedHub(home))
            {
                if (RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling || !RemoteIndustry.Current.HasDock(home))
                    bill.Add(StationSupply.StationItem,1);
                bill.Add(StationSupply.ShipItem,1);
            }
            return bill;
        }

        internal void Open(GameData game)
        {
            var stats=game.statistics.production.factoryStatPool;
            if(World.factory==null && (game.factoryCount>=game.factories.Length || game.factoryCount>=stats.Length ||
                game.factories[game.factoryCount]!=null)) throw new ProductionSiteUnavailable("궤도 채집기 등록 공간을 확인합니다.");
            var factory=game.GetOrCreateFactory(World);
            if(!CanBuild(factory,position) || stats[factory.index]==null)
                throw new ProductionSiteUnavailable("적도 채집기 사이 간격과 공장 등록 상태를 다시 확인합니다.");
        }

        internal bool Build(GameData game,Player worker)
        {
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            if(worker.package.GetItemCount(proto.ID)<1) return false;
            var factory=World.factory;
            if(!CanBuild(factory,position) || factory.gameData!=game)
                throw new ProductionSiteUnavailable("적도에 예약한 궤도 채집기 위치가 변경됐습니다.");
            var rotation=Maths.SphericalRotation(position,0);
            var ghost=new PrebuildData {protoId=(short)proto.ID,modelIndex=(short)proto.ModelIndex,
                pos=position,pos2=position,rot=rotation,rot2=rotation};
            ghost.InitParametersArray(0);
            int id=RemoteMineSite.Place(factory,worker,ghost);
            if(id<=0) return false;
            int station=factory.entityPool[id].stationId;
            var source=station>0 && station<factory.transport.stationCursor ? factory.transport.stationPool[station] : null;
            if(source==null || source.id!=station || source.entityId!=id || source.gid<=0 || !source.isCollector ||
                !source.storage.Any(s=>s.itemId==Item && s.remoteLogic==ELogisticStorage.Supply))
                throw new ProductionSiteUnavailable("설치한 궤도 채집기의 공급 설정을 확인합니다.");
            return true;
        }
    }
}
