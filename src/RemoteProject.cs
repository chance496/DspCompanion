using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class RemoteIndustry
    {
        internal int TripItem(IAutomaticConstruction job)
        {
            return forecast!=null && forecast.Target==job ? scheduledItem : 0;
        }

        // A completed pad may outlive its order or its registration.
        // Inspect station records once on recovery, never the entity pool.
        internal void RecoverLandings(PlanetData home)
        {
            var f=home==null ? null : home.factory;
            if(f==null || worker==null || worker.factory!=f || f.transport==null ||
                f.transport.stationPool==null || game.galacticTransport==null) return;
            var pool=f.transport.stationPool;
            for(int i=1;i<f.transport.stationCursor && i<pool.Length;i++)
            {
                var h=pool[i];
                if(h==null || !h.isStellar || h.isCollector || h.isVeinCollector ||
                    !StationFeed.Live(f,h,i,h.gid,h.entityId) || Owns(home,h) ||
                    FactoryStock.Generation(f,h.entityId)<=0 || LocalRoutes.Reserved(h) ||
                    !h.slots.Any(p=>p.beltId==0) ||
                    h.storage.Any(v=>v.remoteLogic==ELogisticStorage.Supply || v.localLogic!=ELogisticStorage.None) ||
                    !h.storage.Any(v=>v.itemId==0 || v.remoteLogic==ELogisticStorage.Demand &&
                        h.idleShipCount+h.workShipCount==0)) continue;
                RegisterHub(f,h);
                Debug.Log("DSP Layout Planner site search: recovered receiver tick="+GameMain.gameTick+" entity="+h.entityId);
            }
        }

        internal bool ShipUnderWay(int item,string step)
        {
            var net=game.galacticTransport;
            if(net==null || net.stationPool==null) return false;
            foreach(int id in hubs.Keys)
            {
                if(id<=0 || id>=net.stationCursor || id>=net.stationPool.Length) continue;
                var s=net.stationPool[id];
                if(s!=null && s.gid==id && s.storage!=null && s.storage.Any(v=>
                    v.itemId>0 && v.remoteLogic==ELogisticStorage.Demand &&
                    (v.remoteOrder>0 || s.workShipCount>0 && s.storage.Count(p=>p.itemId!=0)==1) &&
                    (v.itemId==item || (item==0 || item==StationSupply.StationItem) &&
                        step.StartsWith(LayoutPlanner.ItemName(v.itemId)+" ",StringComparison.Ordinal)))) return true;
            }
            return false;
        }
    }

    // The local builder funds one remote team. It can carry output before
    // freight research, but can never create items or manually reduce a vein.
    internal sealed partial class RemoteProject : IAutomaticConstruction
    {
        internal PhaseAState Phase;
        private const int Thruster=1405, Miner=2301, Wind=2203;
        private readonly RemoteIndustry owner=RemoteIndustry.Current;
        private readonly Player worker=AutomationActor.Current;
        private readonly GameData game=GameMain.data;
        private readonly PlanetData home=AutomationActor.Planet;
        private readonly RemoteTerrain terrain=new RemoteTerrain();
        private readonly RemoteIndustry.Claim site;
        private readonly SurfaceOutlet[] sources;
        private Dictionary<int,int> kit;
        private List<ImportOrder> fuelStops;
        private readonly int item, requested, batch, dedicated;
        private readonly Vector3 inlet;
        private readonly long beltQuantity;
        private bool courierOnly;
        private readonly StationComponent finishedSource;
        private readonly HashSet<int> checkedWorlds=new HashSet<int>();
        private PlanetData away;
        private RemoteMineSite mine;
        private RemoteOreStation port;
        private RemoteOreStation.SurveyJob portSurvey;
        private RemoteSmelter mill;
        private readonly RemoteGas collector;
        private readonly StationBranch branch;
        private readonly Dictionary<int,int> reservedKit;
        private readonly Func<bool> canAttach;
        private int processed, smeltAfterStation, avoidPlanet;
        private int branchId, branchKey;
        private bool attached, extraOre;

        private bool extendOre;
        private RemoteMineSite.Shaft shaft;
        internal static RemoteProject AddShaft(int ore,SurfaceOutlet[] stock,RemoteIndustry.Claim claim)
        {
            var p=ResumeBranch(ore,stock,claim);
            p.extendOre=true;
            return p;
        }
        // One miner gives about a hundred ore a minute, the need of a single
        // Yellow row. More miners used to wait for a flight each, long after
        // Green. The first flight can bring two more for a few belts, wind
        // turbines and one parcel slot, and they start with the station.
        private int spareShafts=2;
        private bool enabled;
        private RemoteMineSite.Shaft opening;
        private const int SpareBelts=100;
        // Remote orders keep the pace of the worker's real drones.
        private int DroneTicks { get { return ConstructionRecovery.PartTicks(worker); } }

        // Each part costs one drone flight. A long order outlasts one core
        // charge, so the reactor gets the time to refill it in between.
        private bool FlyParts(int count,long now)
        {
            if(buildAt==0) unpaid=count;
            if(now<buildAt) return false;
            if(unpaid==0) return true;
            if(!ConstructionRecovery.SpendPart(worker)) { checkAt=now+60; return false; }
            unpaid--;
            progressAt=now;
            buildAt=checkAt=now+DroneTicks;
            return false;
        }
        private void ResetTrip()
        {
            view=null; reportedLanding=false;
            paid=going=false;
            fuelStops=null;
            buildAt=0; unpaid=0;
            spent=transit=0; refills=0;
        }
        private bool OpeningMines
        {
            get
            {
                // A standalone colony must keep its paid equipment for the next order.
                return owner.Scaling && owner.Campaign.Controller!=null && owner.Campaign.Controller.SupportsSpareMines &&
                    export && port!=null && !extraOre && !exportOnly && branch==null && collector==null &&
                    processed==0 && finishedSource==null && (item==1003 || item==1004) && away!=null &&
                    away.windStrength>0 && site.Mills.Count==0 && site.Assembly==null;
            }
        }
        private void AddSpareMines(Dictionary<int,int> bill)
        {
            if (!OpeningMines || spareShafts<=0 || site.Shafts.Count>0 || !game.history.ItemUnlocked(Wind)) return;
            // This speculative kit only funds wind. A shaft surveyed for geothermal
            // power needs a vent and pole first. Leave it to the paid site quote.
            if (NaturalPower.Lava(away) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant) &&
                game.history.ItemUnlocked(2201) && worker.package.GetItemCount(NaturalPower.GeothermalPlant)==0) return;
            long output=(long)(LDB.items.Select(Wind).prefabDesc.genEnergyPerTick*away.windStrength);
            if (output<=0) return;
            int turbines=(int)Math.Ceiling(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick/(double)output);
            if (turbines>4) return;
            foreach (var part in new Dictionary<int,int>{{Miner,spareShafts},{Wind,spareShafts*turbines},{2001,SpareBelts}})
            {
                int held;
                bill.TryGetValue(part.Key,out held);
                bill[part.Key]=held+part.Value;
            }
        }
        // The station already works. A site that does not fit ends the extra
        // work and never the paid export.
        private bool ExtendOpening()
        {
            if (!OpeningMines || spareShafts<=0 && opening==null) return false;
            var remote=away.factory;
            try
            {
                if (opening==null)
                {
                    spareShafts--;
                    if (!BerthReady(remote)) { spareShafts=0; return false; }
                    terrain.With(away,delegate {
                        opening=RemoteMineSite.Shaft.Survey(remote,RemoteOreStation.Lookup(remote,site.Station),item);
                    });
                    bool paidShaft=opening!=null && opening.Bill.All(e=>RemoteIndustry.Spendable(worker,e.Key)>=e.Value);
                    Debug.Log("DSP Layout Planner site search: opening shaft tick="+GameMain.gameTick+" ore="+item+
                        " planet="+away.id+" extra="+site.Shafts.Count+" feasible="+(opening!=null)+" paid="+paidShaft+
                        (opening==null ? "" : " bill="+string.Join(",",opening.Bill.Select(e=>e.Key+"x"+e.Value).ToArray())));
                    if (!paidShaft) { opening=null; spareShafts=0; return false; }
                }
                bool done=false;
                if (!ConstructionRecovery.SpendPart(worker)) { checkAt=GameMain.gameTick+60; return true; }
                terrain.With(away,delegate { done=opening.Build(worker); });
                progressAt=GameMain.gameTick;
                checkAt=progressAt+DroneTicks;
                Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 추가 채굴기 설치 중";
                if (done)
                {
                    site.Shafts.Add(opening);
                    opening=null;
                    FactoryStock.Changed(remote);
                    FactoryStock.Changed(home.factory);
                }
                return true;
            }
            catch (ProductionSiteUnavailable error)
            {
                Debug.Log("DSP Layout Planner site search: opening shaft stopped tick="+GameMain.gameTick+" reason="+error.Message);
                opening=null;
                spareShafts=0;
                return false;
            }
        }
        private bool ExtensionReady(PlanetFactory f)
        {
            return owner.ScalingSupply && owner.LocalRoutes.CanExtend && BerthReady(f);
        }
        private bool BerthReady(PlanetFactory f)
        {
            if (!site.Matches(f,true) ||
                !site.Matches(f,false) || site.Mills.Count!=0 || site.Assembly!=null) return false;
            var station=RemoteOreStation.Lookup(f,site.Station);
            return station!=null && owner.FindStation(item,station)==site &&
                station.storage.Skip(1).All(z=>z.itemId==0) && station.idleShipCount+station.workShipCount==0 &&
                station.idleDroneCount+station.workDroneCount==0 &&
                RemoteOreStation.Connected(f,item,site.Miner,site.Station);
        }
        internal static RemoteProject ResumeBranch(int ore,SurfaceOutlet[] stock,RemoteIndustry.Claim selected)
        {
            return new RemoteProject(ore,1,1,stock,Vector3.zero,0,false,0,selected) { extraOre=true };
        }
        internal static RemoteProject NewBranch(int product,SurfaceOutlet[] stock)
        {
            int key=RemoteSmelter.SiteKey(product);
            int id=RemoteIndustry.Current.ReserveBranch(key);
            var claim=new RemoteIndustry.Claim();
            var project=RemoteSmelter.Ore(product)>0 ? Processing(null,product,stock,false,0,claim) :
                ResumeBranch(product,stock,claim);
            project.branchId=id; project.branchKey=key;
            return project;
        }
        private bool exportOnly;
        private long buildAt;
        private int unpaid;
        private bool installed;
        private StationSupply freight;
        private AutoBuilder preparation;
        private IAutomaticConstruction equipmentSupply;
        private bool surveyed, paid, awaiting, disposed, going, export, quotedPort, ready;
        private long scanEnd, checkAt, progressAt, terrainWait=-1;
        internal int WaitingTerrain
        {
            get
            {
                if (terrainWait<0 || GameMain.gameTick-terrainWait<5400) return 0;
                if (away!=null) return (collector!=null ? RemoteGas.Available(away) : RemoteTerrain.Available(away)) ? 0 : item;
                var types=OreExpedition.TypesFor(item);
                return home.star.planets.Any(p=>p!=home && p.id!=avoidPlanet && !checkedWorlds.Contains(p.id) &&
                    OreExpedition.TerrainPending(p,types)) ? item : 0;
            }
        }
        private bool WaitForTerrain()
        {
            if (terrainWait<0)
            {
                terrainWait=GameMain.gameTick;
                if(away!=null) ImportLog("terrain wait planet="+away.id);
            }
            Status=(away==null ? "원격 광맥 확인" : away.displayName)+" · 행성 로딩 중, 장비를 보관하고 대기합니다.";
            if(collector!=null && away!=null && GameMain.gameTick-terrainWait>=5400)
            {
                RemoteGas.Park(away);
                Complete=true;
            }
            checkAt=GameMain.gameTick+30;
            return false;
        }
        private void ResumeTerrain()
        {
            if(terrainWait<0) return;
            long delay=GameMain.gameTick-terrainWait;
            if(progressAt>0) progressAt+=delay;
            if(firstOreAt>0) firstOreAt+=delay;
            if(surveyAt>0) surveyAt+=delay;
            terrainWait=-1;
            ImportLog("terrain ready planet="+away.id+" wait="+delay);
        }
        private string failure;
        private bool lifeline;
        internal bool Departed { get { return going; } }
        internal int Pickup { get { return collected; } }
        internal int LoadTarget { get { return batch; } }
        internal static RemoteProject FetchTitanium(RemoteIndustry owner,PlanetFactory home,int n)
        {
            RemoteIndustry.Claim best=null;
            int most=0;
            foreach(var c in owner.SitesFor(1004))
            {
                var world=GameMain.data.galaxy.PlanetById(c.Planet);
                if(world==null || world.star!=home.planet.star || world.factory==null || world==home.planet ||
                    !c.Matches(world.factory,false) || !c.Matches(world.factory,true)) continue;
                var h=c.Port(world.factory,c.Gid);
                if(h==null || h.storage==null || h.storage.Length==0 || h.storage[0].itemId!=1004 ||
                    owner.FindStation(1004,h)!=c || !RemoteIndustry.Supplying(world.factory,c,1004)) continue;
                int count=RemoteOreStation.Unreserved(h.storage[0]);
                if(count>most) { best=c; most=count; }
            }
            if(most>=80) n=Math.Min(n,most);
            return new RemoteProject(1004,n,n,FactoryStock.In(home),Vector3.zero,0,true,0,best ?? owner.LiveFirst(1004));
        }
        private int collected, refills;
        private double transit, spent, energy, previous;
        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal SurfaceOutlet DirectOutlet { get { return freight==null ? null : freight.DirectOutlet; } }

        internal RemoteProject(int ore, int count, long demand, SurfaceOutlet[] known, Vector3 feed, long quantity, bool courier=false)
            : this(ore,count,demand,known,feed,quantity,courier,0) { }

        internal RemoteProject(StationComponent source,int product,int count,SurfaceOutlet[] known)
        {
            finishedSource=source;
            item=product;
            away=game.galaxy.PlanetById(source.planetId);
            sources=known ?? new SurfaceOutlet[0];
            requested=count;
            batch=Math.Min(count,CompanionOre.ShipmentLimit(item));
            surveyed=courierOnly=true;
            Status=away.displayName+" · 개척 공장 "+LayoutPlanner.ItemName(item)+" 직접 수거 준비";
        }

        internal RemoteProject(StationBranch module,Dictionary<int,int> reserved,Func<bool> valid,SurfaceOutlet[] known)
        {
            branch=module;
            reservedKit=reserved;
            canAttach=valid;
            sources=known??new SurfaceOutlet[0];
            away=module.Factory.planet;
            item=module.Model;
            Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 물류 경로 조사";
        }

        private Dictionary<int,int> BranchBill()
        {
            var parts=new Dictionary<int,int>(reservedKit);
            foreach(var b in branch.Parts)
            {
                int n; parts.TryGetValue(b.item.ID,out n);
                parts[b.item.ID]=n+1;
            }
            return parts;
        }

        internal RemoteProject(RemoteGas project,SurfaceOutlet[] known)
        {
            collector=project;
            sources=known ?? new SurfaceOutlet[0];
            item=project.Item;
            away=project.World;
            surveyed=true;
            Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 궤도 채집기와 수송선 준비";
        }

        private RemoteProject(int ore,int count,long demand,SurfaceOutlet[] known,Vector3 feed,long quantity,bool courier,int product, RemoteIndustry.Claim selected=null)
        {
            if(owner==null || home==null || worker.factory!=home.factory || count<1) throw new LocalSupplyNeeded(ore);
            if(product>0)
            {
                if(!RemoteSmelter.Dedicated(product) || RemoteSmelter.Ore(product)!=ore || courier ||
                    !StationSupply.HasOwnedHub(home) || !RemoteIndustry.CanCommission(home)) throw new LocalSupplyNeeded(ore);
                dedicated=product;
            }
            else if(!CompanionOre.Supported(ore) || !OreExpedition.CanImport(home.factory,ore)) throw new LocalSupplyNeeded(ore);
            item=ore;
            requested=count;
            // Travel costs the same for any load. Until ships take over, one
            // full flight replaces two or three half empty ones.
            batch=(int)Math.Min(courier || product==0 && !StationSupply.HasOwnedHub(home) ?
                CompanionOre.CourierLimit(ore) : CompanionOre.ShipmentLimit(ore),Math.Max(count,demand));
            int key=dedicated>0 ? dedicated : ore;
            site=selected ?? owner.LiveFirst(key);
            lifeline=courier && selected!=null && ore==1004;
            if(courier && !lifeline && site.Miner==0 && owner.SharedSource(home,ore)!=null)
                throw new ProductionSiteUnavailable("Shared ore requires a receiving station");
            if (owner.Scaling && site.Miner>0)
            {
                away=game.galaxy.PlanetById(site.Planet);
                if(away==null || !site.Matches(away.factory,false))
                {
                    owner.ForgetMine(key,site,away==null ? null : away.factory);
                    site=owner.LiveFirst(key);
                    away=site.Miner>0 ? game.galaxy.PlanetById(site.Planet) : null;
                }
                if(away!=null && (away==home || away.star!=home.star))
                    throw new ProductionSiteUnavailable("Colony outside home system");
                if(away!=null && site.Station>0 && owner.FindStation(key,site.Port(away.factory,site.Gid))!=site)
                    owner.ForgetPort(key,site);
            }
            sources=known ?? new SurfaceOutlet[0];
            inlet=feed;
            beltQuantity=quantity;
            courierOnly=courier;
            Status=LayoutPlanner.ItemName(item)+" 원격 광산 준비";
        }

        internal static RemoteProject Processing(PlanetData planet,int product,SurfaceOutlet[] known,
            bool localUse=false,int exceptPlanet=0, RemoteIndustry.Claim selected=null)
        {
            int primary=RemoteAssembly.Primary(product);
            if(primary==0) primary=product;
            int line=RemoteSmelter.Dedicated(primary) ? primary : 0;
            var project=new RemoteProject(RemoteSmelter.Ore(primary),1,10000,known,Vector3.zero,0,false,line,selected)
                {processed=planet==null ? 0 : product,smeltAfterStation=primary,
                    exportOnly=localUse,avoidPlanet=exceptPlanet};
            // Finishing a paid miner-only branch must stay on that miner's world.
            if (planet!=null || !project.owner.Scaling) project.away=planet;
            return project;
        }

        // A required ore order can lose its vessel workshop after the mine is live.
        // Keep the original paid mine and the demand, and make one physical pickup.
        internal int ReturnByCourier()
        {
            if(!disposed && !Complete && freight!=null) return freight.ReturnByCourier();
            if(disposed || Complete || courierOnly || !export || !quotedPort || mine==null || port==null ||
                mill!=null || dedicated!=0 || smeltAfterStation!=0 || freight!=null || away==null ||
                !CompanionOre.Supported(item) || !site.Matches(away.factory,false) || mine.Entity!=site.Miner ||
                RemoteProcurement.CargoRoom(worker,item,2)<=0) return 0;
            if(equipmentSupply!=null) { equipmentSupply.Dispose(); equipmentSupply=null; }
            if(preparation!=null) { preparation.Dispose(); preparation=null; }
            port=null;
            courierOnly=true;
            export=quotedPort=ready=false;
            ResetTrip();
            failure=null;
            Status=away.displayName+" · 수송선 준비 지연 · 기존 광산에서 "+LayoutPlanner.ItemName(item)+" 직접 수거";
            return item;
        }

        private bool CanExport()
        {
            return !courierOnly && RemoteIndustry.CanCommission(home);
        }

        internal static int RequiredStudy(GameHistoryData h,Mecha mecha,PlanetData destination)
        {
            var tech=OreExpedition.NeededResearch(h,mecha).FirstOrDefault();
            if (tech!=null) return tech.ID;
            foreach (int id in destination==null ? new[]{Miner,Wind,2201,2205,Thruster} :
                destination.windStrength<=0 ? new[]{Miner,2201,2205,Thruster} : new[]{Miner,Wind,Thruster})
            {
                if (h.ItemUnlocked(id)) continue;
                var r=LDB.items.Select(id).maincraft;
                return r==null || r.preTech==null ? -1 : r.preTech.ID;
            }
            return mecha.thrusterLevel<2 || h.universeObserveLevel<2 ? -1 : 0;
        }

        private bool PrepareResearch()
        {
            var h=game.history;
            var tech=OreExpedition.NeededResearch(h,worker.mecha).FirstOrDefault();
            foreach (int id in away!=null && away.windStrength<=0 ? new[]{Miner,2201,2205,Thruster} : new[]{Miner,Wind,Thruster})
            {
                if (tech!=null || h.ItemUnlocked(id)) continue;
                var recipe=LDB.items.Select(id).maincraft;
                if (recipe==null || recipe.preTech==null || h.TechUnlocked(recipe.preTech.ID)) throw new LocalSupplyNeeded(item);
                tech=recipe.preTech;
            }
            if (tech==null) return worker.mecha.thrusterLevel>=2 && h.universeObserveLevel>=2;
            // AutoBuilder expands the full prerequisite chain, including partially
            // researched steps the companion just paused to start this expedition.
            preparation=new AutoBuilder(tech,FactoryStock.In(home.factory)) { MiningResearch=true };
            Status="원격 채굴 선행 연구 · "+tech.name;
            return false;
        }

        private bool ComplementaryVein(PlanetData planet)
        {
            if (!export || (item!=1003 && item!=1004) || owner==null || !owner.Scaling) return false;
            var other=OreExpedition.TypesFor(item==1003 ? 1004 : 1003);
            lock(planet.veinGroupsLock)
                return planet.runtimeVeinGroups!=null && planet.runtimeVeinGroups.Any(g=>g.amount>0 && other.Contains(g.type));
        }

        private long BranchReserve(PlanetData planet)
        {
            if (!extraOre || planet.runtimeVeinGroups==null) return 0;
            var types=OreExpedition.TypesFor(item);
            lock(planet.veinGroupsLock)
                return planet.runtimeVeinGroups.Where(g=>types.Contains(g.type)).Sum(g=>(long)g.amount);
        }

        private bool SelectWorld()
        {
            var planets=home.star.planets;
            if (scanEnd==0)
            {
                scanEnd=GameMain.gameTick+5400;
                foreach (var p in planets)
                    if (p!=home && p.type!=EPlanetType.Gas && !p.scanning && !p.scanned && p.runtimeVeinGroups==null)
                        p.RunScanThread();
            }
            if (planets.Any(p=>p.scanning) && GameMain.gameTick<scanEnd)
            {
                Status="같은 항성계의 광맥 조사 중";
                return false;
            }
            var types=OreExpedition.TypesFor(item);
            foreach(var p in planets.Where(p=>p!=home && p.id!=avoidPlanet && !checkedWorlds.Contains(p.id) && RemoteTerrain.Available(p) &&
                (p.windStrength>0 || p.luminosity>0) && p.runtimeVeinGroups!=null).OrderByDescending(p=>p.id==site.Planet)
                .ThenByDescending(p=>OreBalance.Preferred(item,p.id))
                .ThenByDescending(p=>p.windStrength>=0.6f).ThenByDescending(p=>p.windStrength>0)
                .ThenByDescending(BranchReserve).ThenByDescending(ComplementaryVein).ThenBy(p=>(p.uPosition-home.uPosition).magnitude))
            {
                lock(p.veinGroupsLock)
                    if (!p.runtimeVeinGroups.Any(group=>types.Contains(group.type) && group.amount>0)) continue;
                away=p;
                terrainWait=-1;
                return true;
            }
            if (planets.Any(p=>p!=home && p.id!=avoidPlanet && !checkedWorlds.Contains(p.id) &&
                OreExpedition.TerrainPending(p,types))) return WaitForTerrain();
            if (Phase!=null && Phase.Local(home.factory)) throw new OreSourceUnavailable(item);
            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item)+" 광맥과 발전 부지를 다시 탐색합니다.");
        }

        // Two exporters share one home receiver. Price the silicon tower
        // before the first mine's only output is committed to its station.
        internal static int InitialTowers(int exporter,bool campaign,bool firstTitanium,bool siliconOrder)
        {
            return checked(exporter+1+(campaign && exporter==1 && firstTitanium && siliconOrder ? 1 : 0));
        }

        // A whole r111 order can fill a starter backpack with iron,
        // magnets and gears before any motors can be forged. Limit the
        // next request to a subassembly. These are cumulative bag targets.
        internal static int CollectorLot(int item,int held,int required)
        {
            int step=item==1205 ? 10 : item==1406 ? 5 : 0;
            return step==0 || held<0 || held>=required ? 0 : held+Math.Min(required-held,step);
        }

        internal static int ThrusterAlloy(int held,int target,int alloy,int room)
        {
            if (held<0 || held>=target || target>20 || alloy<0 || room<=0) return 0;
            int need=5*(target-held);
            return alloy<need ? alloy+Math.Min(room,need-alloy) : 0;
        }

        // Yield only a finished subassembly. Every new order rechecks the
        // real contents of the bag, even if a different kit used a part.
        internal bool PaidCollectorStage { get; private set; }
        private bool stagingCollector;
        private bool PrepareKit()
        {
            var bill=extendOre ? shaft.Bill : branch!=null ? BranchBill() : finishedSource!=null ? new Dictionary<int,int>() :
                collector!=null ? collector.Bill(home) : processed>0 ? mill.Bill : mine.Bill;
            if (export && port!=null)
            {
                foreach(var part in port.Bill)
                {
                    int held; bill.TryGetValue(part.Key,out held);
                    bill[part.Key]=(owner.Scaling ? held : 0)+part.Value;
                }
                // Before the first supply belt takes over the miner's only
                // outlet, reserve a receiver and a ship to avoid a circular bill.
                if (!game.history.ItemUnlocked(StationSupply.StationItem)) throw new LocalSupplyNeeded(item);
                if (!StationSupply.HasOwnedHub(home))
                {
                    int units;
                    bill.TryGetValue(StationSupply.StationItem,out units);
                    if (!owner.Scaling || !owner.HasDock(home))
                        // Only a managed route budgets a future exporter on this flight.
                        bill[StationSupply.StationItem]=Phase==null ? checked(units+1) : owner.InitialTowerBill(home,item,units);
                    bill[StationSupply.ShipItem]=1;
                }
                AddSpareMines(bill);
            }
            bill[Thruster]=1;
            if (owner.Scaling && collector!=null && worker.package.GetItemCount(ItemProto.stationCollectorId)==0 &&
                game.history.RecipeUnlocked(111) && worker.mecha.forge.tasks.Count==0)
            {
                var recipe=LDB.recipes.Select(111);
                int missing=RemoteGas.MissingCells(worker,recipe);
                // Charge one verified bill before buying any part of the next
                // flight. Demand and free equatorial sites change while away.
                if (missing>0 && BatteryCharge.CanMake(2207))
                {
                    equipmentSupply=new BatteryCharge(2207,missing,FactoryStock.In(home.factory));
                    Status=equipmentSupply.Status;
                    return false;
                }
                if (missing==0 && owner.OreDock(home,1004))
                {
                    foreach(int part in new[]{1205,1406})
                    {
                        int slot=Array.IndexOf(recipe.Items,part);
                        if (slot<0) continue;
                        int present=worker.package.GetItemCount(part);
                        int lot=CollectorLot(part,present,recipe.ItemCounts[slot]);
                        if (lot==0) continue;
                        int product=part;
                        if (owner.GreenReceipt>0 && part==1406)
                        {
                            int alloy=ThrusterAlloy(worker.package.GetItemCount(part),lot,
                                worker.package.GetItemCount(1107),ReactorFuel.Room(worker.package,LDB.items.Select(1107)));
                            if (alloy>0) { product=1107; lot=alloy; }
                        }
                        stagingCollector=owner.GreenReceipt>0;
                        if (owner.ScalingSupply)
                            Debug.Log("DSP Layout Planner site search: collector lot tick="+GameMain.gameTick+
                                " item="+product+" target="+lot+" rings="+worker.package.GetItemCount(1205)+
                                " thrusters="+worker.package.GetItemCount(1406)+" cells="+worker.package.GetItemCount(2207));
                        preparation=new AutoBuilder(new Dictionary<int,int>{{product,lot}},
                            "궤도 채집기 부품 · "+LayoutPlanner.ItemName(product)+" "+lot,FactoryStock.In(home.factory))
                            { ExpeditionEquipment=true,Phase=owner.Campaign,CommissioningPower=true };
                        Status=preparation.Status;
                        return false;
                    }
                }
            }
            if(collector==null && owner.LocalRoutes.Blocks!=null && away!=null && away.factory!=null)
            {
                bool first=fuelStops==null;
                if(first) fuelStops=owner.LocalRoutes.Blocks.FuelStops(away);
                if(fuelStops.Count>0)
                {
                    int held;
                    bill.TryGetValue(1802,out held);
                    bill[1802]=held+fuelStops.Sum(stop=>stop.Rods);
                    FitFuel(bill,owner.LocalRoutes.Blocks.MineRods(),first);
                }
            }
            if (bill.All(e=>worker.package.GetItemCount(e.Key)>=e.Value)) return true;
            kit=bill;
            staging=this;
            // Use the ordinary export power and site survey for the first
            // ore pair. Only the later collector gets the campaign kit.
            preparation=new AutoBuilder(bill,branch!=null ? LayoutPlanner.ItemName(item)+" 및 물류 연결 자재 준비" : collector!=null ? "궤도 채집기와 수송선 준비" : processed>0 ? "개척 행성 생산 설비와 벨트 준비" :
                export && port!=null ? "원격 수출 기지와 수송선 준비" : "원격 광산과 발전기 준비",
                FactoryStock.In(home.factory)){ExpeditionEquipment=true,FuelTrip=fuelStops!=null && fuelStops.Count>0 ? this : null,
                    OpeningMotorKit=owner.Scaling && export && port!=null && item==1004 && !owner.HasDock(home) &&
                        bill.ContainsKey(StationSupply.ShipItem) && bill.ContainsKey(StationSupply.StationItem),
                    Phase=collector!=null && owner.Scaling ? owner.Campaign : null,
                    CommissioningPower=collector!=null && owner.Scaling && owner.OreDock(home,1004),
                BootstrapSolarPanels=away.windStrength<=0 && item==1003 && bill.ContainsKey(2205)};
            return false;
        }

        // A single worker advances both campaign and block trips. This pointer
        // is only for the live view. No project or clock is created by reading it.
        private static RemoteProject observed;
        private bool reportedLanding;
        internal static void ForgetView() { observed=null; }
        private TripView view;
        internal static TripView ForDisplay(Player actor)
        {
            var p=observed;
            if(p==null || actor==null || p.worker!=actor || p.disposed || p.Complete || !p.going ||
                p.paid || p.away==null || !(p.transit>0) || p.failure!=null) return null;
            if(p.view==null) p.view=new TripView(p);
            return p.view;
        }
        private int Purpose { get { return processed>0 ? processed : item; } }

        internal sealed class TripView
        {
            private readonly RemoteProject p;
            internal TripView(RemoteProject project) { p=project; }
            internal PlanetData TargetPlanet { get { return p.away; } }
            internal int Purpose { get { return p.Purpose; } }
            internal float Share { get { return p.transit>0 ? (float)Math.Min(1,p.spent/p.transit) : 0; } }
            // Travel pays both legs up front. The middle tenth represents the stop.
            internal int Stage { get { return Share<.45f ? 0 : Share<.55f ? 1 : 2; } }
            internal long RemainingTicks { get { return (long)Math.Ceiling(Math.Max(0,p.transit-p.spent)); } }
            internal float Elevation
            {
                get { return p.transit>0 ? (float)Math.Min(1,Math.Min(p.spent,p.transit-p.spent)/Math.Min(420,p.transit*.4)) : 0; }
            }
            internal bool Returned { get { return p.paid && p.spent>=p.transit && p.transit>0; } }
            internal bool ArrivalKnown { get { return p.reportedLanding || p.Complete || p.ready || p.freight!=null; } }
            internal bool Interrupted { get { return p.disposed || p.failure!=null || !p.going; } }
        }

        private bool Travel()
        {
            if(owner!=null && transit==0) owner.Balance.Solar(away);
            var mecha=worker.mecha;
            if (transit==0)
            {
                double speed=mecha.maxSailSpeed*0.75;
                if (speed<=0 || mecha.thrustPowerPerAcc<=0) throw new LocalSupplyNeeded(item);
                double distance=(home.uPosition-away.uPosition).magnitude+home.realRadius+away.realRadius;
                transit=Math.Ceiling(120*ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration));
                double leg=ExpeditionSimulation.SolidLegOverhead(mecha.thrustPowerPerAcc,mecha.walkPower,mecha.reactorPowerConsRatio);
                energy=2*leg+12*speed*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio;
                if (!(transit>0 && energy>0) || double.IsInfinity(energy+transit)) throw new LocalSupplyNeeded(item);
            }
            if (refills<3 && (spent==0 || GameMain.gameTick%300==0))
            {
                double stored=ReactorFuel.StoredEnergy(mecha), work=ReactorFuel.WorkTarget(mecha), left=energy*(1-spent/transit);
                if (FuelBudget.TripRefill(left,stored,work,spent==0,refills,previous) &&
                    ReactorFuel.Types().Any(p=>ReactorFuel.Routine(p.ID) && ReactorFuel.Room(mecha.reactorStorage,p)>0))
                {
                    previous=stored; refills++;
                    preparation=new AutoBuilder(new Dictionary<int,int>{{Thruster,1}},"원격 수송 연료 보급",FactoryStock.In(home.factory))
                        {ExpeditionEquipment=true,PlannedRoundTripTicks=(long)transit,FuelTrip=TripRods>0 ? this : null};
                    preparation.StartFuelStop(left+work/3);
                    return false;
                }
            }
            if(manifest!=null && !going) QuoteImport();
            if(orbit!=null && !going)
            {
                Left=GameMain.gameTick;
                ImportLog("gas leave planet="+away.id+" count="+orbit.Count+
                    " estimateMinutes="+((transit+orbit.Count*DroneTicks)/3600d).ToString("0.00"));
            }
            double step=Math.Min(1,transit-spent);
            if (step>0) spent+=step*mecha.UseEnergy(energy*step/transit);
            if (!going || GameMain.gameTick%60==0)
                Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 원격 수송 "+(int)(100*spent/transit)+"%";
            going=true;
            if(CompanionNews.Listening) observed=this;
            return spent>=transit;
        }

        private void AdvancePreparation()
        {
            if (equipmentSupply!=null)
            {
                equipmentSupply.Tick();
                Status=equipmentSupply.Status;
                var charge=equipmentSupply as BatteryCharge;
                if(charge!=null && charge.Parked) throw new ProductionSiteUnavailable(Status);
                if (equipmentSupply.Complete)
                {
                    equipmentSupply.Dispose(); equipmentSupply=null;
                    if (preparation!=null) preparation.ResumeAfterExpedition();
                }
                return;
            }
            if (preparation==null) return;
            try { preparation.Tick(); }
            catch (SupplyShortage missing)
            {
                if(collector!=null && BatteryCharge.CanMake(missing.Item))
                {
                    equipmentSupply=new BatteryCharge(missing.Item,missing.Needed,FactoryStock.In(home.factory));
                    return;
                }
                if (courierOnly || !CompanionOre.Supported(missing.Item)) throw;
                var known=FactoryStock.In(home.factory);
                // The first exporter owns the miner's only output port.
                // Buy the other terminal with delivered cargo, including
                // the surplus already landed on the first ship's return.
                if (owner.Exporter(home,missing.Item)!=null && StationSupply.HasOwnedHub(home))
                    equipmentSupply=new StationSupply(missing.Item,missing.Needed,known);
                else equipmentSupply=new RemoteProject(missing.Item,missing.Needed,
                    Math.Max(missing.Outstanding,KitOre(missing.Item))+YellowOre(missing.Item),known,Vector3.zero,0,true);
                return;
            }
            Status=preparation.Status;
            if (preparation.Complete)
            {
                if (staging==this) staging=null;
                preparation.Dispose(); preparation=null;
                PaidCollectorStage=stagingCollector;
                stagingCollector=false;
            }
        }

        // One courier flight buys the ore of the whole unfinished kit, not
        // only the part on the bench. Stock that is already made is deducted
        // once per item. Ore and ingots in warehouses feed running lines, so
        // only the worker's own bag counts for them.
        private long KitOre(int ore)
        {
            if (kit==null) return 0;
            var used=new Dictionary<int,double>();
            double total=0;
            foreach (var e in kit) total+=OreFor(e.Key,e.Value,ore,used,0);
            Debug.Log("DSP Layout Planner site search: kit ore tick="+GameMain.gameTick+" item="+ore+" total="+Math.Ceiling(total));
            return (long)Math.Ceiling(total);
        }

        // The kit's ore used to be emptied into the first dry Yellow inlet on
        // landing, which sent the worker straight back for the same load.
        // Refills may only take what the unfinished kit does not need.
        private static RemoteProject staging;
        private long reserveTick;
        private readonly Dictionary<int,int> reserved=new Dictionary<int,int>();
        internal static int KitReserve(Player player,int item)
        {
            var job=staging;
            if (job==null || job.disposed || job.Complete || job.kit==null || job.preparation==null || job.worker!=player ||
                RemoteIndustry.Current!=job.owner || !CompanionOre.Supported(item)) return 0;
            if (GameMain.gameTick>=job.reserveTick+60 || GameMain.gameTick<job.reserveTick)
            {
                job.reserved.Clear();
                job.reserveTick=GameMain.gameTick;
            }
            int amount;
            if (job.reserved.TryGetValue(item,out amount)) return amount;
            var used=new Dictionary<int,double>();
            double total=0;
            foreach (var e in job.kit) total+=job.OreFor(e.Key,e.Value,item,used,0,true);
            job.reserved[item]=amount=(int)Math.Min(int.MaxValue,Math.Ceiling(total));
            return amount;
        }

        // Yellow cubes still due before Purple use the same mine and flight.
        private long YellowOre(int ore)
        {
            if (ore!=1004 || game.history.TechUnlocked(1312)) return 0;
            long cubes=0;
            foreach (int id in new[]{1414,1605,1132,1133})
            {
                var tech=LDB.techs.Select(id);
                int slot=tech==null || tech.Items==null || game.history.TechUnlocked(id) ? -1 : Array.IndexOf(tech.Items,6003);
                if (slot>=0) cubes+=(DysonForecast.HashesRemaining(tech,game.history.TechState(id))*tech.ItemPoints[slot]+3599)/3600;
            }
            return MatrixBuffers.TitaniumShortfall(worker,cubes-MallStock.CollectableCount(home.factory,6003));
        }

        private double OreFor(int id,double count,int ore,Dictionary<int,double> used,int depth,bool gross=false)
        {
            var proto=LDB.items.Select(id);
            if (proto==null || count<=0 || depth>12) return 0;
            if (gross && id==ore) return count;
            double taken;
            used.TryGetValue(id,out taken);
            bool raw=id==ore || proto.maincraft!=null && Array.IndexOf(proto.maincraft.Items,ore)>=0;
            double held=worker.package.GetItemCount(id)+(raw ? 0 : MallStock.CollectableCount(home.factory,id));
            double use=Math.Min(count,Math.Max(0,held-taken));
            used[id]=taken+use;
            count-=use;
            if (count<=0) return 0;
            if (id==ore) return count;
            var recipe=proto.maincraft;
            int slot=recipe==null ? -1 : Array.IndexOf(recipe.Results,id);
            if (slot<0) return 0;
            double runs=Math.Ceiling(count/recipe.ResultCounts[slot]),sum=0;
            for (int i=0;i<recipe.Items.Length;i++)
                sum+=OreFor(recipe.Items[i],runs*recipe.ItemCounts[i],ore,used,depth+1,gross);
            return sum;
        }

        internal int OreItem { get { return item; } }
        internal string TripStep
        {
            get
            {
                var child=equipmentSupply as RemoteProject;
                if(child!=null) return "supply/"+child.TripStep;
                if(preparation!=null) return "prepare/"+preparation.TripStep;
                if(freight!=null) return "receiver/"+freight.Status;
                if(equipmentSupply!=null) return "parts/"+equipmentSupply.Status;
                if(going && !paid) return "flight/"+spent;
                return (paid ? "install" : surveyed ? "kit" : "survey")+"/"+orderIndex+"/"+collected+"/"+unpaid;
            }
        }
        internal bool WaitingForShip { get { return freight!=null || equipmentSupply is StationSupply; } }
        internal bool RealWait
        {
            get
            {
                var child=equipmentSupply as RemoteProject;
                return preparation!=null && preparation.TripBusy || child!=null && child.RealWait ||
                    freight!=null && freight.Travelling || buildAt>GameMain.gameTick;
            }
        }
        // Only a plain ore flight that has loaded nothing yet can be spared.
        internal bool Needless
        {
            get
            {
                return !disposed && !Complete && !ready && collected==0 && collector==null && orbit==null && manifest==null && branch==null &&
                    mill==null && processed==0 && finishedSource==null && !extendOre && freight==null && CompanionOre.Supported(item) &&
                    game.history.ItemUnlocked(2104) && PlayerStock.StartOre(home.factory,item);
            }
        }

        // The rock around a mine does not move. A search that found no room for
        // a tower need not be repeated before something is built or removed.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,SurfaceGround.SiteState>> boxedIn=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,SurfaceGround.SiteState>>();
        private bool SurveyExport(PlanetFactory f,int ore,int machine)
        {
            var closed=boxedIn.GetOrCreateValue(f);
            SurfaceGround.SiteState state;
            if(portSurvey==null)
            {
                if(closed.TryGetValue(machine,out state) && state.Matches(f)) { port=null; return true; }
                portSurvey=new RemoteOreStation.SurveyJob();
            }
            // One call is 32 steps. A whole search has millions. Use what this frame can spare.
            long allowed=SearchBudget.Ticks(4),began=System.Diagnostics.Stopwatch.GetTimestamp();
            bool finished;
            do finished=portSurvey.Advance(f,ore,machine);
            while(!finished && System.Diagnostics.Stopwatch.GetTimestamp()-began<allowed);
            if(!finished) return false;
            port=portSurvey.Result;
            if(port==null) closed[machine]=new SurfaceGround.SiteState(f);
            else closed.Remove(machine);
            return true;
        }

        private void Request()
        {
            awaiting=true;
            owner.Post(this);
        }

        private void RecheckTrip(bool stop)
        {
            if(stop)
            {
                failure="출장 준비를 잠시 미뤘어";
                if(awaiting) { owner.Cancel(this); awaiting=false; }
            }
            else if(awaiting && !owner.PendingRemote) owner.Post(this);
            checkAt=GameMain.gameTick;
        }

        public void Tick()
        {
            if (disposed || Complete || GameMain.isPaused) return;
            if(JobWatch.Sample!=null)
            {
                var sample=JobWatch.Sample;
                sample.Note(this,"RemoteProject",preparation!=null ? "kit" : freight!=null ? "receiver" :
                    paid ? "install" : surveyed ? "load" : "survey",item,orderIndex,RecheckTrip);
                sample.Add(BitConverter.DoubleToInt64Bits(spent)); sample.Add(unpaid); sample.Add(collected); sample.Add(progressAt);
                if(buildAt>GameMain.gameTick) sample.Moving();
            }
            if(awaiting) return;
            if(CompanionNews.Listening && going && !paid) observed=this;
            PaidCollectorStage=false;
            if (RemoteIndustry.Current!=owner || home!=AutomationActor.Planet || worker.factory!=home.factory || !worker.isAlive)
                throw new LocalSupplyNeeded(item);
            if (failure!=null) throw new ProductionSiteUnavailable(failure);
            if (freight!=null)
            {
                freight.Tick(); Status=freight.Status; Complete=freight.Complete;
                if (Complete && collector!=null && item==1120 && owner.Scaling && owner.OreDock(home,1004) &&
                    !secondGas && away.gasItems!=null && away.gasItems.Contains(1121) &&
                    owner.Standing(home,1120).Any() && !owner.Standing(home,1121).Any() &&
                    FactoryStock.Freight(home.factory).Supplier(1121)!=null &&
                    StationSupply.CanStartRecurring(home.factory,1121))
                {
                    secondGas=true;
                    freight.Dispose();
                    freight=null;
                    Complete=false;
                    freight=StationSupply.Connect(1121,collector.Quantity,FactoryStock.In(home.factory),150);
                }
                return;
            }
            if (equipmentSupply!=null || preparation!=null) { AdvancePreparation(); return; }
            if (GameMain.gameTick<checkAt) return;
            if (orbit!=null) { OrbitTick(); return; }
            if (manifest!=null) { ImportTick(); return; }
            if (!surveyed)
            {
                if (!PrepareResearch()) { checkAt=GameMain.gameTick+60; return; }
                if (away==null && !SelectWorld()) { checkAt=GameMain.gameTick+60; return; }
                if (away.windStrength<=0 && !PrepareResearch()) { checkAt=GameMain.gameTick+60; return; }
                Status=away.displayName+" · "+(branch!=null ? LayoutPlanner.ItemName(item)+" 물류 경로 조사" : mill!=null ? mill.Summary : processed>0 ? LayoutPlanner.ItemName(processed)+" 원격 공장 부지 조사" :
                    LayoutPlanner.ItemName(item)+" 채굴 부지 조사");
                Request();
                return;
            }
            if (portSurvey!=null) { Request(); return; }
            if (ready)
            {
                if(branch!=null) {Complete=true;return;}
                if (owner.Scaling && !exportOnly && (collector!=null || extraOre || processed!=0) &&
                    owner.Standing(home,processed>0 ? processed : item).Any())
                {
                    if (collector!=null && owner.ScalingSupply)
                        Debug.Log("DSP Layout Planner site search: collector receipt tick="+GameMain.gameTick+
                            " installed="+RemoteGas.Installed(home));
                    FactoryStock.Changed(home.factory);
                    Complete=true;
                    return;
                }
                if(collector!=null)
                {
                    freight=owner.Scaling && item==1120 && owner.OreDock(home,1004) ?
                        StationSupply.Connect(item,collector.Quantity,sources,360) :
                        StationSupply.Recurring(new MissingFactoryFeed(item,collector.Quantity),sources);
                    Status=freight.Status;
                    return;
                }
                if(smeltAfterStation>0 && processed==0)
                {
                    // No raw ore shipment for an overflow factory. Pay the
                    // second expedition separately after the port receives ore.
                    processed=smeltAfterStation;
                    surveyed=ready=export=quotedPort=enabled=false;
                    ResetTrip();
                    mine=null;
                    port=null;
                    Status=away.displayName+" · "+LayoutPlanner.ItemName(processed)+" 개척 공장 준비";
                    return;
                }
                if(processed>0 && !StationSupply.CanStartRecurring(home.factory,processed))
                {
                    // A solar supplier can have zero input rate after nightfall.
                    // Keep the order and let the colony scheduler attach its
                    // receiver once the source is productive again.
                    Status=LayoutPlanner.ItemName(processed)+" 개척 공장 설치 완료 · 공급 재개 시 수입 벨트 연결";
                    Complete=true;
                    return;
                }
                freight=processed>0 ? StationSupply.Recurring(new MissingFactoryFeed(processed,10000),sources) :
                    new StationSupply(item,requested,sources,inlet:inlet,beltQuantity:beltQuantity);
                Status=freight.Status;
                return;
            }
            if (!paid)
            {
                if (!going && !PrepareKit()) return;
                if (!Travel()) return;
                paid=true;
                progressAt=GameMain.gameTick;
            }
            Request();
        }

        internal void SaveCommission(BlockRecord r)
        {
            if(site==null || away==null || freight!=null || collector!=null || processed!=0 || branch!=null) return;
            var v=r.Add("commission",item,requested,away.id,site.Miner,going ? 1 : 0,paid ? 1 : 0,refills,
                spareShafts,enabled ? 1 : 0,ready ? 1 : 0,quotedPort ? 1 : 0,export ? 1 : 0,batch);
            v.T=new[]{beltQuantity,checkAt,progressAt,buildAt,unpaid};
            v.D=new[]{transit,spent,energy,previous};
            v.Point("inlet",inlet);
            if(lifeline) v.Add("pickup",collected,Complete ? 1 : 0);
            if(mine!=null) mine.SaveMine(v.Add("mine"));
            if(opening!=null) opening.SaveOpening(v.Add("opening"));
            if(fuelStops!=null)
                foreach(var stop in fuelStops.Where(o=>!o.Done))
                    v.Add("fuelStop",stop.Ore,stop.Site.Miner,stop.Rods);
        }
        private bool restorePort;
        internal static RemoteProject LoadCommission(BlockRecord v)
        {
            var world=GameMain.data.galaxy.PlanetById(v.I[2]);
            var pickup=v.Get("pickup");
            var site=RemoteIndustry.Current.Site(v.I[0]);
            if(pickup!=null && v.I[3]>0)
                site=RemoteIndustry.Current.SitesFor(1004).FirstOrDefault(c=>c.Planet==v.I[2] && c.Miner==v.I[3]);
            if(world==null || site==null || site.Miner!=v.I[3]) return null;
            var p=new RemoteProject(v.I[0],v.I[1],v.I[12],FactoryStock.In(AutomationActor.Planet.factory),
                v.Get("inlet").Point(),v.T[0],pickup!=null,0,pickup!=null ? site : null)
                {away=world,going=v.I[4]!=0,paid=v.I[5]!=0,refills=v.I[6],
                spareShafts=v.I[7],enabled=v.I[8]!=0,ready=v.I[9]!=0,restorePort=v.I[10]!=0,
                export=v.I[11]!=0,checkAt=v.T[1],progressAt=v.T[2],transit=v.D[0],spent=v.D[1],
                energy=v.D[2],previous=v.D[3],Phase=RemoteIndustry.Current.Campaign};
            if(pickup!=null && pickup.I.Length>=2)
            { p.collected=Math.Max(0,Math.Min(p.batch,pickup.I[0])); p.Complete=pickup.I[1]!=0; }
            if(v.T.Length>=5) { p.buildAt=v.T[3]; p.unpaid=(int)v.T[4]; }
            if(v.Get("mine")!=null) p.mine=RemoteMineSite.LoadMine(world.factory,v.Get("mine"));
            foreach(var stop in v.All("fuelStop"))
            {
                if(stop.I.Length<3 || stop.I[2]<=0 || stop.I[2]>600) continue;
                var c=RemoteIndustry.Current.SitesFor(ImportOrder.ClaimKey(stop.I[0])).FirstOrDefault(x=>
                    x.Planet==world.id && x.Miner==stop.I[1] && x.Fuel!=null);
                if(c==null) continue;
                if(p.fuelStops==null) p.fuelStops=new List<ImportOrder>();
                p.fuelStops.Add(new ImportOrder(world,c,stop.I[0]){Refill=true,Rods=stop.I[2]});
            }
            if(v.Get("opening")!=null) p.opening=RemoteMineSite.Shaft.LoadOpening(world.factory,
                RemoteOreStation.Lookup(world.factory,site.Station),v.Get("opening"));
            return p;
        }
        private void Survey()
        {
            var stats=game.statistics.production.factoryStatPool;
            if (away.factory==null && (game.factoryCount>=game.factories.Length || game.factoryCount>=stats.Length ||
                game.factories[game.factoryCount]!=null)) throw new ProductionSiteUnavailable("새 행성 공장을 등록할 공간이 없습니다.");
            if(!terrain.Prepare(away,false))
            {
                Status=away.displayName+" · 원격 지형 계산 중";
                checkAt=GameMain.gameTick+1;
                return;
            }
            var remote=terrain.OpenFactory(game,away);
            if (remote==null || remote.planet!=away || remote.gameData!=game || remote.index<0 ||
                remote.index>=game.factoryCount || game.factories[remote.index]!=remote || stats[remote.index]==null)
                throw new ProductionSiteUnavailable("원격 공장 통계 등록을 확인할 수 없습니다.");
            if (!MuzzleClearance.Ready(remote)) { checkAt=GameMain.gameTick+1; return; }
            if(site!=null && site.Miner>0 && site.Planet==away.id && !site.Matches(remote,false))
            {
                owner.ForgetMine(dedicated>0 ? dedicated : item,site,remote);
                throw new ProductionSiteUnavailable("Removed mine, surveying again");
            }
            if (extendOre)
            {
                site.SurveyedShaft=true;
                if (!ExtensionReady(remote)) throw new ProductionSiteUnavailable("Ore exporter unavailable");
                terrain.With(away,delegate {
                    shaft=RemoteMineSite.Shaft.Survey(remote,RemoteOreStation.Lookup(remote,site.Station),item);
                });
                Debug.Log("DSP Layout Planner site search: shaft quote tick="+GameMain.gameTick+
                    " ore="+item+" planet="+away.id+" extra="+site.Shafts.Count+" feasible="+(shaft!=null));
                surveyed=true;
                if (shaft==null) { Complete=true; terrain.Dispose(); }
                return;
            }
            if(branch!=null)
            {
                if(remote!=branch.Factory || !branch.SameHub() || !canAttach())
                    throw new ProductionSiteUnavailable("공유 물류 기지의 예약이 변경됐습니다.");
                terrain.With(away,delegate {surveyed=branch.Survey();});
                if(surveyed) Debug.Log("DSP Layout Planner site search: exchange remote"+branch.Diagnostic);
                if(surveyed && branch.Parts==null) throw new ProductionSiteUnavailable(away.displayName+" 물류 기지 부속 설비의 벨트 경로가 없습니다.");
                return;
            }
            if(processed>0)
            {
                terrain.With(away,delegate {
                    if(mill==null) mill=new RemoteSmelter(remote,site,processed);
                    surveyed=mill.Survey();
                });
                Status=away.displayName+" · "+mill.Summary;
                if(surveyed && !mill.Found)
                {
                    owner.NoRoomOnBranch(processed,remote,site);
                    throw new ProductionSiteUnavailable(Status+" · 가동 중인 광산 유지, 다른 부지 검토");
                }
                return;
            }
            if(lifeline && site.Miner==0 && mine==null)
            {
                bool finished=false;
                terrain.With(away,delegate { finished=SurveyIndependent(remote,item); });
                if(!finished) return;
                if(mine==null) { checkedWorlds.Add(away.id); away=null; return; }
            }
            terrain.With(away,delegate {
                if (mine==null && site.Matches(remote,false)) mine=RemoteMineSite.Existing(remote,item,site.Miner);
                if (mine==null && owner.Scaling && site.Miner>0)
                    throw new ProductionSiteUnavailable("Unavailable paid mine");
                if (mine==null) mine=RemoteMineSite.SurveyForOrder(remote,item,owner.Scaling);
            });
            if (mine==null)
            {
                checkedWorlds.Add(away.id); away=null;
                return;
            }
            surveyed=true;
            export=CanExport();
            if (mine.Bill.Count==0 && export) QuotePort();
        }

        private void QuotePort()
        {
            var remote=away.factory;
            bool pending=false;
            terrain.With(away,delegate {
                if(site.Matches(remote,true)) port=RemoteOreStation.Existing(remote,item,mine.Entity,site.Station);
                else pending=!SurveyExport(remote,item,mine.Entity);
            });
            if(pending)
            {
                Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 수출 기지 부지와 벨트 경로 조사 중";
                checkAt=GameMain.gameTick+1;
                return;
            }
            if(portSurvey!=null) { portSurvey.Dispose(); portSurvey=null; }
            quotedPort=true;
            if (port==null) export=false;
            if(restorePort && export) { restorePort=false; return; }
            if (export && port.Bill.Count!=0)
            {
                ResetTrip();
            }
        }

        private void RecordStation()
        {
            if (port.Entity<=0) return;
            var station=RemoteOreStation.Lookup(away.factory,port.Entity);
            if (station==null && (branchId>0 || owner.BranchNumber(site)>0)) return;
            if (owner.Scaling && site.Station!=0 && site.Station!=port.Entity)
                throw new ProductionSiteUnavailable("Colony station changed");
            if(station!=null && site.Station==0) MinimumMineCharge(away.factory,station);
            site.Station=port.Entity; site.PortAt=port.Position;
            if (station!=null) site.Gid=station.gid;
        }

        private void PlaceMine()
        {
            terrain.With(away,delegate {
                try
                {
                    var node=lifeline ? CheckMinePower(away.factory) : null;
                    mine.Build(worker);
                    if(node!=null) PaidNode(away.factory,node,0);
                }
                finally
                {
                    if (mine.Entity>0)
                    {
                        if (owner.Scaling && site.Miner>0 && (site.Planet!=away.id || site.Miner!=mine.Entity))
                            throw new ProductionSiteUnavailable("Colony mine changed");
                        if (site.Planet!=away.id || site.Miner!=mine.Entity)
                        {
                            site.Station=site.Gid=0; site.Mills.Clear(); site.Assembly=null; site.PortAt=Vector3.zero;
                        }
                        site.Planet=away.id; site.Miner=mine.Entity; site.MineAt=mine.Position;
                        if (branchId>0 && !attached && site.Matches(away.factory,false))
                        {
                            owner.AttachPaidBranch(branchKey,branchId,site);
                            attached=true;
                        }
                    }
                }
            });
            Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 채굴기와 발전기 설치 중";
            if (mine.Bill.Any(e=>worker.package.GetItemCount(e.Key)<e.Value)) ResetTrip();
        }

        private void Load()
        {
            var proto=LDB.items.Select(item);
            int total=ReactorFuel.Room(worker.package,proto);
            if (courierOnly && total>2*proto.StackSize) total-=2*proto.StackSize;
            // A large load may use the whole bag except four working slots.
            int room=batch>CompanionOre.ShipmentLimit(item) ? Math.Max(Math.Min(RemoteProcurement.CargoRoom(worker,item,2),total),
                total-(courierOnly ? 2 : 4)*proto.StackSize) : Math.Min(RemoteProcurement.CargoRoom(worker,item,2),total);
            if (room<=0 && collected==0) throw new ProductionSiteUnavailable("원격 화물을 받을 동료 가방 공간이 부족합니다.");
            int limit=Math.Min(room,batch-collected);
            int count;
            if(finishedSource!=null)
            {
                int slot;
                if(owner.FinishedStock(home,item,out slot,finishedSource)!=finishedSource)
                    throw new ProductionSiteUnavailable("개척 공장의 수출 설정이 변경됐습니다.");
                count=RemoteOreStation.TakeAvailable(finishedSource,worker,item,limit,slot);
            }
            else
            {
                count=lifeline && site.Station>0 ? RemoteOreStation.LoadUnreserved(away.factory,site,worker,item,limit) : 0;
                if(count==0) count=mine.Collect(worker,limit);
                if(count==0 && !lifeline && courierOnly && site.Station>0)
                    count=RemoteOreStation.LoadUnreserved(away.factory,site,worker,item,limit);
            }
            if (count>0) { collected+=count; progressAt=GameMain.gameTick; }
            Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+(finishedSource==null ? " 채굴기 입고 " : " 개척 공장 수거 ")+collected+"/"+batch;
            if (collected>=batch || room<=count || collected>0 &&
                GameMain.gameTick-progressAt>=(lifeline && collected<80 ? 36000 : 1800)) Complete=true;
            if(lifeline && Complete) PlanetaryFreight.BlockWorks.Log("lifeline trip loaded item=1004 n="+collected);
        }

        // Invoked only on the main thread. Bubble expected failures back to
        // the planner so the normal worksite recovery policy can retry.
        internal void Apply()
        {
            awaiting=false;
            if (disposed || Complete || RemoteIndustry.Current!=owner || worker.factory!=home.factory ||
                home!=AutomationActor.Planet || away==null || away.star!=home.star ||
                game.galaxy.PlanetById(away.id)!=away) { failure="원격 작업 행성의 상태가 변경됐습니다."; return; }
            if(CompanionConstruction.WaitAfterLoss(away.factory,GameMain.gameTick))
            {
                progressAt=GameMain.gameTick;
                checkAt=progressAt+300;
                Status="다른 행성에서 공격이 잦아들길 기다려";
                return;
            }
            if (collector!=null ? !RemoteGas.Available(away) : !RemoteTerrain.Available(away))
            {
                WaitForTerrain();
                return;
            }
            if(collector!=null && orbit==null && !RemoteGas.ClearOfPlayer(away,collector.Position))
            {
                RemoteGas.Park(away);
                Complete=true;
                return;
            }
            int before=!CompanionNews.Listening || away.factory==null ? 0 : away.factory.entityCount;
            try
            {
                ResumeTerrain();
                if (orbit!=null) { OrbitApply(); return; }
                if (manifest!=null) { ImportApply(); return; }
                if (!surveyed) { Survey(); return; }
                if (portSurvey!=null) { QuotePort(); return; }
                if (!paid || worker.package.GetItemCount(Thruster)<=0) { ResetTrip(); return; }
                if(fuelStops!=null && VisitFuelStop(fuelStops)) return;
                long now=GameMain.gameTick;
                checkAt=now+DroneTicks;
                if(branch!=null)
                {
                    Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 건설과 입출력 연결 중";
                    if(!canAttach()) throw new ProductionSiteUnavailable("수송 중 물류 연결 조건이 변경됐습니다.");
                    if(BranchBill().Any(e=>worker.package.GetItemCount(e.Key)<e.Value)) { ResetTrip(); return; }
                    if(!FlyParts(branch.Parts.Length,now)) return;
                    terrain.With(away,delegate {branch.Install(worker);});
                    FactoryStock.Changed(branch.Factory);
                    ready=true;
                    terrain.Dispose();
                    return;
                }
            if(collector!=null)
            {
                if(buildAt==0)
                {
                    collector.Open(game);
                    buildAt=now+ConstructionRecovery.SinglePartTicks();
                }
                Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 적도 궤도 채집기 설치 중";
                if(now<buildAt) return;
                ready=collector.Build(game,worker);
                if(ready) FactoryStock.Changed(home.factory);
                else ResetTrip();
                return;
            }
                long wait=site!=null && site.Station>0 ? 36000 : 5400;
                if (away.windStrength<=0) wait+=(long)Math.Ceiling(60*Math.Abs(away.rotationPeriod));
                if (now-progressAt>wait) throw new ProductionSiteUnavailable("원격 기지에서 전력과 광석 출력을 다시 확인합니다.");
                if(processed>0)
                {
                    if(!installed)
                    {
                        Status=away.displayName+" · "+LayoutPlanner.ItemName(processed)+" 생산과 수출 전용선 증설 중";
                        var bill=mill.Bill;
                        if(bill.Any(e=>worker.package.GetItemCount(e.Key)<e.Value)) { ResetTrip(); return; }
                        if(!FlyParts(bill.Values.Sum(),now)) return;
                        terrain.With(away,delegate {installed=mill.Build(worker);});
                        if(!installed && mill.Bill.Any(e=>worker.package.GetItemCount(e.Key)<e.Value)) ResetTrip();
                        if(installed) { terrain.Dispose(); progressAt=now; }
                        return;
                    }
                    var store=RemoteOreStation.Lookup(away.factory,site.Station);
                    int slot=RemoteAssembly.Primary(processed)>0 ? RemoteAssembly.Output : 1;
                    if(store==null || store.storage.Length<=slot || store.storage[slot].itemId!=processed)
                        throw new ProductionSiteUnavailable("원격 생산품 물류 설정이 바뀌었습니다.");
                    Status=away.displayName+" · "+LayoutPlanner.ItemName(processed)+" 첫 입고 확인 중";
                if(mill.Additional)
                {
                    // The receiver and its output belt are already serving the
                    // first mill. Require a cycle on this new machine itself.
                    if(mill.Produced())
                    {
                        FactoryStock.Changed(home.factory);
                        Complete=true;
                        Status=away.displayName+" · "+LayoutPlanner.ItemName(processed)+" 추가 제련소 생산 확인";
                    }
                    return;
                }
                    // Build the home receiving belt during the copper ship's
                    // round trip. Arrival is still assessed from actual cargo.
                    if(store.storage[slot].count>0 || slot==RemoteAssembly.Output)
                    {
                        FactoryStock.Changed(home.factory);
                        if(exportOnly) Complete=true;
                        else ready=true;
                    }
                    return;
                }
                if (finishedSource!=null) { Load(); return; }
                if (extendOre)
                {
                    if (!ExtensionReady(away.factory)) throw new ProductionSiteUnavailable("Ore export claim changed");
                    if (shaft.Bill.Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value)) { ResetTrip(); return; }
                    if (!ConstructionRecovery.SpendPart(worker)) { checkAt=now+60; return; }
                    terrain.With(away,delegate { ready=shaft.Build(worker); });
                    if (ready)
                    {
                        site.Shafts.Add(shaft);
                        if (!ExtensionReady(away.factory)) throw new ProductionSiteUnavailable("Ore connection changed");
                        site.SurveyedShaft=false;
                        FactoryStock.Changed(away.factory);
                        FactoryStock.Changed(home.factory);
                        terrain.Dispose();
                    }
                    return;
                }
                if (mine.Bill.Count>0)
                {
                    if (!ConstructionRecovery.SpendPart(worker)) { checkAt=now+60; return; }
                    PlaceMine();
                    return;
                }
                if (export && !quotedPort) { QuotePort(); return; }
                if (!export)
                {
                    if(dedicated>0 || extraOre || owner.Scaling && smeltAfterStation>0) throw new ProductionSiteUnavailable("개척 공장 전용 수출 기지 부지를 확인합니다.");
                    Load();
                    return;
                }
                if (port.Bill.Count>0)
                {
                    if (!ConstructionRecovery.SpendPart(worker)) { checkAt=now+60; return; }
                    terrain.With(away,delegate {
                        try { port.Build(worker); }
                        finally { RecordStation(); }
                    });
                    if (port.Bill.Any(e=>worker.package.GetItemCount(e.Key)<e.Value)) ResetTrip();
                    Status=away.displayName+" · 수출 기지와 광석 벨트 건설 중";
                    return;
                }
                Status=away.displayName+" · 수출 기지 첫 입고 확인 중";
                RecordStation();
                if (site.Station<=0) return;
                if (!enabled) terrain.With(away,delegate { enabled=port.Enable(worker); });
                if (!enabled || ExtendOpening()) return;
                ready=true;
                terrain.Dispose();
            }
            catch (ProductionSiteUnavailable e) { failure=e.Message; }
            finally
            {
                // Application can be delayed by terrain, fuel or a drone bill.
                if(CompanionNews.Listening && paid && !reportedLanding && away!=null && away.factory!=null &&
                    away.factory.entityCount>before)
                {
                    reportedLanding=true;
                    CompanionNews.Tell("fly.land",Purpose,0,away.id);
                }
            }
        }

        public void Dispose()
        {
            disposed=true;
            if (observed==this) observed=null;
            if (staging==this) staging=null;
            owner.Cancel(this);
            if(mineSearch!=null) mineSearch.Dispose();
            if(fuelSearch!=null) fuelSearch.Dispose();
            if(branch!=null) branch.Dispose();
            if(portSurvey!=null) portSurvey.Dispose();
            if (equipmentSupply!=null) equipmentSupply.Dispose();
            if (preparation!=null) preparation.Dispose();
            if (freight!=null) freight.Dispose();
            terrain.Dispose();
        }

        internal bool InTransit { get { return awaiting || (freight!=null ? freight.Travelling :
            going || paid || spent>0 || equipmentSupply is RemoteProject && ((RemoteProject)equipmentSupply).InTransit); } }

        private bool secondGas;
        internal bool CollectorOrder { get { return collector!=null; } }

        internal bool CanStudyAtHome
        {
            get {
                if(disposed || Complete || awaiting || owner==null || owner!=RemoteIndustry.Current ||
                    worker.sailing || worker.factory!=home.factory || AutomationActor.Planet!=home ||
                    InterplanetaryFlight.LandingPending(worker) || preparation!=null && (preparation.NeedsOwnStudy ||
                   owner.Scaling && (!preparation.CanPauseForDelivery || preparation.HasCommittedConstruction))) return false;
                if(freight!=null) return freight.CanStudyAtHome;
                if(going || paid || spent>0) return false;
                var sub=equipmentSupply as RemoteProject;
                if(sub!=null) return sub.CanStudyAtHome;
                var portJob=equipmentSupply as StationSupply;
                if(portJob!=null) return portJob.CanStudyAtHome;
                var charge=equipmentSupply as BatteryCharge;
                if(equipmentSupply!=null && (charge==null || !charge.CanStudyAtHome)) return false;
                if(!surveyed && (OreExpedition.NeededResearch(game.history,worker.mecha).Length!=0 ||
                    worker.mecha.thrusterLevel<2 || game.history.universeObserveLevel<2 ||
                    !(away==null ? new[]{Miner,Wind,2201,2205,Thruster} : away.windStrength<=0 ?
                       new[]{Miner,2201,2205,Thruster} : new[]{Miner,Wind,Thruster}).All(game.history.ItemUnlocked))) return false;
                return true;
            }
        }
    }
}

