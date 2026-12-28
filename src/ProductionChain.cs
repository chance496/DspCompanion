using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    internal interface IAutomaticConstruction : IDisposable
    {
        string Status { get; }
        bool Complete { get; }
        void Tick();
    }

    internal sealed class SiteFailure
    {
        internal readonly P.Failure Reason;
        internal readonly int Recipe, Product, Connected, Powered, Grid;
        private readonly int[] missing;
        internal int[] Missing { get { return (int[])missing.Clone(); } }
        internal SiteFailure(P.Failure reason, int recipe, int product, int connected,
            int powered, int grid, IEnumerable<int> ids)
        {
            Reason = reason; Recipe = recipe; Product = product;
            Connected = connected; Powered = powered; Grid = grid;
            missing = (ids ?? new int[0]).Where(i => i > 0).Distinct().OrderBy(i => i).ToArray();
        }
    }

    internal class ProductionSiteUnavailable : InvalidOperationException
    {
        internal SiteConflict Conflict;
        internal int FailedRecipe;
        internal int[] UnroutedInputs;
        internal int SurveyInputs, SurveyMachines, SurveyConnections;
        internal bool NoPoweredDepot,PowerShortage,CargoFull,PaidRowDark,WaitExpired,NoBench,BenchFull;
        // Receipts of the row that was refused. Its wait counts against its own parts.
        internal SavedWork PaidWork;
        internal long GridDraw;
        internal SiteFailure Diagnostic;
        internal ProductionSiteUnavailable Copy()
        {
            var copy = (ProductionSiteUnavailable)MemberwiseClone();
            if (UnroutedInputs != null) copy.UnroutedInputs = (int[])UnroutedInputs.Clone();
            return copy;
        }
        internal ProductionSiteUnavailable(string message) : base(message) { }
    }

    internal sealed class UnreachableWorksite : ProductionSiteUnavailable
    {
        internal UnreachableWorksite(string message) : base(message) { }
    }

    internal sealed class LimitedBoxInlet : ProductionSiteUnavailable
    {
        internal readonly double Capacity;
        internal LimitedBoxInlet(double capacity) : base("보관함 입고가 " + capacity.ToString("0.##") + "개/분으로 제한됩니다.") { Capacity = capacity; }
    }

    internal sealed class MissingFactoryFeed : ProductionSiteUnavailable
    {
        internal readonly int Material;
        internal readonly long Units;
        internal MissingFactoryFeed(int item, long units) : base(LayoutPlanner.ItemName(item) + " 상시 수입 경로가 필요합니다.")
        {
            Material = item;
            Units = units;
        }
    }

    internal sealed class BoxRouteUnavailable : ProductionSiteUnavailable
    {
        internal readonly int[] Entities;
        internal readonly int Item;
        internal BoxRouteUnavailable(int item, int[] entities) : base(LayoutPlanner.ItemName(item) +
            " 보관함에서 투입 벨트까지 연결할 경로가 없습니다.") { Item = item; Entities = entities; }
    }

    internal sealed class OutletRouteUnavailable : ProductionSiteUnavailable
    {
        internal readonly SurfaceOutlet[] Outlets;
        internal OutletRouteUnavailable(SurfaceOutlet[] outlets) : base(LayoutPlanner.ItemName(outlets[0].ItemId) +
            " 출력 벨트를 다음 공정으로 연결할 수 없습니다.") { Outlets = outlets; }
    }

    internal sealed partial class ProductionChain : IAutomaticConstruction
    {
        internal PhaseAState Phase;
        internal bool LaunchWorkshop;
        internal Vector3[] PreferredCenters;
        internal bool OptionalStock;
        private bool Scoped { get { return Phase != null && Phase.Local(factory); } }
        private readonly PlanetFactory factory;
        private readonly RecipeProto target;
        private readonly int product;
        private double rate;
        private readonly long quantity;
        private readonly bool unlockedOnly, continuous, stockFinalProduct, localStudyLot, carryStudyInputs;
        private readonly int relayRecipe, relayInput;
        private readonly bool groupDepots;
        private readonly MallStock.Box destination;
        private readonly long beforeOrder;
        internal bool IndependentRed;
        internal bool OwnBox;
        // The last stage found no site with an arm into the shared box.
        internal bool RefusedBox { get { return destination!=null && plan!=null && stage==plan.Length-1; } }
        private readonly double reserveRate;
        private SupplyChainPlan.Order[] plan;
        private readonly SurfaceOutlet[] inventorySources;
        private SurfaceOutlet[] storedSources;
        private Dictionary<int, long> packedBacklog;
        private readonly HashSet<int> fabricationPath;
        [ThreadStatic] private static HashSet<int> activeSuppliers;
        internal static HashSet<int> ActiveSuppliers { get { return activeSuppliers; } }

        // A depot, power project or relay commissioned inside a supplier must
        // keep that supplier's ancestry even if it is constructed indirectly.
        // Descendants clone before adding an item. Sibling jobs see no change.
        internal struct SupplierScope : IDisposable
        {
            private readonly HashSet<int> previous;
            internal SupplierScope(HashSet<int> path)
            {
                previous = activeSuppliers;
                if (path != null && AutomationActor.IsCompanion) activeSuppliers = path;
            }
            public void Dispose() { activeSuppliers = previous; }
        }

        internal SupplierScope EnterSupplier() { return new SupplierScope(fabricationPath); }
        private readonly Dictionary<SupplyChainPlan.Order, SurfaceOutlet[]> outlets = new Dictionary<SupplyChainPlan.Order, SurfaceOutlet[]>();
        private int stage;
        private long outputDeadline;
        private long parkedAt;
        private AutoBuilder framePickup;
        private SavedWork paidOutput;
        private long[] paidStamp;
        private RemoteIndustry waitOwner;
        private RemoteIndustry.ParkReceipt pause;

        private void EndPause()
        {
            if (waitOwner!=null) waitOwner.EndWait(pause);
            pause=null;
            waitOwner=null;
        }

        // The receipt covers one finished line. When the chain moves on to
        // another one, the first line becomes ordinary stock.
        private void ForgetPause(string reason)
        {
            if (parkedAt==0) return;
            Debug.Log("DSP Layout Planner site search: async handover tick="+GameMain.gameTick+" since="+parkedAt+
                " owners="+(paidStamp==null ? 0 : paidStamp.Length)+" reason="+reason);
            EndPause();
            parkedAt=0;
            paidOutput=null;
            paidStamp=null;
        }

        internal bool Parked
        {
            get { return parkedAt>0 || builder!=null && builder.StockParked ||
                refill!=null && refill.StockParked || depot!=null && depot.StockParked; }
        }

        private void ReleaseOutput(SupplyChainPlan.Order row,bool receipt)
        {
            if (parkedAt==0) return;
            bool intact=paidOutput!=null && !paidOutput.Invalidated && !paidOutput.Retiring &&
                paidOutput.Owners.Length==paidStamp.Length;
            for (int i=0;pause==null && intact && i<paidStamp.Length;i++)
            {
                int id=paidOutput.Owners[i];
                intact=paidStamp[i]>0 && FactoryStock.Generation(factory,id)==paidStamp[i] &&
                    ConstructionRecovery.Matches(factory,id,paidOutput.Parts[i]);
            }
            intact=intact && (pause!=null ? pause.Check(factory,false) :
                ConstructionRecovery.RequiredConnections(factory,paidOutput));
            Debug.Log("DSP Layout Planner site search: async release tick="+GameMain.gameTick+" since="+parkedAt+
                " recipe="+row.Recipe.Id+" owners="+paidStamp.Length+" intact="+intact+" cargo="+receipt);
            paidOutput=null;
            paidStamp=null;
            EndPause();
            parkedAt=0;
            if (!intact)
                throw new ProductionSiteUnavailable("첫 생산 대기 중 설비 또는 연결이 변경되어 소유권을 다시 확인합니다.");
        }
        private bool dischargeExtended;
        private AutoBuilder builder, refill, depot;
        private SurfaceSupply.MinePlan recoveryMine;
        private SupplyChainPlan.Order attemptedMine;
        private int recoveryOre;
        private DepotSurvey depotSurvey;
        internal int StudyTech;
        internal long StudyStartHashes;
        internal long StudyDemand;
        private long renewedUnits;
        internal long FundedStudyUnits { get { return LotSize + renewedUnits; } }
        private readonly List<SurfaceStockRelay> studyInlets = new List<SurfaceStockRelay>();
        private readonly List<SurfaceStockRelay> studyTransfers = new List<SurfaceStockRelay>();
        private long checkStudyTransfers, transferDeadline, sunrise;
        private int transferRetries;
        private SupplyChainPlan.Order checkedForRefill;
        private bool betweenStages;
        private FactoryPowerExpansion powerExpansion;
        private FactoryPowerSite preparedSite;
        private StagedPowerRequired committedGrid;
        private SupplyChainPlan.Order reinforcedOrder;
        private SupplyChainPlan.Order gridRetryOrder;
        private int gridRetryCount;

        // Only a completed wave can be repriced. Failed builds and pending
        // jobs retain their normal recovery path and construction ownership.
        internal static bool RetryGridLoad(bool science,bool pending,int built,int planned,int retries)
        {
            return science && !pending && planned>0 && built==planned && retries>=0 && retries<3;
        }
        // No installed machine, terminal or pending power wave is handed off
        // mid-build. The next builder rechecks every socket and inlet.
        internal int PaidBoundary
        {
            get { return continuous && stage>0 && stage<plan.Length && !Complete && builder==null &&
                depot==null && depotSurvey==null && refill==null && powerExpansion==null &&
                committedGrid==null && preparedSite==null && transferDeadline==0 && !waitingForOutlet &&
                !HasCommittedConstruction && CanPauseForDelivery ? stage : 0; }
        }

        internal bool IsUnpaidSurvey
        {
            get { return !Complete && stage==0 && outlets.Count==0 && depot==null && powerExpansion==null &&
                committedGrid==null && preparedSite==null && refill==null && CanPauseForDelivery && !HasCommittedConstruction; }
        }

        internal bool HasCommittedConstruction
        {
            get { return !Complete && (builder!=null && builder.HasCommittedConstruction ||
                depot!=null && depot.HasCommittedConstruction || refill!=null && (refill.HasCommittedConstruction ||
                reconnecting && recoveryMine!=null && recoveryMine.ExistingMiner==0) ||
                powerExpansion!=null && powerExpansion.Job!=null && powerExpansion.Job.HasCommittedConstruction); }
        }

        // The study is only the name a cube line was ordered under. Refineries
        // that stand already, or a chosen site, serve the next study as well.
        internal bool OutlivesStudy
        {
            get { return continuous && !localStudyLot && AutomationActor.IsCompanion && !Complete &&
                product>=6001 && product<=6003 && (stage>0 || builder!=null && builder.SiteChosen); }
        }
        internal bool Carried;
        internal string LineProgress
        {
            get { return "stage="+stage+"/"+(plan==null ? 0 : plan.Length)+" rate="+PlannedRate.ToString("0.##"); }
        }

        // Keep the paid upstream orders and the exact remaining shipment bill.
        // Only an unpaid, replaceable stage may be requoted at a lower rate.
        // A failed direct ore belt need not discard completed intermediate
        // workshops. Reprice this finite step using a paid local input box.
        // All ordinary site, clearance, power and pickup checks still run.
        internal bool PackStudyOre(ProductionSiteUnavailable error)
        {
            if (!Scoped || !AutomationActor.IsCompanion || continuous || Complete || !stockFinalProduct ||
                product<6003 || product>6005 || !GameMain.history.TechUnlocked(1605) ||
                !(AdvanceYellow || IsFundedStudyLot && StudyTech==GameMain.history.currentTech) ||
                error==null || error.UnroutedInputs==null || builder==null || stage<0 || stage>=plan.Length ||
                HasCommittedConstruction || !CanPauseForDelivery || powerExpansion!=null || committedGrid!=null ||
                preparedSite!=null || depot!=null || depotSurvey!=null || refill!=null) return false;
            var order=plan[stage];
            var recipe=order.Recipe;
            int index=Array.IndexOf(recipe.Outputs,order.Product);
            if (order.Quantity<=0 || error.FailedRecipe!=recipe.Id || index<0 || recipe.OutputCounts[index]<=0)
                return false;
            foreach (int ore in error.UnroutedInputs)
            {
                int input=Array.IndexOf(recipe.Inputs,ore);
                if ((ore!=1003 && ore!=1004) || input<0 || recipe.InputCounts[input]<=0 ||
                    order.PackedInputs.Contains(ore) || order.Sources.Any(o=>o.Product==ore)) continue;
                long batches=1+(order.Quantity-1)/recipe.OutputCounts[index];
                long amount=checked(batches*recipe.InputCounts[input]);
                long prior;
                packedBacklog.TryGetValue(ore,out prior);
                var actor=AutomationActor.Current;
                long stock=actor.package.GetItemCount(ore)+MallStock.CollectableCount(factory,ore)
                    +MatrixBuffers.ReceiverStock(factory,ore);
                if (amount<=0 || prior<0 || stock-prior<amount || amount>CompanionOre.ShipmentLimit(ore)) continue;
                builder.Dispose();
                builder=null;
                order.InstalledInputs.Remove(ore);
                order.PackedInputs=order.PackedInputs.Concat(new[]{ore}).ToArray();
                packedBacklog[ore]=prior+amount;
                Status=LayoutPlanner.ItemName(ore)+" 확보 재고로 공급 창고 계획 · "+amount;
                return true;
            }
            return false;
        }

        internal bool RetryStudyStage(double targetRate)
        {
            if (targetRate<5 && GravityOrder && DysonResearch.StressShift(GameMain.gameTick,GameMain.history.currentTech)) return false;
            // Before T1605 AdvanceYellow only names the first Yellow lot.
            bool advance=AdvanceYellow && (OptionalStock || !GameMain.history.TechUnlocked(1605));
            if(!AutomationActor.IsCompanion || continuous && !RecurringMatrix || Complete ||
                !advance && !RecurringMatrix && (!IsFundedStudyLot || StudyTech<=0 || GameMain.history.currentTech!=StudyTech) || builder==null ||
                stage<0 || stage==0 && !RecurringMatrix || stage>=plan.Length || HasCommittedConstruction || !CanPauseForDelivery ||
                powerExpansion!=null || committedGrid!=null || preparedSite!=null ||
                depot!=null || depotSurvey!=null || refill!=null || !(targetRate>0) ||
                targetRate>=PlannedRate) return false;
            foreach(var source in plan[stage].Sources)
            {
                if (GravityOrder && source.Shared)
                {
                    var survey=new SurfaceSupply(factory.planet,GameMain.history,excludedBoxes:excludedBoxes);
                    survey.IncludeShared(sharedDepots);
                    var r=plan[stage].Recipe;
                    double need=RecoveryFeed(plan[stage].PerMinute*targetRate/PlannedRate,
                        r.InputCounts[Array.IndexOf(r.Inputs,source.Product)],
                        r.OutputCounts[Array.IndexOf(r.Outputs,plan[stage].Product)]);
                    if (!survey.InstalledFeeds(source.Product).Any(f=>sharedDepots.ContainsKey(f.Entity) &&
                        f.PerMinute+.0001>=need)) return false;
                    continue;
                }
                SurfaceOutlet[] flow;
                if(!outlets.TryGetValue(source,out flow) ||
                    !flow.Any(o=>o.ItemId==source.Product && IsOpen(o))) return false;
            }
            double factor=targetRate/PlannedRate;
            builder.Dispose();
            builder=null;
            for(int i=stage;i<plan.Length-1;i++)
                if (!metalRows.Contains(plan[i])) plan[i].PerMinute*=factor;
            plan[plan.Length-1].PerMinute=targetRate;
            if (RecurringMatrix)
            {
                // A later paid socket change can call PlanRemaining again.
                // Do not silently restore the oversized bid on that replan.
                rate=targetRate;
                BlockedStudyInput=null;
                UnityEngine.Debug.Log("DSP Layout Planner site search: recurring resize color="+product+
                    " stage="+stage+" rate="+rate+" tick="+GameMain.gameTick);
            }
            Status=LayoutPlanner.ItemName(plan[stage].Product)+" 재배치 · 완료한 상류 공정 "+stage+"곳 유지";
            return true;
        }
        internal bool LeavesRoomFor(AutoBuilder addition)
        {
            return powerExpansion == null && preparedSite == null && depotSurvey == null &&
                (builder == null || builder.LeavesRoomFor(addition)) && (refill == null || refill.LeavesRoomFor(addition)) &&
                (depot == null || depot.LeavesRoomFor(addition));
        }

        internal bool CanPauseForDelivery
        {
            get { return outletJob==null && framePickup==null && depotSurvey == null && (builder == null || builder.CanPauseForDelivery) && (refill == null || refill.CanPauseForDelivery) &&
                (depot == null || depot.CanPauseForDelivery) &&
                (powerExpansion == null || powerExpansion.Job == null || powerExpansion.Job.CanPauseForDelivery); }
        }
        private bool replanned;
        internal void AddUnfundedConstruction(HashSet<int> materials)
        {
            if (builder != null) builder.AddUnfundedConstruction(materials);
            if (depot != null) depot.AddUnfundedConstruction(materials);
            if (refill != null) refill.AddUnfundedConstruction(materials);
            if (powerExpansion != null && powerExpansion.Job != null) powerExpansion.Job.AddUnfundedConstruction(materials);
        }
        private HashSet<int> plannedBoxItems;
        private readonly HashSet<int> excludedBoxes = new HashSet<int>();
        private readonly Dictionary<int,SiteConflict> rejectedBoxes=new Dictionary<int,SiteConflict>();
        private readonly HashSet<int> excludedOutlets = new HashSet<int>(), reroutedItems = new HashSet<int>();
        private readonly HashSet<int> replacementDepots = new HashSet<int>();
        private int inputDepotItem;

        private WorkCaption stageCaption;
        private string stageTitle,stageItem;
        private int titleIndex,titleCount;
        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal SavedWork TerminalWork { get; private set; }
        internal Vector3? FeedDestination;
        internal SavedWork CurrentWork { get { return builder == null ? null : builder.ConstructionWork; } }
        internal bool UsesOffworldOre { get { return packedBacklog.Keys.Any(item => OreExpedition.CanImport(factory, item)); } }
        // An installed outlet delivers one of these inputs, not a shipment or an earlier row of this plan.
        internal bool DrawsOn(params int[] items)
        {
            return plan.Any(order => order.Recipe.Inputs.Any(id => items.Contains(id) &&
                !order.PackedInputs.Contains(id) && !order.Sources.Any(child => child.Product == id)));
        }

        internal ProductionChain(RecipeProto target, int product, double rate, SurfaceOutlet[] inventorySources = null,
            long quantity = 0, HashSet<int> fabricationPath = null, bool unlockedOnly = false, bool continuous = false,
            MallStock.Box destination = null, double reserveRate = 0, bool stockFinalProduct = false)
            : this(target, product, rate, inventorySources, quantity, fabricationPath, unlockedOnly, continuous, destination, reserveRate, stockFinalProduct, false) { }

        internal ProductionChain(PhaseAState phase, RecipeProto target, int product, double rate, SurfaceOutlet[] inventorySources,
            long quantity, HashSet<int> fabricationPath = null, bool unlockedOnly = false, bool continuous = false,
            MallStock.Box destination = null, double reserveRate = 0, bool stockFinalProduct = false)
            : this(target, product, rate, inventorySources, quantity, fabricationPath, unlockedOnly, continuous, destination,
                reserveRate, stockFinalProduct, false, phase:phase) { }

        internal enum Purpose { Normal, Launch, PlantFuel, ParallelStudy }
        private readonly bool parallelStudy;
        private readonly bool plantFuel;
        internal bool RecurringFuel { get { return plantFuel && continuous; } }
        // The opening rods have a separate, prepaid r41 assembler and output
        // chest. Its inputs are finite. It contributes no recurring capacity.
        internal static ProductionChain StarterRods(PhaseAState phase,RecipeProto recipe,
            SurfaceOutlet[] sources,int rods)
        {
            return new ProductionChain(recipe,1802,3,sources,rods,null,true,false,null,0,true,true,true,
                phase:phase,purpose:Purpose.PlantFuel);
        }
        internal ProductionChain(PhaseAState phase,RecipeProto target,int product,double rate,
            SurfaceOutlet[] sources,long quantity,Purpose purpose)
            : this(target,product,rate,sources,quantity,null,true,true,null,0,true,false,phase:phase,purpose:purpose) { }

        private ProductionChain(RecipeProto target, int product, double rate, SurfaceOutlet[] inventorySources,
            long quantity, HashSet<int> fabricationPath, bool unlockedOnly, bool continuous, MallStock.Box destination,
            double reserveRate, bool stockFinalProduct, bool localStudyLot, bool carryStudyInputs = false,
            int relayRecipe = 0, int relayInput = 0, bool groupDepots = false, PhaseAState phase = null,
            Purpose purpose = Purpose.Normal)
        {
            factory = AutomationActor.Planet.factory;
            Phase = phase;
            this.target = target;
            LaunchWorkshop=purpose==Purpose.Launch;
            plantFuel=purpose==Purpose.PlantFuel;
            parallelStudy=purpose==Purpose.ParallelStudy;
            this.product = product;
            this.rate = rate;
            this.quantity = quantity;
            this.unlockedOnly = unlockedOnly;
            this.continuous = continuous;
            this.stockFinalProduct = stockFinalProduct;
            this.localStudyLot = localStudyLot;
            this.carryStudyInputs = carryStudyInputs;
            this.relayRecipe=relayRecipe;
            this.relayInput=relayInput;
            this.groupDepots=groupDepots;
            this.destination = destination;
            if(CompanionNews.Listening && AutomationActor.IsCompanion && !GameMain.history.TechUnlocked(1605))
                beforeOrder=FactoryStock.PaidThrough(factory);
            this.reserveRate = reserveRate;
            this.fabricationPath = fabricationPath ?? ActiveSuppliers;
            this.inventorySources = inventorySources ?? new SurfaceOutlet[0];
            PlanRemaining();
        }

        internal static ProductionChain FundedStudyLot(RecipeProto recipe, int item, double rate, SurfaceOutlet[] known, long maximum)
        {
            return new ProductionChain(recipe, item, rate, known, maximum, null, true, false, null, 0, true, true);
        }

        // The continuous workshop already failed to connect its belts. This
        // alternate quote can spend only physical stock for the current study.
        // It still constructs, powers and runs the actual production machines.
        internal static ProductionChain CarriedStudyLot(RecipeProto recipe, int item, double rate, SurfaceOutlet[] known, long maximum)
        {
            return new ProductionChain(recipe, item, rate, known, maximum, null, true, false, null, 0, true, true, true);
        }

        internal static ProductionChain DepotStudyLot(RecipeProto recipe,int item,double rate,SurfaceOutlet[] known,
            long maximum,int blockedRecipe,int input)
        {
            if(maximum<1 || blockedRecipe<=0 || input<=0 || !AutomationActor.IsCompanion ||
                MallStock.CollectableCount(AutomationActor.Current.factory,input)<=0) return null;
            // When several belts cannot meet, quote adjacent input boxes for all
            // stocked parts of the same machine. Preserve every other line.
            var blocked=LDB.recipes.Select(blockedRecipe);
            bool combined=blocked!=null && blocked.Items!=null && blocked.Items.Length>1 &&
                blocked.Items.Any(id=>id!=input && MallStock.CollectableCount(AutomationActor.Current.factory,id)>0);
            for(int attempt=combined ? 0 : 1;attempt<2;attempt++)
            {
                ProductionChain lot;
                try
                {
                    lot=new ProductionChain(recipe,item,rate,known,maximum,null,true,false,null,0,true,true,true,
                        blockedRecipe,input,attempt==0);
                }
                catch(ProductionSiteUnavailable) { continue; }
                if((attempt>0 || lot.LotSize>=Math.Min(4,maximum)) &&
                    lot.plan.Any(o=>o.Recipe.Id==blockedRecipe && o.PackedInputs.Contains(input))) return lot;
                lot.Dispose();
            }
            return null;
        }

        private bool equipmentBatch;
        internal bool PreserveBlockedWorkshop(int item)
        {
            return equipmentBatch && item==product && builder!=null && builder.PreserveBlockedWorkshop(item);
        }
        internal static ProductionChain EquipmentBatch(RecipeProto recipe, int item, SurfaceOutlet[] known, int units, HashSet<int> path)
        {
            return new ProductionChain(recipe, item, 1, known, units, path, true, false, null, 0, true, true, true)
                { equipmentBatch = true };
        }

        // A finite Green starter can draw actual surplus from the same
        // owned stations as a funded research lot. A recurring line must
        // still prove the throughput of its own installed feeds.
        private bool AllowStudyReceiver
        {
            get { return localStudyLot && product>=6001 && product<=6006 ||
                GreenFreight(product,continuous,stockFinalProduct,quantity) &&
                Scoped && GameMain.history.TechUnlocked(1606) && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Scaling; }
        }

        internal static bool GreenFreight(int color,bool recurring,bool depot,long units)
        {
            return color==6005 && !recurring && depot && units>0;
        }

        private long StockForOrder(int item)
        {
            return (int)Math.Min(int.MaxValue,RemoteIndustry.Spendable(AutomationActor.Current,item) +
                MallStock.CollectableCount(factory,item) + (AllowStudyReceiver ? MatrixBuffers.ReceiverStock(factory,item) : 0));
        }

        internal bool ClaimStudyShipment(ResearchSupply.ShipmentReview review)
        {
            return carryStudyInputs && review.Claim(product,packedBacklog,StockForOrder);
        }

        internal bool UsesStockedInput()
        {
            if(AllowStudyReceiver && packedBacklog.Any(p=>p.Value>0 && MatrixBuffers.ReceiverStock(factory,p.Key)>0)) return true;
            if (AutomationActor.IsCompanion && packedBacklog.Any(entry => entry.Value > 0 &&
                AutomationActor.Current.package.GetItemCount(entry.Key) > 0)) return true;
            return MallStock.In(factory).Any(b => (packedBacklog.ContainsKey(b.Item) || plan.Any(o => o.InstalledInputs.ContainsValue(b.Entity))) &&
                b.PickupCount(factory) > 0);
        }

        internal RecipeProto TargetRecipe { get { return target; } }
        internal bool GreenTerminal { get; private set; }
        internal double PlannedRate { get { return plan == null || plan.Length == 0 ? rate : plan[plan.Length - 1].PerMinute; } }
        internal bool ResizeCampaignLine { get; set; }
        internal bool LocalStockSearch { get; set; }
        private int InstallationUnits;
        internal void PrepareInstallation(int units)
        {
            InstallationUnits=units;
            if (units <= 0 || !continuous || !AutomationActor.IsCompanion || destination != null) return;
            int first=SupplyChainPlan.SizeInstallation(plan);
            if (first==0) return;
            var needs=FactoryStock.InstallationNeeds(factory);
            var row=plan.First(o=>o.Product==first);
            if (Scoped) Phase.Bill(product, first, (int)Math.Min(int.MaxValue,row.Quantity));
            else needs.Record(first,(int)Math.Min(int.MaxValue,row.Quantity)-needs.Units(first));
            UnityEngine.Debug.Log("DSP Layout Planner site search: installation item="+product+" first="+first+
                " units="+row.Quantity+" rate="+rate+" start="+PlannedRate);
            rate=PlannedRate;
        }
        internal bool FinishKitFirst(ProductionSiteUnavailable error)
        {
            return InstallationUnits>0 && target.Handcraft && !HasCommittedConstruction &&
                BootstrapPolicy.ReleaseKit(product,InstallationUnits,error.SurveyInputs,
                    error.SurveyMachines,error.SurveyConnections,error.NoPoweredDepot);
        }
        // A fixed shipment can finish its last transfer while several output
        // cubes are still on the belt. Keep collecting the quoted batch until
        // those hashes arrive or the normal research stall timer expires.
        // Only a local lot may renew itself from the original inlet receipts.
        internal bool IsFundedStudyLot
        {
            get { return localStudyLot || StudyTech > 0 && !continuous && stockFinalProduct && quantity > 0; }
        }
        internal bool IsCarriedStudyLot { get { return carryStudyInputs; } }
        internal bool WaitingForStudyReceipt { get { return builder != null && builder.WaitingForStudyReceipt; } }
        internal bool SupplyingStudy { get { return StudyTech>0 && transferDeadline>0 && !Complete; } }
        internal long LotSize { get { return plan[plan.Length - 1].Quantity; } }
        internal ProductionSiteUnavailable BlockedStudyInput { get; private set; }
        // Repeated installation bills may add an ingredient line next to
        // working feeds. A supplier's own construction kit is never expanded
        // into another tree of suppliers.
        internal bool FitsInstallationOrder(bool repeated)
        {
            var final = plan[plan.Length - 1];
            return plan.Length == 1 || repeated && final.InstalledInputs.Count > 0 &&
                final.Sources.All(source => source.Sources.Length == 0);
        }

        // A research delivery is deliberately small. A smelter inlet can use an
        // entire ore shipment, without building the same finite chain twice.
        internal ProductionChain SizeForCompanionShipment(long missing)
        {
            if (quantity <= 0 || continuous || localStudyLot || missing <= quantity || !AutomationActor.IsCompanion) return this;
            var cargo = packedBacklog.Where(p => p.Value > 0 && CompanionOre.Supported(p.Key)).ToArray();
            if (cargo.Length == 0) return this;
            var worker = AutomationActor.Current;
            int concurrent = Math.Max(2,packedBacklog.Count(p => p.Value > worker.package.GetItemCount(p.Key)) + 1);
            long larger = missing;
            bool yellow=product==6003 && !GameMain.history.TechUnlocked(1605) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling;
            Func<int,int> limit=id=>yellow && id==1004 ? CompanionOre.CourierLimit(id) : CompanionOre.ShipmentLimit(id);
            foreach (var input in cargo)
            {
                long capacity = Math.Min(limit(input.Key),worker.package.GetItemCount(input.Key) +
                    RemoteProcurement.CargoRoom(worker,input.Key,concurrent));
                larger = Math.Min(larger, quantity * capacity / input.Value);
            }
            if (larger <= quantity) return this;
            ProductionChain alternative;
            try { alternative = new ProductionChain(target, product, rate, inventorySources, larger,
                unlockedOnly: unlockedOnly, stockFinalProduct: stockFinalProduct); }
            catch (ProductionSiteUnavailable) { return this; }
            if (alternative.plan.Length > plan.Length || alternative.packedBacklog.Any(p =>
                p.Value > worker.package.GetItemCount(p.Key) + (CompanionOre.Supported(p.Key) ?
                    Math.Min(limit(p.Key),RemoteProcurement.CargoRoom(worker,p.Key,concurrent)) :
                    MallStock.CollectableCount(factory,p.Key))))
            { alternative.Dispose(); return this; }
            Dispose();
            return alternative;
        }

        // A prior single-load machine can retain its full rated speed even
        // after its last input is spent. Only count a previous line against a
        // new finite study when it has replenishment. Measured tank inventory
        // and the suppliers built by this order are accounted for separately.
        private bool CanCreditPreviousOutput(SurfaceOutlet source)
        {
            if (!stockFinalProduct || quantity <= 0 || continuous || localStudyLot ||
                target.Type != ERecipeType.Research || !AutomationActor.IsCompanion) return true;
            return source.SelfFed || source.Station != null || source.Relays.Length != 0;
        }

        internal static bool DirectProcess(bool recurring,bool process,bool shared,bool final,int consumers)
        {
            return recurring && process && !shared && !final && consumers==1;
        }

        private bool ProcessLane(SupplyChainPlan.Order order)
        {
            // Never give two siblings the same belt. The parent keeps its
            // exact live discharge until it is linked or has to be repriced.
            return continuous && (plantFuel || LaunchWorkshop) && Scoped &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                DirectProcess(continuous,true,order.Shared,stage==plan.Length-1,
                    plan.Skip(stage+1).Count(o=>o.Sources.Contains(order)));
        }

        // The smelter is already a paid, belted stage. Its only consumer
        // can use the open tail after a real discharge. Forcing an extra
        // warehouse here rules out otherwise feasible powered footprints.
        internal static bool DirectStage(int color,int part,bool recurring,bool last)
        {
            return recurring && !last && color>=6003 && color<=6005 &&
                (part==1106 || part==1105 || part==1302 || part==1303 || part==1115 ||
                 part==1114 || part==1109 || part==1117 || part==1118 || part==1112 ||
                 part==1104 || part==1116 || part==1123 || part==1124 || part==1113 ||
                 part==1301 || part==1402 || color==6005);
        }

        // A reserve for hand collection can use the first cheap arm. A
        // recurring replacement has to feed this exact input continuously.
        internal static double RecoveryFeed(double rate,int cost,int output)
        {
            return rate>0 && !double.IsInfinity(rate) && cost>0 && output>0 ? rate*cost/output : 0;
        }

        internal bool RecurringMatrix
        {
            get { return continuous && (product>=6003 && product<=6005 || parallelStudy && (product==6001 || product==6002)) && Scoped &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling; }
        }

        // The wells decide how much hydrogen a red row can get. Look for that
        // site before coal and smelters are paid that would have to wait for it.
        private SupplyChainPlan.Order[] OilFirst(SupplyChainPlan.Order[] rows)
        {
            if (!AutomationActor.IsCompanion || !continuous || GravityOrder || plantFuel || LaunchWorkshop || ProcessBlock ||
                rows.Length<3) return rows;
            var last=rows[rows.Length-1];
            return rows.OrderByDescending(q=>q!=last && q.Recipe.Id==16 && q.Sources.Length==0).ToArray();
        }

        // One well has to feed the whole row, and the best free one may lie on the
        // far side of the planet. Build what the crude within reach can carry.
        private bool ShrinkOil(SupplyChainPlan.Order order,ProductionSiteUnavailable error)
        {
            if (!AutomationActor.IsCompanion || !continuous || GravityOrder || plantFuel || LaunchWorkshop || ProcessBlock ||
                RecurringMatrix && GameMain.history.TechUnlocked(1312) || order.Recipe.Id!=16 || error.PowerShortage ||
                error.UnroutedInputs==null || !error.UnroutedInputs.Contains(1007) || builder==null || builder.HasCommittedConstruction ||
                committedGrid!=null || powerExpansion!=null) return false;
            int made=Array.IndexOf(order.Recipe.Outputs,order.Product);
            if (made<0) return false;
            double need=RecoveryFeed(order.PerMinute,order.Recipe.InputCounts[0],order.Recipe.OutputCounts[made]);
            if (!(need>0)) return false;
            var map=new SurfaceSupply(factory.planet,GameMain.history,
                CurrentSources().Where(o=>IsOpen(o) && !excludedOutlets.Contains(o.EntityId)).ToArray(),excludedBoxes:excludedBoxes);
            double spare=map.OutletCapacity(1007);
            double can=spare>=30 && spare<need-.01 ? spare : need*.7;
            if (can<30) return false;
            double before=PlannedRate,factor=can/need;
            builder.Dispose();
            builder=null;
            for (int i=stage;i<plan.Length;i++)
                if (!metalRows.Contains(plan[i])) plan[i].PerMinute*=factor;
            rate=PlannedRate;
            BlockedStudyInput=null;
            UnityEngine.Debug.Log("DSP Layout Planner site search: oil row resized product="+product+" rate="+before.ToString("0.##")+
                ">"+rate.ToString("0.##")+" crude="+need.ToString("0.#")+">"+can.ToString("0.#")+" free="+spare.ToString("0.#")+
                " stage="+stage+"/"+plan.Length+" tick="+GameMain.gameTick);
            return true;
        }

        // Hydrogen that flows already and that nobody draws comes before another
        // oil row. The solver only takes an outlet that covers the whole order,
        // so a red row is cut to the outlet. One lab burns 20 a minute.
        private void FitRefined(SurfaceSupply map)
        {
            if (product!=6002 || !continuous || localStudyLot || !AutomationActor.IsCompanion || GravityOrder ||
                plantFuel || LaunchWorkshop || ProcessBlock || GameMain.history.TechUnlocked(1312)) return;
            int input=Array.IndexOf(target.Items,1120), output=Array.IndexOf(target.Results,product);
            if (input<0 || output<0) return;
            double need=RecoveryFeed(rate,target.ItemCounts[input],target.ResultCounts[output]);
            double open=map.InstalledFeeds(1120).Select(f=>f.PerMinute).DefaultIfEmpty(0).Max();
            if (open<20 || need<=open+.0001) return;
            double before=rate;
            rate*=open/need;
            UnityEngine.Debug.Log("DSP Layout Planner site search: red row fits outlet tick="+GameMain.gameTick+
                " rate="+before.ToString("0.##")+">"+rate.ToString("0.##")+" hydrogen="+open.ToString("0.#")+"/"+need.ToString("0.#"));
        }

        private IEnumerable<SurfaceOutlet> CurrentSources()
        {
            if (GasConversion)
            {
                var freight=FactoryStock.Freight(factory);
                return FactoryStock.In(factory).Where(o=>o.ItemId==1120 &&
                    (RemoteIndustry.Current.Owns(factory.planet,freight.ReceiverForBelt(o.EntityId,1120)) ||
                    o.SelfFed && !o.Finite && o.PressuredTank(factory)));
            }
            if (ProcessBlock && LaunchWorkshop && product==1503)
                return FactoryStock.RecurringSources(factory,inventorySources).Where(o=>o.ItemId!=1501);
            return GravityOrder ? FactoryStock.GravitySources(factory,inventorySources) :
                plantFuel ? FactoryStock.RecurringSources(factory,inventorySources) :
                RecurringMatrix ? FactoryStock.RecurringSources(factory,inventorySources) :
                inventorySources.Concat(FactoryStock.In(factory));
        }

        // Use the ore as soon as the belt is ready. A completed smelter
        // or processor can supply a paid row even if chemistry needs a
        // second site. Move its entire dependency tree, never a consumer
        // ahead of an unpaid input. Preserve each original feed claim.
        internal static bool BesideChip(SupplyChainPlan.Order[] rows,SupplyChainPlan.Order processor)
        {
            if (processor.Shared || processor.Recipe.Id!=51 || processor.Product!=1303) return false;
            int from=Array.IndexOf(rows,processor),to=-1;
            for (int i=0;i<rows.Length;i++)
            {
                if (rows[i].Sources==null || !rows[i].Sources.Contains(processor)) continue;
                if (to>=0 || rows[i].Recipe.Id!=52) return false;
                to=i;
            }
            if (from<0 || to<=from) return false;
            Array.Copy(rows,from+1,rows,from,to-from-1);
            rows[to-1]=processor;
            return true;
        }

        // An installed circuit is used now, while its signed outlet is
        // still free. Protect this private processor discharge through the
        // intervening collider and lens builds, just like a metal sibling.
        internal static bool PinProcessor(SupplyChainPlan.Order[] rows,SupplyChainPlan.Order row)
        {
            int circuit;
            if (row.Shared || row.Recipe.Id!=51 || row.Product!=1303 ||
                !row.InstalledInputs.TryGetValue(1301,out circuit) || circuit<=0) return false;
            int index=Array.IndexOf(rows,row);
            if (index<0) return false;
            var users=rows.Where(r=>r.Sources!=null && r.Sources.Contains(row)).ToArray();
            return users.Length==1 && users[0].Recipe.Id==52 && Array.IndexOf(rows,users[0])>index &&
                !rows.Any(r=>r!=row && r.InstalledInputs.Values.Contains(circuit));
        }

        internal static SupplyChainPlan.Order[] ScienceOrder(SupplyChainPlan.Order[] quoted)
        {
            var sequence=new List<SupplyChainPlan.Order>(quoted.Length);
            var visited=new HashSet<SupplyChainPlan.Order>();
            Action<SupplyChainPlan.Order> append=null;
            append=order=>{
                if (!visited.Add(order)) return;
                foreach (var input in order.Sources) append(input);
                sequence.Add(order);
            };
            foreach (int part in new[]{1106,1105,1302,1303,1121,1116,1123,1124,1402})
                foreach (var step in quoted.Where(o=>o.Product==part)) append(step);
            foreach (var step in quoted) append(step);
            return sequence.ToArray();
        }

        // r32 is a useful co-product only where its raw input can be
        // supplied. Do not let a smaller deficit on an absent rare ore
        // displace the r31 graphite and acid bill in a failed bid.
        private static bool RenewableIngredients(SupplyChainPlan.Recipe recipe,SurfaceSupply map)
        {
            return SupplyChainPlan.ReachableIngredients(recipe.Inputs,
                id=>map.RawCapacity(id,1)>0 || map.InstalledFeeds(id).Any(f=>f.Entity>0 && f.PerMinute>0));
        }
        internal static bool GravityRecipe(int recipe,bool ice)
        {
            return ice || recipe!=32;
        }

        // A prepaid r65 depot may still have no export after a forecast
        // changes. Price both real consumers together before asking for
        // another ore discharge. Never share a tail or a finite stock lot.
        internal static bool PairTitanium(double first,double second,double live,int held,int exports,int ports)
        {
            double sum=first+second;
            return first>0 && second>0 && ports>=2 && exports==0 && !double.IsInfinity(live) &&
                live+.0001>=sum && held>=Math.Ceiling(10*sum);
        }

        private void UseTitaniumDepot()
        {
            var smelt=plan.FirstOrDefault(q=>q.Product==1106 && q.Recipe.Id==65 && !q.Shared &&
                q.Sources.Length==0 && q.InstalledInputs.ContainsKey(1004));
            if (smelt==null) return;
            var consumers=plan.Where(q=>q.Sources.Contains(smelt)).ToArray();
            var paid=plan.Where(q=>q.InstalledInputs.ContainsKey(1106)).ToArray();
            if (consumers.Length!=1 || paid.Length!=1 || consumers[0]==paid[0]) return;
            int id=paid[0].InstalledInputs[1106];
            if (excludedBoxes.Contains(id) || !FactoryStock.MatrixPart(factory,id) ||
                FactoryStock.Generation(factory,id)<=0) return;
            var box=MallStock.In(factory).FirstOrDefault(b=>b.Entity==id && b.Item==1106 && b.Locker==null &&
                b.Supplied && b.Exports==0 && !b.UnfilteredExport);
            if (box==null || box.Find(factory)==null) return;
            var recipe=paid[0].Recipe;
            int input=Array.IndexOf(recipe.Inputs,1106),result=Array.IndexOf(recipe.Outputs,paid[0].Product);
            if (input<0 || result<0) return;
            double first=RecoveryFeed(paid[0].PerMinute,recipe.InputCounts[input],recipe.OutputCounts[result]);
            double live=FactoryStock.BoxRate(factory,id);
            int held=box.Find(factory).GetItemCount(1106);
            int ports=Enumerable.Range(0,LDB.items.Select(factory.entityPool[id].protoId).prefabDesc.slotPoses.Length)
                .Count(p=>box.FreePort(factory,p));
            if (!PairTitanium(first,smelt.PerMinute,live,held,box.Exports,ports)) return;
            var bank=new SurfaceSupply.SharedDepot(factory,id,1106,first+smelt.PerMinute);
            if (!bank.OwnsFeed(factory,id,1106) || bank.Remaining(factory,box)+.0001<first+smelt.PerMinute) return;
            var user=consumers[0];
            user.Sources=user.Sources.Where(s=>s!=smelt).ToArray();
            user.InstalledInputs.Add(1106,id);
            sharedDepots[id]=bank;
            plan=plan.Where(q=>q!=smelt).ToArray();
            Debug.Log("DSP Layout Planner site search: paired titanium tick="+GameMain.gameTick+
                " box="+id+" consumers="+user.Recipe.Id+"/"+recipe.Id+" total="+(first+smelt.PerMinute)+
                " live="+live+" stock="+held);
        }

        private bool GravityOrder { get { return RecurringMatrix && product==6005; } }

        internal static bool PreferConversion(double rate,SupplyChainPlan.Feed[] hydrogen,SupplyChainPlan.Feed[] natural)
        {
            if (!(rate>0) || double.IsInfinity(rate) || natural.Any(d=>d.PerMinute>=75)) return false;
            var ports=hydrogen.Where(x=>x.Entity>0).GroupBy(x=>x.Entity)
                .Select(g=>g.Max(x=>x.PerMinute)).OrderByDescending(x=>x).ToArray();
            return ports.Length>=2 && ports[0]>=12*rate && ports[1]>=10*rate;
        }

        internal static double GravityDesign(int recipe,double rate)
        {
            // r38 has a 12-second cycle and r102 consumes one chip per
            // two cubes. A sub-floor opening bid should not lock both
            // outputs to one machine for the lifetime of the two belts.
            if (!(rate>0)) return rate;
            switch (recipe)
            {
                case 38: case 102: return Math.Max(15,rate);
                case 28: case 99: return Math.Max(15,rate);
                case 59: return Math.Max(60,rate);
                case 53: case 98: return Math.Max(30,rate);
                case 97: case 31: return Math.Max(60,rate);
                case 17: return Math.Max(90,rate);
                default: return rate;
            }
        }

        // The opening gas quote prices only the direct D2 path. The local
        // motor and coil rows must be able to serve all three paid floors
        // once the conversion belt opens, even on that smaller gas quote.
        internal static double StackDesign(int recipe,double rate)
        {
            if (!(rate>0)) return rate;
            switch (recipe)
            {
                case 6: return Math.Max(120,rate);
                case 5: return Math.Max(60,rate);
                case 28: case 99: return Math.Max(15,rate);
                default: return rate;
            }
        }

        internal static double MetalDraw(int recipe,int item,double cubes)
        {
            if (!(cubes>0) || double.IsInfinity(cubes)) return 0;
            if (recipe==99 && item==1104) return 2*cubes;
            if (recipe==6 && item==1104) return 4*cubes;
            if (recipe==97 && item==1101) return 8*cubes;
            return 0;
        }

        private readonly HashSet<SupplyChainPlan.Order> metalRows=new HashSet<SupplyChainPlan.Order>();
        private readonly Dictionary<SupplyChainPlan.Order,Action> originalMetal=
            new Dictionary<SupplyChainPlan.Order,Action>();

        private bool RetainMetal(SupplyChainPlan.Order row)
        {
            Action restore;
            if (!originalMetal.TryGetValue(row,out restore) || committedGrid!=null ||
                preparedSite!=null || builder!=null && builder.HasCommittedConstruction) return false;
            if (builder!=null) { builder.Dispose(); builder=null; }
            restore();
            originalMetal.Remove(row);
            metalRows.Remove(row);
            // A paid smelter that could not reach its consumer remains
            // an installed stage. Only remove an unpaid quotation.
            if (plan[stage]==row) plan=plan.Where(p=>p!=row).ToArray();
            rowAttempts=0;
            surveyDue=surveyLimit=0;
            Debug.Log("DSP Layout Planner site search: metal fallback tick="+GameMain.gameTick+
                " material="+row.Product+" stage="+stage);
            return true;
        }

        private void ReserveMetals(SupplyChainPlan.Recipe[] recipes,SurfaceSupply map)
        {
            metalRows.Clear();
            originalMetal.Clear();
            bool opening=RemoteIndustry.Current.GreenReceipt<=0;
            foreach (var consumer in plan.Where(q=>opening ? q.Recipe.Id==99 :
                q.Recipe.Id==6 || q.Recipe.Id==97).ToArray())
            {
                int metal=consumer.Recipe.Id==97 ? 1101 : 1104;
                double draw=MetalDraw(consumer.Recipe.Id,metal,15);
                if (consumer.Sources.Any(q=>q.Product==metal && !q.Shared && q.PerMinute>=draw)) continue;
                int smelt=metal==1104 ? 3 : 1;
                // Independent smelting, with the same raw capacity, grid,
                // sorter and site checks as every other installed row.
                var solver=new SupplyChainPlan(recipes.Where(r=>r.Id==smelt),map.RawCapacity,true);
                int[] missing;
                var row=solver.Build(metal,smelt,draw,out missing,(long)Math.Ceiling(10*draw));
                if (row==null || row.Length!=1) continue;
                int index=Array.IndexOf(plan,consumer);
                int oldFeed;
                bool installed=consumer.InstalledInputs.TryGetValue(metal,out oldFeed);
                var prior=consumer.Sources;
                var expanded=InsertBranch(plan,index,metal,row);
                if (expanded==null) continue;
                originalMetal.Add(row[0],()=>{
                    consumer.Sources=prior;
                    if (installed) consumer.InstalledInputs[metal]=oldFeed;
                });
                plan=expanded;
                metalRows.Add(row[0]);
                Debug.Log("DSP Layout Planner site search: metal order tick="+GameMain.gameTick+
                    " recipe="+consumer.Recipe.Id+" material="+metal+" draw="+draw);
            }
        }

        private bool OilExpansion
        {
            get { return product==1114 && target.ID==16 && continuous && Scoped &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0; }
        }
        private bool GasConversion
        {
            get { return product==1121 && target.ID==40 && continuous && Scoped &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0; }
        }
        private readonly Dictionary<int,SurfaceSupply.SharedDepot> sharedDepots =
            new Dictionary<int,SurfaceSupply.SharedDepot>();

        // Freight shares vary during a vessel round trip. A paid inlet can
        // recover without discarding the other seven reservations. Only a
        // single live feed may cover the complete ore bill.
        internal static int YellowFeed(double bill,SupplyChainPlan.Feed[] feeds)
        {
            return !(bill>0) ? 0 : feeds.Where(f=>f.Entity>0 && f.PerMinute+.0001>=bill)
                .OrderByDescending(f=>f.PerMinute).ThenBy(f=>f.Entity).Select(f=>f.Entity).FirstOrDefault();
        }

        // Only the owner's r65 delivery can bridge a ship cycle. Never
        // convert a second consumer's stock, or a dry route, to surplus.
        internal static bool TitaniumCycle(double need,double source,double transport,bool live)
        {
            return live && need>0 && Math.Min(source,transport)+.0001>=2*need;
        }

        private IEnumerable<SurfaceOutlet> TitaniumOutputs()
        {
            if (RecurringMatrix && product==6003 && (GameMain.history.TechUnlocked(1141) || OpeningCrystals))
                foreach (var tail in deliveries.Keys.Where(o=>o.ItemId==1106 && IsOpen(o)))
                    yield return DeliveryFor(tail);
        }
        private bool OpeningCrystals
        {
            get { var owner=RemoteIndustry.Current;
                return owner!=null && owner.Scaling && owner.Campaign!=null && owner.Campaign.CrystalBridge &&
                    GameMain.history.TechUnlocked(1605); }
        }
        private long titaniumDeadline;
        private bool RefreshTitanium(SupplyChainPlan.Order row,SurfaceSupply survey)
        {
            int item=row.Recipe.Id==65 ? 1004 : row.Recipe.Id==26 ? 1106 : 0;
            if (!RecurringMatrix || product!=6003 || item==0 || !(GameMain.history.TechUnlocked(1141) || OpeningCrystals) ||
                !row.InstalledInputs.ContainsKey(item) && !row.Sources.Any(o=>o.Product==item)) return false;
            int i=Array.IndexOf(row.Recipe.Inputs,item),j=Array.IndexOf(row.Recipe.Outputs,row.Product);
            double need=RecoveryFeed(row.PerMinute,row.Recipe.InputCounts[i],row.Recipe.OutputCounts[j]);
            var feeds=survey.InstalledFeeds(item);
            int pinned;
            if (row.InstalledInputs.TryGetValue(item,out pinned) && titaniumDeadline==0 &&
                feeds.Any(f=>f.Entity==pinned && f.PerMinute+.0001>=need)) return false;
            int id=YellowFeed(need,feeds);
            long now=GameMain.gameTick;
            if (id>0)
            {
                if (titaniumDeadline!=0 || pinned!=0 && id!=pinned)
                    Debug.Log("DSP Layout Planner site search: yellow rebound tick="+now+" inlet="+id+" bill="+need);
                if (pinned!=0) row.InstalledInputs[item]=id;
                surveyDue=titaniumDeadline=0;
                return false;
            }
            // Smelters pass the same freight dip through at two ore per ingot.
            if (!feeds.Any(f=>f.PerMinute>0) ||
                FactoryStock.Freight(factory).SourceRate(1004)<need*(item==1106 ? 2 : 1))
            { surveyDue=titaniumDeadline=0; return false; }
            if (titaniumDeadline==0)
            {
                titaniumDeadline=now+(item==1106 && pinned>0 ? 180000 : 72000);
                Debug.Log("DSP Layout Planner site search: yellow tide tick="+now+" free="+feeds.Max(f=>f.PerMinute)+" bill="+need);
            }
            if (now>=titaniumDeadline) { surveyDue=titaniumDeadline=0; return false; }
            surveyDue=now+300;
            Status="티타늄 수입 벨트와 건설한 보관함 출고량 재확인 중";
            return true;
        }

        private bool repricedDeuterium;
        // Keep a private claim on an order's own discharge. A stock
        // survey reprices unallocated surplus (including coproduct room)
        // and must never publish this claim for another consumer.
        private sealed class Delivery
        {
            internal SavedWork Work;
            internal double Booked;
            internal long Generation;
        }
        private readonly Dictionary<SurfaceOutlet,Delivery> deliveries=new Dictionary<SurfaceOutlet,Delivery>();

        internal static double CommissionedRate(double live,double booked,double powered,bool discharged,bool intact)
        {
            if (!discharged || !intact || !(booked>0) || !(powered>0)) return live;
            return Math.Max(live,Math.Min(booked,powered));
        }

        private void RememberDelivery(SupplyChainPlan.Order order,SurfaceOutlet[] outputs,SavedWork work)
        {
            if (!(GravityOrder || ProcessLane(order) || RecurringMatrix && product==6003 && order.Recipe.Id==65) ||
                !Scoped || work==null || !work.ByCompanion || order.Recipe.Outputs.Length!=1) return;
            foreach (var tail in outputs.Where(o=>o.SelfFed && o.SurveyedProduction &&
                o.ItemId==order.Product && o.Producers!=null && o.Producers.Length>0))
            {
                long generation=FactoryStock.Generation(factory,tail.EntityId);
                if (generation>0) deliveries[tail]=new Delivery {Work=work,Generation=generation,
                    Booked=Math.Min(order.PerMinute,tail.PerMinute)};
            }
        }

        private SurfaceOutlet DeliveryFor(SurfaceOutlet tail)
        {
            Delivery job;
            if (!deliveries.TryGetValue(tail,out job) || tail.PerMinute+.0001>=job.Booked ||
                !Scoped || job.Work.Retiring || job.Work.Invalidated ||
                FactoryStock.Generation(factory,tail.EntityId)!=job.Generation ||
                !tail.HasCargo(factory) || !FactoryStock.Available(factory,tail) ||
                FactoryStock.PickupLoad(factory,tail.EntityId)>0 || job.Work.Owners.Any(id=>
                id<=0 || id>=factory.entityCursor || !FactoryStock.MeteredPart(factory,id)) ||
                !ConstructionRecovery.RequiredConnections(factory,job.Work)) return tail;
            if (product==6003)
            {
                var freight=FactoryStock.Freight(factory);
                if (!TitaniumCycle(job.Booked,freight.SourceRate(1004),freight.Assigned(1004),
                    freight.Supplier(1004)!=null && tail.ProducerRecipe==65)) return tail;
            }
            var sys=factory.factorySystem;
            int path=StudySurplus.PathId(factory,tail.EntityId);
            if (path<=0) return tail;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id==i && arm.pickTarget>0 && arm.pickTarget<factory.entityCursor &&
                    factory.entityPool[arm.pickTarget].beltId>0 &&
                    StudySurplus.PathId(factory,arm.pickTarget)==path) return tail;
            }
            double ceiling=0;
            foreach (var p in tail.Producers)
            {
                if (!tail.DischargesFrom(factory,p.Maker)) return tail;
                var m=sys.assemblerPool[factory.entityPool[p.Maker].assemblerId];
                var a=sys.inserterPool[factory.entityPool[p.Arm].inserterId];
                double power=FactorySurvey.NetworkFraction(factory.powerSystem,m.pcId,p.Maker);
                double armPower=FactorySurvey.NetworkFraction(factory.powerSystem,a.pcId,p.Arm);
                if (a.stt<=0 || power<=0 || armPower<=0) return tail;
                var data=m.recipeExecuteData;
                double cycles=3600.0*Math.Floor(m.speed*power)/data.timeSpend;
                ceiling+=Math.Min(cycles*data.productCounts[0],18000000.0*armPower/a.stt);
            }
            foreach (int id in job.Work.Owners)
            {
                var e=factory.entityPool[id];
                if (e.inserterId>0 && FactorySurvey.NetworkFraction(factory.powerSystem,e.powerConId,id)<=0)
                    return tail;
            }
            double rate=CommissionedRate(tail.PerMinute,job.Booked,ceiling,true,true);
            if (rate<=tail.PerMinute+.0001) return tail;
            Debug.Log("DSP Layout Planner site search: "+(product==6003 ? "yellow" : "gravity")+" delivery tick="+GameMain.gameTick+
                " recipe="+tail.ProducerRecipe+" tail="+tail.EntityId+" survey="+tail.PerMinute+
                " powered="+ceiling+" reserved="+rate);
            return new SurfaceOutlet(tail.EntityId,tail.ItemId,tail.BeltItem,tail.Position,rate,new int[0])
                {ProducerRecipe=tail.ProducerRecipe,Producers=tail.Producers};
        }

        private readonly HashSet<int> reviewedTankFeeds=new HashSet<int>();
        private bool RestoreRefinery(SupplyChainPlan.Order order,SurfaceOutlet[] known)
        {
            if (!GravityOrder || !Scoped || !AutomationActor.IsCompanion ||
                !AutoBuilder.CanStartSurfaceOrder(AutomationActor.Current)) return false;
            foreach (var source in order.Sources.SelectMany(o=>outlets[o]))
            {
                Delivery paid;
                if (!deliveries.TryGetValue(source,out paid) || source.PerMinute+.0001>=paid.Booked ||
                    (source.ProducerRecipe!=99 && source.ProducerRecipe!=104) ||
                    !reviewedTankFeeds.Add(source.EntityId) ||
                    FactoryStock.Generation(factory,source.EntityId)!=paid.Generation) continue;
                var survey=new FactorySurvey(factory);
                survey.Read(GameMain.history.miningSpeedScale);
                var supply=new SurfaceSupply(factory.planet,GameMain.history,known);
                foreach (var tail in survey.ConstrainedTanks(source.EntityId))
                {
                    if (plan.Skip(stage).Any(o=>o.InstalledInputs.ContainsValue(tail.EntityId))) continue;
                    refill=supply.ExtendSibling(AutomationActor.Current,tail,known);
                    if (refill==null) continue;
                    refill.Phase=Phase;
                    refill.CommissioningPower=true;
                    betweenStages=true;
                    Debug.Log("DSP Layout Planner site search: gravity tank tick="+GameMain.gameTick+
                        " source="+source.EntityId+" coproduct="+tail.ItemId+" tail="+tail.EntityId);
                    return true;
                }
            }
            return false;
        }

        private long surveyDue, surveyLimit;
        internal static bool AwaitTurbine(int recipe,int producer,bool owned,bool open,double rate,long now,long limit)
        {
            return recipe==99 && producer==98 && owned && open && rate<=0 && now<limit;
        }

        private bool WaitForTurbine(SupplyChainPlan.Order order,SurfaceSupply current)
        {
            if (order.Recipe.Id!=99) return false;
            var parent=order.Sources.FirstOrDefault(q=>q.Recipe.Id==98 && q.Product==1204);
            if (parent==null) return false;
            long now=GameMain.gameTick;
            if (surveyLimit==0) surveyLimit=now+7200;
            foreach (var tail in outlets[parent].Where(o=>o.ItemId==1204))
            {
                double free=current.InstalledFeeds(1204).Where(f=>f.Entity==tail.EntityId)
                    .Select(f=>f.PerMinute).DefaultIfEmpty().Max();
                if (!AwaitTurbine(order.Recipe.Id,parent.Recipe.Id,FactoryStock.MatrixPart(factory,tail.EntityId),
                    IsOpen(tail),free,now,surveyLimit)) continue;
                if (surveyDue==0) Debug.Log("DSP Layout Planner site search: turbine recheck tick="+now+
                    " belt="+tail.EntityId+" cargo="+tail.HasCargo(factory)+" due="+surveyLimit);
                surveyDue=now+120;
                Status="터빈 출고 확인 중 · "+tail.EntityId;
                return true;
            }
            return false;
        }
        private int rowAttempts;
        private bool waitingForOutlet;
        internal static double SuffixRate(double target,double bill,double available)
        {
            if (!(available>0) || !(bill>0) || !(target>0)) return 0;
            if (available+.0001>=bill) return target;
            return target*(available/bill);
        }

        private void ResizeGravity(int from,double feasible,int item)
        {
            double old=PlannedRate;
            if (!GravityOrder || !(feasible>=1) || feasible+.0001>=old ||
                DysonResearch.StressShift(GameMain.gameTick,GameMain.history.currentTech) && feasible<5) return;
            for (int i=from;i<plan.Length-1;i++)
                if (!metalRows.Contains(plan[i])) plan[i].PerMinute*=feasible/old;
            plan[plan.Length-1].PerMinute=rate=feasible;
            Debug.Log("DSP Layout Planner site search: gravity resize tick="+GameMain.gameTick+
                " from="+from+" feed="+item+" previous="+old+" rate="+rate);
        }

        private void FitGravityInputs(SupplyChainPlan.Order order,SurfaceSupply current)
        {
            if (preparedSite!=null || committedGrid!=null || HasCommittedConstruction) return;
            var recipe=order.Recipe;
            int output=recipe.OutputCounts[Array.IndexOf(recipe.Outputs,order.Product)];
            double limit=PlannedRate;
            int tight=0;
            for (int i=0;i<recipe.Inputs.Length;i++)
            {
                int id=recipe.Inputs[i],pinned;
                bool assigned=order.InstalledInputs.TryGetValue(id,out pinned);
                if (!assigned && !order.Sources.Any(q=>q.Product==id)) continue;
                double need=RecoveryFeed(order.PerMinute,recipe.InputCounts[i],output);
                var choice=current.InstalledFeeds(id).OrderByDescending(f=>f.PerMinute)
                    .ThenBy(f=>f.Entity).FirstOrDefault();
                if (choice.Entity==0) continue;
                if (assigned && !current.InstalledFeeds(id).Any(f=>f.Entity==pinned && f.PerMinute+.0001>=need))
                    order.InstalledInputs[id]=choice.Entity;
                double fit=SuffixRate(PlannedRate,need,choice.PerMinute);
                if (fit<limit) { limit=fit; tight=id; }
            }
            ResizeGravity(stage,limit,tight);
        }

        internal long GravityWork()
        {
            if (!GravityOrder || stage<0 || stage>=plan.Length) return 0;
            var row=plan[stage];
            var model=LDB.items.Select(row.Recipe.MachineId);
            if (model==null || model.prefabDesc==null) return 0;
            return model.prefabDesc.workEnergyPerTick*Math.Max(1,row.Machines);
        }

        // A changed socket invalidates one edge. Keep the paid sibling
        // discharges and their exact downstream reservations whenever
        // another live outlet can supply the same recipe input.
        internal static bool DedicatedProcessor(int recipe,int input)
        {
            return recipe==52 && input==1303;
        }

        private bool RelinkGravity(int item)
        {
            if ((!GravityOrder && !ProcessBlock) || stage>=plan.Length) return false;
            var order=plan[stage];
            // A free fraction of Purple's output was not reserved for this
            // line. Rebuild the branch on a route miss, never borrow that tap.
            if (DedicatedProcessor(order.Recipe.Id,item)) return false;
            int i=Array.IndexOf(order.Recipe.Inputs,item);
            if (i<0) return false;
            int j=Array.IndexOf(order.Recipe.Outputs,order.Product);
            double need=RecoveryFeed(order.PerMinute,order.Recipe.InputCounts[i],order.Recipe.OutputCounts[j]);
            var reserved=new HashSet<int>(plan.Skip(stage+1).SelectMany(q=>q.InstalledInputs.Values));
            reserved.UnionWith(excludedBoxes);
            var open=CurrentSources().Where(o=>o.ItemId==item && IsOpen(o) && o.SelfFed &&
                !excludedOutlets.Contains(o.EntityId) && !reserved.Contains(o.EntityId)).ToArray();
            var map=new SurfaceSupply(factory.planet,GameMain.history,open,excludedBoxes:reserved);
            map.IncludeShared(sharedDepots);
            map.ProcessRouting=ProcessBlock;
            var next=(map.ProcessRouting ? map.ProcessFeeds(item) : map.InstalledFeeds(item)).Where(f=>f.PerMinute+.0001>=need)
                .OrderByDescending(f=>f.PerMinute).ThenBy(f=>f.Entity).FirstOrDefault();
            if (next.Entity<=0) return false;
            order.Sources=order.Sources.Where(o=>o.Product!=item).ToArray();
            order.InstalledInputs[item]=next.Entity;
            BlockedStudyInput=null;
            Debug.Log("DSP Layout Planner site search: gravity relink tick="+GameMain.gameTick+
                " stage="+stage+" recipe="+order.Recipe.Id+" input="+item+" entity="+next.Entity);
            return true;
        }

        // Change one incoming edge. Keep paid rows and outlet keys by identity.
        internal static SupplyChainPlan.Order[] InsertBranch(SupplyChainPlan.Order[] rows,int at,
            int item,SupplyChainPlan.Order[] branch)
        {
            if (rows==null || at<0 || at>=rows.Length || branch==null || branch.Length==0 ||
                branch[branch.Length-1].Product!=item || !rows[at].Recipe.Inputs.Contains(item) ||
                branch.Any(b=>b.Product==rows[at].Product || rows.Contains(b))) return null;
            var consumer=rows[at];
            var expanded=rows.Take(at).Concat(branch).Concat(rows.Skip(at)).ToArray();
            consumer.Sources=consumer.Sources.Where(q=>q.Product!=item).Concat(new[]{branch[branch.Length-1]}).ToArray();
            consumer.InstalledInputs.Remove(item);
            return expanded;
        }

        private readonly HashSet<Tuple<int,int>> replacedEdges=new HashSet<Tuple<int,int>>();
        private bool RepairGravity(int item)
        {
            if ((!GravityOrder && !ProcessBlock) || stage>=plan.Length || builder!=null || HasCommittedConstruction) return false;
            if (RelinkGravity(item)) return true;
            var consumer=plan[stage];
            var recipe=consumer.Recipe;
            int i=Array.IndexOf(recipe.Inputs,item);
            if (i<0 || !replacedEdges.Add(Tuple.Create(recipe.Id,item))) return false;
            int yield=recipe.OutputCounts[Array.IndexOf(recipe.Outputs,consumer.Product)];
            double need=RecoveryFeed(consumer.PerMinute,recipe.InputCounts[i],yield);
            var reserved=new HashSet<int>(plan.Skip(stage).SelectMany(q=>q.InstalledInputs.Values));
            foreach (var dependency in plan.Skip(stage).SelectMany(q=>q.Sources).Distinct())
            {
                SurfaceOutlet[] paid;
                if (outlets.TryGetValue(dependency,out paid))
                    reserved.UnionWith(paid.Where(o=>o.ItemId==dependency.Product).Select(o=>o.EntityId));
            }
            reserved.UnionWith(excludedBoxes);
            var free=CurrentSources().Where(o=>o.SelfFed && !reserved.Contains(o.EntityId) &&
                !excludedOutlets.Contains(o.EntityId) && IsOpen(o)).GroupBy(o=>o.EntityId).Select(FactoryStock.Preferred);
            var map=new SurfaceSupply(factory.planet,GameMain.history,free.ToArray(),excludedBoxes:reserved);
            map.IncludeShared(sharedDepots);
            // A vein estimate cannot be connected in place of a rejected
            // copper discharge. Pay for its own rated mining output first.
            map.ProcessRouting=ProcessBlock;
            if ((item==1002 && recipe.Id==3 || map.ProcessRouting && item==1006) && attemptedMine!=consumer && map.HasOre(item))
            {
                var worker=AutomationActor.Current;
                var mine=map.PlanRatedMine(item,(int)Math.Ceiling(10*need),worker.position,need);
                if (mine!=null && mine.Tail!=null && mine.PerMinute+.0001>=need && Phase.CanBuild(mine.Parts))
                {
                    consumer.InstalledInputs.Remove(item);
                    consumer.Sources=consumer.Sources.Where(p=>p.Product!=item).ToArray();
                    StartMine(consumer,item,mine);
                    return true;
                }
            }
            if (!DedicatedProcessor(recipe.Id,item) && map.RawCapacity(item,0)+.0001>=need)
            {
                consumer.InstalledInputs.Remove(item);
                consumer.Sources=consumer.Sources.Where(p=>p.Product!=item).ToArray();
            }
            else
            {
                var proto=LDB.items.Select(item);
                if (proto==null || proto.maincraft==null || !GameMain.history.RecipeUnlocked(proto.maincraft.ID)) return false;
                bool ice=map.HasOre(1011) || map.InstalledFeeds(1011).Length!=0;
                var recipes=ReadRecipes(proto.maincraft,GameMain.history,true)
                    .Where(r=>GravityRecipe(r.Id,ice) && RenewableIngredients(r,map) && !r.Outputs.Contains(consumer.Product) &&
                        (!RemoteIndustry.MineSilicon(factory) || !r.Outputs.Contains(1003)));
                var solver=new SupplyChainPlan(recipes,map.RawCapacity,true,
                    installedFeeds:id=>map.ProcessRouting ? map.ProcessFeeds(id) : map.InstalledFeeds(id));
                int[] missing;
                var branch=solver.Build(item,proto.maincraft.ID,need,out missing,(long)Math.Ceiling(10*need));
                if (branch==null) return false;
                var expanded=InsertBranch(plan,stage,item,branch);
                if (expanded==null) return false;
                plan=expanded;
            }
            preparedSite=null;
            surveyDue=surveyLimit=0;
            BlockedStudyInput=null;
            Debug.Log("DSP Layout Planner site search: gravity branch tick="+GameMain.gameTick+
                " stage="+stage+" recipe="+recipe.Id+" input="+item+" next="+plan[stage].Recipe.Id+" total="+plan.Length);
            return true;
        }

        internal static bool PreferPrivateCoils(SupplyChainPlan.Order[] pooled,SupplyChainPlan.Order[] separate)
        {
            return pooled!=null && separate!=null && separate.Length>0 && separate.Length<=pooled.Length+6 &&
                pooled.Any(q=>q.Product==1202 && q.Shared) && !separate.Any(q=>q.Product==1202 && q.Shared) &&
                separate.Count(q=>q.Product==1121)<=pooled.Count(q=>q.Product==1121) &&
                separate.Last().Product==1802;
        }

        private bool ProcessBlock
        {
            get { return continuous && (plantFuel || LaunchWorkshop || RecurringMatrix) &&
                Scoped && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply; }
        }

        // Requote the dry spur after an expedition. No preview owns a vein.
        private SurfaceSupply.MinePlan QuoteCoal(SupplyChainPlan.Order row,SurfaceSupply map)
        {
            int input=Array.IndexOf(row.Recipe.Inputs,1006);
            int output=Array.IndexOf(row.Recipe.Outputs,row.Product);
            double q=RecoveryFeed(row.PerMinute,row.Recipe.InputCounts[input],row.Recipe.OutputCounts[output]);
            var mine=map.PlanRatedMine(1006,(int)Math.Ceiling(10*q),AutomationActor.Current.position,q);
            if (mine==null || mine.Tail==null || mine.PerMinute+.0001<q || !Phase.CanBuild(mine.Parts))
                throw new ProductionSiteUnavailable("석탄 채굴기 출구와 연결 경로 확보 대기");
            return mine;
        }

        private Vector3[] ProcessCenters(SupplyChainPlan.Order row,SurfaceOutlet[] live)
        {
            var focus=row.InstalledInputs.Where(p=>SurfaceSupply.CheckDischarge(p.Key) ||
                (p.Key==1001 || p.Key==1002) && attemptedMine==row)
                .Select(p=>p.Value).Concat(row.Sources.Where(s=>SurfaceSupply.CheckDischarge(s.Product))
                .SelectMany(s=>outlets[s].Where(o=>o.ItemId==s.Product).Select(o=>o.EntityId)));
            var positions=focus.Distinct().Where(id=>FactoryStock.Generation(factory,id)>0)
                .Select(id=>factory.entityPool[id].pos).ToArray();
            if (positions.Length==0) positions=live.Where(o=>row.Recipe.Inputs.Contains(o.ItemId) &&
                SurfaceSupply.CheckDischarge(o.ItemId)).Take(2).Select(o=>o.Position).ToArray();
            return positions.SelectMany(p=>FactorySiteMap.Ring(p,12,8).Concat(FactorySiteMap.Ring(p,24,8)))
                .Concat(PreferredCenters ?? new Vector3[0]).ToArray();
        }

        private void PlanRemaining()
        {
            if (depotSurvey != null) { depotSurvey.Dispose(); depotSurvey = null; }
            // A carrier block includes its own r70 draw. Direct-shot
            // warehouses must remain available to their gun banks.
            if (ProcessBlock && LaunchWorkshop && product==1503)
                excludedBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1501).Select(b=>b.Entity));
            SurfaceOutlet[] known = TitaniumOutputs().Concat(CurrentSources()).Where(o => IsOpen(o) && !excludedOutlets.Contains(o.EntityId))
                .GroupBy(source => source.EntityId).Select(FactoryStock.Preferred).ToArray();
            Player player = AutomationActor.Current;
            GameHistoryData history = GameMain.history;
            if (continuous) known = known.Where(s => s.SelfFed).ToArray();
            // Only ordinary finite orders quote tank inventory. A funded research lot
            // needs the running outlet it reserved, even when that tank holds one unit.
            storedSources = continuous || localStudyLot ? new SurfaceOutlet[0] :
                known.Where(source => source.Stored(factory) > 0).Select(source => source.AsFiniteSupply()).ToArray();
            known = known.Where(CanCreditPreviousOutput).ToArray();
            var resources = new SurfaceSupply(factory.planet, history, known, includeLocked: !unlockedOnly, excludedBoxes: excludedBoxes);
            if (RecurringMatrix && product==6004 && !history.TechUnlocked(1142))
                SurfaceSupply.SharedDepot.IncludePlastic(factory,sharedDepots);
            if (GravityOrder || plantFuel || continuous && LaunchWorkshop || sharedDepots.Count>0)
                resources.IncludeShared(sharedDepots);
            bool block=ProcessBlock;
            resources.ProcessRouting=block;
            FitRefined(resources);
            var choices=ReadRecipes(target, history, unlockedOnly);
            if (RecurringMatrix && product==6005)
            {
                bool ice=resources.HasOre(1011) || resources.InstalledFeeds(1011).Length>0;
                choices=choices.Where(r=>GravityRecipe(r.Id,ice));
            }
            // Without a reserved ice feed AND a paid hydrogen drain, r32 is not
            // a renewable input. r31 still owes real acid, coal and oil.
            if (continuous && (LaunchWorkshop || plantFuel))
                choices=choices.Where(r=>GravityRecipe(r.Id,false));
            if (continuous && (LaunchWorkshop || plantFuel || block))
                choices=choices.Where(r=>RenewableIngredients(r,resources));
            if (GasConversion) choices=choices.Where(r=>r.Id==40);
            if (RemoteIndustry.MineSilicon(factory))
                choices=choices.Where(r=>r.Id==target.ID || !r.Outputs.Contains(1003));
            SupplyChainPlan.Recipe[] recipes = choices.ToArray();
            var capacity = new Dictionary<Tuple<int, long>, double>();
            var transport = new Dictionary<Tuple<int, long>, double>();
            var installed = new Dictionary<int, SupplyChainPlan.Feed[]>();
            bool starter=GravityOrder && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                RemoteIndustry.Current.GreenReceipt<=0 && history.TechUnlocked(1705);
            var fullHydrogen=starter ? known.Where(o=>o.ItemId==1120 && o.Stored(factory)>=5000)
                .Select(o=>o.EntityId).ToArray() : new int[0];
            bool localDeuterium=starter && !resources.InstalledFeeds(1121).Any(d=>d.PerMinute>=5*rate) &&
                history.RecipeUnlocked(40) && PreferConversion(rate,resources.InstalledFeeds(1120),
                    resources.InstalledFeeds(1121));
            var solver = new SupplyChainPlan(recipes, (item, amount) =>
            {
                if (localStudyLot)
                {
                    // A shipment may include an intake for the planet's own water.
                    // Keep existing inventory first. PlanInlets still has to find a
                    // valid shoreline, pay for a pump and connect the supply belt.
                    if(!AllowStudyReceiver || carryStudyInputs || !AutomationActor.IsCompanion ||
                       !resources.HasWater(item) || amount<=0 || StockForOrder(item)>=amount) return 0;
                    return resources.RawCapacity(item,amount);
                }
                var key = Tuple.Create(item, amount);
                double available;
                if (!capacity.TryGetValue(key, out available))
                {
                    double stored = amount <= 0 ? 0 : storedSources.Where(source => source.ItemId == item && source.Stored(factory) >= amount)
                        .Select(source => source.PerMinute).DefaultIfEmpty(0).Max();
                    double existing = continuous ? 0 : resources.OutletCapacity(item);
                    capacity.Add(key, available = Math.Max(existing, Math.Max(stored, resources.RawCapacity(item, amount))));
                }
                return available;
            }, true, (item, units) => continuous ? 0 : resources.PackedCapacity(item, units), StockForOrder, (item, amount) =>
            {
                if (localStudyLot) return double.PositiveInfinity;
                var key = Tuple.Create(item, amount);
                double minutes;
                if (!transport.TryGetValue(key, out minutes))
                    transport.Add(key, minutes = RemoteProcurement.EstimateMinutes(factory, item, amount));
                return minutes;
            }, continuous || localStudyLot && (!carryStudyInputs || relayRecipe>0) ? (Func<int, SupplyChainPlan.Feed[]>)(item => {
                SupplyChainPlan.Feed[] feeds;
                if (localDeuterium && item==1121) return new SupplyChainPlan.Feed[0];
                if (GasConversion && item==1120)
                    return resources.InstalledFeeds(item).Where(p=>known.Any(o=>o.ItemId==1120 &&
                        o.EntityId==p.Entity && !o.Finite && o.SelfFed)).ToArray();
                if (!installed.TryGetValue(item, out feeds)) installed.Add(item, feeds = block ? resources.ProcessFeeds(item) : resources.InstalledFeeds(item));
                // An isolated power bank cannot count the same short
                // refinery tap as the return for its second burner.
                // Two full burns need 30 D2/min or 60 H2/min via r40.
                if (plantFuel && block && item==1120)
                    return feeds.Where(q=>q.PerMinute>=60).ToArray();
                // A stocked science coil depot can be running off
                // carried copper. Quote the new power circuit down to
                // ore, but allow a paid line to re-use its own inlets.
                if (plantFuel && block && plan==null && (item==1104 || item==1202))
                    return new SupplyChainPlan.Feed[0];
                // A distant unclaimed ingot tail may have no route to
                // the r97 cluster. Keep shared boxes and price a private
                // smelter before committing the rest of the fuel row.
                if (plantFuel && block && plan==null && item==1101)
                    return feeds.Where(q=>q.Entity>0 && q.Entity<factory.entityCursor &&
                        factory.entityPool[q.Entity].storageId>0).ToArray();
                if (starter && item==1120 && fullHydrogen.Length>0)
                {
                    var buffered=feeds.Where(q=>fullHydrogen.Contains(q.Entity) || q.PerMinute>=120).ToArray();
                    if (PreferConversion(rate,buffered,new SupplyChainPlan.Feed[0])) return buffered;
                }
                // Give the microcomponent row a full pair of silicon smelters.
                if (starter && item==1105)
                    return feeds.Where(f=>f.PerMinute>=60).ToArray();
                return feeds;
            }) : null);
            solver.GravityStarter=starter;
            if(relayRecipe>0)
            {
                var redirect=groupDepots ? LDB.recipes.Select(relayRecipe).Items : new[]{relayInput};
                foreach(int part in redirect)
                {
                    int input=part;
                    if(input!=relayInput && MallStock.CollectableCount(factory,input)<=0) continue;
                    solver.RouteThroughDepot(relayRecipe,input,()=>MallStock.CollectableCount(factory,input));
                }
            }
            int[] missing;
            // A receiver purchase can suspend this very replan. Publish
            // only a complete quote and keep the current order intact for
            // ResumeAfterExpedition until the new socket has been surveyed.
            if (RecurringMatrix && product==6003 && rate>=15 && Scoped &&
                !history.TechUnlocked(1142) && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                solver.PlasticDistrict=SupplyChainPlan.ChemistryRate(rate,12);
            var proposed = localStudyLot ? solver.BuildFundedLot(product, target.ID, rate, quantity, out missing,AutomationActor.IsCompanion) :
                GravityOrder && rate>=5 && DysonResearch.StressShift(GameMain.gameTick,history.currentTech) ?
                solver.BuildGravity(target.ID,rate,out missing,quantity) :
                GravityOrder ? solver.BuildPooled(product,target.ID,rate,out missing,quantity) :
                plantFuel || continuous && LaunchWorkshop && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply ?
                solver.BuildPooled(product,target.ID,rate,out missing,quantity) ??
                    solver.Build(product,target.ID,rate,out missing,quantity) :
                solver.Build(product, target.ID, rate, out missing, quantity);
            if (solver.PlasticDistrict>0)
            {
                if (proposed==null)
                {
                    solver.PlasticDistrict=0;
                    proposed=solver.Build(product,target.ID,rate,out missing,quantity);
                }
                else foreach (var plastic in proposed.Where(q=>q.Recipe.Id==23 && q.Product==1115))
                {
                    plastic.Shared=true;
                    Debug.Log("DSP Layout Planner site search: plastic district tick="+GameMain.gameTick+
                        " yellow="+rate+" plastic="+plastic.PerMinute+" machines="+plastic.Machines);
                }
            }
            // Two users of a coil depot need a box and multiple free
            // export arms. A pair of private rows can end on a belt each.
            // Use the solver's own independent outlet reservations and
            // retain the pooled option when they would need another r40.
            if (plantFuel && block && proposed!=null && proposed.Any(q=>q.Product==1202 && q.Shared))
            {
                int[] rejected;
                var separate=solver.Build(product,target.ID,rate,out rejected,quantity);
                // Sharing one paid r6 with two export ports also keeps
                // the second branch off a potentially dry second mine.
                if (PreferPrivateCoils(proposed,separate) &&
                    separate.Count(q=>q.Product==1104)<=proposed.Count(q=>q.Product==1104))
                {
                    proposed=separate;
                    Debug.Log("DSP Layout Planner site search: private coils tick="+GameMain.gameTick+
                        " stages="+proposed.Length+" rods="+rate);
                }
            }
            // A dedicated r16 for hydrogen stalls once the other product
            // backs up. Only already routed surplus or a paid gas port can
            // underwrite an independent recurring power order. Preserve
            // r16 as an ordinary oil supplier for the alloy branch.
            if (plantFuel && continuous && proposed!=null &&
                proposed.Any(row=>row.Product==1120 && row.Recipe.Id==16))
                throw new ProductionSiteUnavailable("발전용 중수소에 지속 가능한 수소 입구가 필요합니다.")
                    { UnroutedInputs=new[]{1120} };
            if (proposed == null || proposed.Length == 0)
            {
                if (continuous)
                    foreach (int id in missing)
                        if (resources.OutletCapacity(id) <= 0 && StationSupply.CanStartRecurring(factory, id))
                        {
                            waitingForOutlet=true;
                            throw new MissingFactoryFeed(id, solver.MissingQuantities[id]);
                        }
                if (RecurringMatrix && product==6005)
                    Debug.Log("DSP Layout Planner site search: gravity supply tick="+GameMain.gameTick+
                        " rate="+rate+" missing="+string.Join("/",missing.Select(id=>id.ToString()).ToArray())+
                        " feeds="+string.Join(";",new[]{1003,1004,1120,1121,1106,1105,1116,1123,1114,1007}.Select(id=>
                        id+"="+string.Join("/",resources.InstalledFeeds(id).Select(a=>a.Entity+"@"+a.PerMinute.ToString("0.#")).ToArray())).ToArray()));
                string reason = missing.Length == 0 ? "목표량을 한 줄에서 운반할 수 있는 설비 조합을 찾지 못했습니다." :
                    "현재 행성에서 계산한 공급 용량이 부족합니다. " + string.Join(", ", missing.Select(LayoutPlanner.ItemName).ToArray());
                throw new ProductionSiteUnavailable(reason) {
                    UnroutedInputs=plantFuel || continuous && LaunchWorkshop ||
                    RecurringMatrix && RemoteIndustry.Current.GreenReceipt>0 ? missing : null };
            }
            if (!continuous && product==6004 && stockFinalProduct && AutomationActor.IsCompanion &&
                history.TechUnlocked(1312) && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                MatrixBuffers.HoldFiniteRow(product,continuous,proposed.Any(q=>q.Recipe.Id==24),
                    MatrixBuffers.DryAcidRow(player),MatrixBuffers.PurpleFloor(factory)))
                throw new ProductionSiteUnavailable("기존 정보 매트릭스 연구소와 황산 생산 라인에 먼저 원료 보급");
            surveyDue=surveyLimit=0;
            if (block)
            {
                foreach (var row in proposed.Where(r=>r.Recipe.Inputs.Contains(1006) && !r.InstalledInputs.ContainsKey(1006)))
                    QuoteCoal(row,resources);
                proposed=proposed.OrderByDescending(r=>r.Recipe.Id==17 && r.Sources.Length==0).ToArray();
            }
            plan=RecurringMatrix ? ScienceOrder(proposed) : OilFirst(proposed);
            if (GravityOrder && DysonResearch.StressShift(GameMain.gameTick,history.currentTech) &&
                RemoteIndustry.Current.GreenReceipt>0)
                ReserveMetals(recipes,resources);
            // Keep a single-consumer r51 private. Install it immediately
            // before its r52 consumer so unrelated layouts do not spend its
            // exit. A genuine shared producer still needs a metered depot.
            if (GravityOrder)
            {
                bool opening=RemoteIndustry.Current.GreenReceipt<=0 && Scoped && AutomationActor.IsCompanion &&
                    RemoteIndustry.Current.Scaling && history.TechUnlocked(1705);
                if (opening && history.TechUnlocked(1521))
                {
                    UseTitaniumDepot();
                    ReserveMetals(recipes,resources);
                }
                foreach (var row in plan.Where(o=>o.Recipe.Id==51 && o.Product==1303).ToArray())
                {
                    // Do not park a claimed installed circuit outlet behind
                    // the collider build. Only reorder new feed branches.
                    if (opening && PinProcessor(plan,row))
                    {
                        Debug.Log("DSP Layout Planner site search: private processor tick="+GameMain.gameTick+
                            " circuit="+row.InstalledInputs[1301]+" rate="+row.PerMinute);
                        continue;
                    }
                    if (!opening || !BesideChip(plan,row)) row.Shared=true;
                }
            }
            if (GravityOrder || plantFuel || continuous && LaunchWorkshop)
                Debug.Log("DSP Layout Planner site search: "+(plantFuel ? "fusion " : "")+"pooled tick="+GameMain.gameTick+" rate="+rate+
                    " stages="+plan.Length+" rows="+string.Join(";",plan.Select(o=>o.Recipe.Id+"@"+
                    o.PerMinute.ToString("0.##")+(o.Shared ? "*" : "")+"["+string.Join(",",o.InstalledInputs
                    .Select(p=>p.Key+"#"+p.Value).ToArray())+"]").ToArray()));
            waitingForOutlet=false;
            plannedBoxItems = new HashSet<int>(plan.SelectMany(o => o.Recipe.Inputs).Where(id => resources.BoxCapacity(id) > 0));
            packedBacklog = new Dictionary<int, long>(solver.PackedQuantities);
            ReconcileStudyTransfers(known);
            renewedUnits = 0;
            outlets.Clear();
            if (product!=6003) deliveries.Clear();
            stage = 0;
            Status = LayoutPlanner.ItemName(product) + " · 연결할 생산 단계 " + plan.Length;
        }

        private bool stalledStage;
        private void RetryStage(bool stop)
        {
            stalledStage=stop;
            surveyDue=checkStudyTransfers=0;
        }

        public void Tick()
        {
            if(stalledStage && !Complete)
            {
                stalledStage=false;
                throw new ProductionSiteUnavailable("생산에 필요한 재료를 다시 확인할게") { WaitExpired=true };
            }
            if(JobWatch.Sample!=null)
            {
                var sample=JobWatch.Sample;
                int id=stage>=0 && plan!=null && stage<plan.Length && plan[stage]!=null ? plan[stage].Product : product;
                sample.Note(this,"ProductionChain",waitingForOutlet ? "outlet" : transferDeadline>0 ? "delivery" :
                    builder!=null ? "build" : depotSurvey!=null ? "survey" : "production",id,stage,RetryStage);
                var store=destination==null ? null : destination.Find(factory);
                if(store!=null && store.grids!=null) sample.Add(store.GetItemCount(product));
            }
            if (Scoped)
            {
                if (builder!=null) builder.Phase=Phase;
                if (depot!=null) depot.Phase=Phase;
                if (refill!=null) refill.Phase=Phase;
            }
            using (EnterSupplier()) AdvanceChain();
        }

        private void AdvanceChain()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (AutomationActor.Planet == null || AutomationActor.Planet.factory != factory)
                throw new InvalidOperationException("생산망을 건설하던 행성이 바뀌었습니다.");

            if((outletJob!=null || reconnecting) && AdvanceOutlet()) return;
            if (waitingForOutlet)
            {
                PlanRemaining();
                return;
            }
            if (transferDeadline > 0)
            {
                AdvanceStudyTransfers(GameMain.gameTick);
                return;
            }
            if (depotSurvey != null)
            {
                AdvanceDepotSurvey();
                return;
            }
            if (destination != null && builder == null && depot == null && refill == null)
            {
                int held, capacity;
                if (!destination.StockpileRoom(factory, LDB.items.Select(product).StackSize, out held, out capacity))
                    throw new ProductionSiteUnavailable("증설할 비축 보관함의 출고 설정 또는 설치 상태가 바뀌었습니다.");
                if (held >= capacity && FactoryStock.BoxRate(factory, destination.Entity) > 0)
                {
                    Status = LayoutPlanner.ItemName(product) + " 보관함 비축 완료";
                    Complete = true;
                    return;
                }
            }
            SupplyChainPlan.Order order = plan[stage];
            string label=LayoutPlanner.ItemName(order.Product);
            if(stageTitle==null || titleIndex!=stage || titleCount!=plan.Length || stageItem!=label)
            {
                titleIndex=stage; titleCount=plan.Length; stageItem=label;
                stageTitle=string.Format("생산망 {0}/{1} · {2}",stage+1,titleCount,label);
            }
            string header=stageTitle;
            if (localStudyLot) header = LayoutPlanner.ItemName(product) + " 첫 " + LotSize + "개 보유 재고로 생산 · " + header;
            if(powerExpansion!=null)
            {
                if(powerExpansion.Job!=null)
                {
                    powerExpansion.Job.EarlyMatrixConstruction=StudyTech>0 && (product==6001 || product==6002);
                    powerExpansion.Job.OpeningYellow=product==6003;
                    if (Scoped && product==6002 && AutomationActor.IsCompanion && !GameMain.history.TechUnlocked(1605))
                        powerExpansion.Job.AsQuoted=true;
                    // Buy the staged grid wave as one construction bill. Its
                    // generators and poles must still be paid, built and checked
                    // on the network before the production site is installed.
                    if (Scoped && AutomationActor.IsCompanion && (product>=6003 && product<=6005 ||
                        GasConversion || OilExpansion || LaunchWorkshop || plantFuel) && GameMain.history.TechUnlocked(1605))
                        powerExpansion.Job.CommissioningPower=true;
                }
                bool ready;
                try { ready=powerExpansion.Tick(); }
                catch (ProductionSiteUnavailable)
                {
                    // Only the scheduler can choose a different site or another job.
                    // Detach the failed wave before it checks HasCommittedConstruction.
                    var job = powerExpansion.Job;
                    int retries=order==gridRetryOrder ? gridRetryCount : 0;
                    bool reprice=job==null && committedGrid!=null && committedGrid.Power!=null &&
                        RetryGridLoad(GravityOrder || GasConversion || plantFuel,job!=null,powerExpansion.Built,
                            committedGrid.Power.Length,retries);
                    if (Phase != null && job != null && job.ConstructionWork != null && !job.Complete)
                        FactoryGridCheckpoint.RetainPaid(factory.gameData, job.ConstructionWork);
                    FactoryGridCheckpoint.Forget(factory,committedGrid);
                    committedGrid=null;
                    powerExpansion.Dispose();
                    powerExpansion=null;
                    if (reprice)
                    {
                        // Discard only the failed site quote. Live turbines
                        // count through the next survey, never as virtual MW.
                        gridRetryOrder=order;
                        gridRetryCount=retries+1;
                        preparedSite=null;
                        surveyDue=GameMain.gameTick+120;
                        surveyLimit=0;
                        FactoryStock.Changed(factory);
                        Debug.Log("DSP Layout Planner site search: gravity grid retry tick="+GameMain.gameTick+
                            " stage="+stage+" recipe="+order.Recipe.Id+" attempt="+(retries+1));
                        Status=header+"\n증설한 전력망과 공장 최대 부하 재확인 중";
                        return;
                    }
                    throw;
                }
                Status=header+"\n"+powerExpansion.Status;
                if(ready) { preparedSite=powerExpansion.Site; powerExpansion.Dispose(); powerExpansion=null; }
                return;
            }
            if (depot != null)
            {
                // The recovery box and its arms are part of this matrix
                // installation. Use the same paid kit as its consumer.
                if (RecurringMatrix && GameMain.history.TechUnlocked(1312)) depot.MatrixProduction=true;
                depot.RodPower=plantFuel && stage==plan.Length-1 && inputDepotItem==0;
                depot.Tick();
                Status = header + "\n" + depot.Status;
                if (!depot.Complete) return;
                if (plantFuel && stage==plan.Length-1 && inputDepotItem==0)
                    FactoryStock.PowerPath(factory,depot.ConstructionWork);
                depot.Dispose();
                depot = null;
                FactoryStock.Changed(factory);
                if (inputDepotItem != 0)
                {
                    int relink=inputDepotItem;
                    inputDepotItem = 0;
                    if (RecurringMatrix) BlockedStudyInput=null;
                    if (GravityOrder)
                    {
                        if (RepairGravity(relink)) return;
                        throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(relink)+" 보관함의 상시 출고량 부족");
                    }
                    if (relink==1004 && product==6003 && RecurringMatrix && order.Recipe.Id==65 &&
                        order.InstalledInputs.ContainsKey(relink) && GameMain.history.TechUnlocked(1141))
                    {
                        surveyDue=GameMain.gameTick+1;
                        return;
                    }
                    PlanRemaining();
                    return;
                }
                FinishStockedStage(order);
                return;
            }
            // The first vessel can land between the original quote and
            // construction of r40. Reprice once, at a clean stage boundary.
            // A missing parcel leaves the original production order intact.
            if (!repricedDeuterium && order.Product==1121 && OptionalStock && product==6005 &&
                builder==null && refill==null && preparedSite==null && committedGrid==null &&
                !outlets.ContainsKey(order) && !HasCommittedConstruction && AllowStudyReceiver &&
                GameMain.history.techQueueLength==1 && MatrixBuffers.ReceiverStock(factory,1121)>=order.Quantity)
            {
                repricedDeuterium=true;
                PlanRemaining();
                return;
            }
            if (refill==null && builder==null && stage>0 && order!=checkedForRefill && !outlets.ContainsKey(order) &&
                AutomationActor.IsCompanion && studyTransfers.Count>0 && StudyTech==GameMain.history.currentTech)
            {
                checkedForRefill=order;
                refill=SupplyBuiltStage(GameMain.gameTick);
                betweenStages=refill!=null;
            }
            if (refill != null)
            {
                try { refill.Tick(); }
                catch (SupplyShortage error)
                {
                    if(!reconnecting) throw;
                    LeaveOutlet(error.Message.Replace('\n',' '));
                    return;
                }
                catch (ProductionSiteUnavailable error)
                {
                    if (reconnecting)
                    {
                        // The old miner is only the better source. The line looks for ore as before.
                        Debug.Log("DSP Layout Planner site search: own miner left ore="+recoveryOre+" reason="+
                            error.Message.Replace('\n',' ')+" tick="+GameMain.gameTick);
                        LeaveOutlet(error.Message.Replace('\n',' '));
                        return;
                    }
                    if (recoveryMine!=null) throw;
                    if (betweenStages)
                    {
                        if (preparedSite!=null && preparedSite.Requote && refill.HasCommittedConstruction)
                            throw;
                        refill.Dispose();
                        refill=null;
                        betweenStages=false;
                        Status=header+"\n공급 창고 변경 확인 · 다음 공정 착공 재개";
                        return;
                    }
                    ReplanStalledOutput(order, header + " 공급 창고 보충 실패. " + error.Message);
                    return;
                }
                Status = header + "\n" + refill.Status;
                if (refill.Complete)
                {
                    if (recoveryMine!=null)
                    {
                        if(reconnecting && sharedOutlet && SurfaceSupply.SharedCut(factory,outletMiner))
                        { LeaveOutlet("shared head removed"); return; }
                        var tail=recoveryMine.Tail;
                        int entity=refill.GetBuiltEntity(tail);
                        if(entity<=0 && reconnecting) { LeaveOutlet("missing belt"); return; }
                        if (entity<=0) throw new ProductionSiteUnavailable("채굴기 출력 벨트 설치 확인 실패");
                        if(reconnecting && sharedOutlet)
                        {
                            var lane=recoveryMine.Parts.Select(refill.GetBuiltEntity).ToArray();
                            if(!SurfaceSupply.SharedLane(factory,outletMiner,lane))
                            { LeaveOutlet("shared lane changed"); return; }
                            SurfaceSupply.ShareMine(factory,outletMiner,recoveryOre,lane);
                            OutletLog("player connected miner="+outletMiner+" ore="+recoveryOre+" tail="+entity);
                        }
                        if(reconnecting && recoveryMine.ExistingMiner==0)
                        {
                            OutletLog("turned miner="+outletMiner+" new="+refill.GetBuiltEntity(recoveryMine.Parts.First(p=>p.desc.veinMiner)));
                            WindRetirement.CollectPrivate(AutomationActor.Current,recoveryMine.PrivateGrid,OutletLog);
                        }
                        if ((ProcessBlock || GravityOrder) && recoveryOre==1006 ||
                            ProcessBlock && RecurringFuel && (recoveryOre==1002 || recoveryOre==1001))
                            order.InstalledInputs[recoveryOre]=entity;
                        FactoryStock.Add(factory,new[]{new SurfaceOutlet(entity,recoveryOre,tail.item.ID,
                            tail.lpos,recoveryMine.PerMinute,new int[0],surveyedProduction:true)});
                        FactoryStock.Changed(factory);
                        if(reconnecting && outletMiner>0 && recoveryMine.ExistingMiner==outletMiner && recoveryOre>0)
                            CompanionNews.Tell("reuse.mine",recoveryOre);
                        recoveryMine=null;
                        reconnecting=false;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: gravity mine tick="+GameMain.gameTick+
                            " ore="+recoveryOre+" outlet="+entity);
                    }
                    refill.Dispose();
                    refill = null;
                    betweenStages=false;
                    outputDeadline = FirstOutputDeadline(order);
                }
                return;
            }
            if (builder == null && !outlets.ContainsKey(order))
            {
                // A study delivery can still own the last walk when a new row is due.
                if (AutomationActor.IsCompanion && !AutoBuilder.CanStartSurfaceOrder(AutomationActor.Current)) return;
                if (surveyDue>0)
                {
                    if (GameMain.gameTick<surveyDue) return;
                    FactoryStock.Changed(factory);
                }
                // Keep r3 clear of the old copper mall and r2 clear of
                // short-lived iron patches. Size the reserve for a full
                // smelter, including the initial rush into the depot.
                if (RecurringFuel && ProcessBlock && (order.Recipe.Id==3 || order.Recipe.Id==2) && attemptedMine!=order &&
                    preparedSite==null && committedGrid==null && RemoteIndustry.Current.LocalRoutes.CanExtend)
                {
                    var map=new SurfaceSupply(factory.planet,GameMain.history,CurrentSources().ToArray()) { ProcessRouting=true };
                    int ore=order.Recipe.Id==3 ? 1002 : 1001;
                    int reserve=(int)Math.Ceiling(900*Math.Max(40,order.PerMinute));
                    var mine=map.PlanRatedMine(ore,reserve,AutomationActor.Current.position,order.PerMinute);
                    if (mine==null || mine.Tail==null)
                    {
                        // The long straight lead is optional. A short spur
                        // must still pass the complete smelter route survey.
                        map.ProcessRouting=false;
                        mine=map.PlanRatedMine(ore,reserve,AutomationActor.Current.position,order.PerMinute);
                    }
                    if (mine!=null && mine.Tail!=null && mine.PerMinute+.0001>=order.PerMinute &&
                        Phase.CanBuild(mine.Parts) && (mine.ExistingMiner<=0 || FactoryStock.Generation(factory,mine.ExistingMiner)>0))
                    {
                        order.InstalledInputs.Remove(ore);
                        Debug.Log("DSP Layout Planner site search: dedicated smelter tick="+GameMain.gameTick+
                            " ore="+ore+" source="+mine.ExistingMiner+" rate="+mine.PerMinute);
                        StartMine(order,ore,mine);
                        return;
                    }
                }
                if (GravityOrder && order.Recipe.Id==17 && attemptedMine!=order && preparedSite==null &&
                    committedGrid==null && RemoteIndustry.Current.GreenReceipt<=0)
                {
                    // A barely sufficient shared coal belt dries out when
                    // the existing Red furnaces resume. Buy a rated outlet.
                    var map=new SurfaceSupply(factory.planet,GameMain.history,CurrentSources().ToArray());
                    var mine=map.PlanRatedMine(1006,1800,AutomationActor.Current.position,180);
                    if (mine!=null && mine.Tail!=null && mine.PerMinute>=180 && Phase.CanBuild(mine.Parts))
                    {
                        StartMine(order,1006,mine);
                        return;
                    }
                }
                if (ProcessBlock && attemptedMine!=order && order.Recipe.Inputs.Contains(1006) &&
                    !order.InstalledInputs.ContainsKey(1006) && preparedSite==null && committedGrid==null)
                {
                    var map=new SurfaceSupply(factory.planet,GameMain.history,CurrentSources().ToArray()) { ProcessRouting=true };
                    var mine=QuoteCoal(order,map);
                    Debug.Log("DSP Layout Planner site search: coal spur tick="+GameMain.gameTick+
                        " product="+product+" rate="+mine.PerMinute);
                    StartMine(order,1006,mine);
                    return;
                }
                if (AutomationActor.IsCompanion && continuous && !ProcessBlock && !GravityOrder && !GasConversion && !plantFuel &&
                    !LaunchWorkshop && attemptedMine!=order && preparedSite==null && committedGrid==null && ReuseMiner(order)) return;
                if (metalRows.Contains(order) && attemptedMine!=order && preparedSite==null && committedGrid==null)
                {
                    int ore=order.Recipe.Inputs[0];
                    var map=new SurfaceSupply(factory.planet,GameMain.history,CurrentSources().ToArray());
                    double need=order.PerMinute;
                    if (!map.InstalledFeeds(ore).Any(a=>a.PerMinute+.0001>=need))
                    {
                        // A combined smelter survey cannot see an isolated
                        // miner without a belt. Buy its discharge first.
                        if(outletOrder==order) map.SkipOutlets=true;
                        var mine=map.PlanRatedMine(ore,(int)Math.Ceiling(10*need),
                            AutomationActor.Current.position,need);
                        if (mine!=null && mine.Tail!=null && mine.PerMinute+.0001>=need &&
                            Phase.CanBuild(mine.Parts) && (mine.ExistingMiner<=0 ||
                            FactoryStock.Generation(factory,mine.ExistingMiner)>0))
                        {
                            Debug.Log("DSP Layout Planner site search: metal source tick="+GameMain.gameTick+
                                " ore="+ore+" miner="+mine.ExistingMiner+" rate="+mine.PerMinute);
                            StartMine(order,ore,mine);
                            return;
                        }
                    }
                }
                var reserved = new HashSet<int>(plan.Skip(stage + 1).SelectMany(other => other.InstalledInputs.Values));
                int titanium;
                if (GravityOrder && order.InstalledInputs.TryGetValue(1106,out titanium) &&
                    sharedDepots.ContainsKey(titanium)) reserved.Remove(titanium);
                var unavailableBoxes = new HashSet<int>(excludedBoxes);
                unavailableBoxes.UnionWith(reserved);
                // Never substitute a closer, rejected socket after a clean
                // inlet was priced. A stale claim is repaired below by item.
                if (ProcessBlock)
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>SurfaceSupply.CheckDischarge(b.Item) &&
                        order.InstalledInputs.ContainsKey(b.Item) && order.InstalledInputs[b.Item]!=b.Entity).Select(b=>b.Entity));
                bool banked=GravityOrder && order.Recipe.Id==52 && order.Sources.Any(q=>q.Product==1303 && q.Shared);
                if (banked)
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1303 &&
                        !sharedDepots.ContainsKey(b.Entity)).Select(b=>b.Entity));
                if (GravityOrder && order.Recipe.Id==52 && !banked &&
                    order.Sources.Any(q=>q.Product==1303 && !q.Shared))
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1303).Select(b=>b.Entity));
                var previous = TitaniumOutputs().Concat(CurrentSources().Where(CanCreditPreviousOutput));
                // A closer idle tail may share a single-vein mine with an
                // existing factory. Keep the dedicated metal lane all the
                // way through both local and distant placement searches.
                // A small commissioning bid can otherwise take a closer
                // box sorter even when a dedicated station belt is open.
                // Bind the paid feed during placement, then allow normal
                // inlet repair to release it if no connection is possible.
                int feedId;
                if (GravityOrder && order.Recipe.Id==59 && order.InstalledInputs.TryGetValue(1003,out feedId) &&
                    FactoryStock.Freight(factory).ReceiverForBelt(feedId,1003)!=null &&
                    previous.Any(o=>o.ItemId==1003 && o.EntityId==feedId && o.SelfFed && IsOpen(o)))
                {
                    previous=previous.Where(o=>o.ItemId!=1003 || o.EntityId==feedId);
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1003).Select(b=>b.Entity));
                    Debug.Log("DSP Layout Planner site search: silicon station tick="+GameMain.gameTick+" source="+feedId);
                }
                if (GasConversion && order.Recipe.Id==40 && order.InstalledInputs.TryGetValue(1120,out feedId) &&
                    previous.Any(o=>o.ItemId==1120 && o.EntityId==feedId && o.SelfFed && IsOpen(o)))
                {
                    previous=previous.Where(o=>o.ItemId!=1120 || o.EntityId==feedId);
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1120).Select(b=>b.Entity));
                    Debug.Log("DSP Layout Planner site search: conversion inlet tick="+GameMain.gameTick+" source="+feedId);
                }
                if (GravityOrder && order.Recipe.Id==104 && !order.InstalledInputs.ContainsKey(1121) &&
                    order.Sources.Any(q=>q.Recipe.Id==40 && q.Product==1121 && !q.Shared &&
                        outlets[q].Any(o=>o.ItemId==1121 && IsOpen(o))))
                {
                    previous=previous.Where(o=>o.ItemId!=1121);
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1121).Select(b=>b.Entity));
                    Debug.Log("DSP Layout Planner site search: dedicated deuterium tick="+GameMain.gameTick);
                }
                // Price and place against the same coil source. A nearer
            // science box can still be full after its mine goes dry.
            // Keep only the paid belt or this block's shared r6 depot.
            if (RecurringFuel && ProcessBlock && (order.Recipe.Id==97 || order.Recipe.Id==98) &&
                order.Sources.Any(q=>q.Product==1202 && q.Recipe.Id==6))
            {
                previous=previous.Where(o=>o.ItemId!=1202);
                unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==1202 &&
                    !sharedDepots.ContainsKey(b.Entity)).Select(b=>b.Entity));
                Debug.Log("DSP Layout Planner site search: fuel coil inlet tick="+GameMain.gameTick+
                    " recipe="+order.Recipe.Id+" dedicated=True");
            }
            var privateRow=order.Sources.FirstOrDefault(q=>metalRows.Contains(q));
                if (privateRow!=null)
                {
                    int metal=privateRow.Product;
                    previous=previous.Where(o=>o.ItemId!=metal);
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==metal).Select(b=>b.Entity));
                }
                SurfaceOutlet[] sources = order.Sources.SelectMany(source => outlets[source]).Select(DeliveryFor).Concat(storedSources)
                    .Concat(previous).Where(o => (!banked || o.ItemId!=1303) && IsOpen(o) && !excludedOutlets.Contains(o.EntityId) &&
                        !reserved.Contains(o.EntityId))
                    .GroupBy(source => source.EntityId).Select(FactoryStock.Preferred).ToArray();
                if (ProcessBlock)
                    sources=sources.Where(o=>!SurfaceSupply.CheckDischarge(o.ItemId) ||
                        !order.InstalledInputs.ContainsKey(o.ItemId) || order.InstalledInputs[o.ItemId]==o.EntityId).ToArray();
                if (RecurringFuel && ProcessBlock && attemptedMine==order && (recoveryOre==1002 || recoveryOre==1001) &&
                    order.InstalledInputs.ContainsKey(recoveryOre))
                {
                    int ore=recoveryOre;
                    unavailableBoxes.UnionWith(MallStock.In(factory).Where(b=>b.Item==ore).Select(b=>b.Entity));
                    sources=sources.Where(o=>o.ItemId!=ore || o.EntityId==order.InstalledInputs[ore]).ToArray();
                }
                if (RestoreRefinery(order,sources)) return;
                // A previously constructed sibling may already have claimed the only export sorter.
                // Re-evaluate this dependency before committing more construction materials.
                var boxInputs = order.Recipe.Inputs.Where(id => !continuous && plannedBoxItems.Contains(id) &&
                    !order.PackedInputs.Contains(id) && !order.Sources.Any(child => child.Product == id)).ToArray();
                if (boxInputs.Length > 0 || order.InstalledInputs.Count > 0 || GravityOrder && order.Sources.Length>0 ||
                    RecurringMatrix && product==6003 && order.Recipe.Id==26)
                {
                    var current = new SurfaceSupply(factory.planet, GameMain.history, sources, excludedBoxes: unavailableBoxes);
                    if (sharedDepots.Count>0 && !GravityOrder) current.IncludeShared(sharedDepots);
                    if (GravityOrder)
                    {
                        current.IncludeShared(sharedDepots);
                        // First cargo can precede the steady survey. Check
                        // actual free flow before blaming a different inlet
                        // for the failed layout. Never sum alternative tails.
                        if (WaitForTurbine(order,current)) return;
                        surveyDue=0;
                        FitGravityInputs(order,current);
                    }
                    if (RefreshTitanium(order,current)) return;
                    if (ProcessBlock)
                    {
                        current.ProcessRouting=true;
                        int made=order.Recipe.OutputCounts[Array.IndexOf(order.Recipe.Outputs,order.Product)];
                        foreach (var pin in order.InstalledInputs.Where(p=>SurfaceSupply.CheckDischarge(p.Key)).ToArray())
                        {
                            double draw=RecoveryFeed(order.PerMinute,
                                order.Recipe.InputCounts[Array.IndexOf(order.Recipe.Inputs,pin.Key)],made);
                            if (current.ProcessFeeds(pin.Key).Any(v=>v.Entity==pin.Value && v.PerMinute+.0001>=draw)) continue;
                            excludedBoxes.Add(pin.Value);
                            excludedOutlets.Add(pin.Value);
                            if (RepairGravity(pin.Key)) return;
                            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(pin.Key)+" 출구 재확인 필요")
                                { UnroutedInputs=new[]{pin.Key},FailedRecipe=order.Recipe.Id };
                        }
                    }
                    var unavailable = boxInputs.Where(id => current.OutletCapacity(id) <= 0).ToArray();
                    int yield = order.Recipe.OutputCounts[Array.IndexOf(order.Recipe.Outputs, order.Product)];
                    if (unavailable.Length > 0 || order.InstalledInputs.Any(input =>
                        !current.InstalledFeeds(input.Key).Any(feed => feed.Entity == input.Value &&
                            feed.PerMinute + 0.0001 >= order.PerMinute * order.Recipe.InputCounts[Array.IndexOf(order.Recipe.Inputs, input.Key)] / yield)))
                    {
                        if (GravityOrder)
                        {
                            int lost=order.InstalledInputs.First(input=>!current.InstalledFeeds(input.Key).Any(feed=>
                                feed.Entity==input.Value && feed.PerMinute+.0001>=order.PerMinute*
                                order.Recipe.InputCounts[Array.IndexOf(order.Recipe.Inputs,input.Key)]/yield)).Key;
                            if (RepairGravity(lost)) return;
                            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(lost)+" 상시 투입량 부족");
                        }
                        PlanRemaining();
                        Status = header + "\n이미 배정된 보관함 출고량을 제외하고 공급망 재계산 중";
                        return;
                    }
                }
                bool final = stage == plan.Length - 1;
                bool wantDepot = final && (plantFuel || ProcessBlock && LaunchWorkshop) || order.Shared || final && (IndependentRed && product==6002 || OwnBox) && destination==null ||
                    (final ? stockFinalProduct && destination == null : continuous && !ProcessLane(order) && !DirectStage(product,order.Product,RecurringMatrix,final)) &&
                    MallStock.NeedsDepot(factory, order.Product);
                if (preparedSite == null)
                {
                    var savedGrid = FactoryGridCheckpoint.Find(factory, order.Recipe.Id, order.Product);
                    if (savedGrid != null)
                    {
                        committedGrid = savedGrid;
                        powerExpansion = new FactoryPowerExpansion(savedGrid, inventorySources, true) { Phase = Phase };
                        Status = header + "\n저장된 공장 부지의 미결제 전력 설비 확인 중";
                        return;
                    }
                }
                builder = new AutoBuilder(LDB.recipes.Select(order.Recipe.Id), order.Product, order.PerMinute,
                    order.Recipe.MachineId, sources, true, inventorySources, order.Quantity, fabricationPath, order.PackedInputs, packedBacklog, continuous, unavailableBoxes,
                    stage == plan.Length - 1 ? destination : null, stage == plan.Length - 1 ? reserveRate : 0,
                    continuous ? DownstreamSupplies(order, sources) : null, wantDepot);
                builder.Phase = Phase;
                builder.ReuseThrough=beforeOrder;
                builder.Magazine = final && wantDepot;
                builder.RodPower=plantFuel && stage==plan.Length-1;
                builder.ProcessFeed=continuous && (plantFuel || LaunchWorkshop);
                builder.ProcessOutlet=ProcessLane(order);
                builder.ProcessRouting=ProcessBlock;
                builder.EnduranceOre=RecurringFuel && ProcessBlock && GameMain.gameTick>=PhaseADecisions.Scheduled(9720000) &&
                    PlanetaryFreight.Enabled(GameMain.history);
                builder.PreferredCenters = builder.ProcessRouting ? ProcessCenters(order,sources) : PreferredCenters;
                builder.IndustrialGrid=Scoped && GameMain.history.TechUnlocked(1704) &&
                    RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                    (plantFuel && continuous || builder.ProcessRouting || product==6005 || product==1501 || product==1503 || order.Recipe.MachineId==2310);
                builder.AllowDistrictRow=rowAttempts<3;
                if ((RecurringMatrix || builder.ProcessOutlet || builder.ProcessRouting) && GameMain.history.TechUnlocked(1312))
                {
                    // Preserve an open discharge needed by a later sibling.
                    // Keep only installed feeds and already-confirmed outputs,
                    // never the live input that this order is about to use.
                    var claimed=new HashSet<int>(order.InstalledInputs.Values);
                    foreach (var source in order.Sources)
                        foreach (var o in outlets[source]) claimed.Add(o.EntityId);
                    var pending=new HashSet<int>(reserved);
                    foreach (var other in plan.Skip(stage+1).SelectMany(p=>p.Sources))
                    {
                        SurfaceOutlet[] finished;
                        if (outlets.TryGetValue(other,out finished))
                            foreach (var o in finished) if (o.ItemId==other.Product) pending.Add(o.EntityId);
                    }
                    var protectedTails=plan.Skip(stage+1).Where(q=>q.Recipe.Id==52)
                        .SelectMany(q=>q.Sources).Where(q=>q.Product==1303 && !q.Shared && outlets.ContainsKey(q))
                        .SelectMany(q=>outlets[q]).Where(o=>o.ItemId==1303);
                    builder.LaterFeeds=CurrentSources().Concat(protectedTails).GroupBy(o=>o.EntityId)
                        .Select(FactoryStock.Preferred).Where(o=>pending.Contains(o.EntityId) &&
                        !claimed.Contains(o.EntityId) && o.SelfFed && IsOpen(o) &&
                        (builder.ProcessRouting && SurfaceSupply.CheckDischarge(o.ItemId) ||
                         o.ProducerRecipe>0 && FactoryStock.MeteredPart(factory,o.EntityId) ||
                        (GravityOrder || builder.ProcessOutlet) && (o.ItemId==1120 || o.ItemId==1121 || o.ItemId==1003 || o.ItemId==1004) &&
                        FactoryStock.Freight(factory).ReceiverForBelt(o.EntityId,o.ItemId)!=null)).ToArray();
                }
                builder.OptionalStock = OptionalStock;
                builder.LocalStudyLot = localStudyLot;
                builder.LocalStudyDemand = AllowStudyReceiver ? StudyDemand : 0;
                builder.DedicatedCargo = carryStudyInputs;
                builder.StudyReceiverInputs=AllowStudyReceiver || Scoped && !continuous && stockFinalProduct &&
                        product>=6003 && product<=6005 && GameMain.history.TechUnlocked(1605) &&
                        order.PackedInputs.Any(id=>id==1003 || id==1004);
                builder.EquipmentReceipt = equipmentBatch && final && wantDepot && stage == 0;
                if (StudyTech > 0 && !localStudyLot && fabricationPath == null)
                    builder.FollowingStudyOrders = plan.Length - stage - 1;
                builder.EarlyMatrixConstruction = StudyTech > 0 && (product == 6001 || product == 6002);
                builder.OpeningYellow = product==6003;
                if (Scoped && product==6002 && AutomationActor.IsCompanion && !GameMain.history.TechUnlocked(1605))
                    builder.AsQuoted=true;
                if (RecurringMatrix) ResizeCampaignLine=true;
                if (!continuous && product>=6003 && product<=6006 && AutomationActor.IsCompanion)
                    builder.StageSources=order.Sources.SelectMany(child=>outlets[child])
                        .Where(o=>FactoryStock.MatrixPart(factory,o.EntityId)).GroupBy(o=>o.EntityId)
                        .ToDictionary(g=>g.Key,g=>FactoryStock.Generation(factory,g.Key));
                builder.MatrixProduction = product>=6001 && product<=6006 && AutomationActor.IsCompanion;
                builder.GravityRouting=GravityOrder || GasConversion || plantFuel || continuous && LaunchWorkshop || builder.ProcessRouting;
                if (GasConversion || OilExpansion)
                    builder.MatrixProduction=builder.ExpeditionEquipment=builder.CommissioningPower=true;
                if (plantFuel)
                {
                    builder.ExpeditionEquipment=builder.CommissioningPower=true;
                    builder.FuelConstruction=true;
                }
                if (LaunchWorkshop)
                    builder.LaunchMaterials=builder.ExpeditionEquipment=builder.CommissioningPower=true;
                if (sharedDepots.Count>0 || GravityOrder || plantFuel || continuous && LaunchWorkshop) builder.SharedDepots=sharedDepots;
                if (privateRow!=null) builder.MetalInlet=privateRow.Product;
                if (GravityOrder && order.Recipe.Id==52)
                    builder.ProcessorTails=new HashSet<int>(order.Sources.Where(q=>q.Product==1303 && !q.Shared)
                        .SelectMany(q=>outlets[q]).Where(o=>o.ItemId==1303).Select(o=>o.EntityId));
                // The first collider also needs a finite titanium-alloy kit.
                // Permit the same prepaid smelter/reload as a station kit.
                if (product==6005 && (OptionalStock && !continuous || RecurringMatrix) && Scoped && order.Recipe.MachineId==2310 &&
                    GameMain.history.TechUnlocked(1606) && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                    builder.ExpeditionEquipment=true;
                builder.LocalStockSearch = LocalStockSearch;
                // A prepaid next colour has no native study ID yet. Its paid
                // feeder routes still belong to this order until the last load.
                if (StudyTech > 0 && IsFundedStudyLot || AdvanceYellow) builder.StudyTransfers = studyTransfers;
                if (builder.StudyTransfers != null && localStudyLot) builder.StudyInlets = studyInlets;
                if (builder.StudyTransfers != null && !localStudyLot) builder.ShipmentStudy = StudyTech;
                builder.PreparedPowerSite=preparedSite!=null && preparedSite.Product==order.Product ? preparedSite : null;
                builder.AllowPowerExpansion=builder.PreparedPowerSite==null || builder.PreparedPowerSite.Requote;
                if (builder.PreparedPowerSite != null && order != reinforcedOrder)
                    builder.PowerConsumersAtQuote = factory.powerSystem.consumerCursor;
                preparedSite=null;
            }
            if (builder != null)
            {
                try { builder.Tick(); }
                catch (DistrictRowRequired district)
                {
                    if (!Scoped || builder.HasCommittedConstruction ||
                        !builder.IndustrialGrid && !district.Row.Parts.Any(a=>a.filterId==1114 && a.output!=null && a.output.item.ID==2204) ||
                        !SurfacePower.JoinsOnly(factory,district.Row.Parts,district.Site.Grid)) throw;
                    builder.Dispose();
                    builder=null;
                    preparedSite=district.Site;
                    refill=district.Row.Start();
                    if (refill==null) throw;
                    refill.Phase=Phase;
                    refill.CommissioningPower=true;
                    betweenStages=true;
                    rowAttempts++;
                    Status=header+"\n"+district.Message;
                    return;
                }
                catch (StagedPowerRequired shortage)
                {
                    if (committedGrid != null)
                    {
                        reinforcedOrder = order;
                        FactoryGridCheckpoint.Forget(factory, committedGrid);
                    }
                    builder.Dispose(); builder=null;
                    committedGrid=shortage;
                    FactoryGridCheckpoint.Remember(factory,order.Recipe.Id,shortage);
                    powerExpansion = new FactoryPowerExpansion(shortage,inventorySources) { Phase = Phase };
                    Status=header+"\n"+powerExpansion.Status;
                    return;
                }
                catch (LimitedBoxInlet limit)
                {
                    if (destination == null || stage != plan.Length - 1 || limit.Capacity <= 0 || limit.Capacity >= order.PerMinute) throw;
                    builder.Dispose(); builder = null;
                    order.PerMinute = limit.Capacity;
                    Status = header + "\n" + limit.Message + " 완성된 상류 설비를 유지하고 조립 라인 크기를 다시 계산 중";
                    return;
                }
                catch (BoxRouteUnavailable error)
                {
                if(FinishKitFirst(error)) throw;
                if((StudyTech>0 || RecurringMatrix) && error.UnroutedInputs!=null && error.UnroutedInputs.Length>0)
                    BlockedStudyInput=error;
                    int previous = excludedBoxes.Count;
                    excludedBoxes.UnionWith(error.Entities);
                    if(error.Conflict!=null) foreach(int id in error.Entities) rejectedBoxes[id]=error.Conflict;
                    if (excludedBoxes.Count == previous) throw;
                    if (GravityOrder) Debug.Log("DSP Layout Planner site search: gravity export tick="+GameMain.gameTick+
                        " stage="+stage+" recipe="+order.Recipe.Id+" rejected="+string.Join("/",error.Entities.Select(id=>id.ToString()).ToArray()));
                    builder.Dispose();
                    builder = null;
                    if (GravityOrder || ProcessBlock)
                    {
                        if (RepairGravity(error.Item)) return;
                        throw;
                    }
                    PlanRemaining();
                    Status = header + "\n보관함 출고 경로를 제외하고 상류 생산 라인 재계산 중";
                    return;
                }
                catch (OutletRouteUnavailable error)
                {
                if(FinishKitFirst(error)) throw;
                if((StudyTech>0 || RecurringMatrix) && error.UnroutedInputs!=null && error.UnroutedInputs.Length>0)
                    BlockedStudyInput=error;
                    var outlet = error.Outlets.First();
                    var stranded = error.Outlets.Where(o => o.ItemId == outlet.ItemId).ToArray();
                    if (ShrinkOil(order,error))
                    {
                        Status = header + "\n원유 공급량에 맞춰 생산 라인 크기를 다시 계산 중";
                        return;
                    }
                    if (ProcessBlock && !builder.HasCommittedConstruction && committedGrid==null &&
                        SurfaceSupply.CheckDischarge(outlet.ItemId))
                    {
                        excludedOutlets.UnionWith(stranded.Select(o=>o.EntityId));
                        builder.Dispose();
                        builder=null;
                        if (RepairGravity(outlet.ItemId)) return;
                        throw;
                    }
                    if (!reroutedItems.Add(outlet.ItemId))
                    {
                        // A second blocked tail cannot reuse this stage's recovery
                        // survey. Retire its sockets and repair just this unpaid edge.
                        if (!GravityOrder || builder.HasCommittedConstruction || committedGrid!=null) throw;
                        int rejected=excludedOutlets.Count;
                        excludedOutlets.UnionWith(stranded.Select(o=>o.EntityId));
                        if (excludedOutlets.Count==rejected) throw;
                        builder.Dispose();
                        builder=null;
                        if (RepairGravity(outlet.ItemId)) return;
                        throw;
                    }
                    builder.Dispose();
                    builder = null;
                    // An open belt can have ample capacity and no path to this assembler. A
                    // physical reserve at the source offers other export sockets to route from.
                    double minimum=0;
                    if (RecurringMatrix && GameMain.history.TechUnlocked(1312))
                    {
                        int need=Array.IndexOf(order.Recipe.Inputs,outlet.ItemId);
                        int made=Array.IndexOf(order.Recipe.Outputs,order.Product);
                        if (need<0 || made<0) throw;
                        minimum=RecoveryFeed(order.PerMinute,order.Recipe.InputCounts[need],order.Recipe.OutputCounts[made]);
                        if (!(minimum>0)) throw;
                        stranded=stranded.Where(o=>o.FreeRate(FactoryStock.PickupLoad(factory,o.EntityId))+.0001>=minimum).ToArray();
                        if (stranded.Length==0) throw;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: recurring depot product="+order.Product+
                            " input="+outlet.ItemId+" rate="+minimum+" tick="+GameMain.gameTick);
                    }
                    depotSurvey = new DepotSurvey(outlet.ItemId, stranded, true, minimum, null);
                    AdvanceDepotSurvey();
                    return;
                }
                catch (RejectedMineSite)
                {
                    builder.Dispose();
                    builder = null;
                    Status = header + "\n사용 가능한 광맥과 채굴기 부지 재조사 중";
                    return;
                }
                catch (ProductionSiteUnavailable error)
                {
                    if (ShrinkOil(order,error))
                    {
                        Status = header + "\n원유 공급량에 맞춰 생산 라인 크기를 다시 계산 중";
                        return;
                    }
                    if (!error.PowerShortage)
                {
                    if (ProcessBlock && !builder.HasCommittedConstruction && committedGrid==null &&
                        error.UnroutedInputs!=null && RemoteIndustry.Current!=null)
                        foreach (int blocked in error.UnroutedInputs)
                            RemoteIndustry.Current.LocalRoutes.RequestBridge(blocked);
                    if (RetainMetal(order)) return;
                    var paidMetal=order.Sources.FirstOrDefault(metalRows.Contains);
                    if (paidMetal!=null && error.FailedRecipe==order.Recipe.Id &&
                        error.UnroutedInputs!=null && error.UnroutedInputs.Length>0 && RetainMetal(paidMetal))
                        return;
                }
                if ((GravityOrder && stage>0 || ProcessBlock) && !builder.HasCommittedConstruction && !error.PowerShortage &&
                        error.FailedRecipe==order.Recipe.Id && error.UnroutedInputs!=null &&
                        error.UnroutedInputs.Length==1 && order.Recipe.Inputs.Length>1)
                    {
                        int missing=error.UnroutedInputs[0];
                        int failed;
                        // A placement failure rules out this socket for this
                        // graph, even if its rate is still the largest.
                        if (order.InstalledInputs.TryGetValue(missing,out failed))
                        {
                            excludedOutlets.Add(failed);
                            excludedBoxes.Add(failed);
                        }
                        foreach (var input in order.Sources.Where(o=>o.Product==missing))
                            excludedOutlets.UnionWith(outlets[input].Where(o=>o.ItemId==missing)
                                .Select(o=>o.EntityId));
                        builder.Dispose();
                        builder=null;
                        if (RepairGravity(missing)) return;
                        throw;
                    }
                    // An ore field is a capacity estimate, not an accessible port. If
                    // the combined mine + smelter survey fails, commission a separate
                    // rated mine at most once for this stage, then route from its tail.
                    if ((!ProcessBlock && (product!=6005 || !RecurringMatrix)) || attemptedMine==order ||
                        builder.HasCommittedConstruction || committedGrid!=null || error.PowerShortage ||
                        error.FailedRecipe!=order.Recipe.Id || error.UnroutedInputs==null ||
                        order.Recipe.Inputs.Length!=1 || !error.UnroutedInputs.Contains(order.Recipe.Inputs[0])) throw;
                    var worker=AutomationActor.Current;
                    var known=CurrentSources().Where(o=>IsOpen(o) && !excludedOutlets.Contains(o.EntityId)).ToArray();
                    var surface=new SurfaceSupply(factory.planet,GameMain.history,known);
                    int ore=order.Recipe.Inputs[0];
                    if (!surface.HasOre(ore) || order.InstalledInputs.ContainsKey(ore)) throw;
                    int output=order.Recipe.OutputCounts[Array.IndexOf(order.Recipe.Outputs,order.Product)];
                    double needed=RecoveryFeed(order.PerMinute,order.Recipe.InputCounts[0],output);
                    if (!(needed>0)) throw;
                    var mine=surface.PlanRatedMine(ore,(int)Math.Ceiling(10*needed),worker.position,needed);
                    if (mine==null || mine.Tail==null || mine.PerMinute+.0001<needed || !Phase.CanBuild(mine.Parts)) throw;
                    builder.Dispose();
                    builder=null;
                    StartMine(order,ore,mine);
                    Status=header+"\n채굴기와 출력 벨트 설치";
                    return;
                }
                if (stage == plan.Length - 1 && builder.ConstructionWork != null)
                {
                    TerminalWork = builder.ConstructionWork;
                    if (plantFuel) FactoryStock.PowerPath(factory,TerminalWork);
                }
                Status = stageCaption.Join(header,"\n",builder.Status);
                if (!builder.Complete)
                    return;
                rowAttempts=0;
                if(beforeOrder>0 && CompanionNews.Listening) builder.ReportReuse(order,plan);
                if (continuous && (plantFuel || LaunchWorkshop))
                FactoryStock.RecordProcess(factory,builder.ConstructionWork);
            if (sharedDepots.Count>0)
                    foreach (var bank in sharedDepots.Values) bank.Commit(factory,order);
                if (Scoped) Phase.Release(product, order.Product);
                if (RecurringMatrix) BlockedStudyInput=null;
                if (AutomationActor.IsCompanion)
                    FactoryStock.InstallationNeeds(factory).CompletedLine(builder.CompletedBasicBelts);
            if(!continuous && product>=6001 && product<=6006 && AutomationActor.IsCompanion)
                    builder.RememberMatrixInputs(product,LotSize,StudyTech,StudyDemand);
                if (committedGrid != null && committedGrid.Site.Product == order.Product)
                {
                    FactoryGridCheckpoint.Forget(factory,committedGrid);
                    committedGrid=null;
                }
                if (builder.HasProductDepot)
                {
                    if (order.Shared)
                    {
                        int chest=builder.ProductDepot;
                        sharedDepots[chest]=new SurfaceSupply.SharedDepot(factory,chest,order.Product,order.PerMinute);
                        sharedDepots[chest].Watch(factory,builder.ConstructionWork);
                    }
                    outlets[order] = builder.GetOutlets().Where(o => o.ItemId != order.Product).ToArray();
                    FactoryStock.Add(factory, outlets[order]);
                    builder.Dispose();
                    builder = null;
                    FactoryStock.Changed(factory);
                    FinishStockedStage(order);
                    return;
                }
                if (destination != null && stage == plan.Length - 1)
                {
                    Status = header + "\n" + builder.Status;
                    builder.Dispose();
                    builder = null;
                    Complete = true;
                    return;
                }
                SurfaceOutlet[] outputs = builder.GetOutlets();
                if (!outputs.Any(outlet => outlet.ItemId == order.Product && outlet.PerMinute + 0.0001 >= order.PerMinute))
                    throw new InvalidOperationException("완성된 생산 라인의 출력 용량이 생산망 계산과 다릅니다.");
                RememberDelivery(order,outputs,builder.ConstructionWork);
                outlets.Add(order, outputs);
            if (Scoped && AutomationActor.IsCompanion && Phase.Controller!=null &&
                builder.ConstructionWork!=null && builder.ConstructionWork.ByCompanion)
            {
                ForgetPause("next line");
                paidOutput=builder.ConstructionWork;
            }
                builder.Dispose();
                builder = null;
                dischargeExtended=false;
                outputDeadline = FirstOutputDeadline(order);
            }

            if (framePickup!=null)
            {
                // Do not chase a depleted machine after the real receipt.
                // Finish a walk already dispatched before releasing the worker.
                if (framePickup.FetchFrame(GameMain.gameTick,parkedAt+3600)) return;
                framePickup.Dispose();
                framePickup=null;
            }
            // Observe the native belt and wait for material from the whole connected chain.
            SurfaceOutlet[] result = outlets[order].Where(outlet => outlet.ItemId == order.Product && IsOpen(outlet)).ToArray();
            bool received=result.Any(outlet => outlet.HasCargo(factory));
            if (received || result.Length==0 || GameMain.gameTick>=outputDeadline) ReleaseOutput(order,received);
            if (!received)
            {
                Status = header + "\n출력 벨트에서 첫 생산품을 확인 중";
                long tick = GameMain.gameTick;
                refill = AutoBuilder.PendingRelay(AutomationActor.Current, factory.planet, result, tick);
                if (refill==null && result.Length>0 && tick<outputDeadline && parkedAt==0 && paidOutput!=null &&
                    paidOutput.Owners.All(e=>e>0 && FactoryStock.Generation(factory,e)>0))
                {
                    parkedAt=tick;
                    waitOwner=RemoteIndustry.Current;
                    if (waitOwner!=null)
                        pause=waitOwner.ParkLine(factory,paidOutput,product,order.Product,result[0].EntityId,0);
                    paidStamp=pause!=null ? pause.Stamp : paidOutput.Owners.Select(e=>FactoryStock.Generation(factory,e)).ToArray();
                    Debug.Log("DSP Layout Planner site search: async park tick="+tick+" recipe="+order.Recipe.Id+
                        " goal="+product+" outlet="+result[0].EntityId+" owners="+paidStamp.Length);
                    if (GravityOrder && waitOwner!=null && waitOwner.GreenReceipt<=0 && GameMain.history.TechUnlocked(1521) &&
                        plan.Take(stage+1).Any(r=>r.Recipe.Id==6) &&
                        plan.Skip(stage+1).Any(r=>r.Recipe.Id==104) &&
                        Phase.Controller.CampaignStudy(GameMain.history.currentTech))
                        framePickup=new AutoBuilder(1124,1,new SurfaceOutlet[0]) { Phase=Phase };
                }
                if (Scoped && tick<outputDeadline && result.Length>0 && tick%120==0)
                    foreach (var outlet in result)
                    {
                        long due=outlet.FirstDischargeTicks(factory);
                        Phase.WaitForDischarge(order.Product,order.Recipe.Id,outlet.EntityId,
                            due>0 ? tick+Math.Min(7200L,due) : -1);
                    }
                if (refill == null && (result.Length == 0 || tick >= outputDeadline))
                {
                    if (!dischargeExtended && result.Length>0 && (localStudyLot || GravityOrder))
                    {
                        long due=result.Max(o=>o.FirstDischargeTicks(factory));
                        if (due>0)
                        {
                            dischargeExtended=true;
                            outputDeadline=tick+Math.Min(7200L,due);
                            Status=header+"\n가동 중인 설비에서 첫 생산품이 벨트 끝에 도착하는지 확인 중";
                            UnityEngine.Debug.Log("DSP Layout Planner site search: first dispatch item="+
                                order.Product+" tick="+tick+" deadline="+outputDeadline);
                            return;
                        }
                    }
                    ReplanStalledOutput(order, header + "의 출력 벨트에서 생산품을 확인하지 못했습니다.");
                }
                return;
            }
            paidOutput=null;
            if (Scoped) Phase.Discharged(order.Product,order.Recipe.Id);
            FactoryStock.Add(factory, outlets[order]);
            if (GravityOrder || ProcessBlock) FactoryStock.Changed(factory);
            if (stockFinalProduct && stage == plan.Length - 1)
            {
                int held, capacity;
                int stack = LDB.items.Select(order.Product).StackSize;
                bool separate=plantFuel || ProcessBlock && LaunchWorkshop;
                if (separate || !MallStock.Supplied(factory).Any(b => b.Item == order.Product &&
                    b.StockpileRoom(factory, stack, out held, out capacity) && held >= capacity))
                {
                    depotSurvey = new DepotSurvey(order.Product, result, false, separate && continuous ? order.PerMinute : 0,
                            separate ? new HashSet<int>(MallStock.In(factory).Select(b=>b.Entity)) : null);
                    AdvanceDepotSurvey();
                    return;
                }
            }
            if (continuous && stage + 1 < plan.Length && !ProcessLane(order) && !DirectStage(product,order.Product,RecurringMatrix,false) && (MallStock.NeedsDepot(factory, order.Product) ||
                MallStock.Supplied(factory).Any(b => b.Item == order.Product && excludedBoxes.Contains(b.Entity)) &&
                !MallStock.Supplied(factory).Any(b => b.Item == order.Product && b.Exports == 0 && !excludedBoxes.Contains(b.Entity))))
            {
                var failed = MallStock.Reserves(factory).Where(b => b.Item == order.Product && excludedBoxes.Contains(b.Entity))
                    .Select(b => b.Entity).ToArray();
                if (failed.Length > 0 && !replacementDepots.Add(order.Product))
                    throw new BoxRouteUnavailable(order.Product, failed) {
                        Conflict=failed.Where(rejectedBoxes.ContainsKey).Select(id=>rejectedBoxes[id]).FirstOrDefault() };
                depotSurvey = new DepotSurvey(order.Product, result, false, order.PerMinute, excludedBoxes);
                AdvanceDepotSurvey();
                return;
            }
            LogGravityStage(order,"belt");
            if (++stage < plan.Length)
                return;
            Status = header + string.Format("\n연결된 생산망의 최종 출력에서 생산품을 확인했습니다. 설계 용량 {0:0.##}개/분", order.PerMinute);
            Complete = true;
        }

        // The first miners were set out to be emptied by hand. They stand on good veins beside
        // the landing site: give them their belt before another field is opened.
        private bool reconnecting;
        private IEnumerator<int> outletJob;
        private SupplyChainPlan.Order outletOrder;
        private long outletDeadline;
        private int outletMiner;
        private bool sharedOutlet;

        private bool ReuseMiner(SupplyChainPlan.Order order)
        {
            if(!SurfaceSupply.MineWork(factory) || outletOrder==order &&
                (sharedOutlet || GameMain.gameTick>=outletDeadline)) return false;
            var recipe=order.Recipe;
            int made=Array.IndexOf(recipe.Outputs,order.Product);
            SurfaceSupply repair=null;
            for(int pass=outletOrder==order ? 1 : 0;pass<2;pass++)
            {
                bool shared=pass==1;
                if(shared && !SurfaceSupply.IdlePlayerMine(factory)) break;
                for(int i=0;made>=0 && i<recipe.Inputs.Length;i++)
                {
                    int ore=recipe.Inputs[i];
                    if(order.InstalledInputs.ContainsKey(ore) || order.PackedInputs!=null && order.PackedInputs.Contains(ore)) continue;
                    double need=RecoveryFeed(order.PerMinute,recipe.InputCounts[i],recipe.OutputCounts[made]);
                    var map=new SurfaceSupply(factory.planet,GameMain.history,CurrentSources().ToArray())
                        {OwnMiners=!shared,SharedMiners=shared,LeastRate=need};
                    if(!map.HasOre(ore)) continue;
                    var spur=map.PlanMiningOutput(ore,(int)Math.Ceiling(60*need),AutomationActor.Current.position);
                    if(repair==null && map.Blocked!=null) repair=map;
                    if(spur==null || Phase!=null && !Phase.CanBuild(spur.Parts)) continue;
                    BeginOutlet(order,spur.ExistingMiner,ore,shared);
                    try { UseOutlet(order,ore,spur,need); }
                    catch(ProductionSiteUnavailable ex) { LeaveOutlet(ex.Message.Replace('\n',' ')); }
                    return true;
                }
                if(repair!=null)
                {
                    var job=repair.Blocked;
                    BeginOutlet(order,job.Exit.Id,job.Ore,false);
                    outletJob=ClearOutlet(order,repair).GetEnumerator();
                    return true;
                }
            }
            return false;
        }

        private void BeginOutlet(SupplyChainPlan.Order order,int id,int ore,bool shared)
        {
            if(outletOrder!=order) outletDeadline=GameMain.gameTick+3600;
            outletOrder=order;
            outletMiner=id;
            recoveryOre=ore;
            sharedOutlet=shared;
            SurfaceSupply.MarkAttempt(factory,id,shared);
        }

        private void UseOutlet(SupplyChainPlan.Order order,int ore,SurfaceSupply.MinePlan spur,double need)
        {
            Debug.Log("DSP Layout Planner site search: "+(sharedOutlet ? "player" : "own")+" miner reused product="+
                order.Product+" ore="+ore+" miner="+outletMiner+" rate="+spur.PerMinute.ToString("0.#")+
                " need="+need.ToString("0.#")+" tick="+GameMain.gameTick);
            outletDeadline=GameMain.gameTick+3600;
            StartMine(order,ore,spur);
            reconnecting=true;
        }

        private void LeaveOutlet(string reason)
        {
            Debug.Log("DSP Layout Planner site search: outlet given up miner="+outletMiner+" reason="+reason+
                " tick="+GameMain.gameTick);
            if(outletJob!=null) { outletJob.Dispose(); outletJob=null; }
            if(refill!=null) { refill.Dispose(); refill=null; }
            recoveryMine=null;
            reconnecting=betweenStages=false;
            if(attemptedMine==outletOrder) attemptedMine=null;
            SurfaceSupply.RestOutlet(factory,outletMiner);
        }

        private bool AdvanceOutlet()
        {
            // After a refund the replacement is part of the paid job too.
            // Native construction has its own progress/deadline checks.
            bool committed=refill!=null && (refill.HasCommittedConstruction || refill.Complete ||
                reconnecting && recoveryMine!=null && recoveryMine.ExistingMiner==0);
            if(!committed && (GameMain.gameTick>=outletDeadline || !SurfaceSupply.MineWork(factory) ||
                sharedOutlet && PlayerStock.FromPlayer==PlayerStock.Policy.None))
            { LeaveOutlet("deadline or interrupted"); return true; }
            if(outletJob==null) return false;
            try
            {
                if(outletJob.MoveNext()) return true;
                outletJob.Dispose();
                outletJob=null;
                if(!reconnecting) LeaveOutlet("no safe recovery");
            }
            catch(InvalidOperationException ex)
            {
                if(ex is ForeignOrder || ex.Message.StartsWith("Missing dismantle refund") ||
                    ex.Message.StartsWith("Dismantle bag delta")) throw;
                LeaveOutlet(ex.Message.Replace('\n',' '));
            }
            return true;
        }

        private static void OutletLog(string text)
        {
            Debug.Log("DSP Layout Planner site search: outlet "+text+" tick="+GameMain.gameTick);
        }

        private IEnumerable<int> ClearOutlet(SupplyChainPlan.Order order,SurfaceSupply map)
        {
            var job=map.Blocked;
            var actor=AutomationActor.Current;
            Status="채굴기 출구와 전력망 확인 중";
            foreach(int step in map.RepairRoutes()) yield return step;
            OutletLog("blocked miner="+outletMiner+" by="+(job.Remove.Count>0 && !job.Remove.ContainsKey(outletMiner) ?
                string.Join(",",job.Remove.Keys) : job.Result!=null && job.Result.ExistingMiner>0 ? "detour" : "fixed obstacle"));
            if(job.Result==null || !job.Current(factory)) yield break;
            if(job.Result.ExistingMiner>0 && Phase!=null && !Phase.CanBuild(job.Result.Parts)) yield break;
            outletDeadline=GameMain.gameTick+3600;
            foreach(var move in job.Remove.ToArray())
            {
                int id=move.Key;
                if(id==outletMiner) break;
                if(!job.Current(factory) || move.Value<=0 || FactoryStock.Generation(factory,id)!=move.Value) yield break;
                int replacement=0;
                if(!WindRetirement.OutletRedundant(factory,id,0,Phase))
                {
                    BuildPreview part=null;
                    foreach(var proposal in WindRetirement.OutletSubstitute(factory,id,job))
                    {
                        if(proposal!=null) { part=proposal; break; }
                        yield return 0;
                    }
                    if(part==null || Phase!=null && !Phase.CanBuild(new[]{part}))
                    {
                        job.Result=null;
                        foreach(int step in map.TurnSites()) yield return step;
                        if(job.Result==null) yield break;
                        break;
                    }
                    if(!SafeToRecover(job,id)) yield break;
                    outletDeadline=GameMain.gameTick+3600;
                    refill=new AutoBuilder(new[]{part},job.Stand,"채굴기 출구 우회 전력망",inventorySources,.1)
                        {Phase=Phase,CommissioningPower=true};
                    while(!refill.Complete)
                    {
                        refill.Tick();
                        Status=refill.Status;
                        yield return 0;
                    }
                    replacement=refill.GetBuiltEntity(part);
                    refill.Dispose(); refill=null;
                    if(replacement<=0 || FactoryStock.Generation(factory,replacement)<=0 ||
                        WindRetirement.OutletGrid(factory,replacement)!=WindRetirement.OutletGrid(factory,id)) yield break;
                }
                outletDeadline=GameMain.gameTick+3600;
                foreach(int step in ApproachOutlet(actor,id)) yield return step;
                if(!SafeToRecover(job,id) || !WindRetirement.OutletRedundant(factory,id,replacement,Phase) ||
                    !LegacyCleanup.Refund(actor,id,move.Value,OutletLog)) yield break;
                if(RemoteIndustry.Current!=null) RemoteIndustry.Current.Wind.Forget(factory,id);
                OutletLog("moved miner="+outletMiner+" part="+id+" to="+replacement);
                job.Remove.Remove(id);
                yield return 0;
            }
            if(!job.Current(factory)) yield break;
            if(job.Result.ExistingMiner==0)
            {
                var kit=job.Result.Parts.Where(p=>!p.desc.veinMiner).GroupBy(p=>p.item.ID)
                    .ToDictionary(g=>g.Key,g=>g.Count());
                if(kit.Any(p=>RemoteIndustry.Spendable(actor,p.Key)<p.Value))
                {
                    outletDeadline=GameMain.gameTick+3600;
                    refill=new AutoBuilder(kit,"채굴기 이전 자재",inventorySources) {Phase=Phase};
                    while(!refill.Complete)
                    {
                        refill.Tick();
                        Status=refill.Status;
                        yield return 0;
                    }
                    refill.Dispose(); refill=null;
                }
                outletDeadline=GameMain.gameTick+3600;
                foreach(int step in ApproachOutlet(actor,outletMiner)) yield return step;
                if(kit.Any(p=>RemoteIndustry.Spendable(actor,p.Key)<p.Value) ||
                    GameMain.gameTick+600>=outletDeadline || !SafeToRecover(job,outletMiner) ||
                    EnemyGround.Active && CompanionConstruction.Unsafe(factory,job.Result.Parts)) yield break;
                var e=factory.entityPool[outletMiner];
                var m=factory.factorySystem.minerPool[e.minerId];
                var machine=job.Result.Parts.First(p=>p.desc.veinMiner);
                if(!map.CurrentTargets(machine.parameters,new HashSet<int>(m.veins.Take(m.veinCount))) ||
                    !map.TurnReady(machine,job.Result,m.pcId) ||
                    (actor.position-e.pos).sqrMagnitude>64 || !AutoBuilder.CanStartSurfaceOrder(actor)) yield break;
                job.Result.PrivateGrid=WindRetirement.PrivateSupply(factory,m.pcId);
                if(m.productCount>0 && (m.productId!=job.Ore || ReactorFuel.Room(actor.package,LDB.items.Select(job.Ore))<m.productCount ||
                    AutoBuilder.TakeMinedProduct(actor,factory,e.minerId,job.Ore,m.productCount)!=m.productCount)) yield break;
                if(factory.factorySystem.minerPool[e.minerId].productCount!=0 ||
                    !LegacyCleanup.Refund(actor,outletMiner,job.Generation,OutletLog)) yield break;
            }
            else if(!map.RecheckOutlet(job.Result)) yield break;
            UseOutlet(order,job.Ore,job.Result,map.LeastRate);
        }

        private bool SafeToRecover(SurfaceSupply.OutletRepair job,int id)
        {
            var ids=new HashSet<int>(job.Remove.Keys);
            return job.Current(factory) && ids.All(i=>job.Remove[i]>0 && FactoryStock.Generation(factory,i)==job.Remove[i]) &&
                !LegacyCleanup.PendingNear(factory,id,true) && !AutoBuilder.MotorReserved(factory,id) &&
                !FactoryStock.ReservedCell(factory,id) && MuzzleClearance.Layout(factory,job.Clearance,ids) &&
                SurfaceSupply.KeepsMiners(factory,job.Clearance,outletMiner) &&
                LandingGround.FitsAfterRecovery(factory,job.Clearance,ids,true);
        }

        private IEnumerable<int> ApproachOutlet(Player actor,int id)
        {
            if(!GroundNews.Live(factory,id)) yield break;
            var p=factory.entityPool[id].pos;
            if((actor.position-p).sqrMagnitude<=64) yield break;
            Status="채굴기 출구로 이동 중";
            using(var walk=SurfaceWalk.BeginApproach(actor,p,5,8))
                while(walk.Advance(GameMain.gameTick)) yield return 0;
        }

        private void StartMine(SupplyChainPlan.Order order,int ore,SurfaceSupply.MinePlan mine)
        {
            recoveryOre=ore;
            recoveryMine=mine;
            attemptedMine=order;
            refill=new AutoBuilder(mine.Parts,mine.Stand,"연구 생산망 채굴기 설치",inventorySources,
                mine.MinimumPower,buildingFirstMine:true,existingMiner:mine.ExistingMiner) { Phase=Phase };
            refill.ApproachMine(mine);
            betweenStages=true;
        }

        private void AdvanceDepotSurvey()
        {
            if(MuzzleClearance.WaitForGround(factory)) return;
            var quote = depotSurvey;
            bool done;
            try { done=quote.Advance(out depot); }
            catch { depotSurvey=null; quote.Dispose(); throw; }
            if (!done)
            {
                Status = LayoutPlanner.ItemName(quote.Item) + " 전용 보관함 · 전력과 연결 경로 조사 " + quote.Checked;
                return;
            }
            quote.Dispose();
            depotSurvey = null;
            if (depot == null)
            {
                // No other socket on a stranded input. Exclude this outlet and
                // quote the remaining stages, retaining all completed machines.
                excludedOutlets.UnionWith(quote.Outputs.Select(o => o.EntityId));
                if (quote.Input && GravityOrder)
                {
                    if (RepairGravity(quote.Item)) return;
                    throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(quote.Item)+" 대체 연결 부지 부족");
                }
                PlanRemaining();
                return;
            }
            if (quote.Input) inputDepotItem = quote.Item;
            Status = LayoutPlanner.ItemName(quote.Item) + " 전용 보관함과 입고 분류기 건설 중";
        }

        // A crowded or underpowered district may have thousands of valid
        // footprints. Preserve the same preference order across game ticks.
        private sealed class DepotSurvey : IDisposable
        {
            internal readonly int Item;
            internal readonly SurfaceOutlet[] Outputs;
            internal readonly bool Input;
            internal int Checked;
            private readonly double rate;
            private readonly HashSet<int> excluded;
            private IEnumerator<AutoBuilder> choices;
            private SurfaceGround.SiteState ground;
            private GroundNews.Bounds area;
            private UnityEngine.Vector3 origin;

            internal DepotSurvey(int item, SurfaceOutlet[] outputs, bool input, double minimum, HashSet<int> excludedBoxes)
            {
                Item = item;
                Outputs = outputs;
                Input = input;
                rate = minimum;
                excluded = excludedBoxes;
            }

            internal bool Advance(out AutoBuilder job)
            {
                var player = AutomationActor.Current;
                var factory = player.factory;
                job=null;
                long allowance=SearchBudget.Ticks(4);
                if(allowance<=0) return false;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                if (choices == null || !ground.Clear(factory,area) ||
                    (origin-player.position).sqrMagnitude > 1)
                {
                    Dispose();
                    ground=new SurfaceGround.SiteState(factory);
                    area=new GroundNews.Bounds();
                    origin=player.position;
                    var known=FactoryStock.In(factory);
                    Action<Vector3,BuildPreview[]> watch=(source,layout)=>{
                        area=new GroundNews.Bounds();
                        area.Include(source);
                        area.Include(factory,layout);
                    };
                    choices=(Input ? MallStock.SurveyBoxes(player,Item,Outputs,known,rate,watch) :
                        MallStock.SurveyConnections(player,Item,Outputs,known,rate,excluded,watch)).GetEnumerator();
                    Checked = 0;
                }
                int attempts = 0;
                while (choices.MoveNext())
                {
                    Checked++;
                    job = choices.Current;
                    if (job != null) return true;
                    if (AutomationActor.IsCompanion && (++attempts >= 64 ||
                        System.Diagnostics.Stopwatch.GetTimestamp() - start >= allowance)) return false;
                }
                return true;
            }

            public void Dispose()
            {
                if (choices != null) choices.Dispose();
                choices = null;
            }
        }

        private long FirstOutputDeadline(SupplyChainPlan.Order order)
        {
            long tick = GameMain.gameTick;
            if (product == PhotonSupply.White && order.Product == PhotonSupply.Antimatter &&
                GameMain.history.currentTech == StudyTech && StudyTech > 0)
            {
                long window = PhotonSupply.PairWindow(order.PerMinute);
                if (window > 0) return Math.Max(tick,PhotonSupply.NextPhotonWindow(factory,tick)) + window;
            }
            return tick + (GravityOrder ? 36000 : 7200);
        }

        private void LogGravityStage(SupplyChainPlan.Order row,string receipt)
        {
            if (GravityOrder)
                Debug.Log("DSP Layout Planner site search: gravity receipt tick="+GameMain.gameTick+
                    " stage="+(stage+1)+"/"+plan.Length+" recipe="+row.Recipe.Id+
                    " product="+row.Product+" rate="+row.PerMinute+" via="+receipt);
        }

        private void FinishStockedStage(SupplyChainPlan.Order order)
        {
            LogGravityStage(order,"depot");
            // End the builder on its real first receipt. The controller retains
            // the recurring debt and observes the next complete demand windows.
            if (Phase!=null && continuous && Phase.Bound && stage==plan.Length-1 && stockFinalProduct)
                Phase.Receipt(order.Product);
            SurfaceOutlet[] previous;
            if (outlets.TryGetValue(order, out previous))
                outlets[order] = previous.Where(o => o.ItemId != order.Product).ToArray();
            if (stage == plan.Length - 1 && stockFinalProduct)
            {
                if (GravityOrder && destination==null) GreenTerminal=true;
                // First receipt proves that the line works, but a finite lot can
                // still need several paid shuttles between its intermediate belts.
                if (studyTransfers.Any(r => r.Remaining > 0) || RenewStudyLot()) transferDeadline = GameMain.gameTick + 3600;
                else Complete = true;
                Status = LayoutPlanner.ItemName(product) + " 공장 가동 · 전용 보관함 첫 입고 확인";
                return;
            }
            var feeds = new SurfaceSupply(factory.planet, GameMain.history, FactoryStock.In(factory), excludedBoxes: excludedBoxes);
            if (order.Shared) feeds.IncludeShared(sharedDepots);
            double capacity = feeds.BoxCapacity(order.Product);
            if (capacity + 0.0001 < order.PerMinute)
            {
                // A paid intermediate can have a shorter inlet than its usable export sockets.
                // Requote the whole automatic line so sibling recipes cannot claim the same outlet.
                double achievable = PlannedRate * capacity / order.PerMinute;
                if (ResizeCampaignLine && achievable >= 1 && achievable + 0.0001 < rate)
                {
                    if (GravityOrder)
                    {
                        ResizeGravity(stage+1,achievable,order.Product);
                        stage++;
                        return;
                    }
                    if (Scoped && product>=6001 && product<=6003 && !GameMain.history.TechUnlocked(1605))
                        Debug.Log("DSP Layout Planner site search: opening resize tick="+GameMain.gameTick+
                            " item="+product+" input="+order.Product+" capacity="+capacity+" required="+order.PerMinute+
                            " from="+PlannedRate+" to="+achievable);
                    rate = achievable;
                    PlanRemaining();
                    Status = string.Format("{0} 창고 출고 {1:0.##}개/분 반영 · {2} {3:0.##}개/분으로 남은 공정 재계산",
                        LayoutPlanner.ItemName(order.Product), capacity, LayoutPlanner.ItemName(product), PlannedRate);
                    return;
                }
                throw new ProductionSiteUnavailable(string.Format("{0} 보관함의 입고·미배정 출고는 {1:0.##}개/분, 다음 공정은 {2:0.##}개/분이 필요합니다.",
                    LayoutPlanner.ItemName(order.Product), capacity, order.PerMinute));
            }
            stage++;
        }

        // Renew only complete, affordable sets. The first factory, its input
        // boxes and the intermediate routes remain in place across deliveries.
        private bool RenewStudyLot()
        {
            if (!localStudyLot || StudyTech <= 0 || GameMain.history.currentTech != StudyTech ||
                LotSize <= 0 || StudyDemand - FundedStudyUnits < LotSize || studyInlets.Count == 0 ||
                packedBacklog.Any(p => p.Value > 0)) return false;
            var worker = AutomationActor.Current;
            long sets = Math.Min(ResearchSupply.ReloadLots, (StudyDemand - FundedStudyUnits) / LotSize);
            var packed = studyInlets.Where(r => r.StudyWarehouse).GroupBy(r => r.Item).ToArray();
            if (packed.Length == 0 || plan.SelectMany(o => o.PackedInputs).Except(packed.Select(g => g.Key)).Any())
                return false;
            foreach (var group in packed)
            {
                int held = worker.package.GetItemCount(group.Key);
                long stock = held + MallStock.Reserves(factory).Where(b => b.Item == group.Key &&
                    !studyInlets.Any(r => r.EntityId == b.Entity)).Sum(b => (long)b.PickupCount(factory));
                long bill = group.Sum(r => r.PerStudyLot);
                sets = Math.Min(sets, stock / bill);
                if (sets == 0) return false;
            }
            foreach (var link in studyInlets)
            {
                int stock;
                if (!link.TryCount(factory, out stock) || link.Remaining > 0) return false;
                if (link.Upstream != null && link.Upstream.Finite)
                {
                    if (link.PerStudyLot <= 0 || FactoryStock.PickupLoad(factory,link.Upstream.EntityId)>0) return false;
                    sets = Math.Min(sets, link.Upstream.Stored(factory) / link.PerStudyLot);
                    if (sets == 0) return false;
                }
            }
            foreach (var link in studyInlets)
            {
                link.Remaining = sets * link.PerStudyLot;
                studyTransfers.Add(link);
            }
            FactoryStock.Register(factory, studyInlets.Where(r => r.Upstream != null));
            renewedUnits += sets * LotSize;
            return true;
        }

        private bool WaitingForPhotons()
        {
            if (product != PhotonSupply.White || GameMain.history.currentTech != StudyTech ||
                studyTransfers.Count == 0 || !target.Items.Contains(PhotonSupply.Antimatter)) return false;
            // The first white cube has already reached its box. When the five
            // colors have inlets but antimatter has none, the collider was
            // connected by belt. Its night cycle also stops all five inlets.
            if (localStudyLot && studyInlets.Count > 0 && !studyInlets.Any(r => r.Item == PhotonSupply.Antimatter))
                return true;
            return studyTransfers.Any(r => {
                Vector3 forward;
                return r.Item == PhotonSupply.Antimatter && r.Upstream != null &&
                    r.Upstream.TryGetOpenDirection(factory, out forward);
            });
        }

        // One opportunistic delivery at a stage boundary. Reuse the normal collection and
        // receipt path so stock limits, walk range and in-flight player edits still apply.
        private AutoBuilder SupplyBuiltStage(long tick)
        {
            Player worker=AutomationActor.Current;
            SurfaceStockRelay best=null;
            double minutes=double.PositiveInfinity;
            foreach (var link in studyTransfers)
            {
                int count;
                if (link.PerStudyLot<=0 || link.Upstream==null || !link.Upstream.HasCargo(factory) ||
                    !link.TryCount(factory,out count) || !IsOpen(link.Upstream)) continue;
                int batch=ProductionSimulation.PendingRelayDelivery(link.Batch,count,link.Remaining,tick,link.LastDelivery);
                double left=ResearchSupply.MinutesUntilEmpty(batch,count,link.PerMinute,
                    worker.package.GetItemCount(link.Item),ReactorFuel.Room(worker.package,LDB.items.Select(link.Item)));
                if (left<minutes) { minutes=left; best=link; }
            }
            return best==null ? null : AutoBuilder.PendingStockRelay(worker,factory.planet,new[]{best},tick);
        }

        private bool AdvanceYellow
        {
            get { return StudyTech==0 && !continuous && stockFinalProduct &&
                quantity>0 && AutomationActor.IsCompanion && Scoped &&
                (product==6003 && !GameMain.history.TechUnlocked(1605) ||
                 OptionalStock && product>=6003 && product<=6005 && GameMain.history.TechUnlocked(1605)); }
        }

        private void AdvanceStudyTransfers(long tick)
        {
            if (refill != null)
            {
                try { refill.Tick(); }
                catch (ProductionSiteUnavailable problem)
                {
                    refill.Dispose();
                    refill = null;
                    if ((localStudyLot || AutomationActor.IsCompanion && !continuous) &&
                        GameMain.history.currentTech == StudyTech && ++transferRetries <= 2)
                    {
                        checkStudyTransfers = tick + 120;
                        transferDeadline = Math.Max(transferDeadline, tick + 3600);
                        Status = "연구 자재 운반 경로 재탐색 · " + problem.Message;
                        return;
                    }
                    Complete = true;
                    Status = "중간재 보충 경로 변경 · 연구 공급망 다시 확인";
                    return;
                }
                Status = LayoutPlanner.ItemName(product) + " 중간재 운반 · " + refill.Status;
                if (!refill.Complete) return;
                refill.Dispose();
                refill = null;
                transferDeadline = tick + 3600;
                transferRetries = 0;
                // A successful delivery starts a fresh production cycle.
                // Yesterday's sunrise may be about to expire when this pair
                // arrives. Never reuse that deadline for the next pair.
                sunrise = 0;
            }
            if (tick < checkStudyTransfers) return;
            checkStudyTransfers = tick + 60;
            studyTransfers.RemoveAll(r => {
                int count;
                if (r.Remaining <= 0 || !r.TryCount(factory,out count)) return true;
                // By now a belt brings the same goods to this chest.
                if (AutomationActor.IsCompanion && r.Upstream!=null &&
                    MatrixBuffers.FedBox(factory,r.EntityId,r.Item))
                {
                    Debug.Log("DSP Layout Planner site search: trips replaced tick="+tick+" item="+r.Item+" box="+r.EntityId+" left="+r.Remaining);
                    r.Remaining=0;
                    return true;
                }
                // A full inlet that is still draining is healthy. Do not
                // abandon a slow line before its low-water point is reached.
                if (r.LastObservedStock > count)
                {
                    transferDeadline = Math.Max(transferDeadline, tick + 5400);
                    sunrise = 0;
                }
                r.LastObservedStock = count;
                return false;
            });
            if (studyTransfers.Count == 0 && RenewStudyLot()) transferDeadline = tick + 3600;
            if (tick + 3600 >= transferDeadline && sunrise == 0 && WaitingForPhotons())
            {
                sunrise=PhotonSupply.NextPhotonWindow(factory,tick);
                // After first light, allow the receiver to warm up, a full pair
                // of photons to reach the collider and the output to reach a belt.
                long window = Math.Max(10800L, PhotonSupply.PairWindow(PlannedRate));
                if(sunrise>tick) transferDeadline=sunrise+window;
                else if (tick >= transferDeadline && factory.dysonSphere != null &&
                    factory.dysonSphere.energyGenCurrentTick > 0)
                {
                    // A delivery can span dawn. In that case the forecast
                    // already reports daylight, but the first pair is in flight.
                    sunrise = tick;
                    transferDeadline = tick + window;
                }
            }
            if (studyTransfers.Count == 0 || GameMain.history.currentTech != StudyTech && !AdvanceYellow)
            {
                Complete = true;
                Status = LayoutPlanner.ItemName(product) + " 연구 재료 잔량 확인";
                return;
            }
            var worker = AutomationActor.Current;
            refill = AutoBuilder.PendingStockRelay(worker, factory.planet, studyTransfers.Where(r =>
                r.StudyWarehouse || r.Upstream.HasCargo(factory) ||
                worker.package.GetItemCount(r.Item) >= (r.PerStudyLot > 0 ? 1 : Math.Min(r.Batch,r.Remaining.Value))), tick);
            // A lab delivery may have borrowed the worker for longer than the
            // idle timeout. Give a ready pickup priority over the old deadline.
            if (refill == null && tick >= transferDeadline)
            {
                Complete = true;
                Status = LayoutPlanner.ItemName(product) + " 연구 재료 잔량 확인";
                return;
            }
            Status = sunrise>tick && refill==null ?
                "백색 큐브 · 밤 동안 반물질 운반 예약 유지 · 수신 재개까지 약 " + ((sunrise-tick+59)/60) + "초" :
                LayoutPlanner.ItemName(product) + " 중간재 공급 확인 · 운반 경로 " + studyTransfers.Count + "개";
        }

        private void ReplanStalledOutput(SupplyChainPlan.Order order, string failure)
        {
            if (Scoped)
            {
                FactoryStock.Changed(factory);
                var live = FactoryStock.In(factory);
                foreach (var outlet in live.Where(o=>o.ItemId==order.Product && o.SelfFed && o.PerMinute>0 &&
                    outlets[order].Any(old=>old.EntityId==o.EntityId) && IsOpen(o)))
                {
                    long due=outlet.FirstDischargeTicks(factory);
                    if (!outlet.HasCargo(factory) && (due<=0 || !Phase.WaitForDischarge(order.Product,
                        order.Recipe.Id,outlet.EntityId,GameMain.gameTick+Math.Min(7200L,due)))) continue;
                    if (refill!=null) { refill.Dispose(); refill=null; }
                    outputDeadline=GameMain.gameTick+120;
                    Status=LayoutPlanner.ItemName(order.Product)+" · 기존 생산 라인의 실제 출고 대기";
                    return;
                }
            }
            foreach (SurfaceOutlet outlet in outlets[order])
                FactoryStock.MarkStalled(factory, outlet);
            if (refill != null)
            {
                refill.Dispose();
                refill = null;
            }
            if (replanned)
                throw new ProductionSiteUnavailable(failure);
            replanned = true;
            ForgetPause("replan");
            try { PlanRemaining(); }
            catch (ProductionSiteUnavailable error)
            {
                if (!Scoped) throw new ProductionSiteUnavailable(failure + " " + error.Message);
                Status = failure;
                throw;
            }
            Status = failure + "\n정상 출력을 다시 조사해 남은 생산망 재계산 중";
        }

        private FactorySiteMap.Anchor[] DownstreamSupplies(SupplyChainPlan.Order order, SurfaceOutlet[] sources)
        {
            if (FeedDestination.HasValue && order.Product == product)
                return new[] { new FactorySiteMap.Anchor { Item = product, Position = FeedDestination.Value } };
            var dependent = new HashSet<SupplyChainPlan.Order> { order };
            var items = new HashSet<int>();
            foreach (var later in plan.Skip(stage + 1))
            {
                if (!later.Sources.Any(dependent.Contains)) continue;
                foreach (int ingredient in later.Recipe.Inputs)
                    if (!later.Sources.Any(s => dependent.Contains(s) && s.Product == ingredient)) items.Add(ingredient);
                dependent.Add(later);
            }
            if (items.Count == 0) return null;
            var anchors = sources.Where(o => items.Contains(o.ItemId) && o.SelfFed && o.PerMinute > 0 &&
                o.FreeRate(FactoryStock.PickupLoad(factory,o.EntityId)) > 0).Select(o => new FactorySiteMap.Anchor { Item = o.ItemId, Position = o.Position });
            var boxes = MallStock.Supplied(factory).Where(b => items.Contains(b.Item) && b.Exports == 0 && !excludedBoxes.Contains(b.Entity))
                .Select(b => new FactorySiteMap.Anchor { Item = b.Item, Position = factory.entityPool[b.Entity].pos });
            return anchors.Concat(boxes).Distinct().ToArray();
        }

        internal SurfaceOutlet[] GetOutputs()
        {
            return Complete ? outlets.Values.SelectMany(value => value).Where(IsOpen).ToArray() : new SurfaceOutlet[0];
        }

        internal void ResumeAfterExpedition(SurfaceOutlet source = null)
        {
            if (depot != null) depot.ResumeAfterExpedition(source);
            if (builder != null)
                builder.ResumeAfterExpedition(source);
            if (refill != null)
                refill.ResumeAfterExpedition(source);
            outputDeadline = !waitingForOutlet && plan!=null && stage < plan.Length
                ? FirstOutputDeadline(plan[stage]) : GameMain.gameTick + 7200;
        }

        private bool IsOpen(SurfaceOutlet source)
        {
            return FactoryStock.Available(factory, source);
        }

        private static IEnumerable<SupplyChainPlan.Recipe> ReadRecipes(RecipeProto target, GameHistoryData history, bool unlockedOnly)
        {
            ItemProto[] equipment = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                (item.prefabDesc.isAssembler || item.prefabDesc.isLab))
                .OrderByDescending(item => history.ItemUnlocked(item.ID)).ThenBy(item => item.Grade).ThenBy(item => item.ID).ToArray();
            ItemProto[] belts = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null && item.prefabDesc.isBelt).ToArray();
            int beltLimit = belts.Where(item => history.ItemUnlocked(item.ID)).Select(LayoutPlanner.BeltPerMinute)
                .DefaultIfEmpty(belts.Select(LayoutPlanner.BeltPerMinute).DefaultIfEmpty(0).Min()).Max();
            var pitches = equipment.Where(item => item.prefabDesc.slotPoses != null)
                .ToDictionary(item => item.ID, LayoutPlanner.MinimumPitch);
            foreach (RecipeProto recipe in LDB.recipes.dataArray.Where(recipe => recipe != null && LayoutPlanner.HasMaterialStreams(recipe)))
            {
                bool unlocked = history.RecipeUnlocked(recipe.ID);
                if (unlockedOnly && !unlocked)
                    continue;
                if (recipe != target && !unlocked && !recipe.Results.Any(item =>
                {
                    ItemProto proto = LDB.items.Select(item);
                    return proto != null && proto.maincraft == recipe;
                }))
                    continue;
                ItemProto[] compatible = equipment.Where(item => LayoutPlanner.Supports(item, recipe)).ToArray();
                ItemProto[] available = compatible.Where(item => history.ItemUnlocked(item.ID)).ToArray();
                foreach (ItemProto machine in available.Length == 0 && !unlockedOnly ? compatible.Take(1) : available)
                {
                    double cycles = LayoutPlanner.CyclesPerMinute(machine, recipe);
                    int largestStream = Math.Max(recipe.ItemCounts.Max(), recipe.ResultCounts.Max());
                    if (cycles <= 0)
                        continue;
                    yield return new SupplyChainPlan.Recipe
                    {
                        Id = recipe.ID, MachineId = machine.ID, CyclesPerMinute = cycles, Unlocked = unlocked && history.ItemUnlocked(machine.ID),
                        MaximumMachines = Math.Min(LayoutPlanner.RowMachineLimit(pitches[machine.ID], recipe.Items.Length + recipe.Results.Length,
                            LabStack.HeightLimit(machine.prefabDesc, history)),
                            (int)Math.Floor(beltLimit / (cycles * largestStream))),
                        Inputs = recipe.Items, InputCounts = recipe.ItemCounts, Outputs = recipe.Results, OutputCounts = recipe.ResultCounts
                    };
                }
            }
        }

        private void ReconcileStudyTransfers(SurfaceOutlet[] known)
        {
            // Moving one machine may still leave a paid, partly fed supplier in
            // the new bill. Its physical outlet remembers the deliveries it needs.
            // Keep the same balances, including any uncollected intermediate lots.
            if (studyTransfers.Count == 0 || continuous || localStudyLot || StudyTech <= 0 ||
                GameMain.history.currentTech != StudyTech || !AutomationActor.IsCompanion)
            {
                ReleaseStudyTransfers();
                return;
            }
            var items = new HashSet<int>(plan.SelectMany(order => order.Recipe.Inputs.Where(id =>
                !order.PackedInputs.Contains(id) && !order.InstalledInputs.ContainsKey(id) &&
                !order.Sources.Any(child => child.Product == id))));
            var pending = new Stack<SurfaceStockRelay>(known.Where(o => items.Contains(o.ItemId)).SelectMany(o => o.Relays));
            var keep = new HashSet<SurfaceStockRelay>();
            while (pending.Count > 0)
            {
                var r = pending.Pop();
                int count;
                if (r.Upstream == null || r.PerStudyLot <= 0 || r.Remaining <= 0 || !studyTransfers.Contains(r) ||
                    !r.TryCount(factory, out count) || !IsOpen(r.Upstream) || !keep.Add(r)) continue;
                foreach (var prior in r.Upstream.Relays) pending.Push(prior);
            }
            studyTransfers.RemoveAll(r => {
                if (keep.Contains(r)) return false;
                r.Release(StudyTech);
                return true;
            });
        }

        private void ReleaseStudyTransfers()
        {
            // Do not leave a retired batch claiming an upstream belt after
            // a replanning pass or a change of research or player order.
            int paused = !localStudyLot && !continuous && !Complete && StudyTech>0 && GameMain.history!=null &&
                GameMain.history.currentTech==StudyTech && AutomationActor.IsCompanion ? StudyTech : 0;
            foreach (var route in studyTransfers) route.Release(paused);
            studyInlets.Clear();
            studyTransfers.Clear();
        }

        public void Dispose()
        {
            EndPause();
            if((outletJob!=null || reconnecting) && factory!=null) SurfaceSupply.RestOutlet(factory,outletMiner);
            if(outletJob!=null) outletJob.Dispose();
            if (framePickup!=null) framePickup.Dispose();
            if (sharedDepots!=null) foreach (var bank in sharedDepots.Values) bank.ReleaseFeed();
            if (Phase!=null && InstallationUnits>0) Phase.Release(product);
            ReleaseStudyTransfers();
            if (depotSurvey != null) depotSurvey.Dispose();
            if(powerExpansion!=null) powerExpansion.Dispose();
            if (depot != null) depot.Dispose();
            if (builder != null)
                builder.Dispose();
            if (refill != null)
                refill.Dispose();
        }
    }
}
