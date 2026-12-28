using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;
using Packing = DspLayoutPlanner.RingSearch<BuildPreview>;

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
        private RemoteIndustry.Claim site;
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
        private int OpeningBelts { get { return SpareBelts+64*Math.Max(0,spareShafts-2); } }
        // Remote orders keep the pace of the worker's real drones.
        private int DroneTicks { get { return ConstructionRecovery.PartTicks(worker); } }

        private long droneDeadline;
        private double lastDroneEnergy;
        private bool LaunchRemote(bool gas)
        {
            if(!(gas ? ConstructionRecovery.SpendCollector(worker,away) : ConstructionRecovery.SpendPart(worker)))
                return WaitForLaunch(gas ? "궤도 채집기 건설 드론 대기" : "원격 건설 드론 대기");
            droneDeadline=0;
            return true;
        }

        private static bool LaunchFuel(Mecha m)
        {
            if(m.reactorPowerGen<=0) return false;
            if(m.reactorEnergy>0) return true;
            var chamber=m.reactorStorage;
            if(chamber==null || chamber.grids==null) return false;
            for(int i=0;i<chamber.size;i++)
                if(chamber.grids[i].itemId>0 && chamber.grids[i].count>0) return true;
            return false;
        }

        private bool WaitForLaunch(string reason)
        {
            long now=GameMain.gameTick;
            var m=worker.mecha;
            var module=m.constructionModule;
            // Try eligible bag fuel first. Passive core generation cannot extend a wait.
            if(worker.package!=null && m.coreEnergy<m.coreEnergyCap) ReactorFuel.LoadForTravel(worker);
            if(droneDeadline==0 || m.coreEnergy>lastDroneEnergy && LaunchFuel(m) && module!=null &&
                module.droneEnabled && module.droneConstructEnabled && module.droneAliveCount>0)
            {
                if(droneDeadline!=0) progressAt=now;
                lastDroneEnergy=m.coreEnergy;
                droneDeadline=now+3600;
            }
            if(now>=droneDeadline) throw new ProductionSiteUnavailable(reason);
            Status=reason;
            checkAt=now+60;
            return false;
        }

        // Each part costs one drone flight. A long order outlasts one core
        // charge, so the reactor gets the time to refill it in between.
        private bool FlyParts(int count,long now)
        {
            if(buildAt==0 && unpaid==0) { unpaid=count; progressAt=now; }
            if(now<buildAt) return false;
            if(unpaid==0) return true;
            if(!LaunchRemote(false)) return false;
            unpaid--;
            progressAt=now;
            buildAt=checkAt=now+DroneTicks;
            return false;
        }
        private void ResetTrip()
        {
            if(splitTrip && paid)
            {
                returnFailure="광산 자재 부족 · 귀환 후 재확인";
                FlyOreHome();
                return;
            }
            if(!splitTrip && spent>0 && spent<transit)
            {
                failure="원격 작업 자재를 다시 확인합니다.";
                return;
            }
            if(worker!=null) FlightReturn.ForPilot(worker).DropJob(this);
            view=null; reportedLanding=false;
            droneDeadline=0;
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
            if (!denseOpening && NaturalPower.Lava(away) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant) &&
                game.history.ItemUnlocked(2201) && worker.package.GetItemCount(NaturalPower.GeothermalPlant)==0) return;
            long output=(long)(LDB.items.Select(Wind).prefabDesc.genEnergyPerTick*away.windStrength);
            if (output<=0) return;
            int turbines=(int)Math.Ceiling(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick/(double)output);
            if (turbines>4) return;
            if(denseOpening)
            {
                int poles;
                bill.TryGetValue(2201,out poles);
                int slots=StudyCargo.FreeSlots(worker.package);
                while(spareShafts<8 && slots>=6 && RemoteIndustry.Spendable(worker,Miner)>spareShafts &&
                    RemoteIndustry.Spendable(worker,2001)>=OpeningBelts+128 &&
                    RemoteIndustry.Spendable(worker,Wind)>=(spareShafts+1)*turbines &&
                    RemoteIndustry.Spendable(worker,2201)>spareShafts) spareShafts++;
                if(slots<4) spareShafts=Math.Min(spareShafts,slots<2 ? 0 : 1);
                if(spareShafts==0) return;
                bill[2201]=poles+spareShafts;
            }
            foreach (var part in new Dictionary<int,int>{{Miner,spareShafts},{Wind,spareShafts*turbines},{2001,OpeningBelts}})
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
                if(denseOpening)
                {
                    if(!BerthReady(remote)) return false;
                    bool working=false;
                    var o=new ImportOrder(away,site,item){New=true,Dense=item==1003 ? 28 : 18,Limit=spareShafts};
                    terrain.With(away,delegate { working=WorkRing(o,site.Port(remote,site.Gid)); });
                    if(!working) spareShafts=0;
                    return working;
                }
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
                if(EnemyGround.Active) opening.CheckGround();
                if (!LaunchRemote(false)) return true;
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
                if (spent>0 && spent<transit || failure!=null || terrainWait<0 || GameMain.gameTick-terrainWait<5400) return 0;
                if (away!=null) return (collector!=null ? RemoteGas.Available(away) : RemoteTerrain.Available(away)) ? 0 : item;
                var types=OreExpedition.TypesFor(item);
                return home.star.planets.Any(p=>p!=home && p.id!=avoidPlanet && !checkedWorlds.Contains(p.id) &&
                    OreExpedition.TerrainPending(p,types)) ? item : 0;
            }
        }
        // Loading and attacks can both postpone the same drone or first output.
        // Remember the first interruption until the job actually advances.
        private long interrupted=-1, interruptedProgress;
        private int interruptedOrder;
        private bool PauseExpired(string cause)
        {
            long now=GameMain.gameTick;
            if(interrupted<0 || now<interrupted || progressAt!=interruptedProgress || orderIndex!=interruptedOrder)
            {
                interrupted=now;
                interruptedProgress=progressAt;
                interruptedOrder=orderIndex;
            }
            if(now-interrupted<108000) return false;
            if(failure==null)
                ImportLog("wait ended item="+item+" for=remote ticks="+(now-interrupted)+" cause="+cause);
            failure="원격 작업 환경을 다시 확인합니다.";
            return true;
        }
        private bool WaitForTerrain()
        {
            if(PauseExpired("terrain")) return false;
            if (terrainWait<0)
            {
                terrainWait=GameMain.gameTick;
                if(away!=null) ImportLog("terrain wait planet="+away.id);
            }
            Status=(away==null ? "원격 광맥 확인" : away.displayName)+" · 행성 로딩 중, 장비를 보관하고 대기합니다.";
            if(collector!=null && away!=null && GameMain.gameTick-terrainWait>=5400)
            {
                RemoteGas.Park(away);
                if(spent>0 && spent<transit) { ready=paid=true; spent=Math.Max(spent,transit-spent); TrackFlight(); }
                else Complete=true;
            }
            checkAt=GameMain.gameTick+30;
            return false;
        }
        private void ResumeTerrain()
        {
            if(terrainWait<0) return;
            long delay=GameMain.gameTick-terrainWait;
            if(progressAt>0) progressAt+=delay;
            if(droneDeadline>0) droneDeadline+=delay;
            interruptedProgress=progressAt;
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
                if(EnemyGround.Active && c.FogUntil>GameMain.gameTick) continue;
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
            if(spent>0 && spent<transit || disposed || Complete || courierOnly || !export || !quotedPort || mine==null || port==null ||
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
            var bill=extendOre ? (ring==null ? shaft.Bill : ring.Lines.SelectMany(l=>l.Remaining).Concat(ring.Power)
                .GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count())) :
                branch!=null ? BranchBill() : finishedSource!=null ? new Dictionary<int,int>() :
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
            if(splitTrip)
            {
                var extras=silicon==null ? new Dictionary<int,int>() : silicon.Bill;
                foreach(var p in extras)
                    bill[p.Key]=(bill.ContainsKey(p.Key) ? bill[p.Key] : 0)+p.Value;
                if(depot!=null) foreach(var p in depot)
                    bill[p.item.ID]=(bill.ContainsKey(p.item.ID) ? bill[p.item.ID] : 0)+1;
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
            if(export && port!=null && bill.ContainsKey(StationSupply.StationItem) &&
                bill.ContainsKey(StationSupply.ShipItem) && !PlayerStock.Grown(home.factory) && attempts==null)
            {
                attempts=new Dictionary<int,int>();
                targets=new Dictionary<int,int>();
                foreach(var p in kit) TrackParts(p.Key,p.Value,0);
                peaks=targets.Keys.ToDictionary(id=>id,id=>0);
            }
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
        internal static void ForgetView() { observed=staging=null; }
        private TripView view;
        // The display clock ends before terrain, construction and pickups.
        internal static RemoteProject AwayProject(Player actor,RemoteProject assigned)
        {
            var p=assigned!=null && assigned.going ? assigned : observed;
            return actor!=null && p!=null && p.worker==actor && p.going && !p.disposed && !p.Complete &&
                p.failure==null && (!p.ready || p.CarryingHome) && p.freight==null && p.away!=null ? p : null;
        }
        internal PlanetData WorkWorld { get { return away; } }
        internal int ReturnMinutes
        {
            get
            {
                // Only a collector run has a fixed number of one-drone placements.
                // Withhold the estimate on slow, interrupted or energy-limited flights.
                if(orbit==null || Left<=0 || transit<=0 || preparation!=null || terrainWait>=0 ||
                    interrupted>=0 || worker.mecha==null || worker.mecha.reactorStorage==null ||
                    worker.mecha.reactorStorage.grids==null || worker.mecha.constructionModule==null ||
                    worker.mecha.constructionModule.droneAliveCount<=0) return 0;
                double left=Math.Max(0,transit-spent);
                if(GameMain.gameTick-Left>spent+orderIndex*(double)DroneTicks+60 ||
                    ReactorFuel.StoredEnergy(worker.mecha)<energy*left/transit+ReactorFuel.WorkTarget(worker.mecha)) return 0;
                double ticks=left+(orbit.Count-orderIndex)*(double)DroneTicks;
                return ticks<1800 ? 0 : (int)Math.Floor(ticks/3600+.5);
            }
        }
        internal static TripView ForDisplay(Player actor)
        {
            var p=observed;
            if(p==null || actor==null || p.worker!=actor || p.disposed || p.Complete || !p.going ||
                (p.paid && !p.splitTrip && !p.CarryingHome) || p.away==null || !(p.transit>0 || p.inbound) || p.failure!=null && !p.CarryingHome) return null;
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
            internal float Share
            {
                get
                {
                    float fraction=p.transit>0 ? (float)Math.Min(1,p.spent/p.transit) : 0;
                    return p.splitTrip ? (p.inbound ? .55f : 0)+.45f*fraction : fraction;
                }
            }
            internal int Stage { get { return p.splitTrip ? (p.inbound ? 2 : p.paid ? 1 : 0) : Share<.45f ? 0 : Share<.55f ? 1 : 2; } }
            internal long RemainingTicks { get { return (long)Math.Ceiling(Math.Max(0,p.transit-p.spent)); } }
            internal float Elevation
            {
                get { return p.transit>0 ? (float)Math.Min(1,Math.Min(p.spent,p.transit-p.spent)/Math.Min(420,p.transit*.4)) : 0; }
            }
            internal bool Returned { get { return p.paid && (!p.splitTrip || p.inbound) && p.spent>=p.transit && p.transit>0; } }
            internal bool ArrivalKnown { get { return p.reportedLanding || p.Complete || p.ready || p.freight!=null; } }
            internal bool Interrupted { get { return p.disposed || p.failure!=null && !p.CarryingHome || !p.going; } }
        }

        // A direct pickup cannot take output made during the return journey.
        private bool CarryingHome { get { return !splitTrip && paid && ready && spent<transit; } }

        private bool recalled;
        private void TrackFlight()
        {
            if(worker!=null && transit>0)
                FlightReturn.ForPilot(worker).TrackFlight(this,splitTrip ? (inbound ? transit-spent : spent) :
                    FlightReturn.Remaining(spent,transit),energy/transit);
        }

        // A snapshot saved for a later assignment must not resume from a point
        // whose return has already been handed over to the worker.
        internal void ParkFlight()
        {
            // A one-way leg has an unpaid return even at its exact landing tick.
            if(!(spent>0 && spent<transit) && !(splitTrip && going)) return;
            going=paid=ready=false;
            spent=transit=0;
            if(collected>0) Complete=true;
        }

        internal bool RecordedFlight(BlockRecord r)
        {
            if((r.Key=="commission" || r.Key=="trip" || r.Key=="carrier" || r.Key=="oreLeg") && r.D!=null &&
                r.D.Length>=3 && r.D[0]==transit && r.D[1]==spent && r.D[2]==energy) return true;
            foreach(var child in r.Children) if(RecordedFlight(child)) return true;
            return false;
        }

        private void SaveTurnReason(BlockRecord r)
        {
            if(recalled) r.Add("recall");
            if(failure!=null) r.Add("returnFailure").S=new[]{failure};
        }
        private RemoteProject RestoreFlight(BlockRecord r)
        {
            recalled=r.Get("recall")!=null;
            var failed=r.Get("returnFailure");
            if(failed!=null && failed.S.Length==1) failure=failed.S[0];
            var t=r.Get("turnReason");
            if(t!=null && t.I.Length==1 && t.S.Length==1)
            {
                recalled=t.I[0]!=0;
                if(!string.IsNullOrEmpty(t.S[0])) failure=t.S[0];
            }
            if(splitTrip && inbound && transit==0) FlightReturn.ForPilot(worker).ClaimStop(this);
            else if(splitTrip && going || spent>0 && spent<transit) TrackFlight();
            return this;
        }

        internal bool ReturnUnused()
        {
            if(!(spent>0 && spent<transit)) return false;
            if(!recalled) Debug.Log("DSP Layout Planner site search: cancel flight tick="+GameMain.gameTick+
                " item="+item+" spent="+spent+" total="+transit);
            recalled=true;
            return TurnHome();
        }

        private bool TurnHome()
        {
            if(!(spent>0 && spent<transit)) return false;
            if(splitTrip)
            {
                double distance=inbound ? transit-spent : spent;
                spent+=(inbound ? 1 : -1)*FlightReturn.FlyBack(worker,distance,energy/transit);
                Status="원격 작업 중단 · 복귀 중";
                TrackFlight();
                return true;
            }
            double left=FlightReturn.Remaining(spent,transit);
            spent=transit-left+FlightReturn.FlyBack(worker,left,energy/transit);
            Status="원격 작업 중단 · 복귀 중";
            TrackFlight();
            return true;
        }

        // Only the opening ore courier stops between legs. Keep the return
        // fuel aboard, but quote its speed from the actual core after loading.
        private bool splitTrip, inbound;
        private string returnFailure;
        private bool OreLeg()
        {
            var m=worker.mecha;
            if(transit==0)
            {
                double limit=m.maxSailSpeed*.75;
                double lift=ExpeditionSimulation.SolidLegOverhead(m.thrustPowerPerAcc,m.walkPower,m.reactorPowerConsRatio);
                double thrust=6*m.thrustPowerPerAcc*m.reactorPowerConsRatio;
                double distance=(home.uPosition-away.uPosition).magnitude+home.realRadius+away.realRadius;
                double work=ReactorFuel.WorkTarget(m), reserve=work/3;
                double stored=ReactorFuel.StoredEnergy(m);
                double min=Math.Min(limit,75);
                double floor=lift+thrust*min;
                double watts=ReactorFuel.Income(m);
                if(!(limit>0 && thrust>0 && watts>0 && distance>0)) throw new LocalSupplyNeeded(item);
                double speed=ExpeditionSimulation.ThriftyCruise(distance,limit,InterplanetaryFlight.Acceleration,
                    1,0,lift,thrust,m.coreEnergy-8000000,watts);
                if(!(speed>0)) throw new LocalSupplyNeeded(item);
                double need=lift+thrust*speed;
                double seconds=ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration);
                if(!inbound && FuelBudget.TripRefill(need+lift+thrust*limit,stored,work,true,refills,previous) &&
                    ReactorFuel.Types().Any(p=>ReactorFuel.Routine(p.ID) && ReactorFuel.Room(m.reactorStorage,p)>0))
                {
                    previous=stored; refills++;
                    preparation=new AutoBuilder(new Dictionary<int,int>{{Thruster,1}},"원격 수송 연료 보급",FactoryStock.In(home.factory))
                        {ExpeditionEquipment=true,PlannedRoundTripTicks=(long)Math.Ceiling(120*seconds)};
                    preparation.StartFuelStop(need+lift+thrust*limit+reserve);
                    return false;
                }
                // Cover all planned construction sorties before leaving.
                int parts=inbound ? 0 : mine.Bill.Values.Sum()+(silicon==null ? 0 : silicon.Bill.Values.Sum())+
                    (depot==null ? 0 : depot.Length);
                double allowance=Math.Max(20000000,parts*(m.droneEjectEnergy+40*m.droneEnergyPerMeter));
                double funds=stored-reserve-(inbound ? 0 : floor+allowance);
                if(inbound && funds<floor)
                {
                    // Only an emergency return may use the work reserve. If
                    // the core is small count just its guaranteed generation.
                    double slow=Math.Min(min,Math.Max(10,distance/300));
                    funds=Math.Min(floor,stored-2000000+Math.Max(0,m.corePowerGen)*
                        ExpeditionSimulation.TransitSeconds(distance,min,InterplanetaryFlight.Acceleration));
                    if(funds<lift+thrust*slow && m.corePowerGen>0)
                    {
                        speed=slow;
                        need=lift+thrust*speed;
                        seconds=Math.Max(ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration),
                            (need+2000000-stored)/m.corePowerGen);
                        funds=need;
                    }
                }
                if(funds<(inbound ? lift+thrust*Math.Min(min,Math.Max(10,distance/300)) : floor))
                {
                    if(!inbound) throw new ProductionSiteUnavailable("원격 광산 왕복 연료 부족");
                    Status="귀환 동력 충전 중";
                    checkAt=GameMain.gameTick+60;
                    return false;
                }
                if(funds<need)
                {
                    speed=(funds-lift)/thrust;
                    need=funds;
                    seconds=ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration);
                }
                if(!(seconds>0 && need>0) || double.IsInfinity(seconds+need)) throw new LocalSupplyNeeded(item);
                // ThriftyCruise uses discrete speed steps. Cover the rounding
                // difference and keep charge for the first drone at the mine.
                transit=Math.Ceiling(60*Math.Max(seconds+ExpeditionSimulation.AtmosphereSeconds(m.walkSpeed),(need+8000000-m.coreEnergy)/watts));
                energy=need;
                if(owner.Campaign!=null && owner.Campaign.Controller!=null) owner.Campaign.Controller.OreCourier=this;
                ForgePanels(seconds,need,watts);
                going=true;
                Debug.Log("DSP Layout Planner site search: ore leg tick="+GameMain.gameTick+" item="+item+" planet="+away.id+
                    " back="+inbound+" cruise="+speed.ToString("0")+"/"+limit.ToString("0")+" coreMJ="+
                    (m.coreEnergy/1e6).ToString("0")+" needMJ="+(need/1e6).ToString("0")+" storedMJ="+
                    (stored/1e6).ToString("0")+" minutes="+(transit/3600).ToString("0.00"));
            }
            if(CompanionNews.Listening) observed=this;
            double step=Math.Min(1,transit-spent);
            if(m.coreEnergy<energy*step/transit+1000000)
            {
                if(!inbound) PauseExpired("ore power");
                return false;
            }
            if(spent==0 || GameMain.gameTick%60==0)
                Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 원격 수송 "+(int)(50*((inbound ? 1 : 0)+spent/transit))+"%";
            spent+=step*EnergyLedger.Pay(m,energy*step/transit,4);
            TrackFlight();
            interrupted=-1;
            return spent>=transit;
        }

        private void FlyOreHome()
        {
            Debug.Log("DSP Layout Planner site search: ore loaded tick="+GameMain.gameTick+" item="+item+" n="+collected+
                " target="+loadGoal+" silicon="+siliconLoad+" box="+fromBox+" free="+StudyCargo.FreeSlots(worker.package));
            Complete=paid=false;
            inbound=true;
            transit=spent=0;
            checkAt=GameMain.gameTick;
        }

        internal bool StellarTrip { get { return manifest!=null && away!=null && home!=null && away.star!=home.star; } }

        // Same round-trip clock as Travel. Pay for both starts before leaving.
        // A saved 'going' therefore also receipts both warpers and the start energy.
        internal static double WarpBudget(double distance,double speed,double start,double keep,double ratio,
            double leg,double thrust,double sail,out double seconds)
        {
            seconds=2*(distance/speed+ExpeditionSimulation.TransitSeconds(20000,sail,InterplanetaryFlight.Acceleration));
            return 2*((start*speed+keep*distance)*ratio+leg)+thrust*sail;
        }
        private bool WarpTravel()
        {
            var m=worker.mecha;
            bool starting=!going;
            if(!going)
            {
                if(!game.history.TechUnlocked(2904) || !game.history.logisticShipWarpDrive || m.thrusterLevel<3 ||
                    !owner.Owns(home,receiver) || !receiver.warperNecessary || receiver.warperCount<2 ||
                    receiver.workShipCount+receiver.idleShipCount<=0 || receiver.storage==null ||
                    !receiver.storage.Any(s=>s.itemId==item && s.remoteLogic==ELogisticStorage.Demand) ||
                    !manifest.All(o=>o.World==away && o.CanStart(owner)))
                    throw new ProductionSiteUnavailable("warp route changed");
                // Some detached actors lack the three free-mode fields. Charge the
                // base drive prices in that case, never a free or instant jump.
                var drive=game.mainPlayer.mecha;
                double speed=drive.maxWarpSpeed>0 ? drive.maxWarpSpeed : 480000;
                double start=drive.warpStartPowerPerSpeed>0 ? drive.warpStartPowerPerSpeed : 400;
                double keep=drive.warpKeepingPowerPerSpeed>0 ? drive.warpKeepingPowerPerSpeed : 80;
                double distance=(home.uPosition-away.uPosition).magnitude+home.realRadius+away.realRadius;
                double sail=Math.Min(750,m.maxSailSpeed*.75),ratio=m.reactorPowerConsRatio;
                double leg=ExpeditionSimulation.SolidLegOverhead(m.thrustPowerPerAcc,m.walkPower,ratio);
                double seconds;
                double total=WarpBudget(distance,speed,start,keep,ratio,leg,12*m.thrustPowerPerAcc*ratio,sail,out seconds);
                seconds+=2*ExpeditionSimulation.AtmosphereSeconds(m.walkSpeed);
                double ignition=2*start*speed*ratio;
                if(!(seconds>0 && total>ignition && ignition>0 && sail>0 && m.coreEnergyCap>=ignition) ||
                    double.IsInfinity(seconds+total) || receiver.tripRangeShips<=distance ||
                    receiver.CalcTripEnergyCost(distance,game.history.logisticShipSailSpeedModified,true)>receiver.energyMax)
                    throw new ProductionSiteUnavailable("warp beyond range");
                double reserve=ReactorFuel.WorkTarget(m)/3;
                double stock=ReactorFuel.StoredEnergy(m);
                int rods=FuelBudget.Required(total+reserve-stock,LDB.items.Select(1802).HeatValue);
                if(rods>0)
                {
                    // A full reactor of coal can still fall short. Move one stack
                    // back into the bag only when it fits, then reprice the reserve.
                    var chamber=m.reactorStorage;
                    var rod=LDB.items.Select(1802);
                    if(ReactorFuel.Room(chamber,rod)==0)
                    {
                        var g=chamber.grids.LastOrDefault(x=>x.count>0 && x.itemId!=1802 && x.filter==0 &&
                            ReactorFuel.Room(worker.package,LDB.items.Select(x.itemId))>=x.count);
                        if(g.count>0)
                        {
                            ReactorFuel.Transfer(chamber,worker.package,g.itemId,g.count,
                                (count,inc)=>{ int left; chamber.AddItemStacked(g.itemId,count,inc,out left); });
                            rods=FuelBudget.Required(total+reserve-ReactorFuel.StoredEnergy(m),rod.HeatValue);
                        }
                    }
                    if(rods>ReactorFuel.Room(chamber,rod) || rods>RemoteIndustry.Spendable(worker,1802))
                        throw new ProductionSiteUnavailable("warp reactor full or fuel short");
                    ReactorFuel.Transfer(worker.package,chamber,1802,rods,
                        (count,inc)=>worker.TryAddItemToPackage(1802,count,inc,true,0,false));
                    stock=ReactorFuel.StoredEnergy(m);
                }
                if(stock<total+reserve || m.coreEnergy<ignition)
                {
                    if(PauseExpired("warp fuel") || stock<total+reserve && m.coreEnergy>=m.coreEnergyCap*.999)
                        throw new ProductionSiteUnavailable("warp fuel short");
                    Status="왕복 워프 연료 충전 중";
                    checkAt=GameMain.gameTick+60;
                    return false;
                }
                if(RemoteIndustry.Spendable(worker,1210)<4 || m.warpStorage==null ||
                    ReactorFuel.Room(m.warpStorage,LDB.items.Select(1210))<2 ||
                    ReactorFuel.Transfer(worker.package,m.warpStorage,1210,2,
                        (count,inc)=>worker.TryAddItemToPackage(1210,count,inc,true,0,false))!=2 ||
                    !m.UseWarper() || !m.UseWarper()) throw new ProductionSiteUnavailable("warp cells missing");
                EnergyLedger.Pay(m,ignition,4);
                energy=total-ignition;
                transit=Math.Ceiling(seconds*60);
                spent=0; going=true; interrupted=-1;
                QuoteImport();
                ImportLog("warp leave planet="+away.id+" ly="+(distance/2400000).ToString("0.00")+
                    " seconds="+seconds.ToString("0")+" MJ="+(total/1e6).ToString("0")+"/"+(stock/1e6).ToString("0")+
                    " warpers=2 drive="+drive.maxWarpSpeed+"/"+drive.warpStartPowerPerSpeed+"/"+drive.warpKeepingPowerPerSpeed);
            }
            double step=Math.Min(1,transit-spent);
            if(step>0)
            {
                double advanced=step*EnergyLedger.Pay(m,energy*step/transit,4);
                if(advanced>0) interrupted=-1;
                else if(PauseExpired("warp power")) throw new ProductionSiteUnavailable("warp recharge interrupted");
                spent+=advanced;
                if(advanced>0 && starting && !owner.WarpStarted)
                {
                    owner.WarpStarted=true;
                    CompanionNews.Tell("warp.first",0,0,away.id);
                }
                TrackFlight();
            }
            if(Status==null || GameMain.gameTick%60==0)
                Status=away.displayName+" · 워프 왕복 "+(int)(100*spent/transit)+"%";
            if(CompanionNews.Listening) observed=this;
            return spent>=transit;
        }

        private bool Travel()
        {
            // Once airborne only carried fuel is reachable, including split and warp legs.
            if (splitTrip && inbound && transit==0 || spent>0 && GameMain.gameTick%300==0) ReactorFuel.LoadForTravel(worker);
            if(EnemyGround.Active && !going && CompanionConstruction.Recent(home.factory))
                throw new ProductionSiteUnavailable(EnemyGround.TripHold);
            if(owner!=null && transit==0 && !inbound) owner.Balance.Solar(away);
            if(splitTrip) return OreLeg();
            if(StellarTrip) return WarpTravel();
            var mecha=worker.mecha;
            // The core can be fuller or emptier after a fuel stop: ask again at takeoff.
            if (transit==0 || !going && spent==0)
            {
                double limit=mecha.maxSailSpeed*0.75;
                if (limit<=0 || mecha.thrustPowerPerAcc<=0) throw new LocalSupplyNeeded(item);
                double distance=(home.uPosition-away.uPosition).magnitude+home.realRadius+away.realRadius;
                double leg=ExpeditionSimulation.SolidLegOverhead(mecha.thrustPowerPerAcc,mecha.walkPower,mecha.reactorPowerConsRatio);
                double thrust=12*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio;
                double speed=ExpeditionSimulation.ThriftyCruise(distance,limit,InterplanetaryFlight.Acceleration,2,0,2*leg,thrust,
                    mecha.coreEnergy,ReactorFuel.Income(mecha));
                if(!(speed>0)) throw new LocalSupplyNeeded(item);
                transit=Math.Ceiling(120*(ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration)+
                    ExpeditionSimulation.AtmosphereSeconds(mecha.walkSpeed)));
                energy=2*leg+thrust*speed;
                if (!(transit>0 && energy>0) || double.IsInfinity(energy+transit)) throw new LocalSupplyNeeded(item);
            }
            // Quote the site work for fuel only. ReachCollector and SpendCollector debit it on site.
            long siteTicks=0;
            double siteEnergy=collector!=null && !going ? CollectorBudget(mecha,out siteTicks) : 0;
            if (refills<3 && spent==0)
            {
                double stored=ReactorFuel.StoredEnergy(mecha), work=ReactorFuel.WorkTarget(mecha), left=energy*(1-spent/transit)+siteEnergy;
                if (FuelBudget.TripRefill(left,stored,work,spent==0,refills,previous) &&
                    ReactorFuel.Types().Any(p=>ReactorFuel.Routine(p.ID) && ReactorFuel.Room(mecha.reactorStorage,p)>0))
                {
                    previous=stored; refills++;
                    preparation=new AutoBuilder(new Dictionary<int,int>{{Thruster,1}},"원격 수송 연료 보급",FactoryStock.In(home.factory))
                        {ExpeditionEquipment=true,PlannedRoundTripTicks=(long)transit+siteTicks,FuelTrip=TripRods>0 ? this : null};
                    preparation.StartFuelStop(left+work/3);
                    return false;
                }
            }
            if(manifest!=null && !going) QuoteImport();
            if(orbit!=null && !going)
            {
                Left=GameMain.gameTick;
                ImportLog("gas leave planet="+away.id+" count="+orbit.Count+
                    " estimateMinutes="+((transit+siteTicks)/3600d).ToString("0.00")+
                    " siteTicks="+siteTicks+" siteMJ="+(siteEnergy/1e6).ToString("F2")+
                    " totalMJ="+((energy+siteEnergy)/1e6).ToString("F2"));
            }
            if(!going && spent==0)
                Debug.Log("DSP Layout Planner site search: far flight item="+item+" planet="+away.id+
                    " cruise="+((energy-2*ExpeditionSimulation.SolidLegOverhead(mecha.thrustPowerPerAcc,mecha.walkPower,mecha.reactorPowerConsRatio))/
                        Math.Max(1,12*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio)).ToString("0")+"/"+(mecha.maxSailSpeed*.75).ToString("0")+
                    " coreMJ="+(mecha.coreEnergy/1000000).ToString("0")+" needMJ="+(energy/1000000).ToString("0")+
                    " minutes="+(transit/3600).ToString("0.0")+" tick="+GameMain.gameTick+
                    " airSeconds="+(2*ExpeditionSimulation.AtmosphereSeconds(mecha.walkSpeed)).ToString("F1"));
            bool pickup=!paid && !export && branch==null && collector==null && manifest==null &&
                !extraOre && processed==0 && (finishedSource!=null || mine!=null);
            double end=pickup ? Math.Ceiling(transit*.5) : transit;
            double step=Math.Min(1,end-spent);
            if (step>0)
            {
                double advanced=step*EnergyLedger.Pay(mecha,energy*step/transit,4);
                if(advanced>0) interrupted=-1;
                spent+=advanced;
                TrackFlight();
            }
            if (!going || GameMain.gameTick%60==0)
                Status=(away==null ? "" : away.displayName)+" · "+LayoutPlanner.ItemName(item)+" 원격 수송 "+(int)(100*spent/transit)+"%";
            going=true;
            if(CompanionNews.Listening) observed=this;
            return spent>=end;
        }

        // Scope the guard to this buyer and its nested construction bills.
        // A concurrent study, or the courier's own kit, spends no attempts.
        [ThreadStatic] internal static RemoteProject BuyingKit;
        private Dictionary<int,int> attempts,peaks,targets;
        private readonly Dictionary<int,RemoteIndustry.Claim> kitMines=new Dictionary<int,RemoteIndustry.Claim>();
        internal AutoBuilder Receiving;

        // Only useful new parts count. Moving a stack, making surplus or
        // refilling an ore slot cannot reset the counters.
        private void TrackParts(int id,int count,int depth)
        {
            if(depth>12 || count<=0 || id==1003 || id==1004) return;
            var proto=LDB.items.Select(id);
            var r=proto==null ? null : proto.maincraft;
            int slot=r==null ? -1 : Array.IndexOf(r.Results,id);
            if(slot<0 || r.ResultCounts[slot]<=0) return;
            int prior;
            targets.TryGetValue(id,out prior);
            targets[id]=(int)Math.Min(int.MaxValue,(long)prior+count);
            int runs=1+(count-1)/r.ResultCounts[slot];
            for(int k=0;k<r.Items.Length;k++)
                TrackParts(r.Items[k],(int)Math.Min(int.MaxValue,(long)runs*r.ItemCounts[k]),depth+1);
        }

        private void CheckProgress()
        {
            var f=home.factory;
            var have=targets.Keys.ToDictionary(id=>id,id=>(long)worker.package.GetItemCount(id));
            foreach(var b in MallStock.In(f))
                if(have.ContainsKey(b.Item) && FactoryStock.Generation(f,b.Entity)>0)
                    have[b.Item]+=b.PickupCount(f);
            foreach(var part in targets)
            {
                int count=(int)Math.Min(have[part.Key],part.Value);
                if(count<=peaks[part.Key]) continue;
                peaks[part.Key]=count;
                attempts.Clear();
            }
        }

        internal bool SwitchedRoute(int id)
        {
            int n;
            return attempts!=null && attempts.TryGetValue(id,out n) && n>3;
        }

        internal bool ChangeRoute(int id)
        {
            int n;
            if(attempts==null || !attempts.TryGetValue(id,out n) || n<3) return false;
            if(n>3) return true;
            CheckProgress();
            if(!attempts.ContainsKey(id)) return false;
            attempts[id]=4; // announced, no fourth order
            Debug.Log("DSP Layout Planner site search: kit alternate tick="+GameMain.gameTick+
                " item="+Math.Abs(id)+" tries=3 route="+(id==1003 ? "local silicon" : id==1004 ? "titanium reserve" :
                    id==-1003 || id==-1004 ? "independent mine" : id<0 ? "supply line" : "forge or new shop"));
            return true;
        }

        internal void OrderedPart(int id)
        {
            if(attempts==null) return;
            CheckProgress();
            int n;
            attempts.TryGetValue(id,out n);
            attempts[id]=n+1;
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
                    if (preparation!=null)
                    {
                        if(attempts!=null) staging=this;
                        preparation.ResumeAfterExpedition();
                    }
                }
                return;
            }
            if (preparation==null) return;
            var prior=BuyingKit;
            if(attempts!=null) BuyingKit=this;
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
                if(attempts!=null) CheckProgress();
                if (!ChangeRoute(missing.Item) && owner.Exporter(home,missing.Item)!=null && StationSupply.HasOwnedHub(home))
                {
                    equipmentSupply=new StationSupply(missing.Item,missing.Needed,known);
                    OrderedPart(missing.Item);
                }
                else if(SwitchedRoute(missing.Item))
                {
                    // The shortage can belong to a nested builder. Supply it
                    // physically before resuming its original paid order.
                    int ore=missing.Item;
                    int amount=Math.Min(CompanionOre.CourierLimit(ore),missing.Needed);
                    if(ChangeRoute(-ore) || ore==1004 && owner.LiveFirst(ore).Station==0 && owner.CanBranch(ore))
                    {
                        // Reserve a different mine, with its own paid claim. PlaceMine
                        // attaches the branch only after the physical miner exists.
                        RemoteIndustry.Claim reserve;
                        if(!kitMines.TryGetValue(ore,out reserve))
                        {
                            int branchNumber=owner.ReserveBranch(ore);
                            kitMines.Add(ore,reserve=new RemoteIndustry.Claim());
                            equipmentSupply=new RemoteProject(ore,amount,amount,known,Vector3.zero,0,true,0,reserve)
                                { branchKey=ore,branchId=branchNumber,lifeline=true };
                            Debug.Log("DSP Layout Planner site search: kit independent mine tick="+GameMain.gameTick+
                                " item="+ore+" branch="+branchNumber);
                        }
                        else
                        {
                            if(attempts[ore]>=7)
                            {
                                Debug.Log("DSP Layout Planner site search: kit resurvey tick="+GameMain.gameTick+" item="+ore+" tries=3");
                                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(ore)+" 신규 광산 공급 지연 · 경로 재조사");
                            }
                            equipmentSupply=new RemoteProject(ore,amount,amount,known,Vector3.zero,0,true,0,reserve);
                        }
                        attempts[ore]++; // 4 marks the switch, 5..7 are trips to this mine
                    }
                    else
                    {
                        if(ore==1003)
                            equipmentSupply=new AutoBuilder(new Dictionary<int,int>{{ore,worker.package.GetItemCount(ore)+amount}},
                                "물류 기지용 규소 제련",known) { BootstrapSolarPanels=true,ExpeditionEquipment=true };
                        else equipmentSupply=FetchTitanium(owner,home.factory,amount);
                        OrderedPart(-ore);
                    }
                }
                else
                {
                    long shortfall=KitOre(missing.Item);
                    equipmentSupply=new RemoteProject(missing.Item,missing.Needed,
                        Math.Max(missing.Outstanding,shortfall)+YellowOre(missing.Item),known,Vector3.zero,0,true)
                        { panelOre=missing.Item==1003 && kit!=null && kit.ContainsKey(2205) ?
                            (int)Math.Min(shortfall,CompanionOre.CourierLimit(1003)) : 0 };
                    OrderedPart(missing.Item);
                }
                return;
            }
            finally { BuyingKit=prior; }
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
        // only the worker's bag and paid finite lots count for them.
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
            if (gross && id==ore && attempts==null) return count;
            double taken;
            used.TryGetValue(id,out taken);
            bool raw=id==ore || proto.maincraft!=null && Array.IndexOf(proto.maincraft.Items,ore)>=0;
            double held=gross && id==ore ? 0 : worker.package.GetItemCount(id);
            int exclude=0;
            if(Receiving!=null) held+=Receiving.PaidKitOutput(id,out exclude);
            if(!raw) held+=MallStock.CollectableOutside(home.factory,id,exclude);
            else if(attempts!=null)
            {
                var f=home.factory;
                foreach(var b in MallStock.OwnedReserves(f,id))
                    if(b.Entity!=exclude && FactoryStock.FiniteOutput(f,b.Entity,id) &&
                        !AutoBuilder.PickupParked(f,worker,b.Entity,GameMain.gameTick))
                        held+=b.PickupCount(f);
            }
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
                if(going && (!paid || CarryingHome)) return "flight/"+spent;
                return (paid ? "install" : surveyed ? "kit" : "survey")+"/"+orderIndex+"/"+collected+"/"+unpaid;
            }
        }
        internal bool WaitingForShip { get { return freight!=null || equipmentSupply is StationSupply; } }
        internal StationSupply Shipment
        {
            get
            {
                var child=equipmentSupply as RemoteProject;
                if(child!=null) return child.Shipment;
                var station=freight ?? equipmentSupply as StationSupply;
                return station==null ? null : station.Shipment;
            }
        }
        internal AutoBuilder TripBuilder
        {
            get
            {
                var child=equipmentSupply as RemoteProject;
                if(child!=null) return child.TripBuilder;
                var station=freight ?? equipmentSupply as StationSupply;
                return station!=null ? station.TripBuilder : preparation;
            }
        }
        internal long TripWork
        {
            get
            {
                var child=equipmentSupply as RemoteProject;
                if(child!=null) return child.TripWork;
                var station=freight ?? equipmentSupply as StationSupply;
                if(station!=null) return station.TripWork;
                return unchecked(BitConverter.DoubleToInt64Bits(spent)+397*progressAt+orderIndex);
            }
        }
        internal int TripKit()
        {
            var child=equipmentSupply as RemoteProject;
            if(child!=null) return child.TripKit();
            if(kit==null || preparation==null) return item>0 ? worker.package.GetItemCount(item) : 0;
            int total=0;
            foreach(var part in kit) total+=Math.Min(part.Value,worker.package.GetItemCount(part.Key));
            return total;
        }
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
                if(recalled) return !disposed && !Complete;
                return failure==null && !paid && spent<=transit*.25 && !disposed && !Complete && !ready && !(splitTrip && going) && collected==0 && collector==null && orbit==null && manifest==null && branch==null &&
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
                var shipment=Shipment;
                if(shipment!=null) shipment.ShipmentEnded("watchdog");
                failure="출장 준비를 잠시 미뤘어";
                if(awaiting) { owner.Cancel(this); awaiting=false; }
            }
            else if(awaiting && !owner.PendingRemote) owner.Post(this);
            checkAt=GameMain.gameTick;
        }

        public void Tick()
        {
            if (disposed || Complete || GameMain.isPaused) return;
            if(worker!=null && FlightReturn.ForPilot(worker).PayReturn(worker,GameMain.gameTick)) return;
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
            if (failure!=null)
            {
                if(TurnHome()) return;
                if(spent>0) Debug.Log("DSP Layout Planner site search: failed trip home tick="+GameMain.gameTick+
                    " item="+item+" paidTicks="+spent+" cargo="+collected+" reason="+failure);
                throw new ProductionSiteUnavailable(failure);
            }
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
            if(CarryingHome)
            {
                if(Travel())
                {
                    Complete=true;
                    Debug.Log("DSP Layout Planner site search: cargo home tick="+GameMain.gameTick+" item="+item+" n="+collected);
                }
                return;
            }
            if(orbit!=null || manifest!=null)
            {
                try { if(orbit!=null) OrbitTick(); else ImportTick(); }
                catch(ProductionSiteUnavailable e) { if(!(spent>0 && spent<transit)) throw; failure=e.Message; }
                return;
            }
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
                if(inbound)
                {
                    Debug.Log("DSP Layout Planner site search: ore home tick="+GameMain.gameTick+" item="+item+
                        " coreMJ="+(worker.mecha.coreEnergy/1e6).ToString("0")+" forge="+worker.mecha.forge.tasks.Count);
                    if(returnFailure!=null) throw new ProductionSiteUnavailable(returnFailure);
                    Complete=true;
                    return;
                }
                if(splitTrip && returnFailure!=null) { FlyOreHome(); return; }
                progressAt=GameMain.gameTick;
            }
            Request();
        }

        // The real bag is saved by the game, including any ore picked up
        // during this stop. Keep its unpaid flight even for a nested order.
        internal void SaveOreTrip(BlockRecord root)
        {
            if(!splitTrip || !going || Complete || away==null) return;
            var carried=root.Get("carried") ?? root.Add("carried");
            var r=carried.Add("oreLeg",item,requested,batch,away.id);
            WriteOreClock(r);
            SaveTurnReason(r);
            if(inbound) return;
            if(mine!=null) r.Section("oreMine",part=>mine.SaveMine(part.Add("oreMine")));
            if(silicon!=null) r.Section("otherMine",part=>silicon.SaveMine(part.Add("otherMine")));
            if(depot!=null) r.Section("oreDepot",part=>part.Add("oreDepot").Bytes=ConstructionLedger.Write(
                new[]{AutoBuilder.BlockPlan(away.factory,depot,depot[0].lpos,"mine")}));
        }

        private void WriteOreClock(BlockRecord r)
        {
            r.Add("stop",paid ? 1 : 0,inbound ? 1 : 0,collected,loadGoal,siliconGoal,siliconLoad,fromBox,
                depotArm,panelOre,unpaid);
            r.T=new[]{landed,checkAt,progressAt,buildAt};
            r.D=new[]{transit,spent,energy};
            if(returnFailure!=null) r.S=new[]{returnFailure};
        }

        private void ReadOreClock(BlockRecord r)
        {
            var v=r.Get("stop").I;
            paid=v[0]!=0; inbound=v[1]!=0; collected=v[2]; loadGoal=v[3];
            siliconGoal=v[4]; siliconLoad=v[5]; fromBox=v[6]; depotArm=v[7]; panelOre=v[8]; unpaid=v[9];
            landed=r.T[0]; checkAt=r.T[1]; progressAt=r.T[2]; buildAt=r.T[3];
            transit=r.D[0]; spent=r.D[1]; energy=r.D[2];
            if(r.S.Length>0) returnFailure=r.S[0];
            if(!(transit>=spent && spent>=0 && energy>0) || double.IsInfinity(transit+energy) ||
                !inbound && transit<=0 || inbound && paid || collected<0 || collected>loadGoal ||
                siliconLoad<0 || siliconLoad>siliconGoal) throw new System.IO.InvalidDataException("ore flight clock");
            splitTrip=surveyed=going=true;
        }

        internal static RemoteProject LoadOreTrip(BlockRecord root)
        {
            var carried=root.Get("carried");
            var r=carried==null ? null : carried.Get("oreLeg");
            if(r==null) return null;
            try
            {
                var world=GameMain.data.galaxy.PlanetById(r.I[3]);
                var home=AutomationActor.Planet;
                if(world==null || home==null || world==home || world.star!=home.star ||
                    r.I[0]!=1003 && r.I[0]!=1004) return null;
                var job=new RemoteProject(r.I[0],r.I[1],r.I[2],null,Vector3.zero,0,false);
                job.ReadOreClock(r);
                job.away=world;
                if(!job.inbound) try
                {
                    job.mine=RemoteMineSite.LoadMine(world.factory,r.Get("oreMine"));
                    if(job.mine.Entity!=job.site.Miner || job.mine.Item!=job.item)
                        throw new System.IO.InvalidDataException("ore flight mine");
                    if(r.Get("otherMine")!=null) job.silicon=RemoteMineSite.LoadMine(world.factory,r.Get("otherMine"));
                    if(job.silicon==null) job.siliconGoal=job.siliconLoad;
                    if(r.Get("oreDepot")!=null) job.depot=ConstructionLedger.Read(r.Get("oreDepot").Bytes).Single().Parts;
                }
                catch(Exception ex)
                {
                    BlockRecord.Drop("ore work "+ex.Message);
                    job.returnFailure="광산 복구 후 귀환";
                    if(job.paid) job.FlyOreHome();
                }
                return job.RestoreFlight(r);
            }
            catch(Exception ex) { BlockRecord.Drop("ore flight "+ex.Message); return null; }
        }

        internal void SavePendingCargo(BlockRecord root)
        {
            if(splitTrip || !going || !paid || Complete || collected<=0 || !(spent<transit) || site==null) return;
            root.Section("return cargo",part=>SaveCommission(part.Add("carried")));
        }

        internal void SaveCommission(BlockRecord r)
        {
            if(Complete && !lifeline || failure!=null && !(spent>0 && spent<transit)) return;
            if(site==null || away==null || freight!=null || collector!=null || processed!=0 || branch!=null) return;
            var v=r.Add("commission",item,requested,away.id,site.Miner,going ? 1 : 0,paid ? 1 : 0,refills,
                spareShafts,enabled ? 1 : 0,ready ? 1 : 0,quotedPort ? 1 : 0,export ? 1 : 0,batch);
            v.T=new[]{beltQuantity,checkAt,progressAt,buildAt,unpaid};
            v.D=new[]{transit,spent,energy,previous};
            v.Point("inlet",inlet);
            if(EnemyGround.Active && branchId>0 && !attached) v.Add("fogBranch",branchKey);
            if(courierOnly && !lifeline) v.Add("courierOnly");
            if(lifeline) v.Add("pickup",collected,Complete ? 1 : 0);
            else if(collected>0) v.Add("carried",collected,Complete ? 1 : 0);
            SaveTurnReason(v);
            if(mine!=null) mine.SaveMine(v.Add("mine"));
            if(denseOpening) v.Add("denseOpening");
            if(extendOre && ring!=null) v.Add("ringExtension");
            if(ring!=null && site.Ring==null) ring.SaveRing(away.factory,v.Add("ringQuote"));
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
            var pendingBranch=EnemyGround.Active ? v.Get("fogBranch") : null;
            if(pendingBranch!=null && v.I[3]==0 && pendingBranch.I.Length==1 &&
                RemoteIndustry.Current.CanBranch(pendingBranch.I[0])) site=new RemoteIndustry.Claim();
            bool extension=v.Get("ringExtension")!=null;
            if((pickup!=null || EnemyGround.Active || extension) && v.I[3]>0)
                site=RemoteIndustry.Current.SitesFor(pickup!=null ? 1004 : v.I[0]).FirstOrDefault(c=>c.Planet==v.I[2] && c.Miner==v.I[3]);
            if(world==null || site==null || site.Miner!=v.I[3]) return null;
            var p=new RemoteProject(v.I[0],v.I[1],v.I[12],FactoryStock.In(AutomationActor.Planet.factory),
                v.Get("inlet").Point(),v.T[0],pickup!=null || v.Get("courierOnly")!=null,0,
                pickup!=null || EnemyGround.Active || extension ? site : null)
                {away=world,going=v.I[4]!=0,paid=v.I[5]!=0,refills=v.I[6],
                spareShafts=v.I[7],enabled=v.I[8]!=0,ready=v.I[9]!=0,restorePort=v.I[10]!=0,
                export=v.I[11]!=0,checkAt=v.T[1],progressAt=v.T[2],transit=v.D[0],spent=v.D[1],
                energy=v.D[2],previous=v.D[3],Phase=RemoteIndustry.Current.Campaign};
            if(pendingBranch!=null)
            {
                if(site.Miner!=0 || pendingBranch.I.Length!=1 || !p.owner.CanBranch(pendingBranch.I[0])) return null;
                p.branchKey=pendingBranch.I[0]; p.branchId=p.owner.ReserveBranch(p.branchKey);
            }
            if(pickup!=null && pickup.I.Length>=2)
            { p.collected=Math.Max(0,Math.Min(p.batch,pickup.I[0])); p.Complete=pickup.I[1]!=0; }
            var carried=v.Get("carried");
            if(pickup==null && carried!=null && carried.I.Length>0)
            {
                p.collected=Math.Max(0,Math.Min(p.batch,carried.I[0]));
                p.Complete=carried.I.Length>1 && carried.I[1]!=0;
            }
            if(v.T.Length>=5) { p.buildAt=v.T[3]; p.unpaid=(int)v.T[4]; }
            if(v.Get("mine")!=null) p.mine=RemoteMineSite.LoadMine(world.factory,v.Get("mine"));
            if(v.Get("courierOnly")!=null) p.lifeline=false;
            if(p.paid && !p.export && p.mine!=null && p.collected>0) p.surveyed=true;
            foreach(var stop in v.All("fuelStop"))
            {
                if(stop.I.Length<3 || stop.I[2]<=0 || stop.I[2]>600) continue;
                var c=RemoteIndustry.Current.SitesFor(ImportOrder.ClaimKey(stop.I[0])).FirstOrDefault(x=>
                    x.Planet==world.id && x.Miner==stop.I[1] && x.Fuel!=null);
                if(c==null) continue;
                if(p.fuelStops==null) p.fuelStops=new List<ImportOrder>();
                p.fuelStops.Add(new ImportOrder(world,c,stop.I[0]){Refill=true,Rods=stop.I[2]});
            }
            p.denseOpening=v.Get("denseOpening")!=null;
            if(v.Get("ringQuote")!=null && world.factory!=null)
                p.ring=RingPlan.ReadRing(world.factory,site.Port(world.factory,site.Gid),v.Get("ringQuote"));
            if(extension)
            {
                p.ring=site.Ring ?? p.ring;
                if(p.ring==null) return null;
                p.extendOre=p.extraOre=p.surveyed=true;
            }
            if(v.Get("opening")!=null) p.opening=RemoteMineSite.Shaft.LoadOpening(world.factory,
                RemoteOreStation.Lookup(world.factory,site.Station),v.Get("opening"));
            return p.RestoreFlight(v);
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
            if (MuzzleClearance.WaitForGround(remote)) { checkAt=GameMain.gameTick+1; return; }
            if(site!=null && site.Miner>0 && site.Planet==away.id && !site.Matches(remote,false))
            {
                owner.ForgetMine(dedicated>0 ? dedicated : item,site,remote);
                throw new ProductionSiteUnavailable("Removed mine, surveying again");
            }
            if (extendOre)
            {
                site.SurveyedShaft=true;
                if (!ExtensionReady(remote)) throw new ProductionSiteUnavailable("Ore exporter unavailable");
                // The mine fleet stages, checks and recovers a dense plan.
                if(site.Ring!=null) { surveyed=Complete=true; terrain.Dispose(); return; }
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
            if(!lifeline && site.Miner==0 && mine==null && owner.Scaling && dedicated==0 && !extraOre &&
                owner.Campaign.Controller!=null && owner.Campaign.Controller.SupportsSpareMines &&
                (item==1003 || item==1004) && game.history.ItemUnlocked(2201) &&
                (denseOpening || RemoteMineSite.Scarce(home,item,item==1003 ? 840 : 540)))
            {
                denseOpening=true;
                var o=new ImportOrder(away,site,item){New=true,Dense=item==1003 ? 28 : 18};
                bool finished=false;
                terrain.With(away,delegate { finished=RingSurvey(o,null); });
                if(!finished) return;
                denseOpening=mine!=null;
            }
            if(lifeline && site.Miner==0 && mine==null)
            {
                bool finished=false;
                terrain.With(away,delegate { finished=SurveyIndependent(remote,item); });
                if(!finished) return;
                if(mine==null) { checkedWorlds.Add(away.id); away=null; return; }
            }
            terrain.With(away,delegate {
                if(mine==null && site.Matches(remote,false) && (!EnemyGround.Active || GameMain.gameTick>=site.FogUntil))
                    mine=RemoteMineSite.Existing(remote,item,site.Miner);
                if(mine==null && owner.Scaling && site.Miner>0)
                {
                    if(EnemyGround.Active && !going && !paid) return;
                    throw new ProductionSiteUnavailable("Unavailable paid mine");
                }
                if (mine==null) mine=RemoteMineSite.SurveyForOrder(remote,item,owner.Scaling);
            });
            if (mine==null)
            {
                if(EnemyGround.Active && owner.Scaling && site.Miner>0)
                {
                    int key=dedicated>0 ? dedicated : item;
                    long now=GameMain.gameTick;
                    if(site.FogUntil<=now)
                    {
                        site.FogUntil=now+36000;
                        Debug.Log("DSP Layout Planner site search: fog mine paused planet="+away.id+
                            " miner="+site.Miner+" until="+site.FogUntil);
                    }
                    var next=owner.SitesFor(key).FirstOrDefault(c=>{
                        var planet=game.galaxy.PlanetById(c.Planet);
                        return c!=site && c.FogUntil<=now && planet!=null && planet!=home && planet.star==home.star &&
                            RemoteTerrain.Available(planet) && c.Matches(planet.factory,false);
                    });
                    if(next!=null)
                    {
                        site=next; away=game.galaxy.PlanetById(site.Planet);
                        Debug.Log("DSP Layout Planner site search: fog alternate miner="+site.Miner+" planet="+site.Planet);
                        return;
                    }
                    if(key==1011 || !owner.CanBranch(key) || owner.SitesFor(key).Count(c=>c.FogUntil>now)>=2)
                        throw new ProductionSiteUnavailable(EnemyGround.Refusal);
                    branchKey=key; branchId=owner.ReserveBranch(key);
                    site=new RemoteIndustry.Claim();
                    Debug.Log("DSP Layout Planner site search: fog alternate branch="+branchId+" key="+key);
                    return;
                }
                checkedWorlds.Add(away.id); away=null;
                return;
            }
            if(!going && !CanExport() && owner.Scaling && !lifeline && !extraOre && dedicated==0 &&
                owner.Campaign.Controller!=null && !owner.Campaign.Controller.SupportsSpareMines &&
                site.Station==0 && !StationSupply.HasOwnedHub(home) && !PlayerStock.Grown(home.factory) &&
                (item==1004 || item==1003))
            {
                bool quoted=false;
                terrain.With(away,delegate { quoted=QuoteCourier(remote); });
                if(!quoted) return;
                splitTrip=true;
            }
            else if(mineSearch!=null)
            {
                mineSearch.Dispose(); mineSearch=null;
                silicon=null; depot=null; depotArm=0;
            }
            surveyed=true;
            export=!splitTrip && CanExport();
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
                    if(denseOpening && mine.Entity>0 && mine.Bill.Count>0)
                    {
                        var quote=new BlockRecord();
                        mine.SaveMine(quote);
                        node=ConstructionLedger.Read(quote.Bytes).Single().Parts[1];
                    }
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

        // Keep the exporter's only socket free. A second patch feeds a
        // small depot while the worker is away. Its parts retain native
        // RemoteReceipt ownership, so a reload can find it by its live arm.
        private BuildPreview[] depot;
        private RemoteMineSite silicon;
        private int depotArm, loadGoal, siliconGoal, siliconLoad, fromBox;
        private long landed;
        private int panelOre;

        // The bench and the Yellow smelter accept only raw ore. Only a
        // nested solar order actually consumes hand-made silicon ingots.
        private void ForgePanels(double seconds,double flight,double watts)
        {
            if(panelOre<2 || item!=1003 || !inbound) return;
            var m=worker.mecha;
            var forge=m.forge;
            var r=LDB.recipes.Select(59);
            if(forge==null || forge.tasks==null || forge.tasks.Count!=0 || r==null || !r.Handcraft ||
                !game.history.RecipeUnlocked(r.ID) || r.Items.Length!=1 || r.Items[0]!=item || r.ItemCounts[0]!=2 ||
                r.Results.Length!=1 || r.Results[0]!=1105 || r.ResultCounts[0]!=1 || r.TimeSpend<=0 || m.replicateSpeed<=0) return;
            double cycle=r.TimeSpend/(60d*m.replicateSpeed);
            double power=m.replicatePower*m.reactorPowerConsRatio;
            double spare=Math.Min(m.coreEnergy+watts*seconds-flight-8000000,
                ReactorFuel.StoredEnergy(m)-flight-ReactorFuel.WorkTarget(m)/3);
            if(power<=0 || spare<power*cycle || seconds<cycle+2) return;
            int raw=Math.Min(panelOre,Math.Min(collected,worker.package.GetItemCount(item)));
            int count=Math.Min(raw/2,StudyCargo.ParcelRoom(worker,LDB.items.Select(1105)));
            count=Math.Min(count,(int)(Math.Min(seconds-2,spare/power)/cycle));
            if(count>0 && forge.PredictTaskCount(r.ID,count)>=count && forge.AddTask(r.ID,count)!=null)
                Debug.Log("DSP Layout Planner site search: ore forge tick="+GameMain.gameTick+" r=59 n="+count+
                    " seconds="+(count*cycle).ToString("0.0")+" leg="+seconds.ToString("0.0"));
        }

        private StorageComponent OreBox(PlanetFactory f,int arm)
        {
            var sys=f.factorySystem;
            var stock=f.factoryStorage;
            if(sys==null || stock==null || sys.inserterPool==null || stock.storagePool==null ||
                arm<=0 || arm>=sys.inserterCursor || arm>=sys.inserterPool.Length) return null;
            var a=sys.inserterPool[arm];
            if(a.id!=arm || a.filter!=item || a.bidirectional || a.pickTarget<=0 || a.pickTarget>=f.entityCursor ||
                a.insertTarget<=0 || a.insertTarget>=f.entityCursor || a.entityId<=0 || a.entityId>=f.entityCursor ||
                f.entityPool[a.entityId].inserterId!=arm || f.entityPool[a.pickTarget].beltId<=0 ||
                f.entityPool[a.insertTarget].protoId!=2101 || FactoryStock.Foreign(f,a.entityId) ||
                FactoryStock.Foreign(f,a.pickTarget) || FactoryStock.Foreign(f,a.insertTarget)) return null;
            var ps=f.powerSystem;
            int pc=f.entityPool[a.entityId].powerConId;
            if(ps==null || pc<=0 || pc>=ps.consumerCursor || ps.consumerPool[pc].entityId!=a.entityId) return null;
            int net=ps.consumerPool[pc].networkId;
            if(net<=0 || net>=ps.netCursor || ps.netPool[net]==null || ps.netPool[net].generators==null ||
                !ps.netPool[net].generators.Any()) return null;
            int id=f.entityPool[a.insertTarget].storageId;
            if(id<=0 || id>=stock.storageCursor || id>=stock.storagePool.Length) return null;
            for(int slot=0;slot<16;slot++)
            {
                bool output; int peer,port;
                f.ReadObjectConn(a.insertTarget,slot,out output,out peer,out port);
                if(peer!=0 && (output || peer<0 || peer>=f.entityCursor || FactoryStock.Foreign(f,peer))) return null;
            }
            var box=stock.storagePool[id];
            if(box==null || box.id!=id || box.entityId!=a.insertTarget || box.grids==null ||
                box.bans!=Math.Max(0,box.size-(item==1004 ? 16 : 11))) return null;
            foreach(var g in box.grids)
                if(g.filter!=0 || g.count>0 && g.itemId!=item) return null;
            return box;
        }

        private IEnumerable<int> CourierSites(PlanetFactory f)
        {
            var sys=f.factorySystem;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                if((i&31)==0) yield return 0;
                if(OreBox(f,i)!=null) { depotArm=i; break; }
            }
            if(item==1004 && !game.history.TechUnlocked(1414) && away.windStrength>0 &&
                worker.package.GetItemCount(1003)<1056 && owner.Site(1003).Miner==0 && away.runtimeVeinGroups!=null)
            {
                bool found;
                lock(away.veinGroupsLock) found=away.runtimeVeinGroups.Any(g=>g.type==EVeinType.Silicium && g.amount>=1056);
                if(found)
                {
                    yield return 0;
                    silicon=RemoteMineSite.SurveyForOrder(f,1003,true);
                    if(silicon!=null && (silicon.Position-mine.Position).sqrMagnitude<1600) silicon=null;
                }
            }
            if(depotArm>0 || mine.Entity!=0 || !game.history.ItemUnlocked(2101) ||
                !game.history.ItemUnlocked(2011) || !game.history.ItemUnlocked(2001)) yield break;
            var reservedVeins=PlannedVeins(f);
            var groups=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.productId==item && v.amount>0 &&
                v.minerCount==0 && !reservedVeins.Contains(v.id) && (v.pos-mine.Position).sqrMagnitude>2500 &&
                (silicon==null || (v.pos-silicon.Position).sqrMagnitude>2500)).GroupBy(v=>v.groupIndex)
                .OrderByDescending(g=>away.windStrength<=0 && Vector3.Dot(g.First().pos,mine.Position)<0)
                .ThenByDescending(g=>g.Count()).Take(3);
            foreach(var group in groups)
            {
                var choices=new List<MinerSite>();
                var ids=new HashSet<int>(group.Select(v=>v.id));
                foreach(var s in ImportLane.RingBearings(f,item,group.First().pos,null,ids,true))
                {
                    if(s!=null && s.Veins.Length>=3) choices.Add(s);
                    yield return 0;
                }
                foreach(var s in choices.OrderByDescending(o=>o.Veins.Length).ThenByDescending(o=>o.Reserve).Take(24))
                {
                    yield return 0;
                    var part=NaturalPower.Part(Miner,s.Position);
                    part.lrot=part.lrot2=s.Rotation;
                    part.parameters=s.Veins; part.paramCount=s.Veins.Length;
                    if(RemoteMineSite.Reserved(f,s.Position) || !RemoteMineSite.Dry(f,part)) continue;
                    var grid=new BeltSurfaceGrid(away,s.Position,s.Rotation.Forward(),true);
                    int slot;
                    var spur=MiningPlacement.OutputSpur(grid,s.Position,s.Rotation,part.desc.portPoses,
                        i=>i==0,grid.Contains,grid.Contains,out slot);
                    if(spur==null || !grid.Neighbors(spur[0],spur[1])) continue;
                    var tiles=SurfaceSupply.MakeBelt(LDB.items.Select(2001),null,spur,grid);
                    tiles[0].input=part;
                    var forward=(tiles[1].lpos-tiles[0].lpos).normalized;
                    foreach(var line in MallStock.DepotLayouts(away,tiles,forward,LDB.items.Select(2101),
                        new[]{LDB.items.Select(2011)},item,85,180).Take(8))
                    {
                        yield return 0;
                        var plan=new List<BuildPreview>{part};
                        plan.AddRange(line);
                        if(line.Any(p=>!RemoteMineSite.Dry(f,p) || p.desc.isInserter && SorterPlacement.MayBeBuried(f,p)) ||
                            !UnloadedConstruction.StackAllowed(f,line[2],1) || !LandingGround.Fits(f,plan.ToArray())) continue;
                        long load=plan.Sum(p=>p.desc.workEnergyPerTick);
                        bool powered=false;
                        foreach(bool done in RemoteMineSite.ExtendGridSteps(f,s.Position,plan,load,new List<Vector3>(),null,true))
                        {
                            if(done) { powered=true; break; }
                            yield return 0;
                        }
                        if(!powered || plan.Any(p=>!SeparatePower(f,p)) ||
                            !plan.Any(n=>n.desc.isPowerNode && line.Where(p=>p.desc.isInserter).All(a=>
                                (a.lpos-n.lpos).magnitude<n.desc.powerCoverRadius && (a.lpos2-n.lpos).magnitude<n.desc.powerCoverRadius))) continue;
                        depot=plan.ToArray();
                        yield break;
                    }
                }
            }
        }

        private bool QuoteCourier(PlanetFactory f)
        {
            if(mineSearch==null) mineSearch=CourierSites(f).GetEnumerator();
            long stop=System.Diagnostics.Stopwatch.GetTimestamp()+SearchBudget.Ticks(1);
            for(int step=0;step<64;step++)
            {
                if(!mineSearch.MoveNext())
                {
                    mineSearch.Dispose(); mineSearch=null;
                    Debug.Log("DSP Layout Planner site search: ore quote tick="+GameMain.gameTick+" planet="+away.id+
                        " item="+item+" veins="+mine.Veins.Length+" buffer="+(depot==null ? 0 : depot[0].paramCount)+
                        " arm="+depotArm+" silicon="+(silicon==null ? 0 : silicon.Veins.Length)+" demand="+batch);
                    return true;
                }
                if(System.Diagnostics.Stopwatch.GetTimestamp()>=stop) break;
            }
            return false;
        }

        private void InstallDepot(PlanetFactory f)
        {
            var plan=depot;
            depot=null;
            var head=plan[0];
            if(plan.Any(p=>!RemoteMineSite.Dry(f,p) || !SeparatePower(f,p) ||
                !RemoteTerrain.CanPlace(away,p.lpos,p.item.ID) || p.desc.isInserter && !RemoteTerrain.CanPlace(away,p.lpos2,p.item.ID)) ||
                head.parameters.Any(i=>i<=0 || i>=f.veinCursor || f.veinPool[i].id!=i || f.veinPool[i].amount<=0 ||
                    f.veinPool[i].productId!=item || f.veinPool[i].minerCount!=0) ||
                !UnloadedConstruction.StackAllowed(f,plan[3],1) || !LandingGround.Fits(f,plan)) return;
            if(EnemyGround.Active) EnemyGround.Require(f,plan);
            LandingGround.RequireUnpaid(f,plan);
            int prior=0;
            foreach(var p in plan)
            {
                var ghost=UnloadedConstruction.Request(f,p);
                if(p.desc.isInserter) p.objId=RemoteSmelter.PlaceFuelArm(f,worker,p);
                else if(p.desc.isBelt)
                {
                    UnloadedConstruction.FreeSlot(f,prior,0,false);
                    p.objId=RemoteMineSite.Place(f,worker,ghost,id=>f.WriteObjectConn(id,1,false,prior,0));
                }
                else p.objId=RemoteMineSite.Place(f,worker,ghost);
                if(p.objId<=0) throw new ProductionSiteUnavailable("광석 보관함 설치 지연");
                prior=p.objId;
                if(p==head) RemoteMineSite.BindVeins(f,prior,head.parameters);
                if(p.desc.isInserter) depotArm=f.entityPool[prior].inserterId;
                if(p.item.ID==2101)
                {
                    int id=f.entityPool[prior].storageId;
                    var stock=f.factoryStorage;
                    var box=stock==null || stock.storagePool==null || id<=0 || id>=stock.storageCursor ||
                        id>=stock.storagePool.Length ? null : stock.storagePool[id];
                    if(box==null || box.entityId!=prior || box.id!=id) throw new ProductionSiteUnavailable("광석 보관함 확인 필요");
                    box.SetBans(Math.Max(0,box.size-(item==1004 ? 16 : 11)));
                }
            }
            FactoryStock.Changed(f);
            Debug.Log("DSP Layout Planner site search: ore depot tick="+GameMain.gameTick+" item="+item+
                " miner="+head.objId+" veins="+head.paramCount+" parts="+plan.Length+" arm="+depotArm);
        }

        // A refusal at the optional patch cannot strand the main load.
        // Recover only just-issued parts, in reverse order on idle terrain.
        private BuildPreview[] recoverDepot;
        private bool SupplyCourier(long now)
        {
            var f=away.factory;
            var plan=depot;
            int before=f.entityCount;
            try
            {
                if(recoverDepot!=null)
                {
                    var p=recoverDepot.LastOrDefault(x=>x.objId>0);
                    if(p!=null && RemoteTerrain.Idle(away) && !EnemyGround.Active &&
                        ConstructionRecovery.Matches(f,p.objId,p) && !FactoryStock.Foreign(f,p.objId))
                    {
                        if(!LaunchRemote(false)) return true;
                        TakeRingPart(f,p.objId,p.item.ID,item);
                        p.objId=0;
                        progressAt=now;
                        return true;
                    }
                    recoverDepot=null;
                    return false;
                }
                return BuildCourierExtras(now);
            }
            catch(ProductionSiteUnavailable e)
            {
                if(f.entityCount!=before) FactoryStock.Changed(f);
                bool partial=depot==null && plan!=null && plan.Any(p=>p.objId>0);
                recoverDepot=partial ? plan : null;
                silicon=null; depot=null; depotArm=0; buildAt=0; unpaid=0; droneDeadline=0;
                Debug.Log("DSP Layout Planner site search: ore fallback tick="+now+" item="+item+
                    " recover="+partial+" reason="+e.Message);
                return partial;
            }
        }

        private bool BuildCourierExtras(long now)
        {
            if(silicon!=null && silicon.Bill.Count>0)
            {
                var claim=owner.Site(1003);
                if(claim.Miner!=silicon.Entity || silicon.Bill.Any(p=>worker.package.GetItemCount(p.Key)<p.Value))
                { silicon=null; return true; }
                if(!LaunchRemote(false)) return true;
                terrain.With(away,delegate {
                    try { silicon.Build(worker); }
                    finally
                    {
                        if(silicon.Entity>0)
                        {
                            claim.Planet=away.id; claim.Miner=silicon.Entity; claim.MineAt=silicon.Position;
                            FactoryStock.Changed(away.factory);
                        }
                    }
                });
                progressAt=now;
                return true;
            }
            if(depot==null) return false;
            if(depot.GroupBy(p=>p.item.ID).Any(g=>worker.package.GetItemCount(g.Key)<g.Count()))
            { depot=null; return false; }
            if(!FlyParts(depot.Length,now)) return true;
            buildAt=0;
            terrain.With(away,delegate {InstallDepot(away.factory);});
            progressAt=now;
            return true;
        }

        private void CourierLoad()
        {
            var bag=worker.package;
            long now=GameMain.gameTick;
            var proto=LDB.items.Select(item);
            if(landed==0)
            {
                landed=now;
                // The machines that wait for this ore are built by hand from a dozen kinds of parts.
                // With four free slots every one of them was refused.
                int spare=game.history.TechUnlocked(1414) ? 10 : 16;
                int room=Math.Max(0,ReactorFuel.Room(bag,proto)-spare*proto.StackSize);
                int target=batch;
                if(item==1004)
                {
                    if(!game.history.TechUnlocked(1414))
                        target=Math.Max(batch,Math.Max(0,2352-bag.GetItemCount(item)));
                    else if(game.history.TechUnlocked(1605))
                        target=(int)Math.Max(batch,Math.Min(2400,YellowOre(item)));
                }
                // The open order has asked for all it needs. More would fill the bag of the next flight.
                else if(!game.history.TechUnlocked(1414) && batch<1056 && !(RemoteIndustry.Current!=null &&
                    RemoteIndustry.Current.Campaign.Controller!=null && RemoteIndustry.Current.Campaign.Controller.StationFirst()))
                    target+=1056;
                loadGoal=Math.Min(target,Math.Max(room,Math.Min(batch,RemoteProcurement.CargoRoom(worker,item,2))));
                if(silicon!=null && silicon.Entity>0)
                    siliconGoal=Math.Min(Math.Max(0,1116-bag.GetItemCount(1003)),Math.Max(0,
                        ReactorFuel.Room(bag,LDB.items.Select(1003))-(spare+(loadGoal+proto.StackSize-1)/proto.StackSize)*LDB.items.Select(1003).StackSize));
                if(loadGoal<=0) throw new ProductionSiteUnavailable("원격 화물을 받을 동료 가방 공간이 부족합니다.");
            }
            int limit=Math.Min(loadGoal-collected,ReactorFuel.Room(bag,proto));
            if(limit<=0 && collected==0) throw new ProductionSiteUnavailable("원격 화물을 받을 동료 가방 공간이 부족합니다.");
            int count=mine.Collect(worker,limit);
            var box=OreBox(away.factory,depotArm);
            if(box!=null && count<limit)
            {
                int extra=MallStock.Transfer(box,bag,item,Math.Min(limit-count,box.GetItemCount(item)));
                count+=extra; fromBox+=extra;
            }
            collected+=count;
            int other=silicon!=null && siliconLoad<siliconGoal ? silicon.Collect(worker,siliconGoal-siliconLoad) : 0;
            siliconLoad+=other;
            if(count+other>0) progressAt=now;
            Status=away.displayName+" · "+LayoutPlanner.ItemName(item)+" 채굴기 입고 "+collected+"/"+loadGoal;
            if(collected>=loadGoal && siliconLoad>=siliconGoal || limit<=count && collected<loadGoal ||
                collected>0 && now-progressAt>=(away.windStrength>0 ? 1800 : 1800+(long)(60*Math.Abs(away.rotationPeriod))) ||
                collected>0 && now-landed>=54000) FlyOreHome();
        }

        private void Load()
        {
            if(splitTrip) { CourierLoad(); return; }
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
            if(lifeline && Complete) PlanetaryFreight.BlockWorks.Log("lifeline trip loaded item="+item+" n="+collected);
            if(Complete && spent<transit)
            {
                ready=true;
                Complete=false;
                checkAt=GameMain.gameTick+1;
                Debug.Log("DSP Layout Planner site search: cargo return tick="+GameMain.gameTick+" item="+item+
                    " n="+collected+" ticks="+(long)(transit-spent));
            }
        }

        // Invoked only on the main thread. Bubble expected failures back to
        // the planner so the normal worksite recovery policy can retry.
        internal void Apply()
        {
            awaiting=false;
            if (disposed || Complete || RemoteIndustry.Current!=owner || worker.factory!=home.factory ||
                home!=AutomationActor.Planet || away==null || away.star!=home.star && !StellarTrip ||
                game.galaxy.PlanetById(away.id)!=away) { failure="원격 작업 행성의 상태가 변경됐습니다."; return; }
            if(CompanionConstruction.WaitAfterLoss(away.factory,GameMain.gameTick))
            {
                if(PauseExpired("attacks")) return;
                interruptedProgress=progressAt=GameMain.gameTick;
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
                if(collector==null && MuzzleClearance.WaitForGround(away.factory)) { checkAt=GameMain.gameTick+1; return; }
                if (portSurvey!=null) { QuotePort(); return; }
                if(splitTrip && !terrain.Prepare(away,false))
                {
                    checkAt=GameMain.gameTick+1;
                    if(PauseExpired("courier terrain")) { returnFailure=failure; failure=null; FlyOreHome(); }
                    return;
                }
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
                    if(!LaunchRemote(true)) return;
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
                if(splitTrip && collected>0 && now-progressAt>wait) { FlyOreHome(); return; }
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
                    if(ring!=null)
                    {
                        terrain.With(away,delegate {
                            var order=new ImportOrder(away,site,item);
                            ready=!WorkRing(order,site.Port(away.factory,site.Gid));
                        });
                        if(ready) { FactoryStock.Changed(home.factory); terrain.Dispose(); }
                        return;
                    }
                    if (shaft.Bill.Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value)) { ResetTrip(); return; }
                    if(EnemyGround.Active) shaft.CheckGround();
                    if (!LaunchRemote(false)) return;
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
                    if(EnemyGround.Active) mine.CheckGround();
                    if (!LaunchRemote(false)) return;
                    PlaceMine();
                    return;
                }
                if (export && !quotedPort) { QuotePort(); return; }
                if (!export)
                {
                    if(dedicated>0 || extraOre || owner.Scaling && smeltAfterStation>0) throw new ProductionSiteUnavailable("개척 공장 전용 수출 기지 부지를 확인합니다.");
                    if(splitTrip && SupplyCourier(now)) return;
                    Load();
                    return;
                }
                if (port.Bill.Count>0)
                {
                    if(EnemyGround.Active) CheckPortGround(away.factory);
                    if (!LaunchRemote(false)) return;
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
            catch (ProductionSiteUnavailable e)
            {
                if(splitTrip && paid)
                {
                    returnFailure=e.Message;
                    FlyOreHome();
                }
                else failure=e.Message;
            }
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
            if(!disposed && worker!=null && spent>0 && spent<transit) TrackFlight();
            disposed=true;
            if(worker!=null) FlightReturn.ForPilot(worker).DropJob(this);
            if (observed==this) observed=null;
            if(owner.Campaign!=null && owner.Campaign.Controller!=null && owner.Campaign.Controller.OreCourier==this)
                owner.Campaign.Controller.OreCourier=null;
            if (staging==this) staging=null;
            owner.Cancel(this);
            if(mineSearch!=null) mineSearch.Dispose();
            if(fuelSearch!=null) fuelSearch.Dispose();
            if(warpSearch!=null) warpSearch.Dispose();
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
        internal int Furnaces;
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
                owner.FindStation(Key,dock)==Site && RemoteIndustry.MineConsumers(f,Site,dock,Ore).Contains(Anchor);
        }
        internal bool New,Branch,Opened,Done,WarpRepair;
        internal int Ships;
        internal int Dense,Limit;
        // The search on site found neither a free vein nor room for one more miner.
        internal bool Empty;
        internal int Places,Routed,Best,Coverage,SearchSteps=80000;
        internal string Why="";
        internal static bool CanWiden(PlanetData world,RemoteIndustry.Claim c,int ore)
        {
            if(!PoweredWorld(world) || !RemoteTerrain.Available(world) || c==null || world.factory==null ||
                world.factory.veinPool==null || world.factory.powerSystem==null || !c.Matches(world.factory,true) ||
                !c.Matches(world.factory,false) || c.Mills.Count!=0 || c.Assembly!=null) return false;
            var s=c.Port(world.factory,c.Gid);
            return s!=null && s.slots!=null && s.storage!=null && s.storage.Length>0 &&
                s.storage.Skip(1).All(z=>z.itemId==0) && RemoteIndustry.Current.FindStation(ClaimKey(ore),s)==c &&
                RemoteIndustry.Supplying(world.factory,c,ore) && (RemoteOreStation.Connected(world.factory,ore,c.Miner,c.Station) ||
                    (c.Ring!=null && c.Ring.Started || world.factory.factorySystem.minerPool[world.factory.entityPool[c.Miner].minerId].veinCount==0) &&
                    RemoteIndustry.FeedsPort(world.factory,world.factory.factorySystem.minerPool[world.factory.entityPool[c.Miner].minerId],s));
        }
        internal static int ClaimKey(int ore) { return ore==1001 ? 1101 : ore==1002 ? 1104 : ore; }
        internal int Key { get { return ClaimKey(Ore); } }
        internal static bool PoweredWorld(PlanetData world)
        {
            return world!=null && (world.windStrength>0 || world.luminosity>0 &&
                GameMain.history.ItemUnlocked(2205) && GameMain.history.ItemUnlocked(2201));
        }
        internal static bool WarpDeposit(PlanetFactory f,RemoteIndustry.Claim site,int ore)
        {
            if(!site.Matches(f,false)) return false;
            var m=f.factorySystem.minerPool[f.entityPool[site.Miner].minerId];
            if(ore==1116) return f.planet.waterItemId==ore && m.type==EMinerType.Water;
            return m.veins!=null && f.veinPool!=null && m.veins.Take(m.veinCount).Any(id=>id>0 &&
                id<f.veinCursor && f.veinPool[id].id==id && f.veinPool[id].amount>0 && f.veinPool[id].productId==ore);
        }
        internal bool CanStart(RemoteIndustry owner)
        {
            if(Ore==1112) return RemoteTerrain.Available(World) && World.factory!=null &&
                World.windStrength>0 && !CompanionConstruction.Recent(World.factory);
            if(WarpRepair)
            {
                if(!PoweredWorld(World) || !RemoteTerrain.Available(World) || Site.WarpLane==null ||
                    !WarpDeposit(World.factory,Site,Ore)) return false;
                var buyer=Site.Port(World.factory,Site.Gid);
                return buyer!=null && owner.FindStation(Key,buyer)==Site && Site.WarpLane.CanMend(buyer,Ore);
            }
            if(Refill)
            {
                if(!RemoteTerrain.Available(World) || Site.Fuel==null || Site.Fuel.Store(World.factory)==null) return false;
                var port=Site.Port(World.factory,Site.Gid);
                return port!=null && Site.Matches(World.factory,false) && owner.FindStation(Key,port)==Site;
            }
            if(Repair>0) return PoweredWorld(World) && RemoteTerrain.Available(World) && Repairable(owner) &&
                Gap(World.factory,Anchor,owner)>0;
            if(!New) return Dense>0 ? CanWiden(World,Site,Ore) : Valid(World,Site,Ore);
            if(!RemoteTerrain.Available(World) || !PoweredWorld(World) || Site.Mills.Count>0 || Site.Assembly!=null)
                return false;
            if(Site.Miner==0)
            {
                var first=owner.LiveFirst(Key);
                if(first.Miner==0 && Branch) { Branch=false; Site=first; }
                return Site.Station==0 && (Branch ? owner.CanBranch(Key) : first==Site);
            }
            if(!owner.SitesFor(Key).Contains(Site) || !Site.Matches(World.factory,false)) return false;
            if(AutomationActor.Planet!=null && World.star!=AutomationActor.Planet.star)
            {
                if(!WarpDeposit(World.factory,Site,Ore) || FactoryStock.Foreign(World.factory,Site.Miner)) return false;
                var p=Site.Port(World.factory,Site.Gid);
                if(Site.Station>0 && (p==null || p.storage==null || p.storage.Length==0 ||
                    p.storage[0].remoteLogic!=ELogisticStorage.None || FactoryStock.Foreign(World.factory,Site.Station) ||
                    Site.WarpLane!=null && !Site.WarpLane.CanResume(p,Ore))) return false;
            }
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
        // Each occupied meridian requires another approach. The existing orbit record
        // stores remaining flight ticks plus one launch, and the next allowed tick.
        private int ArcTicks(int index,Vector3 pos,double speed,out double arc)
        {
            arc=index==0 ? 0 : Vector3.Angle(orbit.Sites[index-1],pos)*Math.PI/180*pos.magnitude;
            return (int)Math.Ceiling(60*arc/speed);
        }
        private double ArcWatts(Mecha m,double speed)
        {
            return (3.5*Math.Sqrt(away.realRadius)*m.thrustPowerPerAcc+
                1.5625*m.walkPower*Math.Max(1,speed/6))*m.reactorPowerConsRatio;
        }
        private double CollectorBudget(Mecha m,out long ticks)
        {
            int count=orbit==null ? 1 : orbit.Count-orderIndex;
            long flight=0;
            double speed=2.5*m.walkSpeed,arc;
            if(!(speed>0)) throw new ProductionSiteUnavailable("궤도 채집기 비행 속도 확인");
            if(orbit!=null)
                for(int i=orderIndex;i<orbit.Count;i++) flight+=ArcTicks(i,orbit.Sites[i],speed,out arc);
            ticks=flight+count*ConstructionRecovery.SinglePartTicks();
            return count*ConstructionRecovery.CollectorCost(m,away)+flight*ArcWatts(m,speed)/60;
        }
        private bool ReachCollector(Vector3 pos)
        {
            long now=GameMain.gameTick;
            if(now<buildAt) return false;
            var m=worker.mecha;
            double speed=2.5*m.walkSpeed;
            if(speed<=0) throw new ProductionSiteUnavailable("궤도 채집기 비행 속도 확인");
            if(buildAt==0)
            {
                double arc;
                unpaid=1+ArcTicks(orderIndex,pos,speed,out arc);
                progressAt=buildAt=now;
                if(arc>0) ImportLog("gas approach metres="+(int)arc+" ticks="+(unpaid-1));
            }
            if(unpaid==0) { buildAt=0; return true; }
            if(unpaid==1)
            {
                if(!LaunchRemote(true)) return false;
                unpaid=0;
                buildAt=checkAt=now+ConstructionRecovery.SinglePartTicks();
                return false;
            }
            double watts=ArcWatts(m,speed);
            int ticks=Math.Min(60,unpaid-1);
            if(m.coreEnergy<watts*ticks/60) return WaitForLaunch("궤도 채집기 비행 동력 대기");
            // One second of movement on passive charge must not buy a new minute.
            if(LaunchFuel(m)) droneDeadline=0;
            EnergyLedger.Pay(m,watts*ticks/60,4);
            unpaid-=ticks;
            progressAt=now;
            buildAt=checkAt=now+ticks;
            return false;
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
                buildAt=0; unpaid=0;
                orbit.Sites.RemoveAt(orderIndex);
                ImportLog("gas occupied planet="+away.id);
                if(orderIndex>=orbit.Count) Complete=true;
                return;
            }
            if(!RemoteGas.CanBuild(f,pos) || f.index>=stats.Length || stats[f.index]==null)
                throw new ProductionSiteUnavailable("gas equator changed");
            if(!ReachCollector(pos)) return;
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
        private bool repairPlaced;
        internal bool InterruptedRepair { get { return !repairPlaced && failure!="no repair field" && failure!="no mill power site"; } }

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
            if(manifest!=null && manifest[0].Dense>0)
                return Turbines(ImportStationPower.MinimumCharge(LDB.items.Select(2104).prefabDesc));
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
            if(StellarTrip && !going)
            {
                // The last four warpers come from the dedicated buyer, after
                // collecting the construction kit. Count that slot here only.
                var cargo=bill.Where(p=>p.Value>0).ToDictionary(p=>p.Key,p=>p.Value);
                cargo[1210]=4;
                if(!StudyCargo.Fits(worker,cargo))
                {
                    RoomWanted=Math.Min(16,StudyCargo.FreeSlots(worker.package)+1);
                    return false;
                }
            }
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
            if(StellarTrip && manifest[0].WarpRepair)
                parts=new Dictionary<int,int>{{Thruster,1},{2001,Math.Max(1,manifest[0].Site.WarpLane.Gaps)}};
            else if(StellarTrip && item==1116)
            {
                parts.Remove(Miner);
                if(manifest[0].Site.Miner==0) parts[2306]=1;
                parts[2001]=64;
                parts[2201]=2;
                parts[Generator]=Turbines(LDB.items.Select(2306).prefabDesc.workEnergyPerTick)+1;
            }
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
            if(StellarTrip && !going) rods+=6;
            if(rods>0) parts[1802]=rods;
            int mills=manifest.Sum(o=>o.Furnaces);
            if(mills>0)
            {
                AddToMineKit(parts,2302,mills);
                AddToMineKit(parts,2011,2*mills);
                AddToMineKit(parts,2201,mills);
                AddToMineKit(parts,2001,30*mills);
                AddToMineKit(parts,Generator,Turbines(FurnaceLoad())*mills);
            }
            return parts;
        }
        private static void AddToMineKit(Dictionary<int,int> parts,int id,int n)
        {
            int prior;
            parts.TryGetValue(id,out prior);
            parts[id]=prior+n;
        }
        internal static long FurnaceLoad()
        {
            return LDB.items.Select(2302).prefabDesc.workEnergyPerTick+2*LDB.items.Select(2011).prefabDesc.workEnergyPerTick;
        }
        internal static bool ClearMinePower(PlanetFactory f,BuildPreview part)
        {
            return SeparatePower(f,part);
        }
        private Dictionary<int,int> MineBill()
        {
            if(manifest[0].Ore==1112)
            {
                if(diamond!=null && diamond.Next>0)
                {
                    var remaining=diamond.Remaining();
                    remaining[Thruster]=1;
                    return remaining;
                }
                return new Dictionary<int,int>{{Thruster,1},{2104,1},{2201,1},{2001,48},{2302,3},{2011,6},
                    {2203,Turbines(3*FurnaceLoad())}};
            }
            if(manifest[0].Refill) return new Dictionary<int,int>{{Thruster,1}};
            if(manifest[0].Repair>0)
                return new Dictionary<int,int>{{Thruster,1},{2201,1},{Generator,manifest[0].Repair}};
            int n=manifest.Count(o=>!o.Refill);
            int homeShips=HomeTarget==0 ? 0 : Math.Max(0,HomeTarget-receiver.idleShipCount-receiver.workShipCount);
            var dense=manifest[0];
            if(dense.Dense>0)
            {
                var selected=dense.Site.Ring ?? (dense.New ? null : ring);
                if(selected!=null)
                {
                    var pending=selected.Lines.SelectMany(l=>l.Remaining).Concat(selected.Power).GroupBy(p=>p.item.ID)
                        .ToDictionary(g=>g.Key,g=>g.Count());
                    pending[Thruster]=1;
                    var station=dense.Site.Port(away.factory,dense.Site.Gid);
                    int carry=homeShips+Math.Max(0,dense.Ships-(station==null ? 0 : station.idleShipCount+station.workShipCount));
                    if(carry>0) pending[5002]=carry;
                    return pending;
                }
                var dock=dense.Site.Port(away.factory,dense.Site.Gid);
                int ships=Math.Max(0,dense.Ships-(dock==null ? 0 : dock.idleShipCount+dock.workShipCount));
                int miners=dense.Limit+(dense.New && dense.Site.Miner==0 ? 1 : 0);
                int unit=Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
                var bill=new Dictionary<int,int>{{Thruster,1},{Miner,miners},{2201,miners+6},
                    {2001,64*(miners+(dense.New ? 0 : 2))},{5002,ships+homeShips},
                    {Generator,(miners+(dense.New ? 0 : 4))*unit+(ships>0 && (dock==null ||
                        MinerGrid(away.factory,dock.entityId)==0) ? ChargingFieldSize() : 0)}};
                if(bill[5002]==0) bill.Remove(5002);
                if(dense.New && dense.Site.Station==0)
                {
                    bill[2104]=1;
                    if(dense.Site.Miner>0) bill[2001]+=64;
                }
                return bill;
            }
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
            if(ring!=null) pieces+=ring.Belts.Count+ring.Miners.Count+ring.WindIds.Count;
            double minutes=(transit+DroneTicks*pieces)/3600;
            double gain=manifest[0].Ore==1112 ? 0 : manifest.Sum(o=>Math.Min(o.Dense>0 ? 30d*game.history.miningSpeedScale*
                (ring==null ? o.Dense : ring.Contacts-(ring.Later==null ? 0 : ring.Later.Lines.Sum(l=>l.Contacts))) : 90*(AddMiners+(o.New ? 1 : 0)),
                60d*(o.Refill || o.Repair>0 ? 0 : o.Dense>0 ? o.Ships+receiver.idleShipCount+receiver.workShipCount :
                    o.Ships>0 ? o.Ships : receiver.idleShipCount+receiver.workShipCount)*game.history.logisticShipCarries/Math.Max(1,FreightNetwork.FlightSeconds(home,away,receiver,o.Ore,game.history))));
            ImportLog("leave planet="+away.id+" ores="+string.Join(",",manifest.Select(o=>o.Ore))+
                " estimateMinutes="+minutes.ToString("0.0")+" orePM="+(int)gain+" gainPerMinute="+(int)(gain/minutes));
            Left=GameMain.gameTick;
        }
        internal void SaveOrbit(BlockRecord r)
        {
            r.I=new[]{orderIndex,going ? 1 : 0,paid ? 1 : 0,refills,Complete ? 1 : 0};
            SaveTurnReason(r);
            r.T=new[]{Left,checkAt,progressAt,buildAt,unpaid};
            r.D=new[]{transit,spent,energy,previous};
        }
        internal static RemoteProject LoadOrbit(PlanetaryFreight.BlockWorks b,OrbitalOrder load,StationComponent port,BlockRecord r)
        {
            if(port==null || load.World==null || !load.Intact(AutomationActor.Planet))
                throw new System.IO.InvalidDataException("collector receipts");
            return new RemoteProject(b,load,port) { ready=r.I[2]!=0 && r.D[1]<r.D[0],orderIndex=r.I[0],going=r.I[1]!=0,paid=r.I[2]!=0,
                refills=r.I[3],Complete=r.I[4]!=0,Left=r.T[0],checkAt=r.T[1],progressAt=r.T[2],
                buildAt=r.T[3],unpaid=(int)r.T[4],transit=r.D[0],spent=r.D[1],energy=r.D[2],previous=r.D[3] }.RestoreFlight(r);
        }
        internal bool QuotingRing;
        internal bool RingQuoted { get { return ring!=null; } }
        // Do not strand an unfinished ring or fill the slots reserved for
        // returning dismantled equipment with an optional smelter kit.
        internal bool RoomForMills(Dictionary<int,int> bill)
        {
            return ring==null ? StudyCargo.Fits(worker,bill) :
                ring.Later==null && ring.FitsTrip(worker,bill,away.factory,manifest[0].Ore);
        }
        internal Dictionary<int,int> StageBill(Func<Dictionary<int,int>,bool> ready)
        {
            var o=manifest[0];
            var dock=o.Site.Port(away.factory,o.Site.Gid);
            if(dock==null) throw new ProductionSiteUnavailable("dense dock lost");
            int homeCount=receiver.workShipCount+receiver.idleShipCount;
            int standing=dock.workShipCount+dock.idleShipCount;
            double flight=FreightNetwork.FlightSeconds(home,away,receiver,o.Ore,game.history);
            int field=1+Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
            int maximum=o.Ships,homeMax=Math.Max(HomeTarget,homeCount);
            for(;;)
            {
                int target=Math.Max(1,ring.Contacts-(ring.Later==null ? 0 : ring.Later.Lines.Sum(l=>l.Contacts)));
                int needed=Math.Max(1,StationSupply.ShipsNeeded(30d*game.history.miningSpeedScale*target,flight,
                    game.history.logisticShipCarries,.8));
                int local=Math.Max(homeCount,Math.Min(homeMax,needed-standing));
                HomeTarget=local>homeCount ? local : 0;
                o.Ships=Math.Max(standing,Math.Min(maximum,needed-local));
                var bill=ManifestBill();
                bool room=ring.FitsTrip(worker,bill,away.factory,o.Ore);
                bool cut=!(room && ready(bill.Where(x=>x.Key!=Thruster).ToDictionary(x=>x.Key,x=>x.Value))) && ring.Shorten(field);
                if(cut)
                {
                    // The old turbines leave in this very stage. What stays has to carry everybody without the later field.
                    var f=away.factory;
                    string dim=GridAfter(f,dock,RemoteIndustry.PaidMiners(f,o.Site,dock,o.Ore).Concat(new[]{dock.entityId})
                        .Select(i=>MinerGrid(f,i)),ring.WindIds.Concat(ring.Miners),ring.Power,ring.Lines,o.Ships>0);
                    if(dim!=null)
                    {
                        ring.Lengthen(field); cut=false;
                        ImportLog("dense stage kept whole planet="+away.id+" "+dim);
                    }
                }
                if(!cut)
                {
                    if(!room) throw new ProductionSiteUnavailable("dense stage room");
                    QuotingRing=false;
                    ImportLog("dense kit planet="+away.id+" stage="+ring.Stage+" contacts="+target+" ships="+(local+o.Ships)+
                        " needed="+needed+" parts="+string.Join(",",bill.Select(x=>x.Key+"x"+x.Value)));
                    return bill;
                }
            }
        }
        internal void SaveImport(BlockRecord r)
        {
            SaveTurnReason(r);
            if(QuotingRing) r.Add("pricing");
            if(manifest[0].Ore==1112)
            {
                var route=r.Add("diamondPort",receiver.id,receiver.gid);
                if(diamond!=null && diamond.Parts!=null)
                    route.Section("Diamond plan",piece=>diamond.Save(away.factory,piece.Add("layout")));
            }
            if(StellarTrip && receiver!=null) r.Add("warpReceiver",receiver.id,receiver.gid);
            if(StellarTrip && manifest[0].WarpRepair) r.Add("warpRepair");
            r.I=new[]{orderIndex,extraCount,beltCount,going ? 1 : 0,paid ? 1 : 0,refills,Complete ? 1 : 0,HomeTarget};
            r.T=new[]{Left,checkAt,progressAt,firstOreAt,surveyAt,buildAt,unpaid};
            r.D=new[]{transit,spent,energy,previous};
            foreach(var o in manifest)
                r.Add("order",o.World.id,o.Ore,o.Site.Miner,o.New ? 1 : 0,o.Branch ? 1 : 0,
                    o.Opened ? 1 : 0,o.Done ? 1 : 0,o.Ships,o.Repair,o.Anchor,o.Rods,
                    o.Refill ? 1 : 0,o.Backup ? 1 : 0,o.SharedGrid ? 1 : 0,o.FuelOnly ? 1 : 0,o.Dense,o.Limit,o.Furnaces);
            if(ring!=null && manifest[0].Site.Ring==null) ring.SaveRing(away.factory,r.Add("ringQuote"));
            if(repairPlaced) r.Add("repairPlaced");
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
                var c=v.I[1]==1112 ? new RemoteIndustry.Claim() : v.I[2]==0 ? (v.I[4]!=0 ? new RemoteIndustry.Claim() : owner.Site(ImportOrder.ClaimKey(v.I[1]))) :
                    owner.SitesFor(ImportOrder.ClaimKey(v.I[1])).FirstOrDefault(x=>x.Miner==v.I[2] && x.Planet==p.id);
                    if(c==null) throw new System.IO.InvalidDataException("missing mine claim");
                jobs.Add(new ImportOrder(p,c,v.I[1]) {New=v.I[3]!=0,Branch=v.I[4]!=0,Opened=v.I[5]!=0,Done=v.I[6]!=0,Ships=v.I.Length>7 ? v.I[7] : 10,
                    Repair=v.I.Length>9 ? v.I[8] : 0,Anchor=v.I.Length>9 ? v.I[9] : 0,
                    Rods=v.I.Length>=14 && v.I[10]>=0 && v.I[10]<=600 ? v.I[10] : 0,
                    Refill=v.I.Length>=14 && v.I[11]!=0,Backup=v.I.Length>=14 && v.I[12]!=0,
                    SharedGrid=v.I.Length>=14 && v.I[13]!=0,FuelOnly=v.I.Length>=15 && v.I[14]!=0,
                    Furnaces=v.I.Length>17 ? Math.Max(0,Math.Min(4,v.I[17])) : 0,
                    Dense=v.I.Length>=17 ? Math.Max(0,v.I[15]) : 0,Limit=v.I.Length>=17 ? Math.Max(1,Math.Min(11,v.I[16])) : 0});
            }
            var route=r.Get("diamondPort");
            if(jobs[0].Ore==1112)
            {
                h=route==null || route.I.Length!=2 ? null : AutomationActor.Planet.factory.transport.GetStationComponent(route.I[0]);
                if(h==null || h.gid!=route.I[1]) throw new System.IO.InvalidDataException("missing Diamond berth");
            }
            var warp=r.Get("warpReceiver");
            if(warp!=null && jobs.Count==1) jobs[0].WarpRepair=r.Get("warpRepair")!=null;
            if(warp!=null && (warp.I.Length!=2 || h==null || h.id!=warp.I[0] || h.gid!=warp.I[1]))
                throw new System.IO.InvalidDataException("missing warp receiver");
            var trip=new RemoteProject(b,jobs,h) {HomeTarget=r.I.Length>7 ? r.I[7] : 0,orderIndex=r.I[0],extraCount=r.I[1],beltCount=r.I[2],
                going=r.I[3]!=0,paid=r.I[4]!=0,refills=r.I[5],Complete=r.I[6]!=0,
                Left=r.T[0],checkAt=r.T[1],progressAt=r.T[2],firstOreAt=r.T[3],surveyAt=r.T[4],
                buildAt=r.T.Length>=7 ? r.T[5] : 0,unpaid=r.T.Length>=7 ? (int)r.T[6] : 0,
                transit=r.D[0],spent=r.D[1],energy=r.D[2],previous=r.D[3]};
            if(route!=null && route.Get("layout")!=null) trip.diamond=RemoteSmelter.DiamondRow.Read(route.Get("layout"));
            // A fresh furnace survey can have a different part count. Never
            // carry over the unpaid suffix of a layout we did not restore.
            if(trip.orderIndex>=0 && trip.orderIndex<jobs.Count && jobs[trip.orderIndex].Done && jobs[trip.orderIndex].Furnaces>0)
            { trip.buildAt=0; trip.unpaid=0; }
            if(r.Get("lane")!=null)
            {
                var f=trip.away.factory;
                trip.lanePlan=ImportLane.LoadLane(f,RemoteOreStation.Lookup(f,jobs[trip.orderIndex].Site.Station),r.Get("lane"));
                if(trip.lanePlan==null) throw new System.IO.InvalidDataException("changed import lane");
                if(trip.StellarTrip && !jobs[trip.orderIndex].Opened) jobs[trip.orderIndex].Site.WarpLane=trip.lanePlan;
            }
            if(r.Get("mine")!=null) trip.mine=RemoteMineSite.LoadMine(trip.away.factory,r.Get("mine"));
            trip.QuotingRing=r.Get("pricing")!=null;
            trip.repairPlaced=r.Get("repairPlaced")!=null;
            if(r.Get("ringQuote")!=null && trip.away.factory!=null)
                trip.ring=RingPlan.ReadRing(trip.away.factory,jobs[0].Site.Port(trip.away.factory,jobs[0].Site.Gid),r.Get("ringQuote"));
            var wind=r.Get("wind");
            if(wind!=null) trip.generators=new Queue<BuildPreview>(wind.Bytes.Length==0 ?
                new BuildPreview[0] : ConstructionLedger.Read(wind.Bytes).Single().Parts);
            return trip.RestoreFlight(r);
        }
        private void ImportTick()
        {
            // A removed receiver or a visitor at the destination can cancel the
            // build. Still settle the paid crossing before checking the ground.
            if(StellarTrip && going && !paid)
            {
                if(!Travel()) return;
                paid=true; progressAt=GameMain.gameTick;
            }
            if(manifest[0].Ore==1112 && (!blocks.Safe() || !owner.Owns(home,receiver) ||
                !RemoteTerrain.Idle(away) || !manifest[0].CanStart(owner) ||
                (diamond==null || !diamond.Removing) && !blocks.DiamondBerth(receiver)))
            { WaitForTerrain(); return; }
            if(!RemoteTerrain.Available(away)) { WaitForTerrain(); return; }
            ResumeTerrain();
            if(!blocks.Safe() || !owner.Owns(home,receiver) ||
                RequiredStudy(game.history,worker.mecha,away)!=0)
                throw new ProductionSiteUnavailable("import route unavailable");
            if(!paid)
            {
                var first=manifest[0];
                if(first.Ore==1112 && (diamond==null || diamond.Parts==null)) { Request(); return; }
                if(QuotingRing && ring!=null) return;
                if(!going && first.Dense>0 && first.Site.Ring!=null && ring==null)
                { Request(); return; }
                if(!going && first.Dense>0 && first.Site.Ring==null)
                {
                    if(mineSearch==null && (first.Site.Miner==0 || !first.New &&
                        (game.history.miningCostRate<=0 || game.gameDesc.isInfiniteResource)) && blocks.RingNeed(first.Ore)<=0)
                        throw new ProductionSiteUnavailable("dense demand covered");
                    if(!first.New && ring==null || first.New && first.Site.Miner==0 && mine==null)
                    { Request(); return; }
                }
                if(!going && !first.New && first.Dense>0 && ring!=null &&
                    !ring.FitsTrip(worker,ManifestBill(),away.factory,first.Ore))
                    throw new ProductionSiteUnavailable("dense cargo changed");
                // The home plants burn a few rods while the last ones are fetched.
                int load=manifest.Sum(o=>o.Rods);
                if(!going && (load>0 && blocks.MineRods()+Math.Max(30,load/4)<load ||
                    // WarpTravel reprices against the core and the fuel already
                    // transferred to the reactor on the previous charge tick.
                    ManifestBill().Any(e=>!(StellarTrip && e.Key==1802) && RemoteIndustry.Spendable(worker,e.Key)<e.Value) ||
                    !manifest.All(o=>o.World==away && o.CanStart(owner))))
                    throw new ProductionSiteUnavailable("import kit or claim changed");
                if(!Travel()) return;
                paid=true; progressAt=GameMain.gameTick;
            }
            Request();
        }
        internal RemoteSmelter.DiamondRow diamond;
        private IEnumerator<int> diamondSearch;
        private void DiamondWork()
        {
            var f=away.factory;
            if(!blocks.Safe() || !owner.Owns(home,receiver) || !RemoteTerrain.Idle(away) ||
                (diamond==null || !diamond.Removing) && !blocks.DiamondBerth(receiver))
            { WaitForTerrain(); return; }
            if(f==null || f.planet!=away || !manifest[0].CanStart(owner) ||
                paid && worker.package.GetItemCount(Thruster)<1)
                throw new ProductionSiteUnavailable("remote Diamond route changed");
            if(!terrain.Prepare(away,false) || MuzzleClearance.WaitForGround(f)) return;
            terrain.With(away,delegate {
                if(!paid)
                {
                    if(diamond==null)
                    {
                        diamond=new RemoteSmelter.DiamondRow();
                        diamondSearch=diamond.Search(f,MineBill()).GetEnumerator();
                        surveyAt=GameMain.gameTick;
                    }
                    if(GameMain.gameTick-surveyAt>5400)
                    {
                        blocks.RefuseDiamond(away.id,"timeout "+diamond.Refusal);
                        throw new ProductionSiteUnavailable("remote Diamond survey timeout");
                    }
                    if(diamondSearch.MoveNext()) return;
                    diamondSearch.Dispose(); diamondSearch=null;
                    if(diamond.Parts==null)
                    {
                        blocks.RefuseDiamond(away.id,diamond.Refusal);
                        throw new ProductionSiteUnavailable("remote Diamond ground "+diamond.Refusal);
                    }
                    ImportLog("Diamond plot planet="+away.id+" pieces="+diamond.Parts.Length);
                    surveyAt=0;
                    return;
                }
                if(diamond==null || diamond.Parts==null || GameMain.gameTick-progressAt>5400)
                    throw new ProductionSiteUnavailable("remote Diamond interrupted");
                if(diamond.Removing)
                {
                    if(!PayDrone()) return;
                    if(!diamond.Recoverable(f)) throw new ProductionSiteUnavailable("remote Diamond recovery changed");
                    var last=diamond.Parts[diamond.Next-1];
                    TakeRingPart(f,last.objId,last.item.ID,1109);
                    last.objId=0;
                    diamond.Next--;
                    if(diamond.Next==0)
                    {
                        blocks.RecordDiamond(away.id,null);
                        manifest[0].Done=Complete=true;
                        ImportLog("Diamond recovered planet="+away.id);
                    }
                    return;
                }
                if(diamond.Next<diamond.Parts.Length)
                {
                    if(!PayDrone()) return;
                    try { diamond.Install(f,worker); }
                    catch(ProductionSiteUnavailable)
                    {
                        if(diamond.Next==0) blocks.RefuseDiamond(away.id,"first placement");
                        else if(++diamond.Failures>=2) diamond.Removing=true;
                        throw;
                    }
                    if(diamond.Next==1) blocks.RecordDiamond(away.id,diamond);
                    diamond.Failures=0;
                    if(diamond.Next<diamond.Parts.Length) return;
                }
                StationComponent h;
                try { h=diamond.Commission(f,worker,receiver); }
                catch(ProductionSiteUnavailable)
                {
                    if(++diamond.Failures>=2) diamond.Removing=true;
                    throw;
                }
                blocks.LandDiamond(receiver,h,diamond);
                manifest[0].Done=Complete=true;
                if(home!=null && away!=home && away.star==home.star && h.gid>0 && h.storage!=null &&
                    h.storage.Length>1 && h.storage[1].itemId==1112 && h.storage[1].remoteLogic==ELogisticStorage.Supply)
                    CompanionNews.Tell("remote.diamond",1112,0,away.id);
            });
        }
        private void ImportApply()
        {
            if(manifest[0].Ore==1112) { DiamondWork(); return; }
            if(!paid && manifest[0].Dense>0)
            {
                PreflightRing(manifest[0]);
                return;
            }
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
            if(MuzzleClearance.WaitForGround(remote)) return;
            var order=manifest[orderIndex];
            if(VisitFuelStop(manifest)) return;
            if(order.Refill) { Complete=true; return; }
            if(order.Done)
            {
                terrain.With(away,delegate { FinishMine(order); });
                return;
            }
            if(order.WarpRepair)
            {
                if(!StellarTrip || !order.CanStart(owner)) throw new ProductionSiteUnavailable("warp repair changed");
                terrain.With(away,delegate {
                    if(!PayDrone()) return;
                    var link=order.Site.WarpLane;
                    link.MendBelt(worker);
                    if(link.Gaps>0) return;
                    order.Done=Complete=true;
                    ImportLog("warp repaired planet="+away.id+" gid="+order.Site.Gid);
                });
                return;
            }
            if(order.New && !order.Opened)
            {
                terrain.With(away,delegate { OpenImport(order); });
                return;
            }
            if(order.Repair>0 ? !order.Repairable(owner) : order.Dense>0 ? !ImportOrder.CanWiden(away,order.Site,order.Ore) :
                !ImportOrder.Valid(away,order.Site,order.Ore))
                throw new ProductionSiteUnavailable("changed mine claim");
            var dock=RemoteOreStation.Lookup(away.factory,order.Site.Station);
            terrain.With(away,delegate {
                if(order.Dense>0)
                {
                    if(generators==null && WorkRing(order,dock)) return;
                    generators=new Queue<BuildPreview>();
                    order.Ships=Math.Max(order.Ships,dock.workShipCount+dock.idleShipCount);
                }
                Improve(order,dock);
            });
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
            // Never claim a replacement merely because it occupies the quoted site.
            if(FactoryStock.Foreign(f,id)) throw new ProductionSiteUnavailable("unpaid mine node");
            if(FactoryStock.Generation(f,id)>0) return;
            var book=AutoBuilder.BlockPlan(f,new[]{p},p.lpos,"mine");
            book.Owners=new[]{id}; book.Issued=new[]{true};
            FactoryStock.RecordOwned(f,book);
        }
        private BuildPreview CheckMinePower(PlanetFactory f)
        {
            var quote=new BlockRecord();
            mine.SaveMine(quote);
            var remaining=ConstructionLedger.Read(quote.Bytes).Single().Parts;
            if(mine.Entity==0 && (PlannedVeins(f).Overlaps(mine.Veins) || !mine.Shared && mine.Veins.Any(i=>f.veinPool[i].minerCount!=0)) ||
                remaining.Any(p=>!SeparatePower(f,p,mine.Entity>0 ? MinerGrid(f,mine.Entity) : 0)))
                throw new ProductionSiteUnavailable("mine overlaps planned veins or shared power");
            return mine.Entity>0 && remaining.Length>1 ? remaining[1] : null;
        }
        private RingPlan ring;
        private bool denseOpening;
        private long ringStart;
        private void PreflightRing(ImportOrder o)
        {
            if(ringStart==0) ringStart=GameMain.gameTick;
            if(GameMain.gameTick-ringStart>18000 || !o.CanStart(owner))
                throw new ProductionSiteUnavailable("dense survey expired");
            if(!terrain.Prepare(away,false)) return;
            if(away.factory==null && (game.factoryCount>=game.factories.Length ||
                game.factoryCount>=game.statistics.production.factoryStatPool.Length ||
                game.factories[game.factoryCount]!=null)) throw new ProductionSiteUnavailable("remote capacity");
            var f=terrain.OpenFactory(game,away);
            if(f==null || f.gameData!=game || f.planet!=away || f.veinPool==null || f.factorySystem==null ||
                f.powerSystem==null || MuzzleClearance.WaitForGround(f)) return;
            terrain.With(away,delegate {
                if(o.Site.Ring!=null)
                {
                    var recover=o.Site.Ring;
                    if(!RemoteTerrain.Idle(away) && recover.Started) throw new ProductionSiteUnavailable("dense recovery occupied");
                    recover.Forget(f);
                    if(recover.Started && recover.Stops>=2 ||
                        !recover.Ready(f,o.Ore,true,QuotingRing) || !recover.Links(f,o.Site.Port(f,o.Site.Gid)))
                    {
                        if(!recover.Started)
                        {
                            o.Site.Ring=null;
                            throw new ProductionSiteUnavailable("changed dense stage");
                        }
                        // Discard unbuilt extras first. Preserve every viable
                        // reconnection even when a later target has dried up.
                        recover.Later=null;
                        recover.Lines.RemoveAll(l=>l.Plan[0].objId==0);
                        var h=o.Site.Port(f,o.Site.Gid);
                        if(recover.Stops>=3 || !recover.Ready(f,o.Ore,true,QuotingRing) || !recover.Links(f,h) || recover.Lines.Count==0)
                            recover.Clean(f,h,o.Site,o.Ore);
                        if(recover.Stops>=6 || recover.Lines.Count+recover.Belts.Count+recover.Miners.Count==0)
                        {
                            ImportLog("dense recovery ends planet="+away.id+" stops="+recover.Stops+" belts="+recover.Belts.Count+" miners="+recover.Miners.Count);
                            o.Site.Ring=null;
                            blocks.RingMiss(o,"recovery ended");
                            throw new ProductionSiteUnavailable("dense recovery ended");
                        }
                    }
                    ring=o.Site.Ring;
                    return;
                }
                if(!RingSurvey(o,o.New ? null : o.Site.Port(f,o.Site.Gid))) return;
                if(o.New ? mine==null : ring==null)
                {
                    blocks.RingMiss(o,"no worthwhile route");
                    throw new ProductionSiteUnavailable("no dense mine");
                }
            });
        }

        private bool RingSurvey(ImportOrder order,StationComponent dock)
        {
            if(mineSearch==null)
            {
                ringStart=GameMain.gameTick;
                mineSearch=PlanRing(order,dock).GetEnumerator();
            }
            if(GameMain.gameTick-ringStart>18000) throw new ProductionSiteUnavailable("dense survey timeout");
            if(JobWatch.Sample!=null) JobWatch.Sample.Moving();
            long stop=System.Diagnostics.Stopwatch.GetTimestamp()+SearchBudget.Ticks(1);
            for(int step=0;step<12;step++)
            {
                if(!mineSearch.MoveNext())
                {
                    mineSearch.Dispose(); mineSearch=null; ringStart=0;
                    return true;
                }
                if(System.Diagnostics.Stopwatch.GetTimestamp()>=stop) break;
            }
            return false;
        }

        // The live primary is never displaced. A new primary is chosen from
        // the same packing as its neighbours, before its outlet is committed.
        private IEnumerable<int> PlanRing(ImportOrder order,StationComponent dock)
        {
            var f=away.factory;
            int ore=order.Ore;
            bool primary=dock==null;
            var ghosts=PlannedVeins(f);
            var claim=order.Site;
            var veins=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.productId==ore && v.amount>0).ToArray();
            var paid=primary ? new Dictionary<int,int>() : ImportLane.ContactsAt(f,claim,ore);
            int before=paid.Values.Sum();
            var bank=veins.GroupBy(v=>v.groupIndex)
                .Where(g=>primary ? !g.Any(v=>v.minerCount>0) : g.Any(v=>paid.ContainsKey(v.id)) ||
                    paid.Count==0 && !order.New && g.Any(v=>(v.pos-claim.MineAt).sqrMagnitude<24*24))
                .OrderByDescending(g=>g.Count()).ThenByDescending(g=>g.Sum(v=>(long)v.amount)).FirstOrDefault();
            if(bank==null) yield break;
            var deposit=bank.ToArray();
            bool packing=!primary && !order.New;
            var usable=new HashSet<int>(deposit.Where(v=>!ghosts.Contains(v.id) && RemoteMineSite.Shareable(f,v,ore))
                .Select(v=>v.id));
            if(usable.Count==0 && primary) yield break;
            double rate=30d*game.history.miningSpeedScale;
            var choices=new List<MinerSite>();
            if(!packing)
            foreach(var s in ImportLane.RingBearings(f,ore,deposit[0].pos,null,usable,true))
            {
                yield return 0;
                if(s!=null && s.Veins.Length*rate<=LayoutPlanner.BeltPerMinute(LDB.items.Select(2001))) choices.Add(s);
            }
            var ranked=choices.OrderByDescending(x=>x.Veins.Length).ThenByDescending(x=>x.Reserve).ToArray();
            int grid=primary ? 0 : MinerGrid(f,claim.Miner);
            var old=new Dictionary<int,int[]>();
            var turbines=new List<int>();
            if(packing && RemoteTerrain.Idle(away) && !GameMain.sandboxToolsEnabled)
            {
                foreach(var shaftSite in claim.Shafts)
                {
                    int id=shaftSite.PaidMiner(dock,ore);
                    if(id>0) old[id]=shaftSite.PaidTiles;
                }
                foreach(var line in claim.Lanes)
                {
                    int id=line.PaidMiner(dock,ore);
                    if(id>0) old[id]=line.Plan.Skip(1).Select(p=>p.objId).ToArray();
                }
                var grids=new HashSet<int>(RemoteIndustry.PaidMiners(f,claim,dock,ore).Select(id=>MinerGrid(f,id)));
                var ps=f.powerSystem;
                grids.RemoveWhere(g=>g<=0 || g>=ps.netCursor || ps.netPool[g]==null || ps.netPool[g].consumers==null ||
                    Nodes(f,g).Any(n=>FactoryStock.Foreign(f,n.entityId)) || ps.netPool[g].consumers.Any(k=>k>0 && k<ps.consumerCursor &&
                        FactoryStock.Foreign(f,ps.consumerPool[k].entityId) && !owner.OwnedExport(f,ps.consumerPool[k].entityId)));
                int end=ps.nodeCursor;
                for(int i=1;i<end && i<ps.nodeCursor;i++)
                {
                    if(i%32==0) yield return 0;
                    var node=ps.nodePool[i];
                    if(node.id!=i || node.networkId<=0 || !grids.Contains(node.networkId) ||
                        node.entityId<=0 || node.entityId>=f.entityCursor) continue;
                    var e=f.entityPool[node.entityId];
                    if(e.id==node.entityId && e.powerNodeId==i && (e.protoId==Wind || e.protoId==2201) && FactoryStock.Generation(f,e.id)>0 &&
                        deposit.Any(v=>(v.pos-e.pos).sqrMagnitude<196)) turbines.Add(e.id);
                }
            }
            if(packing)
            {
                foreach(int step in PackRing(order,dock,deposit,paid,ghosts,old,turbines)) yield return step;
                // A replacement field must coexist with the old grid. Retry
                // with power fixed if that transition has no legal footprint.
                if(ring==null && turbines.Count!=0)
                {
                    order.SearchSteps=Math.Max(order.SearchSteps,50000);
                    foreach(int step in PackRing(order,dock,deposit,paid,ghosts,old,new List<int>())) yield return step;
                }
                if(ring==null && old.Count!=0) order.SearchSteps=Math.Max(order.SearchSteps,30000);
                if(ring==null && old.Count!=0)
                    foreach(int step in PackRing(order,dock,deposit,paid,ghosts,new Dictionary<int,int[]>(),new List<int>())) yield return step;
                yield break;
            }
            // Only the opening kit remains here. It has no paid auxiliaries to move.
            do
            {
                var plan=new RingPlan();
                var removing=new HashSet<int>();
                var picked=new List<BuildPreview>();
                var counts=deposit.ToDictionary(v=>v.id,v=>(int)v.minerCount);
                int added=0;
                foreach(var s in ranked)
                {
                    yield return 0;
                    if(s.Veins.Any(id=>!RemoteMineSite.Lasts(f,f.veinPool[id],counts[id]+1)) ||
                        RemoteMineSite.Reserved(f,s.Position)) continue;
                    var part=NaturalPower.Part(Miner,s.Position);
                    part.lrot=part.lrot2=s.Rotation;
                    part.parameters=s.Veins; part.paramCount=s.Veins.Length;
                    if(!RemoteMineSite.Dry(f,part) || !RingFits(f,picked.Concat(new[]{part}),removing) ||
                        blocks!=null && blocks.IndependentMine && !SeparatePower(f,part,grid)) continue;
                    var exit=part.desc.portPoses[0];
                    var surface=new BeltSurfaceGrid(away,s.Position,s.Rotation.Forward(),true);
                    BeltRouting.Cell start; int heading;
                    if(!surface.TryPort(s.Position+s.Rotation*exit.position,s.Rotation*exit.forward,out start,out heading)) continue;
                    picked.Add(part);
                    foreach(int id in s.Veins) counts[id]++;
                    added+=s.Veins.Length;
                    if(picked.Count==12 || added>=Math.Max(1,order.Dense-(order.New ? before : 0))) break;
                }
                if(picked.Count==0 || !primary && order.New && before>=order.Dense) continue;
                if(primary)
                {
                    foreach(var p in picked)
                    {
                        yield return 0;
                        var field=new List<BuildPreview>();
                        foreach(int step in RingPower(p.lpos,deposit,picked,field,grid,0,
                            Turbines(p.desc.workEnergyPerTick),Vector3.zero)) yield return step;
                        if(field.Count==0 || !RemoteOreStation.HasExit(f,p,field)) continue;
                        var quote=new BlockRecord {I=new[]{ore,0}};
                        quote.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,new[]{p}.Concat(field).ToArray(),p.lpos,"mine")});
                        mine=RemoteMineSite.LoadMine(f,quote);
                        mine.Shared=true;
                        yield break;
                    }
                    yield break;
                }
                var at=f.entityPool[dock.entityId];
                var layout=new List<BuildPreview>(picked);
                var ports=new HashSet<int>();
                var sourcesToRoute=new List<BuildPreview>(picked);
                int tiles=0,extra=0;
                bool failed=false;
                // Reserve the best contacts for a short kit. Within each set
                // route near to far so the outer lanes can wrap around them.
                foreach(var part in sourcesToRoute.OrderBy(p=>p.objId==0 && picked.IndexOf(p)>=order.Limit)
                    .ThenBy(p=>(p.lpos-at.pos).sqrMagnitude))
                {
                    yield return 0;
                    if(part.objId==0 && extra>=order.Limit) continue;
                    ImportLane lane=null;
                    foreach(var next in ImportLane.RingRoutes(f,dock,ore,part,deposit,layout,ports,removing))
                    {
                        if(next!=null) { lane=next; break; }
                        yield return 0;
                    }
                    if(lane==null || tiles+lane.Tiles>(denseOpening ? OpeningBelts : 64*(order.Limit+2)))
                    {
                        if(part.objId>0) { failed=true; break; }
                        continue;
                    }
                    ports.Add(lane.Inlet);
                    layout.AddRange(lane.Plan.Skip(1)); plan.Lines.Add(lane);
                    tiles+=lane.Tiles;
                    if(part.objId==0) extra++;
                }
                if(failed || extra==0) continue;
                plan.Lines.Sort((a,b)=>b.Plan[0].objId.CompareTo(a.Plan[0].objId));
                var pending=plan.Lines.SelectMany(l=>l.Remaining).ToList();
                if(!RingFits(f,pending,removing)) continue;
                int unit=Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
                var centers=plan.Lines.Where(l=>l.Plan[0].objId==0).Select(l=>l.Position).ToList();
                foreach(var center in centers)
                {
                    int n=plan.Power.Count;
                    foreach(int step in RingPower(center,deposit,pending,plan.Power,grid,0,unit,at.pos)) yield return step;
                    if(plan.Power.Count!=n) continue;
                    var omit=plan.Lines.FirstOrDefault(l=>l.Plan[0].objId==0 && l.Position==center);
                    if(omit==null || removing.Count>0 || extra<=1) { failed=true; break; }
                    plan.Lines.Remove(omit);
                    pending=plan.Lines.SelectMany(l=>l.Remaining).ToList();
                    extra--;
                }
                if(failed) continue;
                if(order.Ships>dock.idleShipCount+dock.workShipCount && MinerGrid(f,at.id)==0)
                {
                    int n=plan.Power.Count;
                    foreach(int step in RingPower(at.pos,deposit,pending,plan.Power,grid,1,ChargingFieldSize(),Vector3.zero))
                        yield return step;
                    if(plan.Power.Count==n && dock.idleShipCount+dock.workShipCount+receiver.idleShipCount+receiver.workShipCount==0)
                        continue;
                }
                int gain=plan.Lines.Where(l=>l.Plan[0].objId==0).Sum(l=>l.Contacts);
                plan.Total=deposit.Length;
                plan.Contacts=before+gain;
                if(!plan.Ready(f,ore,false,extendOre)) continue;
                ring=plan;
                ImportLog("dense plan planet="+away.id+" ore="+ore+" miners="+(1+claim.Shafts.Count+claim.Lanes.Count+extra)+
                    " contacts="+(before+gain)+" veins="+paid.Keys.Concat(plan.Lines.SelectMany(l=>l.Plan[0].parameters)).Distinct().Count()+
                    "/"+deposit.Length+" expectPM="+((before+gain)*rate).ToString("0")+" lanes="+plan.Lines.Count+
                    " tiles="+tiles+" moved=0 turbines="+plan.Power.Count(p=>p.item.ID==Generator)+" stage=1");
                yield break;
            } while(false);
            // A new primary may have filled the last socket by itself.
            if(!primary && order.New && order.Ships>0 && MinerGrid(f,dock.entityId)==0)
            {
                var single=new RingPlan();
                foreach(int step in RingPower(f.entityPool[dock.entityId].pos,deposit,new List<BuildPreview>(),
                    single.Power,grid,1,ChargingFieldSize(),Vector3.zero)) yield return step;
                if(single.Power.Count>0 && single.Ready(f,ore,false)) ring=single;
            }
        }

        private IEnumerable<int> PackRing(ImportOrder order,StationComponent dock,VeinData[] deposit,
            Dictionary<int,int> paid,HashSet<int> ghosts,Dictionary<int,int[]> old,List<int> nodes)
        {
            var f=away.factory;
            var claim=order.Site;
            int ore=order.Ore,grid=MinerGrid(f,claim.Miner);
            var at=f.entityPool[dock.entityId];
            var ps=f.powerSystem;
            double rate=30d*game.history.miningSpeedScale;
            bool finite=game.history.miningCostRate>0 && !game.gameDesc.isInfiniteResource;
            var counts=deposit.ToDictionary(v=>v.id,v=>(int)v.minerCount);
            var moving=new HashSet<int>(nodes);
            var runs=new Dictionary<int,int[]>();
            var prior=new Dictionary<int,int[]>();
            foreach(var pair in old)
            {
                int id=pair.Key;
                if(id==claim.Miner || FactoryStock.Foreign(f,id) || pair.Value.Length==0 ||
                    pair.Value.Any(i=>FactoryStock.Foreign(f,i)) || f.entityPool[id].protoId!=Miner ||
                    Enumerable.Range(1,15).Any(k=>f.entityConnPool[16*id+k]!=0)) continue;
                int index=f.entityPool[id].minerId;
                if(index<=0 || index>=f.factorySystem.minerCursor) yield break;
                var m=f.factorySystem.minerPool[index];
                if(m.id!=index || m.entityId!=id) yield break;
                var ids=m.veins==null ? new int[0] : m.veins.Take(m.veinCount).Where(counts.ContainsKey).ToArray();
                if(ids.Length!=m.veinCount || ids.Length==0 && !deposit.Any(v=>(v.pos-f.entityPool[id].pos).sqrMagnitude<900)) continue;
                foreach(int v in ids) counts[v]--;
                prior[id]=ids;
                runs[id]=pair.Value;
                moving.Add(id); moving.UnionWith(pair.Value);
            }
            var allowed=new HashSet<int>(deposit.Where(v=>!ghosts.Contains(v.id) &&
                RemoteMineSite.ShareAfter(f,v,ore,moving)).Select(v=>v.id));
            var surface=new BeltSurfaceGrid(away,at.pos,Vector3.zero,true,110);
            var search=new Packing {Steps=order.SearchSteps};
            var ports=LDB.items.Select(at.protoId).prefabDesc.portPoses;
            var tower=NaturalPower.Part(at.protoId,at.pos);
            tower.lrot=tower.lrot2=at.rot;
            var sockets=new Dictionary<Cell,int>();
            for(int k=0;k<Math.Min(dock.slots.Length,ports.Length);k++)
            {
                yield return 0;
                if(!SurfaceSupply.LocalInputFree(f,dock,k) && !moving.Contains(BeltAt(f,dock,k))) continue;
                Cell goal; int dir;
                if(!surface.TryPort(at.pos+at.rot*ports[k].position,at.rot*ports[k].forward,out goal,out dir)) continue;
                search.Ports.Add(new Packing.Socket {Goal=goal,Arrival=dir^2,Port=k});
                foreach(var c in SurfaceSupply.SocketCells(surface,goal,dir,tower)) sockets[c]=dir^2;
            }
            var open=new Dictionary<Cell,bool>();
            search.Open=c=>{
                bool ok;
                if(open.TryGetValue(c,out ok)) return ok;
                var p=surface.World(c);
                if(!sockets.ContainsKey(c) && !SurfaceSupply.OutsideFacility(p,tower,.5f)) return open[c]=false;
                var tile=NaturalPower.Part(2001,p);
                if(sockets.ContainsKey(c)) tile.outputObjId=at.id;
                return open[c]=RemoteMineSite.Dry(f,tile) &&
                    (LandingGround.BeltFits(f,p+p.normalized*.4f,at.id) ||
                    moving.Count>0 && LandingGround.FitsAfterRecovery(f,new[]{tile},moving,false));
            };
            search.Edge=(a,b)=>{
                int d;
                return surface.Contains(b) && surface.Neighbors(a,b) &&
                    (!sockets.TryGetValue(b,out d) || BeltSurfaceGrid.Step(a,d).Equals(b));
            };
            search.Outside=(p,c)=>{
                var point=surface.World(c);
                return (point-p.lpos).sqrMagnitude>=49 || SurfaceSupply.OutsideFacility(point,p,.45f);
            };
            search.Lasts=(id,n)=>RemoteMineSite.Lasts(f,f.veinPool[id],n);
            search.Bodies=parts=>RingFits(f,parts,moving);
            Func<Packing.Run,ImportLane> make=r=>ImportLane.PackedLane(f,dock,ore,surface,r);
            search.Fits=trial=>RingFits(f,trial.SelectMany(r=>{
                var candidate=make(r).Plan;
                // In the hypothetical layout the old body is also a preview.
                candidate[1].input=candidate[0]; candidate[1].inputObjId=0;
                return candidate;
            }),moving);
            var sites=new List<MinerSite>();
            foreach(var pair in prior)
            {
                var e=f.entityPool[pair.Key];
                if(pair.Value.Length>0 && pair.Value.All(allowed.Contains))
                    sites.Add(new MinerSite {Position=e.pos,Rotation=e.rot,Veins=pair.Value});
            }
            foreach(var site in ImportLane.RingBearings(f,ore,deposit[0].pos,null,allowed,true))
            {
                yield return 0;
                if(site!=null) sites.Add(site);
            }
            foreach(var s in sites)
            {
                yield return 0;
                if(s.Veins.Length*rate>LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)) ||
                    RemoteMineSite.Reserved(f,s.Position)) continue;
                var p=NaturalPower.Part(Miner,s.Position);
                p.lrot=p.lrot2=s.Rotation;
                p.parameters=s.Veins; p.paramCount=s.Veins.Length;
                if(!RemoteMineSite.Dry(f,p) || !RingFits(f,new[]{p},moving) ||
                    blocks!=null && blocks.IndependentMine && !SeparatePower(f,p,grid)) continue;
                var exit=p.desc.portPoses[0];
                var place=new Packing.Place {Body=p,Veins=s.Veins};
                if(!surface.TryPort(p.lpos+p.lrot*exit.position,p.lrot*exit.forward,out place.Start,out place.Heading)) continue;
                int same=prior.Keys.FirstOrDefault(id=>(f.entityPool[id].pos-p.lpos).sqrMagnitude<.01f &&
                    Quaternion.Angle(f.entityPool[id].rot,p.lrot)<1 && prior[id].Length==s.Veins.Length && prior[id].All(s.Veins.Contains));
                if(same>0)
                {
                    if(search.Choices.Any(x=>x.Body.objId==same)) continue;
                    p.objId=same;
                    var tiles=runs[same];
                    int port=Array.FindIndex(dock.slots,z=>z.beltId==f.entityPool[tiles.Last()].beltId);
                    place.Existing=new Packing.Run {Source=place,Port=port,Path=tiles.Select(i=>surface.Cell(f.entityPool[i].pos)).ToArray()};
                }
                search.Choices.Add(place);
            }
            order.Places=Math.Max(order.Places,search.Choices.Count);
            foreach(int step in search.Solve(counts,finite,Math.Max(0,order.Dense+prior.Values.Sum(v=>v.Length)))) yield return step;
            order.SearchSteps=search.Steps;
            var lines=search.Lines;
            int before=paid.Values.Sum(),contacts=before-prior.Values.Sum(v=>v.Length)+lines.Sum(r=>r.Source.Veins.Length);
            var servedIds=new HashSet<int>(paid.Keys.Where(counts.ContainsKey));
            int priorCoverage=servedIds.Count;
            foreach(var g in prior.Values.SelectMany(ids=>ids).GroupBy(v=>v))
                if(paid.ContainsKey(g.Key) && paid[g.Key]<=g.Count()) servedIds.Remove(g.Key);
            servedIds.UnionWith(lines.SelectMany(r=>r.Source.Veins));
            int served=servedIds.Count,gain=contacts-before;
            if(contacts>order.Best || contacts==order.Best && served>order.Coverage)
            { order.Best=contacts; order.Coverage=served; order.Routed=lines.Count; }
            order.Why="gain";
            Func<bool> poor=()=>lines.Count==0 || gain<4 && (gain<=0 || gain*4<before) &&
                (!finite || served-priorCoverage<3);
            if(poor()) yield break;
            var plan=new RingPlan {Contacts=contacts,Total=deposit.Length};
            foreach(var pair in runs)
            {
                var found=lines.FirstOrDefault(r=>r.Source.Body.objId==pair.Key);
                if(found!=null)
                {
                    moving.Remove(pair.Key);
                    if(found==found.Source.Existing) { moving.ExceptWith(pair.Value); continue; }
                }
                else plan.Miners.Add(pair.Key);
                plan.Belts.AddRange(pair.Value.Reverse());
            }
            var made=new Dictionary<ImportLane,Packing.Run>();
            foreach(var r in lines.Where(l=>l!=l.Source.Existing).OrderByDescending(l=>l.Source.Body.objId>0))
            {
                var lane=make(r);
                plan.Lines.Add(lane); made[lane]=r;
            }
            order.Why="fit";
            if(plan.Lines.Count==0) yield break;
            var pending=plan.Lines.SelectMany(l=>l.Remaining).ToList();
            if(!RingFits(f,pending,moving)) yield break;
            order.Why="old turbine";
            foreach(int id in nodes)
            {
                yield return 0;
                moving.Remove(id);
                if(RingFits(f,pending,moving)) continue;
                moving.Add(id); plan.WindIds.Add(id);
            }
            // Supply the surviving loads before disconnecting any old pole.
            var oldLoads=RemoteIndustry.PaidMiners(f,claim,dock,ore).Concat(new[]{dock.entityId}).Distinct().ToArray();
            var centers=new HashSet<int>();
            foreach(int id in plan.WindIds)
            {
                yield return 0;
                var e=f.entityPool[id];
                if(e.id!=id || e.powerNodeId<=0 || e.powerNodeId>=ps.nodeCursor || FactoryStock.Generation(f,id)<=0) yield break;
                var node=ps.nodePool[e.powerNodeId];
                var loads=oldLoads.Where(i=>MinerGrid(f,i)==node.networkId).OrderBy(i=>(f.entityPool[i].pos-e.pos).sqrMagnitude).ToArray();
                if(loads.Length==0) yield break;
                foreach(int i in loads)
                    if((f.entityPool[i].pos-e.pos).magnitude<=node.coverRadius+.5f) centers.Add(i);
                if(e.protoId==Wind) centers.Add(loads[0]);
            }
            int unit=Turbines(LDB.items.Select(Miner).prefabDesc.workEnergyPerTick);
            int replace=plan.WindIds.Count(i=>f.entityPool[i].protoId==Wind);
            foreach(int i in centers)
            {
                int n=plan.Power.Count;
                int amount=Math.Max(unit,(replace+centers.Count-1)/centers.Count);
                foreach(int step in RingPower(f.entityPool[i].pos,deposit,pending,plan.Power,grid,0,amount,Vector3.zero)) yield return step;
                if(n==plan.Power.Count)
                    foreach(int step in RingPower(f.entityPool[i].pos,deposit,pending,plan.Power,grid,0,amount,Vector3.zero,1)) yield return step;
                if(n==plan.Power.Count)
                    foreach(int step in RingPower(f.entityPool[i].pos,deposit,pending,plan.Power,grid,0,amount,Vector3.zero,2,plan.WindIds)) yield return step;
                order.Why="replacement power";
                if(n==plan.Power.Count) yield break;
            }
            if(MinerGrid(f,at.id)==0)
            {
                int n=plan.Power.Count;
                int buyers=receiver==null ? 0 : Math.Max(HomeTarget,receiver.workShipCount+receiver.idleShipCount);
                int demand=receiver==null ? 0 : StationSupply.ShipsNeeded(rate*contacts,
                    FreightNetwork.FlightSeconds(home,away,receiver,ore,game.history),game.history.logisticShipCarries,.8);
                bool charging=dock.idleShipCount+dock.workShipCount>0 || order.Ships>0 && demand>buyers;
                foreach(int step in RingPower(at.pos,deposit,pending,plan.Power,grid,1,
                    charging ? ChargingFieldSize() : 1,Vector3.zero)) yield return step;
                order.Why="dock power";
                if(n==plan.Power.Count) yield break;
            }
            int dark=0;
            foreach(var lane in plan.Lines.Where(l=>l.Plan[0].objId==0).ToArray())
            {
                int n=plan.Power.Count;
                foreach(int step in RingPower(lane.Position,deposit,pending,plan.Power,grid,0,unit,at.pos)) yield return step;
                if(n==plan.Power.Count)
                    foreach(int step in RingPower(lane.Position,deposit,pending,plan.Power,grid,0,unit,at.pos,1)) yield return step;
                if(n==plan.Power.Count)
                    foreach(int step in RingPower(lane.Position,deposit,pending,plan.Power,grid,0,unit,at.pos,2,plan.WindIds)) yield return step;
                if(n<plan.Power.Count) continue;
                ImportLog("dense dark planet="+away.id+" lane="+plan.Lines.IndexOf(lane)+" "+dimmed);
                // No room for its pole and turbines. The others are worth it without this one.
                plan.Lines.Remove(lane); lines.Remove(made[lane]); dark++;
            }
            if(dark>0)
            {
                contacts=before-prior.Values.Sum(v=>v.Length)+lines.Sum(r=>r.Source.Veins.Length);
                servedIds=new HashSet<int>(paid.Keys.Where(counts.ContainsKey));
                foreach(var g in prior.Values.SelectMany(ids=>ids).GroupBy(v=>v))
                    if(paid.ContainsKey(g.Key) && paid[g.Key]<=g.Count()) servedIds.Remove(g.Key);
                servedIds.UnionWith(lines.SelectMany(r=>r.Source.Veins));
                served=servedIds.Count; gain=contacts-before;
                plan.Contacts=contacts;
                order.Why="lane power "+dark;
                if(plan.Lines.Count==0 || poor()) yield break;
            }
            string dim=GridAfter(f,dock,oldLoads.Select(i=>MinerGrid(f,i)),plan.WindIds.Concat(plan.Miners),plan.Power,
                plan.Lines,order.Ships>0);
            if(dim!=null)
            {
                order.Why="grid "+dim;
                ImportLog("dense grid planet="+away.id+" old="+plan.WindIds.Count+" "+dim);
                yield break;
            }
            order.Why="ready";
            if(!plan.Ready(f,ore,false,true)) yield break;
            ring=plan;
            ImportLog("dense plan planet="+away.id+" ore="+ore+" miners="+(oldLoads.Length-1-runs.Count+lines.Count)+
                " contacts="+contacts+" veins="+served+"/"+deposit.Length+" expectPM="+(contacts*rate).ToString("0")+
                " lanes="+lines.Count+" tiles="+lines.Sum(l=>l.Path.Length)+" moved="+plan.Miners.Count+
                " turbines="+plan.Power.Count(p=>p.item.ID==Generator)+" dark="+dark+" stage=1");
        }

        internal static bool RingFits(PlanetFactory f,IEnumerable<BuildPreview> parts,HashSet<int> removing)
        {
            var layout=parts.ToArray();
            return removing.Count==0 ? LandingGround.Fits(f,layout) :
                LandingGround.FitsAfterRecovery(f,layout,removing,false);
        }

        private IEnumerable<int> RingPower(Vector3 center,VeinData[] veins,List<BuildPreview> layout,
            List<BuildPreview> power,int grid,int station,int count,Vector3 passive,int look=0,List<int> leaving=null)
        {
            var f=away.factory;
            var pole=LDB.items.Select(2201).prefabDesc;
            var gen=LDB.items.Select(Generator).prefabDesc;
            var reserve=LandingGround.PowerExtension(f,power.ToArray());
            var field=new List<BuildPreview>();
            // Position and reach of every part the next turbine may join.
            var joints=new List<KeyValuePair<Vector3,float>>();
            var lit=look<2 ? null : power.Where(p=>p.item.ID==2201 && (p.lpos-center).magnitude<=pole.powerCoverRadius-.5f)
                .OrderBy(p=>(p.lpos-center).sqrMagnitude).FirstOrDefault();
            if(lit!=null) JoinPower(f,grid,power,leaving,joints,lit.lpos,lit.desc.powerConnectDistance);
            int[] why=new int[7];
            bool close=look>0;
            for(int i=lit==null ? -1 : 0;i<joints.Count && field.Count<=count;i++)
            {
                bool first=i<0;
                var anchor=first ? center : joints[i].Key;
                float radius=first ? pole.powerCoverRadius : Math.Max(gen.powerConnectDistance,joints[i].Value);
                for(int a=0;a<(close ? 72 : 48) && field.Count<=count;a++)
                {
                    if(a%4==0) yield return 0;
                    var point=away.aux.Snap(anchor+Maths.SphericalRotation(anchor,a*15).Forward()*radius*(a<24 ? .9f : a<48 ? .72f : .58f),true);
                    if((point-anchor).magnitude>radius-.3f ||
                        veins.Any(v=>(v.pos-point).sqrMagnitude<(first ? (close ? 12 : 100) : close ? 64 : 196))) { why[0]++; continue; }
                    var part=NaturalPower.Part(first ? 2201 : Generator,point);
                    if(passive!=Vector3.zero && (point-passive).magnitude<part.desc.powerCoverRadius+.5f) { why[1]++; continue; }
                    if(station!=0 && veins.Any(v=>(v.pos-point).sqrMagnitude<196)) { why[2]++; continue; }
                    if(layout.Any(p=>(p.lpos-point).sqrMagnitude<(p.desc.isBelt ? (first ? 3 : 6) : 30))) { why[3]++; continue; }
                    if(blocks!=null && blocks.IndependentMine && !SeparatePower(f,part,grid)) { why[4]++; continue; }
                    if(!RemoteMineSite.Dry(f,part)) { why[5]++; continue; }
                    if(!reserve(part)) { why[6]++; continue; }
                    field.Add(part);
                    joints.Add(new KeyValuePair<Vector3,float>(point,part.desc.powerConnectDistance));
                    if(!first) continue;
                    if(look>1) JoinPower(f,grid,power,leaving,joints,point,part.desc.powerConnectDistance);
                    break;
                }
            }
            if(field.Count==count+1) power.AddRange(field);
            else dimmed="parts="+field.Count+"/"+(count+1)+" pole="+(lit!=null || field.Count>0)+" joints="+joints.Count+
                " range="+why[0]+" dock="+why[1]+"/"+why[2]+" layout="+why[3]+" grid="+why[4]+" water="+why[5]+" ground="+why[6];
        }
        private string dimmed="";
        // The planned and the paid parts one network will consist of.
        private void JoinPower(PlanetFactory f,int grid,List<BuildPreview> power,List<int> leaving,
            List<KeyValuePair<Vector3,float>> joints,Vector3 at,float reach)
        {
            var parts=power.Select(p=>new KeyValuePair<Vector3,float>(p.lpos,p.desc.powerConnectDistance)).ToList();
            if(grid>0)
                foreach(var n in Nodes(f,grid))
                    if(leaving==null || !leaving.Contains(n.entityId))
                        parts.Add(new KeyValuePair<Vector3,float>(f.entityPool[n.entityId].pos,n.connectDistance));
            int from=joints.Count;
            if(!joints.Any(j=>(j.Key-at).sqrMagnitude<.01f)) joints.Add(new KeyValuePair<Vector3,float>(at,reach));
            else from=Math.Max(0,from-1);
            for(int i=from;i<joints.Count;i++)
                for(int k=parts.Count-1;k>=0;k--)
                {
                    float d=(parts[k].Key-joints[i].Key).magnitude;
                    if(d>Math.Max(parts[k].Value,joints[i].Value)-.3f) continue;
                    if(d>.1f) joints.Add(parts[k]);
                    parts.RemoveAt(k);
                }
        }

        internal sealed class RingPlan
        {
            internal readonly List<ImportLane> Lines=new List<ImportLane>();
            internal readonly List<BuildPreview> Power=new List<BuildPreview>();
            internal readonly List<int> WindIds=new List<int>(),Belts=new List<int>(),Miners=new List<int>();
            internal readonly List<int> Installed=new List<int>();
            internal RingPlan Later;
            internal int Contacts,Total,Stage=1,Stops;
            internal bool Started;
            // Whoever took a part away meanwhile has done this step for us.
            internal void Forget(PlanetFactory f)
            {
                if(!Started) return;
                Belts.RemoveAll(i=>FactoryStock.Foreign(f,i) || f.entityPool[i].protoId!=2001);
                Miners.RemoveAll(i=>FactoryStock.Foreign(f,i) || f.entityPool[i].protoId!=Miner);
            }
            internal bool Shorten(int field)
            {
                // The first stage must restore every severed connection. New
                // miners have independent ports and a contiguous pole/generator kit.
                if(Started || Installed.Count>0 || Lines.Count<=1 || Power.Count<field || Lines.Last().Plan[0].objId!=0 ||
                    Lines.Count(l=>l.Plan[0].objId==0)<=Math.Max(1,Miners.Count)) return false;
                if(Later==null) Later=new RingPlan {Total=Total,Contacts=Contacts,Stage=Stage+1};
                Later.Lines.Insert(0,Lines.Last());
                Lines.RemoveAt(Lines.Count-1);
                Later.Power.InsertRange(0,Power.Skip(Power.Count-field));
                Power.RemoveRange(Power.Count-field,field);
                return true;
            }
            // Takes the last step of Shorten back.
            internal void Lengthen(int field)
            {
                Lines.Add(Later.Lines[0]); Later.Lines.RemoveAt(0);
                Power.AddRange(Later.Power.Take(field).ToArray());
                Later.Power.RemoveRange(0,field);
                if(Later.Lines.Count==0) Later=null;
            }
            internal bool Links(PlanetFactory f,StationComponent dock)
            {
                return dock!=null && Lines.All(l=>l.Recoverable(Belts) &&
                    (SurfaceSupply.LocalInputFree(f,dock,l.Inlet) || Belts.Contains(BeltAt(f,dock,l.Inlet))));
            }

            // On abort leave still-connected exports alone. A prefix is paid
            // only up to the last drone, and is recovered from the tail.
            internal void Clean(PlanetFactory f,StationComponent h,RemoteIndustry.Claim claim,int ore)
            {
                var intact=new HashSet<int>();
                foreach(var s in claim.Shafts)
                {
                    int id=s.PaidMiner(h,ore);
                    if(id>0) { intact.Add(id); intact.UnionWith(s.PaidTiles); }
                }
                foreach(var l in claim.Lanes)
                    if(l.PaidMiner(h,ore)>0) intact.UnionWith(l.Plan.Select(p=>p.objId));
                foreach(var l in Lines)
                {
                    var parts=l.Plan;
                    if(parts[0].objId>0 && !Miners.Contains(parts[0].objId)) Miners.Add(parts[0].objId);
                    foreach(int id in parts.Skip(1).Select(p=>p.objId).Reverse())
                        if(id>0 && !Belts.Contains(id)) Belts.Add(id);
                }
                Lines.Clear(); Power.Clear(); Later=null; WindIds.Clear(); Installed.Clear();
                Belts.RemoveAll(i=>intact.Contains(i) || FactoryStock.Foreign(f,i) || f.entityPool[i].protoId!=2001);
                Miners.RemoveAll(i=>intact.Contains(i) || i==claim.Miner || FactoryStock.Foreign(f,i) || f.entityPool[i].protoId!=Miner);
                ImportLog("dense cleanup planet="+claim.Planet+" belts="+Belts.Count+" miners="+Miners.Count);
            }

            internal bool FitsTrip(Player actor,Dictionary<int,int> bill,PlanetFactory f,int ore)
            {
                var space=new Dictionary<int,int>(bill);
                foreach(var g in WindIds.Concat(Miners).Concat(Belts).Where(id=>id>0 && id<f.entityCursor)
                    .Select(id=>(int)f.entityPool[id].protoId).GroupBy(i=>i))
                {
                    int n;
                    space.TryGetValue(g.Key,out n);
                    space[g.Key]=Math.Max(n,actor.package.GetItemCount(g.Key))+g.Count();
                }
                if(Miners.Count+Belts.Count>0)
                    space[ore]=actor.package.GetItemCount(ore)+16+4*Belts.Count+100*Miners.Count;
                return StudyCargo.Fits(actor,space);
            }
            internal bool RecoveryRoom(Player actor,int ore)
            {
                if(Miners.Count+Belts.Count==0) return true;
                var bag=actor.package;
                var returns=new Dictionary<int,int>{{2001,Belts.Count},{Miner,Miners.Count},{ore,16+4*Belts.Count+100*Miners.Count}};
                return StudyCargo.Fits(actor,returns.Where(x=>x.Value>0)
                    .ToDictionary(x=>x.Key,x=>bag.GetItemCount(x.Key)+x.Value));
            }
            internal bool Ready(PlanetFactory f,int ore,bool verify,bool quoting=false)
            {
                if(f==null || f.veinPool==null || f.factorySystem==null || f.powerSystem==null ||
                    (WindIds.Count>0 || Belts.Count>0 || Miners.Count>0) && !RemoteTerrain.Idle(f.planet)) return false;
                if(Installed.Any(i=>FactoryStock.Generation(f,i)<=0)) return false;
                var removed=new HashSet<int>(WindIds.Concat(Belts).Concat(Miners));
                if(removed.Any(i=>i<=0 || i>=f.entityCursor || f.entityPool[i].id!=i || FactoryStock.Foreign(f,i))) return false;
                var parts=Lines.SelectMany(l=>l.Remaining).Concat(Power).ToArray();
                if(parts.Any(p=>!RemoteMineSite.Dry(f,p) || !GameMain.history.ItemUnlocked(p.item.ID)) ||
                    !quoting && parts.GroupBy(p=>p.item.ID).Any(g=>RemoteIndustry.Spendable(AutomationActor.Current,g.Key)<g.Count())) return false;
                foreach(var group in parts.Where(p=>p.item.ID==Miner).SelectMany(p=>p.parameters).GroupBy(i=>i))
                {
                    int id=group.Key;
                    if(id<=0 || id>=f.veinCursor || f.veinPool[id].id!=id || !RemoteMineSite.ShareAfter(f,f.veinPool[id],ore,removed)) return false;
                    var v=f.veinPool[id];
                    int moved=new[]{v.minerId0,v.minerId1,v.minerId2,v.minerId3}.Count(Miners.Contains);
                    if(!RemoteMineSite.Lasts(f,v,v.minerCount-moved+group.Count())) return false;
                }
                if(RemoteProject.PlannedVeins(f).Overlaps(parts.Where(p=>p.item.ID==Miner).SelectMany(p=>p.parameters))) return false;
                return removed.Count==0 ? LandingGround.Fits(f,parts) :
                    LandingGround.FitsAfterRecovery(f,parts,removed,verify);
            }
            internal void SaveRing(PlanetFactory f,BlockRecord r)
            {
                r.Add("stage",Stage,Contacts,Total,Started ? 1 : 0,Stops);
                // One part the person took away meanwhile must not cost the record of all others.
                var live=Installed.Where(id=>FactoryStock.Generation(f,id)>0).ToArray();
                if(live.Length>0) r.Add("online",live).Bytes=FactoryStock.Proof(f,live);
                if(Later!=null) Later.SaveRing(f,r.Add("later"));
                if(Started)
                {
                    var loose=Belts.Concat(Miners).Concat(Lines.SelectMany(l=>l.Plan.Reverse().Select(p=>p.objId)))
                        .Where(i=>i>0 && !FactoryStock.Foreign(f,i)).Distinct().ToArray();
                    if(loose.Length>0) r.Add("prefix",loose).Bytes=FactoryStock.Proof(f,loose);
                }
                var moved=Miners.Where(id=>!FactoryStock.Foreign(f,id)).ToArray();
                if(moved.Length>0) r.Add("move",moved).Bytes=FactoryStock.Proof(f,moved);
                if(Power.Count>0)
                    r.Add("field").Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,Power.ToArray(),Power[0].lpos,"wind")});
                var leaving=WindIds.Where(i=>FactoryStock.Generation(f,i)>0).ToArray();
                if(leaving.Length>0) r.Add("replace",leaving).Bytes=FactoryStock.Proof(f,leaving);
                foreach(var line in Lines)
                {
                    var record=r.Add("route");
                    line.SaveLane(record);
                    if(Belts.Count>0 && line.Plan[0].objId>0) record.Add("relaying");
                }
                var old=Belts.Where(id=>!FactoryStock.Foreign(f,id) && f.entityPool[id].protoId==2001).ToArray();
                if(old.Length>0) r.Add("old",old).Bytes=FactoryStock.Proof(f,old);
            }
            internal static RingPlan ReadRing(PlanetFactory f,StationComponent dock,BlockRecord r)
            {
                if(f==null || dock==null || r==null) return null;
                var plan=new RingPlan();
                var stage=r.Get("stage");
                plan.Started=stage==null && r.Key=="ring" && r.Get("field")==null;
                var live=r.Get("online");
                if(live!=null)
                {
                    if(!FactoryStock.ValidProof(f,live)) return null;
                    plan.Installed.AddRange(live.I);
                }
                if(stage!=null && stage.I.Length>=4)
                {
                    plan.Stage=stage.I[0]; plan.Contacts=stage.I[1]; plan.Total=stage.I[2]; plan.Started=stage.I[3]!=0;
                    if(stage.I.Length>4) plan.Stops=Math.Max(0,stage.I[4]);
                }
                if(plan.Stage<1 || plan.Stage>12) return null;
                if(r.Get("later")!=null) plan.Later=ReadRing(f,dock,r.Get("later"));
                var move=r.Get("move");
                if(move!=null)
                {
                    if(!FactoryStock.ValidProof(f,move) || move.I.Any(i=>f.entityPool[i].protoId!=Miner)) return null;
                    foreach(int id in move.I) FactoryStock.NoteBuilt(f,id);
                    plan.Miners.AddRange(move.I);
                }
                var field=r.Get("field");
                if(field!=null) plan.Power.AddRange(ConstructionLedger.Read(field.Bytes).Single().Parts);
                var wind=r.Get("replace");
                if(wind!=null)
                {
                    if(!FactoryStock.ValidProof(f,wind)) return null;
                    plan.WindIds.AddRange(wind.I);
                }
                var old=r.Get("old");
                if(old!=null)
                {
                    if(!FactoryStock.ValidProof(f,old)) return null;
                    if(old.I.Any(id=>id<=0 || id>=f.entityCursor || f.entityPool[id].protoId!=2001)) return null;
                    foreach(int id in old.I) FactoryStock.NoteBuilt(f,id);
                    plan.Belts.AddRange(old.I);
                }
                foreach(var record in r.All("route"))
                {
                    if(!FactoryStock.ValidProof(f,record.Get("signed"))) return null;
                    var line=ImportLane.LoadLane(f,dock,record);
                    if(line==null) return null;
                    plan.Lines.Add(line);
                }
                return plan.Lines.Count==0 && plan.Power.Count==0 && plan.Miners.Count+plan.Belts.Count==0 ? null : plan;
            }
        }

        private bool WorkRing(ImportOrder o,StationComponent dock)
        {
            var f=away.factory;
            var c=o.Site;
            if(c.Ring!=null) ring=c.Ring;
            if(ring!=null) ring.Forget(f);
            if(ring==null)
            {
                if(!RingSurvey(o,dock)) { checkAt=GameMain.gameTick+1; return true; }
                if(ring==null)
                {
                    if(!o.New && !denseOpening) throw new ProductionSiteUnavailable("dense site changed");
                    return false;
                }
            }
            if(!o.New && c.Ring==null && !ring.Started)
            {
                if(!ring.Ready(f,o.Ore,true) || !ring.Links(f,dock) ||
                    !ring.FitsTrip(worker,new Dictionary<int,int>{{Thruster,1}},f,o.Ore))
                    throw new ProductionSiteUnavailable("dense stage changed");
                c.Ring=ring;
            }
            if(ring.Power.Count>0)
            {
                if(!PayDrone()) return true;
                var p=ring.Power[0];
                if(!RemoteMineSite.Dry(f,p) || blocks!=null && blocks.IndependentMine &&
                    !SeparatePower(f,p,MinerGrid(f,c.Miner))) throw new ProductionSiteUnavailable("dense grid changed");
                ConstructionClearance.Require(f,new[]{p});
                int id=RemoteMineSite.Place(f,worker,new PrebuildData {protoId=(short)p.item.ID,
                    modelIndex=(short)p.item.ModelIndex,pos=p.lpos,rot=p.lrot,rot2=Quaternion.identity});
                if(id<=0) throw new ProductionSiteUnavailable("dense power debit failed");
                PaidNode(f,p,id);
                ring.Installed.Add(id);
                ring.Power.RemoveAt(0);
                return true;
            }
            if(ring.Installed.Any(i=>FactoryStock.Generation(f,i)<=0))
                throw new ProductionSiteUnavailable("dense field removed");
            if(ring.Lines.Count==0 && !ring.Started) { c.Ring=ring=null; return false; }
            if(!ring.Started)
            {
                if(!PayDrone()) return true;
                if(!ring.Ready(f,o.Ore,true) || !ring.Links(f,dock) || !ring.RecoveryRoom(worker,o.Ore))
                    throw new ProductionSiteUnavailable("dense quote changed");
                if(EnemyGround.Active) EnemyGround.Require(f,ring.Lines.SelectMany(l=>l.Remaining).ToArray());
                if(ring.WindIds.Count>0)
                {
                    int id=ring.WindIds[0];
                    var ps=f.powerSystem;
                    int node=f.entityPool[id].powerNodeId;
                    int net=node>0 && node<ps.nodeCursor ? ps.nodePool[node].networkId : 0;
                    if(net<=0 || net>=ps.netCursor || FactoryStock.Generation(f,id)<=0 ||
                        Nodes(f,net).Any(n=>FactoryStock.Foreign(f,n.entityId)))
                        throw new ProductionSiteUnavailable("replacement grid incomplete");
                    // The game drops a consumer unless a directly linked node has it on its list.
                    var going=ps.netPool[net].nodes.FirstOrDefault(n=>n.id==node);
                    if(going==null || going.consumers.Any(k=>!going.conns.Any(n=>n.consumers.Contains(k))))
                        throw new ProductionSiteUnavailable("replacement pole missing");
                    var loads=ps.netPool[net].consumers;
                    if(loads==null || loads.Any(i=>i<=0 || i>=ps.consumerCursor || ps.consumerPool[i].id!=i ||
                        ps.consumerPool[i].entityId<=0 || ps.consumerPool[i].entityId>=f.entityCursor ||
                        FactoryStock.Foreign(f,ps.consumerPool[i].entityId) && !owner.OwnedExport(f,ps.consumerPool[i].entityId)))
                        throw new ProductionSiteUnavailable("replacement grid shared");
                    string dim=GridAfter(f,dock,ring.WindIds.Concat(ring.Installed).Select(i=>PowerNet(f,i)).Concat(new[]{net}),
                        ring.WindIds.Concat(ring.Miners),new List<BuildPreview>(),ring.Lines,false,ring.Installed);
                    if(dim!=null) throw new ProductionSiteUnavailable("replacement output short "+dim);
                    int type=f.entityPool[id].protoId;
                    if(type!=Wind && type!=2201) throw new ProductionSiteUnavailable("dense pole changed");
                    TakeRingPart(f,id,type,o.Ore);
                    ring.WindIds.RemoveAt(0);
                    ImportLog("ring cleared planet="+away.id+" turbines=1 belts=0");
                    return true;
                }
                if(ring.Belts.Count>0)
                {
                    var intact=new HashSet<int>();
                    foreach(var s in c.Shafts) if(s.PaidMiner(dock,o.Ore)>0) intact.UnionWith(s.PaidTiles);
                    foreach(var l in c.Lanes) if(l.PaidMiner(dock,o.Ore)>0) intact.UnionWith(l.Plan.Skip(1).Select(p=>p.objId));
                    if(!intact.IsSupersetOf(ring.Belts) ||
                        ReactorFuel.Room(worker.package,LDB.items.Select(2001))<ring.Belts.Count)
                        throw new ProductionSiteUnavailable("dense recovery space or link changed");
                }
                if(!o.New)
                {
                    // A pole of an earlier stage or of the first mine may cover the new place already.
                    int main=MinerGrid(f,dock.entityId),first=MinerGrid(f,c.Miner);
                    var poles=new[]{main,first}.Concat(ring.Installed.Select(i=>PowerNet(f,i))).Where(n=>n>0).Distinct()
                        .SelectMany(n=>Nodes(f,n)).Where(n=>n.coverRadius>1).ToArray();
                    if(main==0 || first==0 || ring.Lines.Any(l=>l.Plan[0].objId==0 &&
                        !poles.Any(n=>(f.entityPool[n.entityId].pos-l.Position).magnitude<n.coverRadius)))
                        throw new ProductionSiteUnavailable("dense coverage changed");
                }
                if(ring.Miners.Any(i=>f.entityPool[i].protoId!=Miner ||
                    Enumerable.Range(1,15).Any(k=>f.entityConnPool[16*i+k]!=0)))
                    throw new ProductionSiteUnavailable("dense miner tapped");
                ring.Started=true;
                c.Ring=ring;
            }
            else if(!PayDrone()) return true;
            if(ring.Belts.Count>0)
            {
                int id=ring.Belts[0];
                if(id<=0 || id>=f.entityCursor || FactoryStock.Foreign(f,id))
                    throw new ProductionSiteUnavailable("ring belt changed");
                for(int k=0;k<16;k++)
                {
                    bool send; int peer,slot;
                    f.ReadObjectConn(id,k,out send,out peer,out slot);
                    if(peer!=0 && (k>1 || k==0 && peer!=dock.entityId ||
                        k==1 && !ring.Belts.Contains(peer) && !ring.Miners.Contains(peer) && !ring.Lines.Any(l=>l.Plan[0].objId==peer)))
                        throw new ProductionSiteUnavailable("dense belt tapped");
                }
                TakeRingPart(f,id,2001,o.Ore);
                ring.Belts.RemoveAt(0);
                if(ring.Belts.Count==0) ImportLog("ring cleared planet="+away.id+" turbines=0 belts="+beltCount);
                return true;
            }
            if(ring.Miners.Count>0)
            {
                int id=ring.Miners[0];
                if(id<=0 || id>=f.entityCursor || Enumerable.Range(0,16).Any(k=>f.entityConnPool[16*id+k]!=0))
                    throw new ProductionSiteUnavailable("dense miner connected");
                TakeRingPart(f,id,Miner,o.Ore);
                ring.Miners.RemoveAt(0);
                ImportLog("ring cleared planet="+away.id+" miner="+id);
                return true;
            }
            if(ring.Lines.Count==0)
            {
                c.Ring=ring=null;
                if(blocks!=null) blocks.RingMiss(o,"recovered incomplete lane");
                throw new ProductionSiteUnavailable("dense cleanup complete");
            }
            var lane=ring.Lines[0];
            var part=lane.Plan[0];
            if(part.objId>0 && FactoryStock.Foreign(f,part.objId))
                throw new ProductionSiteUnavailable("ring miner changed");
            if(part.objId==0 && (!RemoteMineSite.SharedTargets(f,part.parameters,o.Ore) ||
                blocks!=null && blocks.IndependentMine && !SeparatePower(f,part,MinerGrid(f,c.Miner))))
                throw new ProductionSiteUnavailable("dense vein changed");
            if(EnemyGround.Active) EnemyGround.Require(f,lane.Remaining);
            if(!lane.Build(worker)) return true;
            c.Lanes.Add(lane);
            ring.Lines.RemoveAt(0);
            SharedLog(f,o.Ore,part.objId);
            FactoryStock.Changed(f);
            if(ring.Lines.Count!=0) return true;
            var actual=ImportLane.ContactsAt(f,c,o.Ore);
            ImportLog("dense rebuilt planet="+away.id+" ore="+o.Ore+" contacts="+actual.Values.Sum()+
                " veins="+actual.Count+"/"+ring.Total+" stage="+ring.Stage+" complete="+(ring.Later==null));
            c.Ring=ring.Later;
            ring=null;
            return false;
        }
        // The outpost's grid once every old part has gone, null = fine. Islands may stay apart, but each has to
        // carry all miners it covers and nobody may lose the last pole. The station lives on what they leave over.
        private string GridAfter(PlanetFactory f,StationComponent dock,IEnumerable<int> nets,IEnumerable<int> going,
            List<BuildPreview> planned,List<ImportLane> lanes,bool ships,ICollection<int> added=null)
        {
            var ps=f.powerSystem;
            float radius=f.planet.realRadius+.2f;
            var gone=new HashSet<int>(going);
            var at=new List<Vector3>();
            var link=new List<float>();
            var cover=new List<float>();
            var output=new List<long>();
            var loads=new List<KeyValuePair<Vector3,long>>();
            var names=new List<int>();
            var field=new Dictionary<int,long>();
            foreach(int net in nets.Distinct().ToArray())
            {
                if(net<=0 || net>=ps.netCursor || ps.netPool[net]==null || ps.netPool[net].id!=net) continue;
                foreach(var n in Nodes(f,net))
                {
                    if(gone.Contains(n.entityId)) continue;
                    var e=f.entityPool[n.entityId];
                    int g=e.powerGenId;
                    at.Add(e.pos.normalized*radius); link.Add(n.connectDistance); cover.Add(n.coverRadius);
                    output.Add(g<=0 || g>=ps.genCursor || ps.genPool[g].id!=g ? 0 : ps.genPool[g].photovoltaic ?
                        (long)(ps.genPool[g].genEnergyPerTick*(f.planet.luminosity*.45f)) : SurfacePower.FirmCapacity(f,g));
                    if(added!=null && added.Contains(n.entityId)) field[n.entityId]=output[output.Count-1];
                }
                if(ps.netPool[net].consumers==null) continue;
                foreach(int i in ps.netPool[net].consumers)
                {
                    if(i<=0 || i>=ps.consumerCursor || ps.consumerPool[i].id!=i) continue;
                    var c=ps.consumerPool[i];
                    if(c.entityId<=0 || c.entityId>=f.entityCursor || gone.Contains(c.entityId)) continue;
                    var e=f.entityPool[c.entityId];
                    loads.Add(new KeyValuePair<Vector3,long>(c.plugPos.normalized*radius,e.stationId>0 && owner.OwnedExport(f,c.entityId) ? -1 :
                        e.minerId>0 ? c.workEnergyPerTick : Math.Max(c.idleEnergyPerTick,c.requiredEnergy)));
                    names.Add(c.entityId);
                }
            }
            long each=0;
            foreach(var p in planned)
            {
                long made=p.item.ID!=Generator ? 0 : (long)(p.desc.genEnergyPerTick*(Generator==Wind ? away.windStrength : away.luminosity*.45f));
                each=Math.Max(each,made);
                at.Add(p.lpos.normalized*radius); link.Add(p.desc.powerConnectDistance); cover.Add(p.desc.powerCoverRadius); output.Add(made);
            }
            foreach(var l in lanes)
                if(l.Plan[0].objId==0)
                { loads.Add(new KeyValuePair<Vector3,long>(l.Position.normalized*radius,l.Plan[0].desc.workEnergyPerTick)); names.Add(0); }
            var root=new int[at.Count];
            for(int i=0;i<root.Length;i++) root[i]=i;
            Func<int,int> top=i=>{ while(root[i]!=i) i=root[i]=root[root[i]]; return i; };
            for(int i=0;i<root.Length;i++)
                for(int k=0;k<i;k++)
                {
                    float reach=Math.Max(link[i],link[k])-.05f;
                    if((at[i]-at[k]).sqrMagnitude<=reach*reach) root[top(i)]=top(k);
                }
            var left=new long[at.Count];
            for(int i=0;i<left.Length;i++) left[top(i)]+=output[i];
            var docks=new List<int>();
            var others=new List<KeyValuePair<int,int>>();
            for(int k=0;k<loads.Count;k++)
            {
                var over=new HashSet<int>();
                for(int i=0;i<at.Count;i++)
                    if(cover[i]>1 && (at[i]-loads[k].Key).sqrMagnitude<=(cover[i]-.05f)*(cover[i]-.05f)) over.Add(top(i));
                if(over.Count==0) return "uncovered="+names[k];
                foreach(int island in over)
                    if(loads[k].Value>0) left[island]-=loads[k].Value;
                    else if(dock!=null && names[k]==dock.entityId) docks.Add(island);
                    else others.Add(new KeyValuePair<int,int>(names[k],island));
            }
            string loose=Unlinked(f,gone,at,link,cover,loads,names);
            if(loose!=null) return loose;
            for(int i=0;i<left.Length;i++)
                if(top(i)==i && left[i]<0) return "short="+left[i]+" islands="+Enumerable.Range(0,left.Length).Count(x=>top(x)==x);
            if(each==0) each=(long)(LDB.items.Select(Generator).prefabDesc.genEnergyPerTick*(Generator==Wind ? away.windStrength : away.luminosity*.45f));
            // A second station on the same grid keeps what it had, up to one charging field.
            foreach(var o in others)
            {
                long had=Math.Max(0,-ImportOrder.GapWithout(f,o.Key,owner,0)-Joined(f,o.Key,field));
                if(left[o.Value]<Math.Min(had,each*ChargingFieldSize())) return "other station="+o.Key+" left="+left[o.Value]+"/"+had;
            }
            if(docks.Count==0) return null;
            // What it had before this stage. During the removal the new field stands already and does not count.
            long before=Math.Max(0,-ImportOrder.GapWithout(f,dock.entityId,owner,0)-Joined(f,dock.entityId,field));
            long floor=Math.Min(before,each*(ships || dock.idleShipCount+dock.workShipCount>0 ? ChargingFieldSize() : 1));
            long rest=docks.Min(i=>left[i]);
            return rest<floor ? "station="+rest+"/"+floor : null;
        }
        // The part of the new field that hangs on the grid of a station.
        private static long Joined(PlanetFactory f,int station,Dictionary<int,long> field)
        {
            int net=MinerGrid(f,station);
            return net<=0 ? 0 : field.Where(p=>PowerNet(f,p.Key)==net).Sum(p=>p.Value);
        }
        // The game drops a consumer of a removed pole unless a directly linked pole covers it too.
        private static string Unlinked(PlanetFactory f,HashSet<int> gone,List<Vector3> at,List<float> link,List<float> cover,
            List<KeyValuePair<Vector3,long>> loads,List<int> names)
        {
            var ps=f.powerSystem;
            float radius=f.planet.realRadius+.2f;
            var nodes=gone.Where(i=>i>0 && i<f.entityCursor && f.entityPool[i].id==i && f.entityPool[i].powerNodeId>0 &&
                f.entityPool[i].powerNodeId<ps.nodeCursor).Select(i=>ps.nodePool[f.entityPool[i].powerNodeId]).ToArray();
            var spots=nodes.Select(n=>f.entityPool[n.entityId].pos.normalized*radius).ToArray();
            for(int a=0;a<nodes.Length;a++)
                for(int k=0;k<loads.Count;k++)
                {
                    var p=loads[k].Key;
                    if(names[k]<=0 || (p-spots[a]).sqrMagnitude>nodes[a].coverRadius*nodes[a].coverRadius) continue;
                    bool kept=false;
                    for(int i=0;!kept && i<at.Count;i++)
                    {
                        float reach=Math.Max(link[i],nodes[a].connectDistance)-.05f,area=cover[i]-.05f;
                        kept=cover[i]>1 && (at[i]-p).sqrMagnitude<=area*area && (at[i]-spots[a]).sqrMagnitude<=reach*reach;
                    }
                    // The poles leave one after the other. A later one still holds it, and then answers for it.
                    for(int b=a+1;!kept && b<nodes.Length;b++)
                    {
                        float reach=Math.Max(nodes[b].connectDistance,nodes[a].connectDistance)-.05f,area=nodes[b].coverRadius-.05f;
                        kept=nodes[b].coverRadius>1 && (spots[b]-p).sqrMagnitude<=area*area && (spots[b]-spots[a]).sqrMagnitude<=reach*reach;
                    }
                    if(!kept) return "unlinked="+names[k];
                }
            return null;
        }
        private static int PowerNet(PlanetFactory f,int id)
        {
            int node=id>0 && id<f.entityCursor ? f.entityPool[id].powerNodeId : 0;
            return node>0 && node<f.powerSystem.nodeCursor ? f.powerSystem.nodePool[node].networkId : 0;
        }
        internal static int BeltAt(PlanetFactory f,StationComponent dock,int inlet)
        {
            int belt=dock.slots[inlet].beltId;
            return belt>0 && belt<f.cargoTraffic.beltCursor ? f.cargoTraffic.beltPool[belt].entityId : 0;
        }
        private void TakeRingPart(PlanetFactory f,int id,int itemId,int ore)
        {
            if(!RemoteTerrain.Idle(away) || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                !worker.isAlive || worker.factory!=home.factory ||
                id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id ||
                GameMain.sandboxToolsEnabled || FactoryStock.Foreign(f,id) || f.entityPool[id].protoId!=itemId ||
                ReactorFuel.Room(worker.package,LDB.items.Select(itemId))<1 ||
                itemId==Miner && ReactorFuel.Room(worker.package,LDB.items.Select(ore))<100 ||
                itemId==2001 && ReactorFuel.Room(worker.package,LDB.items.Select(ore))<16)
                throw new ProductionSiteUnavailable("ring removal unsafe");
            int item=0,left;
            if(worker.controller!=null && worker.controller.actionBuild!=null && worker.controller.actionInspect!=null &&
                GameMain.preferences!=null) f.DismantleFinally(worker,id,ref item);
            else
            {
                f.BeforeDismantleObject(id);
                f.TakeBackItemsInEntity(worker,id);
                item=f.entityPool[id].protoId;
                f.RemoveEntityWithComponents(id,true);
                f.OnDismantleObject(id);
            }
            if(item!=itemId || f.entityPool[id].id==id || worker.package.AddItemStacked(item,1,0,out left)!=1)
                throw new ProductionSiteUnavailable("ring recovery failed");
            if(item==2001) beltCount++;
            ConstructionRecovery.Invalidate(f,id);
            ConstructionClearance.Changed(f,id);
            FactoryStock.Changed(f);
        }

        private IEnumerator<int> mineSearch;
        private IEnumerable<int> IndependentSites(PlanetFactory f,int ore)
        {
            if(ore==1116 && StellarTrip)
            {
                foreach(var pump in RemoteMineSite.AcidSites(f))
                {
                    if(pump!=null) { mine=pump; yield break; }
                    yield return 0;
                }
                yield break;
            }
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
                    if(!RemoteMineSite.Dry(f,part) || !LandingGround.Fits(f,new[]{part}) || !SeparatePower(f,part)) continue;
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
            if(EnemyGround.Active && fallback==null && veins.Any(v=>v.productId==ore && v.minerCount==0 &&
                !planned.Contains(v.id) && EnemyGround.SurveyEnemy(f,v.pos)))
                EnemyGround.NoSite(f);
            if(fallback!=null)
            {
                ImportLog("lifeline no exit fallback planet="+away.id);
                mine=RemoteMineSite.LoadMine(f,fallback);
            }
            if(mine==null && manifest!=null && !StellarTrip)
                foreach(int step in SharedSites(f,ore)) yield return step;
        }
        // Only a fresh MineFleet order carries the extra tower, primary belt
        // and generator allowance. Never divert an early courier or lifeline.
        private IEnumerable<int> SharedSites(PlanetFactory f,int ore)
        {
            if(ore<1001 || ore>1004) yield break;
            var order=manifest[orderIndex];
            double room=FreightRoom(order);
            string why=blocks.SharedMineNeed(ore)<=0 ? "need covered" : room<30d*game.history.miningSpeedScale ?
                "no freight capacity" : f.veinPool==null || f.factorySystem==null || f.powerSystem==null ||
                away.aux==null || away.data==null || !MuzzleClearance.Ready(f) ? "terrain unavailable" : null;
            if(why==null)
            {
                why="no owned socket with four hours";
                var planned=PlannedVeins(f);
                var banks=f.veinPool.Take(f.veinCursor).Where(v=>v.minerCount>0 && !planned.Contains(v.id) &&
                    RemoteMineSite.Shareable(f,v,ore)).GroupBy(v=>v.groupIndex)
                    .OrderByDescending(g=>g.Count(v=>v.minerCount==1)).ThenByDescending(g=>g.Sum(v=>(long)v.amount));
                foreach(var bank in banks)
                {
                    why="no clear miner, power or belt exit";
                    yield return 0;
                    foreach(var site in ImportLane.SharedChoices(f,ore,bank.First().pos,planned,true,room))
                    {
                        yield return 0;
                        var part=NaturalPower.Part(Miner,site.Position);
                        part.lrot=part.lrot2=site.Rotation;
                        part.parameters=site.Veins; part.paramCount=site.Veins.Length;
                        if(RemoteMineSite.Reserved(f,site.Position) || !RemoteMineSite.Dry(f,part) ||
                            !LandingGround.Fits(f,new[]{part}) || blocks.IndependentMine && !SeparatePower(f,part)) continue;
                        var plan=new List<BuildPreview>{part};
                        bool powered=false;
                        foreach(bool done in RemoteMineSite.ExtendGridSteps(f,site.Position,plan,part.desc.workEnergyPerTick,
                            new List<Vector3>(),null,false))
                        {
                            if(done) { powered=true; break; }
                            yield return 0;
                        }
                        if(!powered || blocks.IndependentMine && plan.Skip(1).Any(p=>!SeparatePower(f,p)) ||
                            !RemoteOreStation.HasExit(f,part,plan.Skip(1)) || !RemoteMineSite.SharedTargets(f,site.Veins,ore)) continue;
                        var quote=new BlockRecord {I=new[]{ore,0}};
                        quote.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,plan.ToArray(),site.Position,"mine")});
                        mine=RemoteMineSite.LoadMine(f,quote);
                        mine.Shared=true;
                        yield break;
                    }
                }
            }
            order.Empty=why.StartsWith("no owned",StringComparison.Ordinal) || why.StartsWith("no clear",StringComparison.Ordinal);
            ImportLog("shared search empty planet="+away.id+" ore="+order.Ore+" reason="+why);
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
        // RemoteOreStation commissions only within one system. Use the paid
        // ImportLane builder here too, starting at the commissioned primary.
        private IEnumerator<BuildPreview[]> warpSearch;
        private static bool WarpFootprint(PlanetFactory f,BuildPreview pad)
        {
            if(!RemoteMineSite.Dry(f,pad) || !ConstructionClearance.Fits(f,new[]{pad})) return false;
            var grid=f.powerSystem;
            for(int i=1;i<grid.nodeCursor;i++)
            {
                var n=grid.nodePool[i];
                if(n.id==i && n.entityId>0 && (f.entityPool[n.entityId].pos-pad.lpos).magnitude<n.coverRadius+.5f) return false;
            }
            for(int i=1;i<f.transport.stationCursor;i++)
            {
                var s=f.transport.stationPool[i];
                if(s!=null && s.id==i && (f.entityPool[s.entityId].pos-pad.lpos).sqrMagnitude<841) return false;
            }
            for(int i=1;i<f.prebuildCursor;i++)
            {
                var p=f.prebuildPool[i];
                if(p.id==i && (p.pos-pad.lpos).sqrMagnitude<841 && LDB.items.Select(p.protoId).prefabDesc.isStation) return false;
            }
            return true;
        }
        private IEnumerable<BuildPreview[]> WarpSites(PlanetFactory f,RemoteIndustry.Claim c)
        {
            var e=f.entityPool[c.Miner];
            var grid=new BeltSurfaceGrid(away,e.pos,e.rot.Forward(),true);
            var socket=LDB.items.Select(e.protoId).prefabDesc.portPoses[0];
            BeltRouting.Cell start; int heading;
            if(!grid.TryPort(e.pos+e.rot*socket.position,e.rot*socket.forward,out start,out heading)) yield break;
            var belt=LDB.items.Select(2001);
            var clear=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> free=cell=>{
                bool ok;
                if(!grid.Contains(cell)) return false;
                if(clear.TryGetValue(cell,out ok)) return ok;
                var at=grid.World(cell);
                return clear[cell]=ConstructionClearance.BeltFits(f,at+at.normalized*.4f,cell.Equals(start) ? e.id : c.Station) &&
                    RemoteMineSite.Dry(f,new BuildPreview{lpos=at,desc=belt.prefabDesc});
            };
            if(!free(start)) yield break;
            for(int k=0;k<(c.Station>0 ? 1 : 360);k++)
            {
                yield return null;
                double angle=k*Math.PI/12;
                int radius=11+k/24*2;
                var cell=new BeltRouting.Cell((int)Math.Round(radius*Math.Sin(angle)),(int)Math.Round(radius*Math.Cos(angle)));
                if(!grid.Contains(cell)) continue;
                var pad=NaturalPower.Part(2104,c.Station>0 ? c.PortAt : away.aux.Snap(grid.World(cell),true));
                if(c.Station>0) pad.lrot=pad.lrot2=f.entityPool[c.Station].rot;
                else if(!WarpFootprint(f,pad)) continue;
                var ports=pad.desc.portPoses;
                foreach(int i in Enumerable.Range(0,ports.Length).OrderBy(j=>(pad.lpos+pad.lrot*ports[j].position-e.pos).sqrMagnitude))
                {
                    yield return null;
                    var end=pad.lpos+pad.lrot*ports[i].position;
                    BeltRouting.Cell goal; int dir;
                    if(!grid.TryPort(end,pad.lrot*ports[i].forward,out goal,out dir) || !free(goal)) continue;
                    var throat=new HashSet<BeltRouting.Cell>();
                    for(var t=goal;grid.Contains(t) && !SurfaceSupply.OutsideFacility(grid.World(t),pad,.5f);t=BeltSurfaceGrid.Step(t,dir))
                        throat.Add(t);
                    foreach(var path in BeltRouting.FindSteps(start,heading,goal,dir^2,x=>free(x) &&
                        (throat.Contains(x) || SurfaceSupply.OutsideFacility(grid.World(x),pad,.5f)),720,grid.Neighbors,32))
                    {
                        if(path==null) { yield return null; continue; }
                        if(path.Length<2 || path.Length>64 || path.Distinct().Count()!=path.Length) continue;
                        var run=SurfaceSupply.MakeBelt(belt,c.Station==0 ? pad : null,path,grid);
                        run[0].inputObjId=e.id;
                        var tail=run.Last();
                        tail.outputObjId=c.Station; tail.outputToSlot=i;
                        tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end-tail.lpos,tail.lpos.normalized),tail.lpos.normalized);
                        var layout=new[]{pad}.Concat(run).ToArray();
                        if(!ConstructionClearance.Fits(f,c.Station==0 ? layout : run)) continue;
                        yield return layout;
                        yield break;
                    }
                }
            }
        }
        private void OpenWarpPort(PlanetFactory f,ImportOrder order)
        {
            var c=order.Site;
            int ore=order.Ore;
            var h=c.Port(f,c.Gid);
            if(!c.Matches(f,false) || FactoryStock.Foreign(f,c.Miner) || c.Station>0 && (h==null ||
                FactoryStock.Foreign(f,c.Station) || owner.FindStation(order.Key,h)!=c || h.storage[0].itemId!=ore ||
                h.storage[0].remoteLogic!=ELogisticStorage.None || h.storage[0].localLogic!=ELogisticStorage.None ||
                h.storage.Skip(1).Any(s=>s.itemId!=0) || h.idleShipCount+h.workShipCount!=0))
                throw new ProductionSiteUnavailable("warp claim changed");
            if(surveyAt==0) surveyAt=GameMain.gameTick;
            long night=away.windStrength<=0 ? (long)(60*Math.Min(7200,Math.Abs(away.rotationPeriod))) : 0;
            if(GameMain.gameTick-surveyAt>36000+night) throw new ProductionSiteUnavailable("warp survey timeout");
            if(lanePlan==null && c.WarpLane!=null) lanePlan=c.WarpLane;
            if(lanePlan==null)
            {
                if(!ConstructionClearance.Warm(f)) return;
                if(warpSearch==null) warpSearch=WarpSites(f,c).GetEnumerator();
                if(warpSearch.Current==null && !warpSearch.MoveNext())
                    throw new ProductionSiteUnavailable("no warp berth");
                var layout=warpSearch.Current;
                if(layout==null) return;
                var pad=layout[0];
                if(h==null)
                {
                    if(!PayDrone()) return;
                    if(!WarpFootprint(f,pad) || RemoteIndustry.Spendable(worker,2104)<1 ||
                        RemoteIndustry.Spendable(worker,2001)<layout.Length-1)
                        throw new ProductionSiteUnavailable("warp berth changed");
                    ConstructionClearance.Require(f,layout);
                    int id=RemoteMineSite.Place(f,worker,new PrebuildData {protoId=2104,modelIndex=(short)pad.item.ModelIndex,
                        pos=pad.lpos,rot=pad.lrot,rot2=Quaternion.identity});
                    h=RemoteOreStation.Lookup(f,id);
                    if(h==null || h.storage.Any(s=>s.itemId!=0)) throw new ProductionSiteUnavailable("warp ILS missing");
                    c.Station=id; c.PortAt=pad.lpos; c.Gid=h.gid;
                    f.transport.SetStationStorage(h.id,0,ore,pad.desc.stationMaxItemCount,ELogisticStorage.None,ELogisticStorage.None,worker);
                    MinimumMineCharge(f,h);
                }
                c.WarpLane=lanePlan=ImportLane.FromPrimary(f,h,c,ore,layout.Skip(1).ToArray());
                warpSearch.Dispose(); warpSearch=null;
                return;
            }
            if(h==null) throw new ProductionSiteUnavailable("warp port lost");
            if(lanePlan.Gaps>0)
            {
                if(PayDrone()) lanePlan.MendBelt(worker);
                return;
            }
            if(lanePlan.Remaining.Length>0)
            {
                if(EnemyGround.Active) EnemyGround.Require(f,lanePlan.Remaining);
                if(PayDrone()) lanePlan.Build(worker);
                return;
            }
            if(lanePlan.PaidMiner(h,ore)!=c.Miner) throw new ProductionSiteUnavailable("warp inlet changed");
            if(h.storage[0].count==0) { checkAt=GameMain.gameTick+15; return; }
            int inc,lot=Math.Min(2,h.warperMaxCount-h.warperCount);
            if(lot>0) h.warperCount+=worker.package.TakeItem(1210,Math.Min(lot,RemoteIndustry.Spendable(worker,1210)),out inc);
            PlanetaryFreight.BlockWorks.Configure(h,receiver);
            f.transport.SetStationStorage(h.id,0,ore,h.storage[0].max,ELogisticStorage.None,ELogisticStorage.Supply,worker);
            if(WarpPlan.Rare(ore) ? !RemoteIndustry.Supplying(f,c,ore) : !RemoteOreStation.Connected(f,ore,c.Miner,c.Station))
                throw new ProductionSiteUnavailable("warp belt changed");
            if(WarpPlan.Rare(ore)) order.Done=Complete=true;
            order.Opened=true; surveyAt=0; progressAt=GameMain.gameTick; lanePlan=null; mine=null;
            FactoryStock.Changed(f);
            if(StellarTrip && h.gid>0 && h.storage[0].itemId==ore && h.storage[0].remoteLogic==ELogisticStorage.Supply &&
                receiver!=null && owner.Owns(home,receiver) && receiver.warperNecessary && receiver.storage!=null &&
                receiver.storage.Any(s=>s.itemId==ore && s.remoteLogic==ELogisticStorage.Demand) &&
                receiver.workShipCount+receiver.idleShipCount>0 && receiver.tripRangeShips>(home.uPosition-away.uPosition).magnitude)
            {
                if(ore!=1116) CompanionNews.Tell("warp.mine",ore,0,away.id);
                else if(away.waterItemId==1116 && f.entityPool[c.Miner].protoId==2306)
                    CompanionNews.Tell("warp.acid",1116,0,away.id);
            }
            ImportLog("warp commissioned planet="+away.id+" ore="+ore+" gid="+h.gid+" warpers="+h.warperCount+
                " ships="+(receiver.idleShipCount+receiver.workShipCount)+" roundSeconds="+
                FreightNetwork.FlightSeconds(home,away,receiver,ore,game.history).ToString("0"));
        }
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
                if(c.Miner>0) mine=RemoteMineSite.Existing(f,ore,c.Miner);
                else if(StellarTrip || blocks.IndependentMine || mineSearch!=null)
                {
                    if(!SurveyIndependent(f,ore)) return;
                }
                else
                {
                    mine=RemoteMineSite.SurveyForOrder(f,ore,true);
                    if(mine==null) { mineSearch=SharedSites(f,ore).GetEnumerator(); return; }
                }
                if(mine==null) throw new ProductionSiteUnavailable("no free deposit");
                ImportLog("prospect ore="+ore+" veins="+mine.Veins.Length+" planet="+away.id);
            }
            if(mine.Entity>0 && (!c.Matches(f,false) || c.Miner!=mine.Entity))
                throw new ProductionSiteUnavailable("primary mine changed");
            if(mine.Bill.Count!=0)
            {
                if(mine.Bill.Any(e=>RemoteIndustry.Spendable(worker,e.Key)<e.Value))
                    throw new ProductionSiteUnavailable("mine kit changed");
                if(EnemyGround.Active) mine.CheckGround();
                if(!PayDrone()) return;
                var node=StellarTrip || blocks.IndependentMine ? CheckMinePower(f) : null;
                if(order.Dense>0 && node==null && mine.Entity>0 && mine.Bill.Count>0)
                {
                    var quote=new BlockRecord();
                    mine.SaveMine(quote);
                    node=ConstructionLedger.Read(quote.Bytes).Single().Parts[1];
                }
                if(mine.Entity==0 && !order.CanStart(owner)) throw new ProductionSiteUnavailable("changed mine reservation");
                if(mine.Entity==0 && mine.Shared && (order.Dense>0 ? blocks.RingNeed(ore) : blocks.SharedMineNeed(ore))<=0)
                    throw new ProductionSiteUnavailable("shared demand covered");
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
                        c.Shared=mine.Shared;
                        if(branch!=0) owner.AttachPaidBranch(order.Key,branch,c);
                    }
                }
                return;
            }
            if(StellarTrip) { OpenWarpPort(f,order); return; }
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
                if(EnemyGround.Active) CheckPortGround(f);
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
            if(c.Shared) SharedLog(f,ore,c.Miner);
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
        private void CheckPortGround(PlanetFactory f)
        {
            if(port.Entity==0) EnemyGround.Require(f,new[]{NaturalPower.Part(StationSupply.StationItem,port.Position)});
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
            var reserve=LandingGround.PowerExtension(f,lane.Plan);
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
                            NaturalPower.Geothermal(away,p.lpos,p.lrot)<due || !RemoteMineSite.Dry(f,p) || !Apart(f,p) ||
                            !LandingGround.Fits(f,new[]{p})) continue;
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
                    if(extension!=null && (!RemoteMineSite.Dry(f,extension) || !Apart(f,extension) ||
                        !LandingGround.Fits(f,new[]{extension}))) continue;
                    for(int a=0;a<12;a++)
                    {
                        yield return null;
                        var at=away.aux.Snap(center+Maths.SphericalRotation(center,30*a).Forward()*Math.Min(connect*.8f,cover*.88f),true);
                        var core=NaturalPower.Part(2211,at);
                        if((at-center).magnitude>connect-.2f || !RemoteMineSite.Dry(f,core) || !Apart(f,core) ||
                            !LandingGround.Fits(f,new[]{core})) continue;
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
                                    !Apart(f,sorter) || !LandingGround.Fits(f,plan)) continue;
                                try { LandingGround.RequireUnpaid(f,plan); }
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
            if(EnemyGround.Active) EnemyGround.Require(f,fuelPlan);
            if(!FlyParts(fuelPlan.Length,GameMain.gameTick)) return false;
            buildAt=0;
            var plan=fuelPlan;
            fuelPlan=null;
            var c=order.Site;
            if(plan.Any(p=>!Apart(f,p) ||
                RemoteIndustry.Spendable(worker,p.item.ID)<1 || !RemoteMineSite.Dry(f,p) ||
                !RemoteTerrain.CanPlace(away,p.lpos,p.item.ID) || p.desc.isInserter &&
                !RemoteTerrain.CanPlace(away,p.lpos2,p.item.ID)) || RemoteIndustry.Spendable(worker,1802)<order.Rods ||
                !LandingGround.Fits(f,plan))
            {
                FallBack(order);
                return true;
            }
            LandingGround.RequireUnpaid(f,plan);
            // Once payment starts, interrupted work must not buy another plant.
            c.WindOnly=true;
            foreach(var p in plan)
            {
                if(p.desc.isInserter) p.objId=RemoteSmelter.PlaceFuelArm(f,worker,p);
                else p.objId=RemoteMineSite.Place(f,worker,UnloadedConstruction.Request(f,p));
                if(p.objId<=0) throw new ProductionSiteUnavailable("mine fuel placement");
                if(order.Repair>0) repairPlaced=true;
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
        private double FreightRoom(ImportOrder order)
        {
            int ships=order.Ships+receiver.idleShipCount+receiver.workShipCount;
            double capacity=60d*ships*game.history.logisticShipCarries/
                Math.Max(1,FreightNetwork.FlightSeconds(home,away,receiver,order.Ore,game.history));
            return capacity-30d*game.history.miningSpeedScale*ImportLane.ContactsAt(away.factory,order.Site,order.Ore).Values.Sum();
        }
        private static void SharedLog(PlanetFactory f,int ore,int entity)
        {
            var m=f.factorySystem.minerPool[f.entityPool[entity].minerId];
            var live=m.veins.Take(m.veinCount).Where(i=>i>0 && i<f.veinCursor && f.veinPool[i].id==i &&
                f.veinPool[i].amount>0).Select(i=>f.veinPool[i]).ToArray();
            ImportLog("shared deposit planet="+f.planet.id+" ore="+ore+" veins="+live.Length+
                " sockets="+live.Sum(v=>v.minerCount)+" reserveK="+live.Sum(v=>(long)v.amount/Math.Max(1,v.minerCount))/1000+
                " addPM="+(30d*GameMain.history.miningSpeedScale*live.Length).ToString("0"));
        }
        private bool LaneAllowed(PlanetFactory f,ImportOrder order,ImportLane lane)
        {
            if(!order.Site.Shared) return !blocks.IndependentMine || PrivateLane(f,order,lane);
            var part=lane.Plan[0];
            return part.objId>0 || RemoteMineSite.SharedTargets(f,part.parameters,order.Ore) &&
                (!blocks.IndependentMine || SeparatePower(f,part,MinerGrid(f,order.Site.Miner)));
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
                        if(order.Site.Mills.Any(m=>m.Entity==order.Anchor))
                        {
                            order.Site.RepairSent=false;
                            blocks.DelayMill(order.Site.Gid);
                            throw new ProductionSiteUnavailable("no mill power site");
                        }
                        if(!order.Backup && !order.Site.WindOnly && order.Site.Fuel==null)
                        {
                            order.Site.Crowded=true;
                            order.Site.WindAnchor=order.Anchor;
                            order.Site.WindCount=order.Repair;
                            ImportLog("wind crowded repair gid="+dock.gid);
                        }
                        if(order.Site.WindOnly)
                        {
                            var site=order.Site;
                            site.RepairSent=false;
                            site.WindRetry=GameMain.gameTick+Math.Min(2160000L,216000L<<site.WindMisses);
                            site.WindMisses=Math.Min(4,site.WindMisses+1);
                            ImportLog("wind repair blocked gid="+dock.gid+" retry="+site.WindRetry);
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
                {
                    if(!order.Site.Shared) lanePlan=ImportLane.Survey(f,dock,order.Site,order.Ore,ExtraBelts-beltCount);
                    else if(blocks.SharedMineNeed(order.Ore)>0)
                        lanePlan=ImportLane.Route(f,dock,order.Site,order.Ore,ExtraBelts-beltCount,FreightRoom(order));
                }
                if(lanePlan!=null && !LaneAllowed(f,order,lanePlan)) lanePlan=null;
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
                if(order.Repair>0) repairPlaced=true;
                if(blocks.IndependentMine) PaidNode(f,p,id);
                generators.Dequeue();
                return;
            }
            if(order.Repair>0)
            {
                order.Site.RepairSent=!order.SharedGrid;
                order.Site.WindMisses=0;
                order.Site.WindRetry=0;
                FactoryStock.Changed(f);
                ImportLog("repair finished gid="+dock.gid+" miner="+order.Anchor);
                order.Done=Complete=true;
                return;
            }
            if(lanePlan!=null)
            {
                if(EnemyGround.Active)
                {
                    var lane=lanePlan.Plan;
                    var unpaidParts=lane.Where(p=>p.objId<=0).ToArray();
                    if(unpaidParts.Length<lane.Length) EnemyGround.Note(f,"skip","lane unpaid="+unpaidParts.Length);
                    EnemyGround.Require(f,unpaidParts);
                }
                if(!PayDrone()) return;
                if(!LaneAllowed(f,order,lanePlan))
                    throw new ProductionSiteUnavailable("mine lane reserved");
                if(lanePlan.Build(worker))
                {
                    order.Site.Lanes.Add(lanePlan);
                    if(order.Site.Shared) SharedLog(f,order.Ore,lanePlan.Plan[0].objId);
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
            if(order.Furnaces>0) { progressAt=GameMain.gameTick; return; }
            if(++orderIndex==manifest.Count) Complete=true;
        }

        // The ore exporter is commissioned first. Optional work can end at any
        // furnace without losing the mine or sending another flight for parts.
        private void FinishMine(ImportOrder order)
        {
            var f=away.factory;
            var claim=order.Site;
            var dock=claim.Port(f,claim.Gid);
            int bar=order.Ore+102;
            string reason="complete";
            if(order.Furnaces>claim.Mills.Count)
            {
                try
                {
                    if(dock==null || dock.storage==null || dock.storage.Length<2 || dock.slots==null ||
                        owner.FindStation(order.Key,dock)!=claim || !claim.Matches(f,false) ||
                        claim.Ring!=null || !blocks.BarBuyer(bar,dock) ||
                        mill==null && !RemoteOreStation.Connected(f,order.Ore,claim.Miner,claim.Station)) reason="lane or ore";
                    else
                    {
                        if(mill==null) mill=new RemoteSmelter(f,claim,bar){MineTrip=true};
                        if(!mill.Survey())
                        {
                            if(GameMain.gameTick-progressAt<2400) return;
                            reason="survey limit";
                        }
                        else if(!mill.Found) reason="ground";
                        else
                        {
                            var cost=mill.Bill;
                            if(cost.Any(k=>RemoteIndustry.Spendable(worker,k.Key)<k.Value)) reason="kit";
                            else if(GameMain.gameTick-progressAt>5400) reason="drone timeout";
                            else if(!FlyParts(cost.Values.Sum(),GameMain.gameTick)) return;
                            else if(mill.PrivateGrid() && mill.Build(worker))
                            {
                                blocks.OpenBarBuyer(bar);
                                if((bar==1105 || bar==1106) && claim.Mills.Count>0 && claim.Mills[claim.Mills.Count-1].Processes(f,bar))
                                    CompanionNews.Tell("remote.smelter",bar,0,away.id);
                                ImportLog("mill paid gid="+claim.Gid+" item="+bar+" units="+claim.Mills.Count+
                                    " pieces="+cost.Values.Sum()+" power="+cost.Where(k=>k.Key==Generator).Sum(k=>k.Value));
                                buildAt=0; mill=null; progressAt=GameMain.gameTick;
                                return;
                            }
                            else reason="changed";
                        }
                    }
                }
                catch(ProductionSiteUnavailable e) { reason=e.Message; }
            }
            ImportLog("mill end gid="+claim.Gid+" item="+bar+" units="+claim.Mills.Count+"/"+order.Furnaces+
                " reason="+reason+(mill==null ? "" : " "+mill.Summary));
            progressAt=GameMain.gameTick; buildAt=0; unpaid=0; droneDeadline=0; mill=null;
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
            var reserve=LandingGround.PowerExtension(f,new BuildPreview[0]);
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
            var reserve=LandingGround.PowerExtension(f,layout);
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
    // <ring-search> Geometry and native construction checks belong to the caller.
    internal sealed class RingSearch<T>
    {
        internal sealed class Place
        {
            internal T Body;
            internal int[] Veins;
            internal Cell Start;
            internal int Heading;
            internal Run Existing;
        }
        internal sealed class Run
        {
            internal Place Source;
            internal int Port;
            internal Cell[] Path;
        }
        internal sealed class Socket
        {
            internal int Port,Arrival;
            internal Cell Goal;
        }
        internal readonly List<Place> Choices=new List<Place>();
        internal readonly List<Socket> Ports=new List<Socket>();
        internal List<Run> Lines=new List<Run>();
        internal Func<Cell,bool> Open;
        internal Func<Cell,Cell,bool> Edge;
        internal Func<T,Cell,bool> Outside;
        internal Func<IEnumerable<T>,bool> Bodies;
        internal Func<List<Run>,bool> Fits;
        internal Func<int,int,bool> Lasts;
        internal int Steps=80000,Relays;
        private static Cell Move(Cell c,int d)
        {
            return new Cell(c.X+(d==0 ? 1 : d==2 ? -1 : 0),c.Y+(d==1 ? 1 : d==3 ? -1 : 0));
        }

        // One frontier for all sockets. Only enter a socket along its inward normal.
        private IEnumerable<Run> Route(Place source,List<Place> bodies,List<Run> fixedRuns,HashSet<Run> hits,bool keep)
        {
            var goals=Ports.Where(p=>!fixedRuns.Any(r=>r.Port==p.Port)).ToArray();
            if(goals.Length==0) yield break;
            var occupied=new Dictionary<Cell,Run>();
            foreach(var line in fixedRuns) foreach(var c in line.Path) occupied[c]=line;
            if(keep && source.Existing!=null && source.Existing.Path.Length<=96 && goals.Any(p=>p.Port==source.Existing.Port) &&
                !source.Existing.Path.Any(occupied.ContainsKey) && Fits(fixedRuns.Concat(new[]{source.Existing}).ToList()))
            {
                yield return source.Existing;
                yield break;
            }
            var start=source.Start;
            var from=new Dictionary<Cell,Cell>();
            var length=new Dictionary<Cell,int>();
            var queue=new SortedDictionary<int,Queue<Cell>>();
            var closed=new HashSet<Cell>();
            Func<Cell,bool> free=c=>{
                Run other;
                if(occupied.TryGetValue(c,out other)) { hits.Add(other); return false; }
                return Open(c) && bodies.All(b=>b==source && c.Equals(start) || Outside(b.Body,c));
            };
            if(!free(start)) yield break;
            length[start]=1;
            queue[0]=new Queue<Cell>();
            queue[0].Enqueue(start);
            int limit=Math.Min(3200,Steps);
            while(queue.Count>0 && limit-->0 && Steps-->0)
            {
                if((Steps&3)==0) yield return null;
                var pair=queue.First();
                var c=pair.Value.Dequeue();
                if(pair.Value.Count==0) queue.Remove(pair.Key);
                if(!closed.Add(c) || length[c]>=96) continue;
                for(int k=0;k<4;k++)
                {
                    if(c.Equals(start) && k!=source.Heading) continue;
                    var next=Move(c,k);
                    int n=length[c]+1,prev;
                    if(closed.Contains(next) || length.TryGetValue(next,out prev) && prev<=n ||
                        !Edge(c,next) || !free(next)) continue;
                    int distance=int.MaxValue;
                    foreach(var p in goals)
                    {
                        distance=Math.Min(distance,next.Distance(p.Goal));
                        if(!next.Equals(p.Goal) || k!=p.Arrival) continue;
                        var path=new List<Cell>{next,c};
                        while(!path.Last().Equals(start)) path.Add(from[path.Last()]);
                        path.Reverse();
                        var run=new Run {Source=source,Port=p.Port,Path=path.ToArray()};
                        yield return null;
                        if(Fits(fixedRuns.Concat(new[]{run}).ToList())) { yield return run; yield break; }
                    }
                    if(distance==0 || n+distance>96) continue;
                    from[next]=c;
                    length[next]=n;
                    int cost=4*n+5*distance;
                    Queue<Cell> bucket;
                    if(!queue.TryGetValue(cost,out bucket)) queue[cost]=bucket=new Queue<Cell>();
                    bucket.Enqueue(next);
                }
            }
        }

        private IEnumerable<List<Run>> Insert(Place place)
        {
            var bodies=Lines.Select(l=>l.Source).Concat(new[]{place}).ToList();
            if(!Bodies(bodies.Select(b=>b.Body))) yield break;
            var blocked=Lines.Where(l=>l.Path.Any(c=>!Outside(place.Body,c))).ToList();
            if(blocked.Count>3) yield break;
            var trials=new Queue<List<Run>>();
            trials.Enqueue(blocked);
            var seen=new HashSet<int>();
            while(trials.Count>0 && seen.Count<10 && Steps>0)
            {
                var lifted=trials.Dequeue();
                if(!seen.Add(lifted.Sum(l=>1<<Lines.IndexOf(l)))) continue;
                var pending=Lines.Except(lifted).ToList();
                var hits=new HashSet<Run>();
                bool failed=false;
                foreach(var p in new[]{place}.Concat(lifted.OrderBy(l=>l.Path.Length).Select(l=>l.Source)))
                {
                    Run found=null;
                    foreach(var r in Route(p,bodies,pending,hits,p==place && lifted.Count==0))
                    {
                        if(r!=null) { found=r; break; }
                        yield return null;
                    }
                    if(found==null) { failed=true; break; }
                    pending.Add(found);
                }
                if(!failed)
                {
                    yield return bodies.Select(p=>pending.Single(r=>r.Source==p)).ToList();
                    yield break;
                }
                if(lifted.Count<3)
                    foreach(var r in Lines.Where(hits.Contains).Except(lifted))
                        trials.Enqueue(new List<Run>(lifted){r});
            }
        }

        internal IEnumerable<int> Solve(Dictionary<int,int> counts,bool finite,int need)
        {
            int added=0;
            while(Steps>0 && Lines.Count<Ports.Count && (finite || added<need))
            {
                var ranks=new SortedDictionary<int,List<Place>>();
                foreach(var p in Choices)
                {
                    yield return 0;
                    if(--Steps<=0) yield break;
                    if(Lines.Any(l=>l.Source==p) || p.Veins.Any(v=>!Lasts(v,counts[v]+1))) continue;
                    int score=finite ? p.Veins.Count(v=>counts[v]==0)*100+p.Veins.Count(v=>counts[v]<2) : p.Veins.Length;
                    if(p.Veins.Any(v=>counts[v]>=2)) score-=10000;
                    List<Place> group;
                    if(!ranks.TryGetValue(-score,out group)) ranks[-score]=group=new List<Place>();
                    group.Add(p);
                }
                List<Run> best=null;
                foreach(var group in ranks.Values)
                {
                    foreach(var p in group.OrderBy(x=>Ports.Min(s=>s.Goal.Distance(x.Start))))
                    {
                        if(Steps<=0) break;
                        if(best!=null && Ports.Min(s=>s.Goal.Distance(p.Start))+1>=best.Last().Path.Length) continue;
                        yield return 0;
                        foreach(var trial in Insert(p))
                        {
                            if(trial==null) { yield return 0; continue; }
                            if(best==null || trial.Last().Path.Length<best.Last().Path.Length) best=trial;
                        }
                    }
                    if(best!=null) break;
                }
                if(best==null) yield break;
                Relays+=Lines.Except(best).Count();
                Lines=best;
                foreach(int v in best.Last().Source.Veins) { counts[v]++; added++; }
            }
        }
    }
    // </ring-search>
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
        internal int Gaps { get { return run.Take(placed).Count(p=>p.objId==0); } }
        internal void LostBelt(int id)
        {
            if(id>=f.entityCursor || f.entityPool[id].id!=id || f.entityPool[id].protoId!=2001) return;
            for(int i=0;i<placed;i++)
                if(run[i].objId==id && run[i].lpos==f.entityPool[id].pos) run[i].objId=0;
        }
        internal bool CanResume(StationComponent h,int item)
        {
            return h==dock && ore==item && (Gaps==0 ? Intact() : CanMend(h,item)) &&
                run.Take(placed).All(tile=>tile.objId==0 || !FactoryStock.Foreign(f,tile.objId));
        }
        internal bool CanMend(StationComponent h,int item)
        {
            if(h!=dock || item!=ore || h==null || h.storage==null || h.storage.Length==0 || h.slots==null ||
                h.storage[0].itemId!=ore || h.storage[0].remoteLogic==ELogisticStorage.Demand ||
                h.storage.Skip(1).Any(x=>x.itemId!=0) || FactoryStock.Foreign(f,h.entityId) || Gaps==0 ||
                FactoryStock.Foreign(f,machine.objId) || f.entityPool[machine.objId].pos!=machine.lpos) return false;
            bool send; int other,slot;
            f.ReadObjectConn(machine.objId,0,out send,out other,out slot);
            if(other!=run[0].objId) return false;
            for(int i=0;i<placed;i++)
            {
                int id=run[i].objId;
                if(id==0) continue;
                if(id<0 || id>=f.entityCursor || f.entityPool[id].id!=id || f.entityPool[id].protoId!=2001 ||
                    f.entityPool[id].pos!=run[i].lpos || FactoryStock.Foreign(f,id)) return false;
                f.ReadObjectConn(id,1,out send,out other,out slot);
                if(other!=(i==0 ? machine.objId : run[i-1].objId)) return false;
                f.ReadObjectConn(id,0,out send,out other,out slot);
                if(other!=(i+1==run.Length ? h.entityId : run[i+1].objId)) return false;
                for(int j=2;j<16;j++) if(f.entityConnPool[id*16+j]!=0) return false;
            }
            return run.Last().objId>0 ? h.slots[port].beltId==f.entityPool[run.Last().objId].beltId :
                SurfaceSupply.LocalInputFree(f,h,port);
        }
        internal void MendBelt(Player actor)
        {
            if(!CanMend(dock,ore)) throw new ProductionSiteUnavailable("warp repair occupied");
            int i=Array.FindIndex(run,p=>p.objId==0);
            var tile=run[i];
            tile.input=null; tile.output=null;
            tile.inputObjId=i==0 ? machine.objId : run[i-1].objId;
            tile.outputObjId=i+1==run.Length ? dock.entityId : run[i+1].objId;
            tile.outputToSlot=i+1==run.Length ? port : 1;
            if(!RemoteMineSite.Dry(f,tile)) throw new ProductionSiteUnavailable("warp repair terrain");
            if(EnemyGround.Active) EnemyGround.Require(f,new[]{tile});
            ConstructionClearance.Require(f,new[]{tile});
            tile.objId=RemoteMineSite.Place(f,actor,new PrebuildData {protoId=2001,modelIndex=(short)tile.item.ModelIndex,
                pos=tile.lpos,rot=tile.lrot,rot2=Quaternion.identity},id=>{
                    f.WriteObjectConn(id,1,false,tile.inputObjId,0);
                    if(tile.outputObjId>0) f.WriteObjectConn(id,0,true,tile.outputObjId,tile.outputToSlot);
                });
            if(tile.objId<=0 || Gaps==0 && !Intact()) throw new ProductionSiteUnavailable("warp repair incomplete");
        }
        internal void SaveLane(BlockRecord r)
        {
            var parts=Plan;
            if(Gaps>0) r.Add("warpTiles",parts.Take(placed+1).Select(p=>p.objId).ToArray());
            r.I=new[]{ore,port,placed};
            var signed=r.Add("signed",parts.Select(p=>p.objId).Where(id=>id>0).ToArray());
            if(signed.I.All(i=>!FactoryStock.Foreign(f,i))) signed.Bytes=FactoryStock.Proof(f,signed.I);
            r.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,parts,machine.lpos,"lane")});
        }
        internal static ImportLane LoadLane(PlanetFactory f,StationComponent h,BlockRecord r)
        {
            if(f==null || h==null || h.slots==null || h.storage==null || r==null || r.I.Length<3 ||
                r.I[1]<0 || r.I[1]>=h.slots.Length || f.factorySystem==null) return null;
            var signed=r.Get("signed");
            if(signed==null) return null;
            var pieces=ConstructionLedger.Read(r.Bytes).Single().Parts;
            bool verified=FactoryStock.ValidProof(f,signed);
            if(!verified && (signed.I.Length==0 || signed.I.Length>pieces.Length ||
                signed.I.Where((id,i)=>id<=0 || id>=f.entityCursor || !ConstructionRecovery.Matches(f,id,pieces[i]) ||
                    !((f.entityPool[id].pos-pieces[i].lpos).sqrMagnitude<.01f)).Any())) return null;
            if(pieces.Length<2 || signed.I.Length>pieces.Length || r.I[2]<0 || r.I[2]>=pieces.Length ||
                signed.I.Length>0 && f.entityPool[signed.I[0]].minerId<=0) return null;
            var map=r.Get("warpTiles");
            if(map!=null && (!verified || map.I.Length!=1+r.I[2] || map.I[0]<=0 ||
                !map.I.Where(id=>id!=0).SequenceEqual(signed.I))) return null;
            int[] ids=map==null ? signed.I : map.I;
            for(int i=0;i<ids.Length;i++) pieces[i].objId=ids[i];
            var lane=new ImportLane(f,h,r.I[0],r.I[1],pieces[0],pieces.Skip(1).ToArray()){placed=r.I[2]};
            if(signed.I.Length==0) return lane;
            lane.targets=f.factorySystem.minerPool[f.entityPool[pieces[0].objId].minerId].veins;
            if(map!=null ? !lane.CanMend(h,r.I[0]) :
                !lane.Intact() && !(verified && r.Get("relaying")!=null && r.I[2]==0)) return null;
            if(verified) foreach(int paid in signed.I) FactoryStock.NoteBuilt(f,paid);
            return lane;
        }
        internal int Contacts { get { return machine.paramCount; } }
        internal BuildPreview[] Plan { get { return new[]{machine}.Concat(run).ToArray(); } }
        internal int Tiles { get { return run.Length; } }
        internal Vector3 Position { get { return machine.lpos; } }
        internal int Inlet { get { return port; } }
        internal BuildPreview[] Remaining { get { return machine.objId==0 ? Plan : run.Skip(placed).ToArray(); } }
        private ImportLane(PlanetFactory factory,StationComponent hub,int item,int inlet,BuildPreview miner,BuildPreview[] lane)
        {
            f=factory; dock=hub; ore=item; port=inlet; machine=miner; run=lane;
            if(machine.objId>0) targets=f.factorySystem.minerPool[f.entityPool[machine.objId].minerId].veins;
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
            return Bearings(f,ore,center,paid,null);
        }
        internal static IEnumerable<MinerSite> SharedChoices(PlanetFactory f,int ore,Vector3 center,HashSet<int> planned,bool primary,double room)
        {
            double limit=Math.Min(room,LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)));
            var allowed=new HashSet<int>(f.veinPool.Take(f.veinCursor).Where(v=>(v.pos-center).sqrMagnitude<90*90 &&
                !planned.Contains(v.id) && RemoteMineSite.Shareable(f,v,ore)).Select(v=>v.id));
            return Bearings(f,ore,center,null,allowed)
                .Where(x=>x.Veins.Length*30d*GameMain.history.miningSpeedScale<=limit)
                .Where(x=>!primary || x.Veins.Any(id=>f.veinPool[id].minerCount>0))
                .OrderByDescending(x=>x.Veins.Count(id=>f.veinPool[id].minerCount==0))
                .ThenByDescending(x=>x.Veins.Count(id=>f.veinPool[id].minerCount==1))
                .ThenByDescending(x=>x.Reserve).ThenBy(x=>(x.Position-center).sqrMagnitude);
        }
        private static IEnumerable<MinerSite> Bearings(PlanetFactory f,int ore,Vector3 center,Dictionary<int,int> paid,HashSet<int> allowed)
        {
            return RingBearings(f,ore,center,paid,allowed,false);
        }
        internal static IEnumerable<MinerSite> RingBearings(PlanetFactory f,int ore,Vector3 center,Dictionary<int,int> paid,
            HashSet<int> allowed,bool sliced)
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
                    if(sliced && step==6) yield return null;
                    var p=f.planet.aux.Snap(v.pos+Maths.SphericalRotation(v.pos,yaw).Forward()*step,true);
                    if((p-center).sqrMagnitude>70*70 || !seen.Add(Tuple.Create(p,yaw))) continue;
                    var rot=Maths.SphericalRotation(p,yaw);
                    if(footprint.Overlaps(p,rot,local,local.Length)) continue;
                    var pose=new Pose(p,rot);
                    var group=local.Where(x=>x.type!=EVeinType.Oil && MinerComponent.IsTargetVeinInRange(x.pos,pose,desc)).ToArray();
                    if(allowed!=null ? group.Length==0 || group.Any(x=>!allowed.Contains(x.id)) :
                        group.Length<2 || group.Any(x=>x.productId!=ore || x.minerCount>=4 ||
                        x.minerCount>0 && (!paid.ContainsKey(x.id) || paid[x.id]!=x.minerCount))) continue;
                    yield return new MinerSite { Position=p,Rotation=rot,Yaw=yaw,Veins=group.Select(x=>x.id).ToArray(),
                        Reserve=group.Sum(x=>(long)x.amount/(1+x.minerCount)) };
                }
            }
        }
        internal static ImportLane FromPrimary(PlanetFactory f,StationComponent hub,RemoteIndustry.Claim c,int ore,BuildPreview[] lane)
        {
            var e=f.entityPool[c.Miner];
            var machine=NaturalPower.Part(e.protoId,e.pos);
            machine.objId=c.Miner; machine.lrot=machine.lrot2=e.rot;
            var m=f.factorySystem.minerPool[e.minerId];
            machine.parameters=m.veinCount==0 ? new int[0] : m.veins.Take(m.veinCount).ToArray(); machine.paramCount=m.veinCount;
            var tail=lane.Last();
            tail.output=null; tail.outputObjId=hub.entityId;
            return new ImportLane(f,hub,ore,tail.outputToSlot,machine,lane);
        }
        internal static ImportLane Survey(PlanetFactory f,StationComponent hub,RemoteIndustry.Claim c,int ore,int limit)
        {
            return Route(f,hub,c,ore,limit,double.MaxValue);
        }
        internal static ImportLane Route(PlanetFactory f,StationComponent hub,RemoteIndustry.Claim c,int ore,int limit,double room)
        {
            if(limit<2 || !MuzzleClearance.Ready(f)) return null;
            var at=f.entityPool[hub.entityId];
            var ports=LDB.items.Select(at.protoId).prefabDesc.portPoses;
            var miner=LDB.items.Select(2301);
            var belt=LDB.items.Select(2001);
            int attempts=0;
            var owner=RemoteIndustry.Current;
            bool scarce=!c.Shared && owner!=null && owner.LocalRoutes.Blocks!=null && owner.LocalRoutes.Blocks.ScarceMine(ore);
            var choices=c.Shared ? SharedChoices(f,ore,at.pos,RemoteProject.PlannedVeins(f),false,room) :
                Choices(f,ore,at.pos,ContactsAt(f,c,ore))
                .OrderByDescending(x=>scarce ? x.Veins.Count(id=>f.veinPool[id].minerCount==0) : 0)
                .ThenByDescending(x=>x.Veins.Length*12-(x.Position-at.pos).magnitude).ThenByDescending(x=>x.Reserve);
            foreach(var x in choices)
            {
                if(RemoteMineSite.Reserved(f,x.Position)) continue;
                var part=new BuildPreview{item=miner,desc=miner.prefabDesc,lpos=x.Position,lpos2=x.Position,
                    lrot=x.Rotation,lrot2=x.Rotation,parameters=x.Veins,paramCount=x.Veins.Length};
                if(!RemoteMineSite.Dry(f,part) || !LandingGround.Fits(f,new[]{part})) continue;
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
                    return free[cell]=LandingGround.BeltFits(f,p+p.normalized*.4f,at.id) &&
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
                    if(LandingGround.Fits(f,new[]{part}.Concat(lane).ToArray()))
                        return new ImportLane(f,hub,ore,i,part,lane);
                }
            }
            return null;
        }
        internal static ImportLane PackedLane(PlanetFactory f,StationComponent hub,int ore,BeltSurfaceGrid grid,Packing.Run r)
        {
            var at=f.entityPool[hub.entityId];
            var end=at.pos+at.rot*LDB.items.Select(at.protoId).prefabDesc.portPoses[r.Port].position;
            var part=r.Source.Body;
            var run=SurfaceSupply.MakeBelt(LDB.items.Select(2001),null,r.Path,grid);
            if(part.objId==0) run[0].input=part;
            else run[0].inputObjId=part.objId;
            var tail=run.Last();
            tail.outputObjId=at.id; tail.outputToSlot=r.Port;
            tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end-tail.lpos,
                tail.lpos.normalized),tail.lpos.normalized);
            return new ImportLane(f,hub,ore,r.Port,part,run);
        }
        internal static IEnumerable<ImportLane> RingRoutes(PlanetFactory f,StationComponent hub,int ore,BuildPreview part,
            VeinData[] bank,List<BuildPreview> layout,HashSet<int> taken,HashSet<int> removing)
        {
            var grid=new BeltSurfaceGrid(f.planet,part.lpos,part.lrot.Forward(),true);
            var exit=part.desc.portPoses[0];
            BeltRouting.Cell start; int heading;
            if(!grid.TryPort(part.lpos+part.lrot*exit.position,part.lrot*exit.forward,out start,out heading)) yield break;
            var at=f.entityPool[hub.entityId];
            var ports=LDB.items.Select(at.protoId).prefabDesc.portPoses;
            var belt=LDB.items.Select(2001);
            var cells=new HashSet<BeltRouting.Cell>(layout.Where(x=>x.desc.isBelt).Select(x=>grid.Cell(x.lpos)));
            var bodies=layout.Where(x=>!x.desc.isBelt).ToArray();
            var free=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> open=cell=>{
                bool ok;
                if(!grid.Contains(cell) || cells.Contains(cell)) return false;
                if(free.TryGetValue(cell,out ok)) return ok;
                Vector3 p=grid.World(cell);
                bool first=cell.Equals(start);
                if(bodies.Any(m=>(!first || m!=part) && (m.lpos-p).sqrMagnitude<49 && !SurfaceSupply.OutsideFacility(p,m,.45f)))
                    return free[cell]=false;
                var tile=NaturalPower.Part(2001,p);
                if(first) tile.inputObjId=part.objId;
                else if((p-at.pos).sqrMagnitude<49) tile.outputObjId=at.id;
                return free[cell]=RemoteMineSite.Dry(f,tile) &&
                    (LandingGround.BeltFits(f,p+p.normalized*.4f,first ? part.objId : at.id) ||
                    removing.Count>0 && LandingGround.FitsAfterRecovery(f,new[]{tile},removing,false));
            };
            if(!open(start)) yield break;
            foreach(int i in Enumerable.Range(0,Math.Min(ports.Length,hub.slots.Length))
                .Where(k=>!taken.Contains(k) && (SurfaceSupply.LocalInputFree(f,hub,k) ||
                    removing.Contains(RemoteProject.BeltAt(f,hub,k))))
                .OrderBy(k=>(at.pos+at.rot*ports[k].position-part.lpos).sqrMagnitude))
            {
                yield return null;
                var end=at.pos+at.rot*ports[i].position;
                BeltRouting.Cell goal; int dir;
                if(!grid.TryPort(end,at.rot*ports[i].forward,out goal,out dir) || !open(goal)) continue;
                var tower=NaturalPower.Part(at.protoId,at.pos);
                tower.lrot=tower.lrot2=at.rot;
                var sockets=SurfaceSupply.SocketCells(grid,goal,dir,tower);
                foreach(var path in BeltRouting.FindSteps(start,heading,goal,dir^2,c=>
                    (sockets.Contains(c) || SurfaceSupply.OutsideFacility(grid.World(c),tower,.5f)) && open(c),2600,grid.Neighbors,24))
                {
                    if(path==null) { yield return null; continue; }
                    if(path.Length<2 || path.Length>96 || path.Distinct().Count()!=path.Length) break;
                    var run=SurfaceSupply.MakeBelt(belt,null,path,grid);
                    if(part.objId==0) run[0].input=part;
                    else run[0].inputObjId=part.objId;
                    var tail=run.Last();
                    tail.outputObjId=at.id; tail.outputToSlot=i;
                    tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end-tail.lpos,
                        tail.lpos.normalized),tail.lpos.normalized);
                    if(RemoteProject.RingFits(f,layout.Concat(run),removing))
                    {
                        yield return new ImportLane(f,hub,ore,i,part,run);
                        yield break;
                    }
                }
            }
        }
        internal bool Recoverable(List<int> old)
        {
            int id=machine.objId;
            if(id==0) return true;
            if(FactoryStock.Foreign(f,id) || !ConstructionRecovery.Matches(f,id,machine) ||
                run.Take(placed).Any(p=>p.objId<=0 || FactoryStock.Foreign(f,p.objId))) return false;
            var e=f.entityPool[id];
            if(e.minerId<=0 || e.minerId>=f.factorySystem.minerCursor) return false;
            var m=f.factorySystem.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=id || m.veinCount<=0) return false;
            return Intact() || placed==0 && m.veins==targets && old.Contains(m.insertTarget);
        }
        private bool Intact()
        {
            int id=machine.objId;
            if(id<=0 || id>=f.entityCursor) return false;
            var e=f.entityPool[id];
            if(e.id!=id || e.protoId!=(ore==1116 ? 2306 : 2301) || e.pos!=machine.lpos || e.minerId<=0 ||
                e.minerId>=f.factorySystem.minerCursor) return false;
            var m=f.factorySystem.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=id || m.veins!=targets ||
                (ore==1116 ? m.type!=EMinerType.Water || f.planet.waterItemId!=ore : m.type!=EMinerType.Vein) ||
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
            else { FactoryStock.NoteBuilt(f,piece.objId); placed++; }
            if(!Intact()) throw new ProductionSiteUnavailable("import belt not live");
            return placed==run.Length;
        }
    }
}