namespace DspLayoutPlanner
{
    // A block receiver already exists. A collector trip needs no new home
    // tower and must never take over a gas station built by somebody else.
    internal sealed class OrbitalOrder
    {
        internal readonly List<RemoteIndustry.Claim> Receipts=new List<RemoteIndustry.Claim>();
        internal PlanetData World;
        internal readonly List<Vector3> Sites=new List<Vector3>();
        internal int Count { get { return Sites.Count; } }
        internal double PerMinute;
        internal int Lost;
        internal bool Intact(PlanetData home)
        {
            if(home==null || home.star==null) return false;
            var seen=new HashSet<int>();
            foreach(var c in Receipts.ToArray())
            {
                var p=home.star.planets.FirstOrDefault(x=>x.id==c.Planet);
                if(p!=null && (p.factoryLoading || p.loading)) continue;
                if(p!=null && c.Collector(p.factory) && seen.Add(c.Gid)) continue;
                Receipts.Remove(c);
                Lost++;
                Debug.Log("Remote collector removed gid="+c.Gid);
            }
            return true;
        }
        internal bool Survey(PlanetData home,int count)
        {
            if(count<=0 || !Intact(home)) return false;
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            if(proto==null || !proto.BuildInGas || !proto.prefabDesc.isCollectStation) return false;
            var d=proto.prefabDesc;
            foreach(var p in home.star.planets.Where(RemoteGas.Available)
                .OrderBy(p=>(home.uPosition-p.uPosition).magnitude))
            {
                int j=p.gasItems==null ? -1 : Array.IndexOf(p.gasItems,1120);
                if(j<0 || p.gasSpeeds==null || p.gasSpeeds.Length<=j) continue;
                double rate=LogisticsSimulation.CollectorPerMinute(p.gasSpeeds[j],d.stationCollectSpeed,
                    p.gasTotalHeat,d.workEnergyPerTick,GameMain.history.miningSpeedScale);
                if(rate<=0) continue;
                Sites.Clear();
                // Same equatorial lattice and clearance as RemoteGas.Plan.
                // Its legacy Green requirement does not apply to block orders.
                for(int i=0;i<40 && Sites.Count<count;i++)
                {
                    float a=i*(2*Mathf.PI/40);
                    var pos=new Vector3(Mathf.Sin(a),0,Mathf.Cos(a))*(p.realRadius*1.025f+.2f);
                    if(RemoteGas.ClearOfPlayer(p,pos) && GasCollectorTrip.Clear(p,proto,pos) && Sites.All(v=>(v-pos).sqrMagnitude>=14297f))
                        Sites.Add(pos);
                }
                if(Sites.Count==0) continue;
                World=p;
                PerMinute=rate;
                return true;
            }
            return false;
        }
    }

