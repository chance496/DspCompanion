using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    // Keep only the last rendered line. Always read child status and localized
    // names first so a changed order or language is visible on this very tick.
    internal struct WorkCaption
    {
        private string first,second,third,fourth,line;
        internal string Join(string a,string b,string c=null,string d=null)
        {
            if(line==null || first!=a || second!=b || third!=c || fourth!=d)
            {
                first=a; second=b; third=c; fourth=d;
                line=string.Concat(a,b,c,d);
            }
            return line;
        }
    }

    internal sealed partial class AutoBuilder : IAutomaticConstruction
    {
        internal PhaseAState Phase;
        internal Vector3[] PreferredCenters;
        internal SurfaceOutlet[] LaterFeeds;
        internal bool OptionalStock;
        private bool Scoped { get { return Phase != null && Phase.Local(factory); } }

        private const long ConstructionTimeout = 3600;
        private const int HarvestLimit = 48;
        private IEnumerator<int> siteSearch;
        private FactoryRevamp.Conversion conversion;
        private bool checkedConversion;

        private readonly Player player;
        private readonly PlanetData planet;
        private readonly PlanetFactory factory;
        private readonly GameData game;
        private readonly GameHistoryData history;
        private LegacyCleanup.Reuse reclaimedBuilding;
        private readonly RecipeProto recipe;
        private readonly int productId;
        private readonly double target;
        private readonly long plannedQuantity;
        internal long ReuseThrough;
        private int reusedStock;

        internal void ReportReuse(SupplyChainPlan.Order order,SupplyChainPlan.Order[] chain)
        {
            if(!Complete || ReuseThrough<=0 || !AutomationActor.IsCompanion || !CompanionNews.Listening) return;
            if(reusedStock>0 && !chain.Any(o=>o.Product==reusedStock))
            {
                CompanionNews.Tell("reuse.stock",reusedStock);
                return;
            }
            if(order.InstalledInputs.Count==0 || sources==null) return;
            foreach(var p in built)
            {
                int tail=p.Key.inputObjId;
                if(tail<=0 || !p.Key.desc.isBelt || p.Key.input!=null || FactoryStock.Generation(factory,p.Value)<=ReuseThrough) continue;
                long stamp=FactoryStock.Generation(factory,tail);
                if(stamp<=0 || stamp>ReuseThrough || factory.entityPool[tail].beltId<=0) continue;
                int item;
                var source=sources.FirstOrDefault(o=>o.EntityId==tail && o.SelfFed);
                if(source==null || !order.InstalledInputs.TryGetValue(source.ItemId,out item) || item!=tail ||
                    !source.HasCargo(factory)) continue;
                bool output; int other,slot;
                factory.ReadObjectConn(tail,0,out output,out other,out slot);
                if(!output || other!=p.Value) continue;
                CompanionNews.Tell("reuse.end",source.ItemId);
                return;
            }
        }
        private readonly int machineId;
        internal bool AllowPowerExpansion;
        internal FactoryPowerSite PreparedPowerSite;
        internal int PowerConsumersAtQuote;
        private SurfaceOutlet[] sources;
        private readonly SurfaceOutlet[] inventorySources;
        private readonly HashSet<int> fabricationPath;
        private readonly bool requireInputs, continuous;
        private readonly HashSet<int> excludedBoxes;
        private readonly FactorySiteMap.Anchor[] downstreamSupplies;
        private BuildPreview[] boxLinks = new BuildPreview[0];
        internal Func<MallStock.Box,bool> CheckDedicatedExport;
        // A thermal row whose belts are paid is finished even if its box fills more slowly now.
        internal Func<MallStock.Box,int,bool> KeepPaidFuel;
        internal bool RecheckUnpaidLayout;
        private readonly bool researchOnly;
        private readonly bool standalone;
        internal bool ExpeditionEquipment;
        internal bool StockOnly;
        internal int BenchItem;
        internal bool MiningResearch;
        internal bool BootstrapSolarPanels;
        private readonly bool miningOnly;
        private readonly bool buildingFirstMine;
        private readonly SurfaceStockRelay relayDestination;
        private readonly StationComponent stationBeltStart;
        internal StationComponent ReturnStation;
        internal Func<bool> LocalPortReady;
        internal BuildPreview YellowOutlet;
        internal string YellowDetails;
        internal int RelievedInlet;
        private long yellowApproach;

        // Check the actual built belt, not a forecast port. Do this between
        // drone waves while still near the hub, before walking down the line.
        private bool SelectYellowOre(long tick)
        {
            int id;
            if(!built.TryGetValue(YellowOutlet,out id)) return true;
            var h=stationBeltStart;
            int port=YellowOutlet.inputFromSlot;
            if(!LocalPortReady() || id<=0 || id>=factory.entityCursor || factory.entityPool[id].id!=id)
                throw new ProductionSiteUnavailable("home yellow outlet changed");
            int slot=Array.FindIndex(h.storage,s=>s.itemId==1004 && s.remoteLogic==ELogisticStorage.Demand);
            int belt=factory.entityPool[id].beltId;
            if(slot<0 || !StationFeed.OutputPort(factory,h,port,belt,0) &&
                !StationFeed.OutputPort(factory,h,port,belt,slot+1))
                throw new ProductionSiteUnavailable("home yellow socket changed");
            if(!WithinSelectRange(player,h.entityId))
            {
                if(yellowApproach!=0) throw new ProductionSiteUnavailable("home yellow selection range");
                yellowApproach=tick;
                var e=factory.entityPool[h.entityId];
                walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),
                    Math.Min(22,SelectRange(factory,e.id)-1));
                return false;
            }
            lock(h.storage) h.slots[port].storageIdx=slot+1;
            FactoryStock.Changed(factory);
            Debug.Log("DSP Layout Planner site search: home yellow tick="+tick+YellowDetails+
                " result=selected range="+(player.position-factory.entityPool[h.entityId].pos).magnitude.ToString("F1"));
            YellowOutlet=null;
            return true;
        }
        internal BuildPreview ReturnTail;
        private readonly int existingMiner;
        private readonly Dictionary<int, long> packedBacklog;
        private readonly HashSet<int> packedInputs = new HashSet<int>();
        private readonly HashSet<int> offeredStationOutlets = new HashSet<int>();
        private readonly Dictionary<int,long> depotRetry = new Dictionary<int,long>();
        private double minimumPower;
        internal BuildPreview PassiveExportStation;
        internal long DispenserCharging;
        internal bool StockedStudyPower;
        internal bool IndustrialGrid;
        internal bool FuelConstruction;
        internal int RodStore;
        internal long RodMachineKey,RodStoreKey;
        internal bool AllowDistrictRow;
        private readonly Queue<TechProto> startup;
        private BuildPreview[][] steps;
        private SurfaceGround.SiteState quotedGround;
        private Vector3 quotedCenter;
        private int quotedTurn, quotedRecipes;
        private BuildPreview[] plannedMines = new BuildPreview[0];
        private BuildPreview stockBox;
        private readonly bool requireProductDepot;
        // The chest at the end of a chain that ends in sails or rockets.
        internal bool Magazine;
        internal bool HasProductDepot { get { return requireProductDepot && stockBox != null; } }
        internal int ProductDepot { get { return HasProductDepot ? GetBuilt(stockBox) : 0; } }
        internal Dictionary<int,SurfaceSupply.SharedDepot> SharedDepots;
        internal bool WaitingForStudyReceipt
        {
            // Both local stock and returned ore can fund a finite study. Let
            // the builder see the first sorter receipt before a courier takes it.
            get { return (LocalStudyLot || ShipmentStudy > 0) && HasProductDepot && stockFeedersFilled && !Complete; }
        }
        private readonly MallStock.Box destination;
        private readonly double reserveRate;
        private BuildPreview inletArm;
        private bool sawInletCargo;
        private int inletStartStock;
        private readonly int stockItem;
        private readonly double stockRate;
        private long firstStockDeadline;
        private long oilRetryUntil;

        internal static int OilParcel(int needed,int held,int capacity,long remaining)
        {
            return (int)Math.Max(0,Math.Min(remaining,Math.Min(needed,Math.Min(held,capacity))));
        }

        internal static int OilSurplus(int stock,int capacity,int inc,int room,int due)
        {
            if (inc!=0 || capacity<=0 || stock>capacity) return 0;
            return OilParcel(due,stock-(capacity-capacity/10),room,due);
        }

        internal static long? OilLimit(int recipeId,long quantity,long planned,long? limit)
        {
            return recipeId==24 && quantity>0 && planned>0 && !limit.HasValue ? planned : limit;
        }

        // Use only the overflow of a paid, unstacked bank. Walking to the
        // tank and filling the worker's package is a finite pickup. It never
        // changes the rated outlet or pays an inlet before DeliverRelay.
        private bool CollectOilReserve(long tick,int due)
        {
            if (due<=0 || player!=AutomationActor.Current || !AutomationActor.IsCompanion ||
                player.factory!=factory || !history.TechUnlocked(1605) || RemoteIndustry.Current==null ||
                !RemoteIndustry.Current.Scaling || !RemoteIndustry.Current.Campaign.Local(factory) ||
                !history.TechUnlocked(1312) && (RemoteIndustry.Current.Campaign.Controller==null ||
                !RemoteIndustry.Current.Campaign.Controller.CampaignStudy(history.currentTech))) return false;
            var stock=factory.factoryStorage;
            var oil=LDB.items.Select(1114);
            int room=ReactorFuel.Room(player.package,oil);
            int held=player.package.GetItemCount(1114);
            if (relayDestination!=null)
            {
                int count;
                if (relayDestination.Item!=1114 || relayDestination.PerStudyLot>0 || relayDestination.Bill!=null ||
                    relayDestination.Upstream==null || FactoryStock.Generation(factory,relayDestination.EntityId)<=0 ||
                    !relayDestination.TryCount(factory,out count)) return false;
                var box=stock.storagePool[factory.entityPool[relayDestination.EntityId].storageId];
                due=OilParcel(relayDestination.Remaining.HasValue ? Math.Max(due,StudyCargo.Parcel(oil)) : due,room,
                    ReactorFuel.Room(box,oil)-held,(relayDestination.Remaining??long.MaxValue)-held);
            }
            else if (recipe==null || recipe.ID!=24 || continuous || plannedQuantity<=0 ||
                stockFeeders==null || !stockFeeders.Any(f=>f.Item==1114 && f.Upstream!=null)) return false;
            if (room<=0 || due<=0) return false;
            return TakeFluidSurplus(tick,1114,room,due,held);
        }

        internal static int TankParcel(int item,int stock,int capacity,int inc,int room,int due)
        {
            if (item==1114) return OilSurplus(stock,capacity,inc,room,due);
            if (item!=1120 || inc!=0 || capacity<=0 || stock>capacity) return 0;
            return OilParcel(due,stock-(capacity-capacity/2),room,due);
        }

        internal static IEnumerable<int> OwnedTanks(PlanetFactory factory,int item)
        {
            var stock=factory.factoryStorage;
            var traffic=factory.cargoTraffic;
            for (int id=1;id<stock.tankCursor;id++)
            {
                var tank=stock.tankPool[id];
                if (tank.id!=id || tank.fluidId!=item || tank.lastTankId!=0 || tank.nextTankId!=0 ||
                    !tank.inputSwitch || !tank.outputSwitch || tank.fluidInc!=0 ||
                    FactoryStock.Generation(factory,tank.entityId)<=0 || factory.entityPool[tank.entityId].tankId!=id) continue;
                int[] ports={tank.belt0,tank.belt1,tank.belt2,tank.belt3};
                if (!ports.Any(b=>b>0) || ports.Any(b=>b!=0 && (b<0 || b>=traffic.beltCursor ||
                    traffic.beltPool[b].id!=b || FactoryStock.Generation(factory,traffic.beltPool[b].entityId)<=0))) continue;
                yield return id;
            }
        }

        internal static int HydrogenSpare(PlanetFactory f)
        {
            return OwnedTanks(f,1120).Select(id=>f.factoryStorage.tankPool[id])
                .Select(t=>TankParcel(1120,t.fluidCount,t.fluidCapacity,t.fluidInc,800,800)).DefaultIfEmpty().Max();
        }

        // Both the matrix relay and a construction order take from the
        // same unstacked, owned tank, after the approach has finished.
        internal static int DrawSurplus(Player worker,int id,int item,int due)
        {
            if (worker==null || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                worker.factory==null || !OwnedTanks(worker.factory,item).Contains(id)) return 0;
            var f=worker.factory;
            var tanks=f.factoryStorage.tankPool;
            var tank=tanks[id];
            if (!WithinSelectRange(worker,tank.entityId)) return 0;
            int inc,room=StudyCargo.CampaignRoom(worker,LDB.items.Select(item));
            int take=TankParcel(item,tank.fluidCount,tank.fluidCapacity,tank.fluidInc,room,due);
            if (take<=0) return 0;
            int moved=worker.package.AddItemStacked(item,take,0,out inc);
            if (moved>0) tanks[id].fluidCount-=moved;
            return moved;
        }

        private bool TakeFluidSurplus(long tick,int item,int room,int due,int held)
        {
            var tanks=factory.factoryStorage.tankPool;
            bool drain=item==1120 && RemoteIndustry.Current!=null && RemoteIndustry.Current.Campaign!=null &&
                RemoteIndustry.Current.Campaign.Controller!=null &&
                RemoteIndustry.Current.Campaign.Controller.ProtectCrystalLine(GameMain.history.currentTech);
            foreach (int id in OwnedTanks(factory,item).Where(k=>!PickupBlocked(tanks[k].entityId,tick))
                .OrderByDescending(k=>drain ? tanks[k].fluidCount : 0)
                .ThenBy(k=>(factory.entityPool[tanks[k].entityId].pos-player.position).sqrMagnitude))
            {
                var tank=tanks[id];
                int take=TankParcel(item,tank.fluidCount,tank.fluidCapacity,tank.fluidInc,room,due);
                if (take<=0 || item==1120 && take<Math.Min(120,due)) continue;
                var pos=factory.entityPool[tank.entityId].pos;
                if ((pos-player.position).sqrMagnitude>64f)
                {
                    SurfaceWalkMap.Path path;
                    if (!PollCargoPath(pos,4f,tick,out path)) return true;
                    if (path==null) continue;
                    walk=new SurfaceWalk(player,path,pos,4f,8f);
                    walkingToOutput=tank.entityId;
                    Status=summary+" · "+LayoutPlanner.ItemName(item)+" 저장 탱크로 이동";
                    return true;
                }
                int moved=DrawSurplus(player,id,item,take);
                if (moved<=0) return false;
                if (relayDestination!=null) bill[item]=relayQuantity=held+moved;
                pickupProgress.Reset();
                Debug.Log("DSP Layout Planner site search: "+(item==1114 ? "oil" : "hydrogen")+" parcel tick="+tick+" tank="+tank.entityId+
                    " before="+tank.fluidCount+" moved="+moved+" after="+tanks[id].fluidCount+
                    " inlet="+(relayDestination==null ? 0 : relayDestination.EntityId));
                return true;
            }
            return false;
        }

        // Delivery to a paid chemical inlet is a finite courier trip.
        // Use an unclaimed physical oil discharge if the quoted refinery
        // pauses. Do not turn this parcel into a recurring supply credit.
        private long relayRetryUntil;
        private bool RetryKitRelay(long tick,int item,int due)
        {
            int stock;
            if (relayDestination==null || relayDestination.Upstream==null || relayDestination.Item!=item ||
                relayDestination.PerStudyLot>0 || relayDestination.Bill!=null || !AutomationActor.IsCompanion ||
                item!=1106 && item!=1123 && item!=1116 && item!=1005 && item!=1105 ||
                !history.TechUnlocked(1606) || RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling ||
                FactoryStock.Generation(factory,relayDestination.EntityId)<=0 || !relayDestination.TryCount(factory,out stock))
                return false;
            int held=player.package.GetItemCount(item);
            if (held>0)
            {
                bill[item]=relayQuantity=Math.Min(held,relayQuantity);
                return true;
            }
            if (relayRetryUntil==0) relayRetryUntil=tick+14400;
            if (tick>=relayRetryUntil) return false;
            if (KitStock(tick,item,due)) return true;
            var live=FactoryStock.In(factory).Where(o=>o.ItemId==item && o.HasCargo(factory) && o.SelfFed &&
                FactoryStock.Generation(factory,o.EntityId)>0 && FactoryStock.PickupLoad(factory,o.EntityId)==0 &&
                CanCollect(o) && UnclaimedBelt(o)).ToArray();
            if (live.Length>0 && CollectOutput(live,item,tick,due)) return true;
            nextTick=tick+60;
            Status=summary+" · "+LayoutPlanner.ItemName(item)+" 공급원 재확인";
            return true;
        }

        private bool RetryRefinedOil(long tick,int units)
        {
            if (relayDestination==null || relayDestination.Upstream==null || relayDestination.Item!=1114 ||
                relayDestination.PerStudyLot>0 || relayDestination.Bill!=null || !AutomationActor.IsCompanion ||
                RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling || !history.TechUnlocked(1605) ||
                FactoryStock.Generation(factory,relayDestination.EntityId)<=0) return false;
            int count;
            if (!relayDestination.TryCount(factory,out count)) return false;
            var box=factory.factoryStorage.storagePool[factory.entityPool[relayDestination.EntityId].storageId];
            int parcel=OilParcel(relayQuantity,player.package.GetItemCount(1114),
                ReactorFuel.Room(box,LDB.items.Select(1114)),relayDestination.Remaining??long.MaxValue);
            if (parcel>0)
            {
                bill[1114]=relayQuantity=parcel;
                Status=summary+" · 정제유 부분 납품 "+parcel;
                return true;
            }
            if (oilRetryUntil==0) oilRetryUntil=tick+7200;
            if (tick>=oilRetryUntil) return false;
            var extra=FactoryStock.In(factory).Where(o=>o.ItemId==1114 && o.SelfFed && o.HasCargo(factory) &&
                FactoryStock.Generation(factory,o.EntityId)>0 && FactoryStock.PickupLoad(factory,o.EntityId)==0 &&
                CanCollect(o) && UnclaimedBelt(o)).ToArray();
            if (extra.Length>0 && CollectOutput(extra,1114,tick,units)) return true;
            nextTick=tick+60;
            Status=summary+" · 정제유 실제 출고 재확인";
            return true;
        }
        private readonly long receiptSince=GameMain.gameTick;
        private bool awaitingFirstShip;
        private bool stockFeedersFilled;
        private Dictionary<int, int> bill;
        private Dictionary<int, int> mineBeltBill;
        private List<SurfaceSupply.StockFeeder> stockFeeders;
        private Dictionary<int, int> stockBill;
        private SurfaceStockRelay[] outputRelays = new SurfaceStockRelay[0];
        private readonly Dictionary<int, BuildPreview> waiting = new Dictionary<int, BuildPreview>();
        private readonly Dictionary<BuildPreview, int> built = new Dictionary<BuildPreview, int>();
        private SavedWork savedWork;
        private RejectedMineSite changedMine;
        private ConstructionRecovery mineRecovery;
        private bool resumingSavedWork;
        internal int ChargeItem, ChargeGoal;
        internal SavedWork ConstructionWork { get { return savedWork; } }
        internal SavedWork PreviousChargingWork;
        private readonly Dictionary<int, List<Vector3>> failedHarvestStands = new Dictionary<int, List<Vector3>>();
        private IEnumerator<bool> harvestSearch;
        private int surveyItem;
        private long harvestWalkDeadline;
        private float surveyRadius;
        private long failedSurveyUntil;
        private readonly HashSet<int> fuelPlantsTried = new HashSet<int>();
        private Vector3 standingPoint;
        private BuildPreview[] routedGroup;
        private BuildPreview[] nearApproach, unreachableNearApproach;
        private int lastDispatchLookahead = -1;
        private string summary;
        private NativeConstruction construction;
        internal IEnumerable<BuildPreview> Unbuilt()
        {
            if (Complete || steps==null) yield break;
            foreach (var part in steps.SelectMany(s=>s))
                if (!built.ContainsKey(part)) yield return part;
        }
        private BuildPreview[] pendingClearance;
        private int clearanceWarm;
        private BuildPreview[] reservationPlan;
        private IEnumerator<int> reservations;
        private int changedSiteRetries;
        private OrderNode order;
        private SurfaceWalk walk;
        private OrderNode miningAfterWalk;
        private long miningTicks;
        private string miningStatus;
        private int nextStep, harvests, harvestItem, harvestUntil;
        private int fuelHarvestLeft;
        private int lastHarvestCount, startHarvestCount;
        private float closestHarvestDistance;
        private long deadline, nextTick;
        private int awaitingFuelEntity;
        private long fuelDeadline;
        private long nextFuelSurvey;
        private bool fuelMine, fuelMineAttempted, gatheringFuel;
        private double expeditionReserve;
        internal void StartFuelStop(double energy)
        {
            expeditionReserve = energy;
            gatheringFuel = true;
        }
        private FuelDepot fuelDepot;
        private long fuelDepotDeadline;
        private readonly CargoProgress pickupProgress = new CargoProgress();
        private readonly Dictionary<int, long> boxWaitUntil = new Dictionary<int, long>();
        private int walkingToBox, walkingToOutput;
        private WalkRouting.ApproachProgress pickupApproach;
        private sealed class BlockedPickup
        {
            internal int Proto;
            internal Vector3 Position, From;
            internal long Tick;
            internal bool Dry;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, Dictionary<int, BlockedPickup>> blockedPickups =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, Dictionary<int, BlockedPickup>>();
        private long minePickupDeadline;
        private int collectingMine;
        private readonly Dictionary<int, long> mineOutletRetry = new Dictionary<int, long>();
        private readonly Dictionary<int, long> outletPause = new Dictionary<int, long>();
        private ForgeTask craft;
        private ForgeTask forgeHead;
        private int forgeHeadTick, forgeHeadCount;
        private ProductionChain fabrication;
        private AutoBuilder refill;
        private SurfaceOutlet refillOutlet;
        private int relayQuantity;
        private AutoBuilder mineBuilder, pickupDepot;
        private MallStock.Search pickupSearch;
        private SurfaceOutlet[] pickupSources;
        private SurfaceSupply.MinePlan minePlan;
        private int mineItem, optionalFabricationItem;
        private double optionalFabricationRate;
        private readonly Dictionary<int, double> factoryRateLimits = new Dictionary<int, double>();
        private readonly HashSet<int> deferredFactoryStock = new HashSet<int>();
        private TechProto activeResearch;
        private int activeResearchLevel;
        private readonly TechProto requestedStudy;
        private readonly int requestedStudyLevel;
        private ResearchLab researchLab;
        private readonly ResearchLab researchInlet;
        internal Func<BuildPreview,bool> MatrixInlet;
        private BuildPreview studyArm;
        private StudyReceipt studyReceipt;

        // StudyRoutes builds a dedicated link without a stockpile destination.
        // Observe just this new arm, without delaying completion of the builder.
        internal void MarkStudyInlet(BuildPreview arm,int from,long key,int box,long paid,bool second)
        {
            var receipt=new StudyReceipt { Factory=factory,From=from,Origin=key,Box=box,Paid=paid,
                Lab=researchInlet,Item=stockItem };
            if(second && !receipt.OldInput()) return;
            studyArm=arm;
            studyReceipt=receipt;
        }
        internal StudyReceipt CompletedInlet()
        {
            var r=studyReceipt;
            if(r==null || !Complete || !built.TryGetValue(studyArm,out r.Arm) ||
                studyArm.input==null || !built.TryGetValue(studyArm.input,out r.Tail)) return null;
            r.Stamp=FactoryStock.Generation(factory,r.Arm);
            r.End=FactoryStock.Generation(factory,r.Tail);
            r.Until=GameMain.gameTick+18000;
            return r.Stamp>0 && r.End>0 ? r : null;
        }
        internal sealed class StudyReceipt
        {
            internal PlanetFactory Factory;
            internal ResearchLab Lab;
            internal int Box,Item,From,Arm,Tail;
            internal long Origin,Paid,Stamp,End,Until;
            private int old,prior,held;
            private long oldKey,next;

            internal bool OldInput()
            {
                var f=Factory;
                if(f==null || f.entityConnPool==null || f.factorySystem==null ||
                    Paid<=0 || FactoryStock.Generation(f,Box)!=Paid) return false;
                var proto=LDB.items.Select(f.entityPool[Box].protoId);
                if(proto==null || proto.prefabDesc==null || f.factorySystem.inserterPool==null) return false;
                var slots=proto.prefabDesc.slotPoses;
                for(int i=0;slots!=null && i<slots.Length;i++)
                {
                    bool output; int other,slot;
                    f.ReadObjectConn(Box,i,out output,out other,out slot);
                    if(other<=0 || other>=f.entityCursor || other>=f.entityPool.Length) continue;
                    int id=f.entityPool[other].inserterId;
                    if(id<=0 || id>=f.factorySystem.inserterCursor || id>=f.factorySystem.inserterPool.Length) continue;
                    var a=f.factorySystem.inserterPool[id];
                    if(a.id!=id || a.insertTarget!=Box || a.filter!=Item) continue;
                    if(old!=0 || a.entityId!=other || a.bidirectional || a.pickTarget<=0 || a.pickTarget==From) return false;
                    old=other; oldKey=FactoryStock.Generation(f,other);
                }
                return oldKey>0;
            }

            internal bool Waiting(PlanetFactory f,long now)
            {
                if(f==null || f!=Factory || !CompanionNews.Listening || now>=Until) return false;
                if(now<next) return true;
                next=now+6;
                var sys=f.factorySystem;
                var boxes=f.factoryStorage;
                if(sys==null || sys.inserterPool==null || sys.labPool==null || f.powerSystem==null ||
                    f.powerSystem.consumerPool==null || f.powerSystem.networkServes==null ||
                    f.entityConnPool==null || f.cargoTraffic==null || f.cargoTraffic.beltPool==null ||
                    boxes==null || boxes.storagePool==null ||
                    FactoryStock.Generation(f,Box)!=Paid || FactoryStock.Generation(f,From)!=Origin ||
                    FactoryStock.Generation(f,Arm)!=Stamp || FactoryStock.Generation(f,Tail)!=End) return false;
                int id=f.entityPool[Arm].inserterId, bin=f.entityPool[Box].storageId;
                if(id<=0 || id>=sys.inserterCursor || id>=sys.inserterPool.Length ||
                    bin<=0 || bin>=boxes.storageCursor || bin>=boxes.storagePool.Length) return false;
                var a=sys.inserterPool[id];
                var box=boxes.storagePool[bin];
                if(a.id!=id || a.entityId!=Arm || a.pickTarget!=Tail || a.insertTarget!=Box ||
                    a.filter!=Item || a.bidirectional || box==null || box.grids==null || box.entityId!=Box || box.id!=bin) return false;
                if(a.itemCount>0)
                {
                    held=a.itemId==Item ? a.itemCount : 0;
                    prior=box.GetItemCount(Item);
                    return true;
                }
                if(held==0) return true;
                int delivered=box.GetItemCount(Item)-prior, expected=held;
                held=0;
                if(delivered!=expected || FactoryStock.BoxInletRate(f,Arm)<=0) return true;
                if(old==0)
                {
                    if(Lab==null || Lab.StorageEntity!=Box || !Lab.Working()) return false;
                    CompanionNews.Tell("cube.feed."+Item,Item);
                }
                else
                {
                    if(FactoryStock.Generation(f,old)!=oldKey || FactoryStock.BoxInletRate(f,old)<=0 ||
                        !MatrixBuffers.FedBox(f,Box,Item,2,true) || MatrixBuffers.FedBox(f,Box,Item,3,true)) return false;
                    int former=f.entityPool[old].inserterId;
                    if(former<=0 || former>=sys.inserterCursor || former>=sys.inserterPool.Length) return false;
                    var other=sys.inserterPool[former];
                    int path=StudySurplus.PathId(f,other.pickTarget);
                    int current=StudySurplus.PathId(f,Tail);
                    if(other.entityId!=old || other.insertTarget!=Box || other.filter!=Item || other.bidirectional ||
                        path<=0 || current<=0 || path==current) return false;
                    CompanionNews.Tell("cube.second",Item);
                }
                return false;
            }
        }
        internal bool BuildingStudyBelt { get { return researchInlet!=null || MatrixInlet!=null; } }
        internal bool PaidStudyLink
        {
            get { return BuildingStudyBelt && AutomationActor.IsCompanion && BlockKit==null && nextStep>0 && built.Count>0; }
        }
        internal CompanionSupport.Request SupportRequest;
        internal long SupportExportGeneration;
        internal SurfaceOutlet OptionalReserve;
        private long nextReserveCheck;
        private int productionUnlocks=-1;
        private long labFeedDeadline, lastLabPoints, observedLabHash;
        private readonly ResearchSupply.BeltProgress labFlow = new ResearchSupply.BeltProgress();
        private bool managingResearchSupply, previousResearchSupply;
        private long researchDeadline, researchFeedUntil, lastResearchHash, lastHashTick;
        private long deliveryHashLimit;
        internal int ExpectedStudyItem;
        private bool onlyStudyDelivery;
        internal bool NoStudyCargo { get; private set; }
        internal int AutomaticDeliveryStudy;

        internal static bool LastReaderTurn(int colors,long left,int active,int automatic)
        {
            return colors>=3 || colors==2 && left==1 && active>0 && active==automatic;
        }
        private readonly IReadOnlyDictionary<int, long> campaignDemand;
        private bool suppliesReady, eventRegistered, disposed;
        private int suppliedLanes, inputLanes;

        private WorkCaption childCaption;
        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal bool ResearchRunsIndependently { get; private set; }
        internal bool LocalStudyLot { get; set; }
        internal long LocalStudyDemand { get; set; }
        internal bool DedicatedCargo { get; set; }
        internal bool EarlyMatrixConstruction { get; set; }
        internal bool MatrixProduction;
        internal bool IgnitionOnly,ImportHub,ProcessFeed,RodPower;
        internal bool GravityRouting;
        internal bool ProcessOutlet;
        internal bool ProcessRouting;
        internal bool EnduranceOre;
        internal int MetalInlet;
        internal HashSet<int> ProcessorTails;
        internal bool OpeningYellow;
        internal Dictionary<int,long> StageSources;
        internal bool OpeningResearchLab { get; set; }
        internal bool LocalStockSearch { get; set; }
        internal List<SurfaceStockRelay> StudyTransfers;
        internal List<SurfaceStockRelay> StudyInlets;
        internal int ShipmentStudy;
        internal bool PreparingResearchFactory { get { return researchOnly && fabrication != null; } }
        internal bool Fabricating { get { return fabrication!=null; } }
        internal bool SiteChosen { get { return !Complete && steps!=null && siteSearch==null; } }
        // A study opens a small factory for a part that nobody makes. As long
        // as nothing of it is being built, larger work can take its place.
        // Whatever stands already keeps running.
        internal bool ReleaseStudyFactory()
        {
            if(!PreparingResearchFactory || HasCommittedConstruction || !CanPauseForDelivery || ValidDelivery()) return false;
            CloseFabrication();
            return true;
        }
        // This is the requested level, not whichever prerequisite was being
        // supplied when the human (or another lab) completed it.
        internal bool StudyStarted { get { return activeResearch!=null; } }
        internal bool StudyFinished
        {
            get { return requestedStudy!=null && (history.TechUnlocked(requestedStudy.ID) ||
                history.TechState(requestedStudy.ID).curLevel>requestedStudyLevel); }
        }

        internal bool HasCommittedConstruction
        {
            get { return !Complete && (savedWork!=null || waiting.Count!=0 || built.Count!=0 || mineRecovery!=null ||
                lockerJob!=null || motorBuild!=null && motorBuild.HasCommittedConstruction ||
                cellBuild!=null && cellBuild.HasCommittedConstruction ||
                mineBuilder!=null && mineBuilder.HasCommittedConstruction ||
                supplyExpansion!=null && supplyExpansion.HasCommittedConstruction ||
                pickupDepot!=null && pickupDepot.HasCommittedConstruction ||
                refill!=null && refill.HasCommittedConstruction ||
                fabrication!=null && fabrication.HasCommittedConstruction); }
        }
        private long nextMatrixPickup;
        private long nextMixedLabPickup;
        private SurfaceWalk mixedLabWalk;
        private int heldLabColor;
        private long depotDeliveryGoal;
        private long labRouteRetry;
        private int depotDeliveryTech, depotDeliveryEntity;
        private StorageComponent deliveryStore;
        private Dictionary<int,int> paidLabBill;
        private int deliveryReader;

        // The last withdrawal and the route survey can fall on different ticks.
        // Pin the actual paid bill and recipient across that boundary.
        private bool ClaimDelivery(Dictionary<int,int> bill,long goal)
        {
            if (!AutomationActor.IsCompanion || activeResearch==null || activeResearch.Items.Length<2 ||
                history.currentTech!=activeResearch.ID || history.TechState(activeResearch.ID).curLevel!=activeResearchLevel ||
                researchLab==null || researchLab.StorageEntity<=0 || goal<=0 || bill.Count==0 ||
                bill.Any(n=>player.package.GetItemCount(n.Key)<n.Value) || !researchLab.Working()) return false;
            depotDeliveryTech=activeResearch.ID;
            depotDeliveryEntity=researchLab.StorageEntity;
            paidLabBill=new Dictionary<int,int>(bill);
            deliveryReader=researchLab.Entity;
            deliveryStore=factory.factoryStorage.storagePool[factory.entityPool[depotDeliveryEntity].storageId];
            depotDeliveryGoal=goal;
            // A stopped mecha can still auto-load a lone color before the
            // worker reaches the depot, repeatedly consuming the same quote.
            // Yield that worker's auto-supply to the paid reader. The normal
            // study decision can enable it again once a complete set is held.
            if (history.autoManageLabItems && bill.Count==1 && GameMain.gameTick-lastHashTick>=7200 &&
                player.mecha.lab!=null && player.mecha.lab.itemPoints.GetCount(bill.Keys.First())>=3600 &&
                !MechaCanStudy(player,activeResearch,1))
            {
                if (!managingResearchSupply)
                {
                    previousResearchSupply=history.autoManageLabItems;
                    managingResearchSupply=true;
                }
                history.autoManageLabItems=false;
            }
            return true;
        }

        private bool ValidDelivery()
        {
            if (depotDeliveryGoal<=0 || activeResearch==null || activeResearch.ID!=depotDeliveryTech ||
                history.currentTech!=depotDeliveryTech || history.TechState(depotDeliveryTech).curLevel!=activeResearchLevel ||
                researchLab==null || researchLab.StorageEntity!=depotDeliveryEntity || !researchLab.Working()) return false;
            return deliveryStore==null || deliveryReader==researchLab.Entity &&
                factory.factoryStorage.storagePool[factory.entityPool[depotDeliveryEntity].storageId]==deliveryStore;
        }

        internal bool CarryingLabCargo
        {
            get
            {
                if (BulkActive || ValidDelivery()) return true;
                if (heldLabColor <= 0 || activeResearch == null || history.currentTech != activeResearch.ID ||
                    researchLab == null || player.package.GetItemCount(heldLabColor) == 0) return false;
                var state = history.TechState(activeResearch.ID);
                long remaining = DysonForecast.HashesRemaining(activeResearch, state);
                var cargo = researchLab.MixedDelivery(player,activeResearch,remaining);
                return cargo != null && cargo.ContainsKey(heldLabColor);
            }
        }

        internal bool CanDeliverToLab(ResearchLab unit, long tick)
        {
            return researchLab != null && researchLab.StorageEntity == unit.StorageEntity && tick >= labRouteRetry;
        }

        internal void UseResearchLab(ResearchLab unit)
        {
            if(unit!=null && deliveryStore!=null && ValidDelivery()) return;
            if (unit == null || researchLab == null || unit.StorageEntity != researchLab.StorageEntity) labRouteRetry = 0;
            if (unit==null || unit.StorageEntity!=depotDeliveryEntity || deliveryReader!=unit.Entity)
            { depotDeliveryGoal=0; deliveryStore=null; }
            researchLab = unit;
            labFlow.Reset();
            labFeedDeadline = researchFeedUntil = nextMatrixPickup = observedLabHash = 0;
        }

        // Only the courier's own walk ends with its errand. A builder below it
        // may be on the way to a paid site and has to arrive first.
        internal bool CanDropDelivery
        {
            get { return player.movementState==EMovementState.Walk &&
                (player.currentOrder==null && player.orders.orderCount==0 || walk!=null && walk.Driving); }
        }

        // A courier which neither delivers nor advances the study gives the
        // worker back. The cubes stay in the bag for the next attempt.
        internal void AbandonDelivery(long tick)
        {
            if (walk!=null) { walk.Dispose(); walk=null; }
            mixedLabWalk=null;
            walkingToBox=0;
            depotDeliveryGoal=0;
            deliveryStore=null;
            paidLabBill=null;
            bulkBill=null;
            bulkLoad=false;
            heldLabColor=0;
            parcelDeparture=0;
            researchFeedUntil=0;
            labRouteRetry=nextMixedLabPickup=tick+3600;
            researchDeadline=tick+7200;
        }

        // A failed delivery is not a failed research project. The bag and
        // already funded lab points belong to this worker and stay intact.
        private bool DelayLabDelivery(long tick)
        {
            if (!AutomationActor.IsCompanion || !researchOnly || walk == null ||
                (depotDeliveryGoal <= 0 && mixedLabWalk != walk)) return false;
            walk.Dispose();
            walk = mixedLabWalk = null;
            depotDeliveryGoal = 0;
            heldLabColor = 0;
            researchFeedUntil = 0;
            labRouteRetry = nextMixedLabPickup = tick + 3600;
            researchDeadline = tick + 7200;
            Status = summary + "\n연구소 운반 경로가 막혀 보유 중인 큐브로 연구를 이어갑니다.";
            return true;
        }

        private bool LabFeedActive(long tick, long uploaded, double[] rates)
        {
            // The shared research total also grows when only the mecha is hashing.
            if (researchLab.Researching(activeResearch.ID)) observedLabHash = uploaded;
            return labFlow.Active(tick, observedLabHash, rates);
        }

        // A shared lab can split the last few cubes across separate readers.
        // Keep one complete, paid multi-colour finish together in the mecha.
        private bool CarriedFinish(long remaining)
        {
            if (!researchOnly || !AutomationActor.IsCompanion || activeResearch==null ||
                !activeResearch.IsLabTech || activeResearch.Items==null || activeResearch.Items.Length<3 ||
                history.currentTech!=activeResearch.ID || researchLab==null || player.mecha.coreEnergy<=0 ||
                remaining<=0 || remaining>7200 || StudyCargo.BatchLimit(activeResearch,remaining)!=remaining)
                return false;
            return StudyCargo.MatchedBatch(player,activeResearch,remaining,
                id=>MallStock.CollectableOutside(factory,id,researchLab.StorageEntity))==remaining;
        }

        private bool FinishFromCargo(long remaining,long tick)
        {
            if (!CarriedFinish(remaining)) return false;
            depotDeliveryGoal=researchFeedUntil=0;
            heldLabColor=0;
            if (MechaCanStudy(player,activeResearch,1))
            {
                EnableCarriedResearch();
                ResearchRunsIndependently=true;
                Status=summary+"\n마지막 연구분 · 기체에 모인 큐브로 연구 중";
                nextTick=tick+30;
                return true;
            }
            for (int i=0;i<activeResearch.Items.Length;i++)
            {
                int item=activeResearch.Items[i];
                int count=(int)ResearchSupply.ItemsNeeded(remaining,activeResearch.ItemPoints[i],
                    player.mecha.lab.itemPoints.GetCount(item));
                if (count>player.package.GetItemCount(item) &&
                    FetchStudyStock(tick,item,count,researchLab.StorageEntity,false)) return true;
            }
            return false;
        }

        // A belt-fed laboratory can keep hashing while Icarus spends a second, physical
        // batch. Only take surplus from product warehouses and only walk for a net time gain.
        private bool PaidMixedReader()
        {
            return AutomationActor.IsCompanion && researchOnly && activeResearch!=null && activeResearch.Items!=null &&
                (researchLab!=null && researchLab.Buffered ||
                    ResearchLab.JointDelivery(activeResearch.Items.Length,history.TechUnlocked(1606))) &&
                history.currentTech==activeResearch.ID && history.techQueueLength==1 &&
                history.TechUnlocked(1126) && researchLab!=null && researchLab.AssignedReader(activeResearch.ID) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                ResearchSupply.FundedHashes(activeResearch.ItemPoints,k=>researchLab.Points(activeResearch.Items[k]))>0;
        }

        internal bool SupplementLabResearch(long tick, long remaining)
        {
            if (!researchOnly || activeResearch == null || researchLab == null || !activeResearch.IsLabTech ||
                history.currentTech != activeResearch.ID || player.mecha.coreEnergy <= 0)
                return false;
            if (PaidMixedReader() || CarriedFinish(remaining) || researchLab.DirectStudy(activeResearch.ID) &&
                researchLab.MixedDelivery(player,activeResearch,remaining)!=null) return false;
            if (PreferStockedLab(remaining,tick))
            {
                history.autoManageLabItems=false;
                return false;
            }
            if (RedistributePaidStudy(tick,remaining)) return true;
            bool sharing=AutomationActor.IsCompanion && activeResearch.Items.Length>1 && researchLab.StorageEntity>0 &&
                researchLab.ReadyFor(activeResearch.ID) && activeResearch.Items.Any(id=>player.mecha.lab.itemPoints.GetCount(id)>0);
            if (!sharing && !researchLab.Researching(activeResearch.ID)) return false;
            int[] colors = activeResearch.Items, costs = activeResearch.ItemPoints;
            Func<int, long> held = i => StudyCargo.HeldPoints(player, colors[i]);
            long carried = ResearchSupply.FundedHashes(costs, held);
            if (carried > 0) history.autoManageLabItems = true;
            if (tick < nextMatrixPickup || carried >= Math.Min(remaining, (sharing?3600L:300L) * Math.Max(1, history.techSpeed))) return false;
            nextMatrixPickup = tick + 300;
            var system = factory.factorySystem;
            int workers = 0;
            for (int i = 1; i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id == i && unit.researchMode && unit.techId == activeResearch.ID && unit.replicating) workers++;
            }
            workers = Math.Max(1, workers);
            long target = sharing ? ResearchSupply.PickupWindow(remaining,costs,held) :
                StudyCargo.BatchLimit(activeResearch, remaining / (workers + 1));
            if (target <= carried) return false;
            // A powered depot can already hold the rest of the level, even
            // before the mecha has bought its first parallel research batch.
            var inLabs=AutomationActor.IsCompanion && colors.Length>1 && researchLab.SharedWorkers()>0 ?
                StudyDepotPoints() : null;
            var boxes = MallStock.In(factory);
            var stops = new List<BoxPickup>();
            for (int i = 0; i < colors.Length; i++)
            {
                int units = (int)ResearchSupply.ItemsNeeded(target, costs[i], held(i));
                // Do not pull the next recipe's inputs to replace cubes that
                // are already committed to this research in the shared lab.
                if (inLabs!=null)
                    units=(int)Math.Min(units,ResearchSupply.ItemsNeeded(remaining,costs[i],held(i)+inLabs[i]));
                if (units == 0) continue;
                if (AutomationActor.IsCompanion && researchLab.Researching(activeResearch.ID) &&
                    researchLab.LiveStudyInlet(colors[i])) return false;
                int room = ReactorFuel.Room(player.package, LDB.items.Select(colors[i]));
                BoxPickup best = null;
                foreach (var box in boxes.Where(b => b.Item == colors[i] && b.Entity != researchLab.StorageEntity &&
                    !PickupBlocked(b.Entity, tick)))
                {
                    int count = Math.Min(Math.Min(units, room), box.PickupCount(factory));
                    if (count <= 0 || box.Exports > 0 && box.PickupCount(factory) < 12) continue;
                    var pos = factory.entityPool[box.Entity].pos;
                    SurfaceWalkMap.Path path = null;
                    if ((pos - player.position).sqrMagnitude > 64)
                    {
                        if (!SurfaceWalk.PollPickup(player,pos,5f,out path))
                        {
                            nextMatrixPickup=tick+1;
                            return false;
                        }
                        if(path==null) continue;
                    }
                    double seconds = path == null ? 0 : path.Length / Math.Max(0.1f, player.mecha.walkSpeed);
                    if (best == null || (count - best.Count) * 3600.0 / costs[i] >
                        (seconds - best.WalkSeconds) * 60 * workers * history.techSpeed)
                        best = new BoxPickup { Box = box, Count = count, WalkSeconds = seconds, Path = path };
                }
                if (best != null) stops.Add(best);
            }
            long affordable = StudyCargo.LoadableWindow(player, activeResearch, target,
                id => stops.Where(s => s.Box.Item == id).Sum(s => (long)s.Count));
            if (affordable <= carried) return false;
            stops.RemoveAll(stop => {
                int index = Array.IndexOf(colors, stop.Box.Item);
                return ResearchSupply.ItemsNeeded(affordable, costs[index], held(index)) == 0;
            });
            // Returning via the current position bounds the cost of any multi-color collection route.
            if ((affordable - carried) / (double)(workers * history.techSpeed) <= 120 * stops.Sum(s => s.WalkSeconds)) return false;
            foreach (var stop in stops.OrderBy(s => s.WalkSeconds))
            {
                if (stop.Path != null)
                {
                    var position = factory.entityPool[stop.Box.Entity].pos;
                    walk = new SurfaceWalk(player, stop.Path, position, 5f, 8f);
                    walkingToBox = stop.Box.Entity;
                    nextMatrixPickup = tick;
                    Status = summary + "\n병렬 연구용 " + LayoutPlanner.ItemName(stop.Box.Item) + " 보관함으로 이동 중";
                    return true;
                }
                int index = Array.IndexOf(colors, stop.Box.Item);
                int needed = (int)ResearchSupply.ItemsNeeded(affordable, costs[index], held(index));
                if(TakeReaderStock(stop.Box,Math.Min(needed,stop.Count),"parallel")>0 && sharing)
                    nextPaidShare=tick+1;
            }
            if (MechaCanStudy(player, activeResearch, 1)) history.autoManageLabItems = true;
            return false;
        }
        internal bool CanPauseForDelivery
        {
            get { return !(windBatch && suppliesReady && steps!=null && nextStep<steps.Length && player.package.GetItemCount(2203)>0) &&
                (mixDeadline==0 || !Scoped || history.currentTech!=DysonForecast.StressTech) && lockerJob==null && (motorBuild==null || motorBuild.CanPauseForDelivery) && CellQuiet && walk == null && order == null && waiting.Count == 0 && craft == null && topOff == null &&
                !pickupProgress.FinishingPickup(GameMain.gameTick) &&
                supplyExpansion == null &&
                !(relayDestination != null && (AutomationActor.IsCompanion || relayDestination.PerStudyLot > 0) &&
                    RemoteIndustry.Spendable(player,relayDestination.Item) > 0) &&
                (fabrication == null || fabrication.CanPauseForDelivery) && (mineBuilder == null || mineBuilder.CanPauseForDelivery) &&
                pickupSearch==null && (pickupDepot == null || pickupDepot.CanPauseForDelivery) && (refill == null || refill.CanPauseForDelivery); }
        }

        internal bool HasMiningEquipment()
        {
            if(plannedMines==null || plannedMines.Length==0) return true;
            foreach(int item in plannedMines.Select(p=>p.item.ID).Distinct())
            {
                int required;
                if(!bill.TryGetValue(item,out required) ||
                    player.package.GetItemCount(item)+MallStock.CollectableCount(factory,item)<required)
                    return false;
            }
            return true;
        }

        internal bool LeavesRoomFor(AutoBuilder addition)
        {
            if (siteSearch != null || mineRecovery != null || addition.steps == null) return false;
            if (supplyExpansion != null && supplyExpansion != addition && !supplyExpansion.LeavesRoomFor(addition)) return false;
            if (fabrication != null && !fabrication.LeavesRoomFor(addition) ||
                mineBuilder != null && !mineBuilder.LeavesRoomFor(addition) || pickupDepot != null && !pickupDepot.LeavesRoomFor(addition) ||
                refill != null && !refill.LeavesRoomFor(addition)) return false;
            if (steps == null) return true;
            return KeepsPlannedSpace(addition.steps.SelectMany(group => group));
        }

        private bool KeepsPlannedSpace(IEnumerable<BuildPreview> addition)
        {
            if(steps==null) return true;
            if(StarterWorkshop)
            {
                // The two jobs share one depot. Circular bounds around sorter
                // arms overlap even at opposite ports. Check the actual shapes.
                var parent=steps.Skip(nextStep).SelectMany(g=>g).ToArray();
                foreach(var extra in addition)
                {
                    if(extra.outputObjId>0 && parent.Any(part=>part.inputObjId==extra.outputObjId &&
                        part.inputFromSlot==extra.outputToSlot)) return false;
                }
                return LandingGround.Fits(factory,parent.Concat(addition).ToArray());
            }
            foreach (var next in addition)
            foreach (var reserved in steps.Skip(nextStep).SelectMany(group => group))
            {
                if (next.inputObjId > 0 && next.inputObjId == reserved.inputObjId && next.inputFromSlot == reserved.inputFromSlot ||
                    next.outputObjId > 0 && next.outputObjId == reserved.outputObjId && next.outputToSlot == reserved.outputToSlot) return false;
                float reach = FootprintRadius(next) + FootprintRadius(reserved);
                if ((next.lpos - reserved.lpos).sqrMagnitude < reach * reach) return false;
            }
            return true;
        }

        private static float FootprintRadius(BuildPreview part)
        {
            if (part.desc.isBelt) return 0.65f;
            if (part.desc.isInserter) return 0.5f + (part.lpos2 - part.lpos).magnitude;
            var size = part.desc.buildCollider.ext;
            return 0.25f + Mathf.Sqrt(size.x * size.x + size.z * size.z);
        }

        internal void AddUnfundedConstruction(HashSet<int> materials)
        {
            if (fabrication != null) fabrication.AddUnfundedConstruction(materials);
            if (mineBuilder != null) mineBuilder.AddUnfundedConstruction(materials);
            if (pickupDepot != null) pickupDepot.AddUnfundedConstruction(materials);
            if (refill != null) refill.AddUnfundedConstruction(materials);
            if (supplyExpansion != null) supplyExpansion.AddUnfundedConstruction(materials);
            if (Complete) return;
            var required = SupplyBill;
            if (!suppliesReady && required != null)
                foreach (var entry in required)
                    if (StudyStock(entry.Key) < entry.Value)
                        materials.Add(entry.Key);
            if (suppliesReady && steps != null && nextStep < steps.Length)
            {
                var group = steps[nextStep];
                int item = group[0].item.ID;
                if (player.package.GetItemCount(item) + MallStock.CollectableCount(factory, item) < PaymentRequired(item, group.Length))
                    materials.Add(item);
            }
        }

        internal bool HasResearchRunway(long ticks)
        {
            if (!researchOnly || activeResearch == null || history.currentTech != activeResearch.ID) return false;
            var state = history.TechState(activeResearch.ID);
            if (state.hashUploaded <= 0) return false;
            long remaining = DysonForecast.HashesRemaining(activeResearch, state);
            if (remaining == 0) return false;
            long needed = Math.Min(remaining, ticks * Math.Max(1, history.techSpeed));
            int[] items = activeResearch.Items, costs = activeResearch.ItemPoints;
            if (history.autoManageLabItems && MechaCanStudy(player, activeResearch, needed)) return true;
            if (researchLab == null || !activeResearch.IsLabTech || !researchLab.Working()) return false;
            // Every reader on a shared depot spends the same stock.
            if (ResearchSupply.FundedHashes(costs, i => researchLab.Points(items[i])) >= Math.Min(remaining, needed*DepotReaders)) return true;
            double[] rates = items.Select(researchLab.FeedRate).ToArray();
            return rates.All(r => r > 0) && LabFeedActive(GameMain.gameTick, state.hashUploaded, rates) && labFlow.Delivering;
        }

        internal static bool MechaCanStudy(Player player, TechProto tech, long hashes)
        {
            if (hashes <= 0 || player.mecha.coreEnergy <= 0) return false;
            return ResearchSupply.FundedHashes(tech.ItemPoints, i => StudyCargo.HeldPoints(player, tech.Items[i])) >= hashes;
        }

        internal void EnableCarriedResearch()
        {
            if (!managingResearchSupply)
            {
                previousResearchSupply = history.autoManageLabItems;
                managingResearchSupply = true;
            }
            history.autoManageLabItems = true;
        }

        internal AutoBuilder(RecipeProto recipe, int productId, double target, int machineId = 0, SurfaceOutlet[] sources = null,
            bool requireInputs = false, SurfaceOutlet[] inventorySources = null, long plannedQuantity = 0, HashSet<int> fabricationPath = null,
            int[] packedInputs = null, Dictionary<int, long> packedBacklog = null, bool continuous = false, HashSet<int> excludedBoxes = null,
            MallStock.Box destination = null, double reserveRate = 0, FactorySiteMap.Anchor[] downstreamSupplies = null,
            bool requireProductDepot = false)
            : this(inventorySources)
        {
            this.recipe = recipe;
            this.productId = productId;
            this.target = target;
            this.plannedQuantity = plannedQuantity;
            this.machineId = machineId;
            this.sources = sources ?? new SurfaceOutlet[0];
            this.requireInputs = requireInputs;
            this.continuous = continuous;
            this.destination = destination;
            this.reserveRate = reserveRate;
            this.excludedBoxes = excludedBoxes;
            this.downstreamSupplies = downstreamSupplies;
            this.requireProductDepot = requireProductDepot;
            if (requireProductDepot) { stockItem = productId; stockRate = target; }
            this.fabricationPath = fabricationPath ?? this.fabricationPath;
            this.packedBacklog = packedBacklog;
            if (packedInputs != null)
                this.packedInputs.UnionWith(packedInputs);
            foreach (TechProto technology in GetStartupResearch())
                startup.Enqueue(technology);
            summary = LayoutPlanner.ItemName(productId) + " " + target.ToString("0.##") + "/분";
            if(startup.Count==0 && packedBacklog!=null && this.packedInputs.Any(OffworldIngot) &&
                AutomationActor.IsCompanion)
                Status=summary+"\n연구용 제련 재고 확인 중";
            else if (startup.Count == 0)
                PlanConstruction();
            else
                Status = summary + "\n선행 설비 연구 준비 중";
        }

        internal AutoBuilder(TechProto technology, SurfaceOutlet[] inventorySources, IReadOnlyDictionary<int, long> campaignDemand = null,
            ResearchLab researchLab = null)
            : this(inventorySources, observingStudy: true)
        {
            researchOnly = true;
            requestedStudy = technology;
            requestedStudyLevel = history.TechState(technology.ID).curLevel;
            activeResearchLevel = requestedStudyLevel;
            this.campaignDemand = campaignDemand;
            this.researchLab = researchLab;
            AddResearch(technology, new HashSet<int>(), startup);
            summary = technology.name;
            Status = summary + "\n선행 설비 연구 준비 중";
        }

        internal AutoBuilder(BuildPreview[] layout, Vector3 stand, string description, SurfaceOutlet[] inventorySources, double minimumPower,
            StationComponent stationBeltStart = null, bool buildingFirstMine = false, SurfaceOutlet beltSource = null, BuildPreview stockBox = null, int stockItem = 0, double stockRate = 0, int existingMiner = 0, ResearchLab researchInlet = null,
            MallStock.Box destination = null)
            : this(inventorySources)
        {
            standalone = true;
            this.minimumPower = minimumPower;
            this.stationBeltStart = stationBeltStart;
            this.existingMiner = existingMiner;
            this.researchInlet = researchInlet;
            this.destination = destination;
            this.stockBox = stockBox;
            this.stockItem = stockItem;
            this.stockRate = stockRate;
            this.buildingFirstMine = buildingFirstMine;
            var attached = new HashSet<int>(layout.Where(p => p.desc.isBelt && p.inputObjId > 0).Select(p => p.inputObjId));
            sources = beltSource != null ? new[] { beltSource } : this.inventorySources.Where(o => attached.Contains(o.EntityId)).ToArray();
            standingPoint = stand;
            summary = description;
            PrepareConstruction(layout);
        }

        internal AutoBuilder(int item, int count, SurfaceOutlet[] inventorySources)
            : this(item, count, inventorySources, false) { }

        internal static AutoBuilder ForMining(int item, int count)
        {
            return new AutoBuilder(item, count, new SurfaceOutlet[0], true);
        }

        internal bool CarriedConstructionBill()
        {
            return bill != null && bill.All(part => RemoteIndustry.Spendable(player,part.Key) >= part.Value);
        }

        private AutoBuilder(int item, int count, SurfaceOutlet[] inventorySources, bool miningOnly)
            : this(new Dictionary<int, int> { { item, count } }, LayoutPlanner.ItemName(item) + " ×" + count, inventorySources, miningOnly) { }

        internal AutoBuilder(Dictionary<int, int> requirements, string description, SurfaceOutlet[] inventorySources, bool miningOnly = false)
            : this(inventorySources)
        {
            standalone = true;
            this.miningOnly = miningOnly;
            summary = description;
            steps = new BuildPreview[0][];
            bill = new Dictionary<int, int>(requirements);
            Status = summary + " 확보 중";
        }

        private AutoBuilder(SurfaceStockRelay destination, int quantity)
            : this(destination.Item, quantity, destination.Upstream == null ? new SurfaceOutlet[0] : new[] { destination.Upstream }, false)
        {
            relayDestination = destination;
            relayQuantity = quantity;
            packedBacklog = destination.PackedBacklog;
            summary = LayoutPlanner.ItemName(destination.Item) + " 공급 창고 보충";
        }

        internal static bool CanStartSurfaceOrder(Player player)
        {
            return player.inhandItemId == 0 && !player.controller.actionBuild.active && player.currentOrder == null &&
                !player.navigation.navigating && player.movementState == EMovementState.Walk;
        }

        private AutoBuilder(SurfaceOutlet[] inventorySources, bool observingStudy = false)
        {
            player = AutomationActor.Current;
            fabricationPath = ProductionChain.ActiveSuppliers;
            planet = AutomationActor.Planet;
            factory = planet.factory;
            game = GameMain.data;
            history = GameMain.history;
            sources = new SurfaceOutlet[0];
            this.inventorySources = inventorySources ?? new SurfaceOutlet[0];
            minimumPower = 1;
            startup = new Queue<TechProto>();
            // Binding the native research queue does not issue a movement or build order.
            // The construction worker can still own a walk when the preceding tech finishes.
            if (!observingStudy && !CanStartSurfaceOrder(player))
                throw new InvalidOperationException("이카루스를 땅에 세우고 손에 든 물건과 건설 도구를 닫은 뒤 시작하세요.");
            if (!player.mecha.constructionModule.droneEnabled || !player.mecha.constructionModule.droneConstructEnabled)
                throw new InvalidOperationException("이카루스의 건설 드론을 켜세요.");

        }

        internal void LeaveOverlap(SurfaceWalkMap.Path escape)
        {
            if (escape != null) walk = SurfaceWalk.LeaveOverlap(player, escape);
        }

        // Keep schedule boundaries and use the very same SavedWork instance
        // that receives native OnBuilt callbacks. Negative owners are paid too.
        internal static SavedWork BlockPlan(PlanetFactory f,BuildPreview[] layout,Vector3 at,string title)
        {
            int n=layout.Length;
            var p=new SavedWork { Planet=f.planet.id,Parts=layout,Stand=at,Name=title,ByCompanion=true,
                ExternalInProto=new int[n],ExternalOutProto=new int[n],
                ExternalInPos=new Vector3[n],ExternalOutPos=new Vector3[n] };
            for(int i=0;i<n;i++)
            {
                int a=layout[i].inputObjId,b=layout[i].outputObjId;
                if(a>0 && layout[i].input==null)
                { p.ExternalInProto[i]=f.entityPool[a].protoId; p.ExternalInPos[i]=f.entityPool[a].pos; }
                if(b>0 && layout[i].output==null)
                { p.ExternalOutProto[i]=f.entityPool[b].protoId; p.ExternalOutPos[i]=f.entityPool[b].pos; }
            }
            return p;
        }
        internal void SaveReader(BlockRecord r)
        {
            r.I=new[]{activeResearch==null ? 0 : activeResearch.ID,activeResearchLevel,bulkTech,
                researchLab==null ? 0 : researchLab.StorageEntity};
            r.T=new[]{nextTick,labRouteRetry,nextMixedLabPickup,bulkGoal,bulkStart,labFeedDeadline,
                observedLabHash,researchFeedUntil,lastResearchHash,lastHashTick,researchDeadline};
            if(bulkBill!=null) r.Counts("bill",bulkBill);
            var state=r.Add("delivery",depotDeliveryTech,depotDeliveryEntity,bulkLoad ? 1 : 0,heldLabColor,
                managingResearchSupply ? 1 : 0,previousResearchSupply ? 1 : 0,deliveryReader);
            state.T=new[]{depotDeliveryGoal};
            if(paidLabBill!=null) state.Counts("paid",paidLabBill);
        }
        internal void LoadReader(BlockRecord r)
        {
            if(r.I[0]==0 || startup.Count==0 || startup.Peek().ID!=r.I[0] || history.currentTech!=r.I[0] ||
                history.TechState(r.I[0]).curLevel!=r.I[1] || (researchLab==null ? 0 : researchLab.StorageEntity)!=r.I[3]) return;
            activeResearch=startup.Dequeue(); activeResearchLevel=r.I[1]; bulkTech=r.I[2];
            previousResearchSupply=history.autoManageLabItems; managingResearchSupply=true;
            nextTick=r.T[0]; labRouteRetry=r.T[1]; nextMixedLabPickup=r.T[2]; bulkGoal=r.T[3]; bulkStart=r.T[4];
            labFeedDeadline=r.T[5]; observedLabHash=r.T[6]; researchFeedUntil=r.T[7];
            lastResearchHash=r.T[8]; lastHashTick=r.T[9]; researchDeadline=r.T[10];
            if(r.Get("bill")!=null) { bulkBill=new Dictionary<int,int>(); r.Get("bill").Restore(bulkBill); }
            var d=r.Get("delivery");
            if(d==null) return;
            managingResearchSupply=d.I[4]!=0; previousResearchSupply=d.I[5]!=0;
            heldLabColor=d.I[3];
            if(d.T[0]<=0 || d.I[0]!=activeResearch.ID || researchLab==null || d.I[1]<=0 ||
                researchLab.StorageEntity!=d.I[1] || researchLab.Entity!=d.I[6] || !researchLab.Working()) return;
            deliveryStore=factory.factoryStorage.storagePool[factory.entityPool[d.I[1]].storageId];
            deliveryReader=d.I[6]; depotDeliveryGoal=d.T[0]; depotDeliveryTech=d.I[0]; depotDeliveryEntity=d.I[1];
            bulkLoad=d.I[2]!=0;
            if(d.Get("paid")!=null) { paidLabBill=new Dictionary<int,int>(); d.Get("paid").Restore(paidLabBill); }
        }

        internal void ResumeCircuit(StationComponent destination,BlockRecord r)
        {
            kitDestination=destination;
            if(destination==null) return;
            if(r.I.Length>1 && r.I[1]!=0) walkingToOutput=destination.entityId;
            if(r.I.Length>=5)
                craftPickup=new CraftPickup { Dock=destination,Entity=destination.entityId,
                    Item=r.I[2],Count=r.I[3],Target=r.I[4] };
        }
        internal BuildPreview[] SaveBlockJob(BlockRecord r)
        {
            if(craft!=null && player.mecha.forge.tasks.Contains(craft))
                r.Add("forge",player.mecha.forge.tasks.IndexOf(craft),craft.recipeId);
            r.Add("circuit",kitCircuit.ToArray());
            if(reissued>0) r.Add("reissued",reissued);
            if(kitDestination!=null)
            {
                int walking=walk!=null && walkingToOutput==kitDestination.entityId ? 1 : 0;
                if(craftPickup!=null && craftPickup.Dock==kitDestination)
                    r.Add("destination",kitDestination.id,walking,craftPickup.Item,craftPickup.Count,craftPickup.Target);
                else r.Add("destination",kitDestination.id,walking);
            }
            r.S=new[]{summary};
            r.Counts("bill",bill);
            r.T=new[]{deadline,nextTick};
            if(steps==null || steps.Length==0 && savedWork==null) return null;
            var all=steps.SelectMany(g=>g);
            var plan=savedWork==null ? BlockPlan(factory,all.Distinct().ToArray(),standingPoint,summary) :
                savedWork.WithSupplement(factory,savedWork.Parts.Concat(all).Distinct().ToArray());
            if(savedWork==null) plan.MinimumPower=minimumPower;
            if(savedWork==null) SurfaceSupply.PlanExits(factory,plan.Parts,r,false);
            r.Bytes=ConstructionLedger.Write(new[]{plan});
            var check=ConstructionLedger.Read(r.Bytes).Single();
            foreach(int id in check.Owners.Where(x=>x<0))
            {
                var ghost=factory.prebuildPool[-id];
                if(ghost.id!=-id || ghost.itemRequired!=0) throw new System.IO.InvalidDataException("unpaid ghost");
                r.Add("ghost",id,ghost.protoId,ghost.modelIndex).Point("at",ghost.pos);
            }
            if(check.Parts.Length!=plan.Parts.Length) throw new System.IO.InvalidDataException("block plan");
            r.I=new[]{nextStep,suppliesReady ? 1 : 0,Complete ? 1 : 0,stationBeltStart==null ? 0 : stationBeltStart.id,
                ReturnStation==null ? 0 : ReturnStation.id,Array.IndexOf(plan.Parts,ReturnTail)};
            foreach(var group in steps)
                r.Add("step",group.Select(p=>Array.IndexOf(plan.Parts,p)).ToArray());
            var signed=r.Add("signed",check.Owners.Concat(check.Parts.SelectMany(p=>new[]{p.inputObjId,p.outputObjId}))
                .Where(id=>id>0).Distinct().ToArray());
            signed.Bytes=FactoryStock.Proof(factory,signed.I);
            if(CheckDedicatedExport!=null && BlockKit!=null && boxLinks.Length!=0)
            {
                var arm=boxLinks.Single();
                r.Add("export",arm.inputObjId,arm.filterId);
            }
            return plan.Parts;
        }
        private bool waitForSurface;
        // Binding a paid receipt may happen in the middle of a walk. Admit
        // no new order until the same surface test as a fresh job succeeds.
        private static ForgeTask RunningCraft(MechaForge forge,BlockRecord task)
        {
            if(task==null || task.I.Length!=2 || forge==null || forge.tasks==null) return null;
            var queue=forge.tasks;
            int i=task.I[0];
            if(i>=0 && i<queue.Count && queue[i].recipeId==task.I[1]) return queue[i];
            // An earlier task may have finished during the pause.
            return queue.LastOrDefault(x=>x.recipeId==task.I[1]);
        }
        private AutoBuilder(PlanetFactory f,BlockRecord r,SavedWork plan)
            : this(FactoryStock.In(f),observingStudy:true)
        {
            if(factory!=f || !AutomationActor.IsCompanion) throw new System.IO.InvalidDataException("wrong worker");
            standalone=true; waitForSurface=true;
            craft=RunningCraft(player.mecha.forge,r.Get("forge"));
            if(r.Get("circuit")!=null) foreach(int item in r.Get("circuit").I) kitCircuit.Enqueue(item);
            summary=r.S[0]; Status=summary;
            if(plan==null) { steps=new BuildPreview[0][]; return; }
            minimumPower=plan.MinimumPower; standingPoint=plan.Stand;
            stationBeltStart=r.I[3]==0 ? null : f.transport.GetStationComponent(r.I[3]);
            var attached=new HashSet<int>(plan.Parts.Where(p=>p.desc.isBelt && p.inputObjId>0).Select(p=>p.inputObjId));
            sources=inventorySources.Where(o=>attached.Contains(o.EntityId)).ToArray();
            PrepareConstruction(plan.Parts);
        }
        internal static AutoBuilder LoadBlockJob(PlanetFactory f,BlockRecord r,out BuildPreview[] layout)
        {
            layout=null;
            var requirements=new Dictionary<int,int>();
            r.Get("bill").Restore(requirements);
            if(r.Bytes.Length==0) return new AutoBuilder(f,r,null){bill=requirements,nextTick=r.T.Length>1 ? r.T[1] : 0};
            bool intact=FactoryStock.ValidProof(f,r.Get("signed"));
            var plan=ConstructionLedger.Read(r.Bytes).Single();
            if(r.All("step").Any(s=>s.I.Any(i=>i<0 || i>=plan.Parts.Length)))
                throw new System.IO.InvalidDataException("invalid block step");
            var original=plan;
            bool paid=plan.Issued.Any(v=>v);
            if(paid && r.I[2]==0) plan=ConstructionRecovery.BlockJob(f,plan);
            if((!intact || plan==null) && paid && r.I[2]==0)
                plan=ConstructionRecovery.EditedBlock(f,original);
            else if(!intact) throw new System.IO.InvalidDataException("changed project");
            if(plan==null || plan.Planet!=f.planet.id) throw new System.IO.InvalidDataException("lost paid wave");
            foreach(var marker in r.All("ghost"))
            {
                int id=-marker.I[0];
                int index=Array.IndexOf(original.Owners,-id);
                if(id<=0 || index<0 || index>=plan.Owners.Length) throw new System.IO.InvalidDataException("missing owner");
                int owner=plan.Owners[index];
                if(owner==0 && ConstructionRecovery.Edits(plan)!=null) continue;
                if(owner>0)
                {
                    // Only the tracked job can attest the OnBuilt transition.
                    var entity=f.entityPool[owner];
                    if(plan==original || entity.protoId!=marker.I[1] || entity.modelIndex!=marker.I[2] ||
                        !entity.pos.Equals(marker.Get("at").Point())) throw new System.IO.InvalidDataException("changed building");
                    continue;
                }
                if(id<=0 || id>=f.prebuildCursor) throw new System.IO.InvalidDataException("missing ghost");
                var ghost=f.prebuildPool[id];
                if(ghost.id!=id || ghost.itemRequired!=0 || ghost.protoId!=marker.I[1] ||
                    ghost.modelIndex!=marker.I[2] || !ghost.pos.Equals(marker.Get("at").Point()))
                    throw new System.IO.InvalidDataException("changed ghost");
            }
            if(plan.Parts.Length<original.Parts.Length)
            {
                // The native ledger only knows the issued prefix. Preserve its object identity.
                int n=plan.Parts.Length;
                plan.Parts=plan.Parts.Concat(original.Parts.Skip(n)).ToArray();
                Array.Resize(ref plan.Issued,original.Parts.Length);
                Array.Resize(ref plan.Owners,original.Parts.Length);
                plan.ExternalInProto=original.ExternalInProto; plan.ExternalOutProto=original.ExternalOutProto;
                plan.ExternalInPos=original.ExternalInPos; plan.ExternalOutPos=original.ExternalOutPos;
            }
            var pieces=layout=plan.Parts;
            if(!paid) SurfaceSupply.PlanExits(f,pieces,r,true);
            var job=new AutoBuilder(f,r,plan);
            if(r.Get("reissued")!=null) job.reissued=r.Get("reissued").I[0];
            try
            {
                var source=r.Get("export");
                if(source!=null)
                {
                    int id=source.I[0], item=source.I[1];
                    long stamp=FactoryStock.Generation(f,id);
                    if(stamp<=0) throw new System.IO.InvalidDataException("changed export box");
                    // Rebuild the depot predicate from SurfaceSupply.LocalExport.
                    job.CheckDedicatedExport=box=>box!=null && box.Entity==id && box.Item==item &&
                        PlanetaryFreight.BlockWorks.Share(f,box) && FactoryStock.Generation(f,id)==stamp;
                }
                job.steps=r.All("step").Select(s=>s.I.Select(i=>pieces[i]).ToArray()).ToArray();
                job.nextStep=r.I[0]; job.suppliesReady=r.I[1]!=0; job.Complete=r.I[2]!=0;
                job.deadline=r.T[0]; job.nextTick=r.T.Length>1 ? r.T[1] : 0; job.bill=requirements;
                if(r.I[4]>0) { job.ReturnStation=f.transport.GetStationComponent(r.I[4]); job.ReturnTail=pieces[r.I[5]]; }
                if(paid)
                {
                    job.savedWork=plan;
                    for(int i=0;i<pieces.Length;i++)
                    {
                        int id=pieces[i].objId=plan.Owners[i];
                        if(id>0) job.built.Add(pieces[i],id);
                        if(id<0) job.waiting.Add(-id,pieces[i]);
                    }
                    job.waveResumed=job.waiting.Count>0;
                    job.pendingClearance=job.steps.Skip(job.nextStep).SelectMany(x=>x).ToArray();
                    if(job.pendingClearance.Length==0) job.pendingClearance=null;
                }
                return job;
            }
            catch { job.Dispose(); throw; }
        }

        internal static AutoBuilder ResumeSaved(SavedWork saved)
        {
            var factory = AutomationActor.Planet.factory;
            var result = new AutoBuilder(saved.Parts, saved.Stand, saved.Name, FactoryStock.In(factory), saved.MinimumPower,
                stockBox: saved.StockIndex < 0 ? null : saved.Parts[saved.StockIndex],
                stockItem: saved.StockItem, stockRate: saved.StockRate);
            try
            {
                var remaining = new List<BuildPreview[]>();
                for (int i = 0; i < saved.Parts.Length; i++)
                    if (saved.Owners[i] > 0) result.built.Add(saved.Parts[i], saved.Owners[i]);
                foreach (var group in result.steps)
                {
                    var pending = group.Where(p => !result.built.ContainsKey(p)).ToArray();
                    if (pending.Length == 0) continue;
                    if (pending.Length != group.Length && pending[0].desc.isBelt)
                    {
                        int first = Array.IndexOf(group, pending[0]);
                        if (first == 0 || pending.Length != group.Length - first)
                            throw new ProductionSiteUnavailable("저장된 벨트가 중간에서 끊겼습니다.");
                        var prior = group[first - 1];
                        pending[0].input = prior; pending[0].inputFromSlot = prior.outputFromSlot; pending[0].inputToSlot = prior.outputToSlot;
                    }
                    remaining.Add(pending);
                }
                result.steps = remaining.ToArray();
                result.pendingClearance = result.steps.SelectMany(group => group).ToArray();
                result.boxLinks = result.boxLinks.Where(p => !result.built.ContainsKey(p)).ToArray();
                if (result.boxLinks.Length>0) result.CheckDedicatedExport=DysonLaunch.SavedAmmunition(factory,saved);
                result.SetConstructionBill(remaining.SelectMany(g => g).ToArray());
                result.suppliesReady = remaining.Count == 0;
                result.savedWork = saved;
                result.resumingSavedWork = true;
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        private void PlanConstruction()
        {
            if (siteSearch != null) siteSearch.Dispose();
            surveyReturn = null;
            surveyOpened = false;
            surveyFailure = null;
            steps = null;
            suppliesReady = false;
            coast=null; coastalStep=0; coastAnnounced=false;
            siteSearch = SurveyProduction(new LayoutPlanner(history, machineId, requireInputs)
                { FiniteInputs = requireInputs && !continuous && plannedQuantity > 0 }).GetEnumerator();
            Status = LayoutPlanner.ItemName(productId) + " 생산 부지 조사 중";
        }

        private void PrepareConstruction(BuildPreview[] layout)
        {
            // A saved plan also contains the pieces already built. Validate
            // only the unissued remainder after ResumeSaved has restored it.
            if(!continuous && stockFeeders!=null && stockFeeders.Count>0 && stockFeeders.All(p=>p.Upstream==null && !p.Refill)) LegacyCleanup.CheckBridge(factory,productId);
            // Late additions (including individual ClearMiner power bids)
            // need the same local concession as the original proposal.
            if(SurfaceSupply.SurveyingExits!=null && SurfaceSupply.SurveyingExits.Relax)
                SurfaceSupply.KeepsMiners(factory,layout);
            pendingClearance = layout;
            plannedMines = layout.Where(p => p.desc.veinMiner || p.desc.oilMiner).ToArray();
            steps = ScheduleWithinReach(layout, standingPoint, player.mecha.buildArea - 2);
            if (destination != null)
            {
                inletArm = layout.Single(p => p.desc.isInserter && p.outputObjId == destination.Entity && p.filterId == destination.Item);
                var storage = destination.Find(factory);
                if (storage == null) throw new ProductionSiteUnavailable("증설할 보관함의 설치 상태가 바뀌었습니다.");
                inletStartStock = storage.GetItemCount(destination.Item);
            }
            boxLinks = layout.Where(IsBoxLink).ToArray();
            SetConstructionBill(layout);
            construction = new NativeConstruction(player);
            PlanetFactory.onFactoryBuildEntity += OnBuilt;
            eventRegistered = true;
            Status = summary + "\n건설 자재 확인 중";
        }

        private void SetConstructionBill(BuildPreview[] layout)
        {
            bill = layout.GroupBy(part => part.item.ID).ToDictionary(group => group.Key, group => group.Count());
            if(coast!=null) bill[FoundationWork.Item]=coast.Tiles;
            Vector3 bed;
            var afloat=!AutomationActor.IsCompanion || planet==null || planet.waterItemId==0 ? null : layout.FirstOrDefault(part=>part.desc.isBelt &&
                part.lpos.magnitude<planet.realRadius+.5f && !SurfaceGround.TryDry(planet,part.lpos,out bed));
            if(afloat!=null)
                Debug.Log("DSP Layout Planner site search: belt over water tick="+GameMain.gameTick+" tiles="+layout.Count(part=>part.desc.isBelt &&
                    part.lpos.magnitude<planet.realRadius+.5f && !SurfaceGround.TryDry(planet,part.lpos,out bed))+" of="+layout.Count(part=>part.desc.isBelt)+
                    " item="+productId+" first="+afloat.lpos.ToString("F1"));
            stockBill = null;
            if (stockFeeders != null && stockFeeders.Count > 0)
            {
                stockBill = new Dictionary<int, int>(bill);
                if(AutomationActor.IsCompanion && LocalStudyLot && !EquipmentReceipt &&
                   !continuous && StudyTransfers!=null && bill.Count>0)
                    StudyCargo.ScheduleCommissioning(player,bill,stockFeeders);
                foreach (SurfaceSupply.StockFeeder feeder in stockFeeders)
                {
                    if(feeder.SplitDelivery) continue;
                    int current;
                    stockBill.TryGetValue(feeder.Item, out current);
                    if (feeder.Outstanding > 0) stockBill[feeder.Item] = checked(current + feeder.Outstanding);
                }
            }
            mineBeltBill = null;
            if (!buildingFirstMine || stockFeeders != null || !layout.Any(p => p.desc.veinMiner) ||
                layout.Any(p => p.desc.isInserter || p.desc.isPowerGen && !p.desc.windForcedPower)) return;
            var belts = layout.Where(p => p.desc.isBelt).GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count());
            if (belts.All(pair => player.package.GetItemCount(pair.Key) >= pair.Value)) return;
            // Start the miner while the missing output belts are being sourced. Its buffer can fund those belts.
            foreach (int item in belts.Keys) bill.Remove(item);
            mineBeltBill = belts;
        }

        internal double SetupMinutes()
        {
            var path = SurfaceGround.FindPath(planet, player.position, standingPoint);
            if (path == null) return double.PositiveInfinity;
            var budget = new ConstructionBudget(player, new SurfaceSupply(planet, history, FactoryStock.In(factory)));
            return path.Length / (60 * Math.Max(0.1f, player.mecha.walkSpeed)) +
                budget.Minutes(bill);
        }

        internal double InletCapacity { get { return stockRate; } }

        private void AdvanceMineBill()
        {
            if (mineBeltBill == null || waiting.Count != 0 || nextStep >= steps.Length || !steps[nextStep][0].desc.isBelt) return;
            bill = mineBeltBill;
            mineBeltBill = null;
            suppliesReady = false;
        }

        private Queue<TechProto> GetStartupResearch()
        {
            var result = new Queue<TechProto>();
            var seen = new HashSet<int>();
            if (!history.RecipeUnlocked(recipe.ID))
                AddResearch(recipe.preTech, seen, result);
            ItemProto[] items = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null).ToArray();
            AddEquipmentResearch(items, item => item.prefabDesc.isBelt, seen, result);
            AddEquipmentResearch(items, item => item.prefabDesc.isInserter, seen, result);
            AddEquipmentResearch(items, item => item.prefabDesc.isLab ? recipe.Type == ERecipeType.Research :
                item.prefabDesc.isAssembler && item.prefabDesc.assemblerRecipeType == recipe.Type, seen, result);
            if (machineId != 0 && !history.ItemUnlocked(machineId))
            {
                ItemProto machine = LDB.items.Select(machineId);
                AddResearch(machine.handcraft != null ? machine.handcraft.preTech : null, seen, result);
            }
            if (planet.windStrength > 0)
                AddEquipmentResearch(items, SurfacePower.IsWind, seen, result);
            var supply = new SurfaceSupply(planet, history);
            if (recipe.Items.Any(supply.HasOre))
                AddEquipmentResearch(items, SurfaceSupply.IsMiner, seen, result);
            if (recipe.Items.Any(supply.HasOil))
                AddEquipmentResearch(items, SurfaceSupply.IsOilExtractor, seen, result);
            if (recipe.Items.Any(supply.HasWater))
                AddEquipmentResearch(items, item => SurfaceSupply.IsWaterPump(item) && item.prefabDesc.waterTypes.Contains(planet.waterItemId), seen, result);
            if (recipe.Results.Any(id => id != productId && LDB.items.Select(id).IsFluid))
                AddEquipmentResearch(items, SurfaceSupply.IsBuffer, seen, result);
            if (packedInputs.Count > 0 || (plannedQuantity > 0 && recipe.Items.Any(item => player.package.GetItemCount(item) > 0 &&
                !sources.Any(source => source.ItemId == item) && !supply.HasOre(item) && !supply.HasOil(item) && !supply.HasWater(item))))
                AddEquipmentResearch(items, SurfaceSupply.IsStockStorage, seen, result);
            return result;
        }

        private void AddEquipmentResearch(ItemProto[] items, Func<ItemProto, bool> matches, HashSet<int> seen, Queue<TechProto> queue)
        {
            ItemProto[] usable = items.Where(matches).ToArray();
            if (usable.Any(item => history.ItemUnlocked(item.ID)))
                return;
            ItemProto basic = usable.Where(item => item.handcraft != null && item.handcraft.preTech != null)
                .OrderBy(item => item.Grade).ThenBy(item => item.handcraft.preTech.ID).ThenBy(item => item.ID).FirstOrDefault();
            if (basic == null)
                throw new InvalidOperationException("이 생산에 필요한 기본 설비의 해금 경로를 찾지 못했습니다.");
            AddResearch(basic.handcraft.preTech, seen, queue);
        }

        private void AddResearch(TechProto tech, HashSet<int> seen, Queue<TechProto> queue)
        {
            if (tech == null || history.TechUnlocked(tech.ID) || !seen.Add(tech.ID))
                return;
            foreach (int id in (tech.PreTechs ?? Array.Empty<int>()).Concat(tech.PreTechsImplicit ?? Array.Empty<int>()))
                AddResearch(LDB.techs.Select(id), seen, queue);
            foreach (var input in ResearchIndustryGate.ComponentResearch(player,tech,inventorySources))
                AddResearch(input,seen,queue);
            queue.Enqueue(tech);
        }

        // A discarded supply order can be quoted again by the next project.
        // Retain one promising ore-site pose per planet, never the bill, mine,
        // path or clearance. A failed live recheck falls through to all sites.
        private sealed class OreSite
        {
            private readonly SurfaceGround.SiteState ground;
            private readonly Vector3 origin;
            private readonly int product, recipeId, machine, unlocked;
            private readonly long units, tick;
            private readonly double rate;
            private readonly float reach;
            private readonly bool depot;
            private readonly FactorySiteMap.Anchor[] anchors;
            internal readonly Vector3 Center;
            internal readonly int Turn;

            internal OreSite(AutoBuilder job, Vector3 origin, FactorySiteMap.Anchor[] anchors)
            {
                ground = new SurfaceGround.SiteState(job.factory);
                this.origin = origin; this.anchors = anchors;
                product = job.productId; recipeId = job.recipe.ID; machine = job.machineId;
                rate = job.target; units = job.plannedQuantity; depot = job.requireProductDepot;
                unlocked = job.history.recipeUnlocked.Count; reach = job.player.mecha.buildArea;
                tick = GameMain.gameTick;
                Center = job.quotedCenter; Turn = job.quotedTurn;
            }

            internal bool Matches(AutoBuilder job, Vector3 from, FactorySiteMap.Anchor[] sources)
            {
                long age = GameMain.gameTick - tick;
                return age >= 0 && age <= 600 && product == job.productId && recipeId == job.recipe.ID &&
                    machine == job.machineId && rate == job.target && units == job.plannedQuantity &&
                    depot == job.requireProductDepot && unlocked == job.history.recipeUnlocked.Count &&
                    reach == job.player.mecha.buildArea && ground.Matches(job.factory) &&
                    from.Equals(origin) && anchors.SequenceEqual(sources);
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, OreSite> oreSites =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, OreSite>();

        private int longInletCells;
        private long longInletStart;

        private IEnumerable<Tuple<FactorySiteMap.Candidate,int>> OpeningSites(SurfaceSupply supply,Vector3 origin,float reach)
        {
            // Keep a close pair together. Among ties leave the largest draw local,
            // with an iron depot nearby for the next circuit or equipment row.
            var ports=supply.RatedAnchors(recipe,productId,target);
            var iron=MallStock.Supplied(factory).Where(b=>b.Item==Plate).Select(b=>factory.entityPool[b.Entity].pos).ToArray();
            var ranked=ports.Select(a=>new {a.Position,Near=ports.Where(b=>
                (a.Position-b.Position).sqrMagnitude<=reach*reach).Select(b=>b.Item).Distinct().ToArray()})
                .OrderByDescending(a=>a.Near.Length)
                .ThenByDescending(a=>a.Near.Sum(id=>recipe.ItemCounts[Array.IndexOf(recipe.Items,id)]))
                .ThenBy(a=>iron.Select(p=>(p-a.Position).sqrMagnitude).DefaultIfEmpty(0).Min())
                .ThenBy(a=>(a.Position-origin).sqrMagnitude).Select(a=>a.Position).Distinct().Take(2).ToArray();
            var seen=new HashSet<Vector3>();
            foreach (var anchor in ranked)
            foreach (var site in FactorySiteMap.Infill(planet,anchor).Take(48)
                .OrderBy(s=>ports.GroupBy(a=>a.Item).Sum(g=>g.Min(a=>(a.Position-s.Position).magnitude))).Take(16))
            {
                if (!seen.Add(site.Position)) continue;
                site.Walk=SurfaceGround.ArcLength(planet,origin,site.Position);
                for(int turn=0;turn<4;turn++) yield return Tuple.Create(site,turn);
            }
        }

        private void LogInlet(SurfaceSupply.OpeningFeed feed,string result)
        {
            Debug.Log("DSP Layout Planner site search: long inlet item="+productId+" source="+feed.Item+
                " cells="+feed.Cells+" costMin="+feed.Cost.ToString("0.##")+
                " savesMinPerHour="+feed.Saving.ToString("0.##")+" result="+result+" tick="+GameMain.gameTick+
                (feed.Parts==null ? "" : " end="+(feed.Parts.Any(p=>p.desc.isStorage) ? "box" : "open"))+feed.Value);
        }

        private string PriceInlet(SurfaceSupply.OpeningFeed feed,ConstructionBudget budget,Dictionary<int,int> committed)
        {
            var module=player.mecha.constructionModule;
            if (module==null || module.droneAliveCount<=0 || history.constructionDroneSpeed<=0) return "no-drone";
            var parts=feed.Parts;
            bool covered;
            // Quote the marginal bill so two long inputs cannot spend the same stack.
            double prior=committed.Count==0 ? 0 : budget.Minutes(committed);
            foreach(var part in parts) ConstructionBudget.Add(committed,part.item,1);
            feed.Cost=budget.Estimate(committed,out covered)-prior;
            if (!covered || !(feed.Cost>=0)) return "unfunded";
            var cells=parts.Where(p=>p.desc.isBelt).Select(p=>p.lpos).ToArray();
            double speed=Math.Max(.1,player.mecha.walkSpeed);
            double walk=0,flight=0;
            // Price each short dispatch from its middle. Actual stands and
            // payment still go through ScheduleWithinReach and native construction.
            for(int start=0;start<cells.Length;)
            {
                int end=start+1;
                while(end<cells.Length && (cells[end]-cells[start]).magnitude<ConstructionWorksite.BeltWorkRadius) end++;
                var group=cells.Skip(start).Take(end-start).ToArray();
                flight+=ConstructionWorksite.FlightSeconds(group[group.Length/2],new[]{group},module.droneAliveCount,
                    Math.Max(1,Math.Min(4,history.constructionDroneMovement)),history.constructionDroneSpeed);
                start=end;
            }
            for(int i=1;i<cells.Length;i++) walk+=(cells[i]-cells[i-1]).magnitude;
            double metres=SurfaceGround.ArcLength(planet,parts[0].lpos,feed.Head.lpos);
            int belts;
            if (committed.TryGetValue(Conveyor,out belts) && belts>player.package.GetItemCount(Conveyor) &&
                belts-feed.Cells<=player.package.GetItemCount(Conveyor))
                walk+=2*MallStock.Supplied(factory).Where(b=>b.Item==Conveyor && b.Exports==0)
                    .Select(b=>SurfaceGround.ArcLength(planet,player.position,factory.entityPool[b.Entity].pos))
                    .DefaultIfEmpty(0).Min();
            feed.Cost+=((metres+walk)/speed+flight)/60;
            // A full stack per round trip is a conservative estimate for hand delivery.
            double seconds=2*Math.Max(0,metres-16)/speed;
            feed.Saving=Math.Min(60,seconds*feed.Rate/Math.Max(1,StudyCargo.Parcel(LDB.items.Select(feed.Item))));
            double hours=Math.Max(0,(P.Deadline(1605)-GameMain.gameTick)/216000.0);
            if (BootstrapPolicy.Start(factory).Spread && !standalone)
            {
                // The first automatic line also replaces hand assembly. Count
                // minutes of replicator time per hour at the requested rate.
                bool first=!BootstrapPolicy.Running(factory,productId);
                if (!history.TechUnlocked(1605))
                    hours=Math.Max(hours,!BootstrapPolicy.Running(factory,6002) || !BootstrapPolicy.Running(factory,6003) ? 3 : 1);
                if (first && recipe.Handcraft)
                    feed.Saving=Math.Min(60,feed.Saving+target*recipe.TimeSpend/
                        (60.0*Math.Max(.01,player.mecha.replicateSpeed)*recipe.ResultCounts[Array.IndexOf(recipe.Results,productId)]));
                feed.Value=" first="+first+" hours="+hours.ToString("0.##");
                if (first && feed.Cost<=10) return null;
            }
            return feed.Cost<feed.Saving*hours ? null : "too-costly";
        }

        private sealed class OpeningGround
        {
            internal int Revision, Cursor;
            internal bool Reported;
            internal readonly HashSet<Vector3> Cells=new HashSet<Vector3>();
            internal void Include(Vector3 point)
            {
                Cells.Add(new Vector3(Mathf.Round(point.x/12),Mathf.Round(point.y/12),Mathf.Round(point.z/12)));
            }
            internal bool Changed(PlanetFactory f)
            {
                int now=GroundNews.Revision(f);
                if (now==Revision)
                {
                    // Without hooks a newly built part can still open a local feed.
                    if (now==0 && f.entityCursor!=Cursor)
                    {
                        if (f.entityCursor<Cursor || f.entityCursor-Cursor>128) return true;
                        for (int i=Cursor;i<f.entityCursor && i<f.entityPool.Length;i++)
                            if (f.entityPool[i].id==i)
                            {
                                var p=f.entityPool[i].pos;
                                if (Cells.Contains(new Vector3(Mathf.Round(p.x/12),Mathf.Round(p.y/12),Mathf.Round(p.z/12)))) return true;
                            }
                        Cursor=f.entityCursor;
                    }
                    return false;
                }
                foreach (var cell in Cells)
                    if (GroundNews.Touched(f,Revision,cell*12,19)) return true;
                Revision=now;
                return false;
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BootstrapPolicy.Retry,OpeningGround> openingGround =
            new System.Runtime.CompilerServices.ConditionalWeakTable<BootstrapPolicy.Retry,OpeningGround>();

        // Every site that fits has a product end closed in by other parts. Such a site is better than none.
        private bool acceptClosed;
        private IEnumerable<int> SelectSite(LayoutPlanner planner)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            long began = GameMain.gameTick;
            planner.MixedInputs=EquipmentReceipt && LocalStudyLot && !continuous && WorkshopMachine(recipe)!=0 &&
                MixedEquipment(productId,recipe.Items.Length) && recipe.Results.Length==1 && plannedQuantity>0 &&
                recipe.Items.All(packedInputs.Contains) && recipe.Items.Distinct().Count()==recipe.Items.Length;
            if (LocalStudyLot && StudyTransfers != null && !continuous && AutomationActor.IsCompanion)
            {
                int reserve = 2 * (recipe.Items.Length + recipe.Results.Length);
                planner.CheckStudySorters(id => player.package.GetItemCount(id) +
                    MallStock.CollectableCount(factory, id) >= reserve);
            }
            if (LocalStudyLot)
                planner.StudyMachineLimit = SupplyChainPlan.StudyMachineLimit(plannedQuantity,
                    recipe.ResultCounts[Array.IndexOf(recipe.Results, productId)],
                    LayoutPlanner.CyclesPerMinute(LDB.items.Select(machineId), recipe), recipe.Items.Length, AutomationActor.IsCompanion);
            Vector3 origin;
            SurfaceWalkMap.Path escape;
            var anchor = sources.FirstOrDefault();
            if (!SurfaceGround.TryWorkOrigin(planet, player.position, anchor == null ? player.position : anchor.Position, out origin, out escape))
                throw new UnreachableWorksite("이카루스가 겹친 장애물에서 걸어 나갈 작업 발판을 찾지 못했습니다.")
                { Diagnostic = Scoped ? new SiteFailure(P.Failure.NoAccess, recipe.ID, productId, 0, 0, 0, null) : null };
            double rate = target;

            // The machine block needs a work position. Long supply belts use additional positions.
            float reach = player.mecha.buildArea - 2f;
            int dryCenters = 0, layoutsFound = 0, clearGeometry = 0, dryLayouts = 0, bufferedLayouts = 0;
            int completeInlets = 0, surveyedMachines = 0, poweredSites = 0;
            int eligiblePowerFailures = 0, eligiblePowered = 0, storageFailures = 0, routingFailures = 0, accessFailures = 0, closedEnds = 0, plainPlans = 0;
            var grids = new HashSet<int>();
            PowerSimulation.Margin debtor=null;
            var coverage = new HashSet<Vector3>();
            bool scoped = Scoped;
            var unavailableInlets = new HashSet<int>();
            string lastCondition = "";
            var walkMap = SurfaceGround.Map(planet, origin);
            bool surveyWalks = AutomationActor.IsCompanion;
            int coastChecks=0;
            CoastalSite chosenCoast=null;
            bool shore=surveyWalks && factory.platformSystem!=null && planet.waterItemId==1000 &&
                productId!=FoundationWork.Item && history.foundationUnlocked && history.RecipeUnlocked(112);
            var surveyGround = new SurfaceGround.SiteState(factory);
            if (surveyWalks) walkMap.BeginWorkSurvey();
            var power = FuelConstruction && scoped ? SurfacePower.Starter(planet,history) :
                IndustrialGrid ? new SurfacePower(planet,history) :
                SurfacePower.ForProduction(planet, history, continuous, plannedQuantity,
                StudyTransfers!=null, LocalStudyDemand, EquipmentReceipt);
            if (scoped) power.Phase = Phase;
            power.StartingFuel=FuelConstruction;
            StockedStudyPower=power.UsesStudyPeak;
            if (surveyWalks) power.BeginPlacementSurvey();
            var deferredPower = new List<FactoryPowerSite>();
            var tightPower = new List<FactoryPowerSite>();
            var probes = new FactoryPowerSite.Probes();
            bool checkedLocalPower = false;
            var usableSources = sources.Where(source => (!continuous || source.SelfFed) &&
                FactoryStock.Available(factory, source)).ToArray();
            // Use the same paid processor lane for anchoring, local routing
            // and the distant search. Otherwise a closer Purple tap wins
            // even after the order has completed a separate processor row.
            if (GravityRouting && recipe.ID==52 && ProcessorTails!=null && ProcessorTails.Count!=0)
            {
                usableSources=usableSources.Where(o=>SurfaceSupply.ChipSource(o.ItemId,o.EntityId,
                    ProcessorTails,o.SelfFed,o.Finite,o.ItemId==1303 ? FactoryStock.PickupLoad(factory,o.EntityId) : 0) &&
                        (o.ItemId!=1303 || FactoryStock.MatrixPart(factory,o.EntityId) &&
                        FactoryStock.Generation(factory,o.EntityId)>0 && o.HasCargo(factory)))
                    .ToArray();
                Debug.Log("DSP Layout Planner site search: chip reservation tick="+GameMain.gameTick+
                    " tails="+string.Join(",",usableSources.Where(o=>o.ItemId==1303).Select(o=>o.EntityId)));
            }
            var start=BootstrapPolicy.Start(factory);
            Vector3 iron=Vector3.zero,copper=Vector3.zero;
            bool early=surveyWalks && !resumingSavedWork && destination==null &&
                (continuous && requireInputs || LocalStudyLot && (productId==6001 || productId==1202 || productId==1301)) &&
                (BootstrapPolicy.OpeningLine(productId) || productId==1101 || productId==1104 || productId==1102) &&
                planet.galaxy!=null && planet.id==planet.galaxy.birthPlanetId && !StationSupply.HasOwnedHub(planet);
            if (early && !start.Compact && BootstrapPolicy.Separate(factory,reach,out iron,out copper)) start.Spread=true;
            // The first survey finds the pair of fields itself. Until a mine
            // stands, equal quotes on an untouched planet must stay equal.
            bool cluster=early && start.Spread && BootstrapPolicy.Mining(factory);
            var supply = new SurfaceSupply(planet, history, usableSources, excludedBoxes: excludedBoxes)
                {StudyReceiverInputs=StudyReceiverInputs,DedicatedCargo=DedicatedCargo};
            if (early && (productId==1101 || productId==1104 || productId==1102)) supply.ProtectOpeningBanks();
            bool matrixRoute=scoped && continuous && (history.TechUnlocked(1312) || MatrixProduction && Phase!=null && Phase.CrystalBridge) && history.TechUnlocked(1605) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling;
            // Leave the ongoing pre-Purple support project on its original
            // construction schedule. Matrix orders can bridge immediately.
            supply.JointRouting=matrixRoute && (MatrixProduction || history.TechUnlocked(1126)) &&
                (recipe.Items.Length>1 || GravityRouting && history.TechUnlocked(1705)) && requireInputs;
            // Before interstellar logistics the first Red line must join a coal
            // field and an oil field that can lie a third of the planet apart.
            bool openingRed=scoped && continuous && requireInputs && MatrixProduction && recipe.ID==18 &&
                AutomationActor.IsCompanion && !history.TechUnlocked(1605);
            supply.JointRouting|=openingRed;
            supply.GravityRouting=supply.JointRouting && GravityRouting;
            supply.ProcessRouting=ProcessRouting && supply.GravityRouting;
            supply.EnduranceOre=EnduranceOre;
            supply.ExtendedRouting=supply.GravityRouting && (supply.ProcessRouting || recipe.ID==40 || recipe.ID==99 || recipe.ID==104 || recipe.ID==52 || recipe.ID==102);
            supply.PurpleRouting=supply.JointRouting && MatrixProduction && !history.TechUnlocked(1142) &&
                (recipe.ID==33 || recipe.ID==36 || recipe.ID==55);
            if (supply.PurpleRouting || openingRed) supply.ExtendedRouting=true;
            // Prefer a physical connection between stages of the first Yellow
            // shipment. A short discharge belt holds only a few crystals.
            if (scoped && OpeningYellow && !continuous && !history.TechUnlocked(1605) &&
                StudyTransfers!=null && StageSources!=null && StageSources.Count>0)
            {
                supply.JointRouting=supply.GravityRouting=supply.ExtendedRouting=true;
                supply.YellowSources=StageSources;
            }
            if (supply.GravityRouting || (OpeningYellow || supply.PurpleRouting) && MatrixProduction)
                supply.IncludeShared(SharedDepots);
            supply.ProcessorTails=ProcessorTails;
            supply.MetalInlet=MetalInlet;
            if (matrixRoute && LaterFeeds!=null) supply.KeepApproaches(LaterFeeds);
            bool onward=matrixRoute && (MatrixProduction || ProcessOutlet) && !requireProductDepot && destination==null &&
                productId<6001;
            var budget = new ConstructionBudget(player, supply);
            var costByBill = new Dictionary<string, double>();
            ItemProto tank = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                history.ItemUnlocked(item.ID) && SurfaceSupply.IsBuffer(item)).OrderBy(item => item.Grade).ThenBy(item => item.ID).FirstOrDefault();
            BuildPreview[] bestLayout = null;
            BuildPreview bestDepot = null;
            int attemptedDepots = 0, fittedDepots = 0;
            ItemProto depotItem = requireProductDepot ? LDB.items.Select(2101) : null;
            var depotArms = requireProductDepot ? LDB.items.dataArray.Where(it => it != null && it.prefabDesc != null &&
                it.prefabDesc.isInserter && history.ItemUnlocked(it.ID)).OrderBy(it => it.Grade).ThenBy(it => it.ID).ToArray() : null;
            var bestMissing = new int[0];
            int outside=0,skippedGrid=0;
            int[] closestMiss=null;
            Action<int[]> trackMiss=failed=>{
                unavailableInlets.UnionWith(failed);
                if(closestMiss==null || failed.Length<closestMiss.Length) closestMiss=failed;
            };
            var best = new LayoutPlacementScore(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, float.PositiveInfinity);
            // Launchers have to be fed from this chest later. A site that
            // walls it in is only taken after every roomier one has failed.
            // One silo clears the frame, but a sail line needs three ejectors.
            bool magazine=Magazine && continuous && requireProductDepot && destination==null && AutomationActor.IsCompanion &&
                (LaunchFeed.LauncherCargo(2311,productId) || LaunchFeed.LauncherCargo(2312,productId));
            int rows=LaunchFeed.LauncherCargo(2311,productId) ? 5 : 1, bestRows=-1;
            bool bestOpen=!magazine;
            int walled=0;
            int examined = 0;
            int acceptedAt=0,connectedBefore=0;
            int blockedOutput=0,blockedApproach=0,blockedClearance=0,blockedReach=0;
            long acceptedTick=0;
            bool settled=false,finitePlan=false;
            var acceptedGround=surveyGround;
            var acceptedArea=new GroundNews.Bounds();
            SiteConflict conflict = null;
            Action<string> report = result => Debug.Log("DSP Layout Planner site search: item=" + productId +
                ", name=" + LayoutPlanner.ItemName(productId) + ", recipe=" + recipe.ID + ", result=" + result +
                ", candidates=" + examined + ", dry=" + dryCenters + ", layouts=" + layoutsFound +
                ", geometry=" + clearGeometry + ", connected=" + completeInlets + ", last native result=" + lastCondition +
                ", continuous=" + continuous + ", rate=" + target.ToString("0.###") + ", units=" + plannedQuantity +
                ", depot=" + requireProductDepot + (magazine ? "/"+bestRows+"/"+walled : "") + ", through=" + (destination==null ? 0 : destination.Entity) +
                ", packed=" + string.Join("/",packedInputs) + ", inlets=" + string.Join("/",unavailableInlets) +
                (productId==6001 ? ", localLot="+LocalStudyLot+", machineLimit="+planner.StudyMachineLimit+
                    ", storageFailures="+storageFailures+", routeFailures="+routingFailures+
                    ", blueUnfunded="+supply.BlueUnfunded+", blueNoBox="+supply.BlueNoBox+
                    ", blueReordered="+supply.BlueReordered : "") +
                ", beyondReach=" + outside + ", skippedGrid=" + skippedGrid + ", settled=" + settled +
                ", activeSources=" + string.Join(";",recipe.Items.Select(id=>id+"@"+supply.OutletCapacity(id).ToString("0.###"))) +
                ", links=" + supply.LinkSummary() + ", tiles=" + supply.ReusedTiles + "/" + supply.BeltChecks +
                ", site=" + (conflict==null ? "-" : conflict.Trace(factory)) + "/" + surveyGround.Matches(factory) +
                ", grids="+string.Join("/",grids)+", powerFailures="+eligiblePowerFailures+", accessFailures="+accessFailures+", poweredSites=" + poweredSites + ", depots=" + fittedDepots + "/" + attemptedDepots +
                ", blocked(out/approach/clearance/reach)="+blockedOutput+"/"+blockedApproach+"/"+blockedClearance+"/"+blockedReach+
                ", reach=" + reach + ", tick=" + GameMain.gameTick + ", ticks=" + (GameMain.gameTick - began) +
                ", wallMs=" + elapsed.ElapsedMilliseconds);
            double smallerInlet = 0;
            int inletsWithinReach=0, inletsRated=0;
            double pickupSeconds=0;
            double chosenTravel = 0;
            string description = "";
            var anchors = supply.JointRouting ? supply.RatedAnchors(recipe,productId,target) : supply.SiteAnchors(recipe);
            var inputPorts=anchors;
            var localInputs=surveyWalks && continuous && requireInputs && packedInputs.Count==0 ?
                recipe.Items.Distinct().Where(i=>!supply.HasOre(i) && !supply.HasOil(i) && !supply.HasWater(i) &&
                    supply.HasBeltSource(i)).ToArray() : new int[0];
            var neighbors = (downstreamSupplies ?? new FactorySiteMap.Anchor[0]).ToLookup(a => a.Item);
            float tileMeters = planet.realRadius * BlueprintUtils.GetLatitudeRadPerGrid(planet.aux.activeGrid.segment);
            if (neighbors.Count > 0) anchors = anchors.Concat(downstreamSupplies).Distinct().ToArray();
            if (destination != null)
                anchors = anchors.Concat(new[] { new FactorySiteMap.Anchor { Item = productId, Position = factory.entityPool[destination.Entity].pos } }).ToArray();
            var remoteOptions = new List<Tuple<FactorySiteMap.Candidate, int, int>>();
            Func<bool> needsConnection = () => bestLayout == null || !bestOpen || best.MissingInputs != 0 || best.RecurringTransfers != 0;
            var infill = !surveyWalks ? null : new FactorySiteMap.LocalSurvey(
                needsConnection, point => {
                    Vector3 dry;
                    return TryDryGround(point,out dry) &&
                        LandingGround.BeltFits(factory,point+point.normalized*0.4f,0);
                });
            Func<FactorySiteMap.Anchor,FactorySiteMap.Anchor,double> junction = null;
            if (surveyWalks && planner.UseFactoryPatterns && recipe.Items.Length > 1)
                junction = (a,b) => LearnedPatterns.Factory.JunctionFraction(recipe.ID,
                    a.ProducerRecipe, a.Item, b.ProducerRecipe, b.Item);
            var centers=scoped ? PreferredCenters : null;
            if (scoped && supply.GravityRouting && recipe.ID==104 && centers==null)
            {
                // Quote the junction of the three live inputs first. This
                // changes survey order only. Keep the full clearance search.
                var feeds=recipe.Items.Select(id=>anchors.Where(a=>a.Item==id)
                    .OrderBy(a=>(a.Position-origin).sqrMagnitude).Select(a=>a.Position).FirstOrDefault()).ToArray();
                if (feeds.Length==3 && feeds.All(p=>p.sqrMagnitude>0))
                {
                    Vector3 center=(feeds[0]+feeds[1]+feeds[2]).normalized*planet.realRadius;
                    if (center.sqrMagnitude>0) centers=new[]{center};
                }
            }
            var sites = FactorySiteMap.WithPreferredCenters(planet, origin, reach, anchors, continuous ? recipe.Items : null,
                infill, junction, centers);
            // An optional equipment supplier needs a manufactured input from
            // an existing belt or box. Try the depot neighbourhoods, junctions
            // and extended routes before spending time on another project.
            bool nearbyStock = LocalStockSearch && continuous && surveyWalks && recipe.Items.Any(item =>
                !supply.HasOre(item) && !supply.HasOil(item) && !supply.HasWater(item) &&
                anchors.Any(point => point.Item == item));
            if (LocalStudyLot && recipe.Items.Length >= 4)
                sites = sites.Concat(FactorySiteMap.Infill(planet, origin));
            else if (LocalStudyLot && surveyWalks && !continuous && productId==6001 &&
                recipe.Items.All(packedInputs.Contains) && !StationSupply.HasOwnedHub(planet))
                sites=sites.Concat(FactorySiteMap.Infill(planet,origin).TakeWhile(s=>bestLayout==null));
            FactorySiteMap.Candidate ready = null;
            int readyTurn = 0;
            bool oreSurvey = surveyWalks && continuous && requireInputs && !LocalStudyLot && destination == null &&
                recipe.Items.Length == 1 && supply.HasOre(recipe.Items[0]) && !supply.HasBeltSource(recipe.Items[0]);
            int preferredBank=0;
            bool firstSmelter=oreSurvey && (productId==1101 || productId==1104 || productId==BootstrapPolicy.Magnet);
            // Everything from the first smelters is carried on foot. A rich field at the far end of
            // the planet costs a minute for each walk. Take a smaller row beside the first mines.
            // That row may stand a little farther off: refusing it as well costs more than the walk.
            Vector3[] firstMines=null;
            if(early && firstSmelter && !start.Spread && target>45 && AutomationActor.IsCompanion &&
                !usableSources.Any(o=>o.ItemId==productId) && !MallStock.In(factory).Any(b=>b.Item==productId))
            {
                firstMines=factory.factorySystem.minerPool.Take(factory.factorySystem.minerCursor)
                    .Where(m=>m.id>0 && m.entityId>0 && m.entityId<factory.entityCursor && !FactoryStock.Foreign(factory,m.entityId))
                    .Select(m=>factory.entityPool[m.entityId].pos).ToArray();
                if(firstMines.Length==0) firstMines=null;
            }
            int remoteSites=0;
            float firstReach=target>90 ? 130 : 220;
            OreSite oreSite;
            bool localPose = false;
            if (PreparedPowerSite != null || surveyWalks && quotedCenter.sqrMagnitude > 0)
            {
                // A new workshop or changed inlet can invalidate the old bill
                // without blocking its site. Re-price this pose first, including
                // live supply, routes, collision, drone and power checks.
                Vector3 prior = PreparedPowerSite == null ? quotedCenter : PreparedPowerSite.Center;
                readyTurn = PreparedPowerSite == null ? quotedTurn : PreparedPowerSite.Turn;
                ready = new FactorySiteMap.Candidate {Position=prior,Walk=SurfaceGround.ArcLength(planet,origin,prior)};
            }
            else if (!cluster && oreSurvey && oreSites.TryGetValue(factory, out oreSite) && oreSite.Matches(this, origin, anchors))
            {
                readyTurn = oreSite.Turn;
                ready = new FactorySiteMap.Candidate { Position = oreSite.Center, Walk = SurfaceGround.ArcLength(planet,origin,oreSite.Center) };
            }
            if (scoped && history.TechUnlocked(1605) && localInputs.Length>1)
                sites=FactorySiteMap.AlternateInlets(sites,planet,origin,reach,inputPorts,
                    ()=>FactorySiteMap.SwitchInlet(completeInlets,outside) ? closestMiss : null);
            // Wide junctions such as titanium glass can exhaust the short
            // list with powered but obstructed outlet poses. Exhaust a wider
            // set of extended orientations before releasing the three feeds.
            bool wide=supply.GravityRouting && recipe.Items.Length>=3 && !nearbyStock;
            if (wide)
                sites=sites.Concat(inputPorts.GroupBy(p=>p.Item).Select(g=>g.First()).Take(3)
                    .SelectMany(p=>FactorySiteMap.Infill(planet,p.Position)).Select(candidate=>{
                        candidate.Walk=SurfaceWalkMap.ArcLength(planet.realRadius,origin,candidate.Position);
                        return candidate;
                    }));
            var options = wide ? FactorySiteMap.ExtendedFeedRoutes(sites,remoteOptions,false,72) :
                FactorySiteMap.WithFeedRoutes(sites,remoteOptions,nearbyStock);
            // Retrying a single pose must not spend all four orientations
            // of the same tile in the normal search if the retry fails.
            if (ready != null) options = new[]{Tuple.Create(ready,-1)}.Concat(options);
            // A depot, a science feed and a direct stock feed have different constraints.
            // Rate changes alone must not restart an exhausted neighbourhood.
            int retryKey=productId+10000*(recipe.ID*8+(requireProductDepot?1:0)+(MatrixProduction?2:0)+(nearbyStock?4:0));
            // Only an exhaustive, unpaid continuous quote can be shared across
            // jobs. Paid sites, carried lots and specific repairs stay live.
            if (surveyWalks && (continuous || plannedQuantity>0) && requireInputs && ready==null && !LocalStudyLot &&
                (!continuous || packedInputs.Count==0) && !resumingSavedWork)
            {
                conflict=new SiteConflict(factory,recipe,productId,machineId,target,requireProductDepot,
                    destination==null?0:destination.Entity,nearbyStock,supply.JointRouting ? inputPorts : anchors,supply,continuous?0:plannedQuantity,StudyTransfers!=null,
                    packedInputs);
                var previous=conflict.Previous(factory);
                if (previous!=null && !(cluster && continuous && start.Failures.ContainsKey(retryKey)))
                    { report("unchanged"); throw previous; }
                // A continuous line cannot be fed by one carried stack.
                // Either connect a live source or ask the parent for it first.
                int absent=conflict.MissingSource;
                if(absent>0)
                {
                    report("no-source");
                    var failure = new ProductionSiteUnavailable(LayoutPlanner.ItemName(productId)+" 생산에 필요한 "+
                        LayoutPlanner.ItemName(absent)+" 공급선부터 확보합니다.");
                    if (scoped)
                    {
                        // Let study planning price a finite depot route for this exact inlet.
                        failure.FailedRecipe=recipe.ID;
                        failure.UnroutedInputs=new[]{absent};
                        failure.Diagnostic = new SiteFailure(P.Failure.NoConnection, recipe.ID, productId, 0, 0, 0, new[]{absent});
                    }
                    var error = conflict.Remember(factory, failure, false);
                    yield return 0;
                    throw error;
                }
            }
            BootstrapPolicy.Retry priorSurvey=null;
            OpeningGround searched=null;
            int signature=0,beltsHeld=0;
            bool remember=cluster && continuous && conflict!=null && ready==null;
            if (remember)
            {
                signature=GroundNews.Terrain(factory);
                // A reroute excludes an inlet temporarily. It does not alter the ground.
                beltsHeld=(int)Math.Min(SurfaceSupply.LongestFeed,player.package.GetItemCount(Conveyor)+MallStock.CollectableCount(factory,Conveyor));
                if (start.Failures.TryGetValue(retryKey,out priorSurvey))
                {
                    OpeningGround prior;
                    openingGround.TryGetValue(priorSurvey,out prior);
                    // A much smaller line can use an inlet that was too weak for the first one.
                    if (priorSurvey.Signature!=signature || prior!=null && prior.Changed(factory) || target<priorSurvey.Rate*.75)
                        priorSurvey=null;
                    else if (GameMain.gameTick<priorSurvey.Until)
                    {
                        if (prior!=null && !prior.Reported)
                        {
                            prior.Reported=true;
                            Debug.Log("DSP Layout Planner site search: opening held item="+productId+" key="+retryKey+
                                " rates="+priorSurvey.Rate+"/"+target+" until="+priorSurvey.Until+" tick="+GameMain.gameTick);
                        }
                        throw priorSurvey.Reason==null ? new ProductionSiteUnavailable("생산 부지 재조사 대기") : priorSurvey.Reason.Copy();
                    }
                }
                searched=new OpeningGround();
            }
            // Quote the chosen patch including its own wind before a distant
            // powered pose can win. A null site ends one neighbourhood.
            var districts=cluster && ready==null && (productId==1101 || productId==1104 ||
                productId==1102 || productId==1201 || productId==2001 || productId==1202 || productId==1301 || productId==6001)
                ? supply.OpeningCenters(productId,iron,copper).ToArray() : new Tuple<int,Vector3>[0];
            int districtIndex=0;
            if (districts.Length>0)
                options=districts.SelectMany(d=>FactorySiteMap.Infill(planet,d.Item2).Take(72).Where((s,n)=>n%2==0)
                    .Select(s=>Tuple.Create(new FactorySiteMap.Candidate {Position=s.Position,
                        Walk=SurfaceGround.ArcLength(planet,origin,s.Position)},-1))
                    .Concat(new[]{Tuple.Create<FactorySiteMap.Candidate,int>(null,d.Item1)})).Concat(options);
            longInletCells=0;
            var refusals=new HashSet<string>();
            List<SurfaceSupply.OpeningFeed> selectedFeeds=null;
            long retryBegan=0;
            for(int pass=0;pass<2;pass++)
            {
            bool opening=pass==1;
            bool wasJoint=supply.JointRouting,wasExtended=supply.ExtendedRouting;
            int attempts=0;
            if (opening)
            {
                if (bestLayout!=null || outside==0 || !surveyWalks || !continuous || !requireInputs ||
                    !BootstrapPolicy.OpeningLine(productId) || StationSupply.HasOwnedHub(planet) ||
                    resumingSavedWork || !scoped && (planet.galaxy==null || planet.id!=planet.galaxy.birthPlanetId)) break;
                if (!cluster && !start.Late(factory,productId)) break;
                var first=new SurfaceSupply.OpeningFeed {Item=closestMiss.FirstOrDefault()};
                if (cluster ? !BootstrapPolicy.Running(factory,Conveyor) && start.WaitForBelts() :
                    !MallStock.Supplied(factory).Any(b=>b.Item==Conveyor) &&
                    !FactoryStock.In(factory).Any(o=>o.ItemId==Conveyor && o.SelfFed && !o.Finite && o.PerMinute>0) &&
                    !(productId==Conveyor && start.WorkshopTried))
                {
                    if (!cluster) start.NeedBelts=!start.WorkshopTried;
                    LogInlet(first,"belts-first");
                    break;
                }
                report("unresolved");
                retryBegan=GameMain.gameTick;
                budget=new ConstructionBudget(player,new SurfaceSupply(planet,history,FactoryStock.In(factory)));
                costByBill.Clear();
                supply.JointRouting=supply.ExtendedRouting=true;
                supply.DistantAttempts=0;
                options=OpeningSites(supply,origin,reach);
                yield return 0;
            }
            foreach (var option in options)
            {
                if (opening && (attempts>=16 || GameMain.gameTick-retryBegan>=1800 || StationSupply.HasOwnedHub(planet))) break;
                var site = option.Item1;
                if (site==null)
                {
                    var district=districts[districtIndex++];
                    bool connected=!needsConnection() || LocalStudyLot && bestLayout!=null && best.MissingInputs==0 &&
                        (productId==6001 || best.RecurringTransfers==0);
                    if (!connected && scoped)
                    {
                        foreach(var nearby in probes.Take(tightPower.Where(p=>(p.Center-district.Item2).magnitude<38).ToList(),
                            deferredPower.Where(p=>(p.Center-district.Item2).magnitude<38).ToList(),2))
                        {
                            yield return 0;
                            foreach (int oilStep in power.OilFirst(nearby,inventorySources,AllowDistrictRow)) yield return oilStep;
                            TryGridExpansion(nearby,walkMap,power);
                        }
                    }
                    Debug.Log("DSP Layout Planner site search: opening partner item="+productId+" bank="+district.Item1+
                        " center="+district.Item2+" result="+(connected ? "selected" : "no-powered-layout")+
                        " connected="+completeInlets+" depots="+fittedDepots+" tick="+GameMain.gameTick);
                    if (connected) break;
                    continue;
                }
                if(firstMines!=null && site!=ready && !firstMines.Any(p=>SurfaceGround.ArcLength(planet,p,site.Position)<=firstReach))
                {
                    if(remoteSites++==0) Debug.Log("DSP Layout Planner site search: first row stays near item="+productId+
                        " rate="+target.ToString("0.#")+" tick="+GameMain.gameTick);
                    continue;
                }
                bool distantFeed = option.Item2 >= 0;
                if(finitePlan && bestLayout!=null &&
                    best.Settled(completeInlets-connectedBefore,examined-acceptedAt,GameMain.gameTick-acceptedTick,true) &&
                    acceptedGround.Clear(factory,acceptedArea))
                {
                    settled=true;
                    break;
                }
                if (distantFeed && !needsConnection()) continue;
                if (searched!=null) searched.Include(site.Position);
                // A failed link between distant smelters can strand the first
                // Blue line on carried circuit boards. Widen the next search.
                if (distantFeed && supply.NoPath>0 && scoped && continuous && requireInputs &&
                    MatrixProduction && (recipe.ID==50 || recipe.ID==9) &&
                    AutomationActor.IsCompanion && !history.TechUnlocked(1411))
                    supply.JointRouting=supply.ExtendedRouting=true;
                // Do not accept an avoidable shuttle until extended routes
                // and redesigned inlets have had their own placement pass.
                if (site.GlobalSurvey && StudyTransfers != null && !needsConnection() && best.DistantInputs == 0) break;
                // A high-load collider often needs a separate generator bank.
                // Try reachable local sites before surveying the far hemisphere.
                if (site.GlobalSurvey && !checkedLocalPower && (StudyTransfers != null || scoped) &&
                    (bestLayout == null || best.MissingInputs > 0))
                {
                    checkedLocalPower = true;
                    foreach (var candidateSite in scoped ? probes.Take(tightPower, deferredPower, 4) :
                        FactoryPowerSite.Dispersed(deferredPower,8).Concat(FactoryPowerSite.Dispersed(tightPower,4)))
                    {
                        yield return 0;
                        foreach (int oilStep in power.OilFirst(candidateSite,inventorySources,AllowDistrictRow)) yield return oilStep;
                        TryGridExpansion(candidateSite,walkMap,power);
                        deferredPower.Remove(candidateSite);
                        tightPower.Remove(candidateSite);
                    }
                }
                if (site.Fallback && bestLayout != null && bestOpen && best.MissingInputs == 0 && best.RecurringTransfers == 0 && best.DistantInputs == 0) break;
                if(AutomationActor.IsCompanion && EnemyGround.Skip(factory,site.Position,"workshop")) { yield return 0; continue; }
                if (destination != null && (site.Position - factory.entityPool[destination.Entity].pos).magnitude > 2 * reach + 4) continue;
                Status = LayoutPlanner.ItemName(productId) + " 생산 부지 조사 중 · 후보 " + (++examined) + " · 보행 직선거리 " + site.Walk.ToString("0") + "m";
                if (LocalStudyLot && site.Fallback)
                    Status += " · 투입 연결 " + completeInlets + " · 창고 배치 " + fittedDepots + " · 발전 증설 후보 " + deferredPower.Count;
                yield return 0;
                Vector3 center;
                if(PlanCost.Enabled) probeStage="s.dry";
                if (!TryDryGround(site.Position, out center))
                {
                    if (infill!=null) infill.Remember(site,site.Position,1);
                    continue;
                }
                if (Phase!=null && Phase.OpeningQuote!=null && Phase.OpeningQuote.ExcludedOpeningSite(this,center)) continue;
                int distant = 0, connectingBelts = 0;
                foreach (var group in neighbors)
                {
                    float meters = group.Min(a => SurfaceGround.ArcLength(planet, center, a.Position));
                    // Both ingredients can meet at the next assembler. Each inlet is limited
                    // by the routing grid and drone reach. Obstacles are checked at placement.
                    if (meters > 2 * Math.Min(reach, 64 * tileMeters)) distant++;
                    connectingBelts += Mathf.CeilToInt(meters / tileMeters);
                }
                dryCenters++;
                int onlyTurn = distantFeed ? option.Item2 : site == ready ? readyTurn : -1;
                // Buy the terminal stack and slow plane filters together.
                // Inlet reservations and receipts still use the funded flow.
                double design=GravityRouting && continuous && scoped && MatrixProduction ?
                    ProductionChain.GravityDesign(recipe.ID,rate) : rate;
                if (GravityRouting && continuous && scoped && MatrixProduction &&
                    RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0 &&
                    DysonResearch.StressShift(GameMain.gameTick,history.currentTech))
                    design=ProductionChain.StackDesign(recipe.ID,design);
                if(PlanCost.Enabled) probeStage="s.trials";
                foreach (var trial in planner.SiteTrials(recipe, productId, design, planet, center, onlyTurn,
                    distantFeed && surveyWalks && requireInputs && !opening))
                {
                    if (distantFeed && (!needsConnection() || opening && attempts>=16)) break;
                    yield return 0;
                    if(PlanCost.Enabled) probeStage="s.translate";
                    string candidateSummary = trial.Summary;
                    int turn = trial.Turn;
                    BlueprintData candidate = trial.Blueprint;
                    if(infill!=null && !site.Fallback && (factory.entityCount>=600 || recipe.Items.Length>=3))
                        infill.Footprint(candidate.dragBoxSize_x,candidate.dragBoxSize_y);
                    // Retain blocked multi-machine sites as well as failed
                    // supply routes. A narrower block may fit between buildings.
                    if (!distantFeed && surveyWalks && requireInputs && planner.CanDivide && needsConnection())
                        remoteOptions.Add(Tuple.Create(site, turn, 100));
                    layoutsFound++;
                    BuildPreview[] layout = NativeConstruction.Translate(candidate, planet, center, turn * 90);
                    if (recipe.Items.Length >= 3 && surveyedMachines < 2)
                        surveyedMachines = Math.Max(surveyedMachines, layout.Count(p => p.recipeId == recipe.ID));
                    if (trial.Sections)
                    {
                        var repaired = new SurfaceSupply.RoutedFeed();
                        foreach (var step in supply.RerouteSectionBelts(layout, part =>
                            part.condition == EBuildCondition.Ok && part.coverObjId == 0 && PartFitsMap(part), repaired))
                            yield return step;
                        if (repaired.Parts == null) continue;
                        if (repaired.Parts != layout) candidateSummary += repaired.Height > 0 ?
                            " · 구역 사이 고가 벨트 " + repaired.Height + "층" : " · 구역 사이 벨트 우회";
                        layout = repaired.Parts;
                    }
                    BuildPreview invalid = layout.FirstOrDefault(part => part.condition != EBuildCondition.Ok || part.coverObjId != 0);
                    if (invalid != null)
                    {
                        lastCondition = invalid.coverObjId != 0 ? "occupied" : invalid.condition.ToString();
                        if (infill!=null) infill.Remember(site,invalid.lpos,2);
                        continue;
                    }
                    if (AutomationActor.IsCompanion && planner.FiniteInputs &&
                        layout.Any(p=>!SorterPlacement.CanPickAtEnd(p)))
                    {
                        if (productId==6001) lastCondition="end-pickup";
                        continue;
                    }
                    clearGeometry++;
                    // Skip an expensive approach search only when even a free,
                    // fully fed layout with no travel could not beat the incumbent.
                    if (surveyWalks && bestLayout != null && bestOpen && new LayoutPlacementScore(0, 0, layout.Length, 0, 0,
                        distant, connectingBelts, ConstructionBudget.PlacementMinutes(layout.Length)).CompareTo(best) >= 0)
                        continue;
                    float latStep = BlueprintUtils.GetLatitudeRadPerGrid(planet.aux.activeGrid.segment);
                    float margin = 4f + Mathf.Max(candidate.areas[0].width, candidate.areas[0].height) * latStep * planet.realRadius * 0.5f;

                    Vector3 approach;
                    float walk, squaredReach = reach * reach;
                    // Grow the circle as routes and poles become known. Check
                    // the enlarged area against the original revision too.
                    var area=new GroundNews.Bounds();
                    area.Include(factory,layout);
                    if(destination!=null) area.Include(factory.entityPool[destination.Entity].pos);
                    if (surveyWalks && !surveyGround.Clear(factory,area))
                    {
                        surveyGround = new SurfaceGround.SiteState(factory);
                        walkMap = SurfaceGround.Map(planet, origin);
                        walkMap.BeginWorkSurvey();
                        power.BeginPlacementSurvey();
                    }
                    CoastalSite candidateCoast=null;
                    var obstacle = trial.Sections ? null : layout.FirstOrDefault(part => !PartFitsMap(part));
                    if (obstacle!=null)
                    {
                        if(shore && !distantFeed && coastChecks<10 && (bestLayout==null || best.MissingInputs>0))
                        {
                            var wet=new List<Vector3>();
                            if(layout.All(p=>PartFitsMap(p,wet)) && wet.Count>0)
                            {
                                coastChecks++;
                                candidateCoast=CoastalSite.Survey(factory,history,wet.ToArray(),player.sandCount,reach);
                                if(candidateCoast!=null && !candidateCoast.Supports(planet,layout)) candidateCoast=null;
                            }
                        }
                        if(candidateCoast==null)
                        {
                            if (infill!=null) infill.Remember(site,obstacle.lpos,2);
                            continue;
                        }
                    }
                    var beforeRoutes=new SurfaceGround.SiteState(factory);
                    var access = new SurfaceWalkMap.Approach();
                    var local = !distantFeed && localInputs.Length>0 ?
                        new FactorySiteMap.FeedAccess(localInputs,inputPorts,reach) : null;
                    if(PlanCost.Enabled) probeStage="s.approach";
                    foreach (var step in walkMap.AssessApproach(center, margin, point =>
                        (trial.Sections ? (center - point).sqrMagnitude <= squaredReach :
                        layout.All(part => (part.lpos - point).sqrMagnitude <= squaredReach &&
                            (part.lpos2 - point).sqrMagnitude <= squaredReach)) &&
                        (candidateCoast==null || candidateCoast.Within(point,reach)) && (local==null || local.Allows(point)), access, surveyWalks))
                        yield return 0;
                    if (surveyWalks && !surveyGround.Clear(factory,area)) continue;
                    if (access.Stand.sqrMagnitude <= 0)
                    {
                            accessFailures++;
                        var missingLocal=local==null ? null : local.NearestMiss;
                        if(missingLocal!=null)
                        {
                            outside++;
                            trackMiss(missingLocal);
                            if(needsConnection()) remoteOptions.Add(Tuple.Create(site,turn,missingLocal.Length));
                        }
                        if (infill!=null) infill.Remember(site,site.Position,missingLocal==null?3:4);
                        continue;
                    }
                    approach = access.Stand;
                    walk = access.Length;

                    dryLayouts++;
                    double walkMinutes = walk / (60 * Math.Max(0.1f, player.mecha.walkSpeed));
                    var bareLayout = new LayoutPlacementScore(0, 0, layout.Length, 0, walk, distant, connectingBelts,
                        walkMinutes + ConstructionBudget.PlacementMinutes(layout.Length));
                    if (bestOpen && bareLayout.CompareTo(best) >= 0) continue;
                var inletPlan=new SurfaceSupply.InletPlan {RequireAll=requireInputs};
                if (opening)
                {
                    attempts++;
                    inletPlan.OpeningFeeds=new List<SurfaceSupply.OpeningFeed>();
                }
                    area.Include(approach);
                if (supply.GravityRouting && !planner.MixedInputs &&
                    (recipe.ID==30 || recipe.ID==38 || recipe.ID==52 || recipe.ID==99 || recipe.ID==102 || recipe.ID==104))
                    supply.GuardInlets(layout,productId,recipe.Items);
                if(PlanCost.Enabled) probeStage="s.inlets";
                if(planner.MixedInputs)
                {
                    if(!supply.MixedInlet(layout,recipe,rate,plannedQuantity,approach,reach,inletPlan)) continue;
                    candidateSummary+="\n주문 생산 · 스시벨트 "+recipe.Items.Length+"종 정량 투입";
                }
                else foreach (var step in supply.PlanInlets(layout, recipe, productId, rate, plannedQuantity, approach, reach,
                        packedInputs, inletPlan, continuous, distantFeed,
                        best.MissingInputs == 0 ? best.RecurringTransfers : int.MaxValue, LocalStudyLot, surveyWalks))
                    {
                        yield return step;
                        if (!beforeRoutes.Clear(factory,area)) break;
                    }
                if(PlanCost.Enabled) probeStage="s.buffers";
                supply.EndInletSurvey();
                    area.Include(factory,inletPlan.Parts);
                    if(!beforeRoutes.Clear(factory,area)) continue;
                            if (inletPlan.Parts == null)
                            {
                                if (inletPlan.Missing != null && inletPlan.Missing.Any())
                                {
                                    routingFailures++;
                                    if (scoped) unavailableInlets.UnionWith(inletPlan.Missing);
                                }
                                continue;
                            }
                    if (opening)
                    {
                        var over=inletPlan.OpeningFeeds.FirstOrDefault(f=>f.Cells>SurfaceSupply.LongestFeed);
                        if (over!=null)
                        {
                            if (refusals.Add("limit"+over.Item)) LogInlet(over,"limit");
                            continue;
                        }
                    }
                    int fed=inletPlan.Fed, inputs=inletPlan.Total;
                    var stock=inletPlan.Stock;
                    var missingItems=inletPlan.Missing;
                    var feedParts=inletPlan.Parts;
                    int missing = inputs - fed, recurring = inletPlan.AvoidableTransfers;
                    if (!distantFeed && surveyWalks && requireInputs && (recurring > 0 ||
                        missing > 0 && (planner.CanRearrange || missingItems.All(supply.HasBeltSource))))
                        remoteOptions.Add(Tuple.Create(site, turn, missing));
                    if (supply.JointRouting && !distantFeed && fed>0 && missing>0)
                        remoteOptions.Add(Tuple.Create(site,turn,missing-10));
                    if (site.LearnedJunction && !best.ImprovesSupply(missing, recurring)) continue;
                    if (infill!=null) infill.Remember(site,site.Position,missing==0 ? 5 : 4);
                    if (!distantFeed && !surveyWalks && continuous && missing > 0 && missingItems.All(id => supply.OutletCapacity(id) > 0))
                        remoteOptions.Add(Tuple.Create(site, turn, missing));
                    // A mandatory inlet cannot be recovered by a better power plan.
                    // Preserve the missing bill for alternative-port selection below.
                    if(surveyWalks && requireInputs && missing>0)
                    {
                                routingFailures++;
                        skippedGrid++;
                        trackMiss(missingItems.Distinct().ToArray());
                        continue;
                    }
                    if (opening)
                    {
                        bool rejected=false;
                        var committed=new Dictionary<int,int>();
                        foreach(var feed in inletPlan.OpeningFeeds)
                        {
                            yield return 0;
                            var terminal=supply.Junction(feed,feedParts.Concat(layout).ToArray());
                            string reason=terminal==null ? "no-depot" : feed.Cells>SurfaceSupply.LongestFeed ? "limit" : PriceInlet(feed,budget,committed);
                            if (terminal!=null && terminal.Length>0) feedParts=feedParts.Concat(terminal).ToArray();
                            if (reason==null) continue;
                            if (refusals.Add(reason+feed.Item)) LogInlet(feed,reason);
                            rejected=true;
                            break;
                        }
                        if (rejected) continue;
                    }
                    if (cluster && (productId==1101 || productId==1104 || productId==1102))
                    {
                        var drill=feedParts.FirstOrDefault(p=>p.desc.veinMiner && p.paramCount>0);
                        if (drill!=null && districtIndex<districts.Length &&
                            factory.veinPool[drill.parameters[0]].groupIndex!=districts[districtIndex].Item1) continue;
                    }
                    int suppliedParts = layout.Length + feedParts.Length;
                    double deliveryMinutes = stock.Sum(feeder => feeder.DeliveryMinutes);
                    var lowerBound = new LayoutPlacementScore(missing, recurring, suppliedParts, 0, walk, distant, connectingBelts,
                        walkMinutes + deliveryMinutes + ConstructionBudget.PlacementMinutes(suppliedParts));
                    if (bestOpen && lowerBound.CompareTo(best) >= 0)
                        continue;
                    BuildPreview[] production = feedParts.Concat(layout).ToArray();
                    int bufferCapacity;
                    long bufferLot=plannedQuantity;
                    if (scoped && continuous && recipe.ID==16)
                        bufferLot=Math.Max(bufferLot,(long)Math.Ceiling(120*rate));
                    BuildPreview[] buffers = supply.PlanBuffers(production, recipe, productId, bufferLot, tank, approach, reach,
                        out bufferCapacity);
                    if (buffers == null)
                                { storageFailures++; continue; }
                    bufferedLayouts++;
                    if (missing == 0) completeInlets++;
                    else unavailableInlets.UnionWith(missingItems);
                    production = production.Concat(buffers).ToArray();
                    BuildPreview plannedDepot = null;
                    if (requireProductDepot && (missing == 0 || !requireInputs))
                    {
                        attemptedDepots++;
                        var depot = MallStock.PlanProductDepot(planet, production, productId, rate, depotItem, depotArms);
                                if (depot == null) { storageFailures++; continue; }
                        fittedDepots++;
                        plannedDepot = depot.Single(p => p.desc.isStorage);
                        production = production.Concat(depot).ToArray();
                    }
                    if (destination != null)
                    {
                        double connected;
                        var inlet = supply.ConnectPlannedOutput(destination, production, rate, approach, reach, out connected,
                            expansionBudget==null ? null : expansionBudget.ReservedLayout);
                                if (inlet == null) { storageFailures++; continue; }
                    inletsWithinReach++;
                        if (connected + 0.0001 < rate)
                        {
                                    storageFailures++;
                            if (missing == 0 && recurring == 0) smallerInlet = Math.Max(smallerInlet, connected);
                            continue;
                        }
                        production = production.Concat(inlet).ToArray();
                    inletsRated++;
                    }
                    long demand;
                    int powerCost;
                    double powerWalk, powerDrones;
                    double service = 1;
                    BuildPreview[] exitWay = null;
                            if (scoped)
                            {
                                if (!Scoped) throw new ProductionSiteUnavailable("공장 부지 조사 조건이 변경되었습니다.");
                                if (!SurfaceSupply.PreservesExits(factory,production) ||
                    !LandingGround.Fits(factory, production) || LandingGround.Refused(factory,production)) continue;
                                if (!acceptClosed && closedEnds<12 && AutomationActor.IsCompanion && destination==null && plannedDepot==null &&
                                    !supply.ProductLeads(layout,production))
                                {
                                    if (closedEnds++==0) Debug.Log("DSP Layout Planner site search: product end closed tick="+GameMain.gameTick+
                                        " item="+productId+" recipe="+recipe.ID);
                                    continue;
                                }
                                if (plannedDepot!=null && AutomationActor.IsCompanion)
                                {
                                    exitWay=supply.ChestExit(plannedDepot,production);
                                    if (exitWay==null && !acceptClosed && closedEnds<12)
                                    {
                                        if (closedEnds++==0) Debug.Log("DSP Layout Planner site search: product chest closed tick="+GameMain.gameTick+
                                            " item="+productId+" recipe="+recipe.ID);
                                        continue;
                                    }
                                }
                                if (!WorksitesReachable(walkMap, production, approach, reach)) { accessFailures++; continue; }
                            }
                    area.Include(factory,production);
                    if(surveyWalks)
                    {
                        yield return 0;
                        if(!beforeRoutes.Clear(factory,area)) continue;
                    }
                    if(PlanCost.Enabled) probeStage="s.power";
                    bool guardWay = exitWay!=null && exitWay.Length>0 && (plainPlans<4 || !acceptClosed && closedEnds<12);
                    power.ExitWay=guardWay ? exitWay : null;
                    BuildPreview[] powerParts = power.PlanFactory(production, center, approach, reach, out demand, out powerCost, out powerWalk, out powerDrones);
                    power.ExitWay=null;
                    if (powerParts==null && guardWay)
                    {
                        // No room for the poles beside the way out. The chest may have another one. If not, look elsewhere
                        // first, then take the ground as it is.
                        powerParts = power.PlanFactory(production, center, approach, reach, out demand, out powerCost, out powerWalk, out powerDrones);
                        exitWay = null;
                        if (powerParts!=null && !acceptClosed && closedEnds<12 &&
                            supply.ChestExit(plannedDepot,production.Concat(powerParts).ToArray())==null)
                        {
                            if (closedEnds++==0) Debug.Log("DSP Layout Planner site search: product chest closed tick="+GameMain.gameTick+
                                " item="+productId+" recipe="+recipe.ID+" by=power");
                            continue;
                        }
                    }
                    area.Include(factory,powerParts);
                    if(surveyWalks)
                    {
                        yield return 0;
                        if(!beforeRoutes.Clear(factory,area)) continue;
                    }
                            if(PlanCost.Enabled) probeStage="s.margin";
                            var marginSite=new FactoryPowerSite { Production=production };
                            if (scoped && missing==0 && IndustrialGrid)
                                marginSite.Margins=new List<PowerSimulation.Margin>();
                            bool marginDebt = scoped && powerParts != null && !power.MeetsMargin(marginSite,powerParts);
                            if (marginSite.Margins!=null && (recipe.ID==104 || recipe.ID==40))
                            {
                                if (powerParts==null) power.MeetsMargin(marginSite,new BuildPreview[0]);
                                UnityEngine.Debug.Log("DSP Layout Planner site search: component tick="+GameMain.gameTick+
                                    " recipe="+recipe.ID+" candidate="+completeInlets+" base="+power.CoveredGrid(production)+
                                    " model="+(powerParts==null ? "uncovered" : marginDebt ? "debt" : "served")+
                                    " nets="+string.Join(";",marginSite.Margins));
                            }
                            if (marginDebt || powerParts!=null && !WindRetirement.Fits(factory,powerParts,this))
                            {
                                powerParts = null;
                                if (exitWay!=null && exitWay.Length>0 && plainPlans<4)
                                {
                                    // Beside the way out only a weak grid or new turbines were in reach. A pole on that way
                                    // may reach a better one, and the chest may have another way out.
                                    plainPlans++;
                                    var plain = power.PlanFactory(production, center, approach, reach, out demand, out powerCost, out powerWalk, out powerDrones);
                                    if (plain!=null && (!scoped || power.MeetsMargin(new FactoryPowerSite { Production=production },plain)) &&
                                        WindRetirement.Fits(factory,plain,this))
                                    {
                                        bool shut = supply.ChestExit(plannedDepot,production.Concat(plain).ToArray())==null;
                                        Debug.Log("DSP Layout Planner site search: product chest grid tick="+GameMain.gameTick+
                                            " item="+productId+" recipe="+recipe.ID+" shut="+shut+" round="+(acceptClosed ? 2 : 1));
                                        if (shut && !acceptClosed && closedEnds<12) { closedEnds++; continue; }
                                        powerParts = plain;
                                        marginDebt = false;
                                        area.Include(factory,powerParts);
                                    }
                                }
                            }
                    if(surveyWalks)
                    {
                        yield return 0;
                        if(!beforeRoutes.Clear(factory,area)) continue;
                    }
                            if(PlanCost.Enabled) probeStage="s.price";
                            if (powerParts == null && LocalStudyLot && !IndustrialGrid && (!scoped || !continuous && plannedQuantity > 0 && !marginDebt) &&
                                missing == 0 && planner.SimulatedRate > rate)
                    {
                        double partLoad = StudyLotService(recipe, productId, rate, planner.SimulatedRate,
                            production.Where(p => p.desc.isInserter && !layout.Contains(p)));
                        if (partLoad < 1)
                        {
                            // A small first delivery may not need a full-speed collider. Its
                            // independent grid cannot divert power from the ILS or a working lab.
                            long draw; int cost;
                            var island = power.Plan(production, center, approach, reach, out draw, out cost, partLoad, true);
                            area.Include(factory,island);
                            if(surveyWalks)
                            {
                                yield return 0;
                                if(!beforeRoutes.Clear(factory,area)) continue;
                            }
                            if (island != null)
                            {
                                powerParts = island; demand = draw; powerCost = cost; service = partLoad;
                                powerDrones = ConstructionWorksite.PowerDispatchMinutes(player, approach, island);
                            }
                        }
                    }
                    if (powerParts == null)
                    {
                                bool large;
                                bool possible = power.CanStageWind(demand,out large);
                                int grid = 0;
                                if (scoped && missing == 0)
                                {
                                    grid = power.CoveredGrid(production);
                                    if (marginDebt && marginSite.Margins!=null)
                                    {
                                        var bill=marginSite.Margins.Where(m=>m.Fundable).OrderByDescending(m=>m.Draw).FirstOrDefault();
                                        if (bill!=null && bill.Grids.Length==1)
                                        {
                                            grid=bill.Grids[0];
                                            if (debtor==null || bill.LiveGap<debtor.LiveGap) debtor=bill;
                                        }
                                    }
                                    grids.Add(grid);
                                    foreach (var plug in production.Where(p => p.desc.isPowerConsumer))
                                        coverage.Add(LabStack.PowerPosition(factory, plug));
                                    if (!marginDebt) eligiblePowerFailures++;
                                    else { eligiblePowered++; lastCondition = "margin-deficit"; }
                                }
                                if (scoped ? P.StageWind(AllowPowerExpansion,missing,possible,large,surveyWalks,continuous,plannedQuantity) :
                                    AllowPowerExpansion && missing==0 && possible && (large || surveyWalks && !continuous && plannedQuantity>0))
                                    (large ? deferredPower : tightPower).Add(new FactoryPowerSite { Production=production, Product=productId,
                                        Center=center, Stand=approach, Reach=reach, Walk=walk, Turn=turn, Transfers=recurring, Grid=grid,
                                        Margins=marginSite.Margins, RecurringLoad=continuous,
                                        DistrictStock=IndustrialGrid && AllowDistrictRow ? inventorySources : null });

                        continue;
                    }
                    if(missing==0) poweredSites++;
                            if (scoped && missing == 0) eligiblePowered++;
                    var proposal = powerParts.Concat(production).ToArray();
                    var parts = proposal.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count());
                    if(candidateCoast!=null) parts[FoundationWork.Item]=candidateCoast.Tiles;
                    if(expansionBudget!=null && !expansionBudget.FitsProposal(proposal,parts)) continue;
                    string key = string.Join(",", parts.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));
                    double commissioning;
                    if (!costByBill.TryGetValue(key, out commissioning)) costByBill[key] = commissioning = budget.Minutes(parts);
                    commissioning += walkMinutes + powerWalk + powerDrones + deliveryMinutes;
                    var reserve=MiningDistrict.In(factory);
                    if(reserve!=null) commissioning+=ConstructionBudget.PlacementMinutes(4*reserve.Footprint(proposal));
                    if (firstSmelter && ready==null)
                    {
                        var mine=feedParts.FirstOrDefault(p=>p.desc.veinMiner && p.paramCount>0);
                        if (mine!=null)
                        {
                            int bank=factory.veinPool[mine.parameters[0]].groupIndex;
                            if (bestLayout==null)
                            {
                                preferredBank=supply.OpeningPatch(recipe.Items[0],origin,reach,bank);
                                firstSmelter=preferredBank>0;
                            }
                            if (preferredBank>0 && bank!=preferredBank) commissioning+=.5;
                        }
                    }
                    var score = new LayoutPlacementScore(missing, recurring, proposal.Length, powerCost, walk, distant, connectingBelts, commissioning);
                    int room=!magazine || plannedDepot==null ? rows : LaunchFeed.Rows(planet,plannedDepot,proposal,productId,rows);
                    if (room<rows) walled++;
                    if (room==bestRows || !magazine ? score.CompareTo(best) >= 0 : room<bestRows)
                        continue;
                    if (onward && !supply.CanExtend(proposal,productId))
                    {
                        if (!supply.GravityRouting || recipe.Results.Length!=1 ||
                            !SurfaceSupply.ReverseProductLane(proposal,productId) ||
                            !supply.CanExtend(proposal,productId)) { blockedOutput++; continue; }
                        candidateSummary+="\n반대편 출력 벨트 연결";
                    }
                    if (!supply.LeavesApproaches(proposal)) { blockedApproach++; continue; }
                    if (GravityRouting && Scoped && RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0 &&
                    proposal.Any(p=>!SorterRepair.StorageTap(p))) { blockedClearance++; continue; }
                if(EnemyGround.Active && AutomationActor.IsCompanion && CompanionConstruction.Unsafe(factory,proposal)) continue;
                if (!LandingGround.Fits(factory, proposal) || LandingGround.Refused(factory,proposal)) { blockedClearance++; continue; }
                    if ((distantFeed || powerWalk > 0 || plannedDepot != null && !ConstructionWorksite.CanBuild(approach, production, reach)) &&
                                !WorksitesReachable(walkMap, proposal, approach, reach))
                            {
                                blockedReach++;
                        if (scoped && missing == 0) eligiblePowered--;
                                accessFailures++;
                                continue;
                            }
                    if (opening)
                    {
                        if (StationSupply.HasOwnedHub(planet)) break;
                        if (!cluster && inletPlan.OpeningFeeds.Any(f=>!f.Parts[0].desc.isInserter && !supply.CanExtend(proposal,f.Item))) continue;
                        if (inletPlan.OpeningFeeds.Count>0) selectedFeeds=inletPlan.OpeningFeeds;
                        else LogInlet(new SurfaceSupply.OpeningFeed {Item=closestMiss.FirstOrDefault()},"local");
                    }
                    best = score;
                    bestRows = room;
                    bestOpen = room>=rows;
                    finitePlan=surveyWalks && LayoutPlacementScore.CanSettle(continuous,plannedQuantity,requireInputs,
                        stock.Any(s=>s.Refill && !s.DeliveryLimit.HasValue));
                    acceptedAt=examined;
                    connectedBefore=completeInlets-1;
                    acceptedTick=GameMain.gameTick;
                    acceptedGround=beforeRoutes;
                    acceptedArea=area;
                    chosenTravel = walkMinutes + powerWalk + powerDrones + deliveryMinutes;
                            pickupSeconds=60*deliveryMinutes;
                    if (surveyWalks) { quotedCenter = center; quotedTurn = turn; }
                    localPose = candidateCoast==null && !distantFeed && !trial.Sections && distant == 0;
                    chosenCoast=candidateCoast;
                    minimumPower = service;
                    bestMissing = missingItems.Distinct().ToArray();
                    bestLayout = proposal;
                    bestDepot = plannedDepot;
                    suppliedLanes = fed;
                    inputLanes = inputs;
                    stockFeeders = stock;
                    standingPoint = approach;
                    description = candidateSummary + string.Format("\n회전 {0}° · 보행 {1:0.#}m · 상시 전력 {2:0.##} kW · {3}", turn * 90, walk, demand * 0.06,
                        power.GenerationSummary(powerParts));
                    if (powerWalk > 0) description += string.Format(" · 연료원 왕복 약 {0:0}초", 60 * powerWalk);
                    if (service < 1) description += string.Format(" · 첫 연구분 독립 전력망 {0:P0} 가동", service);
                    description += string.Format("\n투입 연결 {0}/{1}줄", fed, inputs);
                    if (inletPlan.Extended) description += "\n장거리 원료 벨트 · 구간별 이동 건설";
                    if (inletPlan.BeltHeight > 0) description += " · 고가 벨트 " + inletPlan.BeltHeight + "층";
                    if (site.LearnedJunction) description += "\n청사진에서 확인한 원료별 벨트 길이 비율로 투입 위치 조정";
                    if (neighbors.Count > 0) description += string.Format("\n다음 공정의 다른 원료까지 직선거리 합계 약 {0:0}칸", connectingBelts);
                    int outputUnits = recipe.ResultCounts[Array.IndexOf(recipe.Results, productId)];
                    foreach (var group in feedParts.Where(IsBoxLink).GroupBy(p => p.filterId))
                    {
                        int input = Array.IndexOf(recipe.Items, group.Key);
                        if (input < 0) continue;
                        var ids = new HashSet<int>(group.Select(p => p.inputObjId));
                        var boxes = MallStock.In(factory).Where(b => b.Item == group.Key && ids.Contains(b.Entity) && b.Find(factory) != null).ToArray();
                        if (boxes.Length == 0) continue;
                        long held = boxes.Sum(b => (long)b.Find(factory).GetItemCount(group.Key));
                        double inlet = boxes.Sum(b => FactoryStock.BoxRate(factory, b.Entity));
                        description += string.Format("\n{0} 보관함 {1:N0}개 · 입고 상한 {2:0.#}/분 · 공장 수요 {3:0.#}/분",
                            LayoutPlanner.ItemName(group.Key), held, inlet, rate * recipe.ItemCounts[input] / outputUnits);
                    }
                    if (bufferCapacity > 0)
                        description += string.Format(" · 부산물 저장 {0:N0}개", bufferCapacity);
                    if (stock.Count > 0)
                        description += string.Format(" · 운반 자재 {0:N0}개", stock.Sum(feeder => (long)feeder.Count));
                }
                if ((site==ready || supply.JointRouting) && !needsConnection()) break;
            }
            if (opening && bestLayout==null)
            {
                LogInlet(new SurfaceSupply.OpeningFeed {Item=closestMiss.FirstOrDefault()},"no-site");
                supply.JointRouting=wasJoint;
                supply.ExtendedRouting=wasExtended;
            }
            }
            if (bestLayout != null && (!requireInputs || best.MissingInputs == 0))
            {
                if (surveyWalks && chosenCoast==null && selectedFeeds==null)
                {
                    var revised = new SurfaceSupply.RoutedFeed();
                    foreach (var step in supply.ShortenConnections(bestLayout, parts =>
                    (!onward || supply.CanExtend(parts,productId)) && supply.LeavesApproaches(parts) &&
                    (!EnemyGround.Active || !AutomationActor.IsCompanion || !CompanionConstruction.Unsafe(factory,parts)) &&
                    LandingGround.Fits(factory,parts) && WorksitesReachable(walkMap,parts,standingPoint,reach) &&
                    (expansionBudget==null || expansionBudget.FitsProposal(parts,
                        parts.GroupBy(p=>p.item.ID).ToDictionary(group=>group.Key,group=>group.Count()))), revised))
                        yield return step;
                    if (revised.Parts != bestLayout)
                    {
                        description += "\n" + (revised.Height > 0 ? "고가 벨트 " + revised.Height + "층" : "연결 경로 단축") +
                            " · 벨트 " + (bestLayout.Length - revised.Parts.Length) + "개 절약";
                        bestLayout = revised.Parts;
                    }
                }
                // Walking, route shortening and staged power can span many simulation ticks.
                // Reprice the final footprint against current topology before reserving it.
                if (scoped && minimumPower>=1 && !StockedStudyPower)
                {
                    if (!Scoped) throw new ProductionSiteUnavailable("공장 부지 조사 조건이 변경되었습니다.");
                    var current=FuelConstruction ? SurfacePower.Starter(planet,history) : new SurfacePower(planet,history);
                current.Phase=Phase;
                    var finalSite=new FactoryPowerSite { Production=bestLayout,Center=quotedCenter,Turn=quotedTurn,Product=productId };
                    if (surveyWalks && AllowDistrictRow && bestLayout.Any(p=>p.item.ID==2203))
                        finalSite.Margins=new List<PowerSimulation.Margin>();
                    if (!current.MeetsMargin(finalSite,new BuildPreview[0]))
                        throw new ProductionSiteUnavailable("margin-deficit")
                        { Diagnostic=new SiteFailure(P.Failure.NoPower,recipe.ID,productId,completeInlets,
                            eligiblePowered,current.CoveredGrid(bestLayout),null) };
                    if (finalSite.Margins!=null)
                        foreach (int oilStep in current.OilFirst(finalSite,inventorySources,true)) yield return oilStep;
                }
                var finalBill = bestLayout.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count());
                coast=chosenCoast;
                if(coast!=null)
                {
                    finalBill[FoundationWork.Item]=coast.Tiles;
                    description+="\n해안 부지 확보 · 토대 "+coast.Tiles+"개 · 예상 모래 증감 "+(-coast.Strokes.Sum(q=>q.Net));
                }
                double setup = bestLayout.Length == best.Objects ? best.SetupMinutes : budget.Minutes(finalBill) + chosenTravel;
                if (scoped && OptionalStock)
                {
                    long ticks;
                    if (!Scoped || !budget.TryActorQuote(finalBill,ScheduleWithinReach(bestLayout,standingPoint,reach),
                        standingPoint,pickupSeconds,out ticks) || !Phase.FitsDeadline(ticks))
                        throw new ProductionSiteUnavailable("필수 연구·건설 일정에 필요한 시간을 확보합니다.");
                    setup=ticks/3600.0;
                }
                summary = description + string.Format("\n예상 건설 준비·이동 {0:0.#}분 · 설치 ", setup) +
                    string.Join(", ", finalBill.OrderBy(p => p.Key).Select(p => LayoutPlanner.ItemName(p.Key) + " ×" + p.Value));
                if (requireProductDepot)
                {
                    stockBox = bestDepot;
                    firstStockDeadline = 0;
                    summary += "\n완성품 보관함·입고 분류기 동시 건설";
                }
                PrepareConstruction(bestLayout);
                if (preferredBank>0 || cluster && plannedMines.Any(p=>p.desc.veinMiner && p.paramCount>0))
                    Debug.Log("DSP Layout Planner site search: opening smelter item="+productId+" preferred="+
                        (cluster ? (productId==1104 ? start.Copper : start.Iron) : preferredBank)+
                        " selected="+string.Join("/",plannedMines.Where(p=>p.desc.veinMiner && p.paramCount>0)
                            .Select(p=>factory.veinPool[p.parameters[0]].groupIndex)));
                if (selectedFeeds!=null)
                {
                    longInletStart=GameMain.gameTick;
                    longInletCells=selectedFeeds.Sum(f=>f.Cells);
                    foreach (var feed in selectedFeeds) LogInlet(feed,"selected");
                    if (AutomationActor.IsCompanion && longInletCells>0) CompanionNews.Tell("belt.long.start",productId,longInletCells);
                }
                if (surveyWalks)
                {
                    quotedGround = new SurfaceGround.SiteState(factory);
                    quotedRecipes = history.recipeUnlocked.Count;
                    if (oreSurvey && ready == null && localPose && !needsConnection() && acceptedGround.Clear(factory,acceptedArea))
                    {
                        oreSites.Remove(factory);
                        oreSites.Add(factory, new OreSite(this, origin, anchors));
                    }
                }
                LeaveOverlap(escape);
                if (destination != null && reserveRate > 0)
                {
                    int count, capacity;
                    double existing = Math.Min(reserveRate, FactoryStock.BoxRate(factory, destination.Entity));
                    if (existing > 0 && destination.StockpileRoom(factory, LDB.items.Select(productId).StackSize, out count, out capacity) &&
                        SetupMinutes() >= (capacity - count) / existing)
                    {
                        Status = LayoutPlanner.ItemName(productId) + " 기존 라인이 증설 준비 중에 보관함을 채울 것으로 예상됩니다.";
                        Complete = true;
                    }
                }
                start.Missing.Remove(productId);
                if (cluster)
                {
                    start.Failures.Remove(retryKey);
                    if (productId==6001 || productId==1101 || productId==1104 || productId==1102)
                        Debug.Log("DSP Layout Planner site search: opening placed item="+productId+" center="+quotedCenter+
                            " ironM="+(iron.sqrMagnitude>0 ? (quotedCenter-iron).magnitude : -1).ToString("0")+
                            " copperM="+(copper.sqrMagnitude>0 ? (quotedCenter-copper).magnitude : -1).ToString("0")+
                            " localLot="+LocalStudyLot+" tick="+GameMain.gameTick);
                }
                report("selected");
                yield break;
            }
            if(expansionBudget!=null) UnityEngine.Debug.Log("DSP Layout Planner site search: investment item="+
                productId+expansionBudget.Rejections+" reached="+inletsWithinReach+
                " rated="+inletsRated+" highest="+smallerInlet);
            if (closedEnds>0 && !acceptClosed)
            {
                acceptClosed=true;
                Debug.Log("DSP Layout Planner site search: product end accepted tick="+GameMain.gameTick+
                    " item="+productId+" recipe="+recipe.ID+" sites="+closedEnds);
                foreach (int step in SelectSite(planner)) yield return step;
                yield break;
            }
            report(retryBegan>0 ? "opening-unresolved" : "unresolved");
            foreach(var candidateSite in scoped ? probes.Take(tightPower, deferredPower, 8) :
                deferredPower.OrderBy(s=>s.Transfers).ThenBy(s=>s.Production.Length).ThenBy(s=>s.Walk)
                    .Concat(FactoryPowerSite.Dispersed(tightPower,8)))
            {
                yield return 0;
                foreach (int oilStep in power.OilFirst(candidateSite,inventorySources,AllowDistrictRow)) yield return oilStep;
                TryGridExpansion(candidateSite,walkMap,power);
            }
            if (destination != null && smallerInlet > 0)
                throw new LimitedBoxInlet(smallerInlet) { Diagnostic = scoped ?
                    new SiteFailure(P.Failure.NoStorage, recipe.ID, productId, completeInlets, eligiblePowered, 0, null) : null };
            if(closestMiss!=null && completeInlets==0 && bestMissing.Length==0)
                bestMissing=closestMiss;
            var industry=RemoteIndustry.Current;
            if(industry!=null && !nearbyStock)
            {
                industry.NeedRoom(productId);
                foreach(int input in bestMissing) industry.NeedRoom(input);
                foreach(int input in unavailableInlets) industry.NeedRoom(input);
            }
            Func<ProductionSiteUnavailable,ProductionSiteUnavailable> reject = cause =>
            {
                if(completeInlets==0 && requireInputs && recipe!=null)
                {
                    cause.FailedRecipe=recipe.ID;
                    cause.UnroutedInputs=bestMissing.Concat(unavailableInlets).Where(id=>recipe.Items.Contains(id)).Distinct().ToArray();
                }
                cause.NoPoweredDepot=requireProductDepot && destination==null && completeInlets>0 &&
                    attemptedDepots>0 && poweredSites==0 && bestLayout==null;
                if ((unavailableInlets.Count > 0 || cause.NoPoweredDepot) && continuous && surveyWalks)
                {
                    cause.SurveyInputs = recipe.Items.Length;
                    cause.SurveyMachines = surveyedMachines;
                    cause.SurveyConnections = completeInlets;
                }
                if (scoped)
                {
                    cause.Diagnostic = new SiteFailure(P.Classify(completeInlets,eligiblePowerFailures,eligiblePowered,
                        storageFailures,routingFailures,accessFailures), recipe.ID, productId, completeInlets, eligiblePowered,
                        debtor!=null && poweredSites==0 ? debtor.Grids[0] : grids.Count == 1 ? grids.First() : 0, bestMissing.Concat(unavailableInlets).Intersect(recipe.Items));
                    if (debtor!=null && poweredSites==0) cause.GridDraw=debtor.Draw;
                    cause.PowerShortage=FactoryExpansion.NeedsDistrict(completeInlets,poweredSites,
                        eligiblePowerFailures,debtor!=null || lastCondition=="margin-deficit");
                    if (conflict != null) conflict.Coverage = coverage.ToArray();
                }
                if (remember)
                {
                    int delay=priorSurvey==null ? 18000 : Math.Min(72000,2*priorSurvey.Delay);
                    start.Failures[retryKey]=new BootstrapPolicy.Retry {Signature=signature,Belts=beltsHeld,
                        Delay=delay,Rate=target,Until=GameMain.gameTick+delay,Reason=cause.Copy()};
                    searched.Revision=GroundNews.Revision(factory);
                    searched.Cursor=factory.entityCursor;
                    openingGround.Add(start.Failures[retryKey],searched);
                    Debug.Log("DSP Layout Planner site search: opening retry item="+productId+" wait="+delay+" key="+retryKey+
                        " belts="+beltsHeld+" tick="+GameMain.gameTick);
                }
                return conflict==null || GroundNews.Revision(factory)==0 && !surveyGround.Matches(factory) ? cause :
                    conflict.Remember(factory,cause,bufferedLayouts>0 && completeInlets>0 && bestLayout==null);
            };
            if (attemptedDepots > 0 && fittedDepots == 0)
                throw reject(new ProductionSiteUnavailable(LayoutPlanner.ItemName(productId) + " 생산량을 받을 창고·입고 분류기가 함께 들어가는 부지를 찾지 못했습니다."));
            if (destination != null && bestLayout == null)
                throw reject(new ProductionSiteUnavailable("원료 공급과 보관함 입고를 함께 연결할 증설 부지를 찾지 못했습니다."));
            if (requireInputs && bestMissing.Length > 0 && (!supply.JointRouting || completeInlets==0))
            {
                foreach (int item in bestMissing)
                {
                    int[] examinedWarehouses = supply.ExaminedBoxes(item);
                    if (examinedWarehouses.Length > 0) throw reject(new BoxRouteUnavailable(item, examinedWarehouses));
                }
                if (continuous)
                {
                    var stranded = sources.Where(o => bestMissing.Contains(o.ItemId) && o.SelfFed && o.PerMinute > 0 &&
                        o.FreeRate(FactoryStock.PickupLoad(factory,o.EntityId))>0 && FactoryStock.Available(factory, o)).ToArray();
                    if (stranded.Length > 0) throw reject(new OutletRouteUnavailable(stranded));
                }
            }
            if (bestLayout != null)
                throw reject(new ProductionSiteUnavailable(LayoutPlanner.ItemName(productId) + " 공장에 " +
                    string.Join(", ", bestMissing.Select(LayoutPlanner.ItemName).ToArray()) + " 공급 벨트를 연결할 부지를 찾지 못했습니다."));
            if (dryLayouts > 0 && bufferedLayouts == 0 && unavailableInlets.Count==0)
                throw reject(new ProductionSiteUnavailable("생산에 필요한 부산물 저장 탱크를 설치하고 연결할 부지를 찾지 못했습니다."));
            if (requireInputs && completeInlets == 0 && unavailableInlets.Count > 0)
                throw reject(new ProductionSiteUnavailable(LayoutPlanner.ItemName(productId) + " 공장의 " +
                    string.Join(", ", unavailableInlets.OrderBy(id => id).Select(LayoutPlanner.ItemName).ToArray()) + " 투입구를 필요한 속도로 연결할 부지를 찾지 못했습니다."));
            if (bufferedLayouts > 0)
                throw reject(new ProductionSiteUnavailable("원료를 연결할 수 있는 부지에서 설비의 목표 생산량을 감당할 전력망을 찾지 못했습니다."));
            throw reject(new UnreachableWorksite("조사한 행성 부지에서 걸어서 접근하고 드론을 보낼 수 있는 빈 지면을 찾지 못했습니다."));
        }

        private void TryGridExpansion(FactoryPowerSite site,SurfaceWalkMap walkMap,SurfacePower power)
        {
            if(!WorksitesReachable(walkMap,site.Production,site.Stand,site.Reach)) return;
            power.RequireDistrict(site);
            var bank=power.PlanGridExpansion(site);
            if(bank!=null && bank.Length>0 && WorksitesReachable(walkMap,bank,site.Stand,site.Reach))
            {
                if (Scoped && (!LandingGround.Fits(factory, bank.Concat(site.Production).ToArray()) ||
                    !power.MeetsMargin(site,bank) || !Phase.CanBuild(bank))) return;
                if (BootstrapPolicy.Start(factory).Spread && !StationSupply.HasOwnedHub(planet) &&
                    (BootstrapPolicy.OpeningLine(productId) || productId==1101 || productId==1104 || productId==1102))
                    Debug.Log("DSP Layout Planner site search: opening power item="+productId+" center="+site.Center+
                        " generators="+bank.Length+" tick="+GameMain.gameTick);
                throw new StagedPowerRequired(site,bank);
            }
        }

        private bool PartFitsMap(BuildPreview part,List<Vector3> wet=null)
        {
            bool raised = part.desc.isBelt && part.lpos.magnitude > planet.realRadius + 0.5f;
            if (!raised && !SupportPoint(part.lpos, wet))
                return false;
            if (part.desc.isInserter)
                return SupportPoint(part.lpos2, wet);
            if (!MuzzleClearance.Fits(factory, part.desc, part.lpos, part.lrot) ||
                !LandingGround.FacilityFits(factory, part.desc, part.lpos, part.lrot)) return false;
            const int occupied = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.BuildPreview) | (1 << (int)Layer.Vein);
            if (part.desc.isBelt)
                return !ConstructionClearance.CheckSphere(part.lpos + part.lpos.normalized * 0.4f, 0.35f, occupied, QueryTriggerInteraction.Collide);
            if (part.desc.landPoints != null && part.desc.landPoints.Any(point =>
                !FootFits(part.desc, part.lpos + part.lrot * new Vector3(point.x, 0, point.z), wet)))
                return false;
            ColliderData volume = part.desc.buildCollider;
            return !ConstructionClearance.CheckBox(part.lpos + part.lrot * volume.pos, volume.ext, part.lrot * volume.q, occupied, QueryTriggerInteraction.Collide);
        }

        private static double StudyLotService(RecipeProto recipe, int product, double rate, double fullRate,
            IEnumerable<BuildPreview> externalArms)
        {
            double fraction = Math.Max(0.101, rate / fullRate);
            int yield = recipe.ResultCounts[Array.IndexOf(recipe.Results, product)];
            foreach (var arm in externalArms)
            {
                int input = Array.IndexOf(recipe.Items, arm.filterId);
                int output = Array.IndexOf(recipe.Results, arm.filterId);
                if (input < 0 && output < 0 || arm.parameters == null || arm.parameters.Length == 0) return 1;
                int units = input >= 0 ? recipe.ItemCounts[input] : recipe.ResultCounts[output];
                double capacity = LayoutPlanner.SorterPerMinute(arm.item, Math.Max(1, arm.parameters[0]));
                if (capacity <= 0) return 1;
                fraction = Math.Max(fraction, rate * units / (yield * capacity));
            }
            return Math.Min(1, fraction);
        }

        private bool TryDryGround(Vector3 position, out Vector3 ground)
        {
            return SurfaceGround.TryDry(planet, position, out ground);
        }

        private static BuildPreview[][] Schedule(BuildPreview[] layout)
        {
            var schedule = new List<BuildPreview[]>();
            var incoming = new HashSet<BuildPreview>(layout.Where(part => part.desc.isBelt && part.output != null)
                .Select(part => part.output));
            // A new collider can brown out the only sorter feeding its own generator.
            // Commission a generator on the paid, running fuel belt before connecting the new load.
            var starters = new HashSet<BuildPreview>();
            var fuelArms = layout.Where(p => IsExternalFuelArm(p) && Array.IndexOf(layout, p.output) >= 0).ToArray();
            if (fuelArms.Length > 0)
            {
                foreach (var node in layout.Where(p => p.desc.isPowerNode && !p.desc.isPowerConsumer && ThermalFuelBudget.FuelFor(p.item.ID) == 0))
                    if (starters.Add(node)) schedule.Add(new[] { node });
                foreach (var arm in fuelArms)
                {
                    if (starters.Add(arm.output)) schedule.Add(new[] { arm.output });
                    if (starters.Add(arm)) schedule.Add(new[] { arm });
                }
            }
            // Claim the warehouse port before buying the entire row. Do not
            // reorder a direct generator feed needed to power a production line.
            var receivers=layout.Where(p=>p.desc.isSilo || p.desc.isEjector ||
                p.desc.isPowerGen && layout.Any(a=>a.desc.isInserter && a.output==p && a.input!=null &&
                    a.input.desc.isBelt && ThermalFuelBudget.Accepts(p.item.ID,a.filterId))).ToArray();
            if(receivers.Length>0 && (layout.Any(IsBoxLink) || AutomationActor.IsCompanion &&
                receivers.All(r=>(r.desc.isSilo || r.desc.isEjector) && layout.Any(a=>a.desc.isInserter && a.output==r))))
                starters.UnionWith(receivers);
            else receivers=new BuildPreview[0];
            foreach (BuildPreview building in layout.Where(part => !part.desc.isBelt && !part.desc.isInserter && !starters.Contains(part)))
                schedule.Add(new[] { building });
            foreach (BuildPreview head in layout.Where(part => part.desc.isBelt && !incoming.Contains(part)))
            {
                var lane = new List<BuildPreview>();
                for (BuildPreview next = head; next != null && next.desc.isBelt; next = next.output)
                {
                    if (lane.Count >= layout.Length || next.item.ID != head.item.ID)
                        throw new InvalidOperationException("벨트 순서를 확인할 수 없습니다.");
                    lane.Add(next);
                }
                BuildPreview destination = lane[lane.Count - 1].output;
            if (destination != null && !BeltTerminal(destination.desc))
                    throw new InvalidOperationException("벨트의 종착 장치를 확인할 수 없습니다.");
                schedule.Add(lane.ToArray());
            }
            if(receivers.Length>0)
            {
                foreach(var arm in layout.Where(IsBoxLink))
                    if(starters.Add(arm)) schedule.Add(new[]{arm});
                foreach(var receiver in receivers)
                {
                    schedule.Add(new[]{receiver});
                    // Finish the current launcher before starting its neighbour.
                    if (AutomationActor.IsCompanion && (receiver.desc.isSilo || receiver.desc.isEjector))
                        foreach (var arm in layout.Where(p=>p.desc.isInserter && p.output==receiver))
                            if (starters.Add(arm)) schedule.Add(new[]{arm});
                }
            }
            foreach (BuildPreview sorter in layout.Where(part => part.desc.isInserter && !starters.Contains(part)))
                schedule.Add(new[] { sorter });
            if (schedule.Sum(step => step.Length) != layout.Length)
                throw new InvalidOperationException("건설 순서에 누락된 부품이 있습니다.");
            return schedule.ToArray();
        }

        private static bool BeltTerminal(PrefabDesc d)
        {
            return d.isTank || d.isStation || d.isPowerExchanger || d.gammaRayReceiver;
        }

        private static bool IsExternalFuelArm(BuildPreview part)
        {
            return part.desc.isInserter && part.input == null && part.inputObjId > 0 && part.output != null &&
                ThermalFuelBudget.Accepts(part.output.item.ID, part.filterId);
        }

        internal EntityData ColdGenerator;
        internal int ColdFuel;

        private bool SameColdGenerator()
        {
            int id = ColdGenerator.id;
            if (id <= 0 || id >= factory.entityCursor) return false;
            var live = factory.entityPool[id];
            int gen = live.powerGenId;
            return live.id == id && live.protoId == ColdGenerator.protoId && gen == ColdGenerator.powerGenId &&
                gen > 0 && gen < factory.powerSystem.genCursor && factory.powerSystem.genPool[gen].entityId == id &&
                (live.pos - ColdGenerator.pos).sqrMagnitude < 0.01f && Quaternion.Angle(live.rot, ColdGenerator.rot) < 0.5f &&
                ThermalFuelBudget.Accepts(live.protoId, ColdFuel);
        }

        private bool AwaitFirstFuel(BuildPreview plant, int entity, long tick)
        {
            var gen = factory.powerSystem.genPool[factory.entityPool[entity].powerGenId];
            var plannedArm = built.Keys.FirstOrDefault(p => p.output == plant && IsExternalFuelArm(p));
            int fuel = plannedArm != null ? plannedArm.filterId : ThermalFuelBudget.FuelFor(plant.item.ID);
            return AwaitGeneratorFuel(plant.item.ID, entity, gen, fuel, plannedArm == null, tick);
        }

        private bool AwaitGeneratorFuel(int plant, int entity, PowerGeneratorComponent gen, int fuel, bool any, long tick)
        {
            if (gen.curFuelId == fuel && gen.fuelEnergy > 0 || gen.fuelId == fuel && gen.fuelCount > 0 ||
                any && (gen.fuelEnergy > 0 && ThermalFuelBudget.Accepts(plant, gen.curFuelId) ||
                gen.fuelCount > 0 && ThermalFuelBudget.Accepts(plant, gen.fuelId)))
            {
                if (awaitingFuelEntity == entity) awaitingFuelEntity = 0;
                return false;
            }
            if (awaitingFuelEntity != entity)
            {
                awaitingFuelEntity = entity;
                FactoryStock.BeforePickup(factory,"fuel");
                double feed = FactoryStock.FuelRate(factory, gen.id, fuel);
                fuelDeadline = feed > 0 ? BootstrapPolicy.RefillDeadline(tick, feed) : tick + ConstructionTimeout;
            }
            if (tick >= fuelDeadline) throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(plant) + " 분류기에 " + LayoutPlanner.ItemName(fuel) + " 공급이 끊겼습니다.");
            Status = summary + "\n" + LayoutPlanner.ItemName(plant) + "에 첫 " + LayoutPlanner.ItemName(fuel) + " 투입 중";
            return true;
        }

        // Each work group starts from a belt built by the previous group.
        // The native path tool cannot join two groups on a ramp.
        private static bool FlatJoint(BuildPreview[] lane, int cut)
        {
            float radius = lane[cut].lpos.magnitude;
            for (int i = Math.Max(0,cut - 2); i <= Math.Min(lane.Length - 1,cut + 1); i++)
                if (Math.Abs(lane[i].lpos.magnitude - radius) > 0.05f) return false;
            return true;
        }

        // The last belt of a work group has no outlet yet, so its end is checked as a
        // lane which runs straight on. At a bend beside a building that line can touch
        // the building although the finished lane turns away. Waiting never cures it.
        private long jointRetry;
        private bool ShiftJoint(BuildPreview[] parts,BuildPreview next,long tick)
        {
            if (!AutomationActor.IsCompanion || jointRetry>tick || LandingGround.Fits(factory,parts)) return false;
            // The groups of this lane which are still to come, and where each of them starts.
            var ahead=new List<int>();
            var starts=new List<int>();
            var belts=new List<BuildPreview>(parts);
            var head=next;
            while (head!=null && head.desc.isBelt && !built.ContainsKey(head) && belts.Count<96)
            {
                int at=Array.FindIndex(steps,nextStep+1,g=>g.Length>0 && g[0]==head);
                if (at<0 || ahead.Contains(at)) break;
                ahead.Add(at);
                starts.Add(belts.Count);
                belts.AddRange(steps[at]);
                head=belts[belts.Count-1].output;
            }
            if (ahead.Count==0) return false;
            var lane=belts.ToArray();
            bool complete=head==null || !head.desc.isBelt;
            var end=parts[parts.Length-1];
            int tests=0, bent=0, far=0;
            jointRetry=tick+600;
            end.output=next;
            try
            {
                // Any other obstacle keeps its ordinary refusal.
                if (!LandingGround.Fits(factory,parts)) return false;
                var first=BeltSocketOwner(parts[0].input,parts[0].inputObjId);
                var last=BeltSocketOwner(lane[lane.Length-1].output,lane[lane.Length-1].outputObjId);
                float reach=player.mecha.buildArea-1f;
                int widest=Math.Max(parts.Length,lane.Length-parts.Length);
                for (int distance=1; distance<=widest && tests<24; distance++)
                    for (int side=-1; side<=1; side+=2)
                    {
                        int cut=parts.Length+side*distance;
                        if (cut<1 || cut>lane.Length || cut==lane.Length && !complete) continue;
                        // Nothing is left behind the joint: build the rest of the lane at once.
                        bool whole=cut==lane.Length;
                        if (!whole && (!FlatJoint(lane,cut) ||
                            first!=null && !SurfaceSupply.OutsideFacility(lane[cut].lpos,first,.6f) ||
                            last!=null && !SurfaceSupply.OutsideFacility(lane[cut-1].lpos,last,.6f))) { bent++; continue; }
                        var group=lane.Take(cut).ToArray();
                        if (side>0 && !ConstructionWorksite.CanBuild(player.position,group,reach) &&
                            group.Any(q=>(q.lpos-lane[0].lpos).sqrMagnitude>reach*reach)) { far++; continue; }
                        tests++;
                        var after=lane[cut-1].output;
                        if (!whole) lane[cut-1].output=null;
                        bool clear;
                        try { clear=LandingGround.Fits(factory,group); }
                        finally { lane[cut-1].output=after; }
                        if (!clear) continue;
                        var order=steps.ToList();
                        order[nextStep]=group;
                        for (int k=0;k<ahead.Count;k++)
                        {
                            int from=k==0 ? cut : Math.Max(cut,starts[k]);
                            int stop=k+1<starts.Count ? starts[k+1] : lane.Length;
                            if (from>=stop) order[ahead[k]]=null;
                            else if (from!=starts[k]) order[ahead[k]]=lane.Skip(from).Take(stop-from).ToArray();
                        }
                        order.RemoveAll(g=>g==null);
                        steps=order.ToArray();
                        jointRetry=0;
                        Debug.Log("DSP Layout Planner site search: joint moved tick="+tick+" product="+productId+" step="+nextStep+"/"+steps.Length+
                            " from="+parts.Length+" to="+cut+" lane="+lane.Length+" groups="+ahead.Count+" tests="+tests+" bent="+bent+" far="+far);
                        return true;
                    }
                Debug.Log("DSP Layout Planner site search: joint blocked tick="+tick+" product="+productId+" step="+nextStep+"/"+steps.Length+
                    " group="+parts.Length+" lane="+lane.Length+" groups="+ahead.Count+" tests="+tests+" bent="+bent+" far="+far+" complete="+complete);
                return false;
            }
            finally { end.output=null; }
        }

        private static BuildPreview BeltSocketOwner(BuildPreview endpoint,int id)
        {
            if(endpoint!=null && !endpoint.desc.isBelt) return endpoint;
            if(id<=0 || AutomationActor.Planet==null) return null;
            var f=AutomationActor.Planet.factory;
            if(f==null || id>=f.entityCursor || f.entityPool[id].id!=id) return null;
            var e=f.entityPool[id];
            var item=LDB.items.Select(e.protoId);
            if(item==null || item.prefabDesc==null || !BeltTerminal(item.prefabDesc)) return null;
            return new BuildPreview{item=item,desc=item.prefabDesc,lpos=e.pos,lrot=e.rot};
        }

        internal static bool QuoteRoute(Player player,ConstructionBudget budget,BuildPreview[] layout,Vector3 stand,
            double pickupSeconds,out long ticks)
        {
            return budget.TryActorQuote(layout.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count()),
                ScheduleWithinReach(layout,stand,player.mecha.buildArea-2),stand,pickupSeconds,out ticks);
        }

        private static BuildPreview[][] ScheduleWithinReach(BuildPreview[] layout, Vector3 stand, float reach)
        {
            var field = ConstructionWorksite.WindField(layout);
            if (field != null) return field;
            var result = new List<BuildPreview[]>();
            foreach (var group in Schedule(layout))
            {
                if (!group[0].desc.isBelt)
                {
                    result.Add(group);
                    continue;
                }
                int start = 0;
                float span = Math.Min(ConstructionWorksite.BeltWorkRadius, reach * 0.8f);
                // The path tool can clear a building's port only if it is told
                // what the lane connects to. Never dispatch half of a socket.
                var first=BeltSocketOwner(group[0].input,group[0].inputObjId);
                var last=BeltSocketOwner(group.Last().output,group.Last().outputObjId);
                for (int i = 1; i < group.Length; i++)
                {
                    if ((group[i].lpos - group[start].lpos).sqrMagnitude < span * span) continue;
                    int cut = i;
                    while (cut > start && (!FlatJoint(group,cut) ||
                        first!=null && !SurfaceSupply.OutsideFacility(group[cut].lpos,first,.6f) ||
                        last!=null && !SurfaceSupply.OutsideFacility(group[cut-1].lpos,last,.6f))) cut--;
                    // Keep the ramp intact if no earlier flat joint exists.
                    // WorksitesReachable checks the full span before purchase.
                    if (cut == start) continue;
                    result.Add(group.Skip(start).Take(cut - start).ToArray());
                    start = i = cut;
                }
                result.Add(group.Skip(start).ToArray());
            }
            return result.ToArray();
        }

        private void NearestReadyBelt()
        {
            if (nextStep >= steps.Length || !steps[nextStep][0].desc.isBelt || routedGroup == steps[nextStep]) return;
            int end = nextStep;
            var blocked = new HashSet<BuildPreview>();
            while (end < steps.Length && steps[end][0].desc.isBelt)
            {
                var segment = steps[end++];
                var next = segment[segment.Length - 1].output;
                if (next != null) blocked.Add(next);
            }
            int best = nextStep;
            float distance = float.PositiveInfinity;
            for (int i = nextStep; i < end; i++)
            {
                var segment = steps[i];
                if (blocked.Contains(segment[0])) continue;
                float near = segment.Min(p => (p.lpos - player.position).sqrMagnitude);
                if (near < distance) { distance = near; best = i; }
            }
            var first = steps[best];
            Array.Copy(steps, nextStep, steps, nextStep + 1, best - nextStep);
            steps[nextStep] = first;
        }

        // The companion may have been called away, or the job was read back
        // from its record, while paid parts are still outstanding. The drones
        // only serve parts within reach of the body. Walk or fly back to them
        // and give the wave its full time again from the arrival.
        private bool waveResumed;
        private int waveReturns;
        private bool ReturnToWave(long tick)
        {
            if (!AutomationActor.IsCompanion || player.sailing) return false;
            float range = player.mecha.buildArea;
            var here = player.position;
            BuildPreview nearest = null;
            float least = float.MaxValue;
            bool far = false;
            foreach (var p in waiting.Values)
            {
                float d = (p.lpos - here).sqrMagnitude;
                far |= d > range * range;
                if (d < least) { least = d; nearest = p; }
            }
            if (!far)
            {
                if (waveResumed)
                {
                    waveResumed = false;
                    deadline = Math.Max(deadline, tick + ConstructionTimeout +
                        (long)Math.Ceiling(60 * ConstructionWorksite.BatchSeconds(player, waiting.Values.ToArray())));
                }
                return false;
            }
            if (waveReturns >= 3) return false;
            waveReturns++;
            float reach = range - 1f;
            // The parts of one wave were ordered from one stand. Should no
            // place serve all of them any more, begin with the nearest one.
            walk = WaveWalk(waiting.Values.ToArray(), reach) ?? WaveWalk(new[] { nearest }, reach);
            if (walk == null) return false;
            waveResumed = true;
            Status = summary + "\n건설 현장으로 돌아가는 중 · 남은 설비 " + waiting.Count + "개";
            Debug.Log("DSP Layout Planner site search: wave return tick=" + tick + " parts=" + waiting.Count +
                " metres=" + Math.Sqrt(least).ToString("0") + " attempt=" + waveReturns);
            return true;
        }
        private SurfaceWalk WaveWalk(BuildPreview[] parts, float reach)
        {
            var here = player.position;
            Func<Vector3, bool> canBuild = point => ConstructionWorksite.CanBuild(point, parts, reach);
            // In reach of these already: nothing to walk for.
            if (canBuild(here)) return null;
            var center = parts[parts.Length / 2].lpos;
            Vector3 stand = standingPoint, ground;
            if (stand.sqrMagnitude < 1 || !canBuild(stand) || !SurfaceGround.TryStand(planet, stand, out ground))
            {
                float distance;
                var map = SurfaceGround.Map(planet, here);
                if (!map.TryApproach(center, Math.Min(8, reach * 0.5f), out stand, out distance, canBuild))
                {
                    var worksite = map.FindWorkArea(center, reach, canBuild);
                    if (worksite == null) return ConstructionWorksite.ReachByFlight(player, parts, reach);
                    stand = worksite.Points[worksite.Points.Length - 1];
                }
            }
            return SurfaceWalk.Begin(player, stand, canBuild, center);
        }

        private bool ApproachBeltOrWind(BuildPreview[] parts, bool duringDispatch)
        {
            if (unreachableNearApproach == parts || !ConstructionWorksite.WorkClose(parts[0])) return false;
            // A path which is clear before the drone arrives can cross the solid building
            // it is erecting. Survey its actual collider as soon as that group finishes.
            if (duringDispatch && waiting.Values.Any(p => !p.desc.isBelt && !p.desc.isInserter)) return false;
            float reach = player.mecha.buildArea - 1f;
            float near = Math.Min(reach, ConstructionWorksite.CloseRange(parts));
            if (routedGroup == parts && ConstructionWorksite.CanBuild(player.position, parts, near)) return false;
            long closeAt=System.Diagnostics.Stopwatch.GetTimestamp();
            var choice = ConstructionWorksite.ApproachClose(player, parts, reach);
            if(BlockKit!=null) BlockKit.TraceDetail(".close",closeAt);
            if (choice == null) return false;
            if (duringDispatch && choice.Path != null && choice.Path.Points.Any(point => waiting.Values.Any(p =>
                (p.lpos - point).sqrMagnitude > reach * reach || p.desc.isInserter && (p.lpos2 - point).sqrMagnitude > reach * reach))) return false;
            routedGroup = parts;
            if (choice.Path == null) return false;
            nearApproach = parts;
            walk = SurfaceWalk.ToWorksite(player, choice, parts[parts.Length / 2].lpos,
                point => ConstructionWorksite.CanBuild(point, parts, near));
            Status = summary + (parts[0].desc.isBelt ? "\n가까운 다음 벨트 구간을 따라 이동 중" : "\n풍력 발전기 설치 지점 옆으로 이동 중");
            return true;
        }

        internal static bool WorksitesReachable(SurfaceWalkMap map, BuildPreview[] layout, Vector3 stand, float reach)
        {
            foreach (var group in ScheduleWithinReach(layout, stand, reach))
            {
                Func<Vector3, bool> fits = point => group.All(p => (p.lpos - point).sqrMagnitude <= reach * reach &&
                    (!p.desc.isInserter || (p.lpos2 - point).sqrMagnitude <= reach * reach));
                if (!fits(stand) && map.FindWorkArea(group[group.Length / 2].lpos, reach, fits) == null) return false;
            }
            return true;
        }

        internal void TickResearchDelivery(long availableHashes)
        {
            // While a construction job is paused, collect only the science materials
            // physically available for this trip. Ordinary science can still commission factories.
            deliveryHashLimit = availableHashes;
            onlyStudyDelivery = AutomationActor.IsCompanion;
            NoStudyCargo = false;
            try { Tick(); }
            finally { deliveryHashLimit = 0; onlyStudyDelivery = false; AutomaticDeliveryStudy=0; }
        }

        private bool stuckOrder;
        internal void SampleWait(JobWatch sample,long now)
        {
            int id=craftLot!=null ? craftLot.Item : parkedItem>0 ? parkedItem : watchItem>0 ? watchItem : productId;
            string phase=craftLot!=null ? "bench" : cellSearch!=null ? "bench search" :
                walk!=null ? "walk" : craft!=null ? "forge" : waiting.Count>0 ? "build" :
                activeResearch!=null ? "research" : "kit";
            sample.Note(this,"AutoBuilder",phase,id,built.Count,StopWait);
            sample.Add(nextStep); sample.Add(waiting.Count);
            if(craftLot!=null) { sample.Add(craftLot.Mark); sample.Add(craftLot.Done); }
            if(history!=null && history.currentTech>0 && NeedsOwnStudy)
                sample.Add(history.TechState(history.currentTech).hashUploaded);
            if(receiverWait>=0 && now-receiverWait<36000) sample.Moving();
            if(factory==null || factory.entityPool==null || id<=0) return;
            sample.Supply(watchBuffered);
            sample.Stock(kitDestination,id,false);
            int box=watchBox>0 ? watchBox : walkingToBox;
            if(box<=0 || box>=factory.entityCursor || box>=factory.entityPool.Length ||
                factory.entityPool[box].id!=box) return;
            int store=factory.entityPool[box].storageId;
            var fs=factory.factoryStorage;
            if(store>0 && fs!=null && fs.storagePool!=null && store<fs.storageCursor && store<fs.storagePool.Length &&
                fs.storagePool[store]!=null && fs.storagePool[store].entityId==box && fs.storagePool[store].grids!=null)
                sample.Supply(fs.storagePool[store].GetItemCount(id));
            int tower=factory.entityPool[box].stationId;
            if(tower>0 && factory.transport!=null && factory.transport.stationPool!=null &&
                tower<factory.transport.stationPool.Length) sample.Stock(factory.transport.stationPool[tower],id,true);
        }
        private void StopWait(bool stop) { stuckOrder=stop; }
        internal void ReplanWait()
        {
            // Keep the paid machines, their loads and the native forge queue.
            handKit=true; nextTick=GameMain.gameTick;
            if(roadFuel.Destination!=0) roadFuel.EndFuelLeg(GameMain.gameTick);
            if(cellSearch!=null) { cellSearch.Dispose(); cellSearch=null; }
            benchBound=null; benchBill=null;
            if(craftLot==null) chosenBench=null;
            if(walk!=null) { walk.Dispose(); walk=null; }
            CancelOwnOrder();
            kitDestination=null; kitCircuit.Clear(); parkedItem=0;
            craftPickup=null; miningAfterWalk=null; nearApproach=null;
            collectingMine=walkingToBox=walkingToOutput=0;
            pickupProgress.Reset(); pickupDistances=null;
            pickupApproach=default(WalkRouting.ApproachProgress);
            boxWaitUntil.Clear(); fuelDepot=null;
        }

        public void Tick()
        {
            if(stuckOrder && !Complete)
            {
                stuckOrder=false;
                throw new ProductionSiteUnavailable("자재를 다시 준비할게") { WaitExpired=true, PaidWork=savedWork };
            }
            if(craftLot!=null && walk==null && RemoteIndustry.Visiting(player))
            {
                // Finish the portable lot before any pickup or fuel detour.
                AdvanceLot(GameMain.gameTick);
                return;
            }
            if(JobWatch.Sample!=null) JobWatch.Sample.Builder=this;
            if(JobWatch.Trading!=null) JobWatch.Trading.Track(this);
            if(waitForSurface)
            {
                if(!CanStartSurfaceOrder(player)) return;
                waitForSurface=false;
                // The circuit already dequeued this item. Finish its approach
                // before asking the cargo planner for the next destination.
                if(kitDestination!=null && walkingToOutput==kitDestination.entityId &&
                    factory.transport.GetStationComponent(kitDestination.id)==kitDestination)
                {
                    var point=factory.entityPool[walkingToOutput];
                    float reach=Math.Min(22,player.mecha.buildArea-2);
                    if(reach>0 && (player.position-point.pos).sqrMagnitude>reach*reach)
                        walk=SurfaceWalk.BeginApproach(player,point.pos,
                            StationPlacement.ApproachDistance(LDB.items.Select(point.protoId).prefabDesc),reach);
                }
            }
            if (Phase!=null && Scoped)
            {
                if (mineBuilder!=null) mineBuilder.Phase=Phase;
                if (pickupDepot!=null) pickupDepot.Phase=Phase;
                if (refill!=null) refill.Phase=Phase;
                if (fabrication!=null) fabrication.Phase=Phase;
            }
            if (motorBuild!=null) { AdvanceMotorBuild(GameMain.gameTick); return; }
            if(cellSearch!=null && benchUntil>0 && GameMain.gameTick>=benchUntil)
            {
                cellSearch.Dispose(); cellSearch=null;
            }
            if (cellSearch!=null || cellBuild!=null)
            {
                AdvanceCell(GameMain.gameTick);
                if(cellBuild!=null) benchUntil=0;
                if(StockOnly && cellBuild!=null) cellBuild.StockOnly=true;
                return;
            }
            if(lockerJob!=null) {AdvanceLocker();return;}
            // The ordinary startup checks run after walking, mining, fuel and
            // workshop children. A shared unlock must preempt those waits, even
            // before nextTick, without abandoning already paid construction.
            if (researchOnly && AutomationActor.IsCompanion && !Complete && !GameMain.isPaused &&
                GameMain.data==game && AutomationActor.Current==player && StudyFinished && !HasCommittedConstruction)
            {
                RetireResearch();
                Status=requestedStudy.name+" 연구 완료";
                Complete=true;
                Dispose();
                return;
            }
            if (mineRecovery != null)
            {
                mineRecovery.Tick();
                Status = mineRecovery.Status;
                if (!mineRecovery.Complete) return;
                mineRecovery.Dispose();
                mineRecovery = null;
                throw changedMine;
            }
            if(savedWork!=null && savedWork.ByCompanion && !GameMain.isPaused)
            {
                var lost=ConstructionRecovery.Edits(savedWork);
                if(savedWork.Invalidated || lost!=null && lost.Count>0 && !Reissue(lost))
                    throw RetireEditedWave();
            }
            try { TickReceipted(); }
            catch (RejectedSorterSite error)
            {
                var arm=error.Arm;
                var choice=AutomationActor.IsCompanion && SorterPlacement.Fresh(arm) ? SorterPlacement.Select(factory,arm) : null;
                if (reissued==0 && (BlockKit==null || !BlockKit.Repairing) && TryAdoptSorterSlot(arm,choice)) return;
                if ((GravityRouting || StudyCollider) && arm!=null)
                {
                    Debug.Log("DSP Layout Planner site search: sorter rejected tick="+GameMain.gameTick+" recipe="+recipe.ID+
                        " filter="+arm.filterId+" from="+arm.inputObjId+"/"+arm.inputFromSlot+" to="+arm.outputObjId+"/"+arm.outputToSlot+
                        " native="+(choice==null ? "none" : choice.condition+" "+choice.inputObjId+"/"+choice.inputFromSlot+
                        ">"+choice.outputObjId+"/"+choice.outputToSlot)+" reason="+error.Message);
                }
                if(reissued>0 || BlockKit!=null && BlockKit.Repairing) throw;
                if (!TryRedirectSorter(error.Arm))
                {
                    // A deterministic geometry failure cannot be resolved by the
                    // usual one-minute wait for materials or construction drones.
                    int slot=savedWork==null || savedWork.Parts==null || error.Arm==null ? -1 :
                        Array.IndexOf(savedWork.Parts,error.Arm);
                    if (AutomationActor.IsCompanion && slot>=0 && savedWork.ByCompanion && !savedWork.Retiring &&
                        !savedWork.Issued[slot] && savedWork.Owners[slot]==0 && waiting.Count==0 &&
                        !built.ContainsKey(error.Arm) && error.Arm.objId==0 && RemoteIndustry.Current!=null &&
                        RemoteIndustry.Current.GreenReceipt>0)
                        throw RetireEditedWave();
                    throw;
                }
            }
            catch (RejectedPowerSite error)
            {
                if (reissued>0 || BlockKit!=null && BlockKit.Repairing || !TryMoveUnpaidTower(error.Node)) throw;
            }
            catch (RejectedMineSite error)
            {
                if (resumingSavedWork || savedWork == null || !savedWork.Parts.Contains(error.Mine)) throw;
                mineRecovery = ConstructionRecovery.RetireProject(game, savedWork);
                if (mineRecovery == null) throw;
                changedMine = error;
                Status = mineRecovery.Status;
            }
        }

        private int shiftedTowers;

        private bool TryMoveUnpaidTower(BuildPreview node)
        {
            if (!AutomationActor.IsCompanion || node == null || steps == null || shiftedTowers >= 6 ||
                built.ContainsKey(node) || waiting.Count != 0 || nextStep >= steps.Length) return false;
            int index = savedWork == null ? -1 : Array.IndexOf(savedWork.Parts,node);
            if (index >= 0 && (savedWork.Issued[index] || savedWork.Owners[index] != 0)) return false;
            var pending = steps.Skip(nextStep).SelectMany(group => group).ToArray();
            if (!PowerRelocation.Relocate(factory,pending,node,standingPoint,player.mecha.buildArea-2f)) return false;
            shiftedTowers++;
            routedGroup=null;
            pendingClearance=pending;
            Status=summary+"\n기존 공장 배치 유지 · "+LayoutPlanner.ItemName(node.item.ID)+" 위치 조정 중";
            return true;
        }

        private bool YieldToExistingReserve(long tick, bool beforePayment)
        {
            if (OptionalReserve==null || nextStep!=0 || savedWork!=null || built.Count!=0 || waiting.Count!=0 ||
                !beforePayment && tick<nextReserveCheck || HasCommittedConstruction) return false;
            nextReserveCheck=tick+120;
            if (!MallStock.ReservePresent(factory,OptionalReserve)) return false;
            Status=LayoutPlanner.ItemName(stockItem)+" 기존 보관함 확인 · 추가 건설 생략";
            Complete=true;
            Dispose();
            return true;
        }

        // Quoting a site for a budget or a parallel job is read-only. Only
        // the active, paid finite order can adopt and reclaim an old row.
        private bool TryConversion()
        {
            if(!checkedConversion)
            {
                checkedConversion=true;
                var owner=RemoteIndustry.Current;
                if(owner==null || continuous || !requireProductDepot || destination!=null || plannedQuantity<=0 ||
                    savedWork!=null || nextStep!=0 || steps!=null || recipe==null ||
                    (!LocalStudyLot && !EquipmentReceipt && !ExpeditionEquipment)) return false;
                if(RemoteProject.BuyingKit!=null && RemoteProject.BuyingKit.SwitchedRoute(productId)) return false;
                conversion=owner.Workshops.Quote(player,recipe,machineId,plannedQuantity,target);
            }
            if(conversion==null) return false;
            if(!conversion.Ready)
            {
                Status=RemoteIndustry.Current.Workshops.Status;
                nextTick=GameMain.gameTick+6;
                return true;
            }
            if(!conversion.Recover())
            {
                conversion.Retry();
                conversion=null;
                return false;
            }
            siteSearch.Dispose();
            siteSearch=null;
            surveyReturn=null;
            standingPoint=player.position;
            stockBox=conversion.Replacement.Output;
            stockFeeders=conversion.Replacement.Inputs;
            suppliedLanes=inputLanes=stockFeeders.Count;
            summary=RemoteIndustry.Current.Workshops.Status;
            firstStockDeadline=0;
            PrepareConstruction(conversion.Layout);
            suppliesReady=true;
            return true;
        }

        // The row is paid and complete, and its grid cannot carry it. Ask for
        // more generation and look again in ten seconds, not in six ticks.
        // A generator that has just run dry counts as none, so give it two minutes.
        private const int DarkLimit = 12;
        private SurfacePower.RepairSearch powerRepair;
        private int darkConsumer, darkEntities, darkLooks;
        private long receiverWait=-1;

        private bool WaitForReceiver(long tick)
        {
            if(!AutomationActor.IsCompanion || BlockKit!=null || factory==null || factory.transport==null ||
                RemoteIndustry.Current==null || player.factory!=factory || factory.planet==null) return false;
            var tower=built.FirstOrDefault(p=>p.Key.item.ID==StationSupply.StationItem);
            int id=tower.Value;
            if(id<=0 || id>=factory.entityCursor || FactoryStock.Foreign(factory,id) ||
                !ConstructionRecovery.Matches(factory,id,tower.Key)) return false;
            var hub=factory.transport.GetStationComponent(factory.entityPool[id].stationId);
            if(hub==null || !StationFeed.Live(factory,hub,hub.id,hub.gid,id)) return false;
            if(receiverWait<0 || tick<receiverWait)
            {
                receiverWait=tick;
                Debug.Log("DSP Layout Planner site search: paid tower waiting tick="+tick+" entity="+id);
            }
            if(tick-receiverWait<36000) return true;
            // The physical tower survived the brownout. Receiver() can now
            // find its unused slots even before a first vessel is installed.
            if(hub.gid>0 && hub.isStellar && !hub.isCollector && !hub.isVeinCollector &&
                !RemoteIndustry.Current.LocalRoutes.Reserved(hub) && hub.storage.All(s=>s.itemId==0) &&
                hub.slots.All(s=>s.beltId==0))
            {
                RemoteIndustry.Current.RegisterHub(factory,hub);
                Debug.Log("DSP Layout Planner site search: paid tower retained tick="+tick+" entity="+id);
            }
            return false;
        }
        private ProductionSiteUnavailable DarkRow(int consumer,long tick)
        {
            int grid = factory.powerSystem.consumerPool[factory.entityPool[consumer].powerConId].networkId;
            if (Scoped) Phase.RequestPower(consumer,grid);
            nextTick = tick + 600;
            if (++darkLooks == DarkLimit)
                Debug.Log("DSP Layout Planner site search: dark row gives way tick="+tick+" product="+productId+
                    " recipe="+(recipe == null ? 0 : recipe.ID)+" grid="+grid+" entities="+factory.entityCount);
            Status = summary + "\n전력이 모자라 가동 대기 · 10초마다 다시 확인";
            return new ProductionSiteUnavailable("연결된 전력망에 가동 전력이 부족하고 부지 내에 추가 전원을 설치할 수 없습니다.")
            { PaidRowDark = darkLooks >= DarkLimit, Diagnostic = Scoped ? new SiteFailure(P.Failure.NoPower, recipe == null ? 0 : recipe.ID,
                productId,1,0,grid,null) : null };
        }

        private void TickReceipted()
        {
            try { long costAt=PlanCost.Start(); TickConstruction(); PlanCost.End("construction",costAt); }
            catch (ProductionSiteUnavailable error)
            {
                if (error.PaidWork == null) error.PaidWork = savedWork;
                throw;
            }
        }

        private void TickConstruction()
        {
            if(walk==null && benchBound!=null) { benchBound=null; benchBill=null; }
            if (Complete || GameMain.isPaused)
                return;
            if (GameMain.data != game || AutomationActor.Current != player || player.factory != factory ||
                !player.isAlive || player.sailing || player.controller.actionBuild.active || player.inhandItemId != 0)
                throw new InvalidOperationException("플레이어, 행성 또는 건설 상태가 바뀌어 자동 건설을 정지했습니다.");
            long tick = GameMain.gameTick;
            if (tick < nextTick)
                return;
            if(craftLot!=null && craftLot.Other!=null && walk==null) { AdvanceLot(tick); return; }
            if(MuzzleClearance.WaitForGround(factory)) return;
            if(conversion!=null && conversion.Started)
                conversion.Update(built.Count,steps!=null && nextStep==steps.Length && waiting.Count==0);
            if(pickupSearch!=null)
            {
                try
                {
                    pickupSearch.Tick();
                    if(!pickupSearch.Complete) return;
                    pickupDepot=pickupSearch.Take();
                }
                catch(ProductionSiteUnavailable)
                {
                    foreach(var source in pickupSources) depotRetry[source.EntityId]=tick+3600;
                }
                finally
                {
                    if(pickupSearch.Complete)
                    {
                        pickupSearch.Dispose();
                        pickupSearch=null;
                        pickupSources=null;
                    }
                }
                return;
            }
            if (YieldToExistingReserve(tick,false)) return;
            ResearchRunsIndependently = false;
            // A ghost in flight has no plan attached. Its own belts would look
            // like strangers, so let the drones finish the open wave first.
            if (pendingClearance != null && waiting.Count == 0)
            {
                long clearanceAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if (built.Count==0 && savedWork==null && !SurfaceSupply.PreservesExits(factory,pendingClearance))
                    throw new ProductionSiteUnavailable("수입 벨트 출구 두 칸 확보를 위해 부지 재검토");
                if(BlockKit!=null) BlockKit.TraceDetail(".remaining.exits",clearanceAt);
                if(pendingClearance.Length>0 && pendingClearance.All(p=>p.desc.isSpraycoster))
                {
                    foreach(var addon in pendingClearance)
                        if(!built.ContainsKey(addon) && !ConstructionClearance.SprayFits(factory,addon,false))
                            throw new ProductionSiteUnavailable("spray clearance");
                }
                else if(BlockKit!=null && AutomationActor.IsCompanion && PlayerStock.SliceHome(factory))
                {
                    if(!RemainingReady(pendingClearance))
                    {
                        BlockKit.TraceDetail(".remaining.slice",clearanceAt);
                        return;
                    }
                }
                else RequireRemaining(pendingClearance);
                if(BlockKit!=null) BlockKit.TraceDetail(".remaining",clearanceAt);
                if (Scoped) Phase.Commit(this,productId);
                pendingClearance = null;
            }
            if (harvestSearch != null && AdvanceHarvestSearch(tick)) return;
            if (destination != null && !standalone && nextStep == 0 && waiting.Count == 0 && walk == null && order == null &&
                fabrication == null && mineBuilder == null && pickupDepot == null && refill == null && craft == null)
            {
                int held, capacity;
                if (!destination.StockpileRoom(factory, LDB.items.Select(productId).StackSize, out held, out capacity))
                    throw new ProductionSiteUnavailable("증설할 보관함의 출고 설정 또는 설치 상태가 바뀌었습니다.");
                if (held >= capacity && FactoryStock.BoxRate(factory, destination.Entity) > 0)
                {
                    Status = LayoutPlanner.ItemName(productId) + " 보관함 비축 완료";
                    Complete = true;
                    return;
                }
            }
            if (siteSearch != null && walk != null && returningToSurvey)
            {
                // Count movement once per game update, outside the fast site search loop.
                nextTick = tick + 6;
                try
                {
                    if (walk.Advance(tick))
                    {
                        if (walk.LookingForRoute) nextTick = tick + 1;
                        Status = walk.RecoveryStatus ?? "기존 생산 구역으로 돌아가 빈 부지 확인 중";
                        return;
                    }
                }
                catch (SurfaceRouteUnavailable)
                {
                    // It is safe to quote from the nearest ground reached.
                    // This is an unpaid site and nothing has been dispatched.
                }
                walk.Dispose();
                walk = null;
                returningToSurvey = false;
            }
            if (siteSearch != null)
            {
                if (player.currentOrder != null)
                    throw new ForeignOrder("다른 이동 명령이 들어와 부지 조사를 정지했습니다.");
                nextTick = tick + 1;
                try { if(!TryConversion()) AdvanceSiteSurvey(); }
                catch (UnreachableWorksite)
                {
                    if (!surveyReturn.HasValue || !CanStartSurfaceOrder(player)) throw;
                    Vector3 prior = surveyReturn.Value;
                    PlanConstruction();
                    ReturnToSurvey(prior);
                }
                return;
            }
            nextTick = tick + 6;

            if (supplyExpansion != null)
            {
                AdvanceSupplyExpansion(tick);
                return;
            }
            if (pickupDepot != null)
            {
                try { pickupDepot.Tick(); }
                catch (SurfaceRouteUnavailable error)
                {
                    // A planned reserve is optional for this delivery. Keep any issued
                    // construction under its original owner for the campaign's route retry.
                    if (pickupDepot.savedWork != null || pickupDepot.waiting.Count != 0 || pickupDepot.built.Count != 0) throw;
                    foreach (var source in pickupDepot.sources) depotRetry[source.EntityId] = tick + 3600;
                    pickupDepot.Dispose();
                    pickupDepot = null;
                    Status = summary + "\n보관함 건설 위치가 막혀 다른 재고와 벨트 수거 경로 재계산 · " + error.Message;
                    return;
                }
                Status = summary + "\n" + pickupDepot.Status;
                if (pickupDepot.Complete)
                {
                    pickupDepot.Dispose();
                    pickupDepot = null;
                    FactoryStock.BeforePickup(factory,"depot");
                    if (recipe != null && !standalone && nextStep == 0 && construction != null) RefreshBeforePlacement();
                }
                return;
            }
            if (mineBuilder != null)
            {
                try { mineBuilder.Tick(); }
                catch (ProductionSiteUnavailable error)
                {
                    bool reconnecting = minePlan != null && minePlan.ExistingMiner > 0;
                    if (!fuelMine && !reconnecting && !(error is RejectedMineSite)) throw;
                    if (reconnecting)
                    {
                        mineOutletRetry[mineItem] = tick + 3600;
                        outletPause[mineItem] = tick + 3600;
                    }
                    if (error is RejectedMineSite) { fuelMineAttempted = false; nextFuelSurvey = tick + 60; }
                    Debug.Log("DSP Layout Planner mine: " + error.Message);
                    mineBuilder.Dispose();
                    mineBuilder = null;
                    minePlan = null;
                    fuelMine = false;
                    return;
                }
                Status = childCaption.Join(summary,"\n자동 채굴 설비 · ",mineBuilder.Status);
                if (mineBuilder.Complete)
                {
                    // A newly commissioned ore box already has a proven first receipt.
                    // Refresh its topology before reserving another miner for this load.
                    if (mineBuilder.stockBox != null) FactoryStock.Changed(factory);
                    BuildPreview mineTail = minePlan == null ? null : minePlan.Tail;
                    SurfaceOutlet outlet = null;
                    if (mineTail != null)
                    {
                        outlet = new SurfaceOutlet(mineBuilder.GetBuiltEntity(mineTail), mineItem, mineTail.item.ID, mineTail.lpos, minePlan.PerMinute, new int[0], surveyedProduction: true);
                        FactoryStock.Add(factory, new[] { outlet });
                        FactoryStock.Changed(factory);
                    }
                    mineBuilder.Dispose();
                    mineBuilder = null;
                    minePlan = null;
                    // Finish the reserve which ordered this mine before building a second reserve
                    // that needs the same construction supplies. Its live output remains registered.
                    if (outlet != null && !(AutomationActor.IsCompanion && (fuelMine || StudyFinished || MallStock.ReservePresent(factory,outlet))) &&
                        (!standalone || stockBox == null) && MallStock.NeedsDepot(factory, mineItem))
                    {
                        var known = FactoryStock.In(factory);
                        var oreBox = MallStock.In(factory).FirstOrDefault(b => b.Item == mineItem && b.Exports == 0);
                        // A new box cannot consume its own reserved outlet
                        // to produce its installation kit during an expedition.
                        bool carried = miningOnly || ExpeditionEquipment && RemoteIndustry.Current!=null;
                        mineBuilder = MallStock.PlanBox(player, mineItem, new[] { outlet }, known, destination: oreBox, carriedOnly: carried);
                        if (mineBuilder == null && oreBox != null)
                            mineBuilder = MallStock.PlanBox(player, mineItem, new[] { outlet }, known, carriedOnly: carried);
                        if (mineBuilder!=null && carried) mineBuilder.ExpeditionEquipment=ExpeditionEquipment;
                    }
                    fuelMine = fuelMine && mineBuilder != null;
                    RefreshBeforePlacement();
                }
                return;
            }
            if (refill != null)
            {
                try { refill.Tick(); }
                catch (ProductionSiteUnavailable)
                {
                    if (refillOutlet == null) throw;
                    FactoryStock.MarkStalled(factory, refillOutlet);
                    refill.Dispose();
                    refill = null;
                    refillOutlet = null;
                    pickupProgress.Reset();
                    return;
                }
                Status = childCaption.Join(summary,"\n",refill.Status);
                if (refill.Complete)
                {
                    refill.Dispose();
                    refill = null;
                    if (refillOutlet == null && stockBox != null)
                        firstStockDeadline = BootstrapPolicy.RefillDeadline(tick, stockRate);
                    if (refillOutlet != null) FactoryStock.Collected(factory,refillOutlet.EntityId);
                    refillOutlet = null;
                    pickupProgress.Reset();
                }
                return;
            }
            if (fabrication != null && researchOnly && researchLab != null && activeResearch != null &&
                history.currentTech == activeResearch.ID && walk == null && order == null && tick >= nextMixedLabPickup &&
                fabrication.CanPauseForDelivery && CanStartSurfaceOrder(player))
            {
                nextMixedLabPickup = tick + 60;
                var balance = history.TechState(activeResearch.ID);
                long remaining = DysonForecast.HashesRemaining(activeResearch, balance);
                var cargo = researchLab.MixedDelivery(player,activeResearch,remaining);
                if (cargo != null && DeliverMixedLabCargo(cargo,tick)) return;
            }
            // The child retains all of its prebuilds and progress while the parent's
            // own lab-delivery walk is being advanced by the normal walk handler below.
            if (fabrication != null && (walk == null || walk != mixedLabWalk && roadFuel.Destination==0) && !ValidDelivery())
            {
                try
                {
                    fabrication.Tick();
                    Status = childCaption.Join(summary,"\n중간재·설비 생산망 · ",fabrication.Status);
                    if (fabrication.Complete)
                        CloseFabrication();
                }
                catch (ProductionSiteUnavailable error)
                {
                    if (RecoverKitChemistry(error)) return;
                    if(optionalFabricationItem>0 && fabrication.PreserveBlockedWorkshop(optionalFabricationItem))
                    {
                        deferredFactoryStock.Add(optionalFabricationItem);
                        CloseFabrication();
                        Status=summary+"\n"+error.Message+" · 설치한 설비와 투입분 보존, 남은 주문 우회";
                        return;
                    }
                    if (optionalFabricationItem == 0 || fabrication.HasCommittedConstruction)
                        throw;
                    if(fabrication.FinishKitFirst(error))
                    {
                        if(error.NoPoweredDepot)
                            UnityEngine.Debug.Log("DSP Layout Planner site search: kit queued item="+
                                optionalFabricationItem+" inputs="+error.SurveyInputs+" connected="+
                                error.SurveyConnections+" tick="+GameMain.gameTick);
                        deferredFactoryStock.Add(optionalFabricationItem);
                        Status=summary+"\n"+LayoutPlanner.ItemName(optionalFabricationItem)+
                            " 착공분 먼저 확보 · 부품 자동화는 다음 작업에 예약";
                    }
                    else DeferFactoryStock(optionalFabricationItem, optionalFabricationRate, error);
                    CloseFabrication();
                }
                return;
            }
            if(expeditionReserve<=0)
            {
                if(!gatheringFuel && walk!=null && order==null && walk.FuelFirst(tick,this,ref roadFuel))
                {
                    if(enRouteMaker!=0 && walkingToOutput==enRouteMaker) enRouteSince++;
                    if(miningAfterWalk!=null) harvestWalkDeadline=tick+HarvestWalkAllowance(
                        Vector3.Distance(player.position,miningAfterWalk.target));
                    return;
                }
                if(walk!=null || !gatheringFuel && waiting.Count!=0) roadFuel.Visit(player,this,null,tick,ref walk,false);
                else if(!gatheringFuel && order==null && player.mecha.forge!=null && player.mecha.forge.tasks!=null &&
                    player.mecha.forge.tasks.Count!=0 &&
                    roadFuel.SelectFuel(player,this,null,tick,ref walk,true,null,true))
                {
                    walkingToBox=roadFuel.Destination;
                    return;
                }
            }
            if (order == null)
                ReplenishFuel();

            if (walk != null)
            {
                bool moving;
                try
                {
                    { long costAt=PlanCost.Start(); moving=walk.Advance(tick); PlanCost.End("walk",costAt); }
                    int pickupId=walkingToBox>0 ? walkingToBox : walkingToOutput;
                    if(moving && pickupId>0 && AutomationActor.IsCompanion &&
                        player.movementState==EMovementState.Walk && !walk.LookingForRoute && !walk.Travelling)
                    {
                        var p=player.position;
                        if(pickupApproach.Stalled(pickupId,tick,p.x,p.y,p.z))
                            throw new SurfaceRouteUnavailable("수거 지점 접근 정체 · 다른 재고 확인 중");
                    }
                    else if(!moving || pickupId<=0) pickupApproach=default(WalkRouting.ApproachProgress);
                }
                catch (ProductionSiteUnavailable)
                {
                    benchBound=null; benchBill=null;
                    if(roadFuel.Destination!=0) roadFuel.EndFuelLeg(tick);
                    if (nearApproach != null)
                    {
                        // The close stand is a drone-time optimization. Keep the paid group
                        // and use the legal drone range after its jump and detours fail.
                        unreachableNearApproach = nearApproach;
                        nearApproach = null;
                        walk.Dispose();
                        walk = null;
                        Status = summary + "\n가까운 설치 지점이 막혀 드론이 닿는 다른 위치 확인 중";
                        return;
                    }
                    int pickup = walkingToBox > 0 ? walkingToBox : walkingToOutput;
                    pickupApproach=default(WalkRouting.ApproachProgress);
                    if (pickup <= 0 && DelayLabDelivery(tick)) return;
                    if (pickup <= 0) throw;
                    var entity = factory.entityPool[pickup];
                    blockedPickups.GetOrCreateValue(factory)[pickup] = new BlockedPickup {
                        Proto = entity.protoId, Position = entity.pos, From = player.position, Tick = tick
                    };
                    collectingMine = walkingToBox = walkingToOutput = 0;
                    pickupProgress.Reset();
                    walk.Dispose();
                    walk = null;
                    fuelDepot = null;
                    Status = summary + "\n도달하지 못한 수거처를 제외하고 다른 재고·접근 경로 계산 중";
                    return;
                }
                if (moving)
                {
                    // Route planning can resume every tick while stationary.
                    // Leave normal movement and construction at their usual cadence.
                    if (walk.LookingForRoute) nextTick = tick + 1;
                    if (miningAfterWalk != null && miningAfterWalk.objType == EObjectType.Vein)
                    {
                        float distance = Vector3.Distance(player.position, miningAfterWalk.target);
                        if (distance + 0.5f < closestHarvestDistance)
                        {
                            closestHarvestDistance = distance;
                            harvestWalkDeadline = tick + HarvestWalkAllowance(distance);
                        }
                        if (tick >= harvestWalkDeadline)
                        {
                            RejectHarvestStand(miningAfterWalk);
                            walk.Dispose();
                            walk = null;
                            miningAfterWalk = null;
                            harvestItem = 0;
                            Status = summary + "\n막힌 접근 지점을 제외하고 광맥 경로 재계산 중";
                            return;
                        }
                    }
                    if (walk.RecoveryStatus != null)
                    {
                        if(walk.Travelling && AutomationActor.IsCompanion) walk.DescribeHop(Status);
                        Status = walk.RecoveryStatus;
                    }
                    else if(craftPickup!=null && craftPickup.Dock==null && craft!=null &&
                        !player.mecha.forge.tasks.Contains(craft) && Status!=null && Status.Contains("제작과 병행해 "))
                        Status=summary+"\n"+LayoutPlanner.ItemName(craftPickup.Item)+" 수거하러 이동 중 · 기체 제작 종료";
                    return;
                }
                walk.Dispose();
                walk = null;
                nearApproach = null;
                if(roadFuel.Destination!=0)
                {
                    roadFuel.EndFuelLeg(tick);
                    roadFuel.Visit(player,this,null,tick,ref walk,false);
                }
                walkingToBox = walkingToOutput = 0;
                if (miningAfterWalk != null)
                {
                    OrderNode pending = miningAfterWalk;
                    miningAfterWalk = null;
                    bool present = pending.objType == EObjectType.Vein
                        ? factory.veinPool[pending.objId].id == pending.objId && factory.veinPool[pending.objId].amount > 0
                        : factory.vegePool[pending.objId].id == pending.objId;
                    if (present)
                    {
                        if (harvestItem != 0)
                            startHarvestCount = lastHarvestCount = player.package.GetItemCount(harvestItem);
                        closestHarvestDistance = Vector3.Distance(player.position, pending.target);
                        StartOrder(pending, tick + miningTicks, miningStatus);
                        return;
                    }
                    harvestItem = 0;
                }
            }

            if (order != null && WaitForOrder(tick))
                return;
            if (player.currentOrder != null)
                throw new ForeignOrder("다른 이동 명령이 들어와 자동 건설을 정지했습니다.");
            if(waiting.Count==0 && !gatheringFuel && expeditionReserve<=0 &&
                (benchBound!=null || workshopOrder!=null || BlockKit!=null) &&
                roadFuel.Visit(player,this,null,tick,ref walk,true))
            {
                walkingToBox=roadFuel.Destination;
                return;
            }
            if (workshopOrder != null) { RunWorkshop(tick); return; }
            if (waiting.Count == 0 && benchBound==null && TryGatherFuel(tick))
                return;
            if (steps == null)
            {
                if (AdvanceStartupResearch(tick))
                {
                    if (researchOnly)
                    {
                        Status = summary + " 연구 완료";
                        Complete = true;
                    }
                    else if(recipe==null || !LocalStudyLot || !packedInputs.Any(OffworldIngot) ||
                        !ReplenishPackedMetal(recipe,0,FactoryStock.In(factory),new Dictionary<int,int>()))
                        PlanConstruction();
                }
                return;
            }
            AdvanceMineBill();
            if (!suppliesReady)
            {
                if (LocalStudyLot && stockBill != null && packedInputs.Any(item => stockBill.ContainsKey(item) &&
                    StudyStock(item) < stockBill[item]))
                    throw new ProductionSiteUnavailable("첫 연구분에 배정한 재고가 바뀌어 남은 공정을 다시 계산합니다.");
                if (!StockOnly && reclaimedBuilding == null && !standalone && expansionBudget == null)
                    reclaimedBuilding = LegacyCleanup.ForConstruction(player, bill, steps, productId);
                if (reclaimedBuilding != null)
                {
                    reclaimedBuilding.Tick();
                    Status = reclaimedBuilding.Status;
                    if (reclaimedBuilding.Complete) { reclaimedBuilding.Dispose(); reclaimedBuilding = null; }
                    return;
                }
                // A workshop for a missing building may force a new site. Its
                // replacement can connect a belt where the first plan needed
                // a shuttle. Leave the paid upstream batch on that line until
                // the construction kit is in hand (GreenFrontier).
                if (LocalStudyLot && StudyTransfers != null && !continuous && nextStep == 0 &&
                    stockBill != null && stockFeeders.Any(f => f.Upstream != null && f.Outstanding > 0) &&
                    bill.Any(part => RemoteIndustry.Spendable(player,part.Key) < part.Value))
                {
                    PrepareSupplies(bill, tick);
                    return;
                }
                long supplyAt=System.Diagnostics.Stopwatch.GetTimestamp();
                int beforeFuel=FuelTrip==null ? 0 : player.package.GetItemCount(1802);
                { long costAt=PlanCost.Start(); suppliesReady = PrepareSupplies(SupplyBill, tick); PlanCost.End("supplies",costAt); }
                if(FuelTrip!=null && player.package.GetItemCount(1802)>beforeFuel)
                    Debug.Log("DSP Layout Planner site search: fuel last item=1802 n="+
                        (player.package.GetItemCount(1802)-beforeFuel)+" free="+StudyCargo.FreeSlots(player.package));
                if(BlockKit!=null) BlockKit.TraceDetail(".supplies",supplyAt);
                // The kit may have required new factories inside the quoted
                // footprint. Validate the whole job before paying for a pole.
                if (suppliesReady && RecheckUnpaidLayout && nextStep == 0 && !HasCommittedConstruction)
                    pendingClearance = steps.SelectMany(group => group).ToArray();
                if (suppliesReady && PlannedRoundTripTicks>0) LoadDepartureReserve();
                return;
            }

            if (RodStore>0 && !DeliverRodInputs(tick)) return;
            if(coast!=null && PrepareCoast(tick)) return;
            if (waiting.Count > 0)
            {
                if (savedWork != null && savedWork.OverlapsBuiltEntity)
                    throw new ProductionSiteUnavailable("이미 예약한 위치에 다른 설비가 있어 완공을 보류했습니다.");
                if (ReturnToWave(tick)) return;
                if (tick>=deadline && savedWork!=null && savedWork.ByCompanion &&
                    waiting.Any(p=>!ConstructionRecovery.Matches(factory,-p.Key,p.Value)))
                    throw RetireEditedWave();
                if (tick >= deadline)
                    throw new InvalidOperationException("드론이 건설 예약을 끝내지 못했습니다. 드론과 기체 에너지를 확인하세요.");
                if (lastDispatchLookahead != nextStep)
                {
                    lastDispatchLookahead = nextStep;
                    NearestReadyBelt();
                    if (nextStep < steps.Length && player.package.GetItemCount(steps[nextStep][0].item.ID) >= steps[nextStep].Length)
                        ApproachBeltOrWind(steps[nextStep], true);
                }
                return;
            }
            if (YellowOutlet!=null && !SelectYellowOre(tick)) return;
            if (BlockKit==null && nextStep < steps.Length && steps[nextStep][0].desc.isPowerConsumer && !IsExternalFuelArm(steps[nextStep][0]))
                foreach (var arm in built.Keys.Where(IsExternalFuelArm))
                {
                    int generator;
                    if (built.TryGetValue(arm.output, out generator) && AwaitFirstFuel(arm.output, generator, tick)) return;
                }
            if (nextStep == steps.Length)
            {
                if (relayDestination != null && !DeliverRelay(tick))
                    return;
                if(reissued>0 && savedWork!=null && savedWork.Issued.All(v=>v) &&
                    !ConstructionRecovery.Rejoin(factory,savedWork,true)) throw RetireEditedWave();
                VerifyLinks();
                if (GravityRouting && recipe.ID==104) CheckColliderInputs();
                if (savedWork!=null && savedWork.ByCompanion && savedWork.Issued.All(v=>v) &&
                    !ConstructionRecovery.RequiredConnections(factory,savedWork)) throw RetireEditedWave();
                if (ColdGenerator.id > 0)
            {
                if (!SameColdGenerator()) throw new ProductionSiteUnavailable("연료를 공급할 기존 발전소가 바뀌었습니다.");
                var gen = factory.powerSystem.genPool[ColdGenerator.powerGenId];
                if (AwaitGeneratorFuel(ColdGenerator.protoId, ColdGenerator.id, gen, ColdFuel, true, tick)) return;
            }
            // A station feeds a block's generators, and it starts after them.
            if (BlockKit==null && built.Keys.Any(p => ThermalFuelBudget.FuelFor(p.item.ID) > 0))
                {
                    foreach (var plant in built.Where(kv => ThermalFuelBudget.FuelFor(kv.Key.item.ID) > 0))
                        if (AwaitFirstFuel(plant.Key, plant.Value, tick)) return;
                    FactoryStock.Changed(factory);
                }
                if (built.Count > 0)
                {
                    var power = BlockKit!=null ? BlockKit.QuotedGrid() :
                        FuelConstruction && Scoped ? SurfacePower.Starter(planet,history) :
                        new SurfacePower(planet, history, stockedStudy: StockedStudyPower);
                    if (Scoped) power.Phase = Phase;
                    var consumers = PassiveExportStation == null ? built.Values.AsEnumerable() :
                        built.Where(entry => entry.Key != PassiveExportStation).Select(entry => entry.Value);
                    int shortfall = power.FirstShortfall(consumers, minimumPower);
                    if (powerRepair != null && (shortfall <= 0 || factory.entityPool[powerRepair.Entity].id != powerRepair.Entity)) powerRepair = null;
                    if (shortfall <= 0) { darkLooks = 0; receiverWait=-1; }
                    else
                    {
                        if (powerRepair == null)
                        {
                            // Nothing was built since the last search of this grid.
                            if (shortfall == darkConsumer && factory.entityCount == darkEntities)
                            {
                                var blocked=DarkRow(shortfall,tick);
                                if(WaitForReceiver(tick)) return;
                                throw blocked;
                            }
                            powerRepair = new SurfacePower.RepairSearch(power, shortfall, standingPoint, player.mecha.buildArea - 2f, minimumPower);
                        }
                        if (!powerRepair.Advance())
                        {
                            nextTick = tick + 30;
                            Status = summary + "\n전력이 모자라 발전·송전 설비 자리를 찾는 중";
                            return;
                        }
                        var supplement = powerRepair.Parts;
                        shortfall = powerRepair.Entity;
                        powerRepair = null;
                        if (supplement == null)
                        {
                            darkConsumer = shortfall;
                            darkEntities = factory.entityCount;
                            var blocked=DarkRow(shortfall,tick);
                            if(WaitForReceiver(tick)) return;
                            throw blocked;
                        }
                        darkLooks = 0;
                        steps = steps.Concat(Schedule(supplement)).ToArray();
                        pendingClearance = supplement;
                        SetConstructionBill(supplement);
                        suppliesReady = false;
                        Status = summary + "\n실제 전력망 부하에 맞춰 발전·송전 설비 추가 중";
                        return;
                    }
                }
                commissioningEquipment=EquipmentReceipt;
                if (ExtendWorkshopInlet()) return;
                if (!FillStockFeeders()) return;
                if (stockBox != null)
                {
                    int storage = factory.entityPool[GetBuilt(stockBox)].storageId;
                    if (EquipmentReceipt && storage>0 &&
                        !ConfirmEquipmentReceipt(factory.factoryStorage.storagePool[storage],tick)) return;
                    if (storage <= 0 || !FactoryStock.ReceivedSince(factory,factory.factoryStorage.storagePool[storage],stockItem,receiptSince))
                    {
                        if (waitingReceipt==0 && Scoped && savedWork!=null && savedWork.ByCompanion)
                        {
                            // The live construction ledger still owns the entire paid
                            // wave until a sorter has actually delivered to storage.
                            waitingReceipt=tick;
                            Debug.Log("DSP Layout Planner site search: depot park tick="+tick+
                                " item="+stockItem+" box="+GetBuilt(stockBox));
                        }
                        if (firstStockDeadline == 0)
                        {
                            firstStockDeadline = BootstrapPolicy.RefillDeadline(tick, stockRate);
                            if (GravityRouting) firstStockDeadline=Math.Max(firstStockDeadline,tick+36000);
                            // Everything stands and is paid. Long belts need up to three minutes.
                            if (AutomationActor.IsCompanion) firstStockDeadline=Math.Max(firstStockDeadline,tick+10800);
                            if (LocalStudyLot && stockItem == PhotonSupply.White)
                                firstStockDeadline = Math.Max(firstStockDeadline,tick + PhotonSupply.PairWindow(stockRate));
                        }
                        if (outputRelays.Length > 0)
                        {
                            refill = PendingStockRelay(player, planet, outputRelays, tick);
                            if (refill != null) { Status = summary + "\n첫 생산에 필요한 공급 창고 보충 중"; return; }
                        }
                        if (tick >= firstStockDeadline)
                        {
                            long flight = awaitingFirstShip ? 0 : FactoryStock.Freight(factory).FirstShipmentTicks(GetBuilt(stockBox), stockItem);
                            if (flight <= 0) throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(stockItem) + " 전용 보관함의 첫 입고를 확인하지 못했습니다.");
                            firstStockDeadline = BootstrapPolicy.RefillDeadline(tick + flight, stockRate);
                            awaitingFirstShip = true;
                        }
                        Status = summary + (awaitingFirstShip ? "\n수송선 첫 화물 하역·창고 입고 확인 중" : "\n분류기에서 보관함으로 첫 물품이 들어오는지 확인 중");
                        return;
                    }
                    if (waitingReceipt!=0)
                    {
                        Debug.Log("DSP Layout Planner site search: depot resume tick="+tick+" since="+waitingReceipt+
                            " item="+stockItem+" box="+GetBuilt(stockBox));
                        waitingReceipt=0;
                    }
                }
                if (boxLinks.Length != 0) FactoryStock.Changed(factory);
                if (inletArm != null && !InletDelivering(tick)) return;
                if (standalone)
                    Status = summary + (built.Count > 0 ? "\n건설 완료" : "\n자재 확보 완료");
                else
                    Status = summary + (suppliedLanes == inputLanes ? "\n건설·채굴 연결·전력 검증 완료." :
                        "\n건설·전력 검증 완료. 자체 공급원이 없는 투입 벨트가 있습니다.");
                Complete = true;
                if (AutomationActor.IsCompanion && longInletCells>0) CompanionNews.Tell("belt.long.done",productId,longInletCells);
                if (longInletCells>0)
                    Debug.Log("DSP Layout Planner site search: long inlet laid item="+productId+
                        " cells="+longInletCells+" elapsed="+(tick-longInletStart)+" ticks");
                if (Scoped || Phase == null && AtHome(factory)) FactoryStock.RecordOwned(factory, savedWork, MatrixProduction);
                if(firstReceipt!=null && firstReceipt.Line.Inputs.Count>0)
                    FactoryStock.RememberLot(factory,firstReceipt.Line.Output.entityId,firstReceipt.Line.Product);
                if(RemoteIndustry.Current!=null) RemoteIndustry.Current.Wind.Record(factory,savedWork);
                if(conversion!=null && stockBox!=null)
                    conversion.Received(factory.factoryStorage.storagePool[factory.entityPool[GetBuilt(stockBox)].storageId]);
                if(!continuous && stockFeeders!=null && stockFeeders.Count>0 && stockFeeders.All(p=>p.Upstream==null && !p.Refill) &&
                    RemoteIndustry.Current!=null) RemoteIndustry.Current.Workshops.Record(factory,savedWork);
                if (ChargeItem == 0) ConstructionRecovery.Finished(game, savedWork);
                if (!standalone && suppliedLanes == inputLanes && !requireInputs)
                    FactoryStock.Add(factory, GetOutlets());
                return;
            }
            NearestReadyBelt();
            long approachAt=System.Diagnostics.Stopwatch.GetTimestamp();
            BuildPreview[] parts = steps[nextStep];
            // Research and supply trips can spend items after the original construction bill was funded.
            int paymentItem = parts[0].item.ID;
            if(EnemyGround.Active && AutomationActor.IsCompanion && CompanionConstruction.Unsafe(factory,parts))
                throw new ProductionSiteUnavailable(EnemyGround.Refusal);
            int payment = PaymentRequired(paymentItem, parts.Length);
            bool atLocker=lockerDepot!=null && parts.Length==1 && parts[0]==newLocker;
            if (!atLocker && player.package.GetItemCount(paymentItem) < payment)
            {
                if (paymentItem==2203 && windBatch && LocalWindBank())
                    payment=Math.Min(WindLot,steps.Length-nextStep);
                PrepareSupplies(new Dictionary<int, int> { { paymentItem, payment } }, tick);
                return;
            }
            float reach = player.mecha.buildArea - 1f;
            Vector3 here = player.position;
            Func<Vector3, bool> canBuild = point => ConstructionWorksite.CanBuild(point, parts, reach);
            if (ApproachBeltOrWind(parts, false)) return;
            bool choosingStand=routedGroup!=parts;
            if (choosingStand)
            {
                routedGroup = parts;
                var choice = ConstructionWorksite.Find(player, steps, nextStep, standingPoint);
                if(BlockKit!=null) BlockKit.TraceDetail(".worksite",approachAt);
                if (choice != null && choice.Path != null && ((choice.Position - here).sqrMagnitude > 6.25f || !canBuild(here)))
                {
                    walk = SurfaceWalk.ToWorksite(player, choice, parts[parts.Length / 2].lpos, canBuild);
                    Status = summary + string.Format("\n건설 위치로 이동 · 예상 보행 {0:0.#}초 · 드론 작업·복귀 {1:0.#}초",
                        choice.WalkSeconds, choice.DroneSeconds);
                    return;
                }
            }
            if (!canBuild(here))
            {
                var center = parts[parts.Length / 2].lpos;
                Vector3 stand = standingPoint, ground;
                if ((here - stand).sqrMagnitude <= 6.25f || !canBuild(stand) || !SurfaceGround.TryStand(planet, stand, out ground))
                {
                    var map = SurfaceGround.Map(planet, here);
                    float distance;
                    if (!map.TryApproach(center, Math.Min(8, reach * 0.5f), out stand, out distance,
                        point => canBuild(point) && (point - here).sqrMagnitude > 6.25f))
                    {
                        var worksite = map.FindWorkArea(center, reach, canBuild);
                        if (worksite == null)
                        {
                            walk = ConstructionWorksite.ReachByFlight(player,parts,reach);
                            if (walk == null)
                                throw new UnreachableWorksite("남은 건설 자재를 드론 사거리 안에서 설치할 작업 위치를 찾지 못했습니다.");
                            Status = summary + "\n도보로 닿지 않는 건설 위치까지 비행 중";
                            return;
                        }
                        stand = worksite.Points[worksite.Points.Length - 1];
                    }
                }
                walk = SurfaceWalk.Begin(player, stand, canBuild, center);
                if(BlockKit!=null) BlockKit.TraceDetail(".approach",approachAt);
                Status = summary + "\n부지로 이동 중";
                return;
            }
            if (player.controller.speed > 0.8f)
                return;
            // routedGroup already holds the choice. Resume once, before any
            // payment checks or temporary preview edits, if finding it was slow.
            if(choosingStand && BlockKit!=null && !ConstructionWorksite.WorkClose(parts[0]) &&
                System.Diagnostics.Stopwatch.GetTimestamp()-approachAt>=System.Diagnostics.Stopwatch.Frequency/500 &&
                PlayerStock.SliceHome(factory))
            {
                BlockKit.TraceDetail(".validate.stand",approachAt);
                return;
            }
            if (YieldToExistingReserve(tick,true)) return;
            long validationAt=System.Diagnostics.Stopwatch.GetTimestamp();

            // Making the building kit (or collecting offworld ore) can take
            // long enough for another factory to occupy the quoted site.
            // Requote this unpaid stage only. Dropping the entire chain here
            // would release paid upstream deliveries that are still needed.
            if (AutomationActor.IsCompanion && recipe != null && !standalone && nextStep == 0 &&
                savedWork == null && built.Count == 0 && waiting.Count == 0 &&
                !LandingGround.Fits(factory, steps.SelectMany(group => group).ToArray()))
            {
                foreach (var node in steps.SelectMany(group=>group).Where(p=>p.desc.isPowerNode && (!p.desc.isPowerGen || p.desc.windForcedPower)))
                    if (!LandingGround.FacilityFits(factory,node.desc,node.lpos,node.lrot) && TryMoveUnpaidTower(node)) return;
                if (++changedSiteRetries > 2)
                    throw new ProductionSiteUnavailable("공장 착공 전에 부지가 반복해서 바뀌어 생산망을 재검토합니다.");
                RequoteSite();
                Status = LayoutPlanner.ItemName(productId) + " 착공 예정지에 다른 설비가 있어 부지 재탐색 중";
                return;
            }

            foreach (var source in plannedMines)
            {
                // A shared deposit can run out between payments. Requote a new site before
                // breaking ground. Once paid, keep the line if it still has a live supply.
                var live = MiningPlacement.LiveTargets(factory, source.parameters, source.paramCount, source.parameters, source.paramCount);
                if(source==parts[0] && !MiningPlacement.HasSockets(factory,live))
                    throw new RejectedMineSite(source,"광맥의 남은 채굴 자리 변경 · 새 공급선 부지 조사");
                if (live == null || live.Length == 0 || savedWork == null && live.Length < source.paramCount)
                    throw new RejectedMineSite(source, "건설 예정지의 광맥이 소진되어 새 채굴 부지를 조사합니다.");
                if (source == parts[0] && live.Length != source.paramCount)
                {
                    source.parameters = live;
                    source.paramCount = live.Length;
                }
            }
            if (nextStep == 0 && boxLinks.Length != 0)
            {
                FactoryStock.Changed(factory);
                var boxes=BlockKit!=null && TailArm==null && CheckDedicatedExport==null && boxLinks.Length>1 && PlayerStock.SliceHome(factory) ?
                    MallStock.In(factory) : null;
                foreach (var arm in boxLinks)
                    if (!BoxLinkAvailable(arm,boxes)) throw new BoxRouteUnavailable(arm.filterId, new[] { arm.inputObjId });
            }
            if(BlockKit!=null) BlockKit.TraceDetail(".validate.links",validationAt);
            validationAt=System.Diagnostics.Stopwatch.GetTimestamp();
            if(BlockKit!=null && BlockKit.Repairing)
            {
                foreach(var p in parts)
                {
                    if(p.input!=null && built.ContainsKey(p.input)) p.inputObjId=GetBuilt(p.input);
                    if(p.output!=null && built.ContainsKey(p.output)) p.outputObjId=GetBuilt(p.output);
                    if(p.input==null && p.inputObjId>0 && FactoryStock.Foreign(factory,p.inputObjId) ||
                        p.output==null && p.outputObjId>0 && FactoryStock.Foreign(factory,p.outputObjId))
                        throw new ProductionSiteUnavailable("연결할 설비가 바뀌었습니다.");
                }
                if(!parts[0].desc.isSpraycoster) ConstructionClearance.Require(factory,parts);
            }
            else if (parts[0].desc.isInserter)
                ResolveSorter(parts[0]);
            if (LabStack.IsUpper(parts[0]) && parts[0].input != null)
            {
                var upper = parts[0];
                bool unbound = upper.inputObjId == 0;
                upper.inputObjId = GetBuilt(upper.input);
                if (unbound && upper.recipeId > 0 && !LabStack.PlanMatrixExtension(factory, upper))
                    throw new ProductionSiteUnavailable("아래층 연구실의 생산 설정이나 연결 상태가 바뀌었습니다.");
            }
            if (parts[0].desc.isBelt && parts[0].input != null)
                parts[0].inputObjId = GetBuilt(parts[0].input);
            else if (parts[0].desc.isBelt && parts[0].inputObjId != 0 && (BlockKit==null || !BlockKit.Repairing))
            {
                if (stationBeltStart != null)
                {
                    int port = parts[0].inputFromSlot;
                    bool output;
                    int linked, otherSlot;
                    factory.ReadObjectConn(parts[0].inputObjId, port, out output, out linked, out otherSlot);
                    if (stationBeltStart.id <= 0 || stationBeltStart.entityId != parts[0].inputObjId ||
                        factory.transport.GetStationComponent(stationBeltStart.id) != stationBeltStart ||
                        port < 0 || port >= stationBeltStart.slots.Length || linked != 0 || stationBeltStart.slots[port].beltId != 0)
                        throw new ProductionSiteUnavailable("물류 기지에서 고른 벨트 포트가 바뀌었습니다.");
                }
                else if (existingMiner > 0 && parts[0].inputObjId == existingMiner)
                {
                    var e = factory.entityPool[existingMiner];
                    bool output; int linked, fromSlot;
                    factory.ReadObjectConn(existingMiner, parts[0].inputFromSlot, out output, out linked, out fromSlot);
                    if (!SurfaceSupply.MayAttach(factory,existingMiner) || e.id != existingMiner || e.minerId <= 0 || factory.factorySystem.minerPool[e.minerId].insertTarget != 0 || linked != 0)
                        throw new ProductionSiteUnavailable("기존 채굴기 출력 포트가 바뀌었습니다.");
                }
                else
                    VerifySourceBelt(parts[0].inputObjId);
            }
            BuildPreview tail = parts[parts.Length - 1];
            if (LocalPortReady!=null && !LocalPortReady())
                throw new ProductionSiteUnavailable("Local logistics connection changed");
            if (ReturnStation!=null && (ReturnTail==null || ReturnTail.outputObjId!=ReturnStation.entityId ||
                !SurfaceSupply.OpenReturn(factory,ReturnStation,ReturnTail.outputToSlot)))
                throw new ProductionSiteUnavailable("중수소 입고 포트가 변경되어 연결을 중단했습니다.");
            if (tail.desc.isBelt && tail.output != null && BeltTerminal(tail.output.desc))
                tail.outputObjId = GetBuilt(tail.output);
            if(reissued>0 && tail.desc.isBelt && tail.output!=null && tail.output.desc.isBelt && built.ContainsKey(tail.output))
                tail.outputObjId=GetBuilt(tail.output);
            BuildPreview continuation = tail.desc.isBelt && tail.output != null && tail.output.desc.isBelt ? tail.output : null;
            BuildPreview upstream = parts[0].desc.isBelt && parts[0].input != null && parts[0].input.desc.isBelt ? parts[0].input : null;
            if (upstream != null)
            {
                bool output; int linked, slot;
                factory.ReadObjectConn(parts[0].inputObjId, parts[0].inputFromSlot, out output, out linked, out slot);
                if (linked != 0) throw new ProductionSiteUnavailable("이미 건설한 장거리 벨트 구간의 출구가 사용 중입니다.");
                parts[0].input = null;
            }
            if (continuation != null) tail.output = null;
            if (continuation != null && ShiftJoint(parts,continuation,tick))
            {
                tail.output = continuation;
                if (upstream != null) parts[0].input = upstream;
                return;
            }
            if (ColdGenerator.id > 0 && !SameColdGenerator())
                throw new ProductionSiteUnavailable("연료를 공급할 기존 발전소가 바뀌었습니다.");
            if (SupportRequest != null && (!SupportRequest.Matches(factory) ||
                nextStep == 0 && !SupportRequest.StillNeeded(factory)))
                throw new ProductionSiteUnavailable("지원할 설비의 상태가 바뀌었습니다.");
            try
            {
                if(BlockKit!=null) BlockKit.TraceDetail(".validate.group",validationAt);
                if(BlockKit!=null) BlockKit.TraceDetail(".validate",approachAt);
                long placeAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if(atLocker) construction.PlaceLocker(parts,lockerDepot,lockerStore);
                else if(parts[0].desc.isSpraycoster) ConstructionClearance.PlaceSpray(player,factory,parts);
                else
                {
                    try { construction.Place(parts); }
                    catch(ProductionSiteUnavailable refused)
                    {
                        LandingGround.Refuse(factory,parts);
                        if(AutomationActor.IsCompanion && parts.Any(p=>p.condition==EBuildCondition.NeedGround)) refused.WaitExpired=true;
                        throw;
                    }
                }
                if(BlockKit!=null) BlockKit.TraceDetail(".native",placeAt);
                if(BlockKit!=null && nextStep==0) BlockKit.FirstPlace(this);
            }
            finally
            {
                if (upstream != null) parts[0].input = upstream;
                if (continuation != null) tail.output = continuation;
                bool resumable = ReturnStation==null && stationBeltStart == null && existingMiner == 0 && researchInlet == null && SupportRequest == null && destination == null &&
                    (stockFeeders == null || stockFeeders.Count == 0) && !sources.Any(o => o.Finite) &&
                    !steps.SelectMany(g => g).Any(p => p.desc.isStation || p.desc.isLab && p.recipeId == 0);
                savedWork = ConstructionRecovery.Track(factory, savedWork, steps, parts, standingPoint, summary, resumable, stockBox, stockItem, stockRate);
                if (savedWork != null) savedWork.MinimumPower = minimumPower;
                if(!resumingSavedWork) ConstructionRecovery.Purpose(savedWork,(MatrixProduction ? 1 : 0) |
                    (ProcessFeed ? 2 : 0) | (RodPower ? 4 : 0) | (IgnitionOnly ? 8 : 0) | (ImportHub ? 16 : 0));
                if (savedWork!=null && parts.Any(p=>p.condition==EBuildCondition.Failure)) savedWork.Resume=false;
                if (ChargeItem > 0 && savedWork != null)
                {
                    savedWork.ChargeItem = ChargeItem;
                    savedWork.ChargeGoal = ChargeGoal;
                    if (PreviousChargingWork != null)
                    {
                        ConstructionRecovery.Finished(game, PreviousChargingWork);
                        PreviousChargingWork = null;
                    }
                }
            }
            if (continuation != null)
            {
                continuation.input = tail;
                continuation.inputFromSlot = tail.outputFromSlot;
                continuation.inputToSlot = tail.outputToSlot;
            }
            foreach (BuildPreview part in parts)
                waiting.Add(-part.objId, part);
            waveReturns=0; waveResumed=false;
            nextStep++;
                if (Scoped)
            {
                Phase.Commit(this,productId);
                Phase.PaidProgress(productId,savedWork,parts);
            }
            deadline = tick + ConstructionTimeout + (long)Math.Ceiling(60 * ConstructionWorksite.BatchSeconds(player, parts));
            Status = summary + "\n건설 중 " + BuiltProgress();
        }

        private bool InletDelivering(long tick)
        {
            var storage = destination.Find(factory);
            if (storage == null) throw new ProductionSiteUnavailable("증설한 입고 분류기의 보관함이 바뀌었습니다.");
            int armId = GetBuilt(inletArm);
            var arm = factory.factorySystem.inserterPool[factory.entityPool[armId].inserterId];
            double required = standalone ? stockRate : target;
            if (firstStockDeadline == 0)
            {
                FactoryStock.Changed(factory);
                firstStockDeadline = BootstrapPolicy.RefillDeadline(tick, required);
            }
            int count, capacity;
            bool full = destination.StockpileRoom(factory, LDB.items.Select(destination.Item).StackSize, out count, out capacity) && count >= capacity;
            bool carrying = arm.itemId == destination.Item && arm.itemCount > 0;
            bool handedOver = sawInletCargo && !carrying;
            sawInletCargo |= carrying;
            var belt = inletArm.input;
            var feed = new SurfaceOutlet(GetBuilt(belt), destination.Item, belt.item.ID, belt.lpos, 0, new int[0]);
            double rate = FactoryStock.BoxInletRate(factory, armId);
            if (rate > 0 && rate + 0.0001 >= required && (full || handedOver ||
                storage.GetItemCount(destination.Item) > inletStartStock && (carrying || feed.HasCargo(factory)))) return true;
            if (tick >= firstStockDeadline) throw new ProductionSiteUnavailable("추가한 입고 분류기의 처리량 또는 실제 물품 도착을 확인하지 못했습니다.");
            Status = summary + "\n추가한 분류기에서 보관함 입고 확인 중";
            return false;
        }

        private void VerifySourceBelt(int entity)
        {
            SurfaceOutlet outlet = sources.FirstOrDefault(source => source.EntityId == entity);
            if (outlet == null)
                throw new ProductionSiteUnavailable("공급 계획에서 출력 벨트 #" + entity + "를 찾지 못했습니다.");
            string sourceName = LayoutPlanner.ItemName(outlet.ItemId) + " 출력 벨트 #" + entity;
            double reserved = FactoryStock.LoadBeside(factory, entity, RelievedInlet);
            int slot=recipe==null ? -1 : Array.IndexOf(recipe.Items,outlet.ItemId);
            int result=recipe==null ? -1 : Array.IndexOf(recipe.Results,productId);
            double draw=slot>=0 && result>=0 ? target*recipe.ItemCounts[slot]/recipe.ResultCounts[result] : 0;
            if (reserved>0 && (draw<=0 || outlet.FreeRate(reserved)+.0001<draw))
                throw new ProductionSiteUnavailable(sourceName + "에서 다른 운송 작업이 분당 " + reserved.ToString("0.##") + "개를 수거 중입니다.");
            if (!FactoryStock.Available(factory, outlet))
                throw new ProductionSiteUnavailable(sourceName + "의 연결·가동 또는 연료 공급 배정이 달라져 사용할 수 없습니다.");
            if (!outlet.Finite)
                return;
            int input = Array.IndexOf(recipe.Items, outlet.ItemId);
            int output = Array.IndexOf(recipe.Results, productId);
            long required = ProductionSimulation.CoProductForOutput(plannedQuantity, recipe.ResultCounts[output], recipe.ItemCounts[input]);
            if (outlet.Stored(factory) < required)
                throw new ProductionSiteUnavailable("생산 라인을 잇기 전에 저장 탱크의 재고가 필요한 수량보다 줄었습니다.");
        }

        private bool WaitForOrder(long tick)
        {
            if (order.objType == EObjectType.Vegetable && factory.vegePool[order.objId].id != order.objId)
            {
                CancelOwnOrder();
                ReplenishFuel();
                return false;
            }
            if (harvestItem != 0 && player.package.GetItemCount(harvestItem) >= harvestUntil)
            {
                harvests = 0;
                if (ContinueFuelHarvest(tick)) return true;
                CancelOwnOrder();
                ReplenishFuel();
                return false;
            }

            if (harvestItem != 0)
            {
                int count = player.package.GetItemCount(harvestItem);
                float distance = Vector3.Distance(player.position, order.target);
                if (count > lastHarvestCount || (!order.targetReached && distance + 0.5f < closestHarvestDistance))
                {
                    lastHarvestCount = count;
                    closestHarvestDistance = Math.Min(distance, closestHarvestDistance);
                    deadline = tick + 900;
                }
            }

            if (player.currentOrder != null && player.currentOrder != order)
                throw new ForeignOrder("이카루스 조작이 감지되어 자동 건설을 정지했습니다.");
            if (player.currentOrder == order && tick < deadline)
                return true;

            bool mining = order.objType == EObjectType.Vein;
            bool fuelPlant = order.objType == EObjectType.Vegetable;
            bool timedOut = tick >= deadline;
            Vector3 target = order.target;
            if (mining && harvestItem != 0 && player.package.GetItemCount(harvestItem) > startHarvestCount)
                harvests = 0;
            if (mining && timedOut)
            {
                RejectHarvestStand(order);
                Debug.Log("DSP Layout Planner mining stalled: vein=" + order.objId + ", arrived=" + order.targetReached +
                    ", remaining distance=" + Vector3.Distance(player.position, target).ToString("F1") +
                    ", energy=" + player.mecha.coreEnergy.ToString("F0"));
            }
            CancelOwnOrder();
            if (!mining && !fuelPlant && (timedOut || (player.position - target).sqrMagnitude > 6.25f))
                throw new InvalidOperationException("이카루스가 목표 지점에 도착하지 못했습니다.");
            if (mining && timedOut && player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.02 && player.mecha.reactorEnergy <= 0)
            {
                ReplenishFuel();
                if (TryGatherFuel(tick))
                    return true;
                throw new InvalidOperationException("기체 에너지가 부족해 채굴이 멈췄습니다.");
            }
            return false;
        }

        // Continue only the current coal order, capped at the chamber space
        // and a single replacement stack for fuel used while harvesting.
        private bool ContinueFuelHarvest(long tick)
        {
            if (fuelHarvestLeft <= 0 || !AutomationActor.IsCompanion || !gatheringFuel ||
                harvestItem != ThermalFuelBudget.Coal || player.currentOrder != order ||
                order.objType != EObjectType.Vein || order.objId <= 0 || order.objId >= factory.veinCursor) return false;
            var vein = factory.veinPool[order.objId];
            int mined = player.package.GetItemCount(harvestItem) - startHarvestCount;
            if (mined <= 0 || vein.id != order.objId || vein.productId != harvestItem) return false;
            fuelHarvestLeft -= mined;
            ReplenishFuel();
            var fuel = LDB.items.Select(harvestItem);
            int room = ReactorFuel.Room(player.mecha.reactorStorage, fuel);
            int batch = FuelBudget.CoalBatch(room, ReactorFuel.Room(player.package, fuel), vein.amount, fuelHarvestLeft);
            if (batch == 0) return false;
            startHarvestCount = lastHarvestCount = player.package.GetItemCount(harvestItem);
            harvestUntil = startHarvestCount + batch;
            deadline = tick + 900;
            Status = summary + "\n석탄 일괄 보급 · 현재 광맥에서 연료칸 보충 중 · 남은 공간 " + room + "개";
            return true;
        }

        private int FuelPickup(ItemProto fuel, int minimum, int available)
        {
            return ReactorFuel.PickupCount(player, fuel, minimum, available);
        }

        private int LoadFuelDepot(FuelDepot depot, int minimum)
        {
            var fuel = depot.Fuel;
            int loaded = LoadFuelBox(depot.Box, fuel, minimum);
            if (!AutomationActor.IsCompanion || !ReactorFuel.Routine(fuel.ID)) return loaded;
            // A different fuel can still top up a partly occupied slot even if
            // the first fuel no longer fits. Keep everything within pickup range.
            var chamber = player.mecha.reactorStorage;
            var fuels = ReactorFuel.Types().Where(p => ReactorFuel.Routine(p.ID) &&
                ReactorFuel.Room(chamber, p) > 0).ToDictionary(p => p.ID);
            if (fuels.Count == 0) return loaded;
            var here = player.position;
            var nearby = FuelDepot.Stores(factory).Where(b => b.Entity != depot.Box.Entity &&
                fuels.ContainsKey(b.Item) && (factory.entityPool[b.Entity].pos - here).sqrMagnitude <= 64)
                .OrderByDescending(b => b.Item == fuel.ID)
                .ThenByDescending(b => fuels[b.Item].HeatValue * (double)Math.Min(fuels[b.Item].StackSize,
                    Math.Max(0, b.PickupCount(factory) - FuelToKeepInBox(b.Item))));
            foreach (var box in nearby)
            {
                var other = fuels[box.Item];
                if (ReactorFuel.Room(chamber, other) > 0) loaded += LoadFuelBox(box, other, 0);
            }
            return loaded;
        }

        private int LoadFuelBox(MallStock.Box box, ItemProto fuel, int minimum)
        {
            var store = box.Find(factory);
            if (store == null || (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude > 64) return 0;
            int available = MallStock.LiveFuelCount(factory, box) - FuelToKeepInBox(fuel.ID);
            int loaded = ReactorFuel.LoadDepot(store, player.mecha.reactorStorage, fuel, FuelPickup(fuel, minimum, available));
            if ((loaded > 0 || expeditionReserve>0) && available-loaded >= fuel.StackSize)
                loaded += ReactorFuel.FillMixedChamber(player,store,fuel,available-loaded);
            return loaded;
        }

        private void ReplenishFuel()
        {
            Mecha mecha = player.mecha;
            double reserve = FuelReserve(mecha), work = FuelTarget(mecha);
            if (!gatheringFuel && !FuelBudget.NeedsSupply(reserve, work)) return;
            double target = Math.Max(expeditionReserve,FuelTripTarget(work));
            // A second warehouse may receive its first fuel while the
            // selected source is dry. Check within reach at the normal
            // interval without restarting a stop's deadline or detouring.
            bool waitingForFuel = AutomationActor.IsCompanion && gatheringFuel && walk == null &&
                waiting.Count == 0 && order == null && (topOff != null || fuelDepot != null && !fuelDepot.StockedOnly);
            if (GameMain.gameTick >= nextNearbyFuel &&
                (waitingForFuel || topOff == null && reserve < target && fuelDepot == null))
            {
                nextNearbyFuel = GameMain.gameTick + 120;
                var depot = FuelDepot.Find(player, Math.Max(1, target - reserve), false, true, box => ReactorFuel.Routine(box.Item) &&
                    (topOff == null || topOff.Entity != box.Entity) && (fuelDepot == null || fuelDepot.Box.Entity != box.Entity) &&
                    (AutomationActor.IsCompanion || box.Item != ThermalFuelBudget.Coal) &&
                    (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude <= 64, FuelToKeepInBox);
                if (depot != null)
                {
                    int moved=LoadFuelDepot(depot, depot.Units);
                    if (moved>0 && !waitingForFuel && walk==null && waiting.Count==0 && order==null && gatheringFuel)
                        AfterDepotPickup(GameMain.gameTick,depot);
                    if (moved>0 && topOff!=null && RemainingFuelRoom(topOff)==0) topOff=null;
                    reserve = FuelReserve(mecha);
                    if (!AutomationActor.IsCompanion && reserve >= target) return;
                }
            }
            foreach (var item in ReactorFuel.Types())
            {
                int id = item.ID;
                bool routine = ReactorFuel.Routine(id);
                if (!routine && !FuelBudget.Critical(reserve, work)) break;
                int free = player.package.GetItemCount(id) - ReservedFuelItem(id);
                if (free <= 0) continue;
                int count = FuelPickup(item, FuelBudget.Required((routine ? target : work / 2) - reserve, item.HeatValue), free);
                if (count <= 0)
                    continue;
                int loaded = ReactorFuel.Transfer(player.package, mecha.reactorStorage, id, count,
                    (remaining, inc) => player.TryAddItemToPackage(id, remaining, inc, true, 0, false));
                reserve += (double)loaded * item.HeatValue;
                if (reserve >= target && !AutomationActor.IsCompanion)
                    break;
            }
        }

        private bool TryGatherFuel(long tick)
        {
            if (ContinueFuelStop(tick)) return true;
            Mecha mecha = player.mecha;
            double work = FuelTarget(mecha), reserve = FuelReserve(mecha), target = Math.Max(expeditionReserve,FuelTripTarget(work));
            foreach (var f in ReactorFuel.Types())
                if (ReactorFuel.Routine(f.ID))
                    reserve += (double)f.HeatValue * Math.Max(0, player.package.GetItemCount(f.ID) - ReservedFuelItem(f.ID));
            bool expeditionShort=AutomationActor.IsCompanion && expeditionReserve>reserve;
            bool stockedOnly = fuelDepot != null && fuelDepot.StockedOnly;
            if (!stockedOnly && (reserve >= target || !expeditionShort && !gatheringFuel && !FuelBudget.NeedsSupply(reserve, work)) ||
                AutomationActor.IsCompanion && !ReactorFuel.Types().Any(f =>
                    ReactorFuel.Routine(f.ID) && ReactorFuel.Room(mecha.reactorStorage,f) > 0))
            {
                // A full chamber may still be below the departure estimate.
                // Let the worker replace the miner used by the fuel stop
                // without turning back each time walking burns one coal.
                // Ordinary low-energy refills and the launch check still run.
                if (expeditionShort && ExpeditionEquipment && PlannedRoundTripTicks > 0)
                    expeditionReserve = 0;
                gatheringFuel = false;
                fuelDepot = null;
                return false;
            }
            if (tick < nextFuelSurvey) return false;
            bool urgent = expeditionShort || FuelBudget.Critical(reserve, work);
            Vector3 position = player.position;
            // An ordinary job with little energy left must be able to leave a
            // depleted fuel stop. The rate can describe a fully reserved line.
            bool needReady=urgent && !expeditionShort && !stockedOnly && AutomationActor.IsCompanion;
            int emptyStop=0;
            if(needReady && fuelDepot!=null &&
                MallStock.LiveFuelCount(factory,fuelDepot.Box)<=FuelToKeepInBox(fuelDepot.Fuel.ID))
            {
                emptyStop=fuelDepot.Box.Entity;
                fuelDepot=null;
            }
            if (fuelDepot == null)
            {
                fuelDepot = FuelDepot.Find(player, target - reserve, urgent, true, box =>
                    ReactorFuel.Routine(box.Item) && !PickupBlocked(box.Entity,tick) &&
                    (!needReady || box.Entity!=emptyStop && box.FuelCount(factory)>FuelToKeepInBox(box.Item)),
                    FuelToKeepInBox);
                if (fuelDepot != null)
                {
                    fuelDepotDeadline = tick + BootstrapPolicy.RefillDeadline(0, fuelDepot.PerMinute > 0 ?
                        fuelDepot.PerMinute / Math.Max(1, fuelDepot.Units) : 1);
                    gatheringFuel = true;
                }
            }
            if (fuelDepot != null)
            {
                var depot = fuelDepot;
                var store = depot.Box.Find(factory);
                if (store != null && (factory.entityPool[depot.Box.Entity].pos - position).sqrMagnitude > 64)
                {
                    var targetBox = factory.entityPool[depot.Box.Entity].pos;
                    walk = depot.Path == null ? SurfaceWalk.BeginApproach(player, targetBox, 5f, 8f) :
                        new SurfaceWalk(player, depot.Path, targetBox, 5f, 8f);
                    depot.Path = null;
                    walkingToBox = depot.Box.Entity;
                    Status = summary + "\n" + LayoutPlanner.ItemName(depot.Fuel.ID) + " 보관함으로 연료 일괄 수거";
                    return true;
                }
                if (stockedOnly)
                {
                    // Stock and outgoing sorters may have changed on the way.
                    // Recheck the live surplus and depart even if it is gone.
                    fuelDepot = null;
                    if (store != null) LoadFuelDepot(depot, 0);
                    return false;
                }
                if (store != null)
                {
                    int units = Math.Min(FuelBudget.Required(target - reserve, depot.Fuel.HeatValue), ReactorFuel.Room(mecha.reactorStorage, depot.Fuel));
                    int stock = Math.Max(0, MallStock.LiveFuelCount(factory, depot.Box) - FuelToKeepInBox(depot.Fuel.ID));
                    if (AutomationActor.IsCompanion && !expeditionShort && stock < units)
                    {
                        // ReplenishFuel may already have taken this delivery, or the player
                        // may have emptied the box while we travelled. A reserve target is
                        // not an order to wait for another whole stack.
                        if (stock==0 && (!urgent || needReady))
                        {
                            fuelDepot=null;
                            gatheringFuel=false;
                            nextFuelSurvey=tick+300;
                            return false;
                        }
                        // Critical refills may wait for the first item. Once it arrives,
                        // StayForFuel measures real receipts and times out on a dry inlet.
                        units=Math.Min(units,Math.Max(1,stock));
                    }
                    if (units > 0 && stock < units && tick < fuelDepotDeadline && depot.PerMinute > 0)
                    {
                        if (urgent && stock > 0 && !depot.EmergencyLoaded)
                            depot.EmergencyLoaded = ReactorFuel.LoadDepot(store, mecha.reactorStorage, depot.Fuel,
                                Math.Min(stock, FuelBudget.Required(work - reserve, depot.Fuel.HeatValue))) > 0;
                        Status = summary + "\n" + LayoutPlanner.ItemName(depot.Fuel.ID) + " 연료 보관함 입고 대기 " + stock + "/" + units;
                        return true;
                    }
                    int loaded = LoadFuelDepot(depot, units);
                    if (loaded > 0)
                    {
                        fuelDepot = null;
                        AfterDepotPickup(tick,depot);
                        if (topOff != null) return true;
                        // A tiny emergency cache does not fund a long trip.
                        // Look for a working source before declaring it ready.
                        if (expeditionShort && FuelReserve(mecha)<expeditionReserve &&
                            ReactorFuel.Room(mecha.reactorStorage,depot.Fuel)>0)
                        {
                            Status=summary+"\n원정에 필요한 나머지 연료 확보 중";
                            return true;
                        }
                        gatheringFuel = false;
                        nextFuelSurvey = tick + 300;
                        Status = summary + "\n연료 " + loaded + "개 일괄 장전 · 건설 재개";
                        return false;
                    }
                }
                fuelDepot = null;
            }
            if (StockOnly || !urgent && !gatheringFuel)
            {
                nextFuelSurvey = tick + 300;
                return false;
            }
            gatheringFuel = true;
            SurfaceOutlet[] local = FactoryStock.In(factory);
            foreach (IGrouping<int, SurfaceOutlet> ready in local.Where(source => ReactorFuel.Routine(source.ItemId) &&
                source.HasCargo(factory)).GroupBy(source => source.ItemId)
                .OrderByDescending(group => LDB.items.Select(group.Key).HeatValue)
                .ThenBy(group => group.Min(source => (source.Position - position).sqrMagnitude)))
                if (CollectBatch(ready, ready.Key, tick, FuelBudget.Required(target - reserve, LDB.items.Select(ready.Key).HeatValue), true))
                    return true;
            VeinProto coal = LDB.veins.Select((int)EVeinType.Coal);
            int coalId = coal == null ? 0 : coal.MiningItem;
            ItemProto fuel = coal == null ? null : LDB.items.Select(coalId);
            if (fuel != null && ItemProto.kFuelAutoReplenishIds.Contains(coalId) &&
                (!AutomationActor.IsCompanion || ReactorFuel.Room(mecha.reactorStorage, fuel) > 0))
            {
                int needed = FuelBudget.FuelUnits(reserve, target, fuel.HeatValue, fuel.StackSize, 0);
                if (needed > 0)
                {
                    if (CollectBatch(local, coalId, tick, needed, true) || TryCollectFromMine(coalId, needed, tick, true))
                        return true;
                    ItemProto miner = UnlockedMiner();
                    if (miner != null && !buildingFirstMine && stockItem != coalId && !fuelMineAttempted && mecha.coreEnergy >= mecha.coreEnergyCap * 0.30 &&
                        !(NetworkKit && BlockKit.ShoppingWish))
                    {
                        fuelMineAttempted = true;
                        try
                        {
                            if (TryStartMine(coalId, needed))
                            {
                                fuelMine = true;
                                return true;
                            }
                        }
                        catch (ProductionSiteUnavailable error) { Debug.Log("DSP Layout Planner coal mine: " + error.Message); }
                    }
                    // The companion cannot refuel from the human inventory. A short
                    // detour beats waiting on passive regeneration during startup.
                    if ((miner == null || buildingFirstMine || urgent) &&
                        BeginHarvest(coalId, needed, tick, urgent && AutomationActor.IsCompanion ? 140f : 28f, true))
                        return true;
                }
            }
            if (AutomationActor.IsCompanion && !urgent)
            {
                // Scavenging one plant at a time can burn more fuel than it
                // supplies. Keep it as an emergency escape only.
                gatheringFuel = false;
                nextFuelSurvey = tick + 300;
                return false;
            }
            var nearby = new List<VegeData>();
            for (int id = 1; id < factory.vegeCursor; id++)
            {
                VegeData plant = factory.vegePool[id];
                if (plant.id != id || fuelPlantsTried.Contains(id) || (position - plant.pos).sqrMagnitude > 28 * 28)
                    continue;
                if(AutomationActor.IsCompanion && EnemyGround.Skip(factory,plant.pos,"fuel")) continue;
                VegeProto proto = LDB.veges.Select(plant.protoId);
                if (proto != null && proto.MiningItem != null && proto.MiningChance != null &&
                    Enumerable.Range(0, Math.Min(proto.MiningItem.Length, proto.MiningChance.Length))
                        .Any(i => (i == 0 || plant.original) && proto.MiningChance[i] > 0f &&
                            ItemProto.kFuelAutoReplenishIds.Contains(proto.MiningItem[i]) &&
                            (!AutomationActor.IsCompanion || ReactorFuel.Routine(proto.MiningItem[i]))))
                    nearby.Add(plant);
            }

            foreach (VegeData plant in nearby.OrderBy(candidate => (position - candidate.pos).sqrMagnitude).Take(12))
            {
                VegeProto proto = LDB.veges.Select(plant.protoId);
                Vector3 stand = MiningPosition(position, plant.pos, proto.CircleRadius * plant.scl.x, 0);
                if(AutomationActor.IsCompanion && EnemyGround.Skip(factory,stand,"fuel stand")) continue;
                SurfaceWalkMap.Path path = SurfaceGround.FindPath(planet, position, stand);
                if (path == null)
                    continue;
                fuelPlantsTried.Add(plant.id);
                StartMining(path, EObjectType.Vegetable, plant.id, plant.pos, tick, 900, "가까운 연료 식물 채집 중");
                return true;
            }
            gatheringFuel = false;
            nextFuelSurvey = tick + 300;
            return false;
        }

        internal static double FuelTripTarget(double work)
        {
            return ReactorFuel.TripTarget(work);
        }

        internal static double FuelTarget(Mecha mecha)
        {
            return ReactorFuel.WorkTarget(mecha);
        }

        internal static double FuelReserve(Mecha mecha)
        {
            return ReactorFuel.StoredEnergy(mecha);
        }

        private long nextNearbyFuel;

        private int FuelToKeepInBox(int item)
        {
            return Math.Max(0, ReservedFuelItem(item) - player.package.GetItemCount(item));
        }

        // Fuel that the remaining parts of a kit are made of is cargo.
        private readonly Dictionary<int,int> craftFuel=new Dictionary<int,int>();
        private void NoteCraftFuel(FabricationPlan.Work[] work)
        {
            craftFuel.Clear();
            foreach (var w in work)
            {
                if (w.Recipe==null || w.Recipe.Inputs==null) continue;
                for (int i=0;i<w.Recipe.Inputs.Length;i++)
                {
                    int id=w.Recipe.Inputs[i],n;
                    if (id==ThermalFuelBudget.Coal || !ItemProto.kFuelAutoReplenishIds.Contains(id)) continue;
                    craftFuel.TryGetValue(id,out n);
                    craftFuel[id]=n+w.Batches*w.Recipe.Counts[i];
                }
            }
        }
        internal int CraftFuel(int item)
        {
            int n;
            if (BlockKit==null || !craftFuel.TryGetValue(item,out n)) return 0;
            // An empty reactor still comes first.
            return FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)) ? 0 : n;
        }

        private int ReservedFuelItem(int item)
        {
            var industry=RemoteIndustry.Current;
            var rows=industry==null ? null : industry.LocalRoutes.Blocks;
            // The request lies in the companion's bag, never in the player's.
            int keep=!AutomationActor.IsCompanion ? 0 : rows!=null && industry.LocalRoutes.PendingRecord==null ?
                rows.WishReserve(item)+rows.ReliefReserve(item) : Companion.PendingGoods(player,item);
            return (int)Math.Min(int.MaxValue,(long)FuelBill(item)+keep);
        }
        // Trade accounts for the request separately.
        private int FuelBill(int item)
        {
            int requirement = 0;
            Dictionary<int, int> requirements = stockBill ?? bill;
            if (requirements != null)
                requirements.TryGetValue(item, out requirement);
            if(item==1802 && FuelTrip!=null) requirement=Math.Max(requirement,FuelTrip.TripRods);
            if (expansionBudget != null) requirement = expansionBudget.FuelToKeep(item, requirement);
            requirement=Math.Max(requirement,Math.Max(MatrixBuffers.FuelReserve(player,item),CraftFuel(item)));
            requirement=Math.Max(requirement,RemoteIndustry.Visiting(player) ? RemoteIndustry.Parked(player,item) : 0);
            if (activeResearch != null && activeResearch.Items != null)
            {
                int index = Array.IndexOf(activeResearch.Items, item);
                if (index >= 0)
                {
                    TechState state = history.TechState(activeResearch.ID);
                    long hashes = DysonForecast.HashesRemaining(activeResearch, state);
                    long need = ResearchSupply.ItemsNeeded(hashes, activeResearch.ItemPoints[index], player.mecha.lab.itemPoints.GetCount(item));
                    requirement = Math.Max(requirement, (int)Math.Min(ResearchSupply.DeliveryBatch, need));
                }
            }
            return requirement;
        }

        private void RetireResearch()
        {
            activeResearch=null;
            FiniteStudy=false;
            activeResearchLevel=0;
            depotDeliveryGoal=researchFeedUntil=researchDeadline=labRouteRetry=0;
            deliveryStore=null;
            bulkBill=null;
            bulkLoad=false;
            deliveryReader=depotDeliveryTech=depotDeliveryEntity=heldLabColor=ExpectedStudyItem=0;
            labFeedDeadline=lastLabPoints=observedLabHash=nextMatrixPickup=nextMixedLabPickup=0;
            lastResearchHash=-1;
            ResearchRunsIndependently=NoStudyCargo=false;
            labFlow.Reset();
            if (mixedLabWalk!=null)
            {
                if (walk==mixedLabWalk) walk=null;
                mixedLabWalk.Dispose(); mixedLabWalk=null;
            }
        }

        internal bool AppendStudy;
        private bool helpingQueue;
        private void AppendMissingStudies()
        {
            var owner=RemoteIndustry.Current;
            if(owner!=null && owner.Campaign!=null && owner.Campaign.Controller!=null &&
                owner.Campaign.Controller.PlayerQueue) return;
            foreach(var next in startup.ToArray())
            {
                if(history.TechUnlocked(next.ID) || history.TechInQueue(next.ID)) continue;
                if(!history.CanEnqueueTech(next.ID)) break;
                history.EnqueueTech(next.ID);
            }
        }

        private bool WaitForQueue(TechProto topic,long tick)
        {
            Status=summary+"\n기존 연구 유지 · "+topic.name+" 순서 확인 중";
            nextTick=tick+60;
            return false;
        }

        private bool AdvanceStartupResearch(long tick)
        {
            if (activeResearch != null && (history.TechUnlocked(activeResearch.ID) ||
                history.TechState(activeResearch.ID).curLevel > activeResearchLevel))
                RetireResearch();
            if (activeResearch == null)
            {
                while (startup.Count > 0 && history.TechUnlocked(startup.Peek().ID))
                    startup.Dequeue();
                if (startup.Count == 0)
                    return true;
                TechProto tech = startup.Peek();
                helpingQueue=false;
                if(AppendStudy && history.techQueueLength!=0)
                {
                    AppendMissingStudies();
                    if(history.currentTech!=tech.ID)
                    {
                        var running=LDB.techs.Select(history.currentTech);
                        if(running==null) return WaitForQueue(tech,tick);
                        tech=running;
                        helpingQueue=true;
                    }
                }
                if(MiningResearch && history.currentTech!=tech.ID && history.techQueueLength!=0 &&
                    !DysonResearch.PrioritizeMiningStudy(game,tech))
                {
                    Status=summary+"\n기존 연구 유지 · 원격 채굴 선행 연구 "+tech.name+" 순서 확인 중";
                    nextTick=tick+60;
                    return false;
                }
                if (history.currentTech != tech.ID)
                {
                    if (AutomationActor.IsCompanion && (history.techQueueLength!=0 || !history.CanEnqueueTech(tech.ID)))
                        return WaitForQueue(tech,tick);
                    if (history.techQueueLength != 0 || !history.CanEnqueueTech(tech.ID))
                        throw new InvalidOperationException("기존 연구 대기열 또는 선행 조건에서 막혔습니다. 필요한 연구: " + tech.name);
                    history.EnqueueTech(tech.ID);
                    if (AutomationActor.IsCompanion && history.currentTech!=tech.ID) return WaitForQueue(tech,tick);
                    if (history.currentTech != tech.ID)
                        throw new InvalidOperationException("게임이 연구 요청을 거절했습니다. " + tech.name);
                }
                if (!managingResearchSupply)
                {
                    previousResearchSupply = history.autoManageLabItems;
                    managingResearchSupply = true;
                }
                activeResearch = helpingQueue ? tech : startup.Dequeue();
                activeResearchLevel = history.TechState(activeResearch.ID).curLevel;
                lastResearchHash = -1;
                labFeedDeadline = observedLabHash = 0;
                researchFeedUntil = 0;
                labFlow.Reset();
            }

            if (history.currentTech != activeResearch.ID)
            {
                if (!AutomationActor.IsCompanion)
                    throw new InvalidOperationException("연구 대기열이 바뀌었습니다. " + activeResearch.name);
                // A construction prerequisite still belongs ahead of its successors.
                // Preserve the native queue and all partially paid hashes.
                var pending=activeResearch;
                if(!helpingQueue)
                {
                    var tail=startup.ToArray();
                    startup.Clear();
                    startup.Enqueue(pending);
                    foreach (var later in tail) startup.Enqueue(later);
                }
                RetireResearch();
                return WaitForQueue(pending,tick);
            }
            TechState progress = history.TechState(activeResearch.ID);
            if (progress.hashUploaded != lastResearchHash)
            {
                lastResearchHash = progress.hashUploaded;
                lastHashTick=tick;
                researchDeadline = tick + 7200;
            }
            long remaining = DysonForecast.HashesRemaining(activeResearch, progress);
            if (depotDeliveryGoal>0 && FinishDepotDelivery(remaining,tick)) return false;
            if (researchOnly && AutomationActor.IsCompanion && !FiniteStudy && Phase!=null &&
                activeResearch.IsLabTech && researchLab!=null && researchLab.Researching(activeResearch.ID) &&
                CanPauseForDelivery && !CarryingLabCargo && tick-lastHashTick<300 && progress.hashUploaded>0)
            {
                ResearchRunsIndependently=true;
                Status=summary+"\n연구소에서 매트릭스 소비 중";
                return false;
            }
            if (deliveryHashLimit==0 && BulkParcel(remaining,tick))
            {
                ResearchRunsIndependently=false;
                researchDeadline=tick+7200;
                return false;
            }
            if (researchOnly && researchLab!=null && researchLab.DirectStudy(activeResearch.ID) &&
                tick>=labRouteRetry && researchLab.ReadyFor(activeResearch.ID))
            {
                var direct=researchLab.MixedDelivery(player,activeResearch,remaining);
                // Keep the remaining package available to the next
                // reader. The mecha cannot refund a partly eaten set.
                if (direct==null && PaidMixedReader())
                {
                    history.autoManageLabItems=false;
                    ResearchRunsIndependently=true;
                    researchDeadline=tick+7200;
                    return false;
                }
                if (direct!=null)
                {
                    history.autoManageLabItems=false;
                    if (DeliverMixedLabCargo(direct,tick))
                    {
                        researchDeadline=tick+7200;
                        return false;
                    }
                    labRouteRetry=tick+600;
                }
            }
            if (tick>=lastHashTick+1200 && activeResearch.Items!=null &&
                LastReaderTurn(activeResearch.Items.Length,remaining,activeResearch.ID,AutomaticDeliveryStudy) &&
                FinishIdleReader(remaining,tick)) return false;
            if (FinishFromCargo(remaining,tick)) return false;
            // Several unfiltered arms can divide the final set so that no
            // lab can spend it. Finish it in the one place holding all colors.
            if (remaining<=3600 && tick<researchDeadline && researchOnly && AutomationActor.IsCompanion &&
                activeResearch.IsLabTech && activeResearch.Items.Length>1 && researchLab!=null &&
                remaining*activeResearch.ItemPoints.Max()<=3600 && MechaCanStudy(player,activeResearch,remaining) &&
                researchLab.Working() && researchLab.SharedWorkers()>1)
            {
                depotDeliveryGoal=0;
                EnableCarriedResearch();
                ResearchRunsIndependently=true;
                Status=summary+"\n마지막 연구분 · 기체에 모인 큐브로 연구 중";
                return false;
            }
            if (deliveryHashLimit == 0 && tick >= labRouteRetry && SupplementLabResearch(tick, remaining)) return false;
            if (tick < researchFeedUntil)
            {
                ResearchRunsIndependently = HasResearchRunway(300);
                if (tick >= researchDeadline && AutomationActor.IsCompanion)
                {
                    researchFeedUntil=0;
                    researchDeadline=tick+3600;
                    return WaitForQueue(activeResearch,tick);
                }
                if (tick >= researchDeadline)
                    throw new InvalidOperationException("연구 재료가 준비됐지만 연구가 진행되지 않습니다. 기체 에너지와 연구실을 확인하세요.");
                return false;
            }
            // The native takeback path clears every paid balance after returning whole
            // items to the backpack. Keep the mecha lab active while any points remain.
            history.autoManageLabItems = !(deliveryHashLimit==0 && PreferStockedLab(remaining,tick)) &&
                (player.mecha.lab.itemPoints.items.Values.Any(points => points > 0) ||
                 researchOnly && researchLab != null && researchLab.Researching(activeResearch.ID) && MechaCanStudy(player, activeResearch, 1));

            if (deliveryHashLimit > 0) remaining = Math.Min(remaining, deliveryHashLimit);
            long labFunded = 0;
            if (deliveryHashLimit == 0 && tick >= labRouteRetry && researchLab != null && activeResearch.IsLabTech && PrepareLab(remaining, tick, out labFunded))
            {
                if (CanPauseForDelivery) ResearchRunsIndependently = readersPaid || HasResearchRunway(300);
                researchDeadline = tick + 7200;
                return false;
            }
            // Let the native lab spend the stock on hand while Icarus starts useful work.
            // The full level or a new 40-item delivery need not fit in the backpack first.
            if (researchOnly && MechaCanStudy(player, activeResearch, Math.Min(remaining, 300L * Math.Max(1, history.techSpeed))))
            {
                history.autoManageLabItems = true;
                researchFeedUntil = tick + 60;
                ResearchRunsIndependently = progress.hashUploaded > 0;
                Status = summary + "\n연구 중 " + activeResearch.name;
                return false;
            }
            PrepareMechaStudy(remaining, labFunded, tick);
            return false;
        }

        private void PrepareMechaStudy(long remaining, long labFunded, long tick)
        {
            var items = new Dictionary<int, int>();
            for (int i = 0; activeResearch.Items != null && i < activeResearch.Items.Length; i++)
            {
                int item = activeResearch.Items[i];
                long buffered = player.mecha.lab.itemPoints.GetCount(item);
                long needed=ResearchSupply.ItemsNeeded(remaining-labFunded,activeResearch.ItemPoints[i],buffered);
                // Buy the coal in one trip. Start paying hashes as soon as the
                // first four crafts arrive, then forge alongside native study.
                int limit=FiniteStudy ? (item==ThermalFuelBudget.Coal ? 150 : EmergencyCraftLimit) : ResearchSupply.DeliveryBatch;
                items[item]=(int)Math.Min(limit,needed);
            }
            if (PrepareSupplies(items, tick))
            {
                history.autoManageLabItems = true;
                researchFeedUntil = tick + 60;
                ResearchRunsIndependently = HasResearchRunway(300);
                Status = summary + (labFunded > 0 ? "\n연구소와 이카루스 연구 중 " : "\n연구 중 ") + activeResearch.name;
            }
            else
                researchDeadline = tick + 7200;
        }

        // Keep the bill that justified this trip. New cubes arriving at the
        // producer during the walk must not send the worker straight back.
        private bool FinishDepotDelivery(long remaining,long tick)
        {
            long goal=Math.Min(remaining,depotDeliveryGoal);
            if (goal<=0 || !ValidDelivery())
            { depotDeliveryGoal=0; deliveryStore=null; return false; }
            if ((player.position-researchLab.StoragePosition).sqrMagnitude >
                Math.Min(64,player.mecha.buildArea*player.mecha.buildArea))
            {
                SurfaceWalkMap.Path path;
                if (!LabRoute(researchLab.StoragePosition,6f,tick,out path)) return true;
                if (path==null)
                {
                    depotDeliveryGoal=0; deliveryStore=null; labRouteRetry=tick+600;
                    return false;
                }
                mixedLabWalk=walk=new SurfaceWalk(player,path,researchLab.StoragePosition,6f,8f);
                Status=summary+"\n연구소로 매트릭스 운반 중";
                return true;
            }
            var quoted=deliveryStore==null ? null : paidLabBill;
            depotDeliveryGoal=0;
            deliveryStore=null;
            paidLabBill=null;
            int[] colors=activeResearch.Items, costs=activeResearch.ItemPoints;
            var points=colors.Select(researchLab.Points).ToArray();
            long paid=ResearchSupply.FundedHashes(costs,i=>player.mecha.lab.itemPoints.GetCount(colors[i]));
            if(researchLab.SharedWorkers()>1)
            {
                var store=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
                points=colors.Select(id=>3600L*store.GetItemCount(id)).ToArray();
                goal=Math.Min(goal,ResearchSupply.DepotLimit(remaining,paid,costs,researchLab.ActiveAccounts(activeResearch)));
            }
            long bill=ResearchSupply.ArrivalHashes(goal,remaining,paid,costs,points,i=>player.package.GetItemCount(colors[i]));
            if (bill<=0 && quoted==null) return false;
            var limits=DepotDeliveryLimits();
            if(limits!=null)
                for(int i=0;i<colors.Length;i++)
                {
                    int units;
                    if(quoted==null) units=(int)ResearchSupply.ItemsNeeded(bill,costs[i],points[i]);
                    else quoted.TryGetValue(colors[i],out units);
                    int extra=bulkLoad && units>0 ? NextStudyUnits(colors[i]) : 0;
                    limits[i]=(int)Math.Min(units,(long)limits[i]+extra);
                }
            LimitArrival(limits,false);
            if (bulkLoad)
            {
                bulkLoad=false;
                bulkTrip=Math.Max(600,Math.Min(10800,tick-bulkStart));
                Debug.Log("DSP Layout Planner site search: bulk study receipt tick="+tick+" topic="+activeResearch.ID+" trip="+(tick-bulkStart)+
                    " cargo="+string.Join(",",colors.Select(id=>id+"x"+player.package.GetItemCount(id)).ToArray()));
            }
            int total=0;
            for (int i=0;i<colors.Length;i++)
            {
                int units;
                if(quoted!=null)
                {
                    // Another reader can take one color during the return
                    // walk. Deliver the paid complement to the same depot,
                    // capped by live debits across the connected readers.
                    if(!quoted.TryGetValue(colors[i],out units)) continue;
                    units=Math.Min(units,player.package.GetItemCount(colors[i]));
                }
                else units=(int)ResearchSupply.ItemsNeeded(bill,costs[i],points[i]);
                if(limits!=null) units=Math.Min(units,limits[i]);
                if (units<=0) continue;
                int moved=MoveToStorage(depotDeliveryEntity,colors[i],units);
                total+=moved;
                if (moved<units) { researchLab=null; break; }
            }
            // The depot cap counts the whole stack. During a final Yellow
            // delivery, its only reader can lack Red despite the global cap.
            // Keep ordinary two-color throughput on the shared sorters.
            if (total==0)
                return quoted!=null && tick>=lastHashTick+1200 &&
                    (colors.Length>=3 || remaining<=3600 && Array.IndexOf(colors,6003)>=0) &&
                    FinishIdleReader(remaining,tick);
            if (parcelDeparture>0 && tick>parcelDeparture)
                depotTripTicks=Math.Min(7200,tick-parcelDeparture);
            parcelDeparture=0;
            labFeedDeadline=tick+1800;
            researchDeadline=tick+7200;
            Status=summary+"\n연구소에 매트릭스 "+total+"개 입고 · 분류기 투입 중";
            return true;
        }

        // A second lab can start drawing from the depot while the worker
        // walks back. The cached worker count is fine for routing, but each
        // transfer must re-read the actual lab, sorter and storage balances.
        private long[] StudyDepotPoints()
        {
            if(!AutomationActor.IsCompanion || researchLab.StorageEntity<=0 ||
                activeResearch.ID!=history.currentTech) return null;
            var store=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
            if(store==null || store.entityId!=researchLab.StorageEntity) return null;
            return researchLab.Buffered && researchLab.DryTower(activeResearch) ?
                researchLab.MatchedPoints(activeResearch,store) : researchLab.DepotPoints(activeResearch,store);
        }

        private int[] DepotDeliveryLimits()
        {
            var points=StudyDepotPoints();
            if(points==null) return null;
            var colors=activeResearch.Items;
            var costs=activeResearch.ItemPoints;
            long remaining=DysonForecast.HashesRemaining(activeResearch,history.TechState(activeResearch.ID));
            long paid=ResearchSupply.FundedHashes(costs,i=>player.mecha.lab.itemPoints.GetCount(colors[i]));
            var limits=new int[colors.Length];
            for(int i=0;i<colors.Length;i++)
                limits[i]=ResearchSupply.DepotUnits(int.MaxValue,remaining,paid,costs[i],points[i]);
            // The depot-wide sum can look paid while no reader owns a full set.
            if(remaining>paid && limits.All(n=>n==0) && GameMain.gameTick>=lastHashTick+1200)
            {
                var store=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
                points=researchLab.MatchedPoints(activeResearch,store);
                for(int i=0;i<colors.Length;i++)
                    limits[i]=ResearchSupply.DepotUnits(int.MaxValue,remaining,paid,costs[i],points[i]);
                if(GameMain.gameTick>=nextSplitReport)
                {
                    nextSplitReport=GameMain.gameTick+3600;
                    Debug.Log("DSP Layout Planner site search: split lab stock tick="+GameMain.gameTick+" topic="+activeResearch.ID+
                        " depot="+researchLab.StorageEntity+" due="+string.Join(",",limits.Select(n=>n.ToString()).ToArray()));
                }
            }
            return limits;
        }

        private long parcelDeparture, depotTripTicks=600, nextSplitReport, nextPaidReport;
        internal long DepotLead { get { return depotTripTicks+300; } }

        // Every warehouse stood full while the readers waited. A visit brought
        // forty cubes and took as long as one which brings a thousand. Spend
        // the free slots on the study, except for a few the builder needs.
        private const int BulkSlots=8, BuilderSlots=6;
        private const long BulkMinimum=21600;
        private static long bulkTrip=3600;
        private Dictionary<int,int> bulkBill, bulkQuote;
        private long bulkGoal, bulkStart, bulkQuoteGoal, bulkQuoteTick;
        private int bulkTech, bulkQuoteTech, bulkSeenTech, bulkIdle;
        private long bulkSeen, bulkRest;
        private bool bulkLoad;

        private int DepotReaders
        {
            get { return AutomationActor.IsCompanion && Phase!=null && researchLab!=null && researchLab.StorageEntity>0 ?
                Math.Max(1,researchLab.SharedWorkers()) : 1; }
        }

        private bool BulkActive
        {
            get { return bulkBill!=null && activeResearch!=null && activeResearch.ID==bulkTech && history.currentTech==bulkTech &&
                researchLab!=null && researchLab.StorageEntity>0 && GameMain.gameTick-bulkStart<10800; }
        }

        internal bool BulkReady(long remaining,long tick)
        {
            long goal;
            return BulkActive || BulkQuote(remaining,tick,out goal)!=null;
        }

        private bool BulkReader(long tick)
        {
            return AutomationActor.IsCompanion && player==AutomationActor.Current && Phase!=null && Phase.Local(factory) &&
                researchOnly && !FiniteStudy && activeResearch!=null && activeResearch.IsLabTech && activeResearch.Items!=null &&
                history.currentTech==activeResearch.ID && activeResearch.Items.Contains(6002) &&
                activeResearch.Items.All(id=>id>=6001 && id<=6003) && activeResearch.ItemPoints.All(cost=>cost>0) &&
                researchLab!=null && researchLab.StorageEntity>0 && tick>=labRouteRetry && researchLab.ReadyFor(activeResearch.ID);
        }

        // Several callers ask on the same tick. A refusal stands for a second.
        private Dictionary<int,int> BulkQuote(long remaining,long tick,out long goal)
        {
            goal=0;
            if (ValidDelivery() || !BulkReader(tick)) return null;
            if (tick<bulkRest && bulkSeenTech==activeResearch.ID && remaining>=bulkSeen) return null;
            if (bulkQuoteTech!=activeResearch.ID || tick<bulkQuoteTick || tick>=bulkQuoteTick+(bulkQuote==null ? 60 : 1))
            {
                bulkQuoteTech=activeResearch.ID;
                bulkQuoteTick=tick;
                bulkQuote=PriceBulk(remaining,tick,out bulkQuoteGoal);
            }
            goal=bulkQuoteGoal;
            return bulkQuote;
        }

        private Dictionary<int,int> PriceBulk(long remaining,long tick,out long goal)
        {
            goal=0;
            int workers=researchLab.SharedWorkers();
            var chest=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
            var inside=StudyDepotPoints();
            if (workers<1 || chest==null || inside==null) return null;
            int[] colors=activeResearch.Items, costs=activeResearch.ItemPoints;
            // Mismatched cubes on separate floors pay for nothing.
            if (tick>=lastHashTick+1200) inside=researchLab.MatchedPoints(activeResearch,chest);
            long paid=ResearchSupply.FundedHashes(costs,i=>player.mecha.lab.itemPoints.GetCount(colors[i]));
            long due=Math.Max(0,remaining-paid);
            long funded=ResearchSupply.FundedHashes(costs,i=>inside[i]);
            if (funded>=Math.Min(due,(bulkTrip+300)*Math.Max(1,history.techSpeed)*workers)) return null;
            var held=colors.Select(id=>player.package.GetItemCount(id)).ToArray();
            var ready=new long[colors.Length];
            int free=StudyCargo.FreeSlots(player.package);
            for (int i=0;i<colors.Length;i++)
            {
                int stack=LDB.items.Select(colors[i]).StackSize;
                free+=(held[i]+stack-1)/stack;
                ready[i]=held[i]+MallStock.StudySources(factory,colors[i]).Where(b=>b.Entity!=researchLab.StorageEntity &&
                    !PickupBlocked(b.Entity,tick)).Sum(b=>(long)b.PickupCount(factory));
            }
            if (due>0 && free>BuilderSlots)
            {
                bool dry=researchLab.Buffered && researchLab.DryTower(activeResearch);
                var loadBill=ResearchLab.TowerBill(colors,costs,due,workers*Math.Max(1,history.techSpeed),
                    colors.Select(id=>3600L*chest.GetItemCount(id)).ToArray(),dry ? inside : researchLab.InletCoverage(activeResearch,due,inside),
                    id=>ready[Array.IndexOf(colors,id)],
                    id=>ReactorFuel.Room(chest,LDB.items.Select(id))/colors.Length,dry);
                if (loadBill!=null && dry && !researchLab.Completes(activeResearch,chest,loadBill)) return null;
                if (loadBill!=null && StudyCargo.Fits(player,loadBill))
                {
                    foreach (int id in loadBill.Keys.OrderByDescending(n=>n).ToArray())
                    {
                        int k=Array.IndexOf(colors,id);
                        int extra=(int)Math.Min(ready[k],ChestAllowance(id,loadBill[id]))-loadBill[id];
                        loadBill[id]+=extra;
                        if (!StudyCargo.Fits(player,loadBill)) loadBill[id]-=extra;
                    }
                    goal=due;
                    return loadBill;
                }
            }
            for (int slots=Math.Min(BulkSlots,(free-BuilderSlots)/colors.Length);slots>0;slots--)
            {
                goal=due;
                for (int i=0;i<colors.Length;i++)
                {
                    var proto=LDB.items.Select(colors[i]);
                    long load=Math.Min((long)proto.StackSize*slots,ReactorFuel.Room(chest,proto)/colors.Length);
                    goal=Math.Min(goal,(inside[i]+3600L*Math.Min(ready[i],load))/costs[i]);
                }
                if (goal-funded<Math.Min(due-funded,BulkMinimum)) return null;
                var bill=new Dictionary<int,int>();
                for (int i=0;i<colors.Length;i++)
                {
                    int count=(int)ResearchSupply.ItemsNeeded(goal,costs[i],inside[i]);
                    if (count>0) bill.Add(colors[i],count);
                }
                if (bill.Count>0 && StudyCargo.Fits(player,bill)) return bill;
            }
            return null;
        }

        private bool BulkParcel(long remaining,long tick)
        {
            if (bulkBill!=null && !BulkActive) bulkBill=null;
            if (bulkBill==null)
            {
                long goal;
                var bill=BulkQuote(remaining,tick,out goal);
                if (bill==null) return false;
                // Three loads without a single paid hash: something else is
                // wrong with this reader. The factory comes first for a while.
                bulkIdle=bulkSeenTech==activeResearch.ID && remaining>=bulkSeen ? bulkIdle+1 : 0;
                bulkSeenTech=activeResearch.ID;
                bulkSeen=remaining;
                if (bulkIdle>=3)
                {
                    bulkIdle=0;
                    bulkQuote=null;
                    bulkRest=tick+36000;
                    Debug.Log("DSP Layout Planner site search: bulk study rest tick="+tick+" topic="+activeResearch.ID+" until="+bulkRest+
                        " bill="+string.Join(",",bill.Select(p=>p.Key+"x"+p.Value).ToArray()));
                    return false;
                }
                bulkBill=bill;
                bulkGoal=goal;
                bulkTech=activeResearch.ID;
                bulkStart=tick;
                Debug.Log("DSP Layout Planner site search: bulk study load tick="+tick+" topic="+activeResearch.ID+" readers="+researchLab.SharedWorkers()+
                    " free="+StudyCargo.FreeSlots(player.package)+" bill="+string.Join(",",bill.Select(p=>p.Key+"x"+p.Value).ToArray()));
            }
            // Loose cubes belong to the depot until the parcel is unloaded.
            if (!managingResearchSupply)
            {
                previousResearchSupply=history.autoManageLabItems;
                managingResearchSupply=true;
            }
            history.autoManageLabItems=false;
            foreach (int color in bulkBill.Keys.OrderBy(id=>NearestStudySource(id,tick)).ToArray())
            {
                // A handful produced elsewhere is not worth another walk.
                int missing=bulkBill[color]-player.package.GetItemCount(color);
                if (missing>(color>=6003 ? 0 : Math.Max(10,bulkBill[color]/4)) && FetchBulkStock(tick,color,missing)) return true;
            }
            var load=bulkBill.Where(p=>player.package.GetItemCount(p.Key)>0).ToDictionary(p=>p.Key,
                p=>Math.Min(p.Value,player.package.GetItemCount(p.Key)));
            bulkBill=null;
            if (load.Count==0) { bulkQuote=null; bulkQuoteTick=tick+1200; return false; }
            depotDeliveryTech=activeResearch.ID;
            depotDeliveryEntity=researchLab.StorageEntity;
            paidLabBill=load;
            deliveryReader=researchLab.Entity;
            deliveryStore=factory.factoryStorage.storagePool[factory.entityPool[depotDeliveryEntity].storageId];
            depotDeliveryGoal=Math.Max(1,bulkGoal);
            bulkLoad=true;
            return FinishDepotDelivery(remaining,tick);
        }

        private float NearestStudySource(int item,long tick)
        {
            float best=float.MaxValue;
            foreach (var box in MallStock.StudySources(factory,item))
                if (box.Entity!=researchLab.StorageEntity && !PickupBlocked(box.Entity,tick))
                    best=Math.Min(best,(factory.entityPool[box.Entity].pos-player.position).sqrMagnitude);
            return best;
        }

        // One warehouse which covers half the order beats a nearer one with crumbs.
        private bool FetchBulkStock(long tick,int item,int missing)
        {
            missing=Math.Min(missing,ReactorFuel.Room(player.package,LDB.items.Select(item)));
            if (missing<=0) return false;
            var here=player.position;
            var options=MallStock.StudySources(factory,item).Where(b=>b.Entity!=researchLab.StorageEntity && !PickupBlocked(b.Entity,tick))
                .OrderBy(b=>2L*b.PickupCount(factory)<missing ? 1 : 0)
                .ThenBy(b=>(factory.entityPool[b.Entity].pos-here).sqrMagnitude).ToArray();
            int first=studyPickup.First(tick,item,options.Length);
            for (int i=0;i<options.Length;i++)
            {
                var box=options[(first+i)%options.Length];
                var pos=factory.entityPool[box.Entity].pos;
                if ((pos-here).sqrMagnitude>64)
                {
                    SurfaceWalkMap.Path route;
                    if (!SurfaceWalk.PollPickup(player,pos,5f,out route))
                    {
                        Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 대량 수거 경로 조사 중 · 창고 #"+box.Entity;
                        nextTick=tick+1;
                        return true;
                    }
                    if (route==null) continue;
                    walk=new SurfaceWalk(player,route,pos,5f,8f);
                    walkingToBox=box.Entity;
                }
                else if (TakeReaderStock(box,missing,"bulk")==0) continue;
                studyPickup.Clear();
                Status=summary+"\n연구용 "+LayoutPlanner.ItemName(item)+" "+missing+"개 대량 수거 중";
                return true;
            }
            return false;
        }

        // Quote a single real reader and its own storage. Other readers can reduce
        // unpaid demand only by the hashes they can already pay independently.
        private bool BalancedParcel(long remaining,long tick,Dictionary<int,int> topUp)
        {
            var colors=activeResearch.Items;
            if (Phase==null || !Phase.Local(factory) || !researchOnly || !colors.Contains(6002) ||
                activeResearch.ID!=history.currentTech || tick<labRouteRetry || ValidDelivery() ||
                !researchLab.ReadyFor(activeResearch.ID)) return false;
            var costs=activeResearch.ItemPoints;
            var stock=colors.Select(researchLab.Points).ToArray();
            long paid=ResearchSupply.FundedHashes(costs,i=>player.mecha.lab.itemPoints.GetCount(colors[i]));
            long horizon=colors.Contains(6003) && (activeResearch.ID==1605 || history.TechUnlocked(1605)) ? 21600L : 7200L;
            // A distant Red depot can take longer to visit than several labs
            // take to exhaust a two-minute parcel. Fill from real stock only.
            if (colors.Length==2 && !history.TechUnlocked(1605) &&
                MallStock.StudySources(factory,6002).Where(b=>b.Entity!=researchLab.StorageEntity &&
                    b.PickupCount(factory)>0).All(b=>
                    (factory.entityPool[b.Entity].pos-researchLab.StoragePosition).sqrMagnitude>200*200))
                horizon=43200L;
            // Trips are spaced by their own length while a factory is being
            // built. One parcel has to last until the next visit.
            if (depotTripTicks>600) horizon=Math.Max(horizon,Math.Min(43200L,8*depotTripTicks));
            long goal=Math.Min(Math.Max(0,remaining-paid),horizon*Math.Max(1,history.techSpeed));
            var chest=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
            if (chest==null || chest.entityId!=researchLab.StorageEntity) return false;
            var limits=DepotDeliveryLimits();
            if (limits==null) return false;
            for (int i=0;i<colors.Length;i++)
            {
                int id=colors[i];
                var proto=LDB.items.Select(id);
                long load=Math.Min(limits[i],Math.Min(proto.StackSize,ReactorFuel.Room(chest,proto)/colors.Length));
                long ready=player.package.GetItemCount(id);
                if (ready<load)
                    ready+=Math.Min(ReactorFuel.Room(player.package,proto),MallStock.StudySources(factory,id)
                        .Where(b=>b.Entity!=researchLab.StorageEntity && !PickupBlocked(b.Entity,tick))
                        .Sum(b=>(long)b.PickupCount(factory)));
                goal=Math.Min(goal,(stock[i]+3600L*Math.Min(ready,load))/costs[i]);
            }
            var bill=new Dictionary<int,int>();
            for (int i=0;i<colors.Length;i++)
            {
                int count=(int)ResearchSupply.ItemsNeeded(goal,costs[i],stock[i]);
                if (count>0) bill.Add(colors[i],count);
            }
            if (!bill.ContainsKey(6002) || !StudyCargo.Fits(player,bill) ||
                topUp!=null && (bill.Values.Sum()<=topUp.Values.Sum() ||
                topUp.All(p=>player.package.GetItemCount(p.Key)>=p.Value) &&
                !bill.All(p=>player.package.GetItemCount(p.Key)>=p.Value))) return false;
            if (parcelDeparture==0 || tick-parcelDeparture>7200) parcelDeparture=tick;
            foreach (var p in bill)
                if (player.package.GetItemCount(p.Key)<p.Value)
                {
                    if (!FetchStudyStock(tick,p.Key,p.Value,researchLab.StorageEntity,false)) return false;
                    ClaimDelivery(bill,goal);
                    return true;
                }
            return ClaimDelivery(bill,goal) && FinishDepotDelivery(remaining,tick);
        }

        private bool readersPaid;
        private bool PrepareLab(long remaining, long tick, out long funded)
        {
            funded = 0;
            readersPaid = false;
            if (!researchLab.Working())
                return false;
            int[] colors = activeResearch.Items, costs = activeResearch.ItemPoints;
            long[] stock = colors.Select(researchLab.Points).ToArray();
            funded = ResearchSupply.FundedHashes(costs, i => stock[i]);
            double[] incoming = colors.Select(researchLab.FeedRate).ToArray();
            long uploaded = history.TechState(activeResearch.ID).hashUploaded;
            bool beltActive = LabFeedActive(tick, uploaded, incoming);
            int shared = researchLab.SharedWorkers();
            if (shared < 2 && beltActive && incoming.All(r => r > 0))
            {
                ResearchRunsIndependently = researchOnly && labFlow.Delivering;
                Status = summary + "\n연구소 벨트 자동 투입 · " + activeResearch.name + " · " + uploaded.ToString("N0") + " 해시";
                return true;
            }
            if (researchLab.StorageEntity != 0 && AutomationActor.IsCompanion && colors.Length > 1)
            {
                var topUp = researchLab.MixedDelivery(player,activeResearch,remaining);
                if ((topUp!=null || funded<DepotLead*Math.Max(1,history.techSpeed)*Math.Max(1,shared)) &&
                    BalancedParcel(remaining,tick,topUp)) return true;
                if (topUp != null && DeliverMixedLabCargo(topUp,tick)) return true;
            }
            if (researchLab.StorageEntity == 0)
            {
                // An exporting research warehouse can fund this lab for an entire
                // level while the continuous production estimate is zero.
                long runway = Math.Min(remaining,300L * Math.Max(1,history.techSpeed));
                var cargo = researchLab.MixedDelivery(player,activeResearch,remaining);
                if (cargo != null && DeliverMixedLabCargo(cargo,tick))
                    return true;
                if (funded >= runway && researchLab.Researching(activeResearch.ID))
                {
                    ResearchRunsIndependently = true;
                    Status = summary + "\n연구소에서 납품된 매트릭스 소비 중";
                    return true;
                }
                if (researchLab.PaidBeltHashes(activeResearch) <= 0) return false;
                long bufferedPoints = stock.Sum();
                if (labFeedDeadline == 0 || bufferedPoints != lastLabPoints) labFeedDeadline = tick + 1800;
                lastLabPoints = bufferedPoints;
                if (tick >= labFeedDeadline) return false;
                Status = summary + "\n연구 전용 창고에서 기존 벨트로 큐브 투입 중";
                return true;
            }
            long points = stock.Sum();
            if (funded == 0 || labFeedDeadline == 0 || points != lastLabPoints)
                labFeedDeadline = tick + 1800;
            else if (tick >= labFeedDeadline)
            {
                // Matrices may be in a box whose sorter cannot feed the lab. Let the mecha continue.
                researchLab = null;
                funded = 0;
                return false;
            }
            lastLabPoints = points;
            long mechaFunded = ResearchSupply.FundedHashes(costs, i => player.mecha.lab.itemPoints.GetCount(colors[i]));
            long goal = ResearchSupply.LabBatchHashes(remaining, mechaFunded, costs.Max());
            if (shared > 1)
            {
                // Direct belts and points inside the first lab cannot feed its neighbours.
                // Carry larger mixed batches into the chest only from existing stock.
                var chest = factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
                var buffer = colors.Select(c => (long)chest.GetItemCount(c) * 3600).ToArray();
                long cap=ResearchSupply.DepotLimit(remaining,mechaFunded,costs,researchLab.ActiveAccounts(activeResearch));
                if(cap==0 && remaining>mechaFunded)
                {
                    funded=remaining-mechaFunded;
                    Status=summary+"\n연구소별로 확보한 마지막 매트릭스 소비 중";
                    return true;
                }
                long window = researchLab.DeliveryWindow(player, activeResearch, cap, shared);
                long available = ResearchSupply.FundedHashes(costs, i => buffer[i] + 3600L *
                    (player.package.GetItemCount(colors[i]) + MallStock.CollectableOutside(factory, colors[i], researchLab.StorageEntity)));
                if (available > 0 && window > 0)
                {
                    goal = Math.Min(window, available);
                    stock = buffer;
                    funded = ResearchSupply.FundedHashes(costs, i => stock[i]);
                }
            }
            // Start the powered lab with the first useful warehouse batch; a second
            // offworld ore bill can otherwise be issued while the first is still processing.
            if ((funded == 0 || ExpectedStudyItem > 0 || onlyStudyDelivery) && goal > 0)
            {
                long available = ResearchSupply.FundedHashes(costs, i => stock[i] + 3600L *
                    (player.package.GetItemCount(colors[i]) + MallStock.CollectableOutside(factory, colors[i], researchLab.StorageEntity)));
                if (available > 0) goal = Math.Min(goal, available);
                else if (AutomationActor.IsCompanion && researchOnly && colors.Length > 1 &&
                    player.mecha.coreEnergy > 0 && !CarryingLabCargo &&
                    colors.Any(id => player.mecha.lab.itemPoints.GetCount(id) > 0))
                {
                    // The physical lab cannot spend cubes already paid into the
                    // mecha. Fetch only the missing colors before commissioning
                    // an entire replacement factory for the paid ones.
                    long batch = StudyCargo.LoadableHashes(player, activeResearch, remaining,
                        id => MallStock.CollectableOutside(factory, id, researchLab.StorageEntity));
                    if (batch >= Math.Min(remaining, 300L * Math.Max(1,history.techSpeed)))
                    {
                        if (MechaCanStudy(player, activeResearch, Math.Min(batch,300L * Math.Max(1,history.techSpeed)))) return false;
                        deliveryHashLimit = batch;
                        try { PrepareMechaStudy(batch, 0, tick); }
                        finally { deliveryHashLimit = 0; }
                        return true;
                    }
                }
            }
            if (funded >= goal || funded > 0 && funded >= Math.Min(600L * history.techSpeed, Math.Max(1, goal / 3)))
            {
                if (funded > 0 && !MechaCanStudy(player, activeResearch, Math.Min(remaining, 300L * Math.Max(1, history.techSpeed))))
                {
                    Status = summary + (researchLab.Researching(activeResearch.ID) ? "\n연구소에서 매트릭스 소비 중" :
                        "\n연구소 분류기가 납품한 매트릭스를 투입하는 중");
                    return true;
                }
                if (beltActive) Status = summary + "\n연구소에서 매트릭스 소비 중";
                return beltActive;
            }
            var delivery = new Dictionary<int, int>();
            for (int i = 0; i < colors.Length; i++)
            {
                if (shared < 2 && beltActive && incoming[i] > 0) continue;
                int units = (int)ResearchSupply.ItemsNeeded(goal, costs[i], stock[i]);
                if (units > 0)
                    delivery.Add(colors[i], units);
            }
            if (delivery.Count == 0)
            {
                if (beltActive) Status = summary + "\n연구소에 연결된 매트릭스 벨트 입고 대기";
                return beltActive;
            }
            // The depot can lack a colour which its readers already hold. The
            // arrival counts them too and would turn the parcel away, so the
            // worker walked to and fro while the study went on by itself.
            if (AutomationActor.IsCompanion && tick<lastHashTick+1200)
            {
                var due=DepotDeliveryLimits();
                if (due!=null && Enumerable.Range(0,colors.Length).All(i=>due[i]<=0 || !delivery.ContainsKey(colors[i])))
                {
                    readersPaid=true;
                    funded=Math.Max(0,remaining-mechaFunded);
                    if (tick>=nextPaidReport)
                    {
                        nextPaidReport=tick+3600;
                        Debug.Log("DSP Layout Planner site search: readers hold the study tick="+tick+" topic="+activeResearch.ID+" left="+remaining+
                            " short="+string.Join(",",delivery.Select(n=>n.Key+"x"+n.Value).ToArray()));
                    }
                    Status=summary+"\n연구소에 들어간 매트릭스 소비 중";
                    return true;
                }
            }
            // Funding calculations cover the whole lab run. A crowded bag
            // may need several trips even with every colour available.
            if(AutomationActor.IsCompanion && !StudyCargo.Fits(player,delivery))
            {
                var chest=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
                var parcel=new Dictionary<int,int>();
                foreach(var need in delivery)
                {
                    int held=Math.Min(need.Value,RemoteIndustry.Spendable(player,need.Key));
                    int load=Math.Min(held,ReactorFuel.Room(chest,LDB.items.Select(need.Key)));
                    if(load>0) parcel.Add(need.Key,load);
                }
                if(parcel.Count>0 && DeliverMixedLabCargo(parcel,tick)) return true;
            }
            if (!PrepareSupplies(delivery, tick))
            {
                ClaimDelivery(delivery,goal);
                return true;
            }
            if (ClaimDelivery(delivery,goal)) return FinishDepotDelivery(remaining,tick);
            if ((player.position - researchLab.StoragePosition).sqrMagnitude > Math.Min(64, player.mecha.buildArea * player.mecha.buildArea))
            {
                SurfaceWalkMap.Path path;
                if(!LabRoute(researchLab.StoragePosition,6f,tick,out path)) return true;
                if (path == null)
                {
                    researchLab = null;
                    funded = 0;
                    return false;
                }
                walk = new SurfaceWalk(player, path, researchLab.StoragePosition, 6f, 8f);
                if (AutomationActor.IsCompanion)
                {
                    depotDeliveryTech=activeResearch.ID;
                    depotDeliveryEntity=researchLab.StorageEntity;
                    depotDeliveryGoal=goal;
                }
                Status = summary + "\n연구소로 매트릭스 운반 중";
                return true;
            }
            var limits=DepotDeliveryLimits();
            foreach (var entry in delivery)
            {
                int units=limits==null ? entry.Value : Math.Min(entry.Value,limits[Array.IndexOf(colors,entry.Key)]);
                if (units>0 && MoveToStorage(researchLab.StorageEntity, entry.Key, units) < units)
                {
                    researchLab = null;
                    funded = 0;
                    return false;
                }
            }
            funded = ResearchSupply.FundedHashes(costs, i => researchLab.Points(colors[i]));
            lastLabPoints = colors.Sum(item => researchLab.Points(item));
            labFeedDeadline = tick + 1800;
            if (funded > 0) Status = summary + "\n연구소에 매트릭스 입고 · 분류기 투입 중";
            return funded > 0;
        }

        private bool LabRoute(Vector3 target,float preferred,long tick,out SurfaceWalkMap.Path route)
        {
            if(SurfaceWalk.PollPickup(player,target,preferred,out route)) return true;
            nextTick=tick+1;
            Status=summary+"\n연구소 보급 경로 조사 중";
            return false;
        }

        // Shared arms can split a final bill between different readers. Once
        // stalled, top up a powered reader that can spend its other colors.
        private bool FinishIdleReader(long remaining,long tick)
        {
            if (!researchOnly || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                !activeResearch.IsLabTech || activeResearch.Items.Length<2 || remaining<=0 ||
                researchLab==null || researchLab.StorageEntity<=0 || !researchLab.ReadyFor(activeResearch.ID) ||
                researchLab.SharedWorkers()<2 || tick<labRouteRetry) return false;
            var sys=factory.factorySystem;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                int target=arm.insertTarget;
                if(arm.id!=i || arm.filter!=0 || arm.bidirectional || arm.pickTarget!=researchLab.StorageEntity ||
                    target<=0 || target>=factory.entityCursor || factory.entityPool[target].id!=target) continue;
                int id=factory.entityPool[target].labId;
                if(id<=0 || id>=sys.labCursor) continue;
                var unit=sys.labPool[id];
                if(unit.id!=id || unit.entityId!=target || !unit.researchMode || unit.replicating ||
                    unit.techId!=activeResearch.ID || unit.matrixServed==null ||
                    FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,target,0)<=0) continue;
                long backed=remaining;
                int color=0, cost=0;
                for(int j=0;j<activeResearch.Items.Length;j++)
                {
                    int item=activeResearch.Items[j], slot=Array.IndexOf(LabComponent.matrixIds,item);
                    if(slot<0 || slot>=unit.matrixServed.Length) { color=0; break; }
                    int price=activeResearch.ItemPoints[j];
                    if(price<=0) { color=0; break; }
                    if(unit.matrixServed[slot]>=price)
                    {
                        backed=Math.Min(backed,unit.matrixServed[slot]/price);
                        continue;
                    }
                    if(color!=0 || player.package.GetItemCount(item)==0) { color=0; break; }
                    color=item;
                    cost=price;
                }
                if(color==0 || backed<=0) continue;
                int balance=unit.matrixServed[Array.IndexOf(LabComponent.matrixIds,color)];
                int count=(int)Math.Min(Math.Min(player.package.GetItemCount(color),
                    (ResearchSupply.LabInputLimit-balance)/3600),ResearchSupply.ItemsNeeded(backed,cost,balance));
                var pos=factory.entityPool[target].pos;
                if(count<=0) continue;
                if(!WithinSelectRange(player,target))
                {
                    if((player.position-pos).sqrMagnitude<=64) continue;
                    SurfaceWalkMap.Path path;
                    if(!LabRoute(pos,5f,tick,out path)) return true;
                    if(path==null) continue;
                    mixedLabWalk=walk=new SurfaceWalk(player,path,pos,5f,8f);
                    heldLabColor=color;
                    Status=summary+"\n마지막 연구분 · 멈춘 연구소에 부족한 큐브 운반 중";
                    return true;
                }
                if(unit.matrixIncServed==null || factory.entityNeeds==null ||
                    target>=factory.entityNeeds.Length || factory.entityNeeds[target]==null ||
                    Array.IndexOf(factory.entityNeeds[target],color)<0 ||
                    InsertCarriedCargo(player,target,color,count)<=0) continue;
                heldLabColor=0;
                researchDeadline=tick+7200;
                Status=summary+"\n마지막 연구분 · 멈춘 연구소에 부족한 큐브 납품";
                return true;
            }
            return false;
        }

        // Reuse the same paid pickup on several consecutive native lab deposits.
        // The floor limit still applies on each arrival. Stock already in the bag
        // is counted once, and cannot be promised to a second courier.
        internal static int ReaderPickup(int bill,int held,long outstanding,int room,int available)
        {
            if (bill<=held || held<0 || room<=0 || available<=0 || outstanding<=held) return 0;
            return (int)Math.Min(Math.Min(room,available),outstanding-held);
        }

        // Once a full parcel is in hand, newly produced cubes belong
        // to the next trip. An unbounded moving target can send the
        // courier back to the first warehouse on every return flight.
        internal static int ReaderParcel(int required,bool shared,bool bulk)
        {
            return shared || bulk ? required : Math.Min(required,ResearchSupply.DeliveryBatch);
        }

        internal static int ReaderRoomLimit(int room,int free,int stack,int peers,int request)
        {
            // Carry colors in turn when they cannot all fit at once.
            int fair=Math.Max(Math.Min(room,stack),room-peers*stack);
            int spare=Math.Max(0,room-(peers+BuilderSlots)*stack);
            return Math.Min(fair,Math.Max(request,spare));
        }

        private int ReaderRoom(int color,int requested,IEnumerable<int> delivery)
        {
            var bag=player.package;
            var proto=LDB.items.Select(color);
            int peers=delivery.Count(id=>id!=color && bag.GetItemCount(id)==0);
            return ReaderRoomLimit(ReactorFuel.Room(bag,proto),StudyCargo.FreeSlots(bag),proto.StackSize,peers,requested);
        }

        internal static int StudyChestLimit(int due,int extra,int room,int colors)
        {
            int share=Math.Min(room,Math.Max(1,room/Math.Max(1,colors)));
            return (int)Math.Min(share,(long)due+extra);
        }

        private void LimitArrival(int[] limits,bool extra)
        {
            if(limits==null) return;
            var chest=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
            int free=StudyCargo.FreeSlots(chest), spare=free%limits.Length;
            if(spare>0 && free<limits.Length)
            {
                var owed=DepotDeliveryLimits();
                if(owed!=null)
                    spare=Math.Max(0,spare-Enumerable.Range(0,limits.Length).Count(k=>limits[k]<=0 && owed[k]>0 &&
                        chest.GetItemCount(activeResearch.Items[k])==0));
            }
            foreach(int i in Enumerable.Range(0,limits.Length).OrderBy(k=>chest.GetItemCount(activeResearch.Items[k])))
            {
                if(limits[i]<=0) continue;
                int id=activeResearch.Items[i];
                var proto=LDB.items.Select(id);
                int partial=ReactorFuel.Room(chest,proto)-free*proto.StackSize;
                long due=(long)limits[i]+(extra ? NextStudyUnits(id) : 0);
                int room=partial+free/limits.Length*proto.StackSize;
                if(spare>0 && Math.Min(due,RemoteIndustry.Spendable(player,id))>room) { room+=proto.StackSize; spare--; }
                limits[i]=(int)Math.Min(due,room);
            }
        }

        private int ChestAllowance(int color,int due)
        {
            int extra=NextStudyUnits(color);
            if (researchLab==null || researchLab.StorageEntity==0)
                return (int)Math.Min(int.MaxValue,(long)due+extra);
            if (factory==null || factory.factoryStorage==null || researchLab.StorageEntity>=factory.entityCursor) return 0;
            int storage=factory.entityPool[researchLab.StorageEntity].storageId;
            if (storage<=0 || storage>=factory.factoryStorage.storageCursor) return 0;
            var chest=factory.factoryStorage.storagePool[storage];
            if (chest==null || chest.entityId!=researchLab.StorageEntity) return 0;
            return StudyChestLimit(due,extra,ReactorFuel.Room(chest,LDB.items.Select(color)),activeResearch.Items.Length);
        }

        private int NextStudyUnits(int color)
        {
            if (Phase==null || activeResearch==null || !Phase.Local(factory)) return 0;
            var owner=RemoteIndustry.Current;
            if (owner==null || owner.Campaign==null || owner.Campaign.Controller==null) return 0;
            int id=owner.Campaign.Controller.FollowingStudy(activeResearch.ID);
            if (id<=0 || history.TechUnlocked(id)) return 0;
            var study=LDB.techs.Select(id);
            int slot=study==null || study.Items==null ? -1 : Array.IndexOf(study.Items,color);
            return slot<0 ? 0 : (int)Math.Min(int.MaxValue,ResearchSupply.ItemsNeeded(
                DysonForecast.HashesRemaining(study,history.TechState(id)),study.ItemPoints[slot],0));
        }

        private int TakeReaderStock(MallStock.Box box,int amount,string via)
        {
            if (amount>0 && researchOnly && activeResearch!=null && activeResearch.IsLabTech &&
                activeResearch.ID==history.currentTech && AutomationActor.IsCompanion &&
                box.Item>=6001 && box.Item<=6005 && (via=="stock" || via=="parallel" || via=="supply"))
            {
                int k=Array.IndexOf(activeResearch.Items,box.Item);
                if (k>=0)
                {
                    long remaining=DysonForecast.HashesRemaining(activeResearch,history.TechState(activeResearch.ID));
                    long paid=StudyCargo.HeldPoints(player,box.Item);
                    if (researchLab!=null && researchLab.ReadyFor(activeResearch.ID)) paid+=researchLab.Points(box.Item);
                    long need=ResearchSupply.ItemsNeeded(remaining,activeResearch.ItemPoints[k],paid);
                    int room=ReaderRoom(box.Item,amount,activeResearch.Items);
                    int bill=ChestAllowance(box.Item,(int)Math.Min(int.MaxValue,need));
                    amount=Math.Min(room,Math.Max(amount,bill));
                }
            }
            int taken=MallStock.Take(player,box,amount);
            if(ReuseThrough>0 && reusedStock==0 && taken>0 && recipe!=null && plannedQuantity>0 &&
                packedInputs.Contains(box.Item) && !box.Shelf && box.Exports==0 && box.Dock==0 &&
                (excludedBoxes==null || !excludedBoxes.Contains(box.Entity)))
            {
                long stamp=FactoryStock.Generation(factory,box.Entity);
                int input=Array.IndexOf(recipe.Items,box.Item), result=Array.IndexOf(recipe.Results,productId);
                if(stamp>0 && stamp<=ReuseThrough && input>=0 && result>=0 && recipe.ResultCounts[result]>0 &&
                    taken>=ProductionSimulation.CoProductForOutput(plannedQuantity,recipe.ResultCounts[result],recipe.ItemCounts[input]) &&
                    FactoryStock.BoxRate(factory,box.Entity)>0) reusedStock=box.Item;
            }
            if (taken>0 && box.Item>=6001 && box.Item<=6005)
                Debug.Log("DSP Layout Planner site search: cube pickup tick="+GameMain.gameTick+" topic="+history.currentTech+
                    " via="+via+" box="+box.Entity+" item="+box.Item+" count="+taken);
            return taken;
        }

        private bool DeliverMixedLabCargo(Dictionary<int,int> cargo, long tick)
        {
            // When the worker is already carrying a useful delivery, unload
            // it before chasing cubes produced since the last pickup.
            bool buffered=researchLab.Buffered;
            if ((buffered || researchLab.Pinned) && (!researchLab.AssignedReader(activeResearch.ID) ||
                history.currentTech!=activeResearch.ID || history.techQueueLength!=1 ||
                history.TechState(activeResearch.ID).curLevel!=activeResearchLevel)) return false;
            // One reader can ask for a color that the depot already holds for
            // the whole study. The chest refuses it, and the worker used to fly
            // for the other color and back with the same cubes for hours.
            if (researchLab.StorageEntity!=0)
            {
                var due=DepotDeliveryLimits();
                if (due!=null)
                {
                    var wanted=new Dictionary<int,int>();
                    foreach (var need in cargo)
                    {
                        int units=Math.Min(need.Value,due[Array.IndexOf(activeResearch.Items,need.Key)]);
                        if (units>0) wanted.Add(need.Key,units);
                    }
                    if (wanted.Count==0) { heldLabColor=0; return false; }
                    cargo=wanted;
                }
            }
            bool bulk=buffered && AutomaticDeliveryStudy==activeResearch.ID &&
                history.TechUnlocked(1303) && researchLab.AssignedReader(activeResearch.ID);
            bool ready = (researchLab.StorageEntity != 0 || researchLab.DirectStudy(activeResearch.ID)) && cargo.All(n =>
                player.package.GetItemCount(n.Key) >= ReaderParcel(n.Value,researchLab.StorageEntity!=0,bulk));
            foreach (var need in cargo)
            {
                if (ready) break;
                int missing = need.Value - RemoteIndustry.Spendable(player,need.Key);
                // Do not turn around for a handful of newly consumed cubes.
                if (missing <= 0 || buffered && missing<ResearchSupply.DeliveryBatch &&
                    RemoteIndustry.Spendable(player,need.Key)>=ResearchSupply.DeliveryBatch) continue;
                int room=ReaderRoom(need.Key,missing,cargo.Keys);
                if (room <= 0) continue;
                if (activeResearch.Items.Length>=2 && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                {
                    // A chest without room for this color takes nothing. Another box does not change that.
                    long hashes=DysonForecast.HashesRemaining(activeResearch,history.TechState(activeResearch.ID));
                    long open=ResearchSupply.ItemsNeeded(hashes,activeResearch.ItemPoints[Array.IndexOf(activeResearch.Items,need.Key)],
                        researchLab.Points(need.Key));
                    if (ChestAllowance(need.Key,(int)Math.Min(int.MaxValue,open))<=RemoteIndustry.Spendable(player,need.Key)) continue;
                }
                var boxes = MallStock.In(factory).Where(b=>b.Entity != researchLab.StorageEntity &&
                    b.Item == need.Key && !PickupBlocked(b.Entity,tick))
                    .OrderByDescending(b=>Math.Min(missing,b.PickupCount(factory)))
                    .ThenBy(b=>(factory.entityPool[b.Entity].pos-player.position).sqrMagnitude);
                foreach (var box in boxes)
                {
                    int available = box.PickupCount(factory);
                    if (available <= 0 || box.Exports > 0 && available < 12) continue;
                    var position = factory.entityPool[box.Entity].pos;
                    if ((position-player.position).sqrMagnitude > 64)
                    {
                        SurfaceWalkMap.Path route;
                        if(!LabRoute(position,5f,tick,out route)) return true;
                        if (route == null) continue;
                        walk = new SurfaceWalk(player,route,position,5f,8f);
                        mixedLabWalk = walk;
                        walkingToBox = box.Entity;
                    }
                    else
                    {
                        int amount=Math.Min(missing,Math.Min(room,available));
                        if (activeResearch.Items.Length>=2 && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                        {
                            long left=DysonForecast.HashesRemaining(activeResearch,history.TechState(activeResearch.ID));
                            int i=Array.IndexOf(activeResearch.Items,need.Key);
                            long units=ResearchSupply.ItemsNeeded(left,activeResearch.ItemPoints[i],researchLab.Points(need.Key));
                            amount=ReaderPickup(need.Value,RemoteIndustry.Spendable(player,need.Key),ChestAllowance(need.Key,(int)Math.Min(int.MaxValue,units)),room,available);
                        }
                        if (amount<=0 || TakeReaderStock(box,amount,buffered ? "chest" : "floor")<=0) continue;
                        heldLabColor=need.Key;
                    }
                    Status = summary + "\n기존 연구소에 필요한 " + LayoutPlanner.ItemName(need.Key) + " 보급";
                    return true;
                }
            }
            if (!cargo.Any(n=>player.package.GetItemCount(n.Key)>0) ||
                buffered && cargo.Any(n=>player.package.GetItemCount(n.Key)==0 &&
                    ReactorFuel.Room(player.package,LDB.items.Select(n.Key))>0)) return false;
            var target = researchLab.StoragePosition;
            if ((player.position-target).sqrMagnitude > 64)
            {
                SurfaceWalkMap.Path path;
                float radius=6f;
                if (researchLab.DirectStudy(activeResearch.ID))
                {
                    int bottom=LabStack.BaseEntity(factory,researchLab.Entity);
                    if (bottom<=0) return false;
                    if (bottom!=researchLab.Entity) { target=factory.entityPool[bottom].pos; radius=3f; }
                }
                if(!LabRoute(target,radius,tick,out path)) return true;
                if (path == null) return false;
                if (!buffered && researchLab.DirectStudy(activeResearch.ID) && !researchLab.ApproachFloor(tick))
                {
                    heldLabColor=0;
                    return false;
                }
                walk = new SurfaceWalk(player,path,target,radius,radius==3f ? 4f : 8f);
                mixedLabWalk = walk;
                Status = summary + "\n기존 연구소로 부족한 큐브 운반 중";
                return true;
            }
            int delivered = 0;
            var limits=DepotDeliveryLimits();
            if(limits!=null)
                for(int i=0;i<limits.Length;i++)
                {
                    int units;
                    cargo.TryGetValue(activeResearch.Items[i],out units);
                    limits[i]=Math.Min(limits[i],units);
                }
            LimitArrival(limits,true);

            foreach (var entry in cargo)
            {
                int left=Math.Min(entry.Value,RemoteIndustry.Spendable(player,entry.Key));
                if (researchLab.StorageEntity != 0)
                {
                    if(limits!=null)
                    {
                        int limit=limits[Array.IndexOf(activeResearch.Items,entry.Key)];
                        left=Math.Min(RemoteIndustry.Spendable(player,entry.Key),limit);
                    }
                    if (left > 0) delivered += MoveToStorage(researchLab.StorageEntity, entry.Key, left);
                    continue;
                }
                while (left>0)
                {
                    int ask=Math.Min(left,ResearchSupply.DeliveryBatch);
                    int accepted=InsertCarriedCargo(player,researchLab.Entity,entry.Key,ask);
                    delivered+=accepted; left-=accepted;
                    if (accepted!=ask) break;
                }
            }
            if (delivered>0) { heldLabColor=0; researchLab.Received(); }
            if (delivered > 0) Status = summary + "\n기존 연구소에 부족한 큐브 " + delivered + "개 납품";
            return delivered > 0;
        }

        internal struct CargoReceipt
        {
            internal int Requested, Taken, Accepted, Returned, InputInc, RemainderInc, Before, After;
            internal bool Balanced
            {
                get { return After == P.BagAfter(Before,Taken,Accepted,Returned,InputInc,RemainderInc); }
            }
        }

        internal static int InsertCarriedCargo(Player player, int entity, int item, int requested)
        {
            CargoReceipt receipt;
            return InsertCarriedCargoWithReceipt(player,entity,item,requested,out receipt);
        }

        internal static int InsertCarriedCargoWithReceipt(Player player, int entity, int item, int requested, out CargoReceipt receipt)
        {
            return PayMachine(player,entity,item,requested,ResearchSupply.DeliveryBatch,out receipt);
        }

        // Manual inventory access uses PlayerAction_Inspect's prefab range, even on a tall stack.
        internal static bool WithinSelectRange(Player actor,int entity)
        {
            var f=actor==null ? null : actor.factory;
            float reach=SelectRange(f,entity);
            return reach>0 && (actor.position-f.entityPool[entity].pos).sqrMagnitude<=reach*reach;
        }

        internal static float SelectRange(PlanetFactory f,int entity)
        {
            if(f==null || f.entityPool==null || entity<=0 || entity>=f.entityCursor ||
                entity>=f.entityPool.Length || f.entityPool[entity].id!=entity) return 0;
            var proto=LDB.items.Select(f.entityPool[entity].protoId);
            return proto==null || proto.prefabDesc==null ? 35f : proto.prefabDesc.selectDistance;
        }

        // InsertInto is a sorter primitive. Manual feeding has separate limits in EntityFastFillIn.
        internal static int ManualRoom(PlanetFactory f,int entity,int item)
        {
            if(f==null || f.factorySystem==null || f.entityPool==null || entity<=0 ||
                entity>=f.entityCursor || entity>=f.entityPool.Length || f.entityPool[entity].id!=entity) return 0;
            var e=f.entityPool[entity];
            var sys=f.factorySystem;
            if(e.assemblerId>0 && e.assemblerId<sys.assemblerCursor)
            {
                if(sys.assemblerPool==null || e.assemblerId>=sys.assemblerPool.Length) return 0;
                var a=sys.assemblerPool[e.assemblerId];
                var recipe=a.recipeExecuteData;
                if(a.entityId!=entity || recipe==null || recipe.requires==null || recipe.requireCounts==null || a.served==null) return 0;
                int i=Array.IndexOf(recipe.requires,item);
                if(i<0 || i>=recipe.requireCounts.Length || i>=a.served.Length) return 0;
                return recipe.requireCounts[i]*(a.recipeType==ERecipeType.Smelt ? 50 : 20)-a.served[i];
            }
            if(e.labId<=0 || e.labId>=sys.labCursor || sys.labPool==null || e.labId>=sys.labPool.Length) return 0;
            var lab=sys.labPool[e.labId];
            if(lab.entityId!=entity) return 0;
            if(lab.researchMode)
            {
                int i=item-6001;
                return i<0 || i>=6 || lab.matrixServed==null || i>=lab.matrixServed.Length ? 0 : 100-lab.matrixServed[i]/3600;
            }
            if(!lab.matrixMode || lab.recipeExecuteData==null || lab.recipeExecuteData.requires==null || lab.served==null) return 0;
            int slot=Array.IndexOf(lab.recipeExecuteData.requires,item);
            return slot<0 || slot>=lab.served.Length ? 0 : 100-lab.served[slot];
        }

        internal static int PayMachine(Player player,int entity,int item,int requested,int limit,out CargoReceipt receipt)
        {
            receipt = new CargoReceipt { Requested = requested, Before = player.package.GetItemCount(item) };
            receipt.After = receipt.Before;
            int count = Math.Min(RemoteIndustry.Spendable(player,item),Math.Min(Math.Min(100,limit),requested)), inc;
            if (count <= 0) return 0;
            if(!WithinSelectRange(player,entity)) return 0;
            int room=ManualRoom(player.factory,entity,item);
            if(room<=0) return 0;
            if(count>room)
            {
                Debug.Log("DSP Layout Planner site search: manual cap entity="+entity+" item="+item+" ask="+count+" room="+room);
                count=room;
            }
            player.package.TakeTailItems(ref item,ref count,out inc);
            receipt.Taken = count;
            receipt.InputInc = receipt.RemainderInc = inc;
            if (count == 0) return 0;
            try
            {
                if (inc < 0 || inc > byte.MaxValue) return 0;
                byte remainder;
                receipt.Accepted = player.factory.InsertInto(entity,0,item,(byte)count,(byte)inc,out remainder);
                receipt.RemainderInc = remainder;
                return receipt.Accepted;
            }
            finally
            {
                if (receipt.Accepted < count)
                    receipt.Returned = player.TryAddItemToPackage(item,count-receipt.Accepted,receipt.RemainderInc,true,entity);
                receipt.After = player.package.GetItemCount(item);
            }
        }

        private const int WindLot=6;
        private bool windBatch;

        // Only independent turbine placements may start before the whole
        // layout is funded. Expedition and mixed kits still need every part.
        internal static int WindRequest(int total,int held,bool local)
        {
            if (total<=0 || held<0 || held>=total) return total;
            return local ? Math.Min(total,WindLot) : held+Math.Min(total-held,WindLot);
        }

        private bool LocalWindBank()
        {
            return standalone && !ExpeditionEquipment && steps!=null && steps.Length>0 &&
                stockBill==null && expansionBudget==null && mineBeltBill==null && coast==null &&
                bill!=null && bill.Count==1 && bill.ContainsKey(2203) &&
                steps.All(g=>g.Length==1 && g[0].item.ID==2203 && g[0].desc.windForcedPower);
        }

        // Waiting is a scheduling state only. The parent keeps the complete
        // bill, its construction record and its installation claims. No
        // inventory is credited on a timer or on the strength of a quote.
        private long benchUntil;
        private bool handKit;
        private int watchItem,watchBox,watchBuffered;
        private long lineNote;
        private double HandSeconds(FabricationPlan.Work[] work)
        {
            double ticks=0;
            foreach(var step in work)
                if(step.Recipe!=null && step.Recipe.Handcraft) ticks+=(double)step.Batches*step.Recipe.Duration;
            return ticks/60/Math.Max(1,player.mecha.replicateSpeed);
        }
        private bool WaitForBench(FabricationPlan.Work next,long tick)
        {
            // UseCell also declines a lot with no usable input or output room.
            // Leave those cases to the ordinary kit and cargo checks.
            int rounds=Math.Min(80,next.Batches);
            for(int i=0;i<next.Recipe.Inputs.Length;i++)
                rounds=Math.Min(rounds,RemoteIndustry.Spendable(player,next.Recipe.Inputs[i])/next.Recipe.Counts[i]);
            if(rounds<=0 || FittingCrafts(player.package,next.Item,next.Recipe,rounds)<=0) return false;
            if(benchUntil==0) benchUntil=tick+1800;
            if(tick<benchUntil)
            {
                Status=summary+"\n작업대에서 "+LayoutPlanner.ItemName(next.Item)+" 만들 준비 중";
                nextTick=Math.Min(benchUntil,tick+60);
                return true;
            }
            if(StockOnly) throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(next.Item)+" 작업대 대기 시간 초과") { NoBench=true };
            handKit=true;
            if (AutomationActor.IsCompanion) CompanionNews.Tell("bench.hand",next.Item,next.Units);
            Workshops shops;
            string cause=!history.ItemUnlocked(2303) ? "locked" : cellKit ? "bench kit" :
                craftShops.TryGetValue(factory,out shops) && tick<shops.Retry ? "retry" : "no site";
            Debug.Log("DSP Layout Planner site search: bench unavailable by hand item="+next.Item+
                " units="+next.Units+" cause="+cause);
            return false;
        }

        private bool lockerReported;
        private bool StowTripCargo(int wanted,Dictionary<int,int> requirements,long tick,FabricationPlan.Work[] work)
        {
            if(!ExpeditionEquipment || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                factory==null || player.factory!=factory || factory.factoryStorage==null ||
                newLocker!=null || lockerJob!=null || cellKit ||
                StudyCargo.FreeSlots(player.package)>0) return false;
            // StowSurplus skips building stacks. Use the same isolated paid
            // locker and walking path, reserving every input of the open kit.
            var reserve=requirements.ToDictionary(p=>p.Key,p=>(long)p.Value);
            foreach(var w in work)
            {
                if(w.Recipe==null) continue;
                for(int k=0;k<w.Recipe.Inputs.Length;k++)
                {
                    int id=w.Recipe.Inputs[k];
                    long due; reserve.TryGetValue(id,out due);
                    reserve[id]=due+(long)w.Batches*w.Recipe.Counts[k];
                }
            }
            var loose=new Dictionary<int,int>();
            var bag=player.package;
            var kitParts=LogisticsBench.KitParts(factory,player);
            for(int i=0;i<bag.size-bag.bans;i++)
            {
                var slot=bag.grids[i];
                int id=slot.itemId,kit;
                if(id<=0 || id==wanted || slot.filter!=0 || slot.count<=0 || id==CompanionLocker.Chest ||
                    reserve.ContainsKey(id) || bill!=null && bill.ContainsKey(id) ||
                    stockBill!=null && stockBill.ContainsKey(id) || mineBeltBill!=null && mineBeltBill.ContainsKey(id) ||
                    !ByThePiece(id) || kitParts.TryGetValue(id,out kit) && bag.GetItemCount(id)-slot.count<kit ||
                    RemoteIndustry.Spendable(player,id)<bag.GetItemCount(id) || ReactorFuel.Routine(id)) continue;
                loose[id]=slot.count;
            }
            if(loose.Count==0 || CompanionLocker.Stores(factory).Any(s=>FactoryStock.Foreign(factory,s.entityId)) ||
                !PlanLocker(loose,reserve,tick)) return false;
            if(!lockerReported) Debug.Log("DSP Layout Planner site search: trip locker tick="+tick+" need="+wanted);
            lockerReported=true;
            return true;
        }

        private int parkedItem,stockBefore;
        private long stockSince;
        private long waitingReceipt;
        internal bool StockParked
        {
            get { return parkedItem>0 || waitingReceipt!=0 || fabrication!=null && fabrication.Parked ||
                mineBuilder!=null && mineBuilder.StockParked || pickupDepot!=null && pickupDepot.StockParked ||
                refill!=null && refill.StockParked || motorBuild!=null && motorBuild.StockParked ||
                cellBuild!=null && cellBuild.StockParked; }
        }

        private void WaitStock(int item,long tick)
        {
            if (parkedItem!=0 || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                player.factory!=factory || researchOnly || RemoteIndustry.Current==null ||
                !RemoteIndustry.Current.Scaling || !history.TechUnlocked(1605)) return;
            stockSince=tick;
            parkedItem=item;
            stockBefore=RemoteIndustry.Spendable(player,item);
            Debug.Log("DSP Layout Planner site search: stock park tick="+tick+
                " item="+item+" held="+stockBefore+" goal="+productId);
        }

        private void CheckStock(long tick)
        {
            if (parkedItem==0) return;
            int now=RemoteIndustry.Spendable(player,parkedItem);
            if (now<=stockBefore) return;
            Debug.Log("DSP Layout Planner site search: stock resume tick="+tick+" since="+stockSince+
                " item="+parkedItem+" held="+now+" delta="+(now-stockBefore));
            parkedItem=0;
        }

        internal RemoteProject FuelTrip;
        // Do useful work on this same bill while the nearby steel tail refills.
        // Only reorder a paid raw-material smelt. Leave the normal forge,
        // capacity checks and the belt's original stall deadline in charge.
        private FabricationPlan.Work TailSmelt(FabricationPlan.Work[] work,Dictionary<int,int> required,
            SurfaceOutlet[] sources)
        {
            if(!sources.Any(s=>(s.Position-player.position).sqrMagnitude<=64f && !s.HasCargo(factory))) return null;
            foreach(var step in work)
            {
                var r=step.Recipe;
                if(r==null || !r.Handcraft || r.Inputs.Length!=1 || r.Counts[0]<=0 ||
                    r.Inputs[0]!=1005 && r.Inputs[0]!=1001 || step.Item!=1108 && step.Item!=1110 && step.Item!=1102) continue;
                int reserve;
                required.TryGetValue(r.Inputs[0],out reserve);
                int batches=Math.Min(step.Batches,EmergencyCraftLimit);
                if(batches>0 && RemoteIndustry.Spendable(player,r.Inputs[0])-reserve>=batches*r.Counts[0] &&
                    ReactorFuel.Room(player.package,LDB.items.Select(step.Item))>=batches*r.Output &&
                    ReactorFuel.Room(player.package,LDB.items.Select(1103))>=work[0].Units &&
                    StudyCargo.FreeSlots(player.package)>=2) return step;
            }
            return null;
        }

        private bool PrepareSupplies(Dictionary<int, int> requirements, long tick)
        {
            var bound=benchBound;
            var priorBill=benchBill;
            benchBound=null; benchBill=null;
            CheckStock(tick);
            MechaForge forge = player.mecha.forge;
            if (craft != null)
            {
                if (forge.tasks.Contains(craft))
                {
                    ForgeTask head = forge.tasks[0];
                    if (head != forgeHead || head.tick != forgeHeadTick || head.count != forgeHeadCount)
                    {
                        forgeHead = head;
                        forgeHeadTick = head.tick;
                        forgeHeadCount = head.count;
                        deadline = tick + 3600;
                    }
                    if (tick >= deadline && ExpeditionEquipment && AutomationActor.IsCompanion)
                    {
                        if(tick-deadline>=72000)
                            throw new ProductionSiteUnavailable("출장 준비를 잠시 미뤘어");
                        nextTick=tick+60;
                        return false;
                    }
                    if (tick >= deadline)
                        throw new InvalidOperationException("이카루스 제작이 60초 동안 진행되지 않았습니다. " + LDB.recipes.Select(head.recipeId).name +
                            " · 기체 에너지 " + (player.mecha.coreEnergy / 1000000).ToString("0.##") + " MJ");
                    if(craftPickup!=null && walk==null && (FuelTrip==null || craftPickup.Item!=1802)) FinishCraftPickup(tick);
                    return false;
                }
                if (craft.recipeId==39 && kitOpened>0)
                {
                    Debug.Log("DSP Layout Planner site search: collider ready tick="+tick+" row="+recipe.ID+
                        " start="+kitOpened+" held="+player.package.GetItemCount(2310));
                    kitOpened=0;
                }
                craft = null;
                forgeHead = null;
                // The walk can outlast the craft that it overlapped. What lies at its end is still on the bill.
                if(craftPickup!=null && walk==null && craftPickup.Dock==null &&
                    (FuelTrip==null || craftPickup.Item!=1802) && FinishCraftPickup(tick)) return false;
                craftPickup=null;
            }

            if (craftLot!=null && !AdvanceLot(tick)) return false;

            // Keep the full saved bill and reactor reservation. Quote only the
            // unfinished equipment to every router, including forge pickups.
            int rods;
            if(FuelTrip!=null && requirements==bill && bill.TryGetValue(1802,out rods) &&
                RemoteIndustry.Spendable(player,1802)<rods)
            {
                if(bill.Any(p=>p.Key!=1802 && RemoteIndustry.Spendable(player,p.Key)<p.Value))
                {
                    requirements=new Dictionary<int,int>(bill);
                    requirements.Remove(1802);
                }
                else if(forge.tasks.Count!=0)
                {
                    if(forgeHead==null) { forgeHead=forge.tasks[0]; deadline=tick+72000; }
                    if(tick>=deadline) throw new ProductionSiteUnavailable("expedition forge timeout");
                    nextTick=tick+30;
                    return false;
                }
                else
                {
                    forgeHead=null;
                    if(!FuelTrip.RefitFuel(bill)) throw new ProductionSiteUnavailable("fuel load deferred");
                    // A field replaces the plant on this same bill. Quote the
                    // newly required generators before routing any refills.
                    if(bill.Any(p=>p.Key!=1802 && RemoteIndustry.Spendable(player,p.Key)<p.Value)) return false;
                }
            }

            if(AutomationActor.IsCompanion && requirements==stockBill && StudyTransfers!=null)
                OpenStudyInlets(requirements);
            if (bound==null && TakeStudyInput(requirements,tick)) return false;
            if (bound==null && StageSources!=null && stockBill!=null && requirements==stockBill &&
                CollectStageInput(requirements,tick)) return false;
            bool finite=FiniteStudy && researchOnly && activeResearch==requestedStudy && history.currentTech==requestedStudy.ID;
            // Finish a one- or two-plant repair with the paid construction bill.
            // The normal planner still procures each ingredient and charges each craft.
            int plantCount;
            if (Scoped && !CommissioningPower && history.TechUnlocked(1605) && requirements==bill &&
                bill!=null && !researchOnly && expansionBudget==null && relayDestination==null &&
                (bill.TryGetValue(ThermalFuelBudget.Plant,out plantCount) || bill.TryGetValue(2203,out plantCount)) &&
                plantCount>0 && plantCount<=2 && !(bill.ContainsKey(2203) && bill.ContainsKey(ThermalFuelBudget.Plant)) &&
                bill.Keys.All(id=>id==ThermalFuelBudget.Plant || id==2203 || id>=2011 && id<=2013 ||
                    id>=2001 && id<=2003 || id==2201))
                CommissioningPower=true;
            bool openingKit = StockOnly || BlockKit!=null || finite || OpeningKit(requirements);
            int turbines;
            bool windOrder=AutomationActor.IsCompanion && player==AutomationActor.Current && !researchOnly &&
                relayDestination==null && expansionBudget==null && requirements.ContainsKey(2203) &&
                // The autonomous district planner already stages at most twelve.
                // Keep those paid, small campaign kits on their native schedule.
                (requirements[2203]>PlanetPowerSites.MaxAdditions || windBatch ||
                 RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling);
            if (AutomationActor.IsCompanion && requirements.ContainsKey(2203) && requirements==bill &&
                RemoteIndustry.Current!=null && factory.powerSystem!=null && this.steps!=null &&
                !ExpeditionEquipment && ChargeItem==0 && !WindRetirement.Fits(factory,Unbuilt().ToArray(),this) &&
                !HasCommittedConstruction)
                throw new ProductionSiteUnavailable("전력망 전환 중 · 임시 풍력 증설 한도 도달")
                    { PowerShortage=true };
            if (windOrder && requirements.TryGetValue(2203,out turbines) && turbines>WindLot)
            {
                int have=player.package.GetItemCount(2203);
                bool local=requirements==bill && LocalWindBank();
                int target=WindRequest(turbines,have,local);
                if (target<turbines)
                {
                    // Reprice only the next lot. Preserve the original order,
                    // its construction steps and any departure bill.
                    requirements=new Dictionary<int,int>(requirements);
                    requirements[2203]=target;
                    if (local) windBatch=true;
                }
            }
            if (!openingKit && FollowingStudyOrders > 0 && PrepareBeltSupply(requirements)) return false;
            if (requirements.All(entry => RemoteIndustry.Spendable(player,entry.Key) >= entry.Value))
            {
                pickupProgress.Reset();
                if(NetworkKit) BlockKit.RememberKit(this,requirements,Array.Empty<FabricationPlan.Work>());
                if (StarterWorkshop && PickingUpWorkshopPlates(tick)) return false;
                return true;
            }

            if (relayDestination != null && relayDestination.PerStudyLot > 0 && relayDestination.Upstream != null)
            {
                int held = RemoteIndustry.Spendable(player,relayDestination.Item);
                if (held > 0 && (relayDestination.Bill!=null || !relayDestination.Upstream.HasCargo(factory) && ParcelDone(tick,held)))
                {
                    // A last partial pickup at sunset can already keep the
                    // consumer running. Leave the rest on the unpaid balance.
                    relayQuantity = Math.Min(relayQuantity, held);
                    return true;
                }
            }
            if (relayDestination != null && relayDestination.StudyWarehouse)
            {
                if (relayDestination.HydrogenReserve && relayDestination.Item==1120 && AutomationActor.IsCompanion &&
                    player==AutomationActor.Current && player.factory==factory && RemoteIndustry.Current!=null &&
                    RemoteIndustry.Current.Campaign!=null && RemoteIndustry.Current.Campaign.Local(factory) &&
                    FactoryStock.InstallationNeeds(factory).Due(1120)==0 && relayDestination.Intact())
                {
                    int held=player.package.GetItemCount(1120);
                    int room=StudyCargo.ParcelRoom(player,LDB.items.Select(1120));
                    if (room<relayQuantity-held)
                    {
                        if (held+room<=0) throw new ProductionSiteUnavailable("연구 큐브 반환 공간 확보 중");
                        bill[1120]=relayQuantity=held+room;
                        if (held==relayQuantity) return true;
                    }
                    if (TakeFluidSurplus(tick,1120,room,relayQuantity-held,held)) return false;
                }
                if(relayDestination.Import!=null)
                {
                    if(!FetchStudyImport()) throw new ProductionSiteUnavailable("연구 공장에 보충할 수입 재고가 바뀌었습니다.");
                    return walk==null && RemoteIndustry.Spendable(player,relayDestination.Item)>=relayQuantity;
                }
                if (!FetchStudyStock(tick,relayDestination.Item,relayQuantity,relayDestination.EntityId,true))
                    throw new ProductionSiteUnavailable("연구 공장에 보충할 재고 또는 운반 경로가 바뀌었습니다.");
                return false;
            }

            // Do not pull a paid intermediate back off a running matrix line to
            // handcraft the same order while waiting for the next sorter pulse.
            if (researchOnly && (ExpectedStudyItem > 0 || onlyStudyDelivery))
            {
                int skip = researchLab == null ? 0 : researchLab.StorageEntity;
                foreach (var need in requirements)
                {
                    if (!onlyStudyDelivery && need.Key != ExpectedStudyItem ||
                        RemoteIndustry.Spendable(player,need.Key) >= need.Value) continue;
                    if (FetchStudyStock(tick,need.Key,need.Value,skip,false)) return false;
                    NoStudyCargo = true;
                    nextTick = tick + 15;
                    Status = summary + "\n" + LayoutPlanner.ItemName(need.Key) + " 생산 중 · 다음 연구분 입고 대기";
                    return false;
                }
            }

            int oilBill;
            if (bound==null && (relayDestination!=null || requirements==stockBill) && requirements.TryGetValue(1114,out oilBill) &&
                CollectOilReserve(tick,oilBill-player.package.GetItemCount(1114))) return false;
            long quoteAt=System.Diagnostics.Stopwatch.GetTimestamp();
            // Reuse only successful checks of the very same outlet in this quote.
            // An older offer on the same entity can have different cargo or terms.
            bool sliceKit=BlockKit!=null && PlayerStock.SliceHome(factory);
            HashSet<SurfaceOutlet> open=null;
            IEnumerable<SurfaceOutlet> outlets = inventorySources;
            if (relayDestination == null || relayDestination.Upstream == null)
            {
                var live=FactoryStock.In(factory);
                if(sliceKit)
                {
                    BlockKit.TraceDetail(".outlets.live",quoteAt);
                    open=new HashSet<SurfaceOutlet>(live);
                }
                outlets = outlets.Concat(live);
                if (stockFeeders != null)
                    outlets = outlets.Concat(stockFeeders.Where(feeder => feeder.Upstream != null).Select(feeder => feeder.Upstream));
            }
            SurfaceOutlet[] known = outlets.Where(source => open!=null && open.Contains(source) ||
                FactoryStock.Available(factory, source)).GroupBy(source => source.EntityId)
                .Select(group => group.First()).ToArray();
            var available = known.ToLookup(source => source.ItemId);
            var reachable = new Dictionary<int, SurfaceOutlet[]>();
            Func<int, SurfaceOutlet[]> nearby = item =>
            {
                SurfaceOutlet[] result;
                if (!reachable.TryGetValue(item, out result))
                    reachable.Add(item, result = available[item].Where(CanCollect).ToArray());
                return result;
            };
            if(BlockKit!=null) BlockKit.TraceDetail(".outlets",quoteAt);
            quoteAt=System.Diagnostics.Stopwatch.GetTimestamp();
            var counts=sliceKit ? new Dictionary<MallStock.Box,int>() : null;
            Func<MallStock.Box,int> pickupCount=box=>{
                if(counts==null) return box.PickupCount(factory);
                int count;
                if(!counts.TryGetValue(box,out count)) counts[box]=count=box.PickupCount(factory);
                return count;
            };
            var warehouses = MallStock.In(factory).Where(b => b.Exports == 0 || pickupCount(b) >= 12);
            if (requirements.Keys.Any(k => ItemProto.kFuelAutoReplenishIds.Contains(k)))
                warehouses = warehouses.Concat(FuelDepot.Stores(factory)).GroupBy(b => b.Entity).Select(group => group.First());
            if(NetworkKit) warehouses=BlockKit.KitBoxes(warehouses);
            // Several player towers can offer the same item. Ask once while
            // indexing this quote. RouteKit and pickup still price live slots.
            var stocked=NetworkKit && sliceKit ? new Dictionary<int,bool>() : null;
            Func<int,bool> supplied=item=>{
                if(stocked==null) return BlockKit.Stock(item)!=null;
                bool found;
                if(!stocked.TryGetValue(item,out found)) stocked[item]=found=BlockKit.Stock(item)!=null;
                return found;
            };
            bool cells=NetworkKit && BlockKit.CollectorKit && requirements.ContainsKey(2206);
            warehouses = warehouses.Concat(PlayerStock.Shelves(factory).Where(b => cells || !NetworkKit || b.Dock==0 || !supplied(b.Item)));
            var boxes = warehouses.ToLookup(box => box.Item);
            if(BlockKit!=null) BlockKit.TraceDetail(".warehouses",quoteAt);
            quoteAt=System.Diagnostics.Stopwatch.GetTimestamp();
            var stores = new Dictionary<int, BoxPickup[]>();
            SurfaceWalkMap pickupMap = null;
            Vector3 here = player.position, up = here.normalized;
            float walkSpeed = CompanionTransit.WalkSpeed(player);
            float fastestPickup = AutomationActor.IsCompanion && player.mecha.thrusterLevel > 0 ? 2.5f * walkSpeed : walkSpeed;
            ILookup<int,MallStock.Box> lent=null;
            Func<int, BoxPickup[]> depots = item =>
            {
                BoxPickup[] choices;
                if (stores.TryGetValue(item, out choices)) return choices;
                var found = new List<BoxPickup>();
                foreach (var box in lent==null ? boxes[item] : boxes[item].Concat(lent[item]))
                {
                    if (!CanCollectBox(box,tick,pickupCount) || finite && !MallStock.StudySource(factory,box)) continue;
                    var position = factory.entityPool[box.Entity].pos;
                    var direction = position.normalized;
                    // Distance to the ray through the box lower-bounds both a surface arc and a
                    // retraced 3-D walk. Allow the full 8 m pickup reach plus 1 m for float rounding.
                    float radius = Math.Min(planet.realRadius, Math.Min(here.magnitude, position.magnitude));
                    float lateral = Vector3.Dot(up, direction) < 0 ? radius : radius * Vector3.Cross(up, direction).magnitude;
                    found.Add(new BoxPickup { Box = box, Count = finite ? MallStock.StudyPickup(factory,box) : pickupCount(box),
                        Rate = box.Exports == 0 ? FactoryStock.RefillRate(factory, box.Entity) : 0,
                        WalkSeconds = (position - here).sqrMagnitude > 64f ? -1 : 0,
                        MinimumWalk = Math.Max(0, lateral - 9f) / fastestPickup, Order = found.Count });
                }
                return stores[item] = found.OrderBy(c => c.MinimumWalk).ToArray();
            };
            Func<BoxPickup, bool> canReach = candidate =>
            {
                if (candidate.WalkSeconds < 0)
                {
                    if (!AutomationActor.IsCompanion && pickupMap == null) pickupMap = SurfaceGround.Survey(planet, here);
                    candidate.WalkSeconds = PickupDistance(candidate.Box.Entity, tick, pickupMap,
                        factory.entityPool[candidate.Box.Entity].pos, 5f, out candidate.Path) / walkSpeed;
                }
                return !double.IsPositiveInfinity(candidate.WalkSeconds);
            };
            // Like LazyPRM, omit only known failures when quoting the bill. Verify
            // contenders in increasing lower-bound order before choosing a trip.
            Func<BoxPickup,bool> possible = AutomationActor.IsCompanion ?
                new Func<BoxPickup,bool>(candidate=>!SurfaceWalk.UnreachableDepot(factory,candidate.Box.Entity)) : canReach;
            Func<int, bool> warehouse = item => depots(item).Any(possible);
            var recipes = new Dictionary<int, FabricationPlan.Recipe[]>();
            var planner = new FabricationPlan(id=>RemoteIndustry.Spendable(player,id), item =>
            {
                FabricationPlan.Recipe[] choices;
                if (!recipes.TryGetValue(item, out choices))
                    recipes.Add(item, choices = ReadFabricationRecipes(item).Where(r=>!finite || r.Handcraft).ToArray());
                return choices;
            }, item => warehouse(item) || BlockKit!=null && (supplied(item) ||
                BlockKit.NetworkPart(item) && !FabricationRecipes(history,item,false).Any()) ||
                !finite && nearby(item).Length != 0, PrepayEquipment);
            FabricationPlan.Work[] work = KitLots(planner.Build(requirements));
            if(AutomationActor.IsCompanion && player==AutomationActor.Current && !StockOnly && BlockKit==null && HandSeconds(work)>=10)
            {
                // Parts that a cube line has in plenty. Take them when the way
                // there costs less than the hand work they save.
                lent=MallStock.LineBoxes(factory).ToLookup(b=>b.Item);
                var goods=lent.Select(g=>g.Key).ToArray();
                double byHand=HandSeconds(work),trip=double.PositiveInfinity;
                FabricationPlan.Work[] other=null;
                if(work.Any(w=>w.Recipe!=null && lent.Contains(w.Item)))
                {
                    foreach(int item in goods) stores.Remove(item);
                    other=KitLots(planner.Build(requirements));
                    trip=0;
                    foreach(var step in other)
                    {
                        if(step.Recipe!=null || !lent.Contains(step.Item)) continue;
                        var offers=depots(step.Item).Where(possible).ToArray();
                        if(offers.Sum(o=>(long)o.Count)*2<step.Units) { trip=double.PositiveInfinity; break; }
                        trip+=offers.Min(o=>o.Box.Lent ? 2*o.MinimumWalk+3 : 0);
                    }
                }
                if(other!=null && HandSeconds(other)+trip+5<byHand)
                {
                    work=other;
                    if(tick>=lineNote)
                    {
                        lineNote=tick+600;
                        Debug.Log("DSP Layout Planner site search: line stock tick="+tick+" items="+
                            string.Join(",",other.Where(w=>w.Recipe==null && lent.Contains(w.Item)).Select(w=>w.Item+"x"+w.Units).ToArray())+
                            " hand="+byHand.ToString("0")+" then="+HandSeconds(other).ToString("0")+" trip="+trip.ToString("0"));
                    }
                }
                else
                {
                    lent=null;
                    foreach(int item in goods) stores.Remove(item);
                }
            }
            if(BlockKit!=null) BlockKit.TraceDetail(".recipes",quoteAt);
            if (BlockKit!=null) NoteCraftFuel(work);
            // Pay for a receiver's alloy in small lots. A single quote for
            // both vehicles can fill every slot with acid before any steel
            // arrives. Reprice the complete bill after each physical trip.
            if (ExpeditionEquipment && CommissioningPower && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.ScalingSupply && RemoteIndustry.Current.GreenReceipt>0 &&
                requirements.ContainsKey(StationSupply.StationItem) &&
                requirements.ContainsKey(StationSupply.ShipItem) &&
                work.Any(w=>w.Item==1107 && w.Recipe!=null && w.Units>20))
                work=planner.Build(new Dictionary<int,int>{{1107,RemoteIndustry.Spendable(player,1107)+20}});
            counts=null; stocked=null; // RouteKit and pickup can change live stock.
            if (parkedItem>0 && !work.Any(w=>w.Item==parkedItem))
                parkedItem=0; // Repriced after a changed requirement or a finished alternative.
            var bench=chosenBench;
            bool atCell=!handKit && CellOrder(work,tick);
            bool buildSmelters;
            bool atSmelter=SmeltOrder(work,tick,out buildSmelters);
            // A new offer can turn even the intended product into a pickup. Check the
            // bill and the live bench before giving that walk its one loading attempt.
            bool arrived=bound!=null && !handKit && bench!=null && tick>=(Smelters(bench) ? Shops().SmeltRetry : Shops().Retry) && bench==chosenBench &&
                (player.position-CellCenter(bench)).sqrMagnitude<=100f &&
                priorBill.Count==requirements.Count && priorBill.All(p=>requirements.ContainsKey(p.Key) && requirements[p.Key]==p.Value) &&
                work.Where(w=>w.Item==bound.Item && (w.Recipe==null || w.Recipe.Id==bound.Recipe.Id))
                    .Sum(w=>(long)w.Units)>(long)(bound.Batches-1)*bound.Recipe.Output;
            if(arrived && (bound.Item!=ItemProto.stationCollectorId || RemoteGas.CanSubmit(player,LDB.recipes.Select(bound.Recipe.Id))) &&
                LoadBench(bound,tick,bench,0))
            {
                benchUntil=0;
                SmeltOverlap(work,requirements);
                CellLog("arrival item="+bound.Item);
                return false;
            }
            if((atCell || atSmelter || arrived) && RecoverCell(tick)) return false;
            if(NetworkKit)
            {
                BlockKit.RememberKit(this,requirements,work);
                if(cells && GatherCells(work,requirements,depots,possible,canReach,tick)) return false;
                // A funded handcraft can overlap the first leg of the circuit.
                var ready=ReadyExpeditionStep(work,requirements);
                quoteAt=System.Diagnostics.Stopwatch.GetTimestamp();
                bool routed=(atCell || atSmelter || ready.Recipe==null || !ready.Recipe.Handcraft || BenchStep(ready,work)) && RouteKit(work,tick,0);
                BlockKit.TraceDetail(".route",quoteAt);
                if(routed) return false;
            }
            if (WaitForMotors(tick,ref work)) return false;
            if (!StockOnly && (BidMotors(work,known,tick) || !NetworkKit && ComponentRoute(work,tick))) return false;
            if (!StockOnly && ColliderBill(work,tick)) return false;
            if (OpeningExport(requirements))
            {
                // One live surplus parcel per plan. The next quote sees the
                // actual bag again, including parts committed to the forge.
                foreach (var part in work.Where(w=>w.Recipe!=null && w.Recipe.Handcraft && KitMaterial(w.Item))
                    .OrderByDescending(w=>w.Recipe.Duration))
                    if (KitStock(tick,part.Item,Math.Min(part.Units,(BulkExpedition ? 40 : EmergencyCraftLimit)*part.Recipe.Output),true))
                        return false;
            }
            if(CollectFinished(work,tick,depots)) return false;
            if(!openingKit && ExpeditionEquipment && AutomationActor.IsCompanion &&
                (requirements.ContainsKey(2301) || requirements.ContainsKey(2203)) &&
                requirements.All(p=>p.Value-RemoteIndustry.Spendable(player,p.Key)<=
                    (p.Key==2301 ? 1 : p.Key==2203 ? HandLimit : 0)))
                openingKit=true;
            if(!openingKit && !(NetworkKit && BlockKit.ShoppingWish) && TryFundMixedEquipment(work,known,requirements)) return false;
            if (expansionBudget != null && work.Any(step => step.Recipe!=null ?
                !expansionBudget.PaidCraft(step.Item) : !warehouse(step.Item)))
                throw new ProductionSiteUnavailable("증설용 여유 설비를 확보할 수 없어 기존 주문을 계속합니다.");
            if (!openingKit && ExpandShortfall(work, requirements, known, depots, possible, tick)) return false;
            if (!openingKit && expansionBudget == null && TryStartFactoryStock(work, known, requirements))
                return false;
            if (AutomationActor.IsCompanion && researchOnly && work.Length>1 && work.Any(s=>s.Recipe!=null))
                work=planner.Trip(requirements,work,steps=>StudyCargo.FitsPickups(player,steps));
            FabricationPlan.Work next = StockOnly ? work[0] : ReadyExpeditionStep(work,requirements);
            if((SmeltRecipe(next.Recipe) ? atSmelter : atCell) || BenchStep(next,work)) next=GatherFirst(work,next,tick,item=>depots(item).Any(d=>d.Count>0 && possible(d)) ||
                BlockKit!=null && BlockKit.Stock(item)!=null);
            bool tailWork=false;
            if(AutomationActor.IsCompanion && next==work[0] && next.Item==1103 && next.Recipe==null &&
                watchItem==1103 && watchBuffered==0 && !warehouse(1103) && !researchOnly && !StockOnly &&
                !ExpeditionEquipment && relayDestination==null && BlockKit==null && expansionBudget==null &&
                (requirements.ContainsKey(2308) || requirements.ContainsKey(2307)))
            {
                var job=TailSmelt(work,requirements,nearby(1103));
                if(job!=null) { next=job; tailWork=true; }
            }
            BoxPickup pickup = null;
            if (next.Recipe == null && warehouse(next.Item) &&
                !(BlockKit!=null && (NetworkKit || next.Item==2103 || next.Item==5001 || next.Item==1206 || next.Item==1103 ||
                next.Item==1303 || next.Item==1106 || next.Item==1205 || next.Item==1125 || next.Item==1123 || next.Item==1107) && BlockKit.Stock(next.Item)!=null))
            {
                double earliest = double.PositiveInfinity;
                int bestStep = int.MaxValue;
                var choices = work.Where(w => w.Recipe == null).SelectMany((step, order) => depots(step.Item).Select(candidate =>
                {
                    int target = BoxBatchTarget(candidate.Box, step.Units);
                    long until;
                    bool timedOut = candidate.Count > 0 && boxWaitUntil.TryGetValue(candidate.Box.Entity, out until) && tick >= until;
                    double wait = candidate.Count >= target || timedOut || candidate.Rate <= 0 ||
                        AutomationActor.IsCompanion && candidate.Count > 0 ? 0 :
                        60.0 * (target - candidate.Count) / candidate.Rate;
                    return new { Step = step, Order = order, Candidate = candidate, Wait = wait, Earliest = Math.Max(wait,
                        candidate.WalkSeconds < 0 ? candidate.MinimumWalk : candidate.WalkSeconds) };
                })).OrderBy(choice => choice.Earliest);
                foreach (var choice in choices)
                {
                    if (choice.Earliest > earliest) break;
                    var candidate = choice.Candidate;
                    if (!possible(candidate) || !canReach(candidate)) continue;
                    if (double.IsNaN(candidate.WalkSeconds))
                    {
                        SurveyingPickup(tick);
                        return false;
                    }
                    double seconds = Math.Max(choice.Wait, candidate.WalkSeconds);
                    if (seconds > earliest || seconds == earliest && choice.Order > bestStep) continue;
                    if (seconds == earliest && choice.Order == bestStep)
                    {
                        int units = choice.Step.Units;
                        int load = Math.Min(candidate.Count, units), prior = Math.Min(pickup.Count, units);
                        if (load < prior || load == prior && candidate.Order >= pickup.Order) continue;
                    }
                    earliest = seconds; bestStep = choice.Order; next = choice.Step; pickup = candidate;
                }
            }
            string itemName = LayoutPlanner.ItemName(next.Item);
            if(watchItem!=next.Item) watchBuffered=0;
            watchItem=next.Item;
            watchBox=pickup==null ? 0 : pickup.Box.Entity;
            if (next.Recipe == null)
            {
                if (!StockOnly && (StowSurplus(next.Item, requirements, tick,work) ||
                    ReactorFuel.Room(player.package,LDB.items.Select(next.Item))<=0 &&
                    StowTripCargo(next.Item,requirements,tick,work))) return false;
                if(AutomationActor.IsCompanion && ReactorFuel.Room(player.package,LDB.items.Select(next.Item))<=0)
                    throw new ProductionSiteUnavailable(itemName+" 수거 공간이 없어 기존 작업부터 마칩니다.") { CargoFull=true };
                if(!(NetworkKit && BlockKit.Stock(next.Item)!=null) && TryBufferedOre(next.Item,next.Units,tick,pickup==null || pickup.Count<=0
                    ? finite ? float.PositiveInfinity : 36f : Math.Min(36f,8f+(float)pickup.WalkSeconds*walkSpeed))) return false;
                if (pickup != null)
                {
                    var box = pickup.Box;
                    bool ready = BoxBatchReady(box, next.Units, tick) || AutomationActor.IsCompanion && pickup.Count > 0;
                    if (box.Dock>0 && (factory.entityPool[box.Entity].pos-player.position).sqrMagnitude>22*22)
                    {
                        if (!WalkToTower(box)) boxWaitUntil[box.Entity]=tick;
                        else Status = summary + "\n" + itemName + " 물류탑 재고 수거 · " + pickup.Count + "개";
                        return false;
                    }
                    if (box.Dock==0 && pickup.WalkSeconds > 0)
                    {
                        var position = factory.entityPool[box.Entity].pos;
                        // A cached quote is advisory only. Check the actual path again
                        // whenever it won the comparison on a later tick.
                        if (pickup.Path == null)
                        {
                            if (!PollCargoPath(position,5f,tick,out pickup.Path)) return false;
                            if (pickup.Path == null)
                            {
                                if (pickupDistances != null) pickupDistances.Remove(box.Entity);
                                return false;
                            }
                        }
                        walk = new SurfaceWalk(player, pickup.Path, position, 5f, 8f);
                        walkingToBox = box.Entity;
                        Status = summary + "\n" + string.Format("{0} 수거 · 보관함 {1}개 · {4} 약 {2:0}초 · 예상 입고 {3:0.#}개/분",
                            itemName, pickup.Count, pickup.WalkSeconds, pickup.Rate, pickup.Path.FlightAltitude > 0 ? "비행" : "도보");
                        return false;
                    }
                    if (!ready)
                    {
                        if (AutomationActor.IsCompanion)
                        {
                            WaitStock(next.Item,tick);
                        Status = summary + "\n" + itemName + " 공급 부족 · 증설용 여유 설비와 대체 공급원 확인 중";
                            return false;
                        }
                        Status = summary + "\n" + itemName + " 보관함 입고 대기 " + box.Find(factory).GetItemCount(next.Item) +
                            "/" + BoxBatchTarget(box, next.Units) + "개 · 예상 입고 " + pickup.Rate.ToString("0.#") + "개/분";
                        return false;
                    }
                    if (box.Exports == 0 && box.Locker==null && box.FeedsAnotherLine(factory))
                    {
                        FactoryStock.Changed(factory);
                        return false;
                    }
                    var material = LDB.items.Select(next.Item);
                    bool recurringMaterial = !material.IsEntity || material.prefabDesc != null &&
                        (material.prefabDesc.isBelt || material.prefabDesc.isInserter);
                    int request = BootstrapPolicy.DepotPickup(next.Units, player.package.GetItemCount(next.Item), material.StackSize,
                        box.PickupCount(factory), next.Item == 1101 || next.Item == 1104, recurringMaterial);
                    // An ejector needs ten rings. A full-stack speculative pickup
                    // can strand the remaining rocket bill in the worker's bag.
                    if (AutomationActor.IsCompanion && (windOrder || LimitExportPickup(next.Item,box.Exports) ||
                        player.package.grids.Take(player.package.size-player.package.bans)
                            .Count(g=>g.filter==0 && g.count==0)<=3))
                        request=Math.Min(request,next.Units);
                    if(NetworkKit) request=KitBoxLot(box,Math.Min(request,next.Units));
                    if(FuelTrip!=null && next.Item==1802) request=Math.Min(request,next.Units);
                    if(researchOnly && researchLab==null) request=StudyCargo.Pickup(player,activeResearch,box,request);
                    long pickupAt=System.Diagnostics.Stopwatch.GetTimestamp();
                    int taken = finite && next.Item==ThermalFuelBudget.Coal ?
                        MallStock.TakeStudyCoal(player,box,Math.Min(150,next.Units)) : TakeReaderStock(box,request,"supply");
                    if(BlockKit!=null) BlockKit.TraceDetail(".pickup",pickupAt);
                    if (taken > 0)
                    {
                        RecordStudyCollection(box.Item,taken);
                        boxWaitUntil.Remove(box.Entity);
                        Status = summary + "\n" + itemName + " 건설용 보관함에서 " + taken + "개 수거";
                        return false;
                    }
                    if (ReactorFuel.Room(player.package, material) > 0)
                    {
                        // A competing sorter can win the last unit after the
                        // route quote. Invalidate only the stale pickup.
                        boxWaitUntil[box.Entity]=tick;
                        ParkPickup(box.Entity,tick);
                        Debug.Log("DSP Layout Planner site search: empty pickup tick="+tick+" item="+box.Item+" box="+box.Entity+
                            " held="+(box.Find(factory)==null ? -1 : box.Find(factory).GetItemCount(box.Item))+
                            " own="+(FactoryStock.Generation(factory,box.Entity)>0));
                        FactoryStock.Changed(factory);
                        return false;
                    }
                    throw new ProductionSiteUnavailable(itemName + " 보관함에서 꺼낼 인벤토리 공간이 부족합니다.") { CargoFull=true };
                }
                if(BlockKit!=null)
                {
                    var dock=BlockKit.Stock(next.Item);
                    if(dock!=null)
                    {
                        watchBox=dock.entityId;
                        var e=factory.entityPool[dock.entityId];
                        if((player.position-e.pos).sqrMagnitude>22*22)
                        {
                            walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),22);
                            return false;
                        }
                        int slot=Array.FindIndex(dock.storage,s=>s.itemId==next.Item);
                        if(NetworkKit && BlockKit.LoadKit(dock,new Dictionary<int,int>{{next.Item,next.Units}},true)) return false;
                        int target=NetworkKit ? 0 : next.Item==2103 ? 3 : next.Item==5001 ? 30 :
                            next.Item==1106 || next.Item==1103 || next.Item==1303 ? 120 : next.Item==1206 ? 60 : 0;
                        if(next.Item==1303 && BlockKit.ProcessorPriority) target=0;
                        int batch=next.Units;
                        if(slot>=0 && target>0 && RemoteOreStation.Unreserved(dock.storage[slot])>=target &&
                            ReactorFuel.Room(player.package,LDB.items.Select(next.Item))>=target)
                            batch=Math.Max(batch,target-player.package.GetItemCount(next.Item));
                        int n=BlockKit.TakeKit(dock,next.Item,batch,slot);
                        if(n>0) { PlanetaryFreight.BlockWorks.Log("pickup "+next.Item+"x"+n); return false; }
                    }
                }
                if(BlockKit!=null && BlockKit.WaitForStock(next.Item,next.Units)) return false;
                if(NetworkKit && BlockKit.ShoppingWish) throw new SupplyShortage(next.Item,next.Units);
                SurfaceOutlet[] candidates = nearby(next.Item);
                bool canReserve = !StockOnly && stockItem == 0 && !buildingFirstMine && relayDestination == null &&
                    !(AutomationActor.IsCompanion && fabricationPath != null) && StudyFloor()==null;
                var reserveSources = !canReserve ? Array.Empty<SurfaceOutlet>() : candidates.Where(source => {
                    long retry;
                    return source.SelfFed && source.PerMinute > 0 && (!depotRetry.TryGetValue(source.EntityId, out retry) || tick >= retry) &&
                        FactoryStock.PickupLoad(factory, source.EntityId) == 0 &&
                        (!AutomationActor.IsCompanion || !MallStock.ReservePresent(factory,source));
                }).ToArray();
                if (reserveSources.Length > 0 && MallStock.NeedsDepot(factory, next.Item))
                {
                    try
                    {
                        if (miningOnly || ExpeditionEquipment && RemoteIndustry.Current!=null)
                        {
                            pickupDepot = MallStock.PlanBox(player, next.Item, reserveSources, known, carriedOnly: true);
                            if (pickupDepot == null) throw new ProductionSiteUnavailable("원정 장비로 연결 가능한 입고 부지 없음");
                            pickupDepot.ExpeditionEquipment=ExpeditionEquipment;
                        }
                        else
                        {
                            pickupSources=reserveSources;
                            pickupSearch=MallStock.SearchDepot(player,next.Item,reserveSources,known);
                        }
                    }
                    catch (ProductionSiteUnavailable)
                    {
                        // This construction bill cannot collect a warehouse batch here. Other
                        // factories can still use the belt as a measured production input.
                        foreach (var candidate in reserveSources) depotRetry[candidate.EntityId] = tick + 3600;
                        Status = itemName + " 출력 주변에 보관함을 놓을 수 없어 다른 조달 경로 계산 중";
                        return false;
                    }
                    Status = itemName + " 출력 벨트에 전용 보관함과 입고 분류기 연결 중";
                    return false;
                }
                if (CollectOutput(candidates, next.Item, tick, next.Units))
                    return false;
                int missing = next.Units;
                if (next.Item==1114 && RetryRefinedOil(tick,missing)) return false;
                if (RetryKitRelay(tick,next.Item,missing)) return false;
                if (relayDestination != null && relayDestination.Upstream != null)
                    throw new ProductionSiteUnavailable(itemName + " 공급 창고로 운반할 출력이 중단됐습니다.");
                if (candidates.Any(source => !FactoryStock.Available(factory, source)))
                    return false; // Re-run the recipe expansion without the failed outlet.
                // Even an existing mine can commission a new output line here.
                if(StockOnly) throw new ProductionSiteUnavailable(itemName+" 재고 부족");
                if (TryCollectFromMine(next.Item, missing, tick))
                    return false;
                ItemProto miner = UnlockedMiner();
                if (!BootstrapPolicy.ManualMining(miner != null, buildingFirstMine) && TryStartMine(next.Item, missing, !miningOnly))
                    return false;
                if (BootstrapPolicy.ManualMining(miner != null, buildingFirstMine) && harvests < HarvestLimit && BeginHarvest(next.Item, missing, tick))
                    return false;
                if (!miningOnly && RemoteProcurement.CanGet(factory, next.Item))
                    throw OrderSupply(next.Item, missing);
                throw new ProductionSiteUnavailable(itemName + " ×" + missing + "의 채굴·공급·제작 경로를 찾을 수 없습니다.");
            }
            bool collectorKit=ExpeditionEquipment && next.Item==ItemProto.stationCollectorId &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling;
            if (collectorKit && !RemoteGas.CanSubmit(player,LDB.recipes.Select(next.Recipe.Id)))
                throw new ProductionSiteUnavailable("Collector requires one complete recovered kit");
            // Splitting a stalled building order into parcels must not reset
            // the same handcraft allowance used by the bench.
            bool kitMachine=RemoteProject.BuyingKit!=null && next.Recipe.Handcraft && ByThePiece(next.Item) &&
                KitAlternative(next.Item) && (long)next.Batches*next.Recipe.Output+RecentlyMade(next.Item)>HandLimit;
            if (!next.Recipe.Handcraft || kitMachine)
            {
                if(NetworkKit && BlockKit.ShoppingWish) throw new SupplyShortage(next.Item,next.Units);
                if(StockOnly) throw new ProductionSiteUnavailable(itemName+" 재고 부족");
                var path = fabricationPath == null ? new HashSet<int>() : new HashSet<int>(fabricationPath);
                if (!path.Add(next.Item) && AutomationActor.IsCompanion)
                    throw new ProductionSiteUnavailable(itemName + " 생산 설비에 필요한 선행 자재를 먼저 확보해야 합니다.");
                var process=LDB.recipes.Select(next.Recipe.Id);
                // Before the first ship can arrive, an alloy smelter must
                // be allowed to run from the ore this expedition just paid for.
                if (PrepayEquipment(next.Item) || kitMachine)
                {
                    if (!TryReloadWorkshop(next))
                    {
                        var buyer=RemoteProject.BuyingKit;
                        bool fresh=buyer!=null && buyer.ChangeRoute(next.Item);
                        if(fresh && buyer.ChangeRoute(-next.Item))
                            fabrication=new ProductionChain(Phase,process,next.Item,1,known,next.Units,path);
                        else
                        {
                            fabrication=ProductionChain.EquipmentBatch(process,next.Item,known,next.Units,path);
                            if(buyer!=null) buyer.OrderedPart(fresh ? -next.Item : next.Item);
                        }
                    }
                }
                else fabrication = new ProductionChain(Phase, process, next.Item, 1, known, next.Units, path);
                return false;
            }

            if(AutomationActor.IsCompanion && DeliverBeforeCraft(next,tick)) return false;
            if(AutomationActor.IsCompanion && researchOnly && next.Item>=6001 && next.Item<=6006)
                Debug.Log("DSP study craft: tech="+(activeResearch==null?0:activeResearch.ID)+" product="+next.Item+
                    " batches="+next.Batches+" paid="+(studyInputs!=null)+" canRoute="+CanPauseForDelivery+" tick="+tick);
            if(!finite && !NetworkKit && AutomationActor.IsCompanion && !ExpeditionPart(next) &&
                HasReusableWorkshop(player,next.Item) && TryReloadWorkshop(next))
            {
                Status=summary+"\n"+itemName+" 기존 조립기에 원료 보충 중";
                return false;
            }
            string exception = finite ? "기체 연구분" : openingKit ? (ChargeItem==2207 && summary=="궤도 채집기용 축전지 충전 설비" ?
                "궤도 채집기용 축전지" : BlockKit!=null && BlockKit.CollectorKit ?
                (requirements.ContainsKey(2206) || requirements.ContainsKey(2207) ? "궤도 채집기용 축전지" : "궤도 채집기 자재") :
                CommissioningPower ? "발전 단지 착공 자재" : "첫 연구 생산망 착공 자재") :
                expansionBudget!=null && expansionBudget.PaidCraft(next.Item) ?
                "증설 자재 선투자" : AutomationActor.IsCompanion ? PlanBeforeForge(next, known) : null;
            if (AutomationActor.IsCompanion && exception == null) return false;
            // A small parcel or a partial load must not turn a bench order into handcrafts.
            bool oilLot=CommissioningPower && ByThePiece(next.Item) && this.steps!=null &&
                this.steps.Any(group=>group.Any(a=>a.filterId==1114 && a.output!=null && a.output.item.ID==2204)) &&
                work.Where(w=>w.Item==next.Item && w.Recipe!=null).Sum(w=>(long)w.Batches*w.Recipe.Output)>HandLimit;
            bool benchOnly=oilLot || StockOnly && ByThePiece(next.Item) && (BenchItem==next.Item ||
                work.Where(w=>w.Item==next.Item && w.Recipe!=null).Sum(w=>(long)w.Batches*w.Recipe.Output)>HandLimit);
            if(!handKit && next.Batches>1)
            {
                bool bulkKit=benchOnly || ExpeditionEquipment && AutomationActor.IsCompanion && ByThePiece(next.Item) &&
                    work.Where(w=>w.Item==next.Item).Sum(w=>(long)w.Units)>HandLimit;
                if((!bulkKit || benchUntil==0 || tick<benchUntil) &&
                    (SmeltRecipe(next.Recipe) ? atSmelter && UseSmelters(next,tick,buildSmelters) :
                    (atCell || bulkKit && !cellKit && history.ItemUnlocked(2303)) && UseCell(next,tick)))
                {
                    SmeltOverlap(work,requirements);
                    if(cellSearch!=null && smeltSearch) CellLog("smelt kit handSeconds="+HandSeconds(work.Where(w=>SmeltRecipe(w.Recipe)).ToArray()).ToString("0"));
                    if(walk!=null) { benchBound=next; benchBill=new Dictionary<int,int>(requirements); }
                    if(bulkKit && cellSearch!=null && benchUntil==0) benchUntil=tick+1800;
                    if(craftLot!=null) benchUntil=0;
                    return false;
                }
                if(oilLot && benchUntil>0 && tick>=benchUntil) throw new ProductionSiteUnavailable(itemName+" 작업대 필요") { NoBench=true };
                if(bulkKit && WaitForBench(next,tick)) return false;
            }
            // The odd one of a bench order is a single craft.
            if(benchOnly && next.Batches>1) throw new ProductionSiteUnavailable(itemName+" 작업대 필요") { NoBench=true };
            int batches = Math.Min(BlockKit!=null ? 80 : AutomationActor.IsCompanion && !BulkExpedition ? EmergencyCraftLimit : 40, next.Batches);
            if (AutomationActor.IsCompanion)
            {
                batches=FittingCrafts(player.package,next.Item,next.Recipe,batches);
                if(batches<=0)
                {
                    if(!StockOnly && (StowSurplus(next.Item,requirements,tick,work,next.Recipe.Output) ||
                        StowTripCargo(next.Item,requirements,tick,work))) return false;
                    throw new ProductionSiteUnavailable(itemName+" 제작 결과를 넣을 공간이 없어 원료를 보존하고 다른 작업을 먼저 합니다.") { CargoFull=true };
                }
            }
            if (collectorKit)
            {
                batches=1;
                if (!RemoteGas.CanSubmit(player,LDB.recipes.Select(next.Recipe.Id)))
                    throw new ProductionSiteUnavailable("Collector bill changed before submission");
            }
            for (int i=0;i<next.Recipe.Inputs.Length;i++)
                    {
                        int input=next.Recipe.Inputs[i];
                        int unreserved=RemoteIndustry.Spendable(player,input);
                        if (unreserved<player.package.GetItemCount(input) &&
                            unreserved<(long)batches*next.Recipe.Counts[i])
                            throw new ProductionSiteUnavailable("채집기 예약 자재를 제외하고 제작 재계산");
                    }
                    if (forge.PredictTaskCount(next.Recipe.Id, batches) < batches)
            {
                if(ExpeditionEquipment && AutomationActor.IsCompanion)
                    throw new ProductionSiteUnavailable(itemName+" 만들 재료를 더 챙길게");
                throw new InvalidOperationException(itemName + " 제작에 필요한 부품을 제작 대기열에서 확보할 수 없습니다.");
            }
            craft = forge.AddTask(next.Recipe.Id, batches);
            if (craft == null)
            {
                if(ExpeditionEquipment && AutomationActor.IsCompanion)
                    throw new ProductionSiteUnavailable(itemName+" 만들 준비를 다시 할게");
                throw new InvalidOperationException(itemName + " 제작 요청이 거절됐습니다.");
            }
            if(tailWork) Debug.Log("DSP Layout Planner site search: steel overlap tick="+tick+" item="+next.Item+
                " batches="+batches+" steelDue="+work[0].Units);
            MadeByHand(next.Item,batches*next.Recipe.Output,tick);
            if(StockOnly && ByThePiece(next.Item))
                Debug.Log("DSP Layout Planner site search: help build forge item="+next.Item+" units="+(batches*next.Recipe.Output));
            deadline = tick + 3600;
            if(studyInputs!=null)
                for(int i=0;i<next.Recipe.Inputs.Length;i++)
                    studyInputs.Spent(next.Recipe.Inputs[i],batches*next.Recipe.Counts[i]);
            Status = summary + "\n기체 제작 중 " + itemName + " ×" + (batches * next.Recipe.Output);
            if (AutomationActor.IsCompanion)
            {
                Status += " · " + exception;
                if(next.Units>batches*next.Recipe.Output)
                    Status+=" · 이번 공정 부족분 "+next.Units+"개 중 "+(batches*next.Recipe.Output)+"개 제작";
                if(tailWork) Status+=" · "+LayoutPlanner.ItemName(1103)+" 입고 대기 병행";
                    if (Scoped) Phase.Shortage(productId, next.Item, batches * next.Recipe.Output);
                    else if (!StockOnly) FactoryStock.InstallationNeeds(factory).Record(next.Item, batches * next.Recipe.Output);
                if(!cells && BeginCraftPickup(work,next,tick,depots)) return false;
            }
            if (researchOnly && UnlockedMiner() == null && harvests < HarvestLimit)
            {
                // The native forge keeps working during a walk or mining order. Only collect a raw
                // shortfall already charged to this research bill, ahead of the first mining machine.
                var ore = work.FirstOrDefault(step => step.Recipe == null && !warehouse(step.Item) && nearby(step.Item).Length == 0 &&
                    factory.veinPool != null && factory.veinPool.Take(factory.veinCursor).Any(v => v.id > 0 && v.amount > 0 && v.productId == step.Item && v.type != EVeinType.Oil));
                if (ore != null && BeginHarvest(ore.Item, ore.Units, tick)) return false;
            }
            if (!AutomationActor.IsCompanion && BootstrapPolicy.FactoryFirst(next.Item))
            {
                string reason;
                if (buildingFirstMine || fabricationPath != null && fabricationPath.Any(BootstrapPolicy.FactoryFirst) || productId == next.Item)
                    reason = "생산 설비 자체를 세우는 자재";
                else if (!history.ItemUnlocked(2001) || !history.ItemUnlocked(2011))
                    reason = "벨트·분류기 미해금";
                else if (next.Item == BootstrapPolicy.Magnet && !history.ItemUnlocked(2302)) reason = "제련소 미해금";
                else if (next.Item != BootstrapPolicy.Magnet && !history.ItemUnlocked(2303)) reason = "조립기 미해금";
                else reason = "현재 작업에서 연결 가능한 자동 공급 없음";
                Status += " · " + reason;
                Debug.Log("DSP Layout Planner forge " + itemName + " x" + batches + " · " + reason);
            }
            return false;
        }

        internal static bool LimitExportPickup(int item,int exports)
        {
            return exports>0 && item==1205;
        }

        // Compare spendable units, before the ordinary tower circuit can
        // hide a fuller shelf. Requote the entire unpaid balance on arrival.
        private bool GatherCells(FabricationPlan.Work[] work,Dictionary<int,int> requirements,Func<int,BoxPickup[]> depots,
            Func<BoxPickup,bool> possible,Func<BoxPickup,bool> canReach,long tick)
        {
            float hand=Math.Min(22,player.mecha.buildArea-2);
            foreach(var part in work)
            {
                if(part.Recipe!=null || part.Units<=0) continue;
                int id=part.Item,slot;
                int due=Math.Min(part.Units,StudyCargo.ParcelRoom(player,LDB.items.Select(id)));
                var tower=BlockKit.KitStop(id,int.MaxValue,player.position);
                int best=BlockKit.CellStock(tower,id,out slot);
                // What lies within reach comes first. Two stores of about the same
                // size would call the worker to and fro without a single pickup.
                bool here=best>0 && hand>0 && (player.position-factory.entityPool[tower.entityId].pos).sqrMagnitude<=hand*hand;
                BoxPickup shelf=null;
                foreach(var box in depots(id))
                {
                    bool close=box.Count>0 && (box.Box.Dock>0 ? hand>0 &&
                        (player.position-factory.entityPool[box.Box.Entity].pos).sqrMagnitude<=hand*hand : box.WalkSeconds==0);
                    if(box.Count<=0 || (close==here ? box.Count<=best : !close) || !possible(box)) continue;
                    best=box.Count; shelf=box; here=close;
                }
                if(best<=0) continue;
                if(due<=0)
                {
                    // A craft that is ready makes room by itself.
                    var ready=ReadyExpeditionStep(work,requirements);
                    if(ready.Recipe!=null && ready.Recipe.Handcraft) return false;
                    throw new ProductionSiteUnavailable("축전지 자재 수거 공간 부족") { CargoFull=true };
                }
                int entity=shelf==null ? tower.entityId : shelf.Box.Entity;
                var e=factory.entityPool[entity];
                int take=Math.Min(due,best);
                Status="궤도 채집기용 축전지 자재 수거 중 · "+LayoutPlanner.ItemName(id);
                watchBox=entity; watchItem=id;
                if(shelf==null || shelf.Box.Dock>0)
                {
                    float reach=Math.Min(22,player.mecha.buildArea-2);
                    if(reach<=0) throw new ProductionSiteUnavailable("축전지 자재 수거 거리 확인");
                    if((player.position-e.pos).sqrMagnitude>reach*reach)
                    {
                        walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),reach);
                        walkingToOutput=entity;
                        return true;
                    }
                }
                else if(shelf.WalkSeconds!=0)
                {
                    if(!canReach(shelf)) { ParkPickup(entity,tick); return true; }
                    if(double.IsNaN(shelf.WalkSeconds)) { SurveyingPickup(tick); return true; }
                    if(shelf.WalkSeconds>0)
                    {
                        if(shelf.Path==null && !PollCargoPath(e.pos,5f,tick,out shelf.Path)) return true;
                        if(shelf.Path==null) { ParkPickup(entity,tick); return true; }
                        walk=new SurfaceWalk(player,shelf.Path,e.pos,5f,8f);
                        walkingToBox=entity;
                        return true;
                    }
                }
                int n=shelf==null ? BlockKit.TakeKit(tower,id,take,slot) : MallStock.Take(player,shelf.Box,take);
                if(n<=0) { ParkPickup(entity,tick); return true; }
                PlanetaryFreight.BlockWorks.Log("gas pickup item="+id+" n="+n+" best="+best+" due="+due+
                    " entity="+entity+" source="+(shelf==null ? "tower" : "shelf"));
                return true;
            }
            return false;
        }

        private sealed class BoxPickup
        {
            internal MallStock.Box Box;
            internal int Count, Order;
            internal double Rate, WalkSeconds, MinimumWalk;
            internal SurfaceWalkMap.Path Path;
        }

        // The bench of a trip has no campaign of its own. What it puts up at
        // home is paid all the same.
        private static bool AtHome(PlanetFactory f)
        {
            var industry=RemoteIndustry.Current;
            return industry!=null && industry.Campaign!=null && industry.Campaign.Local(f);
        }

        private bool CanCollectBox(MallStock.Box box, long tick)
        {
            return CanCollectBox(box,tick,b=>b.PickupCount(factory));
        }

        private bool CanCollectBox(MallStock.Box box,long tick,Func<MallStock.Box,int> pickupCount)
        {
            if (researchOnly && deliveryHashLimit > 0 && researchLab != null && box.Entity == researchLab.StorageEntity)
                return false;
            if (PickupBlocked(box.Entity, tick) || !box.Lent && MatrixBuffers.Reserved(factory,box.Entity) &&
                !(researchOnly && box.Item>=6001 && box.Item<=6006)) return false;
            if (box.Shelf) return pickupCount(box) > 0;
            var stock = box.Find(factory);
            if (stock == null) return false;
            if (box.Exports != 0) return pickupCount(box) >= 12;
            long until;
            if (pickupCount(box) > 0) return true;
            // What is left in somebody else's box is the owner's share.
            if (stock.GetItemCount(box.Item) > 0 && FactoryStock.Foreign(factory,box.Entity)) return false;
            return (!boxWaitUntil.TryGetValue(box.Entity, out until) || tick < until) &&
                FactoryStock.RefillRate(factory, box.Entity) > 0 && stock.grids.Take(Math.Max(0, stock.size - stock.bans))
                    .Any(g => g.count == 0 && (g.filter == 0 || g.filter == box.Item));
        }

        private void ParkPickup(int entity,long tick)
        {
            var e=factory.entityPool[entity];
            blockedPickups.GetOrCreateValue(factory)[entity]=new BlockedPickup {
                Dry=true, Tick=tick, Position=e.pos, Proto=e.protoId };
            collectingMine=0;
            pickupProgress.Reset();
        }

        private bool PickupBlocked(int entity, long tick)
        {
            return PickupParked(factory,player,entity,tick);
        }
        // Also asked before a kit has a builder: what is counted must be fetched.
        internal static bool PickupParked(PlanetFactory factory,Player player,int entity,long tick)
        {
            Dictionary<int, BlockedPickup> sites;
            BlockedPickup failed;
            if (factory == null || player == null || !blockedPickups.TryGetValue(factory, out sites) || !sites.TryGetValue(entity, out failed)) return false;
            var current = factory.entityPool[entity];
            if (tick >= failed.Tick && tick < failed.Tick + 3600 && current.id == entity && current.protoId == failed.Proto &&
                (current.pos - failed.Position).sqrMagnitude < 0.05f && (failed.Dry ||
                (player.position - current.pos).sqrMagnitude > 64f &&
                (player.position - failed.From).sqrMagnitude <= 225f)) return true;
            sites.Remove(entity);
            return false;
        }

        // A tower is wider than the reach used at a box.
        private bool WalkToTower(MallStock.Box box)
        {
            var e=factory.entityPool[box.Entity];
            try
            {
                walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),22);
                walkingToBox=box.Entity;
                return walk!=null;
            }
            catch(ProductionSiteUnavailable) { ParkPickup(box.Entity,GameMain.gameTick); return false; }
        }

        private int BoxBatchTarget(MallStock.Box box, int missing)
        {
            var proto = LDB.items.Select(box.Item);
            int count, capacity;
            if (!box.StockpileRoom(factory, proto.StackSize, out count, out capacity)) capacity = proto.StackSize;
            return Math.Max(1, Math.Min(Math.Min(missing, capacity), Math.Min(proto.StackSize, ReactorFuel.Room(player.package, proto))));
        }

        private bool BoxBatchReady(MallStock.Box box, int missing, long tick)
        {
            if (box.Exports > 0 || box.Shelf) return box.PickupCount(factory) > 0;
            int count = box.Find(factory).GetItemCount(box.Item), target = BoxBatchTarget(box, missing);
            if (count >= target) return true;
            double rate = FactoryStock.RefillRate(factory, box.Entity);
            if (rate <= 0) return count > 0;
            long until;
            if (!boxWaitUntil.TryGetValue(box.Entity, out until))
                boxWaitUntil[box.Entity] = until = BootstrapPolicy.RefillDeadline(tick, rate) +
                    (long)Math.Ceiling(3600 * (target - count) / rate);
            return count > 0 && tick >= until;
        }

        // Comparing sites takes no action in the game. A survey that has
        // started goes on while a delivery keeps the companion in the air, so
        // errands no longer stretch a one minute search over hours. The
        // owner still places nothing before its own turn.
        private static AutoBuilder surveying;
        private bool surveyOpened;
        private long surveyTick;
        private Exception surveyFailure;

        internal static void SurveyOnTheMove(Player player,long tick)
        {
            var job=surveying;
            if (job==null || !AutomationActor.IsCompanion || job.player!=player || job.surveyTick==tick) return;
            if (job.disposed || job.siteSearch==null || GameMain.data!=job.game) { surveying=null; return; }
            if (!job.surveyOpened || job.surveyFailure!=null || job.Complete || job.factory!=player.factory) return;
            if(MuzzleClearance.WaitForGround(job.factory)) return;
            job.surveyTick=tick;
            // The owner has to receive a failed search on its own turn.
            try { job.RunSurveySlice(); }
            catch (Exception error) { job.surveyFailure=error; }
        }

        private void AdvanceSiteSurvey()
        {
            surveying=this;
            surveyTick=GameMain.gameTick;
            if (surveyFailure!=null)
            {
                var error=surveyFailure;
                surveyFailure=null;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
            RunSurveySlice();
            surveyOpened=true;
        }

        private string probeStage="init";
        private void RunSurveySlice()
        {
            long allowance=SearchBudget.Ticks(AutomationActor.IsCompanion ? 2 : 5);
            if(allowance<=0) return;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            do
            {
                long costAt=PlanCost.Start();
                bool more=siteSearch.MoveNext();
                PlanCost.End("site",costAt);
                PlanCost.End(probeStage,costAt);
                if (more) continue;
                siteSearch.Dispose();
                siteSearch = null;
                surveyReturn = null;
                return;
            } while (System.Diagnostics.Stopwatch.GetTimestamp()-began<allowance);
        }

        private void RefreshBeforePlacement()
        {
            if (!standalone && steps != null && nextStep == 0)
            {
                int previousSources = sources.Length;
                sources = sources.Concat(FactoryStock.In(factory)).GroupBy(outlet => outlet.EntityId).Select(group => group.First()).ToArray();
                // A kit supplier can finish on the other side of a lake. When the
                // complete study lot travels in our bag, none of its inlets depend
                // on the new outlet. Keep the original site and route back to it.
                // Placement still rechecks clearance and the full construction bill.
                bool packedLot = HoldsStudyInputs();
                if ((packedLot || CanKeepQuote(previousSources)) &&
                    LandingGround.Fits(factory, steps.SelectMany(group => group).ToArray()))
                {
                    // A quote made before the shipment arrived may still mark
                    // its inlet as renewable. This lot is now entirely funded.
                    if (packedLot) foreach (var feed in stockFeeders) feed.Refill = false;
                    suppliesReady = false;
                    routedGroup = null;
                    Status = summary + "\n기존 설계의 건설 자재 확인 중";
                    return;
                }
                bool connectedStudy = AutomationActor.IsCompanion && !continuous && plannedQuantity > 0 &&
                    PrioritizeStudyShipment && inputLanes > 0 && suppliedLanes == inputLanes;
                RequoteSite();
                // Our own supply workshop or the human may have built on the
                // old site. The current pickup point may be an isolated shore.
                // Return near the old stand before quoting a replacement. Drone
                // range says nothing about the terrain connected to the worker.
                if ((packedLot || connectedStudy) && walk == null && CanStartSurfaceOrder(player) &&
                    (player.position-standingPoint).sqrMagnitude > 24f*24f)
                {
                    if (packedLot) ReturnToSurvey(standingPoint);
                    // New supply may offer a better belt route. Only travel
                    // back if that survey fails. Retain the position, never
                    // stale parts, pickup reservations or clearance.
                    else surveyReturn = standingPoint;
                }
            }
        }

        private bool returningToSurvey;
        private Vector3? surveyReturn;

        private void ReturnToSurvey(Vector3 prior)
        {
            var landing = SurfaceGround.FlightPath(player, prior, 12, null);
            walk = landing != null ? SurfaceWalk.LeaveOverlap(player, landing) :
                SurfaceWalk.BeginApproach(player, prior, 6, 12);
            returningToSurvey = true;
            Status = "기존 생산 구역 근처에서 대체 부지 확인 중";
        }

        // Optional supplier attempts can finish without changing a single
        // building. In that case a paid-for kit does not require a new survey.
        // An inbound relay, new ingredient source or stale port needs a re-quote.
        private bool CanKeepQuote(int previousSources)
        {
            string reason = StaleQuote(previousSources);
            if (AutomationActor.IsCompanion && recipe != null)
                Debug.Log("DSP Layout Planner site search: quote " + (reason == null ? "kept" : "dropped") + " tick=" + GameMain.gameTick +
                    " item=" + productId + " reason=" + reason);
            return reason == null;
        }

        // A workshop which made a motor for this very kit changes the entity
        // count, not the ground reserved here. The caller checks every part
        // for clearance and placement checks the whole layout once more.
        private string StaleQuote(int previousSources)
        {
            if (!AutomationActor.IsCompanion || recipe == null || steps == null || steps.Length == 0) return "plan";
            if (nextStep != 0 || savedWork != null || waiting.Count != 0 || built.Count != 0 || destination != null) return "paid";
            Vector3 ground;
            if ((!quotedGround.Matches(factory) || quotedRecipes != history.recipeUnlocked.Count) &&
                (!Scoped || standingPoint.sqrMagnitude < 1 || !SurfaceGround.TryStand(planet, standingPoint, out ground))) return "stand";
            if (suppliedLanes != inputLanes) return "lanes";
            if (stockFeeders != null && stockFeeders.Any(f => f.Upstream != null &&
                !sources.Any(o => o.EntityId == f.Upstream.EntityId && FactoryStock.Available(factory, o)))) return "relay";
            if (!Scoped && sources.Skip(previousSources).Any(o => Array.IndexOf(recipe.Items, o.ItemId) >= 0)) return "source";
            foreach (var mine in plannedMines)
            {
                var live = MiningPlacement.LiveTargets(factory, mine.parameters, mine.paramCount, mine.parameters, mine.paramCount);
                if (!MiningPlacement.HasSockets(factory,live) || live.Length != mine.paramCount) return "vein";
            }
            foreach (var port in boxLinks) if (!BoxLinkAvailable(port)) return "box";
            foreach (var group in steps)
            foreach (var part in group)
                if (part.desc.isBelt && part.inputObjId > 0 &&
                    !sources.Any(o => o.EntityId == part.inputObjId && FactoryStock.Available(factory, o))) return "belt";
            return null;
        }

        private bool HoldsStudyInputs()
        {
            if (!AutomationActor.IsCompanion || StudyTransfers == null || continuous || plannedQuantity <= 0 ||
                recipe == null || stockBill == null || stockFeeders == null || stockFeeders.Count == 0 ||
                stockFeeders.Count != inputLanes || stockFeeders.Any(feed => feed.Upstream != null)) return false;
            int output = Array.IndexOf(recipe.Results, productId);
            if (output < 0) return false;
            for (int i=0; i<recipe.Items.Length; i++)
            {
                int item = recipe.Items[i], required;
                if (!packedInputs.Contains(item) || !stockBill.TryGetValue(item,out required) ||
                    player.package.GetItemCount(item) < required) return false;
                long amount = ProductionSimulation.CoProductForOutput(plannedQuantity,recipe.ResultCounts[output],recipe.ItemCounts[i]);
                if (stockFeeders.Where(feed => feed.Item == item).Sum(feed => (long)feed.Count) != amount) return false;
            }
            return true;
        }

        private IEnumerable<FabricationPlan.Recipe> ReadFabricationRecipes(int item)
        {
            if (miningOnly || relayDestination != null && relayDestination.Upstream != null)
                yield break;
            if (item==1003 && !BootstrapSolarPanels && RemoteIndustry.MineSilicon(factory)) yield break;
            foreach (var option in FabricationRecipes(history, item, fabricationPath == null || !fabricationPath.Contains(item)))
                yield return option;
        }

        internal static IEnumerable<FabricationPlan.Recipe> FabricationRecipes(GameHistoryData history, int item, bool allowFactory)
        {
            ItemProto proto = LDB.items.Select(item);
            foreach (RecipeProto candidate in LDB.recipes.dataArray.Where(recipe => recipe != null &&
                LayoutPlanner.HasMaterialStreams(recipe) && history.RecipeUnlocked(recipe.ID) && recipe.Results.Contains(item)))
            {
                bool handcraft = candidate.Handcraft && candidate.Results.Length == 1;
                if (!handcraft && (!allowFactory || proto == null || proto.maincraft != candidate))
                    continue;
                yield return new FabricationPlan.Recipe
                {
                    Id = candidate.ID, Output = candidate.ResultCounts[Array.IndexOf(candidate.Results, item)],
                    Duration = candidate.TimeSpend, Handcraft = handcraft, Inputs = candidate.Items, Counts = candidate.ItemCounts
                };
            }
        }

        private ItemProto UnlockedMiner()
        {
            return LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null && SurfaceSupply.IsMiner(item) &&
                history.ItemUnlocked(item.ID)).OrderByDescending(item => player.package.GetItemCount(item.ID) > 0)
                .ThenBy(item => item.Grade).ThenBy(item => item.ID).FirstOrDefault();
        }

        private bool TryStartMine(int item, int missing, bool canImport = false)
        {
            var supply = new SurfaceSupply(planet, history, preferredMiner: UnlockedMiner());
            if (!supply.HasOre(item))
                return false;
            // The link to a standing miner was refused a moment ago. A new mine is the other way.
            long refusal;
            supply.SkipOutlets = outletPause.TryGetValue(item, out refusal) && GameMain.gameTick < refusal;
            SurfaceSupply.MinePlan plan = supply.PlanBootstrapMine(item, Math.Min(missing, Math.Max(12, LDB.items.Select(item).StackSize)), player.position);
            if (plan == null && canImport && RemoteProcurement.CanGet(factory, item))
                throw OrderSupply(item, missing);
            if (plan == null)
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) + " 채굴기 부지를 확보할 수 없습니다. " + supply.MineFailure);
            StartMineJob(item, plan);
            return true;
        }

        private void StartMineJob(int item, SurfaceSupply.MinePlan plan)
        {
            mineBuilder = new AutoBuilder(plan.Parts, plan.Stand, LayoutPlanner.ItemName(item) +
                (plan.ExistingMiner > 0 ? " 기존 채굴기 출력 벨트 연결" : " 채굴기·전력 설비 설치"),
                inventorySources, plan.MinimumPower, buildingFirstMine: true, existingMiner: plan.ExistingMiner);
            mineBuilder.ApproachMine(plan);
            minePlan = plan;
            mineItem = item;
        }

        internal void ApproachMine(SurfaceSupply.MinePlan plan)
        {
            if (plan.Approach == null) return;
            if (plan.Approach.ExitingOverlap) LeaveOverlap(plan.Approach);
            else walk = new SurfaceWalk(player, plan.Approach);
        }

        private bool TryCollectFromMine(int item, int missing, long tick, bool forFuel = false)
        {
            const float pickupRange = 8f;
            if(!forFuel && TryBufferedOre(item,missing,tick,float.PositiveInfinity)) return true;
            // Read the actual components, including miners placed by the player or loaded from a save.
            FactorySystem system = factory.factorySystem;
            var mines = new List<MinerComponent>();
            var producing = new HashSet<int>();
            for (int id = 1; id < system.minerCursor; id++)
            {
                MinerComponent mine = system.minerPool[id];
                if (mine.id != id || mine.entityId <= 0 || mine.entityId >= factory.entityCursor ||
                    mine.insertTarget != 0 || mine.type != EMinerType.Vein)
                    continue;
                EntityData entity = factory.entityPool[mine.entityId];
                if (entity.id != mine.entityId || entity.minerId != mine.id || PickupBlocked(entity.id, tick) ||
                    PlayerStock.FromPlayer==PlayerStock.Policy.None && FactoryStock.Foreign(factory,entity.id))
                    continue;
                bool buffered = mine.productId == item && mine.productCount > 0;
                if (mine.veins != null && factory.veinPool != null && FactorySurvey.NetworkFraction(factory.powerSystem, mine.pcId, entity.id) > 0 &&
                    mine.veins.Take(mine.veinCount).Any(veinId => veinId > 0 && veinId < factory.veinCursor &&
                        factory.veinPool[veinId].id == veinId && factory.veinPool[veinId].productId == item && factory.veinPool[veinId].amount > 0))
                    producing.Add(id);
                else if (!buffered) continue;
                mines.Add(mine);
            }
            long retry;
            if (producing.Count > 0 && !buildingFirstMine && (!forFuel || !FuelBudget.Critical(FuelReserve(player.mecha), FuelTarget(player.mecha))) &&
                (!mineOutletRetry.TryGetValue(item, out retry) || tick >= retry) && history.ItemUnlocked(2001))
            {
                mineOutletRetry[item] = tick + 600;
                var supply = new SurfaceSupply(planet, history);
                var plan = supply.PlanMiningOutput(item, Math.Min(missing, LDB.items.Select(item).StackSize), player.position);
                if (plan != null)
                {
                    StartMineJob(item, plan);
                    fuelMine = forFuel;
                    return true;
                }
            }
            foreach (MinerComponent mine in mines.OrderByDescending(candidate => candidate.id == collectingMine)
                .ThenByDescending(candidate => candidate.productCount > 0).ThenBy(candidate =>
                    (factory.entityPool[candidate.entityId].pos - player.position).sqrMagnitude))
            {
                Vector3 position = factory.entityPool[mine.entityId].pos;
                if ((position - player.position).sqrMagnitude > pickupRange * pickupRange)
                {
                    SurfaceWalkMap.Path route;
                    if (!PollCargoPath(position,5f,tick,out route)) return true;
                    if (route == null) continue;
                    walk = new SurfaceWalk(player, route, position, 5f, pickupRange);
                    walkingToOutput = mine.entityId;
                    Status = summary + "\n가동 중인 채굴기로 이동 중";
                    return true;
                }
                if (collectingMine != mine.id)
                {
                    collectingMine = mine.id;
                    minePickupDeadline = tick + 7200;
                }
                if (mine.productId == item && mine.productCount > 0 &&
                    (mine.productCount >= Math.Min(missing, 12) || tick >= minePickupDeadline || !producing.Contains(mine.id)))
                {
                    int take = forFuel ? FuelPickup(LDB.items.Select(item), missing, mine.productCount) : missing;
                    int taken = forFuel && AutomationActor.IsCompanion
                        ? ReactorFuel.LoadMine(player, factory, mine.id, item, take)
                        : TakeMinedProduct(player, factory, mine.id, item, take);
                    if (taken<=0)
                    {
                        ParkPickup(mine.entityId,tick);
                        continue;
                    }
                    if (forFuel && producing.Contains(mine.id))
                        StayForFuel(tick,LDB.items.Select(item),ProductionSimulation.MiningPerMinute(mine.period,
                            history.miningSpeedScale,mine.veinCount),mine.entityId,mine:mine.id);
                    minePickupDeadline = tick + 7200;
                }
                if (tick>=minePickupDeadline)
                {
                    ParkPickup(mine.entityId,tick);
                    Status=summary+"\n채굴기 생산 대기 · 다른 공급원 확인";
                    continue;
                }
                Status = summary + "\n가동 중인 채굴기에서 " + LayoutPlanner.ItemName(item) + " 수거 중";
                return true;
            }
            collectingMine = 0;
            return false;
        }

        internal static int TakeMinedProduct(Player worker, PlanetFactory source, int mineId, int item, int needed)
        {
            if(worker==null || source==null || source.gameData==null || source.factorySystem==null ||
                source.factorySystem.minerPool==null || mineId<=0 || mineId>=source.factorySystem.minerPool.Length) return 0;
            var miners = source.factorySystem.minerPool;
            var mine = miners[mineId];
            // A detached product buffer has no world entity. A placed miner must still match both links.
            if(mine.entityId<0 || mine.entityId==0 && (mine.type!=0 || worker==source.gameData.mainPlayer)) return 0;
            if(mine.entityId>0 && (mineId>=source.factorySystem.minerCursor || source.entityPool==null ||
                mine.entityId>=source.entityCursor || mine.entityId>=source.entityPool.Length ||
                source.entityPool[mine.entityId].id!=mine.entityId || source.entityPool[mine.entityId].minerId!=mineId)) return 0;
            if (mine.id != mineId || mine.productId != item || mine.productCount <= 0 || needed <= 0) return 0;
            if (worker == source.gameData.mainPlayer)
            {
                int before = worker.package.GetItemCount(item);
                ItemBundle bundle;
                bool full;
                source.EntityFastTakeOut(mine.entityId, true, out bundle, out full);
                return worker.package.GetItemCount(item) - before;
            }
            // EntityFastTakeOut always targets gameData.mainPlayer. Use the same
            // native transfer on the worker and leave any excess in the miner.
            int requested = Math.Min(mine.productCount, needed);
            bool local=mine.entityId>0 && worker.factory==source;
            if(local)
            {
                if(!WithinSelectRange(worker,mine.entityId)) return 0;
                requested=Math.Min(requested,PlayerStock.Free(source,mine.entityId,item,mine.productCount));
                if(requested<=0) return 0;
            }
            int inc;
            int accepted = worker.package.AddItemStacked(item,requested,0,out inc);
            miners[mineId].productCount -= accepted;
            if (miners[mineId].productCount == 0) miners[mineId].productId = 0;
            if(local) PlayerStock.Took(source,mine.entityId,item,accepted);
            return accepted;
        }

        private sealed class PickupDistanceEntry
        {
            internal Vector3 Target;
            internal double Distance;
            internal long Tick;
        }

        // The material bill is reconsidered every six ticks when waiting for a
        // sorter. Keep only walking distances, never inventory or movement orders.
        // Positive keys are depots, negative keys are belt outlets.
        private Dictionary<int,PickupDistanceEntry> pickupDistances;
        private Vector3 pickupOrigin;
        private int pickupEntities, pickupSites, pickupCursor, pickupPrebuildCursor;

        private double PickupDistance(int key, long tick, SurfaceWalkMap map, Vector3 target, float preferred,
            out SurfaceWalkMap.Path path)
        {
            bool reuse = AutomationActor.IsCompanion;
            if (reuse)
            {
                if (pickupDistances == null) pickupDistances = new Dictionary<int,PickupDistanceEntry>();
                if (pickupDistances.Count >= 256 || (pickupOrigin - player.position).sqrMagnitude > 0.0001f ||
                    pickupEntities != factory.entityCount || pickupSites != factory.prebuildCount ||
                    pickupCursor != factory.entityCursor || pickupPrebuildCursor != factory.prebuildCursor)
                {
                    pickupDistances.Clear();
                    pickupOrigin = player.position;
                    pickupEntities = factory.entityCount; pickupSites = factory.prebuildCount;
                    pickupCursor = factory.entityCursor; pickupPrebuildCursor = factory.prebuildCursor;
                }
                PickupDistanceEntry prior;
                if (pickupDistances.TryGetValue(key,out prior) && tick >= prior.Tick && tick-prior.Tick < 300 &&
                    (prior.Target-target).sqrMagnitude < 0.0001f)
                {
                    path = null;
                    return prior.Distance;
                }
            }
            if (reuse)
            {
                if (!SurfaceWalk.PollPickup(player,target,preferred,out path)) return double.NaN;
            }
            else path = SurfaceWalk.PickupPath(player, map ?? SurfaceGround.Survey(planet,player.position), target, preferred);
            double distance = path == null ? double.PositiveInfinity :
                reuse && path.FlightSeconds > 0 ? path.FlightSeconds * CompanionTransit.WalkSpeed(player) : path.Length;
            if (reuse && path!=null)
                pickupDistances[key] = new PickupDistanceEntry { Tick=tick, Target=target, Distance=distance };
            return distance;
        }

        // Only the downstream stage that owns this exact inlet can collect a
        // paid matrix intermediate. General construction and fuel still see
        // the reservation. Recheck the generation and open path after walking.
        private bool StageInput(SurfaceSupply.StockFeeder feed)
        {
            long generation;
            var o=feed.Upstream;
            return MatrixProduction && StageSources!=null && o!=null && o.ItemId==feed.Item &&
                StageSources.TryGetValue(o.EntityId,out generation) && generation>0 &&
                FactoryStock.Generation(factory,o.EntityId)==generation && FactoryStock.MatrixPart(factory,o.EntityId) &&
                FactoryStock.Available(factory,o) && UnclaimedBelt(o);
        }

        private bool StudyCollider
        {
            get { return LocalStudyLot && MatrixProduction && !continuous && StudyTransfers!=null &&
                recipe!=null && recipe.ID==104 && productId==1127; }
        }

        private bool CollectStageInput(Dictionary<int,int> due,long tick)
        {
            foreach (var feed in stockFeeders)
            {
                int count;
                if (feed.Outstanding<=0 || feed.SplitDelivery || !due.TryGetValue(feed.Item,out count)) continue;
                int take=Math.Min(feed.Outstanding,count-player.package.GetItemCount(feed.Item));
                // The first deuterium parcel belongs to this inlet just like its later refills.
                if (take<=0) continue;
                bool parcel=StudyCollider && feed.Item==1121 && feed.Upstream!=null &&
                    StageSources.ContainsKey(feed.Upstream.EntityId);
                if (!parcel && LDB.items.Select(feed.Item).IsFluid) continue;
                if (StageInput(feed) && ReactorFuel.Room(player.package,LDB.items.Select(feed.Item))>0 &&
                    CollectCheckedBatch(new[]{feed.Upstream},feed.Item,tick,take,false,feed)) return true;
                if (parcel)
                {
                    if (MakePickupRoom(feed.Item,due,tick)) return true;
                    throw new ProductionSiteUnavailable("연구용 중수 운반 경로 재확인");
                }
            }
            return false;
        }

        private bool ReservedStudyLane(SurfaceOutlet source)
        {
            if (!AutomationActor.IsCompanion || researchOnly && source.ItemId>=6001 && source.ItemId<=6006 ||
                relayDestination!=null && relayDestination.PerStudyLot>0 && relayDestination.Upstream==source) return false;
            return FactoryStock.MatrixPart(factory,source.EntityId);
        }

        private bool CanCollect(SurfaceOutlet source)
        {
            if (!FactoryStock.Available(factory, source) || PickupBlocked(source.EntityId, GameMain.gameTick) || ReservedStudyLane(source))
                return false;
            // A full tail can be the input of a stalled consumer, including a player's machine.
            if (AutomationActor.IsCompanion && source.PerMinute<=0 && !UnclaimedBelt(source)) return false;
            if ((source.Position - player.position).sqrMagnitude <= 64f)
                return true;
            if (AutomationActor.IsCompanion) return !SurfaceWalk.RejectedPickup(player,source.Position,4f);
            SurfaceWalkMap.Path unused;
            return !double.IsInfinity(PickupDistance(-source.EntityId, GameMain.gameTick, null, source.Position, 4f, out unused));
        }

        private void SurveyingPickup(long tick)
        {
            nextTick=tick+1;
            Status=summary+"\n수거 경로와 우회로 조사 중";
        }

        private bool PollCargoPath(Vector3 target,float preferred,long tick,out SurfaceWalkMap.Path path)
        {
            if (SurfaceWalk.PollPickup(player,target,preferred,out path)) return true;
            SurveyingPickup(tick);
            return false;
        }

        private bool CollectOutput(IEnumerable<SurfaceOutlet> available, int item, long tick, int requested)
        {
            return CollectBatch(available, item, tick, requested, false);
        }

        private bool CollectBatch(IEnumerable<SurfaceOutlet> available, int item, long tick, int requested, bool forFuel)
        {
            return CollectCheckedBatch(available,item,tick,requested,forFuel,null);
        }

        private bool CollectCheckedBatch(IEnumerable<SurfaceOutlet> available, int item, long tick, int requested, bool forFuel,
            SurfaceSupply.StockFeeder stageInput)
        {
            if (forFuel && AutomationActor.IsCompanion && ReactorFuel.Room(player.mecha.reactorStorage,LDB.items.Select(item)) == 0)
                return false;
            const float pickupRange = 8f;
            foreach (SurfaceOutlet source in available.Where(outlet => outlet.ItemId == item && (FactoryStock.Available(factory, outlet) ||
                relayDestination!=null && relayDestination.Upstream==outlet && FactoryStock.RelayTap(factory,outlet)) &&
                !PickupBlocked(outlet.EntityId, tick))
                .OrderByDescending(outlet => outlet.HasCargo(factory)).ThenBy(outlet => (outlet.Position - player.position).sqrMagnitude))
            {
                if (AutomationActor.IsCompanion && (forFuel || source.PerMinute<=0 && relayDestination==null) && !UnclaimedBelt(source)) continue;
                if (stageInput!=null)
                {
                    if (stageInput.Upstream!=source || !StageInput(stageInput)) continue;
                }
                else if (ReservedStudyLane(source) || !forFuel && ResearchLaneReserved(source,tick)) continue;
                if (!(relayDestination!=null && relayDestination.PerStudyLot>0 ?
                    source.BufferedStudyOutput(factory) : source.HasCargo(factory)))
                {
                    if(StockOnly) continue;
                    refill = PendingRelay(player, planet, new[] { source }, tick);
                    if (refill != null)
                    {
                        refillOutlet = source;
                        return true;
                    }
                }
                if (!FactoryStock.CanWaitForPickup(player, factory, source, tick)) continue;
                if ((source.Position - player.position).sqrMagnitude > pickupRange * pickupRange)
                {
                    SurfaceWalkMap.Path route;
                    if (!PollCargoPath(source.Position,4f,tick,out route)) return true;
                    if (route == null) continue;
                    pickupProgress.Reset();
                    walk = new SurfaceWalk(player, route, source.Position, 4f, pickupRange);
                    walkingToOutput = source.EntityId;
                    Status = summary + "\n" + LayoutPlanner.ItemName(item) + " 수거 위치로 이동 중";
                    return true;
                }
                if (item==1105 && source.SelfFed && relayDestination!=null &&
                    relayDestination.PerStudyLot>0 && relayDestination.Upstream==source &&
                    relayDestination.Bill!=null && relayDestination.Intact!=null &&
                    (!relayDestination.Intact() || !UnclaimedBelt(source))) continue;
                bool directFuel = forFuel && AutomationActor.IsCompanion && ReactorFuel.Routine(item);
                var receiving = directFuel ? player.mecha.reactorStorage : player.package;
                int inventory = receiving.GetItemCount(item);
                if (ReactorFuel.Room(receiving,LDB.items.Select(item))<=0) return false;
                int capacity;
                long transit;
                int buffered = source.Buffered(player, factory, out capacity, out transit);
                watchItem=item; watchBuffered=buffered;
                if(AutomationActor.IsCompanion && !forFuel && relayDestination!=null &&
                    relayDestination.PerStudyLot>0 && relayDestination.Upstream==source &&
                    (buffered>0 || source.ItemId==1115 && source.BufferedStudyOutput(factory)))
                {
                    int limit=relayDestination.ReadyStudyCargo(player,source,inventory,int.MaxValue,0);
                    int taken=source.CollectBacklog(player,factory,limit-buffered);
                    if(taken==0 && limit>buffered && (item==1115 || item==1105) && relayDestination.Bill!=null &&
                        relayDestination.Intact!=null && relayDestination.Intact() && history.TechUnlocked(1312))
                        taken=item==1115 ? source.CollectStudyPlastic(player,factory,limit-buffered) :
                            source.CollectStudySilicon(player,factory,limit-buffered);
                    if(taken>0)
                    {
                        source.Pickup(player,factory,Math.Min(buffered,limit-taken));
                        relayQuantity=Math.Min(limit+inventory,receiving.GetItemCount(item));
                        pickupProgress.Reset();
                        FactoryStock.Collected(factory,source.EntityId);
                        Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 연구 중간재 · 출구 벨트와 조립기에서 "+(relayQuantity-inventory)+"개 수거";
                        return true;
                    }
                }
                // A finite kit can consume the paid r24/r31 outlet backlog on
                // the same visit. Respect every arm and the actual receiving box.
                if (!forFuel && relayDestination!=null && relayDestination.Upstream==source &&
                    relayDestination.PerStudyLot==0 && relayDestination.Remaining.HasValue &&
                    (item==1114 || item==1116 || item==1123) && history.TechUnlocked(1605) &&
                    !history.TechUnlocked(1312) && AutomationActor.IsCompanion && RemoteIndustry.Current!=null &&
                    RemoteIndustry.Current.Scaling && FactoryStock.Generation(factory,source.EntityId)>0 &&
                    FactoryStock.PickupLoad(factory,source.EntityId)==0 && UnclaimedBelt(source) &&
                    FactoryStock.Generation(factory,relayDestination.EntityId)>0)
                {
                    int stock;
                    if (relayDestination.TryCount(factory,out stock))
                    {
                        var bin=factory.factoryStorage.storagePool[factory.entityPool[relayDestination.EntityId].storageId];
                        var proto=LDB.items.Select(item);
                        int extra=OilParcel(StudyCargo.Parcel(proto),StudyCargo.ParcelRoom(player,proto),
                            ReactorFuel.Room(bin,proto)-inventory,relayDestination.Remaining.Value-inventory);
                        if (extra>0 && source.CollectBacklog(player,factory,extra)>0)
                        {
                            int left=extra-(receiving.GetItemCount(item)-inventory);
                            if (left>0 && buffered>0) source.Pickup(player,factory,Math.Min(left,buffered));
                            relayQuantity=receiving.GetItemCount(item);
                            pickupProgress.Reset();
                            FactoryStock.Collected(factory,source.EntityId);
                            return true;
                        }
                    }
                }
                int batch = Math.Max(1, Math.Min(capacity, requested));
                bool stalled = pickupProgress.Stalled(source.EntityId, item, tick, false);
                bool batchReady = pickupProgress.BatchReady(buffered, batch, source.PerMinute, transit, tick,
                    AutomationActor.IsCompanion && !forFuel && !researchOnly && relayDestination == null);
                if (buffered > 0 && (batchReady || source.Finite || source.PerMinute <= 0 || stalled ||
                    !forFuel && relayDestination!=null && relayDestination.Bill!=null))
                {
                    int load = AutomationActor.IsCompanion && !forFuel && relayDestination != null
                        ? relayDestination.ReadyStudyCargo(player, source, inventory, buffered, requested) : requested;
                // Fill the unused part of a paid chemistry parcel with
                // existing cargo, bounded by the inlet and remaining debt.
                if (!forFuel && buffered>load && relayDestination!=null && relayDestination.Upstream==source &&
                    relayDestination.PerStudyLot==0 && relayDestination.Remaining.HasValue &&
                    (item==1114 || item==1116 || item==1005) && AutomationActor.IsCompanion &&
                    history.TechUnlocked(1605) && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                    FactoryStock.Generation(factory,relayDestination.EntityId)>0)
                {
                    int stock;
                    if (relayDestination.TryCount(factory,out stock))
                    {
                        var box=factory.factoryStorage.storagePool[factory.entityPool[relayDestination.EntityId].storageId];
                        var material=LDB.items.Select(item);
                        int take=OilParcel(buffered,ReactorFuel.Room(receiving,material),
                            ReactorFuel.Room(box,material)-inventory,relayDestination.Remaining.Value-inventory);
                        load=Math.Max(load,Math.Min(StudyCargo.Parcel(material),take));
                    }
                }
                    if (directFuel) source.PickupFuel(player, factory, FuelPickup(LDB.items.Select(item), requested, buffered));
                    else source.Pickup(player, factory, load);
                    if (receiving.GetItemCount(item) > inventory)
                    {
                        if(stageInput!=null && StudyCollider && item==1121 && inventory==0)
                            Debug.Log("DSP Layout Planner site search: collider parcel tick="+tick+" belt="+source.EntityId+
                                " picked="+(receiving.GetItemCount(item)-inventory)+" due="+requested);
                        if(!forFuel) RecordStudyCollection(item,receiving.GetItemCount(item)-inventory);
                        if (load > requested)
                            relayQuantity = Math.Max(relayQuantity, Math.Min(inventory + load, receiving.GetItemCount(item)));
                        pickupProgress.Reset();
                        FactoryStock.Collected(factory, source.EntityId);
                        if (directFuel)
                            StayForFuel(tick,LDB.items.Select(item),source.PerMinute,source.EntityId,belt:source);
                    }
                }
                if (stalled && receiving.GetItemCount(item) == inventory)
                {
                    if (source.HasCargo(factory)) ParkPickup(source.EntityId,tick);
                    FactoryStock.MarkStalled(factory, source);
                    pickupProgress.Reset();
                    continue;
                }
                int held=receiving.GetItemCount(item);
                Status = summary + "\n생산 벨트에서 " + LayoutPlanner.ItemName(item) + " 일괄 수거 " + held + "/" +
                    (inventory+requested) + (held>inventory ? " · 방금 "+(held-inventory)+"개 수거" :
                    " · 입고 대기 · 벨트 "+buffered+"/"+batch);
                return true;
            }
            return false;
        }

        internal static AutoBuilder PendingRelay(Player player, PlanetData planet, IEnumerable<SurfaceOutlet> outputs, long tick)
        {
            return PendingStockRelay(player, planet, outputs.SelectMany(source => source.Relays), tick);
        }

        internal static AutoBuilder PendingStockRelay(Player player, PlanetData planet, IEnumerable<SurfaceStockRelay> relays, long tick)
        {
            PlanetFactory factory = planet.factory;
            foreach (SurfaceStockRelay relay in relays.Distinct()
                .OrderBy(link => (link.Position - player.position).sqrMagnitude))
            {
                int batch = relay.NextDelivery(factory, tick);
                if (batch <= 0)
                    continue;
                if (AutomationActor.IsCompanion && relay.StudyWarehouse && relay.Import == null)
                {
                    int total = player.package.GetItemCount(relay.Item) +
                        ReactorFuel.Room(player.package, LDB.items.Select(relay.Item));
                    // If all slots are occupied, the pickup job can stow a stack before leaving.
                    batch = Math.Min(batch, total > 0 ? total : LDB.items.Select(relay.Item).StackSize);
                }
                if (relay.PerStudyLot==0 && relay.Remaining.HasValue && AutomationActor.IsCompanion &&
                    (relay.Item==1114 || relay.Item==1116 || relay.Item==1000 || relay.Item==1005 || relay.Item==1109))
                {
                    var material=LDB.items.Select(relay.Item);
                    int room=StudyCargo.ParcelRoom(player,material);
                    batch=Math.Min(batch,player.package.GetItemCount(relay.Item)+Math.Max(material.StackSize,room-2*material.StackSize));
                }
                SurfaceOutlet source = relay.Upstream;
                if (relay.PerStudyLot > 0 && source != null && player.package.GetItemCount(relay.Item) >=
                    (AutomationActor.IsCompanion ? WorthTrip(relay,batch) : 1))
                    return new AutoBuilder(relay, Math.Min(batch, player.package.GetItemCount(relay.Item)));
                if (source != null)
                {
                    // A slow research inlet is served by an existing belt. Wait
                    // for its physical cargo before committing the worker.
                    if (relay.PerStudyLot > 0 && !source.BufferedStudyOutput(factory)) continue;
                    if (!FactoryStock.Available(factory, source)) continue;
                    if ((source.Position - player.position).sqrMagnitude > 64f)
                    {
                        SurfaceWalkMap.Path path;
                        if (!SurfaceWalk.PollPickup(player,source.Position,4f,out path) || path==null) continue;
                    }
                }
                return new AutoBuilder(relay, batch);
            }
            return null;
        }

        // A refill is a shipment of existing stock. If another consumer wins
        // the race, reprice the line without starting a recursive factory order.
        private readonly ResearchSupply.PickupSurvey studyPickup=new ResearchSupply.PickupSurvey();

        private bool FetchStudyStock(long tick, int item, int count, int exclude, bool reservesOnly)
        {
            int missing = count - player.package.GetItemCount(item);
            if (missing > 0 && MakePickupRoom(item, null, tick)) return true;
            int room=ReactorFuel.Room(player.package,LDB.items.Select(item));
            if (!reservesOnly && researchOnly && item>=6001 && item<=6005 && AutomationActor.IsCompanion)
                missing=Math.Min(room,missing);
            if (missing<=0 || room<missing) return false;
            var here = player.position;
            var export=reservesOnly && relayDestination!=null ? relayDestination.ExportSource : null;
            if(export!=null && !relayDestination.Intact()) return false;
            bool water=export!=null && item==1000 && relayDestination.AcidWaterTrip;
            var options=MallStock.In(factory).Concat(export!=null ? new MallStock.Box[0] : PlayerStock.Shelves(factory)).Where(b => b.Item == item && b.Entity != exclude &&
                (export!=null ? b.Exports>0 && b.Find(factory)==export &&
                    (water ? MallStock.AcidWater(factory,b) : b.PickupCount(factory))>=Math.Max(12,missing) :
                    b.Exports == 0 ? b.PickupCount(factory) > 0 : !reservesOnly && b.PickupCount(factory) >= 12) &&
                !PickupBlocked(b.Entity, tick) && !SurfaceWalk.UnreachableDepot(factory,b.Entity))
                .OrderBy(b => (factory.entityPool[b.Entity].pos - here).sqrMagnitude).ToArray();
            if (!reservesOnly && item>=6001 && item<=6005 && AutomationActor.IsCompanion)
                options=options.OrderByDescending(b=>Math.Min(missing,b.PickupCount(factory))).ToArray();
            int first=studyPickup.First(tick,item,options.Length);
            for(int i=0;i<options.Length;i++)
            {
                var box=options[(first+i)%options.Length];
                var pos = factory.entityPool[box.Entity].pos;
                if (box.Dock>0 && (pos - here).sqrMagnitude > 22*22)
                {
                    if (!WalkToTower(box)) continue;
                }
                else if (box.Dock==0 && (pos - here).sqrMagnitude > 64)
                {
                    SurfaceWalkMap.Path route;
                    if (!SurfaceWalk.PollPickup(player,pos,5f,out route))
                    {
                        if(relayDestination!=null && relayDestination.Bill!=null && studyPickup.Yield(tick))
                            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item)+" 우회로 조사 저장 · 다른 투입구부터 보충합니다.");
                        Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 재고 수거 경로 조사 중 · 창고 #"+box.Entity;
                        nextTick=tick+1;
                        return true;
                    }
                    if (route == null) continue;
                    walk = new SurfaceWalk(player, route, pos, 5f, 8f);
                    walkingToBox = box.Entity;
                }
                else
                {
                    int take=onlyStudyDelivery && researchOnly && !reservesOnly && researchLab==null ?
                        StudyCargo.Pickup(player,activeResearch,box,missing) : missing;
                    if((water ? MallStock.TakeAcidWater(player,box,take) : TakeReaderStock(box,take,"stock"))==0) continue;
                }
                studyPickup.Clear();
                Status = summary + "\n연구 보충용 " + LayoutPlanner.ItemName(item) + " 재고 수거 중";
                return true;
            }
            return false;
        }

        // Stay at the belt end until the parcel is worth the way, but not at a source that has run dry.
        private int parcelHeld;
        private long parcelSince,parcelStart;
        private static int WorthTrip(SurfaceStockRelay relay,int batch)
        {
            // One piece for every five metres of the way.
            long way=relay.Upstream==null ? 40 : (long)((relay.Position-relay.Upstream.Position).magnitude/5);
            return (int)Math.Max(1L,Math.Min(Math.Min(40L,way),Math.Min((long)batch,relay.Remaining ?? batch)));
        }
        private bool ParcelDone(long tick,int held)
        {
            if (!AutomationActor.IsCompanion || held>=WorthTrip(relayDestination,relayQuantity) ||
                (relayDestination.Upstream.Position-player.position).sqrMagnitude>64f) return true;
            if (parcelStart==0) parcelStart=tick;
            if (held!=parcelHeld) { parcelHeld=held; parcelSince=tick; }
            return tick-parcelSince>=600 || tick-parcelStart>=7200;
        }

        private bool DeliverRelay(long tick)
        {
            int count;
            if (!relayDestination.TryCount(factory, out count))
                throw new ProductionSiteUnavailable("운반할 공급 창고가 바뀌었습니다.");
            // Flight, fuel and research can interrupt this order after it was
            // funded. Only a physical receipt reduces the outstanding bill.
            int item = relayDestination.Item;
            int units = relayQuantity;
            if (AutomationActor.IsCompanion)
            {
                if (relayDestination.Remaining.HasValue)
                    units = (int)Math.Min(units, relayDestination.Remaining.Value);
                if (units <= 0) return true;
                units = Math.Min(units, player.package.GetItemCount(item));
                if (units <= 0)
                {
                    suppliesReady = false;
                    pickupProgress.Reset();
                    Status = summary + "\n운반 중 바뀐 수량을 확인하고 부족분 수거 재개";
                    return false;
                }
            }
            Vector3 position = relayDestination.Position;
            if ((player.position - position).sqrMagnitude > 64f)
            {
                SurfaceWalkMap.Path path = null;
                if (relayDestination.PerStudyLot > 0 && !PollCargoPath(position,4f,tick,out path)) return false;
                walk = path == null ? SurfaceWalk.BeginApproach(player, position, 4f, 8f) :
                    new SurfaceWalk(player, path, position, 4f, 8f);
                Status = summary + "\n공급 창고로 자재 운반 중";
                return false;
            }
            int received = MoveToStorage(relayDestination.EntityId, item, units);
            if (received>0 && relayDestination.Bill!=null && AutomationActor.IsCompanion)
                Debug.Log("DSP Layout Planner site search: matrix received tick="+tick+" box="+relayDestination.EntityId+
                    " item="+item+" units="+received);
            if (item==1114 && received>0 && AutomationActor.IsCompanion && history.TechUnlocked(1605))
                Debug.Log("DSP Layout Planner site search: oil receipt tick="+tick+
                    " inlet="+relayDestination.EntityId+" received="+received+" prior="+relayDestination.Remaining);
            if (received <= 0 || !AutomationActor.IsCompanion && received != units)
                throw new ProductionSiteUnavailable("공급 창고가 운송 자재를 받을 수 없어 입고 경로를 재확인합니다.");
            if (relayDestination.Upstream == null)
                ReducePackedBacklog(item, received);
            if (relayDestination.Remaining.HasValue)
                relayDestination.Remaining = Math.Max(0, relayDestination.Remaining.Value - received);
            relayDestination.LastDelivery = tick;
            var receipts=relayDestination.Bill ?? relayDestination.Receipt;
            if(receipts!=null) receipts.Deposit(received,tick);
            return true;
        }

        private bool BeginHarvest(int item, int quantity, long tick, float radius = float.PositiveInfinity, bool forFuel = false)
        {
            if (quantity <= 0 || tick < failedSurveyUntil && surveyItem == item && surveyRadius == radius) return false;
            fuelHarvestLeft = 0;
            if (forFuel && AutomationActor.IsCompanion && item == ThermalFuelBudget.Coal)
            {
                var fuel = LDB.items.Select(item);
                int room = ReactorFuel.Room(player.mecha.reactorStorage, fuel);
                // Stay on the same native order. One additional stack is the
                // absolute limit for replacement of fuel burned during mining.
                fuelHarvestLeft = room + fuel.StackSize;
                quantity = FuelBudget.CoalBatch(room, ReactorFuel.Room(player.package,fuel), int.MaxValue, fuelHarvestLeft);
                if (quantity == 0) { fuelHarvestLeft = 0; return false; }
            }
            surveyItem = item;
            surveyRadius = radius;
            harvestSearch = SurveyHarvest(item, Math.Min(quantity, 48), radius).GetEnumerator();
            return AdvanceHarvestSearch(tick);
        }

        private bool AdvanceHarvestSearch(long tick)
        {
            if (player.currentOrder != null) throw new ForeignOrder("이동 명령이 바뀌어 채굴 위치 조사를 중지했습니다.");
            long allowance=SearchBudget.Ticks(4);
            if(allowance<=0) return true;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            while (harvestSearch.MoveNext())
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp()-began<allowance) continue;
                nextTick = tick + 1;
                Status = summary + "\n" + LayoutPlanner.ItemName(surveyItem) + " 광맥까지 걸을 수 있는 경로 조사 중";
                return true;
            }
            harvestSearch.Dispose();
            harvestSearch = null;
            bool started = walk != null || order != null;
            failedSurveyUntil = started ? 0 : tick + 60;
            return started;
        }

        private IEnumerable<bool> SurveyHarvest(int item, int quantity, float radius)
        {
            Vector3 position = player.position;
            var walkMap = SurfaceGround.Map(planet, position);
            // Every candidate yields the same ore at the same extraction speed. Rank the actual
            // walk per deliverable item, accounting for a near-empty vein and the requested batch.
            if (factory.veinPool == null) yield break;
            var options = from vein in factory.veinPool.Take(factory.veinCursor)
                          where vein.id > 0 && vein.amount > 0 && vein.productId == item && vein.type != EVeinType.Oil &&
                              (position - vein.pos).sqrMagnitude <= radius * radius
                          where !AutomationActor.IsCompanion || !EnemyGround.Skip(factory,vein.pos,"hand ore")
                          let proto = LDB.veins.Select((int)vein.type)
                          where proto != null
                          let units = Math.Min(quantity, vein.amount)
                          from side in Enumerable.Range(0, 4)
                          let stand = MiningPosition(position, vein.pos, proto.CircleRadius, side)
                          where !AutomationActor.IsCompanion || !EnemyGround.Skip(factory,stand,"hand stand")
                          where !FailedHarvestStand(vein.id, stand)
                          let lower = SurfaceWalkMap.ArcLength(planet.realRadius, position, stand) / units
                          orderby lower, vein.id, side
                          select new { vein.id, side, stand, units, lower };
            SurfaceWalkMap.Path best = null;
            int selected = 0;
            float cost = float.PositiveInfinity;
            foreach (var candidate in options)
            {
                if (candidate.lower >= cost) break;
                var path = walkMap.Find(candidate.stand);
                if (path != null && path.Length / candidate.units < cost)
                {
                    best = path;
                    cost = path.Length / candidate.units;
                    selected = candidate.id;
                }
                yield return true;
            }
            if (best == null || factory.veinPool == null || selected >= factory.veinPool.Length) yield break;
            var current = factory.veinPool[selected];
            if (current.id != selected || current.productId != item || current.amount <= 0) yield break;
            if(AutomationActor.IsCompanion && EnemyGround.Skip(factory,current.pos,"hand recheck")) yield break;
            harvestItem = item;
            lastHarvestCount = startHarvestCount = player.package.GetItemCount(item);
            closestHarvestDistance = best.Length;
            harvestUntil = lastHarvestCount + Math.Min(quantity, current.amount);
            harvests++;
            bool forging = craft != null && player.mecha.forge.tasks.Contains(craft);
            StartMining(best, EObjectType.Vein, selected, current.pos, GameMain.gameTick, 1200,
                (forging ? "기체 제작과 병행해 채굴 중 " : "채굴 중 ") + LayoutPlanner.ItemName(item));
        }

        private Vector3 MiningPosition(Vector3 from, Vector3 deposit, float resourceRadius, int approach)
        {
            Vector3 towardPlayer = Vector3.ProjectOnPlane(from - deposit, deposit.normalized).normalized;
            if (towardPlayer.sqrMagnitude < 0.1f)
                towardPlayer = Maths.SphericalRotation(deposit, 0).Forward();
            Vector3 direction = Quaternion.AngleAxis(approach * 90f, deposit.normalized) * towardPlayer;
            float standOff = resourceRadius + player.controller.actionRts.bodyRadius + 0.6f;
            return (deposit + direction * standOff).normalized * deposit.magnitude;
        }

        private void RejectHarvestStand(OrderNode node)
        {
            List<Vector3> stands;
            if (!failedHarvestStands.TryGetValue(node.objId, out stands)) failedHarvestStands[node.objId] = stands = new List<Vector3>();
            stands.Add(node.target.normalized);
        }

        private bool FailedHarvestStand(int veinId, Vector3 stand)
        {
            List<Vector3> stands;
            if (!failedHarvestStands.TryGetValue(veinId, out stands)) return false;
            Vector3 direction = stand.normalized;
            return stands.Any(failed => (failed - direction).sqrMagnitude * planet.realRadius * planet.realRadius <= 1f);
        }

        private void StartOrder(OrderNode next, long until, string progress)
        {
            order = next;
            player.Order(order, false);
            deadline = until;
            Status = summary + "\n" + progress;
        }

        private void StartWalk(Vector3 point, string progress)
        {
            walk = SurfaceWalk.Begin(player, point);
            Status = summary + "\n" + progress;
        }

        private void StartMining(SurfaceWalkMap.Path path, EObjectType kind, int id, Vector3 position, long tick, long timeout, string progress)
        {
            OrderNode action = OrderNode.MineTarget(path.Points[path.Points.Length - 1], kind, id, position);
            if ((player.position - path.Points[path.Points.Length - 1]).sqrMagnitude <= 1f)
            {
                StartOrder(action, tick + timeout, progress);
                return;
            }
            miningAfterWalk = action;
            harvestWalkDeadline = tick + HarvestWalkAllowance(path.Length);
            miningTicks = timeout;
            miningStatus = progress;
            walk = new SurfaceWalk(player, path);
            Status = summary + "\n채굴할 위치까지 우회 이동 중";
        }

        private long HarvestWalkAllowance(float length)
        {
            return 1200 + (long)Math.Ceiling(60 * length / CompanionTransit.WalkSpeed(player));
        }

        private void CancelOwnOrder()
        {
            if (order != null && AutomationActor.Current == player && player.currentOrder == order && player.orders.orderCount == 0)
                player.ClearOrders();
            order = null;
            harvestItem = 0;
            fuelHarvestLeft = 0;
        }

        private static bool IsBoxLink(BuildPreview arm)
        {
            return arm.desc.isInserter && arm.input == null && arm.inputObjId > 0 && arm.output != null && arm.output.desc.isBelt;
        }

        internal PlayerStock.End TailArm;
        private bool BoxLinkAvailable(BuildPreview arm)
        {
            return BoxLinkAvailable(arm,null);
        }
        private bool BoxLinkAvailable(BuildPreview arm,MallStock.Box[] boxes)
        {
            if(TailArm!=null) return TailArm.CanPick(factory,arm);
            var box = (boxes ?? MallStock.In(factory)).FirstOrDefault(b => b.Entity == arm.inputObjId && b.Item == arm.filterId);
            if (box == null || box.Find(factory) == null) return MissingExport(arm,"store");
            // The quote counted the inflow of that minute. A full ore belt throttles its own miners and
            // reads as a weak mine. It must not hold up the last sorters of a row that is already paid.
            bool paidLink=AutomationActor.IsCompanion && BlockKit==null && savedWork!=null && nextStep>0 && built.Count>0;
            if (SupportExportGeneration>0 && (FactoryStock.Generation(factory,box.Entity)!=SupportExportGeneration ||
                MatrixBuffers.Reserved(factory,box.Entity))) return MissingExport(arm,"changed");
            if (arm.parameters == null || arm.parameters.Length == 0) return false;
            if (CheckDedicatedExport==null && researchInlet != null && researchInlet.Working() && stockItem == arm.filterId &&
                ResearchLab.StoredStudySaving(factory,box) > 0 && ResearchLab.CanShareStockPort(factory,arm)) return true;
            if (CheckDedicatedExport!=null)
            {
                if (!CheckDedicatedExport(box))
                {
                    if (KeepPaidFuel==null || !paidLink || arm.filterId==1802 || box.Find(factory).GetItemCount(box.Item)<=0 ||
                        !KeepPaidFuel(box,built.Keys.Count(p=>p.desc.isInserter && p.inputObjId==box.Entity)))
                        return MissingExport(arm,"dedicated");
                    if (linkNoted!=arm)
                    {
                        linkNoted=arm;
                        Debug.Log("DSP Layout Planner site search: paid fuel row kept tick="+GameMain.gameTick+" item="+arm.filterId+
                            " box="+box.Entity+" rate="+FactoryStock.RefillRate(factory,box.Entity).ToString("0.##")+
                            " held="+box.Find(factory).GetItemCount(box.Item));
                    }
                }
            }
            else
            {
                SurfaceSupply.SharedDepot bank;
                if (GravityRouting && SharedDepots!=null && SharedDepots.TryGetValue(box.Entity,out bank))
                {
                    // Revalidate the same consumer budget as the survey. A fast
                    // arm can fill a belt but cannot force a recipe to run faster.
                    int i=Array.IndexOf(recipe.Items,arm.filterId), j=Array.IndexOf(recipe.Results,productId);
                    if (i<0 || j<0 || arm.filterId!=box.Item || !bank.OwnsFeed(factory,box.Entity,box.Item))
                        return MissingExport(arm,"bank");
                    double demand=ProductionChain.RecoveryFeed(target,recipe.ItemCounts[i],recipe.ResultCounts[j]);
                    if (!(demand>0) || bank.Remaining(factory,box)+.0001<demand ||
                        LayoutPlanner.SorterPerMinute(arm.item,arm.parameters[0])+.0001<demand)
                        return MissingExport(arm,"draw");
                }
                else if (paidLink)
                {
                    if(linkNoted!=arm && (FactoryStock.BoxRate(factory,box.Entity)<=0 ||
                        !SurfaceSupply.CanShareBox(box,arm.item,arm.parameters[0],box.SpareExport(FactoryStock.RefillRate(factory,box.Entity)))))
                    {
                        linkNoted=arm;
                        Debug.Log("DSP Layout Planner site search: paid link kept tick="+GameMain.gameTick+" item="+arm.filterId+" box="+box.Entity+
                            " rate="+FactoryStock.RefillRate(factory,box.Entity).ToString("0.##")+" reserved="+box.ReservedExport.ToString("0.##")+
                            " held="+box.Find(factory).GetItemCount(box.Item));
                    }
                }
                else if (FactoryStock.BoxRate(factory, box.Entity) <= 0 &&
                    (box.Exports != 0 || box.PickupCount(factory) <= 0 || !FeedsBuiltLauncher(arm))) return MissingExport(arm,"supply");
                else if (!SurfaceSupply.CanShareBox(box, arm.item, arm.parameters[0], box.SpareExport(FactoryStock.RefillRate(factory, box.Entity))))
                    return MissingExport(arm,"shared");
            }
            var entity = factory.entityPool[box.Entity];
            var poses = LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
            int slot = arm.inputFromSlot;
            return poses != null && slot >= 0 && slot < poses.Length && box.FreePort(factory, slot) &&
                (entity.pos + entity.rot * poses[slot].position - arm.lpos).sqrMagnitude < 0.05f || MissingExport(arm,"socket");
        }

        internal const string BoxLinkChanged="생산에 연결할 전용 보관함의 출고 포트 또는 공급원이 바뀌었습니다.";
        private BuildPreview linkNoted;
        private bool MissingExport(BuildPreview arm,string reason)
        {
            if((GravityRouting || arm.filterId==1501 || arm.filterId==1503) && UnityEngine.Debug.unityLogger.logEnabled)
                UnityEngine.Debug.Log("DSP Layout Planner site search: launch export "+arm.filterId+" #"+arm.inputObjId+
                    " slot="+arm.inputFromSlot+" reason="+reason);
            return false;
        }

        private bool FeedsBuiltLauncher(BuildPreview export)
        {
            if (nextStep == 0 || steps == null) return false;
            var belts = new HashSet<BuildPreview>();
            var belt = export.output;
            while (belt != null && belt.desc.isBelt && belts.Add(belt)) belt = belt.output;
            // A paid launcher can fire the rounds already in its dedicated warehouse while
            // the upstream survey reports zero. Follow this actual order's belt to its loader.
            foreach (var loader in steps.SelectMany(group => group))
            {
                if (!loader.desc.isInserter || loader.filterId != export.filterId || !belts.Contains(loader.input) || loader.output == null) continue;
                var receiver = loader.output;
                if (!(receiver.desc.isSilo && receiver.desc.siloBulletId == export.filterId ||
                      receiver.desc.isEjector && receiver.desc.ejectorBulletId == export.filterId)) continue;
                int id;
                if (built.TryGetValue(receiver, out id) && id > 0 && id < factory.entityCursor &&
                    factory.entityPool[id].id == id && factory.entityPool[id].protoId == receiver.item.ID) return true;
            }
            return false;
        }

        // The first plant of a pair already draws on the box. Its share must not
        // stop the sorter of the second plant, which was planned and paid with it.
        private bool PaidFuelBox(BuildPreview arm)
        {
            if (!AutomationActor.IsCompanion || BlockKit!=null || savedWork==null || nextStep==0 || built.Count==0 || arm.filterId==1802) return false;
            var box=MallStock.In(factory).FirstOrDefault(b=>b.Entity==arm.inputObjId && b.Item==arm.filterId);
            if (box==null || !box.FreePort(factory,arm.inputFromSlot)) return false;
            var e=factory.entityPool[box.Entity];
            var slots=LDB.items.Select(e.protoId).prefabDesc.slotPoses;
            if (slots==null || arm.inputFromSlot<0 || arm.inputFromSlot>=slots.Length ||
                (e.pos+e.rot*slots[arm.inputFromSlot].position-arm.lpos).sqrMagnitude>=0.05f) return false;
            Debug.Log("DSP Layout Planner site search: paid fuel link kept tick="+GameMain.gameTick+" item="+arm.filterId+" box="+box.Entity+
                " rate="+FactoryStock.RefillRate(factory,box.Entity));
            return true;
        }
        internal const string FuelBeltChanged="발전소의 연료 공급 벨트가 바뀌었습니다.";
        private void ResolveSorter(BuildPreview sorter)
        {
            if (sorter.input != null)
                sorter.inputObjId = GetBuilt(sorter.input);
            else if ((researchInlet != null && sorter.output == null && sorter.outputObjId == researchInlet.Entity ||
                sorter.output != null && sorter.output.desc.isLab && sorter.output.parameters != null &&
                sorter.output.paramCount > 0 && sorter.output.parameters[0] == 2) && sorter.inputObjId > 0 && sorter.inputObjId < factory.entityCursor &&
                factory.entityPool[sorter.inputObjId].storageId > 0)
            {
                if (!ResearchLab.CanShareStockPort(factory, sorter))
                    throw new ProductionSiteUnavailable("연구용 보관함의 출고 경로나 분류기 포트가 바뀌었습니다.");
            }
            else if (IsBoxLink(sorter))
            {
                FactoryStock.Changed(factory);
                if (!BoxLinkAvailable(sorter)) throw new ProductionSiteUnavailable(BoxLinkChanged);
            }
            else if (stockBox != null && sorter.output == stockBox && sorter.filterId == stockItem &&
                sources.Any(o => o.EntityId == sorter.inputObjId && (o.Position - sorter.lpos).sqrMagnitude < 0.05f))
                VerifySourceBelt(sorter.inputObjId);
            else
            {
                FactoryStock.Changed(factory);
                if (sorter.output == null || !ThermalFuelBudget.Accepts(sorter.output.item.ID, sorter.filterId) ||
                    !SurfacePower.FuelLines(factory, new[] { sorter.output.item }).Any(line =>
                        line.Fuel.ID == sorter.filterId && line.Pickup == sorter.inputObjId && (line.Position - sorter.lpos).sqrMagnitude < 0.05f) &&
                    !PaidFuelBox(sorter))
                    throw new ProductionSiteUnavailable(FuelBeltChanged);
            }
            if (sorter.output != null) sorter.outputObjId = GetBuilt(sorter.output);
            else
            {
                if (SupportRequest != null && SupportRequest.Item > 0)
                {
                    if (sorter.outputObjId != SupportRequest.Entity || sorter.filterId != SupportRequest.Item ||
                        !SupportRequest.FreePort(factory, sorter.outputToSlot))
                        throw new ProductionSiteUnavailable("지원 대상 공장의 레시피나 투입구가 바뀌었습니다.");
                }
                else if (ColdGenerator.id > 0)
                {
                    if (!SameColdGenerator() || sorter.outputObjId != ColdGenerator.id || sorter.filterId != ColdFuel ||
                        !ThermalRetrofit.Free(factory, sorter.outputObjId, sorter.outputToSlot))
                        throw new ProductionSiteUnavailable("기존 발전소의 연료 투입 포트가 바뀌었습니다.");
                }
                else if (MatrixInlet!=null)
                {
                    if (!MatrixInlet(sorter)) throw new ProductionSiteUnavailable("큐브 원료 보관함의 입고 포트가 바뀌었습니다.");
                }
                else if (researchInlet != null)
                {
                    if (!researchInlet.FreeInlet(sorter.outputObjId, sorter.outputToSlot))
                        throw new ProductionSiteUnavailable("연구소의 매트릭스 투입 포트가 바뀌었습니다.");
                }
                else if (sorter.outputObjId > 0 && sorter.outputObjId < factory.entityCursor &&
                    factory.entityPool[sorter.outputObjId].id == sorter.outputObjId &&
                    factory.entityPool[sorter.outputObjId].protoId == ThermalFuelBudget.Plant && sorter.filterId == ThermalFuelBudget.Graphite)
                {
                    if (!ThermalRetrofit.Free(factory, sorter.outputObjId, sorter.outputToSlot))
                        throw new ProductionSiteUnavailable("기존 화력발전소의 흑연 투입 포트가 바뀌었습니다.");
                }
                else
                {
                    var box = MallStock.In(factory).FirstOrDefault(b => b.Entity == sorter.outputObjId && b.Item == sorter.filterId);
                    if (box == null || box.Find(factory) == null || !box.FreePort(factory, sorter.outputToSlot))
                        throw new ProductionSiteUnavailable("기존 보관함의 입고 포트가 바뀌었습니다.");
                }
                var entity = factory.entityPool[sorter.outputObjId];
                var pose = LDB.items.Select(entity.protoId).prefabDesc.slotPoses[sorter.outputToSlot];
                if ((entity.pos + entity.rot * pose.position - sorter.lpos2).sqrMagnitude > 0.05f)
                    throw new ProductionSiteUnavailable("입고 분류기를 연결할 설비의 위치가 바뀌었습니다.");
            }
            if (AutomationActor.IsCompanion) SorterPlacement.Plan(factory,sorter);
        }

        // Long belts and remote generators can leave the last drone stand
        // outside the input depot's range. Track actual receipts per depot,
        // even across another walk, a changed inventory or a power repair.
        private bool LoadStudyTrip(SurfaceSupply.StockFeeder feeder,int entity)
        {
            int held=player.package.GetItemCount(feeder.Item);
            if(held>0) return true;
            long tick=GameMain.gameTick;
            if(MakePickupRoom(feeder.Item,null,tick)) return false;
            int room=ReactorFuel.Room(player.package,LDB.items.Select(feeder.Item));
            int take=Math.Min(room,feeder.Outstanding);
            if(take>0 && FetchStudyStock(tick,feeder.Item,take,entity,false)) return false;
            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(feeder.Item)+
                " 연구 보급 중 창고 재고나 적재 공간이 바뀌어 남은 운반량을 다시 계산합니다.");
        }

        private bool FillStockFeeders()
        {
            if (stockFeedersFilled) return true;
            if(EquipmentReceipt && stockFeeders!=null && stockFeeders.Count>1 &&
                stockFeeders.All(feed=>feed.Storage==stockFeeders[0].Storage))
            {
                if(!FeedMixedOrder(stockFeeders)) return false;
                stockFeedersFilled=true;
                return true;
            }
            if (stockFeeders != null)
                foreach (var feeder in stockFeeders.OrderBy(f=>f.SplitDelivery))
            {
                if (feeder.Outstanding <= 0) continue;
                int entity = GetBuilt(feeder.Storage);
                    if(feeder.SplitDelivery)
                    {
                        if(!LoadStudyTrip(feeder,entity)) return false;
                    }
                    else if (player.package.GetItemCount(feeder.Item) < feeder.Outstanding)
                {
                    SetConstructionBill(new BuildPreview[0]);
                    suppliesReady = false;
                    pickupProgress.Reset();
                    Status = summary + "\n첫 입고에 부족한 자재를 다시 수거합니다.";
                    return false;
                }
                Vector3 position = factory.entityPool[entity].pos;
                float reach = player.mecha.buildArea;
                if ((player.position - position).sqrMagnitude > reach * reach)
                {
                    walk = SurfaceWalk.BeginApproach(player,position,Math.Min(4f,reach / 2),Math.Min(8f,reach));
                    Status = summary + "\n첫 투입 자재를 공급 창고까지 운반 중";
                    return false;
                }
                    int received = MoveToStorage(entity, feeder.Item,
                        Math.Min(feeder.Outstanding,player.package.GetItemCount(feeder.Item)));
                feeder.Delivered += received;
                    if(feeder.SplitDelivery) Status=summary+"\n"+LayoutPlanner.ItemName(feeder.Item)+
                        " 공급 창고 분할 입고 "+feeder.Delivered+"/"+feeder.Count;
                if (feeder.Upstream == null) ReducePackedBacklog(feeder.Item, received);
                if (received == 0)
                    throw new ProductionSiteUnavailable("공급 창고가 첫 자재를 받지 못해 입고 경로를 재확인합니다.");
                if (feeder.Outstanding > 0) return false;
                FillOreBox(feeder,entity);
            }
            RegisterStockFeeders();
            stockFeedersFilled = true;
            return true;
        }

        private void OpenStudyInlets(Dictionary<int,int> requirements)
        {
            if(recipe==null || continuous || stockFeeders==null || nextStep!=0 || built.Count!=0) return;
            foreach(var feed in stockFeeders)
            {
                if(feed.Upstream==null || feed.Delivered>0 || feed.RefillBatch!=0 || feed.PlannedInput<feed.Count ||
                    feed.Upstream.HasCargo(factory)) continue;
                int required;
                int index=Array.IndexOf(recipe.Items,feed.Item);
                if(index<0 || !requirements.TryGetValue(feed.Item,out required)) continue;
                int other=required-feed.Outstanding;
                if(other<0) continue;
                int picked=player.package.GetItemCount(feed.Item)-other;
                int load=ResearchSupply.OpeningShipment(feed.Count,picked,recipe.ItemCounts[index]);
                if(load>=feed.Count) continue;
                // Only the opening transfer shrinks. The balance stays on
                // the same physical upstream route at the original batch size.
                feed.RefillBatch=feed.Count;
                feed.Count=load;
                feed.Refill=true;
                requirements[feed.Item]=other+load;
                if(UnityEngine.Debug.unityLogger.logEnabled)
                    UnityEngine.Debug.Log("DSP Layout Planner site search: opening transfer product="+productId+
                        " input="+feed.Item+" first="+load+" planned="+feed.PlannedInput+" batch="+feed.RefillBatch);
            }
        }

        private void RegisterStockFeeders()
        {
            var registered = new List<SurfaceStockRelay>();
            if (stockFeeders != null)
            {
                foreach (SurfaceSupply.StockFeeder feeder in stockFeeders)
                {
                    int entity = GetBuilt(feeder.Storage);
                    if (StudyInlets != null && (feeder.Upstream != null || !feeder.Refill))
                    {
                        long input = Math.Max(feeder.Count, feeder.PlannedInput);
                        // Do not share the original packed backlog with a new
                        // shipment. It has already been paid in full.
                        var link = new SurfaceStockRelay(entity, feeder.Storage.item.ID, factory.entityPool[entity].pos,
                            feeder.Item, Math.Max(feeder.Count,feeder.RefillBatch), feeder.PerMinute, feeder.Upstream, null) {
                                LastDelivery = GameMain.gameTick, PerStudyLot = input, Remaining = input - feeder.Count };
                        StudyInlets.Add(link);
                        if (link.Remaining > 0)
                        {
                            StudyTransfers.Add(link);
                            registered.Add(link);
                        }
                    }
                    else if (feeder.Refill)
                    {
                        int refillSize=Math.Max(feeder.Count,feeder.RefillBatch);
                        bool kitFeed=!continuous && recipe!=null && (recipe.ID==24 || recipe.ID==31) &&
                            fabricationPath!=null && feeder.PlannedInput>0 && AutomationActor.IsCompanion &&
                            RemoteIndustry.Current!=null && history.TechUnlocked(1605);
                        if (kitFeed)
                            refillSize=(int)Math.Max(refillSize,Math.Min(feeder.PlannedInput,12L*LDB.items.Select(feeder.Item).StackSize));
                        var link = new SurfaceStockRelay(entity, feeder.Storage.item.ID, factory.entityPool[entity].pos,
                            feeder.Item, refillSize, feeder.PerMinute, feeder.Upstream, packedBacklog) {
                                LastDelivery = GameMain.gameTick, Remaining = feeder.DeliveryLimit - feeder.Count };
                        if(kitFeed) link.Remaining=feeder.PlannedInput-feeder.Count;
                        if (feeder.Item==1114 && feeder.Upstream!=null && !continuous && recipe!=null &&
                            AutomationActor.IsCompanion && history.TechUnlocked(1605) &&
                            RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                        {
                            link.Remaining=OilLimit(recipe.ID,plannedQuantity,feeder.PlannedInput,feeder.DeliveryLimit)-feeder.Count;
                            if (link.Remaining<=0) continue;
                        }
                        if (StudyTransfers != null && feeder.Upstream != null)
                        {
                            link.Remaining = Math.Max(0L, feeder.PlannedInput - feeder.Count);
                            if (link.Remaining == 0) continue;
                            // An ore shipment can also fund a finite study. When a belt
                            // runs dry midway through a pickup, deliver the physical
                            // cargo first and return for the outstanding balance.
                            if (AutomationActor.IsCompanion) link.PerStudyLot = feeder.PlannedInput;
                            StudyTransfers.Add(link);
                        }
                        registered.Add(link);
                    }
                }
            }
            if (registered.Count > 0)
                FactoryStock.Register(factory, registered);
            var attached = new HashSet<int>(built.Keys.Where(part => part.desc.isBelt && part.input == null && part.inputObjId > 0)
                .Select(part => part.inputObjId));
            if (recipe != null && packedBacklog != null)
            {
                int output = Array.IndexOf(recipe.Results, productId);
                foreach (int item in sources.Where(source => source.Station != null && attached.Contains(source.EntityId)).Select(source => source.ItemId).Distinct())
                {
                    if (stockFeeders != null && stockFeeders.Any(feeder => feeder.Item == item))
                        continue;
                    int input = Array.IndexOf(recipe.Items, item);
                    if (input >= 0)
                        ReducePackedBacklog(item, ProductionSimulation.CoProductForOutput(plannedQuantity, recipe.ResultCounts[output], recipe.ItemCounts[input]));
                }
            }
            outputRelays = registered.Concat(sources.Where(source => attached.Contains(source.EntityId)).SelectMany(source => source.Relays))
                .Distinct().ToArray();
            if (StudyTransfers != null && ShipmentStudy > 0 && history.currentTech==ShipmentStudy && AutomationActor.IsCompanion)
            {
                // A new ProductionChain may have replaced the entire quote,
                // including the original stage list. Adopt only a supplier
                // actually wired to this new factory or chosen for a shuttle.
                var pending = new Stack<SurfaceStockRelay>(outputRelays);
                var seen = new HashSet<SurfaceStockRelay>();
                while (pending.Count > 0)
                {
                    var link = pending.Pop();
                    if (link.Upstream == null || !seen.Add(link)) continue;
                    if (link.Reconnect(factory,ShipmentStudy))
                    {
                        StudyTransfers.Add(link);
                        FactoryStock.Register(factory,new[] {link});
                    }
                    foreach (var dependency in link.Upstream.Relays) pending.Push(dependency);
                }
            }
        }

        private SupplyShortage OrderSupply(int item, int immediate)
        {
            long outstanding;
            if (packedBacklog == null || !packedBacklog.TryGetValue(item, out outstanding) || outstanding <= 0)
                return new SupplyShortage(item, immediate);
            int inputs = packedBacklog.Count(entry => entry.Value > RemoteIndustry.Spendable(player,entry.Key));
            int held = player.package.GetItemCount(item);
            int request = ExpeditionSimulation.ProcurementBatch(immediate, outstanding, held, RemoteProcurement.CargoRoom(player, item, inputs));
            Vector3 inlet = Vector3.zero;
            long beltQuantity = 0;
            if (!standalone && nextStep == 0 && packedInputs.Contains(item) && held == 0 && stockFeeders != null &&
                outstanding >= Math.Max(1, history.logisticShipCarries / 2) && offeredStationOutlets.Add(item))
            {
                SurfaceSupply.StockFeeder forItem = stockFeeders.FirstOrDefault(feeder => feeder.Item == item && feeder.Upstream == null);
                if (forItem != null)
                {
                    inlet = forItem.Storage.lpos;
                    int output = Array.IndexOf(recipe.Results, productId), input = Array.IndexOf(recipe.Items, item);
                    beltQuantity = ProductionSimulation.CoProductForOutput(plannedQuantity, recipe.ResultCounts[output], recipe.ItemCounts[input]);
                }
            }
            return new SupplyShortage(item, request, outstanding - held, inlet, beltQuantity);
        }

        private void ReducePackedBacklog(int item, long amount)
        {
            long outstanding;
            if (packedBacklog != null && packedBacklog.TryGetValue(item, out outstanding))
                packedBacklog[item] = Math.Max(0, outstanding - amount);
        }

        // One flight brings the ore of many small lots. What the new smelter can use before the
        // station study goes into its box at once. In the bag it blocks every other job.
        private void FillOreBox(SurfaceSupply.StockFeeder feeder,int entity)
        {
            if(!OpeningYellow || !AutomationActor.IsCompanion || feeder.Upstream!=null || feeder.SplitDelivery ||
                feeder.Item!=1004 || recipe==null || recipe.ID!=65 || history.TechUnlocked(1605)) return;
            int k=factory.entityPool[entity].storageId;
            if(k<=0 || k>=factory.factoryStorage.storageCursor) return;
            var store=factory.factoryStorage.storagePool[k];
            if(store==null || store.id!=k) return;
            long later=0;
            if(packedBacklog!=null) packedBacklog.TryGetValue(feeder.Item,out later);
            long spare=RemoteIndustry.Spendable(player,feeder.Item)-RemoteProject.KitReserve(player,feeder.Item)-Math.Max(0L,later);
            int load=(int)Math.Min(Math.Min(spare,1200-store.GetItemCount(feeder.Item)),
                ReactorFuel.Room(store,LDB.items.Select(feeder.Item)));
            if(load<50) return;
            int moved=MoveToStorage(entity,feeder.Item,load);
            Debug.Log("DSP Layout Planner site search: ore box filled tick="+GameMain.gameTick+" item="+feeder.Item+" box="+entity+
                " units="+moved+" stock="+store.GetItemCount(feeder.Item)+" held="+player.package.GetItemCount(feeder.Item)+
                " free="+StudyCargo.FreeSlots(player.package));
        }

        private int MoveToStorage(int entity, int item, int desired)
        {
            float reach = player.mecha.buildArea;
            if ((player.position - factory.entityPool[entity].pos).sqrMagnitude > reach * reach || RemoteIndustry.Spendable(player,item) < desired)
                throw new InvalidOperationException("공급 창고까지 운반할 수량이나 이카루스의 위치가 바뀌었습니다.");
            int amount = desired, inc;
            player.package.TakeTailItems(ref item, ref amount, out inc);
            if (amount == 0)
                throw new InvalidOperationException("공급 창고로 옮길 운송 자재가 없습니다.");
            int remainingInc = inc, inserted = 0;
            try { inserted = factory.InsertIntoStorage(entity, item, amount, inc, out remainingInc, false); }
            finally
            {
                if (inserted < amount)
                    player.TryAddItemToPackage(item, amount - inserted, remainingInc, true, entity);
            }
            return inserted;
        }

        private bool RemainingReady(BuildPreview[] parts)
        {
            if(reservationPlan!=parts)
            {
                reservationPlan=parts;
                reservations=null;
                clearanceWarm=0;
            }
            if(!ConstructionClearance.Warm(factory))
            {
                if(++clearanceWarm>=1800) throw new ProductionSiteUnavailable("row clearance warm timeout");
                return false;
            }
            // Restoration and live sockets need the original one-shot binding
            // and rollback. No temporary object IDs may span a tick.
            if(savedWork!=null || built.Count!=0 || parts.Length<16 || reservations==null &&
                (!parts.Any(p=>p.desc.isInserter) || parts.Any(p=>p.desc.isInserter &&
                (p.input==null || p.output==null || p.inputObjId!=0 || p.outputObjId!=0))))
                RequireRemaining(parts);
            else
            {
                if(reservations==null)
                {
                    Debug.Log("DSP Layout Planner site search: row reservations parts="+parts.Length);
                    reservations=ConstructionClearance.RowReservations(factory,parts,built).GetEnumerator();
                }
                var cursor=reservations;
                reservations=null;
                try
                {
                    if(cursor.MoveNext()) { reservations=cursor; return false; }
                }
                finally { if(reservations==null) cursor.Dispose(); }
            }
            reservationPlan=null;
            reservations=null;
            return true;
        }
        // The overlap test exempts a port only for the building with the linked
        // entity ID. Lend the remaining belts the IDs of finished neighbours for
        // this one test; placement resolves and verifies them again.
        private void RequireRemaining(BuildPreview[] parts)
        {
            var heads=new List<BuildPreview>(); var tails=new List<BuildPreview>();
            try
            {
                foreach(var p in parts)
                {
                    if(!p.desc.isBelt) continue;
                    int id;
                    if(p.input!=null && !p.input.desc.isBelt && p.inputObjId==0 && built.TryGetValue(p.input,out id) && id>0)
                    { p.inputObjId=id; heads.Add(p); }
                    if(p.output!=null && !p.output.desc.isBelt && p.outputObjId==0 && built.TryGetValue(p.output,out id) && id>0)
                    { p.outputObjId=id; tails.Add(p); }
                }
                LandingGround.RequireUnpaid(factory,parts,built);
            }
            finally
            {
                foreach(var p in heads) p.inputObjId=0;
                foreach(var p in tails) p.outputObjId=0;
            }
        }
        private int reissued;
        // Keep the original ledger indices (including all drones still in flight).
        // The normal payment, approach, native placement and Track run again.
        private bool Reissue(HashSet<int> lost)
        {
            var w=savedWork;
            if(steps==null || w.Retiring || w.PaidOnly || reissued>=2 || !AutomationActor.IsCompanion ||
                BlockKit!=null && (BlockKit.Repairing || BlockKit.RowRetries>=2)) return false;
            int gap=-1;
            for(int i=0;i<w.Parts.Length;i++)
            {
                var p=w.Parts[i];
                if(w.Issued[i] && w.Owners[i]==0)
                {
                    if(gap>=0) return false;
                    gap=i;
                }
                if(p.input==null && p.inputObjId>0 && !Reconnect(w,i,true,lost) ||
                    p.output==null && p.outputObjId>0 && !Reconnect(w,i,false,lost)) return false;
            }
            if(gap>=0)
            {
                var part=w.Parts[gap];
                if(part.desc.isBelt && part.input==null && part.inputObjId==0)
                {
                    var prior=w.Parts.FirstOrDefault(p=>p.desc.isBelt && p.output==part);
                    if(prior!=null)
                    {
                        part.input=prior; part.inputFromSlot=prior.outputFromSlot;
                        part.inputToSlot=prior.outputToSlot;
                    }
                }
                foreach(int n in waiting.Where(x=>x.Value==part).Select(x=>x.Key).ToArray()) waiting.Remove(n);
                built.Remove(part);
                part.objId=0;
                if(part.input!=null) part.inputObjId=0;
                if(part.output!=null) part.outputObjId=0;
                w.Issued[gap]=false;
                if(w.BlockedPartNumber==gap+1) { w.OverlapsBuiltEntity=false; w.BlockedPartNumber=0; }
                var retry=new[]{part};
                try
                {
                    if(part.desc.isSpraycoster)
                    { if(!ConstructionClearance.SprayFits(factory,part,false)) return false; }
                    else RequireRemaining(retry);
                }
                catch(ProductionSiteUnavailable) { return false; }
                steps=steps.Take(nextStep).Concat(new[]{retry}).Concat(steps.Skip(nextStep)).ToArray();
                routedGroup=null;
                pendingClearance=retry;
                Status=LayoutPlanner.ItemName(part.item.ID)+" 다시 설치 중";
            }
            lost.Clear();
            reissued++;
            if(BlockKit!=null) BlockKit.RowRetries++;
            Debug.Log("DSP Layout Planner site search: reissue part="+gap+" attempt="+reissued);
            return true;
        }
        private bool Reconnect(SavedWork w,int index,bool input,HashSet<int> lost)
        {
            var part=w.Parts[index];
            int id=input ? part.inputObjId : part.outputObjId;
            int proto=input ? w.ExternalInProto[index] : w.ExternalOutProto[index];
            var point=input ? w.ExternalInPos[index] : w.ExternalOutPos[index];
            if(!lost.Contains(id) && GroundNews.Live(factory,id) && factory.entityPool[id].protoId==proto &&
                (factory.entityPool[id].pos-point).sqrMagnitude<.04f) return true;
            // Only an unpaid end can be quoted against a replacement. Never
            // rewrite an occupied socket or transfer a tower claim.
            if(w.Issued[index] || proto<=0 || proto==2103 || proto==2104) return false;
            for(int n=1;n<factory.entityCursor;n++)
            {
                var e=factory.entityPool[n];
                if(e.id!=n || e.protoId!=proto || (e.pos-point).sqrMagnitude>=.04f) continue;
                if(input) part.inputObjId=n; else part.outputObjId=n;
                return true;
            }
            return false;
        }
        internal bool UsesTower(StationComponent h)
        {
            return h==kitDestination || h==stationBeltStart || h==ReturnStation;
        }
        private ProductionSiteUnavailable RetireEditedWave()
        {
            const string message="건설 예약이나 연결이 변경되어 결제된 설비를 보존하고 다시 계획합니다.";
            if (savedWork==null || !savedWork.ByCompanion) throw new InvalidOperationException(message);
            var previous=savedWork;
            savedWork=null;
            previous.ChargeItem=previous.ChargeGoal=0;
            if(BlockKit!=null && ConstructionRecovery.Edits(previous)!=null)
            { previous.Resume=false; previous.Retiring=true; }
            else FactoryGridCheckpoint.RetainPaid(game,previous);
            waiting.Clear(); built.Clear();
            Dispose();
            FactoryStock.Changed(factory);
            Status=message;
            return new ProductionSiteUnavailable(message);
        }

        private int GetBuilt(BuildPreview part)
        {
            int id;
            if (part==null || !built.TryGetValue(part,out id) || id<=0 || id>=factory.entityCursor ||
                factory.entityPool[id].id!=id || factory.entityPool[id].protoId!=part.item.ID ||
                (factory.entityPool[id].pos-part.lpos).sqrMagnitude>.05f ||
                savedWork!=null && savedWork.ByCompanion && !ConstructionRecovery.Matches(factory,id,part) &&
                !PaidMixedArm(id,part))
                throw RetireEditedWave();
            return id;
        }

        private void VerifyLinks()
        {
            foreach (BuildPreview part in built.Keys)
            {
                int id = GetBuilt(part);
                if (part.output != null)
                    RequireLink(id, part.outputFromSlot, GetBuilt(part.output), true);
                else if (part.desc.isInserter && part.outputObjId > 0)
                    RequireLink(id, part.outputFromSlot, part.outputObjId, true);
                if (part.input != null)
                    RequireLink(id, part.inputToSlot, GetBuilt(part.input), false);
            else if ((part.desc.isBelt || part.desc.isInserter || part.desc.isDispenser || LabStack.IsUpper(part)) && part.inputObjId != 0)
                    RequireLink(id, part.inputToSlot, part.inputObjId, false);
                if (part.desc.veinMiner || part.desc.oilMiner)
                {
                    int minerId = factory.entityPool[id].minerId;
                    if (minerId <= 0 || minerId>=factory.factorySystem.minerCursor)
                        throw RetireEditedWave();
                    MinerComponent miner = factory.factorySystem.minerPool[minerId];
                    var active = miner.id == minerId && miner.entityId == id ?
                        MiningPlacement.LiveTargets(factory, part.parameters, part.paramCount, miner.veins, miner.veinCount) : null;
                    if (active == null || active.Length == 0)
                    {
                        SurfaceSupply.RejectMine(factory, part.lpos, part.lrot);
                        throw new RejectedMineSite(part, "건설된 채굴기에서 계획한 광맥을 채굴할 수 없어 공급원을 다시 찾습니다.");
                    }
                }
            }
        }

        internal SurfaceOutlet[] GetOutlets()
        {
            if (!Complete || suppliedLanes != inputLanes)
                return new SurfaceOutlet[0];
            var previous = built.Keys.Where(part => part.desc.isBelt && part.output != null)
                .ToDictionary(part => part.output);
            var outlets = new List<SurfaceOutlet>();
            int productIndex = Array.IndexOf(recipe.Results, productId);
            var machinesByBase = built.Keys.Where(p => p.recipeId == recipe.ID).ToLookup(LabStack.PlannedBase);
            double nominal = built.Keys.Where(part => part.recipeId == recipe.ID && LayoutPlanner.Supports(part.item, recipe))
                .Sum(part => LayoutPlanner.CyclesPerMinute(part.item, recipe) * recipe.ResultCounts[productIndex]);
            double duty = nominal > 0 ? Math.Min(1, target / nominal) : 1;
            foreach (BuildPreview end in built.Keys.Where(part => part.desc.isBelt && part.output == null && part.paramCount > 0))
            {
                int product = end.parameters[0];
                int index = Array.IndexOf(recipe.Results, product);
                if (index < 0)
                    continue;
                var lane = new HashSet<BuildPreview> { end };
                var tanks = new List<int>();
                BuildPreview next = end, prior;
                while (true)
                {
                    if (!previous.TryGetValue(next, out prior))
                    {
                        if (next.input == null || !next.input.desc.isTank || !previous.TryGetValue(next.input, out prior))
                            break;
                        tanks.Add(GetBuilt(next.input));
                    }
                    lane.Add(prior);
                    next = prior;
                }
                double rate = duty * built.Keys.Where(part => part.desc.isInserter && part.filterId == product && lane.Contains(part.output))
                    .Select(part => part.input).Distinct().SelectMany(machine => machinesByBase[machine])
                    .Sum(machine => recipe.ResultCounts[index] * LayoutPlanner.CyclesPerMinute(machine.item, recipe));
                if (rate > 0)
                    outlets.Add(new SurfaceOutlet(GetBuilt(end), product, end.item.ID, end.lpos,
                        Math.Min(rate, LayoutPlanner.BeltPerMinute(end.item)), tanks.ToArray(), relays: outputRelays, selfFed: (stockFeeders == null || stockFeeders.Count == 0) &&
                        !sources.Any(source => !source.SelfFed && built.Keys.Any(b => b.desc.isBelt && b.inputObjId == source.EntityId)),
                        surveyedProduction: recipe.Results.Length > 1 || boxLinks.Length > 0 || built.Keys.Any(p => p.desc.veinMiner || p.desc.oilMiner))
                        { ProducerRecipe = recipe.ID, Producers=LocalStudyOutputs(lane,product),
                            PlasticMakers=!LocalStudyLot && Scoped && MatrixProduction &&
                                (recipe.ID==23 && product==1115 || recipe.ID==59 && product==1105 &&
                                    history.TechUnlocked(1312)) ? InstalledOutputs(lane,product) : null });
            }
            return outlets.ToArray();
        }

        private SurfaceOutlet.Discharge[] LocalStudyOutputs(HashSet<BuildPreview> lane,int product)
        {
            return (LocalStudyLot || GravityRouting || OpeningYellow && Scoped && !continuous &&
                !history.TechUnlocked(1605) && StudyTransfers!=null) && AutomationActor.IsCompanion ?
                InstalledOutputs(lane,product) : null;
        }

        private SurfaceOutlet.Discharge[] InstalledOutputs(HashSet<BuildPreview> lane,int product)
        {
            return built.Keys.Where(p=>p.desc.isInserter && p.filterId==product && p.input!=null &&
                lane.Contains(p.output) && built.ContainsKey(p.input) && p.input.recipeId==recipe.ID)
                .Select(p=>new SurfaceOutlet.Discharge {Maker=GetBuilt(p.input),Arm=GetBuilt(p),
                    Belt=GetBuilt(p.output),Position=p.input.lpos}).ToArray();
        }

        internal int PaidBlockParts { get { return built.Count; } }
        internal int PaidBlockTower(BuildPreview p)
        {
            int id;
            if(BlockKit==null || p==null || !p.desc.isStation || !built.TryGetValue(p,out id) ||
                id<=0 || id>=factory.entityCursor) return 0;
            var live=factory.entityPool[id];
            return live.id==id && live.protoId==p.item.ID && (live.pos-p.lpos).sqrMagnitude<.0001f ? id : 0;
        }
        internal int GetFacility(int itemId)
        {
            if (!Complete)
                return 0;
            BuildPreview part = built.Keys.FirstOrDefault(candidate => candidate.item.ID == itemId);
            return part == null ? 0 : GetBuilt(part);
        }

        internal int[] GetFacilities(int itemId)
        {
            return Complete ? built.Keys.Where(part => part.item.ID == itemId).Select(GetBuilt).ToArray() : new int[0];
        }

        internal int GetBuiltEntity(BuildPreview preview)
        {
            return Complete ? GetBuilt(preview) : 0;
        }

        internal void ResumeAfterExpedition(SurfaceOutlet source = null)
        {
            long tick = GameMain.gameTick;
            nextTick = tick;
            researchDeadline = tick + 7200;
            pickupProgress.Reset();
            harvests = 0;
            nextFuelSurvey = tick;
            if (fabrication != null)
                fabrication.ResumeAfterExpedition(source);
            if (motorBuild!=null) motorBuild.ResumeAfterExpedition(source);
            if (cellBuild!=null) cellBuild.ResumeAfterExpedition(source);
            if (pickupDepot != null) pickupDepot.ResumeAfterExpedition(source);
            if (supplyExpansion != null) supplyExpansion.ResumeAfterExpedition(source);
            if (mineBuilder != null)
                mineBuilder.ResumeAfterExpedition(source);
            if (refill != null)
                refill.ResumeAfterExpedition(source);
            if (source != null && fabrication == null && mineBuilder == null && pickupDepot == null && refill == null && recipe != null && !standalone && nextStep == 0 && recipe.Items.Contains(source.ItemId))
            {
                sources = sources.Concat(new[] { source }).GroupBy(outlet => outlet.EntityId).Select(group => group.First()).ToArray();
                if (steps != null) RequoteSite();
            }
        }

        private void RequoteSite()
        {
            PlanetFactory.onFactoryBuildEntity -= OnBuilt;
            eventRegistered = false;
            construction.Dispose();
            construction = null;
            pendingClearance = null;
            routedGroup = null;
            stockBill = null;
            // The player or the equipment workshop may have claimed the reserved generation.
            // The chain can fund one further top-up after a real change in connected machinery.
            if (PreparedPowerSite != null && PowerConsumersAtQuote > 0 &&
                factory.powerSystem.consumerCursor > PowerConsumersAtQuote)
                AllowPowerExpansion = true;
            PreparedPowerSite = null;
            PlanConstruction();
        }

        private void RequireLink(int id, int slot, int target, bool expectedOutput)
        {
            bool output;
            int other, otherSlot;
            factory.ReadObjectConn(id, slot, out output, out other, out otherSlot);
            if (other != target || output != expectedOutput)
                throw RetireEditedWave();
            int reverse, reverseSlot;
            factory.ReadObjectConn(other, otherSlot, out output, out reverse, out reverseSlot);
            if (reverse != id || reverseSlot != slot || output == expectedOutput)
                throw RetireEditedWave();
        }

        private void OnBuilt(PlanetFactory source, int entityId, int prebuildId)
        {
            BuildPreview part;
            if (source != factory || !waiting.TryGetValue(prebuildId, out part))
                return;
            // The entity already exists. Retire a broken receipt, never interrupt BuildFinally.
            try { RecordBuiltPart(source,entityId,prebuildId,part); }
            catch(Exception ex)
            {
                if(savedWork!=null) savedWork.Invalidated=true;
                waiting.Remove(prebuildId);
                Companion.HookFailure("builder receipt",ex);
            }
        }

        private void RecordBuiltPart(PlanetFactory source,int entityId,int prebuildId,BuildPreview part)
        {
            // An input filter can change between the native spawn and
            // the ownership callback. Record the observed filter on this
            // paid storage arm only. Recheck the original ghost and endpoints.
            if (savedWork!=null && savedWork.ByCompanion && part.input!=null && part.input.desc.isStorage &&
                PaidMixedArm(entityId,part))
            {
                part.filterId=source.factorySystem.inserterPool[source.entityPool[entityId].inserterId].filter;
                if (!ConstructionRecovery.IssuedPart(source,savedWork,part,prebuildId,entityId)) part.filterId=0;
            }
            if (!ConstructionRecovery.IssuedPart(source,savedWork,part,prebuildId,entityId))
            {
                if (savedWork!=null && savedWork.ByCompanion) savedWork.Invalidated=true;
                return;
            }
            waiting.Remove(prebuildId);
            if (waiting.Count > 0) deadline = Math.Max(deadline, GameMain.gameTick + ConstructionTimeout);
            built.Add(part, entityId);
            ConstructionRecovery.ChangedOwner(source, savedWork, entityId, prebuildId);
            // A cosmetic or configuration failure cannot invalidate a paid building.
            if(existingMiner>0 && part.desc.isBelt)
                try { SurfaceSupply.WatchBelt(source,existingMiner,entityId); }
                catch(Exception ex) { Companion.HookFailure("belt observation",ex); }
            if(part==newLocker)
                try { CompanionLocker.NameNew(source,entityId,part); }
                catch(Exception ex) { Companion.HookFailure("locker name",ex); }
            if (DispenserCharging>0 && part.desc.isDispenser)
                try { DepotCourier.ConfigureNew(source,entityId,part,DispenserCharging); }
                catch(Exception ex) { Companion.HookFailure("dispenser setup",ex); }
            if (stockItem == PhotonSupply.Item && part.item.ID == PhotonSupply.Receiver && part.desc.gammaRayReceiver)
                try { PhotonSupply.SetMode(source, entityId, part); }
                catch(Exception ex) { Companion.HookFailure("receiver setup",ex); }
        }

        private string BuiltProgress()
        {
            int total = savedWork == null ? steps.Sum(step => step.Length) : savedWork.Parts.Length;
            return built.Count + " / " + total + "개";
        }

        public void Dispose()
        {
            if (Phase!=null) Phase.Unbind(this,productId);
            if (disposed)
                return;
            disposed = true;
            if(craftLot!=null && RemoteIndustry.Visiting(player)) Companion.Cleanup(()=>TakeLot());
            if(waitingReceipt!=0 && !Complete) Companion.Cleanup(()=>KeepStanding());
            if(reservations!=null) { reservations.Dispose(); reservations=null; }
            benchBound=null; benchBill=null;
            if(pickupSearch!=null) { pickupSearch.Dispose(); pickupSearch=null; }
            if (harvestSearch != null) harvestSearch.Dispose();
            if (siteSearch != null) siteSearch.Dispose();
            if (reclaimedBuilding != null) reclaimedBuilding.Dispose();
            if (mineRecovery != null) mineRecovery.Dispose();
            if (lockerJob!=null) { lockerJob.Dispose(); lockerJob=null; }
            if (eventRegistered)
                PlanetFactory.onFactoryBuildEntity -= OnBuilt;
            if (researchOnly) RetireResearch();
            if (managingResearchSupply && GameMain.data == game)
            {
                // Disposing a delivery between construction jobs must not make
                // MechaLab.ManageTakeback round partly consumed cubes down to zero.
                history.autoManageLabItems = previousResearchSupply || AutomationActor.IsCompanion &&
                    player == AutomationActor.Current && history.currentTech > 0 &&
                    ResearchSupply.HasPartialCube(player.mecha.lab.itemPoints.items.Values);
            }
            try
            {
                if (fabrication != null)
                    fabrication.Dispose();
                if (motorBuild!=null) motorBuild.Dispose();
                if (cellSearch!=null) { cellSearch.Dispose(); cellSearch=null; }
                if (cellBuild!=null) { cellBuild.Dispose(); cellBuild=null; }
                if (motors!=null) ReleaseMotors();
                if (pickupDepot != null) pickupDepot.Dispose();
                if (supplyExpansion != null) supplyExpansion.Dispose();
                if (mineBuilder != null)
                    mineBuilder.Dispose();
                if (refill != null)
                    refill.Dispose();
                if (walk != null)
                    walk.Dispose();
                CancelOwnOrder();
            }
            finally { if (construction != null) construction.Dispose(); }
        }

        // Only the first piece is missing. What the companion paid for stays its own, so that
        // the row can be used, extended or taken away later.
        private void KeepStanding()
        {
            if(factory==null || game!=GameMain.data || savedWork==null || !savedWork.ByCompanion ||
                savedWork.PaidOnly || savedWork.Retiring) return;
            FactoryStock.RecordOwned(factory,savedWork,MatrixProduction);
            ConstructionRecovery.Finished(game,savedWork);
            Debug.Log("DSP Layout Planner site search: standing row kept tick="+GameMain.gameTick+" item="+stockItem+
                " box="+(stockBox==null ? 0 : GetBuilt(stockBox)));
        }

        internal bool TripBusy
        { get { return NeedsOwnStudy && history.techQueueLength>0 ||
            craftLot!=null && GameMain.gameTick-craftLot.Moved<3600; } }
        internal string TripStep
        { get { return nextStep+"/"+built.Count+"/"+waiting.Count+"/"+parkedItem; } }

        internal bool NeedsOwnStudy
        { get {return MiningResearch || activeResearch!=null || startup!=null && startup.Any(t=>!history.TechUnlocked(t.ID));} }
    }
}