    // A receipt belongs to one mine. Use only native ids and reciprocal
    // components, including after a planet has been unloaded and reopened.
    internal sealed class MineFuel
    {
        internal int Planet,Box,Plant,Arm,Delivered;
        internal Vector3 BoxAt,PlantAt,ArmAt;
        internal long Tick,Sent;
        internal bool Warned,Announced;
        internal BlockRecord Signature;
        internal void Announce(PlanetFactory f,StorageComponent store)
        {
            if(Announced || Delivered<=0) return;
            var g=f.powerSystem.genPool[f.entityPool[Plant].powerGenId];
            if(g.networkId<=0 || g.curFuelId!=1802 || g.fuelEnergy<=0) return;
            Announced=true;
            int left=Left(f,store);
            Debug.Log("DSP Layout Planner site search: imports tick="+GameMain.gameTick+" fuel running planet="+Planet+
                " plant="+Plant+" grid="+g.networkId+" left="+left);
            CompanionNews.Tell("mine.fuel",1802,left,Planet);
        }
        internal void Save(BlockRecord parent)
        {
            var r=parent.Add("mineFuel",Planet,Box,Plant,Arm,Delivered);
            r.T=new[]{Tick,Sent,Announced ? 1L : 0L};
            if(Signature!=null) r.Add("signed",Box,Plant,Arm).Bytes=Signature.Bytes;
            r.Point("box",BoxAt); r.Point("plant",PlantAt); r.Point("arm",ArmAt);
        }
        internal static MineFuel Read(BlockRecord r,PlanetFactory f)
        {
            if(r==null) return null;
            try
            {
                if(r.I.Length<5 || r.T.Length<2 || r.I[4]<0) return null;
                var fuel=new MineFuel{Planet=r.I[0],Box=r.I[1],Plant=r.I[2],Arm=r.I[3],Delivered=r.I[4],
                    Tick=r.T[0],Sent=r.T[1],Announced=r.T.Length>2 && r.T[2]!=0,Signature=r.Get("signed"),
                    BoxAt=r.Get("box").Point(),PlantAt=r.Get("plant").Point(),
                    ArmAt=r.Get("arm").Point()};
                return fuel.Store(f)!=null ? fuel : null;
            }
            catch(Exception) { return null; }
        }
        private static bool At(PlanetFactory f,int id,int item,Vector3 pos)
        {
            if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length) return false;
            var e=f.entityPool[id];
            return e.id==id && e.protoId==item && (e.pos-pos).sqrMagnitude<.01f;
        }
        internal StorageComponent Store(PlanetFactory f)
        {
            if(f==null || f.planet.id!=Planet || Signature!=null && (!Signature.I.SequenceEqual(new[]{Box,Plant,Arm}) ||
                !FactoryStock.ValidProof(f,Signature)) || !At(f,Box,2101,BoxAt) || !At(f,Plant,2211,PlantAt) ||
                !At(f,Arm,2011,ArmAt) || f.factoryStorage==null || f.factorySystem==null || f.powerSystem==null) return null;
            int box=f.entityPool[Box].storageId,arm=f.entityPool[Arm].inserterId,gen=f.entityPool[Plant].powerGenId;
            if(box<=0 || box>=f.factoryStorage.storageCursor || arm<=0 || arm>=f.factorySystem.inserterCursor ||
                gen<=0 || gen>=f.powerSystem.genCursor) return null;
            var s=f.factoryStorage.storagePool[box];
            var a=f.factorySystem.inserterPool[arm];
            var g=f.powerSystem.genPool[gen];
            if(s==null || s.id!=box || s.entityId!=Box || s.bans!=0 || s.grids==null ||
                s.grids.Any(v=>v.filter!=0 && v.filter!=1802 || v.count>0 && v.itemId!=1802) ||
                a.id!=arm || a.entityId!=Arm || a.bidirectional || a.pickTarget!=Box || a.insertTarget!=Plant || a.filter!=1802 ||
                g.id!=gen || g.entityId!=Plant || g.fuelCount>0 && g.fuelId!=1802 ||
                g.fuelEnergy>0 && g.curFuelId!=1802) return null;
            return s;
        }
        internal int Left(PlanetFactory f,StorageComponent store)
        {
            return store.GetItemCount(1802)+f.powerSystem.genPool[f.entityPool[Plant].powerGenId].fuelCount;
        }
        internal static double Burn(long load)
        {
            var d=LDB.items.Select(2211).prefabDesc;
            return d.genEnergyPerTick<=0 ? 0 : ThermalFuelBudget.FullLoad(d.useFuelPerTick,LDB.items.Select(1802).HeatValue)*
                Math.Min(1,load/(double)d.genEnergyPerTick);
        }
        internal int Deliver(PlanetFactory f,Player worker,int count)
        {
            var store=Store(f);
            if(store==null || count<=0 || RemoteIndustry.Spendable(worker,1802)<count) return 0;
            int id=f.entityPool[Plant].powerGenId,paid=0;
            if(f.powerSystem.genPool[id].fuelCount==0)
            {
                int inc;
                paid=worker.package.TakeItem(1802,Math.Min(2,count),out inc);
                if(paid>0) f.powerSystem.genPool[id].SetNewFuel(1802,(short)paid,(short)inc);
            }
            paid+=MallStock.Transfer(worker.package,store,1802,count-paid);
            if(paid>0)
            {
                Tick=GameMain.gameTick;
                Delivered=(int)Math.Min(int.MaxValue,(long)Delivered+paid);
                Warned=false;
                FactoryStock.Changed(f);
                FactoryStock.Changed(worker.factory);
            }
            return paid;
        }
    }

    internal sealed class ImportOrder
    {
        internal readonly PlanetData World;
        internal RemoteIndustry.Claim Site;
        internal readonly int Ore;
        internal int Repair,Anchor,Rods;
        internal bool Refill,Backup,SharedGrid,FuelOnly;
        internal long Gap(PlanetFactory f,int entity,RemoteIndustry owner)
        {
            return GapWithout(f,entity,owner,Backup && Site.Fuel!=null ? Site.Fuel.Plant : 0);
        }
        internal static long PowerGap(PlanetFactory f,int entity,RemoteIndustry owner)
        {
            return GapWithout(f,entity,owner,0);
        }
        internal static long GapWithout(PlanetFactory f,int entity,RemoteIndustry owner,int omit)
        {
            var ps=f.powerSystem;
            int pc=f.entityPool[entity].powerConId;
            if(ps==null || pc<=0 || pc>=ps.consumerCursor || ps.consumerPool[pc].entityId!=entity) return 0;
            int id=ps.consumerPool[pc].networkId;
            var net=id>0 && id<ps.netCursor ? ps.netPool[id] : null;
            if(net==null || net.id!=id) return ps.consumerPool[pc].workEnergyPerTick;
            if(net.consumers==null || net.generators==null) return 0;
            // Export ships intentionally use whatever power is left after mining.
            long demand=0,supply=0;
            foreach(int i in net.consumers)
            {
                if(i<=0 || i>=ps.consumerCursor) continue;
                var c=ps.consumerPool[i];
                if(c.id!=i || c.networkId!=id || c.entityId<=0 || c.entityId>=f.entityCursor) continue;
                var e=f.entityPool[c.entityId];
                if(e.stationId>0 && owner.OwnedExport(f,c.entityId)) continue;
                demand+=e.minerId>0 ? c.workEnergyPerTick : Math.Max(c.idleEnergyPerTick,c.requiredEnergy);
            }
            foreach(int i in net.generators)
            {
                if(i<=0 || i>=ps.genCursor) continue;
                var g=ps.genPool[i];
                if(g.id!=i || g.networkId!=id || omit>0 && g.entityId==omit) continue;
                if(g.entityId>0 && g.entityId<f.entityCursor && f.entityPool[g.entityId].protoId==2211 &&
                    f.entityPool[g.entityId].powerGenId==i && (g.fuelId==1802 && g.fuelCount>0 || g.curFuelId==1802 && g.fuelEnergy>0))
                {
                    supply+=g.genEnergyPerTick;
                    continue;
                }
                supply+=g.photovoltaic ? (long)(g.genEnergyPerTick*(f.planet.luminosity*.45f)) :
                    g.wind || g.geothermal ? SurfacePower.FirmCapacity(f,i) : g.capacityCurrentTick;
            }
            return demand-supply;
        }
        internal bool Repairable(RemoteIndustry owner)
        {
            var f=World.factory;
            var dock=Site.Port(f,Site.Gid);
            return dock!=null && dock.storage!=null && dock.storage.Length>0 && Site.Matches(f,false) &&
                owner.FindStation(Key,dock)==Site && RemoteIndustry.PaidMiners(f,Site,dock,Ore).Contains(Anchor);
        }
        internal bool New,Branch,Opened,Done;
        internal int Ships;
        internal static int ClaimKey(int ore) { return ore==1001 ? 1101 : ore==1002 ? 1104 : ore; }
        internal int Key { get { return ClaimKey(Ore); } }
        internal static bool PoweredWorld(PlanetData world)
        {
            return world!=null && (world.windStrength>0 || world.luminosity>0 &&
                GameMain.history.ItemUnlocked(2205) && GameMain.history.ItemUnlocked(2201));
        }
        internal bool CanStart(RemoteIndustry owner)
        {
            if(Refill)
            {
                if(!RemoteTerrain.Available(World) || Site.Fuel==null || Site.Fuel.Store(World.factory)==null) return false;
                var port=Site.Port(World.factory,Site.Gid);
                return port!=null && Site.Matches(World.factory,false) && owner.FindStation(Key,port)==Site;
            }
            if(Repair>0) return PoweredWorld(World) && RemoteTerrain.Available(World) && Repairable(owner) &&
                Gap(World.factory,Anchor,owner)>0;
            if(!New) return Valid(World,Site,Ore);
            if(!RemoteTerrain.Available(World) || !PoweredWorld(World) || Site.Mills.Count>0 || Site.Assembly!=null)
                return false;
            if(Site.Miner==0)
            {
                var first=owner.LiveFirst(Key);
                if(first.Miner==0 && Branch) { Branch=false; Site=first; }
                return Site.Station==0 && (Branch ? owner.CanBranch(Key) : first==Site);
            }
            if(!owner.SitesFor(Key).Contains(Site) || !Site.Matches(World.factory,false)) return false;
            Branch=owner.BranchNumber(Site)>0;
            if(Site.Station==0) return true;
            var s=RemoteOreStation.Lookup(World.factory,Site.Station);
            return s!=null && s.storage!=null && s.storage.Length>0 && owner.FindStation(Key,s)==Site && s.idleShipCount+s.workShipCount==0 &&
                s.idleDroneCount+s.workDroneCount==0 && s.storage[0].itemId==Ore &&
                s.storage.Skip(1).All(z=>z.itemId==0);
        }
        internal ImportOrder(PlanetData world,RemoteIndustry.Claim site,int ore)
        {
            World=world; Site=site; Ore=ore;
        }
        internal static bool Valid(PlanetData world,RemoteIndustry.Claim c,int ore)
        {
            if(!PoweredWorld(world) || !RemoteTerrain.Available(world) ||
                !c.Matches(world.factory,true) || !c.Matches(world.factory,false) ||
                c.Mills.Count!=0 || c.Assembly!=null) return false;
            var s=RemoteOreStation.Lookup(world.factory,c.Station);
            return s!=null && RemoteIndustry.Current.FindStation(ClaimKey(ore),s)==c &&
                s.storage.Skip(1).All(z=>z.itemId==0) && s.idleShipCount+s.workShipCount==0 &&
                s.idleDroneCount+s.workDroneCount==0 && RemoteOreStation.Connected(world.factory,ore,c.Miner,c.Station);
        }
    }

    internal sealed partial class RemoteProject
    {
        private List<ImportOrder> manifest;
        private readonly OrbitalOrder orbit;
        internal RemoteProject(PlanetaryFreight.BlockWorks queue,OrbitalOrder load,StationComponent station)
            : this(new RemoteGas {World=load.World,Item=1120,Quantity=1000,Planned=load.Count},
                FactoryStock.In(AutomationActor.Planet.factory))
        {
            blocks=queue;
            receiver=station;
            orbit=load;
        }
        private void CheckOrbit()
        {
            if(!blocks.Safe() || !owner.Owns(home,receiver) || !game.history.TechUnlocked(1606) ||
                !orbit.Intact(home) ||
                RemoteIndustry.Spendable(worker,ItemProto.stationCollectorId)<orbit.Count-orderIndex ||
                RemoteIndustry.Spendable(worker,Thruster)<1)
                throw new ProductionSiteUnavailable("collector manifest changed");
        }
        private void OrbitTick()
        {
            if(!RemoteGas.Available(away)) { WaitForTerrain(); return; }
            ResumeTerrain();
            if(!going) CheckOrbit();
            if(!paid)
            {
                if(!Travel()) return;
                paid=true;
            }
            Request();
        }
        private void OrbitApply()
        {
            CheckOrbit();
            var stats=game.statistics.production.factoryStatPool;
            if(away.factory==null && (game.factoryCount>=game.factories.Length ||
                game.factoryCount>=stats.Length || game.factories[game.factoryCount]!=null))
                throw new ProductionSiteUnavailable("gas factory capacity");
            var f=game.GetOrCreateFactory(away);
            var pos=orbit.Sites[orderIndex];
            if(!RemoteGas.ClearOfPlayer(away,pos))
            {
                RemoteGas.Park(away);
                Complete=true;
                return;
            }
            if(!GasCollectorTrip.Clear(away,LDB.items.Select(ItemProto.stationCollectorId),pos))
            {
                orbit.Sites.RemoveAt(orderIndex);
                ImportLog("gas occupied planet="+away.id);
                if(orderIndex>=orbit.Count) Complete=true;
                return;
            }
            if(!RemoteGas.CanBuild(f,pos) || f.index>=stats.Length || stats[f.index]==null)
                throw new ProductionSiteUnavailable("gas equator changed");
            if(!PayDrone()) return;
            var proto=LDB.items.Select(ItemProto.stationCollectorId);
            var rot=Maths.SphericalRotation(pos,0);
            var ghost=new PrebuildData{protoId=(short)proto.ID,modelIndex=(short)proto.ModelIndex,
                pos=pos,pos2=pos,rot=rot,rot2=rot};
            ghost.InitParametersArray(0);
            int id=RemoteMineSite.Place(f,worker,ghost);
            if(id<=0) throw new ProductionSiteUnavailable("collector placement");
            int sid=f.entityPool[id].stationId;
            var s=sid>0 && sid<f.transport.stationCursor ? f.transport.stationPool[sid] : null;
            if(s==null || s.id!=sid || s.entityId!=id || !s.isCollector || s.gid<=0 ||
                !s.storage.Any(x=>x.itemId==1120 && x.remoteLogic==ELogisticStorage.Supply))
                throw new ProductionSiteUnavailable("collector registration");
            orbit.Receipts.Add(new RemoteIndustry.Claim {Planet=away.id,Station=id,Gid=s.gid,PortAt=pos});
            ImportLog("gas paid gid="+s.gid+" total="+orbit.Receipts.Count+" rating="+orbit.PerMinute.ToString("0.0"));
            FactoryStock.Changed(f);
            FactoryStock.Changed(home.factory);
            if(++orderIndex==orbit.Count) Complete=true;
        }
        private PlanetaryFreight.BlockWorks blocks;
        private StationComponent receiver;
        private int orderIndex,extraCount,beltCount;
        private ImportLane lanePlan;
        private Queue<BuildPreview> generators;
        private const int AddMiners=6, ExtraBelts=180;
        internal int InstalledCollectors { get { return orbit==null ? 0 : orderIndex; } }
        internal long Left { get; private set; }
        internal List<ImportOrder> Orders { get { return manifest; } }

        internal RemoteProject(PlanetaryFreight.BlockWorks queue,List<ImportOrder> orders,StationComponent hub)
        {
            blocks=queue;
            manifest=orders;
            receiver=hub;
            away=orders[0].World;
            item=orders[0].Ore;
            sources=FactoryStock.In(home.factory);
        }
        private static void ImportLog(string text)
        {
            Debug.Log("DSP Layout Planner site search: imports tick="+GameMain.gameTick+" "+text);
        }
        private int Generator { get { return away.windStrength>0 ? Wind : 2205; } }
        private int Turbines(long load)
        {
            var d=LDB.items.Select(Generator).prefabDesc;
            long output=(long)(d.genEnergyPerTick*(Generator==Wind ? away.windStrength : away.luminosity*.45f));
            if(output<=0 || !game.history.ItemUnlocked(Generator)) throw new ProductionSiteUnavailable("generator unavailable");
            return (int)Math.Ceiling(load/(double)output);
        }
        private long firstOreAt, surveyAt;
        internal int HomeTarget;
        private static void MinimumMineCharge(PlanetFactory f,StationComponent dock)
        {
            var power=f.powerSystem;
            int pc=dock.pcId;
            if(power==null || pc<=0 || pc>=power.consumerCursor || power.consumerPool[pc].id!=pc ||
                power.consumerPool[pc].entityId!=dock.entityId) return;
            long limit=ImportStationPower.MinimumCharge(LDB.items.Select(f.entityPool[dock.entityId].protoId).prefabDesc);
            power.consumerPool[pc].workEnergyPerTick=limit;
            dock.SetPCState(power.consumerPool);
            ImportLog("minimum charge gid="+dock.gid+" limit="+limit);
        }
        // Only a crewed export needs a charging field. Orders in one
        // manifest can have different fleets after a partial installation.
        private int ChargeWind
        {
            get
            {
                return orderIndex>=manifest.Count || manifest[orderIndex].Ships==0 ? 0 : ChargingFieldSize();
            }
        }
        private int ChargingFieldSize()
        {
            return (int)Math.Ceiling(Turbines(ImportStationPower.MinimumCharge(LDB.items.Select(2104).prefabDesc))/3d);
        }
        internal static long MineLoad(ImportOrder o)
        {
            int miners=1+o.Site.Shafts.Count+o.Site.Lanes.Count+(o.Repair==0 ? AddMiners : 0);
            return (long)miners*LDB.items.Select(Miner).prefabDesc.workEnergyPerTick;
        }
        internal static int MineField(ImportOrder o)
        {
            if(o.Repair>0) return o.Repair;
            bool wind=o.World.windStrength>0;
            long output=(long)(LDB.items.Select(wind ? Wind : 2205).prefabDesc.genEnergyPerTick*
                (wind ? o.World.windStrength : o.World.luminosity*.45f));
            return AddMiners*(int)Math.Ceiling(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick/(double)Math.Max(1,output));
        }
        // Only empty unfiltered slots are shared. Room also includes dedicated
        // grids and the unused ends of stacks, which cost no shared slots.
        internal int RoomWanted { get; private set; }
        private int fuelSlots;
        private int FuelRoom(Dictionary<int,int> bill,int otherRods)
        {
            var bag=worker.package;
            int free=StudyCargo.FreeSlots(bag),slots=free-4;
            foreach(var p in bill)
            {
                if(p.Key==1802) continue;
                int missing=p.Value-RemoteIndustry.Spendable(worker,p.Key);
                if(missing<=0) continue;
                var part=LDB.items.Select(p.Key);
                missing-=ReactorFuel.Room(bag,part)-free*part.StackSize;
                if(missing>0) slots-=1+(missing-1)/part.StackSize;
            }
            fuelSlots=free-slots;
            var rod=LDB.items.Select(1802);
            int room=Math.Max(0,ReactorFuel.Room(bag,rod)-free*rod.StackSize)+Math.Max(0,slots)*rod.StackSize;
            return Math.Max(0,RemoteIndustry.Spendable(worker,1802)-otherRods+
                Math.Min(room,StudyCargo.ParcelRoom(worker,rod)));
        }
        private static int MinimumFuel(ImportOrder o)
        {
            // Four stacks have always been enough for a first load.
            return Math.Min(120,Math.Max(60,(int)Math.Ceiling(600*MineFuel.Burn(MineLoad(o)))));
        }
        internal int TripRods
        {
            get
            {
                var orders=manifest ?? fuelStops;
                return orders==null ? 0 : orders.Where(o=>!o.Done && !o.SharedGrid).Sum(o=>o.Rods);
            }
        }
        internal bool RefitFuel(Dictionary<int,int> bill)
        {
            var queue=blocks ?? owner.LocalRoutes.Blocks;
            return FitFuel(bill,queue==null ? 0 : queue.MineRods(),false);
        }
        internal bool FitFuel(Dictionary<int,int> bill,int available,bool first=true)
        {
            var orders=manifest ?? fuelStops;
            int planned=orders.Sum(o=>o.Rods);
            RoomWanted=0;
            if(planned==0) return true;
            int other=bill[1802]-planned;
            int stack=LDB.items.Select(1802).StackSize;
            int room=FuelRoom(bill,other),stock=Math.Max(0,available-other);
            // The slots that would hold what the bag alone keeps out.
            int keep=(PlayerStock.Grown(home.factory) ? 3 : 2)*stack;
            int held=Math.Max(0,Math.Min(keep,RemoteIndustry.Spendable(worker,1802))-other);
            int slots=room>=Math.Min(planned,stock) ? 0 : fuelSlots+(Math.Max(0,Math.Min(planned,stock)-held)+stack-1)/stack;
            bool cut=false;
            int remaining=Math.Min(room,stock);
            // A change to field power changes the bill too. Reprice before
            // assigning the remaining cargo. Each pass drops one fusion kit.
            var plants=orders.Where(o=>!o.Refill && o.Rods>0).ToList();
            int minimum=plants.Sum(x=>MinimumFuel(x));
            while(plants.Count>0)
            {
                var o=plants.LastOrDefault(x=>x.Rods<MinimumFuel(x));
                if(o==null && minimum<=remaining) break;
                if(o==null) o=plants.Last();
                plants.Remove(o);
                minimum-=MinimumFuel(o);
                o.Rods=0;
                cut=true;
                ImportLog("keep field planet="+away.id+" units="+MineField(o));
                bill.Clear();
                foreach(var p in ManifestBill()) bill[p.Key]=p.Value;
                remaining=Math.Min(FuelRoom(bill,0),available);
            }
            if(cut) RoomWanted=Math.Min(16,slots);
            if(manifest!=null && (orders[0].Refill && Math.Min(remaining,orders[0].Rods)<stack ||
                (orders[0].FuelOnly || orders[0].Repair>0 && orders[0].Site.Crowded && !orders[0].Site.WindReturn) && orders[0].Rods==0))
            {
                RoomWanted=Math.Min(16,slots);
                ImportLog("fuel room slots="+StudyCargo.FreeSlots(worker.package)+" planned="+planned+" rods=0 stops=0 held="+held);
                return false;
            }
            foreach(var o in orders)
            {
                if(o.Rods==0) continue;
                if(!o.Refill) minimum-=MinimumFuel(o);
                int full=o.Rods;
                o.Rods=Math.Min(remaining-minimum,o.Rods);
                if(o.Refill && 4*o.Rods<full) RoomWanted=Math.Min(16,slots);
                if(o.Refill && o.Rods<stack) o.Rods=0;
                remaining-=o.Rods;
            }
            orders.RemoveAll(o=>o.Refill && o.Rods==0);
            int rods=orders.Sum(o=>o.Rods);
            if(rods!=planned)
            {
                if(rods+other==0) bill.Remove(1802);
                else bill[1802]=rods+other;
                if(preparation!=null) kit=bill;
                ImportLog("fuel room slots="+StudyCargo.FreeSlots(worker.package)+" planned="+planned+
                    " rods="+rods+" stops="+orders.Count(o=>o.Rods>0)+" held="+held);
            }
            if(first)
                foreach(var o in orders.Where(x=>x.Rods>0 && !(x.Refill && manifest!=null && x==orders[0])))
                    if(o.Refill) ImportLog("refuel along gid="+o.Site.Gid+" rods="+o.Rods);
                    else ImportLog("fuel kit planet="+away.id+" ore="+o.Ore+" field="+MineField(o)+
                        " rods="+o.Rods+" perMinute="+MineFuel.Burn(MineLoad(o)).ToString("0.00"));
            return true;
        }
        internal Dictionary<int,int> ManifestBill()
        {
            var parts=MineBill();
            int kits=manifest.Count(o=>o.Rods>0 && !o.Refill);
            if(kits>0)
            {
                parts[2211]=parts[2101]=parts[2011]=kits;
                parts[2201]+=kits;
                if(NaturalPower.Lava(away) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant))
                {
                    int vents;
                    parts.TryGetValue(NaturalPower.GeothermalPlant,out vents);
                    parts[NaturalPower.GeothermalPlant]=vents+manifest.Count(o=>o.Rods>0 && !o.Refill && !o.New);
                }
                parts[Generator]-=manifest.Where(o=>o.Rods>0 && !o.Refill).Sum(o=>MineField(o));
                if(parts[Generator]==0) parts.Remove(Generator);
            }
            int rods=manifest.Sum(o=>o.Rods);
            if(rods>0) parts[1802]=rods;
            return parts;
        }
        private Dictionary<int,int> MineBill()
        {
            if(manifest[0].Refill) return new Dictionary<int,int>{{Thruster,1}};
            if(manifest[0].Repair>0)
                return new Dictionary<int,int>{{Thruster,1},{2201,1},{Generator,manifest[0].Repair}};
            int n=manifest.Count(o=>!o.Refill);
            int homeShips=HomeTarget==0 ? 0 : Math.Max(0,HomeTarget-receiver.idleShipCount-receiver.workShipCount);
            int turbines=AddMiners*Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick)*n;
            foreach(var order in manifest) if(order.Ships>0) turbines+=ChargingFieldSize();
            var parts=new Dictionary<int,int>{{Thruster,1},{2201,(1+AddMiners)*n},
                {5002,manifest.Sum(o=>o.Ships)+homeShips},{2001,ExtraBelts*n},{Miner,AddMiners*n},{Generator,turbines}};
            int fresh=manifest.Count(o=>o.New);
            if(fresh>0)
            {
                int towers=manifest.Count(o=>o.New && o.Site.Station==0);
                if(towers>0) parts[2104]=towers;
                parts[Miner]+=manifest.Count(o=>o.New && o.Site.Miner==0);
                parts[2001]+=fresh*64;
                parts[2201]+=fresh;
                parts[Generator]+=fresh*Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
                if(NaturalPower.Lava(away) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant))
                    parts[NaturalPower.GeothermalPlant]=fresh;
            }
            return parts;
        }
        // Quote the round trip before consuming the first tick of sail energy.
        // Use the full build allowance, including primary lanes on new sites.
        private void QuoteImport()
        {
            if(manifest[0].Repair>0) manifest[0].Site.RepairSent=true;
            foreach(var o in manifest) if(!o.Refill) o.Site.WindReturn=false;
            int pieces=ManifestBill().Where(e=>e.Key!=Thruster && e.Key!=5002 && e.Key!=1802).Sum(e=>e.Value);
            double minutes=(transit+DroneTicks*pieces)/3600;
            double gain=manifest.Sum(o=>Math.Min(90*(AddMiners+(o.New ? 1 : 0)),
                60d*(o.Refill || o.Repair>0 ? 0 : o.Ships>0 ? o.Ships : receiver.idleShipCount+receiver.workShipCount)*game.history.logisticShipCarries/Math.Max(1,FreightNetwork.FlightSeconds(home,away,receiver,o.Ore,game.history))));
            ImportLog("leave planet="+away.id+" ores="+string.Join(",",manifest.Select(o=>o.Ore))+
                " estimateMinutes="+minutes.ToString("0.0")+" orePM="+(int)gain+" gainPerMinute="+(int)(gain/minutes));
            Left=GameMain.gameTick;
        }
        internal void SaveOrbit(BlockRecord r)
        {
            r.I=new[]{orderIndex,going ? 1 : 0,paid ? 1 : 0,refills,Complete ? 1 : 0};
            r.T=new[]{Left,checkAt,progressAt,buildAt,unpaid};
            r.D=new[]{transit,spent,energy,previous};
        }
        internal static RemoteProject LoadOrbit(PlanetaryFreight.BlockWorks b,OrbitalOrder load,StationComponent port,BlockRecord r)
        {
            if(port==null || load.World==null || !load.Intact(AutomationActor.Planet))
                throw new System.IO.InvalidDataException("collector receipts");
            return new RemoteProject(b,load,port) { orderIndex=r.I[0],going=r.I[1]!=0,paid=r.I[2]!=0,
                refills=r.I[3],Complete=r.I[4]!=0,Left=r.T[0],checkAt=r.T[1],progressAt=r.T[2],
                buildAt=r.T[3],unpaid=(int)r.T[4],transit=r.D[0],spent=r.D[1],energy=r.D[2],previous=r.D[3] };
        }
        internal void SaveImport(BlockRecord r)
        {
            r.I=new[]{orderIndex,extraCount,beltCount,going ? 1 : 0,paid ? 1 : 0,refills,Complete ? 1 : 0,HomeTarget};
            r.T=new[]{Left,checkAt,progressAt,firstOreAt,surveyAt,buildAt,unpaid};
            r.D=new[]{transit,spent,energy,previous};
            foreach(var o in manifest)
                r.Add("order",o.World.id,o.Ore,o.Site.Miner,o.New ? 1 : 0,o.Branch ? 1 : 0,
                    o.Opened ? 1 : 0,o.Done ? 1 : 0,o.Ships,o.Repair,o.Anchor,o.Rods,
                    o.Refill ? 1 : 0,o.Backup ? 1 : 0,o.SharedGrid ? 1 : 0,o.FuelOnly ? 1 : 0);
            if(lanePlan!=null) lanePlan.SaveLane(r.Add("lane"));
            if(mine!=null) mine.SaveMine(r.Add("mine"));
            if(generators!=null)
            {
                var g=r.Add("wind");
                if(generators.Count>0)
                    g.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(away.factory,generators.ToArray(),
                        generators.Peek().lpos,"wind")});
            }
        }
        internal static RemoteProject LoadImport(PlanetaryFreight.BlockWorks b,StationComponent h,BlockRecord r)
        {
            var owner=RemoteIndustry.Current;
            var jobs=new List<ImportOrder>();
            foreach(var v in r.All("order"))
            {
                var p=GameMain.data.galaxy.PlanetById(v.I[0]);
                if(p==null) throw new System.IO.InvalidDataException("missing mine planet");
                var c=v.I[2]==0 ? (v.I[4]!=0 ? new RemoteIndustry.Claim() : owner.Site(ImportOrder.ClaimKey(v.I[1]))) :
                    owner.SitesFor(ImportOrder.ClaimKey(v.I[1])).FirstOrDefault(x=>x.Miner==v.I[2] && x.Planet==p.id);
                    if(c==null) throw new System.IO.InvalidDataException("missing mine claim");
                jobs.Add(new ImportOrder(p,c,v.I[1]) {New=v.I[3]!=0,Branch=v.I[4]!=0,Opened=v.I[5]!=0,Done=v.I[6]!=0,Ships=v.I.Length>7 ? v.I[7] : 10,
                    Repair=v.I.Length>9 ? v.I[8] : 0,Anchor=v.I.Length>9 ? v.I[9] : 0,
                    Rods=v.I.Length>=14 && v.I[10]>=0 && v.I[10]<=600 ? v.I[10] : 0,
                    Refill=v.I.Length>=14 && v.I[11]!=0,Backup=v.I.Length>=14 && v.I[12]!=0,
                    SharedGrid=v.I.Length>=14 && v.I[13]!=0,FuelOnly=v.I.Length>=15 && v.I[14]!=0});
            }
            var trip=new RemoteProject(b,jobs,h) {HomeTarget=r.I.Length>7 ? r.I[7] : 0,orderIndex=r.I[0],extraCount=r.I[1],beltCount=r.I[2],
                going=r.I[3]!=0,paid=r.I[4]!=0,refills=r.I[5],Complete=r.I[6]!=0,
                Left=r.T[0],checkAt=r.T[1],progressAt=r.T[2],firstOreAt=r.T[3],surveyAt=r.T[4],
                buildAt=r.T.Length>=7 ? r.T[5] : 0,unpaid=r.T.Length>=7 ? (int)r.T[6] : 0,
                transit=r.D[0],spent=r.D[1],energy=r.D[2],previous=r.D[3]};
            if(r.Get("lane")!=null)
            {
                var f=trip.away.factory;
                trip.lanePlan=ImportLane.LoadLane(f,RemoteOreStation.Lookup(f,jobs[trip.orderIndex].Site.Station),r.Get("lane"));
                if(trip.lanePlan==null) throw new System.IO.InvalidDataException("changed import lane");
            }
            if(r.Get("mine")!=null) trip.mine=RemoteMineSite.LoadMine(trip.away.factory,r.Get("mine"));
            var wind=r.Get("wind");
            if(wind!=null) trip.generators=new Queue<BuildPreview>(wind.Bytes.Length==0 ?
                new BuildPreview[0] : ConstructionLedger.Read(wind.Bytes).Single().Parts);
            return trip;
        }
        private void ImportTick()
        {
            if(!RemoteTerrain.Available(away)) { WaitForTerrain(); return; }
            ResumeTerrain();
            if(!blocks.Safe() || !owner.Owns(home,receiver) ||
                RequiredStudy(game.history,worker.mecha,away)!=0)
                throw new ProductionSiteUnavailable("import route unavailable");
            if(!paid)
            {
                // The home plants burn a few rods while the last ones are fetched.
                int load=manifest.Sum(o=>o.Rods);
                if(!going && (load>0 && blocks.MineRods()+Math.Max(30,load/4)<load ||
                    ManifestBill().Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value) ||
                    !manifest.All(o=>o.World==away && o.CanStart(owner))))
                    throw new ProductionSiteUnavailable("import kit or claim changed");
                if(!Travel()) return;
                paid=true; progressAt=GameMain.gameTick;
            }
            Request();
        }
        private void ImportApply()
        {
            if(!paid || !blocks.Safe() || !owner.Owns(home,receiver) || worker.package.GetItemCount(Thruster)<=0 ||
                firstOreAt==0 && surveyAt==0 && GameMain.gameTick-progressAt>5400)
                throw new ProductionSiteUnavailable("import work interrupted");
            if(!terrain.Prepare(away,false)) return;
            var stats=game.statistics.production.factoryStatPool;
            if(away.factory==null && (game.factoryCount>=game.factories.Length || game.factoryCount>=stats.Length ||
                game.factories[game.factoryCount]!=null)) throw new ProductionSiteUnavailable("remote factory capacity");
            var remote=terrain.OpenFactory(game,away);
            if(remote==null || remote.planet!=away || remote.gameData!=game || remote.index<0 ||
                remote.index>=game.factoryCount || game.factories[remote.index]!=remote || stats[remote.index]==null)
                throw new ProductionSiteUnavailable("remote factory unavailable");
            if(!MuzzleClearance.Ready(remote)) return;
            var order=manifest[orderIndex];
            if(VisitFuelStop(manifest)) return;
            if(order.Refill) { Complete=true; return; }
            if(order.New && !order.Opened)
            {
                terrain.With(away,delegate { OpenImport(order); });
                return;
            }
            if(order.Repair>0 ? !order.Repairable(owner) : !ImportOrder.Valid(away,order.Site,order.Ore))
                throw new ProductionSiteUnavailable("changed mine claim");
            var dock=RemoteOreStation.Lookup(away.factory,order.Site.Station);
            terrain.With(away,delegate { Improve(order,dock); });
        }

        // Miner ghosts carry their intended vein ids before minerCount changes.
        internal static HashSet<int> PlannedVeins(PlanetFactory f)
        {
            var ids=new HashSet<int>();
            if(f==null || f.prebuildPool==null || f.prebuildCount==0) return ids;
            for(int i=1;i<f.prebuildCursor && i<f.prebuildPool.Length;i++)
            {
                var g=f.prebuildPool[i];
                if(g.id!=i) continue;
                var proto=LDB.items.Select(g.protoId);
                if(proto==null || proto.prefabDesc==null || proto.prefabDesc.minerType!=EMinerType.Vein) continue;
                int start=proto.prefabDesc.isVeinCollector ? 2048 : 0;
                for(int j=start;g.parameters!=null && j<g.paramCount && j<g.parameters.Length;j++)
                    if(g.parameters[j]>0 && g.parameters[j]<f.veinCursor) ids.Add(g.parameters[j]);
            }
            return ids;
        }
        // Native power links use the larger connection radius on the planet surface.
        private static bool SeparatePower(PlanetFactory f,BuildPreview part)
        {
            return SeparatePower(f,part,0);
        }
        private static bool SeparatePower(PlanetFactory f,BuildPreview part,int own)
        {
            var ps=f.powerSystem;
            if(ps==null || ps.nodePool==null || ps.netPool==null) return false;
            if(!part.desc.isPowerNode && !part.desc.isPowerConsumer) return true;
            float radius=f.planet.realRadius+.2f;
            var at=part.lpos.normalized*radius;
            for(int i=1;i<ps.nodeCursor;i++)
            {
                var node=ps.nodePool[i];
                if(node.id!=i || node.entityId<=0 || node.entityId>=f.entityCursor ||
                    own>0 && node.networkId==own) continue;
                float reach=part.desc.isPowerNode ? Math.Max(node.connectDistance,part.desc.powerConnectDistance) : node.coverRadius;
                var pos=f.entityPool[node.entityId].pos;
                if((pos-at).sqrMagnitude>(reach+10)*(reach+10) ||
                    (pos.normalized*radius-at).sqrMagnitude>(reach+.5f)*(reach+.5f)) continue;
                if(FactoryStock.Foreign(f,node.entityId) || node.networkId>=ps.netCursor ||
                    node.networkId>0 && ps.netPool[node.networkId]==null ||
                    Nodes(f,node.networkId).Any(n=>FactoryStock.Foreign(f,n.entityId)))
                    return false;
            }
            return true;
        }
        // RemoteMineSite pays and builds one part per drone. Record only the
        // new node so the next pole can join it without admitting a foreign grid.
        private static void PaidNode(PlanetFactory f,BuildPreview p,int id)
        {
            if(!p.desc.isPowerNode) return;
            if(id==0)
            {
                var ps=f.powerSystem;
                for(int i=1;i<ps.nodeCursor;i++)
                {
                    var n=ps.nodePool[i];
                    if(n.id==i && n.entityId>0 && ConstructionRecovery.Matches(f,n.entityId,p))
                    { id=n.entityId; break; }
                }
            }
            if(id<=0 || !ConstructionRecovery.Matches(f,id,p)) throw new ProductionSiteUnavailable("mine node changed");
            var book=AutoBuilder.BlockPlan(f,new[]{p},p.lpos,"mine");
            book.Owners=new[]{id}; book.Issued=new[]{true};
            FactoryStock.RecordOwned(f,book);
        }
        private BuildPreview CheckMinePower(PlanetFactory f)
        {
            var quote=new BlockRecord();
            mine.SaveMine(quote);
            var remaining=ConstructionLedger.Read(quote.Bytes).Single().Parts;
            if(mine.Entity==0 && (PlannedVeins(f).Overlaps(mine.Veins) || mine.Veins.Any(i=>f.veinPool[i].minerCount!=0)) ||
                remaining.Any(p=>!SeparatePower(f,p,mine.Entity>0 ? MinerGrid(f,mine.Entity) : 0)))
                throw new ProductionSiteUnavailable("mine overlaps planned veins or shared power");
            return mine.Entity>0 && remaining.Length>1 ? remaining[1] : null;
        }
        private IEnumerator<int> mineSearch;
        private IEnumerable<int> IndependentSites(PlanetFactory f,int ore)
        {
            BlockRecord fallback=null;
            bool preferExit=lifeline && home!=null && PlayerStock.Grown(home.factory);
            var planned=PlannedVeins(f);
            var veins=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0).ToArray();
            var free=veins.Where(v=>v.productId==ore && v.minerCount==0 && !planned.Contains(v.id) &&
                !RemoteMineSite.Reserved(f,v.pos)).GroupBy(v=>v.groupIndex)
                .OrderByDescending(g=>g.Count()).ThenByDescending(g=>g.Sum(v=>(long)v.amount));
            var desc=LDB.items.Select(Miner).prefabDesc;
            foreach(var group in free)
            {
                var bank=group.ToArray();
                var origin=bank[0].pos;
                var grid=new BeltSurfaceGrid(away,origin);
                yield return 0;
                var sites=MiningPlacement.Survey(away,desc,veins,grid,grid.Cell(origin),origin,ore,1,1,
                    game.history.miningSpeedScale,game.history.miningCostRate,planned,origin,36f);
                foreach(var site in sites.OrderByDescending(s=>s.Veins.Length).ThenByDescending(s=>s.Reserve))
                {
                    yield return 0;
                    if(site.Veins.Any(i=>planned.Contains(i) || f.veinPool[i].minerCount!=0) ||
                        RemoteMineSite.Reserved(f,site.Position)) continue;
                    var part=NaturalPower.Part(Miner,site.Position);
                    part.lrot=part.lrot2=site.Rotation;
                    part.parameters=site.Veins; part.paramCount=site.Veins.Length;
                    if(!RemoteMineSite.Dry(f,part) || !ConstructionClearance.Fits(f,new[]{part}) || !SeparatePower(f,part)) continue;
                    var plan=new List<BuildPreview>{part};
                    bool powered=false;
                    foreach(bool done in RemoteMineSite.ExtendGridSteps(f,site.Position,plan,desc.workEnergyPerTick,
                        new List<Vector3>(),null,false))
                    {
                        if(done) { powered=true; break; }
                        yield return 0;
                    }
                    if(!powered || plan.Skip(1).Any(p=>!SeparatePower(f,p))) continue;
                    bool boxed=(!lifeline || preferExit) && !RemoteOreStation.HasExit(f,part,plan.Skip(1));
                    if(boxed && (!lifeline || fallback!=null)) continue;
                    // Hand an entirely unissued layout to the existing mine builder.
                    var quote=new BlockRecord {I=new[]{ore,0}};
                    quote.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,plan.ToArray(),site.Position,"mine")});
                    if(boxed) { fallback=quote; continue; }
                    if(fallback!=null) ImportLog("lifeline preferred exit planet="+away.id);
                    mine=RemoteMineSite.LoadMine(f,quote);
                    yield break;
                }
            }
            if(fallback!=null)
            {
                ImportLog("lifeline no exit fallback planet="+away.id);
                mine=RemoteMineSite.LoadMine(f,fallback);
            }
        }
        private bool SurveyIndependent(PlanetFactory f,int ore)
        {
            if(mineSearch==null) mineSearch=IndependentSites(f,ore).GetEnumerator();
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            long slice=SearchBudget.Ticks(1);
            for(int i=0;i<16 && System.Diagnostics.Stopwatch.GetTimestamp()-began<slice;i++)
            {
                if(mineSearch.MoveNext()) continue;
                mineSearch.Dispose(); mineSearch=null;
                return true;
            }
            return false;
        }

        // A new deposit gets a primary miner and its paid export before any
        // parallel lanes. Keep the original branch identity on interrupted work.
        private void OpenImport(ImportOrder order)
        {
            var f=away.factory;
            var c=order.Site;
            int ore=order.Ore;
            if(!owner.Scaling || !RemoteIndustry.CanCommission(home) || !owner.Owns(home,receiver))
                throw new ProductionSiteUnavailable("import authorization changed");
            if(mine==null)
            {
                if(!order.CanStart(owner)) throw new ProductionSiteUnavailable("claimed deposit");
                if(c.Miner==0 && blocks.IndependentMine)
                {
                    if(!SurveyIndependent(f,ore)) return;
                }
                else mine=c.Miner>0 ? RemoteMineSite.Existing(f,ore,c.Miner) : RemoteMineSite.SurveyForOrder(f,ore,true);
                if(mine==null) throw new ProductionSiteUnavailable("no free deposit");
                ImportLog("prospect ore="+ore+" veins="+mine.Veins.Length+" planet="+away.id);
            }
            if(mine.Entity>0 && (!c.Matches(f,false) || c.Miner!=mine.Entity))
                throw new ProductionSiteUnavailable("primary mine changed");
            if(mine.Bill.Count!=0)
            {
                if(mine.Bill.Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value))
                    throw new ProductionSiteUnavailable("mine kit changed");
                if(!PayDrone()) return;
                var node=blocks.IndependentMine ? CheckMinePower(f) : null;
                if(mine.Entity==0 && !order.CanStart(owner)) throw new ProductionSiteUnavailable("changed mine reservation");
                c=order.Site;
                int branch=mine.Entity==0 && order.Branch ? owner.ReserveBranch(order.Key) : 0;
                try
                {
                    mine.Build(worker);
                    if(node!=null) PaidNode(f,node,0);
                }
                finally
                {
                    if(mine.Entity>0 && c.Miner==0)
                    {
                        c.Miner=mine.Entity; c.MineAt=mine.Position; c.Planet=away.id;
                        if(branch!=0) owner.AttachPaidBranch(order.Key,branch,c);
                    }
                }
                return;
            }
            if(port==null)
            {
                if(c.Station>0) port=RemoteOreStation.Existing(f,ore,c.Miner,c.Station);
                else
                {
                    if(portSurvey==null) surveyAt=GameMain.gameTick;
                    if(GameMain.gameTick-surveyAt>18000) throw new ProductionSiteUnavailable("export survey timeout");
                    if(!SurveyExport(f,ore,c.Miner)) return;
                    if(portSurvey!=null) portSurvey.Dispose();
                    portSurvey=null;
                    surveyAt=0; progressAt=GameMain.gameTick;
                }
                if(port==null || port.Bill.Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value))
                    throw new ProductionSiteUnavailable("no export berth");
            }
            if(port.Bill.Count!=0)
            {
                if(!PayDrone()) return;
                try { port.Build(worker); }
                finally
                {
                    if(port.Entity>0 && c.Station==0)
                    {
                        var s=RemoteOreStation.Lookup(f,port.Entity);
                        if(s!=null)
                        {
                            c.Station=port.Entity; c.PortAt=port.Position; c.Gid=s.gid;
                            MinimumMineCharge(f,s);
                        }
                    }
                }
                return;
            }
            if(c.Station<=0 || owner.FindStation(order.Key,RemoteOreStation.Lookup(f,c.Station))!=c)
                throw new ProductionSiteUnavailable("unregistered export berth");
            if(firstOreAt==0) firstOreAt=GameMain.gameTick;
            if(GameMain.gameTick-firstOreAt>10800+(Generator==Wind ? 0 : (long)Math.Ceiling(60*Math.Abs(away.rotationPeriod)))) throw new ProductionSiteUnavailable("export first ore timeout");
            if(!port.Enable(worker)) { checkAt=GameMain.gameTick+15; return; }
            firstOreAt=0; progressAt=GameMain.gameTick;
            ImportLog("commissioned ore="+ore+" gid="+c.Gid);
            order.Opened=true;
            mine=null; port=null;
            FactoryStock.Changed(f);
        }
        private bool VisitFuelStop(List<ImportOrder> stops)
        {
            if(stops.Count==0 || !stops[stops.Count-1].Refill || stops[stops.Count-1].Done) return false;
            var stop=stops.FirstOrDefault(o=>o.Refill && !o.Done);
            if(stop==null) return false;
            if(stop.World==away && stop.CanStart(owner)) DeliverFuel(stop);
            else ImportLog("refuel skipped gid="+stop.Site.Gid);
            stop.Done=true;
            progressAt=GameMain.gameTick;
            return true;
        }
        private void DeliverFuel(ImportOrder order)
        {
            var fuel=order.Site.Fuel;
            var f=away.factory;
            int moved=fuel.Deliver(f,worker,order.Rods);
            var store=fuel.Store(f);
            if(store==null)
            {
                order.Site.ForgetFuel();
                ImportLog("fuel changed gid="+order.Site.Gid);
                return;
            }
            int left=fuel.Left(f,store);
            ImportLog((order.Refill ? "refuel" : "fuel")+ " gid="+order.Site.Gid+" box="+fuel.Box+
                " plant="+fuel.Plant+" arm="+fuel.Arm+" delivered="+moved+" left="+left);
            if(moved>0 && order.Refill) CompanionNews.Tell("mine.refuel",1802,left,away.id);
        }
        private bool PayDrone()
        {
            if(!FlyParts(1,GameMain.gameTick)) return false;
            buildAt=0;
            return true;
        }
        private static int MinerGrid(PlanetFactory f,int entity)
        {
            if(f==null || f.entityPool==null || entity<=0 || entity>=f.entityCursor ||
                entity>=f.entityPool.Length || f.powerSystem==null || f.powerSystem.consumerPool==null ||
                f.powerSystem.netPool==null) return 0;
            int pc=f.entityPool[entity].powerConId;
            var ps=f.powerSystem;
            if(pc<=0 || pc>=ps.consumerCursor || ps.consumerPool[pc].entityId!=entity) return 0;
            int grid=ps.consumerPool[pc].networkId;
            return grid>0 && grid<ps.netCursor && ps.netPool[grid]!=null && ps.netPool[grid].id==grid ? grid : 0;
        }
        private static IEnumerable<PowerNodeComponent> Nodes(PlanetFactory f,int grid)
        {
            var ps=f.powerSystem;
            if(grid<=0 || ps.netPool[grid].nodes==null) yield break;
            foreach(var entry in ps.netPool[grid].nodes)
            {
                if(entry==null || entry.id<=0 || entry.id>=ps.nodeCursor) continue;
                var n=ps.nodePool[entry.id];
                if(n.id==entry.id && n.networkId==grid && n.entityId>0 && n.entityId<f.entityCursor &&
                    f.entityPool[n.entityId].powerNodeId==entry.id) yield return n;
            }
        }
        // Prefer the existing coverage. A new pole has to reach both the live
        // network and the consumer. Never build an isolated lane on credit.
        private Queue<BuildPreview> GridExtension(PlanetFactory f,int grid,ImportLane lane)
        {
            var pole=LDB.items.Select(2201).prefabDesc;
            float cover=pole.powerCoverRadius-.2f;
            var center=lane.Position;
            var nodes=Nodes(f,grid).OrderBy(n=>(f.entityPool[n.entityId].pos-center).sqrMagnitude).Take(12).ToArray();
            if(nodes.Any(n=>(f.entityPool[n.entityId].pos-center).magnitude<n.coverRadius-.2f))
                return new Queue<BuildPreview>();
            var reserve=ConstructionClearance.PowerExtension(f,lane.Plan);
            for(int a=0;a<48;a++)
            {
                var at=away.aux.Snap(center+Maths.SphericalRotation(center,15*a).Forward()*cover*(a<24 ? .9f : .7f),true);
                if((center-at).magnitude>=cover || !nodes.Any(n=>(f.entityPool[n.entityId].pos-at).magnitude<
                    Math.Min(n.connectDistance,pole.powerConnectDistance)-.2f)) continue;
                var p=NaturalPower.Part(2201,at);
                if(RemoteMineSite.Dry(f,p) && reserve(p)) return new Queue<BuildPreview>(new[]{p});
            }
            return null;
        }
        private IEnumerator<BuildPreview[]> fuelSearch;
        private BuildPreview[] fuelPlan;
        private int fuelFrames;
        private IEnumerable<BuildPreview[]> FuelSites(PlanetFactory f,int grid)
        {
            var plant=LDB.items.Select(2211);
            var box=LDB.items.Select(2101);
            var arm=LDB.items.Select(2011);
            var pole=LDB.items.Select(2201).prefabDesc;
            // An existing vent may already serve the primary. Only pay
            // for a new one if it can take the entire remaining load.
            var order=manifest[orderIndex];
            if(grid>0 && NaturalPower.Lava(away) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant) &&
                RemoteIndustry.Spendable(worker,NaturalPower.GeothermalPlant)>
                manifest.Skip(orderIndex+1).Count(o=>o.New || o.Rods>0 && !o.Refill))
            {
                int anchor=order.Repair>0 ? order.Anchor : order.Site.Miner;
                long due=order.Gap(f,anchor,owner)+(order.Repair>0 ? 0 :
                    AddMiners*(long)LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
                foreach(var n in Nodes(f,grid).Take(4).ToArray())
                {
                    yield return null;
                    var at=f.entityPool[n.entityId].pos;
                    foreach(var p in NaturalPower.Vents(away,at))
                    {
                        if((p.lpos-at).magnitude>=n.connectDistance-.2f ||
                            NaturalPower.Geothermal(away,p.lpos,p.lrot)<due || !RemoteMineSite.Dry(f,p) ||
                            !ConstructionClearance.Fits(f,new[]{p})) continue;
                        yield return new[]{p};
                        yield break;
                    }
                }
            }
            var sockets=plant.prefabDesc.slotPoses;
            var outputs=box.prefabDesc.slotPoses;
            if(sockets==null || outputs==null) yield break;
            foreach(var node in Nodes(f,grid).Take(12).ToArray())
            {
                var origin=f.entityPool[node.entityId].pos;
                float reach=Math.Min(node.connectDistance,pole.powerConnectDistance)-.2f;
                for(int k=-1;k<16;k++)
                {
                    yield return null;
                    var center=k<0 ? origin : away.aux.Snap(origin+Maths.SphericalRotation(origin,k*22.5f).Forward()*(reach*.78f),true);
                    float cover=(k<0 ? node.coverRadius : pole.powerCoverRadius)-.2f;
                    float connect=Math.Min(k<0 ? node.connectDistance : pole.powerConnectDistance,plant.prefabDesc.powerConnectDistance);
                    if(cover<2 || connect<3 || (center-origin).magnitude>reach) continue;
                    var extension=k<0 ? null : NaturalPower.Part(2201,center);
                    if(extension!=null && (!RemoteMineSite.Dry(f,extension) ||
                        !ConstructionClearance.Fits(f,new[]{extension}))) continue;
                    for(int a=0;a<12;a++)
                    {
                        yield return null;
                        var at=away.aux.Snap(center+Maths.SphericalRotation(center,30*a).Forward()*Math.Min(connect*.8f,cover*.88f),true);
                        var core=NaturalPower.Part(2211,at);
                        if((at-center).magnitude>connect-.2f || !RemoteMineSite.Dry(f,core) ||
                            !ConstructionClearance.Fits(f,new[]{core})) continue;
                        for(int i=0;i<sockets.Length;i++)
                        {
                            if((at+core.lrot*sockets[i].position-center).magnitude>cover) continue;
                            for(int j=0;j<outputs.Length;j++)
                            foreach(float gap in ResearchPort.FacilityGaps(away,at,core.lrot*sockets[i].forward))
                            {
                                ResearchPort link;
                                if(!ResearchPort.TryConnect(away,at,core.lrot,sockets[i],outputs[j],gap,out link) ||
                                    (link.Start-center).magnitude>cover) continue;
                                yield return null;
                                var chest=CompactWorkshop.Part(box,link.Storage,link.Facing);
                                var sorter=CompactWorkshop.Link(arm,core,chest,link,i,j,true,1802);
                                var plan=extension==null ? new[]{core,chest,sorter} : new[]{extension,core,chest,sorter};
                                if(!UnloadedConstruction.StackAllowed(f,chest,1) || SorterPlacement.MayBeBuried(f,sorter) ||
                                    !RemoteMineSite.Dry(f,chest) || !RemoteMineSite.Dry(f,sorter) ||
                                    !ConstructionClearance.Fits(f,plan)) continue;
                                try { ConstructionClearance.RequireUnpaid(f,plan); }
                                catch(ProductionSiteUnavailable) { continue; }
                                yield return plan;
                                yield break;
                            }
                        }
                    }
                }
            }
        }
        private bool InstallFuel(PlanetFactory f,ImportOrder order,int grid)
        {
            if(fuelPlan==null)
            {
                if(fuelSearch==null) fuelSearch=FuelSites(f,grid).GetEnumerator();
                long end=System.Diagnostics.Stopwatch.GetTimestamp()+SearchBudget.Ticks(4);
                bool more;
                do
                {
                    more=fuelSearch.MoveNext();
                    if(more) fuelPlan=fuelSearch.Current;
                } while(more && fuelPlan==null && System.Diagnostics.Stopwatch.GetTimestamp()<end);
                if(fuelPlan==null && more && ++fuelFrames<14) return false;
                fuelSearch.Dispose(); fuelSearch=null; fuelFrames=0;
                if(fuelPlan==null)
                {
                    FallBack(order);
                    return true;
                }
            }
            if(!FlyParts(fuelPlan.Length,GameMain.gameTick)) return false;
            buildAt=0;
            var plan=fuelPlan;
            fuelPlan=null;
            var c=order.Site;
            if(plan.Any(p=>blocks.IndependentMine && !SeparatePower(f,p,MinerGrid(f,c.Miner)) ||
                RemoteIndustry.Spendable(worker,p.item.ID)<1 || !RemoteMineSite.Dry(f,p) ||
                !RemoteTerrain.CanPlace(away,p.lpos,p.item.ID) || p.desc.isInserter &&
                !RemoteTerrain.CanPlace(away,p.lpos2,p.item.ID)) || RemoteIndustry.Spendable(worker,1802)<order.Rods ||
                !ConstructionClearance.Fits(f,plan))
            {
                FallBack(order);
                return true;
            }
            ConstructionClearance.RequireUnpaid(f,plan);
            // Once payment starts, interrupted work must not buy another plant.
            c.WindOnly=true;
            foreach(var p in plan)
            {
                if(p.desc.isInserter) p.objId=RemoteSmelter.PlaceFuelArm(f,worker,p);
                else p.objId=RemoteMineSite.Place(f,worker,UnloadedConstruction.Request(f,p));
                if(p.objId<=0) throw new ProductionSiteUnavailable("mine fuel placement");
                if(blocks.IndependentMine) PaidNode(f,p,p.objId);
            }
            if(plan.Length==1)
            {
                order.SharedGrid=true;
                c.Crowded=c.WindOnly=false;
                ImportLog("geothermal paid gid="+c.Gid+" plant="+plan[0].objId);
                return true;
            }
            var arm=plan.Last();
            var fuel=new MineFuel{Planet=away.id,Box=arm.input.objId,Plant=arm.output.objId,Arm=arm.objId,
                BoxAt=arm.input.lpos,PlantAt=arm.output.lpos,ArmAt=f.entityPool[arm.objId].pos};
            int anchor=order.Repair>0 ? order.Anchor : c.Miner;
            grid=MinerGrid(f,anchor);
            if(grid<=0 || fuel.Store(f)==null || f.powerSystem.genPool[f.entityPool[fuel.Plant].powerGenId].networkId!=grid ||
                MinerGrid(f,fuel.Arm)!=grid || !RemoteIndustry.PaidMiners(f,c,c.Port(f,c.Gid),order.Ore).Contains(anchor))
                throw new ProductionSiteUnavailable("mine fuel links");
            fuel.Signature=new BlockRecord{I=new[]{fuel.Box,fuel.Plant,fuel.Arm}};
            fuel.Signature.Bytes=FactoryStock.Proof(f,fuel.Signature.I);
            c.Fuel=fuel;
            c.RepairSent=false;
            c.WindOnly=false;
            c.Crowded=false;
            order.SharedGrid=true;
            DeliverFuel(order);
            return true;
        }
        private void FallBack(ImportOrder order)
        {
            order.Site.WindOnly=true;
            order.Site.Crowded=false;
            order.Rods=0;
            int need=MineField(order);
            int next=manifest.Skip(orderIndex+1).Where(o=>!o.Refill).Sum(o=>
                (o.Rods==0 ? MineField(o) : 0)+(o.New ? MineField(o)/AddMiners : 0));
            // A dry survey doesn't license a remote purchase. If the bag
            // cannot cover the field, quote it immediately for a paid return.
            if(RemoteIndustry.Spendable(worker,Generator)<need+next)
            {
                order.Site.WindReturn=true;
                order.Site.WindAnchor=order.Anchor;
                order.Site.WindCount=order.Repair;
                order.Site.RepairSent=false;
            }
            ImportLog("fuel fallback gid="+order.Site.Gid+" field="+need+" return="+order.Site.WindReturn);
        }
        private static bool PrivateLane(PlanetFactory f,ImportOrder order,ImportLane lane)
        {
            var miner=lane.Plan[0];
            if(miner.objId>0) return true;
            var paid=ImportLane.ContactsAt(f,order.Site,order.Ore);
            return SeparatePower(f,miner,MinerGrid(f,order.Site.Miner)) && !PlannedVeins(f).Overlaps(miner.parameters) &&
                miner.parameters.All(id=>f.veinPool[id].minerCount==0 ||
                    paid.ContainsKey(id) && paid[id]==f.veinPool[id].minerCount);
        }
        private void Improve(ImportOrder order,StationComponent dock)
        {
            var f=away.factory;
            int anchor=order.Repair>0 ? order.Anchor : order.Site.Miner;
            if(order.SharedGrid && order.Site.Fuel!=null && !order.Site.Fuel.Announced)
            {
                var storage=order.Site.Fuel.Store(f);
                if(storage!=null) order.Site.Fuel.Announce(f,storage);
            }
            if(order.SharedGrid && order.Site.WindOnly) throw new ProductionSiteUnavailable("mine fuel removed");
            if(order.Rods>0 && !order.SharedGrid)
            {
                int mineGrid=MinerGrid(f,anchor);
                if(mineGrid>0 && f.powerSystem.netPool[mineGrid].generators.Any(i=>i>0 && i<f.powerSystem.genCursor &&
                    f.powerSystem.genPool[i].geothermal) && order.Gap(f,anchor,owner)+
                    (order.Repair>0 ? 0 : AddMiners*(long)LDB.items.Select(Miner).prefabDesc.workEnergyPerTick)<=0)
                {
                    order.Site.Crowded=false;
                    ImportLog("geothermal gid="+dock.gid+" grid="+mineGrid);
                    order.SharedGrid=true;
                }
                else if(!InstallFuel(f,order,mineGrid)) return;
                if(order.Site.WindReturn)
                {
                    if(++orderIndex==manifest.Count) Complete=true;
                    return;
                }
                if(order.SharedGrid && order.Repair>0) generators=new Queue<BuildPreview>();
                return;
            }
            if(order.Repair>0 && generators==null)
            {
                long gap=order.Gap(f,order.Anchor,owner);
                int count=gap<=0 ? 0 : Math.Min(Turbines(gap),order.Repair);
                generators=count==0 ? new Queue<BuildPreview>() :
                    WindField(f,f.entityPool[order.Anchor].pos,count,new BuildPreview[0]);
                if(generators==null)
                {
                    // A crowded pole can still feed new panels from the edge of its grid.
                    generators=SideField(f,dock,f.entityPool[order.Anchor].pos,-1);
                    if(generators.Count==0)
                    {
                        if(!order.Backup && !order.Site.WindOnly && order.Site.Fuel==null)
                        {
                            order.Site.Crowded=true;
                            order.Site.WindAnchor=order.Anchor;
                            order.Site.WindCount=order.Repair;
                            ImportLog("wind crowded repair gid="+dock.gid);
                        }
                        throw new ProductionSiteUnavailable("no repair field");
                    }
                    if(generators.Count>count) generators=new Queue<BuildPreview>(generators.Take(count));
                    count=generators.Count;
                }
                ImportLog("repair field gid="+dock.gid+" generators="+count);
            }
            if(generators==null)
            {
                if(extraCount<AddMiners && windTry==0)
                    lanePlan=ImportLane.Survey(f,dock,order.Site,order.Ore,ExtraBelts-beltCount);
                if(lanePlan!=null && blocks.IndependentMine && !PrivateLane(f,order,lanePlan)) lanePlan=null;
                if(lanePlan!=null)
                {
                    generators=order.SharedGrid ? GridExtension(f,MinerGrid(f,anchor),lanePlan) :
                        WindField(f,lanePlan.Position,Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick),lanePlan.Plan);
                    if(generators==null)
                    {
                        if(!order.SharedGrid && order.Ships==0 && !order.Site.WindOnly && !order.Site.Crowded)
                        {
                            order.Site.Crowded=true;
                            order.Site.WindAnchor=order.Site.WindCount=0;
                            ImportLog("wind crowded gid="+dock.gid);
                        }
                        lanePlan=null;
                    }
                }
                if(lanePlan==null)
                {
                    if(order.Ships==0) generators=new Queue<BuildPreview>();
                    else if(!ChargeField(f,dock)) return;
                    if(generators.Count==0) order.Ships=dock.workShipCount+dock.idleShipCount;
                    ImportLog("plant ore="+order.Ore+" shafts="+extraCount+" turbines="+
                        generators.Count(p=>p.item.ID==Generator)+" ships="+order.Ships);
                }
            }
            if(generators.Count!=0)
            {
                // Only a finished repair counts. One that loses its ground may
                // come back, within the limit on repeated flights.
                if(order.Repair>0) order.Site.RepairSent=false;
                var p=generators.Peek();
                if(!RemoteMineSite.Dry(f,p)) throw new ProductionSiteUnavailable("changed wind site");
                ConstructionClearance.Require(f,new[]{p});
                if(!PayDrone()) return;
                if(blocks.IndependentMine && !SeparatePower(f,p,MinerGrid(f,anchor))) throw new ProductionSiteUnavailable("shared mine grid");
                int id=RemoteMineSite.Place(f,worker,new PrebuildData {protoId=(short)p.item.ID,
                    modelIndex=(short)p.item.ModelIndex,pos=p.lpos,rot=p.lrot,rot2=Quaternion.identity});
                if(id<=0) throw new ProductionSiteUnavailable("wind placement");
                if(blocks.IndependentMine) PaidNode(f,p,id);
                generators.Dequeue();
                return;
            }
            if(order.Repair>0)
            {
                order.Site.RepairSent=!order.SharedGrid;
                FactoryStock.Changed(f);
                ImportLog("repair finished gid="+dock.gid+" miner="+order.Anchor);
                order.Done=Complete=true;
                return;
            }
            if(lanePlan!=null)
            {
                if(!PayDrone()) return;
                if(blocks.IndependentMine && !PrivateLane(f,order,lanePlan))
                    throw new ProductionSiteUnavailable("mine lane reserved");
                if(lanePlan.Build(worker))
                {
                    order.Site.Lanes.Add(lanePlan);
                    extraCount++; beltCount+=lanePlan.Tiles;
                    ImportLog("lane ore="+order.Ore+" veins="+lanePlan.Contacts+" tiles="+lanePlan.Tiles);
                    generators=null; lanePlan=null;
                    FactoryStock.Changed(f);
                }
                return;
            }
            var power=f.powerSystem;
            if(dock.pcId<=0 || dock.pcId>=power.consumerCursor || power.consumerPool[dock.pcId].id!=dock.pcId ||
                power.consumerPool[dock.pcId].entityId!=dock.entityId)
                throw new ProductionSiteUnavailable("changed mine station consumer");
            // Poles alone charge nothing. A dock without a turbine on its own
            // grid gets no new ships, and those of the buyers call there.
            int grid=power.consumerPool[dock.pcId].networkId, standing=dock.workShipCount+dock.idleShipCount;
            var net=grid>0 && grid<power.netCursor ? power.netPool[grid] : null;
            if(order.Ships>standing && (net==null || net.id!=grid || !net.generators.Any(i=>
                i>0 && i<power.genCursor && power.genPool[i].id==i && power.genPool[i].networkId==grid &&
                (Generator==Wind ? power.genPool[i].wind && SurfacePower.FirmCapacity(f,i)>0 : power.genPool[i].photovoltaic)))) order.Ships=standing;
            MinimumMineCharge(f,dock);
            if(order.Ships==0) ImportLog("buyer collection gid="+dock.gid+" grid="+grid);
            PlanetaryFreight.BlockWorks.Configure(dock,receiver);
            StationSupply.SupplyCompanionShips(worker,dock,order.Ships);
            order.Done=dock.workShipCount+dock.idleShipCount==order.Ships;
            if(!order.Done) throw new ProductionSiteUnavailable("incomplete export fleet");
            ImportLog("served gid="+dock.gid+" ore="+order.Ore+" miners="+(1+order.Site.Shafts.Count+order.Site.Lanes.Count)+
                " contacts="+ImportLane.ContactsAt(f,order.Site,order.Ore).Values.Sum()+
                " ships="+(dock.workShipCount+dock.idleShipCount));
            FactoryStock.Changed(f);
            FactoryStock.Changed(home.factory);
            generators=null; extraCount=beltCount=0;
            if(++orderIndex==manifest.Count) Complete=true;
        }

        private int windTry;
        private Queue<BuildPreview> windBest;
        // The pole of a crowded mine can be boxed in by its own lanes. Grow
        // the field from the turbines that stand, then from other sides of
        // the station, one per tick. Ten ships draw a tenth of the slider
        // minimum, so a smaller field will do. Without any the ships of the
        // buyers still call. T78 flew to one such mine seventeen times.
        private bool ChargeField(PlanetFactory f,StationComponent dock)
        {
            if(ChargeWind==0) { generators=new Queue<BuildPreview>(); return true; }
            var center=f.entityPool[dock.entityId].pos;
            if(windTry==0) generators=WindField(f,center,ChargeWind,new BuildPreview[0]);
            else
            {
                var field=SideField(f,dock,center,windTry-2);
                int count=field.Count(p=>p.item.ID==Generator);
                if(windBest==null || count>windBest.Count(p=>p.item.ID==Generator)) windBest=field;
                if(count>=ChargeWind) generators=field;
            }
            if(generators==null && ++windTry<14) return false;
            if(generators==null) generators=2*windBest.Count(p=>p.item.ID==Generator)>=ChargeWind ?
                windBest : new Queue<BuildPreview>();
            windTry=0; windBest=null;
            return true;
        }
        // A spot that would join the grid of somebody else is no ground for an independent mine.
        private bool Apart(PlanetFactory f,BuildPreview p)
        {
            if(!blocks.IndependentMine) return true;
            var order=manifest[orderIndex];
            return SeparatePower(f,p,MinerGrid(f,order.Repair>0 ? order.Anchor : order.Site.Miner));
        }
        private Queue<BuildPreview> SideField(PlanetFactory f,StationComponent dock,Vector3 center,int side)
        {
            var plan=new Queue<BuildPreview>();
            var anchors=new Queue<KeyValuePair<Vector3,float>>();
            var reserve=ConstructionClearance.PowerExtension(f,new BuildPreview[0]);
            if(side<0)
            {
                var power=f.powerSystem;
                int anchor=manifest[0].Repair>0 ? manifest[0].Anchor : dock.entityId;
                int pc=manifest[0].Repair>0 ? f.entityPool[anchor].powerConId : dock.pcId;
                int grid=pc>0 && pc<power.consumerCursor && power.consumerPool[pc].entityId==anchor ?
                    power.consumerPool[pc].networkId : 0;
                if(grid<=0) return plan;
                foreach(var node in power.nodePool.Take(power.nodeCursor).Where(n=>n.id>0 && n.networkId==grid && n.entityId>0)
                    .OrderBy(n=>(f.entityPool[n.entityId].pos-center).sqrMagnitude))
                    anchors.Enqueue(new KeyValuePair<Vector3,float>(f.entityPool[node.entityId].pos,node.connectDistance));
            }
            else
            {
                var pole=LDB.items.Select(2201);
                float cover=pole.prefabDesc.powerCoverRadius;
                var point=away.aux.Snap(center+Maths.SphericalRotation(center,30*side).Forward()*cover*.94f,true);
                var rot=Maths.SphericalRotation(point,0);
                var p=new BuildPreview{item=pole,desc=pole.prefabDesc,lpos=point,lpos2=point,lrot=rot,lrot2=rot};
                if((point-center).magnitude>=cover-.1f || !RemoteMineSite.Dry(f,p) || !Apart(f,p) || !reserve(p)) return plan;
                plan.Enqueue(p);
                anchors.Enqueue(new KeyValuePair<Vector3,float>(point,p.desc.powerConnectDistance));
            }
            var wind=LDB.items.Select(Generator);
            for(int left=manifest[0].Repair>0 ? manifest[0].Repair : ChargeWind;left>0 && anchors.Count>0;)
            {
                var next=anchors.Dequeue();
                float radius=Math.Min(next.Value,wind.prefabDesc.powerConnectDistance);
                for(int a=0;a<48;a++)
                {
                    var point=away.aux.Snap(next.Key+Maths.SphericalRotation(next.Key,15*a).Forward()*
                        radius*(a<24 ? .94f : .8f),true);
                    if((point-next.Key).magnitude>=radius-.1f) continue;
                    var rot=Maths.SphericalRotation(point,0);
                    var p=new BuildPreview{item=wind,desc=wind.prefabDesc,lpos=point,lpos2=point,lrot=rot,lrot2=rot};
                    if(!RemoteMineSite.Dry(f,p) || !Apart(f,p) || !reserve(p)) continue;
                    plan.Enqueue(p);
                    if(--left==0) return plan;
                    anchors.Enqueue(new KeyValuePair<Vector3,float>(point,p.desc.powerConnectDistance));
                }
            }
            return plan;
        }

        // Extend a connected wind field from a pole covering the ILS.
        // Quote wind only, so the bill is independent of geothermal research.
        private Queue<BuildPreview> WindField(PlanetFactory f,Vector3 center,int turbines,BuildPreview[] layout)
        {
            var pending=new List<BuildPreview>();
            var reserve=ConstructionClearance.PowerExtension(f,layout);
            for(int i=-1;i<pending.Count && pending.Count<turbines+1;i++)
            {
                bool first=i<0;
                var model=LDB.items.Select(first ? 2201 : Generator);
                var anchor=first ? center : pending[i].lpos;
                float radius=first ? model.prefabDesc.powerCoverRadius :
                    Math.Min(model.prefabDesc.powerConnectDistance,pending[i].desc.powerConnectDistance);
                for(int a=0;a<48 && pending.Count<turbines+1;a++)
                {
                    var point=away.aux.Snap(anchor+Maths.SphericalRotation(anchor,15*a).Forward()*
                        radius*(a<24 ? .88f : .72f),true);
                    if((point-anchor).magnitude>=radius-.1f) continue;
                    var rot=Maths.SphericalRotation(point,0);
                    var p=new BuildPreview{item=model,desc=model.prefabDesc,lpos=point,lpos2=point,lrot=rot,lrot2=rot};
                    if(!RemoteMineSite.Dry(f,p) || !Apart(f,p) || !reserve(p)) continue;
                    pending.Add(p);
                    if(first) break;
                }
            }
            if(pending.Count<turbines+1) return null;
            return new Queue<BuildPreview>(pending);
        }
    }
}


namespace DspLayoutPlanner
{
    // A second miner may legally cover the same deposit. Only include
    // occupied sockets accounted for by paid miners on this claim.
    internal sealed class ImportLane
    {
        private readonly PlanetFactory f;
        private readonly StationComponent dock;
        private readonly int ore, port;
        private readonly BuildPreview machine;
        private readonly BuildPreview[] run;
        private int placed;
        private int[] targets;
        internal bool Removed(int id)
        {
            if(machine.objId==id) RemoteMineSite.Vacated(f,id,machine.lpos);
            return machine.objId==id || run.Any(x=>x.objId==id);
        }
        internal void SaveLane(BlockRecord r)
        {
            var parts=Plan;
            r.I=new[]{ore,port,placed};
            var signed=r.Add("signed",parts.Select(p=>p.objId).Where(id=>id>0).ToArray());
            signed.Bytes=FactoryStock.Proof(f,signed.I);
            r.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,parts,machine.lpos,"lane")});
        }
        internal static ImportLane LoadLane(PlanetFactory f,StationComponent h,BlockRecord r)
        {
            if(f==null || h==null || h.slots==null || h.storage==null || r==null || r.I.Length<3 ||
                r.I[1]<0 || r.I[1]>=h.slots.Length || f.factorySystem==null) return null;
            var signed=r.Get("signed");
            if(signed==null) return null;
            var pieces=ConstructionLedger.Read(r.Bytes).Single().Parts;
            if(!FactoryStock.ValidProof(f,signed) && (signed.I.Length==0 || signed.I.Length>pieces.Length ||
                signed.I.Where((id,i)=>id<=0 || id>=f.entityCursor || !ConstructionRecovery.Matches(f,id,pieces[i]) ||
                    !((f.entityPool[id].pos-pieces[i].lpos).sqrMagnitude<.01f)).Any())) return null;
            if(pieces.Length<2 || signed.I.Length>pieces.Length || r.I[2]<0 || r.I[2]>=pieces.Length ||
                signed.I.Length>0 && f.entityPool[signed.I[0]].minerId<=0) return null;
            for(int i=0;i<signed.I.Length;i++) pieces[i].objId=signed.I[i];
            var lane=new ImportLane(f,h,r.I[0],r.I[1],pieces[0],pieces.Skip(1).ToArray()){placed=r.I[2]};
            if(signed.I.Length==0) return lane;
            lane.targets=f.factorySystem.minerPool[f.entityPool[pieces[0].objId].minerId].veins;
            return lane.Intact() ? lane : null;
        }
        internal int Contacts { get { return machine.paramCount; } }
        internal BuildPreview[] Plan { get { return new[]{machine}.Concat(run).ToArray(); } }
        internal int Tiles { get { return run.Length; } }
        internal Vector3 Position { get { return machine.lpos; } }
        private ImportLane(PlanetFactory factory,StationComponent hub,int item,int inlet,BuildPreview miner,BuildPreview[] lane)
        {
            f=factory; dock=hub; ore=item; port=inlet; machine=miner; run=lane;
        }
        internal static Dictionary<int,int> ContactsAt(PlanetFactory f,RemoteIndustry.Claim c,int ore,HashSet<int> grids=null)
        {
            var count=new Dictionary<int,int>();
            var dock=c.Port(f,c.Gid);
            if(dock==null || !c.Matches(f,false)) return count;
            foreach(int entity in RemoteIndustry.PaidMiners(f,c,dock,ore))
            {
                int i=f.entityPool[entity].minerId;
                if(i<=0 || i>=f.factorySystem.minerCursor) continue;
                var m=f.factorySystem.minerPool[i];
                if(m.id!=i || m.entityId!=entity || m.type!=EMinerType.Vein || m.veinCount==0 || m.veins==null) continue;
                if(grids!=null)
                {
                    int pc=f.entityPool[m.entityId].powerConId;
                    if(pc>0 && pc<f.powerSystem.consumerCursor) grids.Add(f.powerSystem.consumerPool[pc].networkId);
                }
                foreach(int id in m.veins.Take(m.veinCount))
                {
                    int used;
                    if(id<=0 || id>=f.veinCursor || f.veinPool[id].id!=id || f.veinPool[id].amount<=0 ||
                        f.veinPool[id].productId!=ore) continue;
                    count.TryGetValue(id,out used);
                    count[id]=used+1;
                }
            }
            return count;
        }
        private static IEnumerable<MinerSite> Choices(PlanetFactory f,int ore,Vector3 center,Dictionary<int,int> paid)
        {
            var desc=LDB.items.Select(2301).prefabDesc;
            var footprint=new GroundFootprint(desc);
            var nearby=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0 &&
                (v.pos-center).sqrMagnitude<90*90).ToArray();
            var seen=new HashSet<Tuple<Vector3,int>>();
            foreach(var v in nearby.Where(x=>x.productId==ore && x.minerCount<4))
            {
                var local=nearby.Where(x=>(x.pos-v.pos).sqrMagnitude<24*24).ToArray();
                for(int yaw=0;yaw<360;yaw+=15)
                for(int step=6;step<=9;step++)
                {
                    var p=f.planet.aux.Snap(v.pos+Maths.SphericalRotation(v.pos,yaw).Forward()*step,true);
                    if((p-center).sqrMagnitude>70*70 || !seen.Add(Tuple.Create(p,yaw))) continue;
                    var rot=Maths.SphericalRotation(p,yaw);
                    if(footprint.Overlaps(p,rot,local,local.Length)) continue;
                    var pose=new Pose(p,rot);
                    var group=local.Where(x=>x.type!=EVeinType.Oil && MinerComponent.IsTargetVeinInRange(x.pos,pose,desc)).ToArray();
                    if(group.Length<2 || group.Any(x=>x.productId!=ore || x.minerCount>=4 ||
                        x.minerCount>0 && (!paid.ContainsKey(x.id) || paid[x.id]!=x.minerCount))) continue;
                    yield return new MinerSite { Position=p,Rotation=rot,Yaw=yaw,Veins=group.Select(x=>x.id).ToArray(),
                        Reserve=group.Sum(x=>(long)x.amount/(1+x.minerCount)) };
                }
            }
        }
        internal static ImportLane Survey(PlanetFactory f,StationComponent hub,RemoteIndustry.Claim c,int ore,int limit)
        {
            if(limit<2 || !MuzzleClearance.Ready(f)) return null;
            var at=f.entityPool[hub.entityId];
            var ports=LDB.items.Select(at.protoId).prefabDesc.portPoses;
            var miner=LDB.items.Select(2301);
            var belt=LDB.items.Select(2001);
            int attempts=0;
            var choices=Choices(f,ore,at.pos,ContactsAt(f,c,ore))
                .OrderByDescending(x=>x.Veins.Length*12-(x.Position-at.pos).magnitude).ThenByDescending(x=>x.Reserve);
            foreach(var x in choices)
            {
                if(RemoteMineSite.Reserved(f,x.Position)) continue;
                var part=new BuildPreview{item=miner,desc=miner.prefabDesc,lpos=x.Position,lpos2=x.Position,
                    lrot=x.Rotation,lrot2=x.Rotation,parameters=x.Veins,paramCount=x.Veins.Length};
                if(!RemoteMineSite.Dry(f,part) || !ConstructionClearance.Fits(f,new[]{part})) continue;
                var grid=new BeltSurfaceGrid(f.planet,x.Position,x.Rotation.Forward(),true);
                var exit=part.desc.portPoses[0];
                BeltRouting.Cell start; int heading;
                if(!grid.TryPort(x.Position+x.Rotation*exit.position,x.Rotation*exit.forward,out start,out heading)) continue;
                var free=new Dictionary<BeltRouting.Cell,bool>();
                Func<BeltRouting.Cell,bool> open=cell=>{
                    bool ok;
                    if(!grid.Contains(cell)) return false;
                    if(free.TryGetValue(cell,out ok)) return ok;
                    var p=grid.World(cell);
                    return free[cell]=ConstructionClearance.BeltFits(f,p+p.normalized*.4f,at.id) &&
                        (cell.Equals(start) || SurfaceSupply.OutsideFacility(p,part)) &&
                        RemoteMineSite.Dry(f,new BuildPreview{lpos=p,desc=belt.prefabDesc});
                };
                if(!open(start)) continue;
                if(++attempts>36) break;
                foreach(int i in Enumerable.Range(0,Math.Min(ports.Length,hub.slots.Length))
                    .Where(k=>SurfaceSupply.LocalInputFree(f,hub,k))
                    .OrderBy(k=>(at.pos+at.rot*ports[k].position-x.Position).sqrMagnitude))
                {
                    var end=at.pos+at.rot*ports[i].position;
                    BeltRouting.Cell goal; int dir;
                    if(!grid.TryPort(end,at.rot*ports[i].forward,out goal,out dir) || !open(goal)) continue;
                    var path=BeltRouting.FindSteps(start,heading,goal,dir^2,open,1800,grid.Neighbors,32)
                        .FirstOrDefault(p=>p!=null);
                    if(path==null || path.Length<2 || path.Length>limit || path.Length>64 ||
                        path.Distinct().Count()!=path.Length) continue;
                    var lane=SurfaceSupply.MakeBelt(belt,null,path,grid);
                    lane[0].input=part;
                    var tail=lane.Last();
                    tail.outputObjId=at.id; tail.outputToSlot=i;
                    tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end-tail.lpos,
                        tail.lpos.normalized),tail.lpos.normalized);
                    if(ConstructionClearance.Fits(f,new[]{part}.Concat(lane).ToArray()))
                        return new ImportLane(f,hub,ore,i,part,lane);
                }
            }
            return null;
        }
        private bool Intact()
        {
            int id=machine.objId;
            if(id<=0 || id>=f.entityCursor) return false;
            var e=f.entityPool[id];
            if(e.id!=id || e.protoId!=2301 || e.pos!=machine.lpos || e.minerId<=0 ||
                e.minerId>=f.factorySystem.minerCursor) return false;
            var m=f.factorySystem.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=id || m.veins!=targets || m.type!=EMinerType.Vein ||
                m.insertTarget!=(placed==0 ? 0 : run[0].objId) || m.productCount>0 && m.productId!=ore) return false;
            for(int i=0;i<placed;i++)
            {
                int next=run[i].objId;
                if(next<=0 || next>=f.entityCursor) return false;
                var tile=f.entityPool[next];
                if(tile.id!=next || tile.protoId!=2001 || tile.pos!=run[i].lpos || tile.beltId<=0 ||
                    tile.beltId>=f.cargoTraffic.beltCursor || f.cargoTraffic.beltPool[tile.beltId].entityId!=next ||
                    i>0 && !ConstructionRecovery.BeltConnected(f.cargoTraffic,f.entityPool[id].beltId,tile.beltId)) return false;
                bool send; int peer,slot;
                f.ReadObjectConn(id,0,out send,out peer,out slot);
                if(!send || peer!=next || slot!=1) return false;
                f.ReadObjectConn(next,1,out send,out peer,out slot);
                if(send || peer!=id || slot!=0) return false;
                for(int k=2;k<16;k++) if(f.entityConnPool[next*16+k]!=0) return false;
                id=next;
            }
            if(placed==run.Length) return RemoteOreStation.PaidExport(f,dock,port,run.Last());
            bool output; int link,index;
            f.ReadObjectConn(id,0,out output,out link,out index);
            return link==0;
        }
        internal int PaidMiner(StationComponent h,int item)
        {
            return Mask(h,item)!=0 ? machine.objId : 0;
        }
        internal int Mask(StationComponent h,int item)
        {
            return h==dock && ore==item && placed==run.Length && Intact() ? 1<<port : 0;
        }
        internal bool Build(Player actor)
        {
            bool first=machine.objId==0;
            if(!SurfaceSupply.LocalInputFree(f,dock,port) || !first && !Intact())
                throw new ProductionSiteUnavailable("import link changed");
            var piece=first ? machine : run[placed];
            if(!RemoteMineSite.Dry(f,piece)) throw new ProductionSiteUnavailable("import terrain changed");
            int previous=placed==0 ? machine.objId : run[placed-1].objId;
            if(first)
            {
                if(machine.parameters.Any(id=>f.veinPool[id].id!=id || f.veinPool[id].productId!=ore ||
                    f.veinPool[id].amount<=0 || f.veinPool[id].minerCount>=4))
                    throw new ProductionSiteUnavailable("import vein changed");
                ConstructionClearance.Require(f,new[]{machine}.Concat(run).ToArray());
            }
            else
            {
                piece.input=null; piece.inputObjId=previous;
                ConstructionClearance.Require(f,run.Skip(placed).ToArray());
            }
            Action<int> link=null;
            if(!first) link=id=>{
                f.WriteObjectConn(id,1,false,previous,0);
                if(placed+1==run.Length) f.WriteObjectConn(id,0,true,dock.entityId,port);
            };
            piece.objId=RemoteMineSite.Place(f,actor,new PrebuildData {protoId=(short)piece.item.ID,
                modelIndex=(short)piece.item.ModelIndex,pos=piece.lpos,rot=piece.lrot,rot2=Quaternion.identity,
                filterId=first ? ore : 0},link);
            if(piece.objId<=0) throw new ProductionSiteUnavailable("import debit failed");
            if(first)
            {
                RemoteMineSite.BindVeins(f,piece.objId,machine.parameters);
                targets=f.factorySystem.minerPool[f.entityPool[piece.objId].minerId].veins;
            }
            else placed++;
            if(!Intact()) throw new ProductionSiteUnavailable("import belt not live");
            return placed==run.Length;
        }
    }
}

