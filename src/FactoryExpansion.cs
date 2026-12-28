using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class FactoryExpansion
    {
        internal PhaseAState Phase;
        private bool Scoped { get { return Phase!=null && Phase.Local(AutomationActor.Current.factory); } }
        internal long ConversionConnected { get; private set; }
        internal bool ConnectConversion(AutoBuilder belt)
        {
            if (Job!=null || belt==null || belt.ReturnStation==null || !Scoped) return false;
            researchWork=researchComponent=forecastProject=false;
            item=1121;
            Box=belt;
            Box.Phase=Phase;
            return true;
        }
        internal void BindJobs()
        {
            if (Chain!=null) Chain.Phase=Phase;
            if (Box!=null) Box.Phase=Phase;
        }
        internal void ReleaseLimit(int product) { limits.Remove(product); }

        private const double PlanningMinutes=10;
        private readonly IReadOnlyDictionary<int, long> demand;
        private readonly HashSet<int> built = new HashSet<int>(), deferred = new HashSet<int>();
        private readonly Dictionary<int, double> limits = new Dictionary<int, double>();
        internal readonly Dictionary<int,double> Continuous = new Dictionary<int,double>();
        // These are additional end-product flows. Components belong to the
        // recipe recursion, never an independent second sail or chip budget.
        private readonly Dictionary<int,double> launchRoots=new Dictionary<int,double>();
        private readonly Dictionary<int,long> launchLots=new Dictionary<int,long>();
        private readonly Dictionary<int,double> launchDebit=new Dictionary<int,double>();
        internal double FusionBurn { get; private set; }
        internal readonly Dictionary<int,double> MatrixExpansion = new Dictionary<int,double>();
        private readonly HashSet<int> triedFreight = new HashSet<int>();
        internal StationSupply Freight;
        private readonly HashSet<int> completedThisStage = new HashSet<int>();
        private readonly HashSet<int> refusedBoxes = new HashSet<int>();
        // The box of the only Blue row has no room for a second row beside it. That row brings its own box.
        private bool NeedsOwnBox(int product,IEnumerable<MallStock.Box> boxes)
        {
            return Scoped && product==6001 && refusedBoxes.Contains(product) && boxes.Count(b=>b.Supplied)<2;
        }
        private readonly Dictionary<int, Retry> retries = new Dictionary<int, Retry>();
        private bool researchWork;
        private bool researchComponent;
        internal bool HoldingSite(int product,Dictionary<int,long> ids)
        {
            return Job!=null && item==product || Chain!=null && Chain.NeedsEquipment(product,ids) ||
                Box!=null && Box.UsesEquipment(product,ids) || heldRows.Any(h=>h!=null &&
                    (h.Product==product || h.Chain!=null && h.Chain.NeedsEquipment(product,ids) ||
                    h.Kit!=null && h.Kit.UsesEquipment(product,ids)));
        }

        internal int StudyComponent { get { return researchComponent && Chain != null ? item : 0; } }
        internal int WorkItem { get { return Job==null ? 0 : item; } }
        private int researchGoal;
        private bool forecastProject;
        private bool collectorQuoted;

        // Leave the opening export kit to the actual station order. Keep
        // AdvanceLot as the sizing query for callers quoting either bill.
        internal static bool CanPrefeed(int tech,bool quoted)
        {
            return tech==1606 && !quoted;
        }
        // One cumulative subassembly order can run during lab uploads.
        // No station, vessel or charged cell is credited by this quote.
        internal static int AdvanceLot(int tech,int item,int held,int room)
        {
            int cap=tech==1605 ? (item==1204 ? 24 : item==1301 ? 64 : item==1103 ? 24 : 0) :
                tech==1606 && item==1205 ? 10 : 0;
            return held>=0 && room>0 && cap>held ? Math.Min(cap,held+room) : 0;
        }

        internal bool Prefeed(int tech,Player worker,SurfaceOutlet[] sources)
        {
            if (Job!=null || !Scoped || RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling ||
                !CanPrefeed(tech,collectorQuoted) ||
                worker.mecha.forge.tasks.Count!=0 ||
                worker.package.grids.Take(worker.package.size-worker.package.bans)
                    .Count(g=>g.filter==0 && g.count==0)<8) return false;
            var kit=new Dictionary<int,int>();
            const int ring=1205;
            var proto=LDB.items.Select(ring);
            if (proto==null || proto.maincraft==null || !proto.maincraft.Handcraft ||
                !GameMain.history.RecipeUnlocked(proto.maincraft.ID)) return false;
            int n=AdvanceLot(tech,ring,worker.package.GetItemCount(ring),ReactorFuel.Room(worker.package,proto));
            if (n<=0) return false;
            kit.Add(ring,n);
            collectorQuoted=true;
            item=ring;
            rate=0;
            researchComponent=researchWork=forecastProject=false;
            Box=new AutoBuilder(kit,"첫 궤도 채집기 선행 부품",sources)
                { ExpeditionEquipment=true,Phase=Phase,CommissioningPower=true };
            UnityEngine.Debug.Log("DSP Layout Planner site search: paid kit bid tick="+GameMain.gameTick+
                " tech="+tech+" parts="+string.Join("/",kit.Select(p=>p.Key+"x"+p.Value).ToArray()));
            return true;
        }

        internal bool YieldPackaging(int gate)
        {
            // A forecast for packaging must not hold a finished transport
            // unlock across another plant. Keep commissioned upstream work.
            return technology==gate && (gate==1605 || gate==1606) &&
                GameMain.history.TechUnlocked(gate) && (item==1115 || item==1117 || gate==1606 && item==6003) &&
                CanYieldToStudy && Chain!=null && !Chain.WaitingForStudyReceipt &&
                !Chain.IsFundedStudyLot && Chain.StudyTech==0 && !KitDue();
        }

        internal bool YieldCrystal(bool funded,bool supplied)
        {
            return item==1118 && Chain!=null && technology!=0 && GameMain.history.TechUnlocked(technology) &&
                (funded || supplied) && CanPauseForDelivery && !Chain.HasCommittedConstruction &&
                !Chain.WaitingForStudyReceipt && !Chain.IsFundedStudyLot && Chain.StudyTech==0 &&
                fuelUpgrade==null && Freight==null && Box==null;
        }

        internal bool StaleCrystalForecast
        {
            get { return item==1118 && technology!=0 && (GameMain.history.TechUnlocked(technology) ||
                    GameMain.history.TechUnlocked(1126) && GameMain.history.currentTech==1141) &&
                Chain!=null && CanYieldToStudy; }
        }
        internal bool CanYieldToStudy
        {
            get { return forecastProject && Job!=null && CanPauseForDelivery && fuelUpgrade==null &&
                (Chain==null || !Chain.HasCommittedConstruction) && (Box==null || !Box.HasCommittedConstruction); }
        }
        // Share the shortage traversal with the preemption decision. A forecast
        // can request several colors and fall back to reserve construction.
        private readonly Dictionary<int,HashSet<int>> studyInputs=new Dictionary<int,HashSet<int>>();
        internal bool Supplies(int color)
        {
            HashSet<int> inputs;
            return color>0 && (item==color || studyInputs.TryGetValue(color,out inputs) && inputs.Contains(item));
        }
        private sealed class Retry
        {
            internal long Tick;
            internal int Removals, Recipes;
            internal string Reason;
            internal SiteConflict.Evidence Evidence;
            internal SiteConflict Conflict;
        }
        private int item, technology;
        private long phaseHashes = -1;
        private int phaseLevel;
        private double rate;
        private TechProto[] unlockOrder, milestoneTechs = new TechProto[0];
        private Dictionary<int, long> milestoneDemand = new Dictionary<int, long>();
        private Dictionary<int, long> milestoneConsumption = new Dictionary<int, long>();
        private Dictionary<int,Dictionary<int,long>> studyConsumption=new Dictionary<int,Dictionary<int,long>>();
        private int sizedItem;
        private string sizingNote;
        private string failure;
        internal ProductionChain Chain;
        private sealed class HeldRow
        {
            internal ProductionChain Chain;
            internal AutoBuilder Kit;
            internal long Paused;
            internal int Product;
            internal double Rate;
        }
        private readonly HeldRow[] heldRows=new HeldRow[2];
        private readonly int[] lastBoundary=new int[2];

        internal static bool CanParkKit(int product,bool idle,bool issued,bool carrying)
        {
            return (product==2312 || product==1503 || product==2311 || product==1501) && idle && !issued && !carrying;
        }
        internal bool YieldScaleRow()
        {
            if (Freight!=null || fuelUpgrade!=null) return false;
            // Called at a dispatch boundary after the work quantum. A
            // pilot can also be waiting on rods, chips or a ring. Never
            // detach an order with moves, forge work or issued parts.
            if (bandOrder && Box!=null && Chain==null && heldRows[1]==null &&
                CanParkKit(item,Box.CanPauseForDelivery,Box.HasCommittedConstruction,Box.CarryingLabCargo) &&
                (Box.WaitingForLens || RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                 AutomationActor.Current.mecha.forge.tasks.Count==0))
            {
                Debug.Log("DSP Layout Planner site search: kit pause tick="+GameMain.gameTick+" product="+item);
                heldRows[1]=new HeldRow { Kit=Box, Product=item, Rate=rate, Paused=GameMain.gameTick };
                Box=null;
                bandOrder=false;
                return true;
            }
            if (Chain==null || Box!=null || !fusionLine && !bandOrder || Chain.PaidBoundary==0) return false;
            int slot=fusionLine ? 0 : 1;
            if (heldRows[slot]!=null || lastBoundary[slot]==Chain.PaidBoundary) return false;
            lastBoundary[slot]=Chain.PaidBoundary;
            heldRows[slot]=new HeldRow { Chain=Chain, Product=item, Rate=rate };
            Chain=null;
            fusionLine=bandOrder=false;
            return true;
        }

        // Set only by a failed continuous fuel build. A completed
        // recurring line clears failedLines in the existing receipt path.
        internal bool FuelRetryDue { get { return failedLines>0 && FuelDue; } }

        internal bool WaitingPilot(long now)
        {
            var row=heldRows[1];
            return row!=null && row.Kit!=null && row.Paused>0 && now>=row.Paused+108000;
        }

        internal bool ResumeScaleRow(bool power)
        {
            int slot=power ? 0 : 1;
            var row=heldRows[slot];
            if (row==null || Job!=null || !Scoped ||
                row.Kit!=null && GameMain.gameTick-row.Paused<7200 ||
                (row.Kit!=null ? row.Kit.Phase!=Phase : row.Chain.Phase!=Phase) || !Phase.Claim()) return false;
            Chain=row.Chain;
            Box=row.Kit;
            if (Box!=null) Box.ResumeLens(row.Paused);
            heldRows[slot]=null;
            item=sizedItem=row.Product;
            rate=row.Rate;
            researchGoal=0;
            researchWork=researchComponent=forecastProject=false;
            fusionLine=power;
            bandOrder=!power;
            return true;
        }

        internal void ReleaseScaleRows()
        {
            for (int i=0;i<heldRows.Length;i++)
            {
                if (heldRows[i]!=null)
                {
                    if (heldRows[i].Kit!=null) heldRows[i].Kit.Dispose();
                    else heldRows[i].Chain.Dispose();
                }
                heldRows[i]=null;
                lastBoundary[i]=0;
            }
        }
        internal AutoBuilder Box;
        private MallStock.Search pendingPlan;
        private bool fuelConnection,commissionConnection;
        private ThermalRetrofit fuelUpgrade;
        private long nextFuelUpgrade;
        private bool triedJointWorkshop;
        internal bool CanPauseForDelivery { get { return pendingPlan==null && Freight == null && (fuelUpgrade == null || fuelUpgrade.CanPauseForDelivery) &&
            (Chain == null || Chain.CanPauseForDelivery) && (Box == null || Box.CanPauseForDelivery); } }
        private SurfaceSupply.MinePlan mine;
        internal IAutomaticConstruction Job { get { return (IAutomaticConstruction)pendingPlan ?? (IAutomaticConstruction)Freight ?? (IAutomaticConstruction)fuelUpgrade ?? (IAutomaticConstruction)Chain ?? Box; } }
        internal string Status { get { return pendingPlan!=null ? pendingPlan.Status : Job == null ? failure : Box!=null && (Box.StarterWorkshop || district) ? Box.Status : fuelUpgrade != null ? fuelUpgrade.Status : (researchWork && researchGoal > 0 && item != researchGoal ?
            LayoutPlanner.ItemName(researchGoal) + " 연구 공급 검토 · 다음 착공 " : "") + LayoutPlanner.ItemName(item) + (Freight != null ? " 상시 원료 수입 연결" : mine != null ? " 원료 전용 채굴기 설치" : Box != null ? " 전용 보관함 연결" :
            " 공장 증설 · 추가 " + (Chain == null ? rate : Chain.PlannedRate).ToString("0.##") + "개/분") +
            (Chain != null && item == sizedItem ? sizingNote : "") + "\n" + Job.Status; } }

        internal FactoryExpansion(IReadOnlyDictionary<int, long> demand) { this.demand = demand; }

        internal void TrackUnlocks(TechProto[] order) { unlockOrder = order; }

        internal bool CompletedProject(int stage) { return stage == technology && completedThisStage.Count > 0; }

        internal bool Next(int stage, SurfaceOutlet[] known)
        {
            return SelectNext(stage, known, false);
        }

        internal bool NextDuringResearch(int stage, SurfaceOutlet[] known, int nextMatrix, double matrixRate)
        {
            return SelectNext(stage, known, false, nextMatrix, matrixRate, duringResearch: true);
        }

        // Quote the complete deficit in one order. Independently priced
        // inputs can fill several depots without supplying a single new lab.
        internal bool OpeningRow(int product,double addition,SurfaceOutlet[] known)
        {
            if (!Scoped || Job!=null || product<6001 || product>6003) return false;
            var proto=LDB.items.Select(product);
            var recipe=proto==null ? null : proto.maincraft;
            if (recipe==null || recipe.Type!=ERecipeType.Research || !GameMain.history.RecipeUnlocked(recipe.ID)) return false;
            double limit;
            if (limits.TryGetValue(product,out limit)) addition=Math.Min(addition,limit);
            double bid=CapRow(recipe,product,addition,addition);
            if (bid<10) return false;
            try
            {
                Chain=new ProductionChain(Phase,recipe,product,bid,known,(long)Math.Ceiling(bid*PlanningMinutes),
                    new HashSet<int>{product},unlockedOnly:true,continuous:true,stockFinalProduct:true)
                    { OwnBox=true, IndependentRed=product==6002, ResizeCampaignLine=true };
            }
            catch (ProductionSiteUnavailable) { return false; }
            Phase.OpeningQuote=Chain;
            item=researchGoal=product; rate=bid; sizedItem=0;
            researchComponent=false; researchWork=forecastProject=true;
            studyInputs.Clear();
            return true;
        }

        internal bool NextForResearchShortfall(int stage, SurfaceOutlet[] known, int product, double rate, HashSet<int> buildShortages)
        {
            if (product <= 0 && buildShortages.Count == 0) return false;
            return SelectNext(stage, known, false, product, rate, duringResearch: true, buildShortages: buildShortages);
        }

        private long nextHydrogenReview;
        internal bool OpenHydrogenReserve(Player worker,SurfaceOutlet[] known)
        {
            long now=GameMain.gameTick;
            if (!Scoped || Job!=null || now<nextHydrogenReview || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            nextHydrogenReview=now+7200;
            var f=worker.factory;
            if (MallStock.OwnedReserves(f,1120).Any(b=>MallStock.StudySource(f,b) && MallStock.LivePickupCount(f,b)>=80))
                return false;
            // A tank is not a pickup. Expose an unclaimed, live outlet
            // through an actual sorter and storage before dispatching.
            var fuel=FactoryStock.SpareOutputs(f,1120).Where(o=>o.SelfFed && o.PerMinute>0 &&
                FactoryStock.Generation(f,o.EntityId)>0 && (o.Stored(f)>=320 || o.HasCargo(f))).ToArray();
            if (fuel.Length==0) return false;
            Box=MallStock.PlanBox(worker,1120,fuel,known);
            if (Box==null) return false;
            Box.Phase=Phase;
            Box.CommissioningPower=true;
            item=1120;
            forecastProject=researchComponent=researchWork=false;
            return true;
        }

        internal static bool OilPressure(double purple,int held,int capacity)
        {
            return purple>=6 && capacity>0 && held<=capacity && held*10L>=capacity*9L;
        }

        private long nowForRelief;
        internal bool RelieveHydrogen(Player worker,SurfaceOutlet[] known)
        {
            if (Job!=null || !Scoped || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            var f=worker.factory;
            var survey=new FactorySurvey(f);
            survey.Read(GameMain.history.miningSpeedScale);
            var map=new SurfaceSupply(worker.planetData,GameMain.history,known);
            // The output of a full tank may still be rated as a working
            // source even while a blocked refinery cannot add another unit.
            var tails=survey.TankTails.Concat(FactoryStock.In(f))
                .Where(o=>o.ItemId==1120 && FactoryStock.Generation(f,o.EntityId)>0 &&
                    o.PressuredTank(f)).GroupBy(o=>o.EntityId)
                .Select(g=>g.OrderByDescending(o=>o.PerMinute).First()).OrderByDescending(o=>o.Stored(f)).ToArray();
            if (nowForRelief<=GameMain.gameTick)
            {
                Debug.Log("DSP Layout Planner site search: overflow survey tick="+GameMain.gameTick+
                    " open="+string.Join(",",tails.Select(o=>o.EntityId+"@"+o.Stored(f)).ToArray()));
                nowForRelief=GameMain.gameTick+36000;
            }
            foreach (var tail in tails)
            {
                Box=map.ExtendSibling(worker,tail,known) ?? map.TurnToTank(worker,tail,known);
                if (Box==null) continue;
                Box.Phase=Phase;
                Box.CommissioningPower=true;
                item=1120;
                forecastProject=researchComponent=researchWork=false;
                Debug.Log("DSP Layout Planner site search: hydrogen overflow tick="+GameMain.gameTick+
                    " tail="+tail.EntityId+" stock="+tail.Stored(f));
                return true;
            }
            return false;
        }

        private long nextTankReview;
        private readonly Review tankReview=new Review();
        internal bool RefineryDue
        {
            get
            {
                return GameMain.gameTick>=nextTankReview && Job==null && Scoped &&
                    GameMain.history.TechUnlocked(1111) && AutomationActor.Current.factory.factoryStorage.tankCursor>1;
            }
        }
        private bool oilPlanning;
        internal bool ExtendRefinery(Player worker,SurfaceOutlet[] known)
        {
            return ReviewRefinery(worker,known,null);
        }

        private IEnumerable<AutoBuilder> SurplusOil(Player worker,SurfaceOutlet[] known,ProductionChain concurrent,
            FactorySurvey.OilBank[] banks)
        {
            var power=new SurfacePower(worker.planetData,GameMain.history,0,false,
                new SurfacePower.FuelLine { Plant=LDB.items.Select(2204),Fuel=LDB.items.Select(1114) }) { Phase=Phase };
            foreach (var bank in banks)
            foreach (var offer in SurfaceSupply.ForLink(worker.planetData,bank.End,false).OilLane(power,Phase,bank,known,null))
            {
                if (offer==null) { yield return null; continue; }
                var job=offer.Start();
                if (concurrent==null || concurrent.LeavesRoomFor(job)) { yield return job; yield break; }
                job.Dispose();
            }
        }

        internal bool ReviewRefinery(Player worker,SurfaceOutlet[] known,ProductionChain concurrent)
        {
            long now=GameMain.gameTick;
            if (Job!=null || !Scoped || now<nextTankReview || !GameMain.history.TechUnlocked(1111) ||
                worker.factory.factoryStorage.tankCursor<=1 || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            nextTankReview=now+1800;
            var banks=FactoryStock.OilOrders(worker.factory,null);
            if (banks.Length>0)
            {
                pendingPlan=new MallStock.Search(SurplusOil(worker,known,concurrent,banks),8);
                oilPlanning=true;
                item=2204;
                forecastProject=researchComponent=researchWork=false;
                return true;
            }
            if(!tankReview.Due(worker.factory,known,true)) return false;
            var survey=new FactorySurvey(worker.factory);
            survey.Read(GameMain.history.miningSpeedScale);
            foreach (var tail in survey.TankTails.OrderByDescending(o=>o.ItemId==1114))
            {
                var supply=new SurfaceSupply(worker.planetData,GameMain.history,known);
                Box=supply.ExtendSibling(worker,tail,known);
                Debug.Log("DSP Layout Planner site search: refinery tank tick="+now+" item="+tail.ItemId+" tail="+tail.EntityId+
                    " tails="+survey.TankTails.Count+" placed="+(Box!=null));
                if (Box==null) continue;
                Box.Phase=Phase;
                Box.CommissioningPower=true; // One tank to restore the coupled fuel stream.
                item=tail.ItemId;
                forecastProject=researchComponent=researchWork=false;
                tankReview.Reset();
                return true;
            }
            tankReview.Refuse("refinery");
            return false;
        }

        internal bool NextStarterLine(int stage, SurfaceOutlet[] known)
        {
            return SelectNext(stage, known, true);
        }

        internal bool NextResearchPart(TechProto tech, SurfaceOutlet[] known, Func<int, long> shortfall)
        {
            if (tech.IsLabTech || tech.Items == null || !GameMain.history.TechUnlocked(BootstrapPolicy.BasicAssembling)) return false;
            var factory = AutomationActor.Current.factory;
            var supplied = MallStock.Supplied(factory).Select(b => b.Item).ToLookup(id => id);
            if (!supplied.Contains(2001)) return false;
            foreach (int id in tech.Items.Where(id => shortfall(id) > 0 && !supplied.Contains(id)).Distinct()
                .OrderByDescending(id => Available(id, known, factory) > 0).ThenByDescending(shortfall))
            {
                var proto = LDB.items.Select(id);
                var recipe = proto == null ? null : proto.maincraft;
                if (recipe == null || !LayoutPlanner.HasMaterialStreams(recipe) || !GameMain.history.RecipeUnlocked(recipe.ID)) continue;
                if (SelectNext(tech.ID, known, false, id, 0, true)) return true;
            }
            return false;
        }

        private Dictionary<int, double> ResearchInputs(int product, double addition, SurfaceOutlet[] known,
            PlanetFactory factory, ILookup<int, RecipeProto> options, Dictionary<int,double> priorities)
        {
            return PlanResearchInputs(product,addition,known,factory,options,priorities,false);
        }

        internal void PriceLaunch(LaunchContext order,SurfaceOutlet[] known,double installedR,double installedE,bool afterResearch)
        {
            launchRoots.Clear(); launchLots.Clear(); launchDebit.Clear(); FusionBurn=0;
            if (order==null || !order.Scale || !Scoped) return;
            var d=order.ReadLaunchDemand();
            var worker=AutomationActor.Current;
            var f=worker.factory;
            foreach (int product in new[]{1503,1501})
            {
                bool rocket=product==1503;
                if (!rocket && order.Layer!=null && !d.Trusted) continue;
                var p=LDB.items.Select(product);
                if (p==null || p.maincraft==null || !GameMain.history.ItemUnlocked(product) ||
                    !GameMain.history.RecipeUnlocked(p.maincraft.ID)) continue;
                double goal=order.Rate(rocket ? 2312 : 2311);
                long held=worker.package.GetItemCount(product)+MallStock.OwnedReserves(f,product)
                    .Sum(b=>(long)MallStock.LivePickupCount(f,b));
                long need=(rocket ? d.PlanSP-d.LoadedR : d.PlanCP-d.Free-d.LoadedE)-held;
                if (need<=0) continue;
                long buffer=(long)Math.Ceiling(goal*PlanningMinutes);
                long lot=Math.Min(need,Math.Max(0,buffer-(afterResearch ? 0 : held)));
                if (lot==0) continue;
                var streams=known.Where(o=>o.SelfFed && !o.Finite).GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
                double spare=Math.Max(Available(product,streams,f),MallStock.In(f).Where(b=>b.Item==product)
                    .GroupBy(b=>b.Entity).Sum(g=>Math.Max(0,g.First().SpareExport(FactoryStock.RefillRate(f,g.Key)))));
                double direct=Math.Max(0,goal-(rocket ? installedR : installedE));
                launchDebit[product]=Math.Min(direct,spare);
                double gap=direct-spare;
                if (gap>.0001) { launchRoots[product]=gap; launchLots[product]=lot; }
            }
            if (!GameMain.history.ItemUnlocked(ThermalFuelBudget.FusionPlant)) return;
            // Reprice the non-rocket fuel loop from the same base on every
            // iteration. Never credit a projected generator as installed power.
            double rods;
            if (QuoteLaunchPower(order,f,known,out rods) && rods>0)
            {
                FusionBurn=rods;
                double spare=PlantOutput(f);
                launchDebit[1802]=Math.Min(rods,spare);
                double gap=rods-spare;
                if (gap>.0001)
                { launchRoots[1802]=gap; launchLots[1802]=(long)Math.Ceiling(gap*PlanningMinutes); }
            }
        }

        internal static double CommissionLoad(int silos,int ejectors,double siloDraw,double ejectorDraw,
            int sorters,double sorterDraw,double factories,double extraction,int stations,double charge)
        {
            return Math.Max(0,silos)*siloDraw+Math.Max(0,ejectors)*ejectorDraw+
                Math.Max(0,sorters)*sorterDraw+factories+extraction+Math.Max(0,stations)*charge;
        }

        private static double PlantOutput(PlanetFactory f)
        {
            return MallStock.In(f).Where(b=>b.Item==1802 && FactoryStock.PowerRods(f,b.Entity))
                .GroupBy(b=>b.Entity).Sum(g=>FactoryStock.RefillRate(f,g.Key));
        }

        // The raw signed headroom is also used by the diagnostic
        // contract. Only prospective orders owe the construction reserve.
        private static double LaunchMargin(LaunchContext order,PlanetFactory f)
        {
            return BankMargin(order,f,false);
        }

        private static double BankMargin(LaunchContext order,PlanetFactory f,bool reserve)
        {
            var grids=new HashSet<int>();
            var power=f.powerSystem;
            foreach (var x in order.Receipts.Values)
            {
                if (!order.Valid(x.Entity,x.Type)) continue;
                int id=f.entityPool[x.Entity].powerConId;
                if (id<=0 || id>=power.consumerCursor || power.consumerPool[id].entityId!=x.Entity) return 0;
                grids.Add(power.consumerPool[id].networkId);
            }
            // A proposed but unconnected bank has no proven spare generation.
            // Never spend the headroom of a remote fusion district.
            if (grids.Count==0 && reserve && order.Scale)
            {
                int candidate=Enumerable.Range(1,Math.Max(0,power.netCursor-1))
                    .Where(i=>power.netPool[i]!=null && power.netPool[i].id==i &&
                        power.netPool[i].consumers!=null && power.netPool[i].generators!=null &&
                        power.netPool[i].consumers.Any(c=>c>0 && c<power.consumerCursor &&
                        power.consumerPool[c].id==c && FactoryStock.Generation(f,power.consumerPool[c].entityId)>0))
                    .OrderByDescending(i=>SurfacePower.Design(f,power.netPool[i])).FirstOrDefault();
                if (candidate>0) grids.Add(candidate);
            }
            if (grids.Count!=1) return 0;
            int grid=grids.First();
            if (grid<=0 || grid>=power.netCursor) return 0;
            var net=power.netPool[grid];
            if (net==null || net.id!=grid || net.generators==null || net.consumers==null) return 0;
            if (!reserve) return SurfacePower.Firm(f,net)-SurfacePower.Design(f,net);
            var owner=RemoteIndustry.Current;
            long pending=owner!=null && owner.Scaling && owner.Campaign.Local(f) ? owner.Campaign.ReservedDraw(grid) : 0;
            return SurfacePower.Firm(f,net)-PhaseADecisions.GridQuote.Required(SurfacePower.Design(f,net)+pending);
        }

        // The legacy query has no explicit launch order.
        private bool FusionQuote(PlanetFactory f,SurfaceOutlet[] sources,out double rods)
        {
            var owner=RemoteIndustry.Current;
            return QuoteLaunchPower(owner==null ? null : owner.Launch,f,sources,out rods);
        }

        private bool QuoteLaunchPower(LaunchContext order,PlanetFactory f,SurfaceOutlet[] sources,out double rods)
        {
            rods=0;
            var plant=LDB.items.Select(ThermalFuelBudget.FusionPlant).prefabDesc;
            var fuel=LDB.items.Select(1802);
            double burn=ThermalFuelBudget.FullLoad(plant.useFuelPerTick,fuel.HeatValue);
            if (burn<=0 || plant.genEnergyPerTick<=0 || !GameMain.history.RecipeUnlocked(fuel.maincraft.ID)) return false;
            var power=f.powerSystem;
            double existing=0,margin=0;
            int silos=0,ejectors=0;
            if (order!=null && order.Home!=null && order.Home.factory==f)
            {
                margin=BankMargin(order,f,true);
                var need=order.ReadLaunchDemand();
                if (need.PlanSP>need.LoadedR) silos=Math.Max(0,order.Target(2312)-order.Installed(2312));
                if (need.Trusted && need.PlanCP>need.LoadedE+need.Free)
                    ejectors=Math.Max(0,order.Target(2311)-order.Installed(2311));
            }
            var supply=new SurfaceSupply(f.planet,GameMain.history,sources);
            var station=LDB.items.Select(StationSupply.StationItem).prefabDesc;
            double sorter=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null && p.prefabDesc.isInserter &&
                GameMain.history.ItemUnlocked(p.ID)).Select(p=>(double)p.prefabDesc.workEnergyPerTick).DefaultIfEmpty(0).Max();
            for (int i=1;i<power.genCursor;i++)
            {
                var g=power.genPool[i];
                if (g.id!=i || g.entityId<=0 || g.entityId>=f.entityCursor ||
                    f.entityPool[g.entityId].protoId!=ThermalFuelBudget.FusionPlant ||
                    g.networkId<=0 || g.networkId>=power.netCursor) continue;
                var net=power.netPool[g.networkId];
                if (net==null || net.id!=g.networkId || net.generators==null || net.consumers==null) continue;
                existing+=ThermalFuelBudget.FullLoad(g.useFuelPerTick,fuel.HeatValue);
            }
            var opts=LDB.recipes.dataArray.Where(r=>r!=null && GameMain.history.RecipeUnlocked(r.ID) &&
                LayoutPlanner.HasMaterialStreams(r)).SelectMany(r=>r.Results.Select(id=>new {id,r})).ToLookup(t=>t.id,t=>t.r);
            var machines=LDB.items.dataArray.Where(t=>t!=null && t.prefabDesc!=null &&
                (t.prefabDesc.isAssembler || t.prefabDesc.isLab) && GameMain.history.ItemUnlocked(t.ID)).ToArray();
            var paid=new Dictionary<int,double>(MatrixExpansion);
            var beforeDebit=new Dictionary<int,double>(launchDebit);
            var beforeInputs=studyInputs.ToArray();
            try
            {
                Func<double,Tuple<int,double,double>> price=estimate=>{
                    MatrixExpansion.Clear();
                    foreach (var entry in paid) MatrixExpansion[entry.Key]=entry.Value;
                    foreach (var root in launchRoots) MatrixExpansion[root.Key]=root.Value;
                    double spare=PlantOutput(f);
                    // Rocket r41 and plant r41 use physically distinct warehouses.
                    // Do not debit the rocket outlet by the generation budget.
                    if (estimate>spare) MatrixExpansion[1802]=estimate-spare;
                    var first=MatrixExpansion.OrderBy(e=>e.Key).FirstOrDefault();
                    var rows=PlanResearchInputs(first.Key,first.Value,sources,f,opts,new Dictionary<int,double>(),true);
                    double work=0, extraction=0;
                    int arms=silos+ejectors, stations=0;
                    foreach (var row in rows)
                    {
                        var miner=supply.ExtractorFor(row.Key);
                        if (miner!=null)
                        {
                            double outputRate=supply.RawCapacity(row.Key,(long)Math.Ceiling(row.Value*PlanningMinutes));
                            extraction+=Math.Max(1,Math.Ceiling(row.Value/Math.Max(1,outputRate)))*miner.prefabDesc.workEnergyPerTick;
                            continue;
                        }
                        if ((row.Key==1003 || row.Key==1004 || row.Key==1120 || row.Key==1121) &&
                            GameMain.history.ItemUnlocked(StationSupply.StationItem) &&
                            (RemoteIndustry.Current==null || !RemoteIndustry.Current.Standing(f.planet,row.Key).Any()))
                            stations++;
                        var recipe=opts[row.Key].FirstOrDefault(r=>r==LDB.items.Select(row.Key).maincraft) ?? opts[row.Key].FirstOrDefault();
                        if (recipe==null) continue;
                        var machine=machines.FirstOrDefault(m=>LayoutPlanner.Supports(m,recipe));
                        if (machine==null) continue;
                        double output=LayoutPlanner.CyclesPerMinute(machine,recipe)*recipe.ResultCounts[Array.IndexOf(recipe.Results,row.Key)];
                        if (!(output>0)) return null;
                        int count=ResearchSupply.Floors(row.Value,output,.8);
                        work+=count*(double)machine.prefabDesc.workEnergyPerTick;
                        arms+=count*(recipe.Items.Length+recipe.Results.Length);
                    }
                    double draw=CommissionLoad(silos,ejectors,LDB.items.Select(2312).prefabDesc.workEnergyPerTick,
                        LDB.items.Select(2311).prefabDesc.workEnergyPerTick,arms,sorter,work,extraction,stations,station.workEnergyPerTick);
                    if (plant.genEnergyPerTick<=1.2*sorter) return null;
                    int generators=Math.Max(0,(int)Math.Ceiling((1.2*draw+1-margin)/(plant.genEnergyPerTick-1.2*sorter)));
                    draw=Math.Ceiling(1.2*(draw+generators*sorter));
                    return Tuple.Create(generators,existing+generators*burn,margin+generators*(double)plant.genEnergyPerTick-draw);
                };
                if (SphereSchedule.SolveFuel(existing,price,out rods)) return true;
                // A step in the assembler or receiver count can make the
                // fixed point miss its eight-step window. Bound the scan by
                // delivered deuterium. An unpriced order remains unfunded.
                var owner=RemoteIndustry.Current;
                if (owner==null || !owner.ScalingSupply) return false;
                var gas=FactoryStock.Freight(f);
                double freeD=Math.Max(0,Math.Min(gas.Assigned(1121),gas.SourceRate(1121))-
                    (owner.Workload==null ? 0 : owner.Workload.Deuterium));
                int limit=(int)Math.Min(64,Math.Floor(freeD/(10*burn)));
                for (int count=1;count<=limit;count++)
                {
                    double bid=existing+count*burn;
                    var step=price(bid);
                    if (step==null || step.Item1>count || step.Item3<=0) continue;
                    rods=bid;
                    return true;
                }
                return false;
            }
            finally
            {
                MatrixExpansion.Clear();
                foreach (var entry in paid) MatrixExpansion[entry.Key]=entry.Value;
                launchDebit.Clear();
                foreach (var entry in beforeDebit) launchDebit[entry.Key]=entry.Value;
                studyInputs.Clear();
                foreach (var entry in beforeInputs) studyInputs[entry.Key]=entry.Value;
            }
        }

        internal bool NextLaunchLine(int stage,SurfaceOutlet[] known,double window)
        {
            if (!Scoped || Job!=null || launchRoots.Count==0 || KitDue()) return false;
            var first=launchRoots.OrderByDescending(e=>e.Value/Math.Max(1,Available(e.Key,known,AutomationActor.Current.factory)))
                .ThenBy(e=>e.Key).ToArray();
            var previous=new Dictionary<int,double>(MatrixExpansion);
            try
            {
                foreach (var root in launchRoots) MatrixExpansion[root.Key]=root.Value;
                foreach (var option in first)
                {
                    if (option.Key==1802 && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply)
                    {
                        if (TryFusionSupply(AutomationActor.Current,known,0,0)) return true;
                        continue;
                    }
                    var recipe=LDB.items.Select(option.Key).maincraft;
                    if (recipe==null) continue;
                    double bid=option.Value;
                    // A paid reader window may fit a single launch supply row
                    // long before it can fit the entire fleet's ammunition bill.
                    bool opening=stage==DysonForecast.StressTech && GameMain.history.dysonNodeLatitude>=15 &&
                        (option.Key==1501 || option.Key==1503);
                    while (opening && bid>1 && EstimateSetup(recipe,option.Key,bid)>=window)
                        bid=Math.Max(1,bid/2);
                    if (EstimateSetup(recipe,option.Key,bid)>=window) continue;
                    MatrixExpansion[option.Key]=bid;
                    if (NextForResearchShortfall(stage,known,option.Key,bid,new HashSet<int>()))
                    {
                        if (opening) UnityEngine.Debug.Log("DSP Layout Planner site search: launch line tick="+
                            GameMain.gameTick+" product="+option.Key+" bid="+bid+" goal="+option.Value+" window="+window);
                        return true;
                    }
                    MatrixExpansion[option.Key]=option.Value;
                }
                return false;
            }
            finally
            {
                MatrixExpansion.Clear();
                foreach (var root in previous) MatrixExpansion[root.Key]=root.Value;
            }
        }

        private Dictionary<int,double> PlanResearchInputs(int product,double addition,SurfaceOutlet[] known,
            PlanetFactory factory,ILookup<int,RecipeProto> options,Dictionary<int,double> priorities,bool sustained)
        {
            var result = new Dictionary<int, double>();
            studyInputs.Clear();
            if (product <= 0 || addition <= 0) return result;
            // A direct gap is already net of its own supply. The recursive
            // ledger below contains child deficits only, in either root order.
            var direct=new Dictionary<int,double> { {product,addition} };
            var indirect=studyInputs[product]=new HashSet<int>();
            var supplied = MallStock.Supplied(factory).ToLookup(b => b.Item);
            var required = new Dictionary<int, double>();
            var coverage=new Dictionary<int,double>();
            var current=studyConsumption.Where(p=>p.Key==product || MatrixExpansion.ContainsKey(product) &&
                MatrixExpansion.ContainsKey(p.Key) && MatrixExpansion[p.Key]>0).Select(p=>p.Value).ToArray();
            var path = new HashSet<int>();
            var selected = new Dictionary<int,RecipeProto>();
            Func<int,RecipeProto> recipeFor = id => {
                RecipeProto recipe;
                if (!selected.TryGetValue(id, out recipe))
                {
                    var proto = LDB.items.Select(id);
                    bool paidLaunch=sustained && launchRoots.Count>0;
                    selected[id] = recipe = proto == null ? null :
                        options[id].Where(r=>!paidLaunch || r.ID!=32)
                            .OrderByDescending(r=>paidLaunch && (r.ID==31 || r.ID==40))
                            .ThenByDescending(r=>r==proto.maincraft).ThenBy(r=>r.ID).FirstOrDefault() ??
                            (paidLaunch && proto.maincraft!=null && proto.maincraft.ID==32 ? null : proto.maincraft);
                }
                return recipe;
            };
            Action<int, double> inputs = null;
            inputs = (id, rateNeeded) =>
            {
                if (!path.Add(id)) return;
                var recipe = recipeFor(id);
                int output = recipe == null || !LayoutPlanner.HasMaterialStreams(recipe) ? -1 : Array.IndexOf(recipe.Results, id);
                if (output >= 0)
                    for (int i = 0; i < recipe.Items.Length; i++)
                    {
                        int material = recipe.Items[i];
                        if (path.Contains(material)) continue;
                        double previous;
                        required.TryGetValue(material, out previous);
                        double need = required[material] = previous + rateNeeded * recipe.ItemCounts[i] / recipe.ResultCounts[output];
                        double available;
                        if(!coverage.TryGetValue(material,out available))
                        {
                            var streams=sustained && (Continuous.Count>0 || launchRoots.Count>0) ? known.Where(o=>o.SelfFed && !o.Finite)
                                .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray() : known;
                            available = Math.Max(Available(material, streams, factory), supplied[material]
                            .Where(b=>material!=1802 || FactoryStock.RodSource(factory,b.Entity,false)).Sum(b =>
                                b.SpareExport(FactoryStock.RefillRate(factory, b.Entity))));
                            // Net the shared order over the same time bucket as a
                            // new line. A depot and its inlet can be the same supply.
                        if(AutomationActor.IsCompanion && !sustained)
                            {
                                long due;
                                milestoneConsumption.TryGetValue(material,out due);
                                foreach(var bill in current)
                                {
                                    long share;
                                    if(bill.TryGetValue(material,out share)) due=Math.Max(0,due-share);
                                }
                                long units=Math.Max(0L,MallStock.CollectableCount(factory,material)-due);
                                available=Math.Max(available,units/PlanningMinutes);
                            }
                            double used;
                            if (sustained && material!=1802 && launchDebit.TryGetValue(material,out used))
                                available=Math.Max(0,available-used);
                            coverage.Add(material,available);
                        }
                        indirect.Add(material);
                        double deficit = need - available, before;
                        result.TryGetValue(material, out before);
                        if (deficit <= before + 0.0001) continue;

                        result[material] = deficit;
                        if (AutomationActor.IsCompanion)
                        {
                            var supplier = recipeFor(material);
                            if (supplier != null)
                            {
                                double score = LearnedPatterns.Factory.ShortagePriority(supplier.ID, recipe.ID, material, need, available);
                                double earlier;
                                priorities.TryGetValue(material, out earlier);
                                if (score > earlier) priorities[material] = score;
                            }
                        }
                        inputs(material, deficit - before);
                    }
                path.Remove(id);
            };
            inputs(product, addition);
            // Reuse the same material ledger for all simultaneous shortages. Two
            // colors drawing iron cannot each claim the same remaining smelter output.
            if (MatrixExpansion.ContainsKey(product))
                foreach (var other in MatrixExpansion.Where(p=>p.Key!=product && p.Value>0).OrderBy(p=>p.Key))
                {
                    direct[other.Key]=other.Value;
                    indirect=studyInputs[other.Key]=new HashSet<int>();
                    inputs(other.Key,other.Value);
                }
            foreach (var root in direct)
            {
                double child;
                result.TryGetValue(root.Key,out child);
                result[root.Key]=JointRate(root.Value,child);
            }
            return result;
        }

        private void Defer(int product, string reason, SiteConflict conflict=null, SiteFailure diagnostic=null)
        {
            var factory = AutomationActor.Current.factory;
            deferred.Add(product);
            retries[product] = new Retry { Tick = GameMain.gameTick + 7200, Removals=GroundNews.Removals(factory),
                Recipes = GameMain.history.recipeUnlocked.Count,
                Evidence=Scoped && diagnostic!=null && conflict==null ? new SiteConflict.Evidence(factory,diagnostic,null) : null,
                Conflict=conflict, Reason = LayoutPlanner.ItemName(product) + " · " + reason };
        }

        private void RecheckDeferred(PlanetFactory factory, GameHistoryData history)
        {
            long now = GameMain.gameTick;
            bool changed = false;
            foreach (var pair in retries.ToArray())
            {
                var retry = pair.Value;
                if (retry.Evidence!=null && !retry.Evidence.Changed(factory)) continue;
                if (retry.Conflict!=null)
                {
                    if(!retry.Conflict.Due(factory)) continue;
                }
                else if (retry.Evidence==null && now < retry.Tick && (now < retry.Tick - 6600 ||
                    retry.Removals==GroundNews.Removals(factory) && retry.Recipes == history.recipeUnlocked.Count)) continue;
                if (Scoped && (retry.Evidence!=null || retry.Conflict!=null)) limits.Remove(pair.Key);
                deferred.Remove(pair.Key);
                retries.Remove(pair.Key);
                changed = true;
            }
            if (changed) triedFreight.Clear();
        }

        private bool SelectNext(int stage, SurfaceOutlet[] known, bool starterOnly, int nextMatrix = 0, double matrixRate = 0,
            bool researchPart = false, bool duringResearch = false, HashSet<int> buildShortages = null)
        {
            if (Job != null) return true;
            // Give the campaign scheduler its paid rows back before opening
            // another background forecast. Keep explicit construction shortages.
            if (Scoped && stage==DysonForecast.StressTech && duringResearch && !researchPart &&
                (buildShortages==null || buildShortages.Count==0) && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.ScalingSupply && (RemoteIndustry.Current.CollectorParked ||
                heldRows[0]!=null || heldRows[1]!=null)) return false;
            if (Scoped && stage==1124 && duringResearch && !researchPart && buildShortages==null &&
                nextMatrix==6002 && Phase.Controller!=null && Phase.Controller.RedRunway()) return false;
            if(!PlayerStock.Measured(AutomationActor.Current.factory)) return false;
            // A previous survey's blocker cannot describe a new technology, site or job.
            failure = null;
            GameHistoryData history = GameMain.history;
            researchWork = duringResearch;
            forecastProject = duringResearch && buildShortages==null;
            researchComponent = researchPart;
            researchGoal = duringResearch ? nextMatrix : 0;
            studyInputs.Clear();

            if (technology != stage)
            {
                technology = stage;
                completedThisStage.Clear();
                deferred.Clear();
                retries.Clear();
                limits.Clear();
                triedFreight.Clear();
                milestoneDemand.Clear();
                milestoneConsumption.Clear();
                studyConsumption.Clear();
                milestoneTechs = new TechProto[0];
                phaseHashes = -1;
            }
            if (unlockOrder != null && stage > 0 && !history.TechUnlocked(stage))
            {
                var active = LDB.techs.Select(stage);
                var state = history.TechState(stage);
                if (active != null && (phaseHashes != state.hashUploaded || phaseLevel != state.curLevel))
                {
                    var phase = new DysonForecast();
                    milestoneDemand = phase.ThroughNextUnlock(active, unlockOrder, demand);
                    milestoneConsumption = phase.ScheduledConsumption;
                    studyConsumption=phase.StudyConsumption;
                    milestoneTechs = phase.GetResearchOrder();
                    phaseHashes = state.hashUploaded;
                    phaseLevel = state.curLevel;
                }
            }
            bool firstMagnet = !history.TechUnlocked(1201);
            if (!history.TechUnlocked(1601)) { failure = "채굴 설비 해금 대기"; return false; }
            Player player = AutomationActor.Current;
            if(!starterOnly && !researchPart && buildShortages==null &&
                (ConversionConnected>0 && TryFusionSupply(player,known,0,0) || TryDistrict(player,known))) return true;
            // Preserve the one starter belt feed used to install the first
            // science line. Forecast and mall projects can spend the kit later.
            bool openingBlue=Scoped && BootstrapPolicy.OpeningBlue(history);
            if (openingBlue && !starterOnly && nextMatrix!=6001) return false;
            if (!starterOnly && !researchPart && buildShortages == null && history.ItemUnlocked(ThermalFuelBudget.Plant) &&
                (nextMatrix == 0 || Available(nextMatrix, known, player.factory) > 0) &&
                GameMain.gameTick >= nextFuelUpgrade)
            {
                nextFuelUpgrade = GameMain.gameTick + 1800;
                fuelUpgrade = ThermalRetrofit.Plan(player, known);
                if (fuelUpgrade != null) { item = ThermalFuelBudget.Plant; return true; }
            }
            if (retries.Count>0) RecheckDeferred(player.factory, history);
            bool storageReady = history.ItemUnlocked(2101);
            var storage = MallStock.In(player.factory).ToLookup(b => b.Item);
            var boxes = storageReady ? new HashSet<int>(MallStock.Supplied(player.factory).Where(b => b.Exports == 0).Select(b => b.Item)) : new HashSet<int>();
            var opening=BootstrapPolicy.Start(player.factory);
            if (AutomationActor.IsCompanion && !opening.Compact && !firstMagnet && storageReady && !researchPart &&
                player.planetData.galaxy!=null && player.planetData.id==player.planetData.galaxy.birthPlanetId &&
                GameMain.gameTick>=opening.NextBridge && !StationSupply.HasOwnedHub(player.planetData) && CanStartWorkshop(history))
            {
                Vector3 ironSide,copperSide;
                if (opening.NeedBelts && opening.Spread && BootstrapPolicy.Running(player.factory,2001))
                    opening.NeedBelts=false;
                if (BootstrapPolicy.Separate(player.factory,player.mecha.buildArea-2,out ironSide,out copperSide))
                {
                    opening.Spread=true;
                    if (BootstrapPolicy.Running(player.factory,2001) || !opening.WaitForBelts())
                    {
                        opening.NextBridge=GameMain.gameTick+18000;
                        opening.NeedBelts=false;
                        Box=new AutoBuilder(ironSide,copperSide,known) { Phase=Phase };
                        item=1104; rate=0;
                        return true;
                    }
                }
            }
            int starter = 0;
            if (history.TechUnlocked(1401) && (built.Contains(1001) ||
                storage[1001].Any(box => FactoryStock.BoxRate(player.factory, box.Entity) > 0)))
            {
                // Commission a line for each recurring construction bottleneck before spending
                // the same belts, sorters and turbines on additional raw-material depots.
                var order = firstMagnet ? new[] { BootstrapPolicy.Magnet } : new[] { BootstrapPolicy.Magnet, 2001 };
                starter = order.FirstOrDefault(id => !boxes.Contains(id) && !built.Contains(id) && !deferred.Contains(id) &&
                    !PlayerStock.Stands(player.factory,id,0));
                if(!firstMagnet && starter==0 && !researchPart && nextMatrix==0 && buildShortages==null &&
                    !(opening.Spread && opening.NeedBelts && GameMain.gameTick>=opening.NextWorkshop &&
                        GameMain.gameTick<opening.BeltUntil && !StationSupply.HasOwnedHub(player.planetData)) &&
                    NextSupplier(known)) return true;
                if (starter == 2001 && !deferred.Contains(ThermalFuelBudget.Coal) &&
                    !ReactorFuel.Types().Any(f => boxes.Contains(f.ID)) &&
                    player.factory.veinPool != null && player.factory.veinPool.Take(player.factory.veinCursor).Any(v => v.id > 0 && v.amount > 0 && v.productId == ThermalFuelBudget.Coal))
                {
                    double energy = AutoBuilder.FuelReserve(player.mecha) +
                        ReactorFuel.Types().Sum(f => (double)f.HeatValue * player.package.GetItemCount(f.ID));
                    if (energy < AutoBuilder.FuelTripTarget(AutoBuilder.FuelTarget(player.mecha)))
                        starter = ThermalFuelBudget.Coal;
                }
            }
            // After a reach failure, an existing distant gear line need not
            // prevent the compact workshop from using one local iron depot.
            bool beltRequest=AutomationActor.IsCompanion && !firstMagnet && storageReady && !researchPart &&
                (starter==0 || starter==2001) && opening.NeedBelts &&
                (!opening.Spread || GameMain.gameTick>=opening.NextWorkshop && GameMain.gameTick<opening.BeltUntil) &&
                !StationSupply.HasOwnedHub(player.planetData) && CanStartWorkshop(history) &&
                (opening.Spread ? !BootstrapPolicy.Running(player.factory,2001) :
                    !MallStock.Supplied(player.factory).Any(b=>b.Item==2001) &&
                    !known.Any(o=>o.ItemId==2001 && o.SelfFed && !o.Finite && o.PerMinute>0));
            if (beltRequest)
            {
                if (opening.Spread) opening.NextWorkshop=GameMain.gameTick+18000;
                else opening.NeedBelts=false;
                opening.WorkshopTried=true;
                starter=2001;
            }
            if (starterOnly && starter == 0) return false;
            bool firstPlates=false;
            if (beltRequest || AutomationActor.IsCompanion && starter==2001 && !triedJointWorkshop && storageReady && !researchPart &&
                !duringResearch && buildShortages==null && !built.Contains(1201) && !storage.Contains(1201) &&
                !storage.Contains(2001) && !known.Any(o=>(o.ItemId==1201 || o.ItemId==2001) && o.SelfFed && !o.Finite) &&
                CanStartWorkshop(history))
            {
                if (!built.Contains(1101) && !deferred.Contains(1101) && !storage.Contains(1101) &&
                    !known.Any(o=>o.ItemId==1101 && o.SelfFed && !o.Finite))
                {
                    starter=1101;
                    firstPlates=true;
                }
                else
                {
                    var iron=storage[1101].Where(b=>b.Exports==0 && FactoryStock.BoxRate(player.factory,b.Entity)>30 &&
                        !FactoryStock.Foreign(player.factory,b.Entity) && (!beltRequest || !opening.Spread ||
                            FactoryStock.RefillRate(player.factory,b.Entity)>30 && !b.FeedsAnotherLine(player.factory)))
                        .OrderBy(b=>(player.factory.entityPool[b.Entity].pos-player.position).sqrMagnitude).Take(3).ToArray();
                    if (beltRequest && opening.Spread && iron.Length==0)
                        Debug.Log("DSP Layout Planner site search: opening workshop result=wait-iron retry="+opening.NextWorkshop+
                            " until="+opening.BeltUntil+" tick="+GameMain.gameTick);
                    if (iron.Length>0)
                    {
                        triedJointWorkshop=true;
                        if (beltRequest) Debug.Log("DSP Layout Planner site search: opening workshop item=2001 iron="+
                            string.Join("/",iron.Select(b=>b.Entity))+" tick="+GameMain.gameTick);
                        Box=new AutoBuilder(iron,known) { ReserveWorkshopPlates=true, Phase=Phase };
                        item=2001; rate=0;
                        return true;
                    }
                }
            }
            if (researchPart && (starter == BootstrapPolicy.Magnet || starter == ThermalFuelBudget.Coal)) return false;
            if (firstMagnet && starter == 0 && player.package.GetItemCount(2001) >= 2 && player.factory.veinPool != null &&
                player.factory.factorySystem != null && player.factory.factorySystem.minerPool != null)
            {
                var system = player.factory.factorySystem;
                var bare = system.minerPool.Take(system.minerCursor).Where(m => m.id > 0 && m.type == EMinerType.Vein &&
                    m.insertTarget == 0 && m.veins != null && m.veinCount > 0).SelectMany(m => m.veins.Take(m.veinCount))
                    .Where(v => v > 0 && v < player.factory.veinCursor && player.factory.veinPool[v].id == v && player.factory.veinPool[v].amount > 0)
                    .Select(v => player.factory.veinPool[v].productId).Distinct().Where(id => !deferred.Contains(id))
                    .OrderByDescending(id => { long needed; return demand.TryGetValue(id, out needed) ? needed : 0; }).ToArray();
                if (bare.Length != 0)
                {
                    var surface = new SurfaceSupply(player.planetData, history, known);
                    foreach (int ore in bare)
                    {
                        var spur = surface.PlanMiningOutput(ore, LDB.items.Select(ore).StackSize, player.position);
                        if (spur == null) continue;
                        mine = spur; item = ore;
                        Box = new AutoBuilder(spur.Parts, spur.Stand, LayoutPlanner.ItemName(ore) + " 기존 채굴기 출력 벨트 연결",
                            known, 1, buildingFirstMine: true, existingMiner: spur.ExistingMiner);
                        return true;
                    }
                }
            }
            if (!researchPart && buildShortages == null && storageReady && starter == 0 && (nextMatrix == 0 || !duringResearch && deferred.Contains(nextMatrix)))
            {
                foreach (int material in known.Where(o => o.SelfFed && o.PerMinute > 0 &&
                    (o.ItemId == 1101 || o.ItemId == 1104 || LDB.veins.dataArray.Any(v => v != null &&
                        v.MiningItem == o.ItemId && v.ID != (int)EVeinType.Oil)) &&
                    !boxes.Contains(o.ItemId) && !deferred.Contains(o.ItemId) &&
                    (!AutomationActor.IsCompanion || !MallStock.ReservePresent(player.factory,o)) &&
                    FactoryStock.PickupLoad(player.factory, o.EntityId) == 0).Select(o => o.ItemId).Distinct())
                {
                    Box = PlanStorage(player, material, known);
                    if (Box != null) { item = material; rate = 0; return true; }
                    Defer(material, "기존 채굴·제련 출력에서 창고까지 연결할 위치 탐색");
                }
            }
            if (!history.TechUnlocked(1401) || firstMagnet && (built.Contains(BootstrapPolicy.Magnet) ||
                known.Any(o => o.ItemId == BootstrapPolicy.Magnet && o.SelfFed && o.PerMinute > 0)))
            {
                failure = history.TechUnlocked(1401) ? LayoutPlanner.ItemName(BootstrapPolicy.Magnet) + " 공급 확보 · " +
                    LDB.techs.Select(BootstrapPolicy.BasicAssembling).name + " 연구 완료 후 다음 조립 라인 조사" :
                    LDB.techs.Select(1401).name + " 연구 완료 후 제련 라인 조사";
                return false;
            }
            bool canBurnCoal = ThermalFuelBudget.ThermalFuels.Any(boxes.Contains) && history.ItemUnlocked(ThermalFuelBudget.Plant);
            bool powerFeed = canBurnCoal && !SurfacePower.FuelLines(player.factory, new[] { LDB.items.Select(ThermalFuelBudget.Plant) }).Any();
            int powerProject = powerFeed ? ThermalFuelBudget.Coal : 0;
            // The opening installs about ten plants, two at a time. The worker
            // makes a pair by hand in a minute. A workshop of their own took
            // up to an hour of the time before the logistics station.
            bool handPlants=Scoped && AutomationActor.IsCompanion && !history.TechUnlocked(1605);
            if (canBurnCoal && !powerFeed && !handPlants && !boxes.Contains(ThermalFuelBudget.Plant)) powerProject = ThermalFuelBudget.Plant;
            var ores = player.factory.veinPool == null ? new HashSet<int>() : new HashSet<int>(player.factory.veinPool.Take(player.factory.veinCursor).Where(v => v.id > 0 && v.amount > 0 &&
                v.type != EVeinType.Oil).Select(v => v.productId));
            var options = LDB.recipes.dataArray.Where(r => r != null && history.RecipeUnlocked(r.ID) && LayoutPlanner.HasMaterialStreams(r))
                .SelectMany(r => r.Results.Select(output => new { output, recipe = r })).ToLookup(entry => entry.output, entry => entry.recipe);
            var unlocked = options.Select(g => g.Key).Concat(known.Select(o => o.ItemId)).Concat(ores);
            var connected = new Dictionary<int,double>();
            bool launchFlow=launchRoots.ContainsKey(nextMatrix) && MatrixExpansion.ContainsKey(nextMatrix);
            bool continuous=Scoped && storageReady && duringResearch && !researchPart && (Continuous.ContainsKey(nextMatrix) || launchFlow);
            var priorities = duringResearch ? PlanResearchInputs(nextMatrix,matrixRate,known,player.factory,options,connected,
                Scoped && storageReady && matrixRate>0) :
                new Dictionary<int, double>();
            var fuels = ReactorFuel.WorkshopFuels(history).TakeWhile(id => !boxes.Contains(id)).ToArray();
            // Give a missing construction line its first assembler before spending another
            // build trip on a continuously refilling reserve that already supplies a full stack.
            bool missingTools = BootstrapPolicy.Workshop.Any(id => history.ItemUnlocked(id) && !(handPlants && id==ThermalFuelBudget.Plant) &&
                !boxes.Contains(id) && !deferred.Contains(id) && options[id].Any()) ||
                canBurnCoal && !handPlants && !boxes.Contains(ThermalFuelBudget.Plant) && !deferred.Contains(ThermalFuelBudget.Plant);
            // A second Red row can plan its own graphite and hydrogen
            // together. Standalone input bids can leave two incompatible tails.
            bool redFirst=Scoped && duringResearch && nextMatrix==6002 && !history.TechUnlocked(1605) &&
                Phase.RedShortfall()>0;
            var products = priorities.Keys.Concat(BootstrapPolicy.Workshop).Concat(BootstrapPolicy.StarterProducts).Concat(unlocked).Distinct().Where(id => history.ItemUnlocked(id) || ores.Contains(id))
                .Where(id => !openingBlue || id==starter || id==6001 || priorities.ContainsKey(id))
                .Where(id => !handPlants || id!=ThermalFuelBudget.Plant)
                .Where(id => buildShortages == null || priorities.ContainsKey(id) || buildShortages.Contains(id))
                .Where(id => researchPart ? id == nextMatrix : !duringResearch && starter != 0 ? id == starter : !firstMagnet || id == BootstrapPolicy.Magnet)
                .Where(id => (!completedThisStage.Contains(id) || priorities.ContainsKey(id) || id == nextMatrix && matrixRate > 0) && !deferred.Contains(id))
                .Where(id => duringResearch || completedThisStage.Count < 2 || id == nextMatrix || Array.IndexOf(BootstrapPolicy.Workshop, id) >= 0 || fuels.Contains(id) ||
                    canBurnCoal && id == ThermalFuelBudget.Plant)
                .OrderBy(id => redFirst && id==6002 ? -7 : Scoped && id==Phase.BlockedInput ? -6 : continuous && priorities.ContainsKey(id) &&
                    !MatrixExpansion.ContainsKey(id) ? -5 : id == nextMatrix ? -4 : priorities.ContainsKey(id) ? -3 :
                    id == starter ? -2 : id == powerProject ? -1 : BootstrapPolicy.Priority(id, fuels))
                .ThenBy(id => built.Contains(id))
                .ThenByDescending(id => { double score; return connected.TryGetValue(id,out score) ? score : 0; })
                .ThenByDescending(id => { long required; return demand.TryGetValue(id, out required) ? required : 0L; });
            SurfaceSupply existingFeeds = null;
            foreach (int product in products)
            {
                // Don't start a separate hydrogen storage job as propulsion
                // finishes when two working Red lines already have inlets.
                // The titanium trip and Yellow line need the builder next.
                if (Scoped && duringResearch && product==1120 && nextMatrix==6002 &&
                    history.TechUnlocked(1112) && !history.TechUnlocked(1605) &&
                    !MatrixBuffers.HasMatrixLab(player,6003))
                {
                    var sys=player.factory.factorySystem;
                    if (Enumerable.Range(1,sys.labCursor-1).Select(i=>sys.labPool[i])
                        .Where(l=>l.id>0 && !l.researchMode && l.recipeId==18 &&
                            FactoryStock.Generation(player.factory,l.entityId)>0)
                        .Select(l=>LabStack.BaseEntity(player.factory,l.entityId))
                        .Where(id=>id>0).Distinct().Take(2).Count()==2) continue;
                }
                if (Scoped && product>=6001 && product<=6006 && Phase.FlowBlocked(product)) continue;
                double wanted;
                priorities.TryGetValue(product,out wanted);
                if (PlayerStock.Stands(player.factory,product,wanted)) continue;
                // Repair the paid row before bidding another crystal graph.
                if (Scoped && product==1118 && Phase.Controller!=null &&
                    Phase.Controller.ProtectCrystalLine(history.currentTech)) continue;
                if (Scoped && forecastProject && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                    history.currentTech==stage && history.techQueueLength==1)
                {
                    // The paired receivers bid a single continuous r23/r25/r26/r27
                    // graph. Leave its ore discharge and construction slot free
                    // while a second ship or an inlet is being commissioned.
                    if (product==1118 && Phase.Controller!=null && Phase.Controller.YellowDistrict(stage) &&
                        MatrixBuffers.ReceiverStock(player.factory,1004)>0) continue;
                    // Do not launch a second plastic district for a nearly complete
                    // Yellow study when the paid chain can use both live imports.
                    if (product==1118 && (stage==1133 || stage==1312) && Phase.Controller!=null &&
                        Phase.Controller.CampaignStudy(stage) && history.TechUnlocked(1605) &&
                        (stage==1312 || history.TechUnlocked(1132)) && history.RecipeUnlocked(26) &&
                        MatrixBuffers.HasMatrixLab(player,6003) && RemoteIndustry.Current.OreDock(player.factory.planet,1004) &&
                        RemoteIndustry.Current.OreDock(player.factory.planet,1003) &&
                        MatrixBuffers.ReceiverStock(player.factory,1004)>0 &&
                        (stage==1312 || MatrixBuffers.Supplying(player,stage,6003,GameMain.gameTick) ||
                        player.package.GetItemCount(6003)>0 || MallStock.CollectableCount(player.factory,6003)>0) &&
                        FreePlastic(player.factory,known)>=30)
                    {
                        Phase.CrystalBridge=true;
                        continue;
                    }
                    // Let the pooled row buy its own crystal supply. The
                    // installed Yellow lab still gets dry-input deliveries.
                    if (product==1118 && (stage==1125 || stage==1126) && history.TechUnlocked(1312) &&
                        MatrixBuffers.HasMatrixLab(player,6003) && RemoteIndustry.Current.OreDock(player.factory.planet,1004) &&
                        RemoteIndustry.Current.OreDock(player.factory.planet,1003)) continue;
                    if (history.TechUnlocked(1126) && !history.TechUnlocked(1141) && product==1118 &&
                        MatrixBuffers.Supplying(player,stage,6003,GameMain.gameTick)) continue;
                    if ((stage==1512 || stage==1606) && (product==6003 || product==1115 || product==1117) &&
                        MatrixBuffers.Supplying(player,stage,6003,GameMain.gameTick)) continue;
                }
                if (Scoped && duringResearch && (product==6001 || product==6002) && history.TechUnlocked(1605) &&
                    MallStock.CollectableCount(player.factory,product)-FactoryStock.InstallationNeeds(player.factory).Due(product)>=400)
                    continue;
                failure = null;
                try
                {
                    double requested;
                    bool priority = priorities.TryGetValue(product, out requested);
                    if (duringResearch && !launchFlow && (product==1115 || product==1117) &&
                        (MatrixBuffers.PlasticReady(player) || Scoped && MatrixBuffers.StoppedOrganicLine(player)!=null)) continue;
                    // Reserve-driven shortages can arrive before a continuous order is published.
                    bool redRow=Scoped && duringResearch && storageReady && product==6002 && priority &&
                        requested>0 && storage[product].Any(b=>b.Find(player.factory)!=null &&
                            (b.Supplied || b.PickupCount(player.factory)>0 || FactoryStock.RefillRate(player.factory,b.Entity)>0));
                    double measuredGap=redRow ? Phase.RedShortfall() : 0;
                    bool independentRed=measuredGap>0;
                    if (independentRed) requested=Math.Min(requested,measuredGap);



                    long quantity;
                    demand.TryGetValue(product, out quantity);
                    if (Scoped && RemoteIndustry.Current!=null && RemoteIndustry.Current.Launch!=null &&
                        RemoteIndustry.Current.Launch.Scale && (product==2311 || product==2312)) continue;
                    ItemProto proto = LDB.items.Select(product);
                    if (proto == null || proto.StackSize <= 0) continue;
                    RecipeProto recipe = options[product].OrderByDescending(r => r == proto.maincraft).ThenBy(r => r.TimeSpend /
                        (double)r.ResultCounts[Array.IndexOf(r.Results, product)]).FirstOrDefault();
                    if (storage.Contains(product) && !(powerFeed && product == ThermalFuelBudget.Coal))
                    {
                        long nextUnits;
                        milestoneDemand.TryGetValue(product, out nextUnits);
                        bool stockedForConstruction = product != nextMatrix && missingTools && storage[product].Any(box => box.Exports == 0 &&
                            box.PickupCount(player.factory) >= Math.Max(proto.StackSize, nextUnits) && FactoryStock.RefillRate(player.factory, box.Entity) > 0);
                        if (!firstMagnet && (!stockedForConstruction || priority) && ImproveStorage(player, product, recipe, storage[product], known,
                            priority ? requested : product == nextMatrix ? matrixRate : 0, continuous && priority))
                        {
                            if (Job != null) return true;
                            continue;
                        }
                        // After trying spare links, wait for production evidence before adding a Red row.
                        if (redRow && !independentRed) continue;
                        if (!priority && (boxes.Contains(product) || storage[product].Any(b => b.Exports == 0) ||
                            AutomationActor.IsCompanion && product != nextMatrix && product != starter &&
                            storage[product].Any(b=>b.Supplied))) continue;
                    }
                    if (storageReady && !boxes.Contains(product) && known.Any(o => o.ItemId == product && o.SelfFed && o.PerMinute > 0))
                    {
                        Box = PlanStorage(player, product, known);
                        if (Box != null) { item = product; rate = 0; return true; }
                        if (AutomationActor.IsCompanion && !priority && product!=nextMatrix && product!=starter &&
                            known.Any(o=>o.ItemId==product && o.SelfFed && o.PerMinute>0 &&
                                MallStock.ReservePresent(player.factory,o))) continue;
                    }
                    if (recipe == null)
                    {
                        if (!storageReady || !ores.Contains(product)) continue;
                        var extraction = new SurfaceSupply(player.planetData, history, known);
                        var candidate = extraction.PlanBootstrapMine(product, Math.Max(1, proto.StackSize), player.position);
                        if (candidate == null || candidate.Tail == null) { Defer(product, "가동 가능한 광맥과 채굴기 출력 경로 탐색"); continue; }
                        item = product;
                        mine = candidate;
                        Box = new AutoBuilder(mine.Parts, mine.Stand, LayoutPlanner.ItemName(item) + " 전용 채굴·출력 벨트",
                          known, mine.MinimumPower, buildingFirstMine: true, existingMiner: mine.ExistingMiner);
                        Box.ApproachMine(mine);
                        return true;
                    }
                    long stockTarget = storageReady ? MallStock.Target(product) : 0;
                    quantity += stockTarget;
                    if (priority) quantity = Math.Max(quantity, (long)Math.Ceiling(requested * PlanningMinutes));
                    // The first block also needs machines and transport components which are absent from science recipes.
                    int lanes = BootstrapPolicy.StarterProducts.Length;
                    PrefabDesc desc = proto.prefabDesc;
                    if (desc != null && proto.IsEntity)
                        quantity = Math.Max(quantity, desc.isBelt ? lanes * 12 : desc.isInserter ? lanes * 3 : lanes);
                    if (quantity <= 0) continue;
                    double existing = Available(product, known, player.factory);
                    double addition = priority ? Math.Max(1, requested) : product == nextMatrix && matrixRate > 0 ? matrixRate : StageRate(recipe, product, quantity, existing);
                    if (continuous && priority || independentRed)
                    {
                        addition=ContinuousRate(recipe,product,requested,double.MaxValue);
                        if (addition<1) continue;
                    }
                    else if (Scoped && priority && storageReady)
                        addition=Math.Min(addition,StageRate(recipe,product,quantity,existing));
                    if (product == 2001 && starter == product && existing <= 0)
                    {
                        if (existingFeeds == null) existingFeeds = new SurfaceSupply(player.planetData, history, known);
                        addition = FirstBeltRate(recipe, existingFeeds, addition, history);
                    }
                    if (existing <= 0 && storageReady && recipe.Items.Any(boxes.Contains))
                    {
                        if (existingFeeds == null) existingFeeds = new SurfaceSupply(player.planetData, history, known);
                        int outputCount = recipe.ResultCounts[Array.IndexOf(recipe.Results, product)];
                        for (int i = 0; i < recipe.Items.Length; i++)
                        {
                            double feed = existingFeeds.BoxCapacity(recipe.Items[i]);
                            if (feed >= 1) addition = Math.Min(addition, feed * outputCount / recipe.ItemCounts[i]);
                        }
                    }
                    if (firstPlates && product==1101 && !priority)
                        addition=FactoryLoad.OpeningPlates(player,addition);
                    if (addition < 1)
                    {
                        if (priority) Defer(product, "현재 입력·전력·벨트가 최소 생산 라인에 부족합니다.");
                        continue;
                    }
                    double limit;
                    if (limits.TryGetValue(product, out limit)) addition = Math.Min(limit, addition);
                    item = product;
                    rate = addition;
                    while (true)
                    {
                        try
                        {
                            long batch = (long)Math.Min(quantity, Math.Ceiling(rate * PlanningMinutes));
                            if (launchFlow && launchLots.ContainsKey(product) && MatrixExpansion.ContainsKey(product) &&
                                requested<=MatrixExpansion[product]+.0001)
                                batch=Math.Min(batch,launchLots[product]);
                            long immediate;
                            bool reserveOnly = duringResearch && buildShortages == null && !priority && product != nextMatrix &&
                                product != starter && (!milestoneDemand.TryGetValue(product,out immediate) || immediate <= 0);
                            bool ownBox=NeedsOwnBox(product,storage[product]);
                            Chain = launchFlow && (product==1503 || product==1501) ?
                            new ProductionChain(Phase,recipe,product,rate,known,batch,ProductionChain.Purpose.Launch) :
                            new ProductionChain(Phase, recipe, product, rate, known,
                            continuous && priority || independentRed ? batch : Math.Max(batch,stockTarget),
                                new HashSet<int> { product }, unlockedOnly:true, continuous:storageReady || continuous,
                                destination:null, stockFinalProduct: independentRed || ownBox || storageReady && MallStock.NeedsDepot(player.factory, product))
                            { IndependentRed = independentRed, OwnBox = ownBox, ResizeCampaignLine = storageReady, LocalStockSearch = reserveOnly, OptionalStock = Scoped && reserveOnly };
                            if (Scoped && duringResearch && nextMatrix==6002 && !history.TechUnlocked(1605))
                                Debug.Log("DSP Layout Planner site search: opening choice tick="+GameMain.gameTick+
                                    " item=6002 gap="+Phase.RedShortfall()+" blocked="+Phase.FlowBlocked(6002)+
                                    " deferred="+deferred.Contains(6002)+" continuous="+continuous+" next="+product+" rate="+Chain.PlannedRate);
                            return true;
                        }
                        catch (MissingFactoryFeed need) { TryFreight(need, known); if (Job != null) return true; break; }
                        catch (ProductionSiteUnavailable cause)
                        {
                            if (rate <= 1) { Failed(cause); break; }
                            rate = RetryRate(recipe, product, rate);
                            limits[product] = rate;
                        }
                    }
                }
                catch (ProductionSiteUnavailable cause)
                {
                    Defer(product, cause.Message,cause.Conflict);
                }
            }
            if (duringResearch)
            {
                Retry block;
                if (!retries.TryGetValue(nextMatrix, out block)) block = retries.Values.OrderBy(r => r.Tick).FirstOrDefault();
                failure = block == null ? "연구 중 공장 조사 · 해금 설비와 현재 공급으로 착공 가능한 추가 라인 없음" :
                    block.Conflict!=null ? block.Reason+" · 연결 조건이 바뀌면 재개, 다른 공급망 검토 중" :
                    string.Format("{0} · 시설·해금 변경 시 재조사, 늦어도 {1:0}초 뒤", block.Reason,
                        Math.Max(0, block.Tick - GameMain.gameTick) / 60.0);
            }
            return false;
        }

        private static bool CanStartWorkshop(GameHistoryData history)
        {
            if (!new[]{2302,2303,2011,2001}.All(history.ItemUnlocked)) return false;
            var assembler=LDB.items.Select(2303);
            var plate=LDB.items.Select(1101).maincraft;
            var belt=LDB.items.Select(2001).maincraft;
            var gear=LDB.items.Select(1201).maincraft;
            return plate!=null && belt!=null && gear!=null && history.RecipeUnlocked(plate.ID) &&
                history.RecipeUnlocked(belt.ID) && history.RecipeUnlocked(gear.ID) &&
                LayoutPlanner.Supports(LDB.items.Select(2302),plate) && LayoutPlanner.Supports(assembler,belt) &&
                LayoutPlanner.Supports(assembler,gear) && gear.Items.Length==1 && gear.Items[0]==1101 &&
                gear.Results.Length==1 && gear.Results[0]==1201 && plate.Results[0]==1101 &&
                belt.Results.Length==1 && belt.Results[0]==2001 && belt.Items.Length==2 &&
                belt.Items.Contains(1101) && belt.Items.Contains(1201);
        }

        private static double FirstBeltRate(RecipeProto belt, SurfaceSupply supply, double target, GameHistoryData history)
        {
            var gear = LDB.items.Select(1201).maincraft;
            var iron = LDB.items.Select(1101).maincraft;
            int direct = Array.IndexOf(belt.Items, 1101), indirect = Array.IndexOf(belt.Items, 1201);
            if (gear == null || iron == null || direct < 0 || indirect < 0 || gear.Items.Length != 1 || gear.Items[0] != 1101)
                return target;
            double deliveredIron = supply.OutletCapacity(1101), deliveredGear = supply.OutletCapacity(1201);
            if (deliveredIron <= 0)
            {
                var smelter = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isAssembler &&
                    history.ItemUnlocked(p.ID) && LayoutPlanner.Supports(p, iron)).OrderBy(p=>p.Grade).FirstOrDefault();
                if (iron.Items.Length == 1 && smelter!=null)
                {
                    double ore = Math.Max(supply.OutletCapacity(iron.Items[0]), supply.RawCapacity(iron.Items[0], 1));
                    int yield = iron.ResultCounts[Array.IndexOf(iron.Results, 1101)];
                    deliveredIron = ore * yield / iron.ItemCounts[0];
                    // First make belts with a small installation kit. Once this line
                    // produces the next kit, the normal demand forecast can scale up.
                    if (AutomationActor.IsCompanion)
                        deliveredIron = Math.Min(deliveredIron, LayoutPlanner.CyclesPerMinute(smelter, iron) * yield);
                }
            }
            if (deliveredIron <= 0) return target;
            double ironPerGear = (double)gear.ItemCounts[0] / gear.ResultCounts[Array.IndexOf(gear.Results, 1201)];
            return Math.Min(target, BootstrapPolicy.SharedInputRate(deliveredIron, deliveredGear, ironPerGear,
                belt.ItemCounts[direct], belt.ItemCounts[indirect], belt.ResultCounts[Array.IndexOf(belt.Results, 2001)]));
        }

        private sealed class ReserveBudget
        {
            internal long Held, Capacity, Collectable, Due, Target;
            internal double Refill;
            internal readonly HashSet<int> Depots = new HashSet<int>();
            internal readonly List<KeyValuePair<int,double>> Inlets = new List<KeyValuePair<int,double>>();

            internal long Missing
            {
                get { return Math.Max(0L, Target - Math.Min(Held, Collectable - Due)); }
            }

            // A sorter feeding a nearly full bin stops when that bin fills. It cannot
            // deliver the remaining units into a different, disconnected bin.
            internal double RefillFor(int quantity)
            {
                double flow = Inlets.Sum(a => a.Value), left = quantity, elapsed = 0;
                foreach (var inlet in Inlets.OrderBy(a => a.Key / a.Value))
                {
                    double fullAt = inlet.Key / inlet.Value;
                    double delivered = flow * (fullAt - elapsed);
                    if (left <= delivered && flow > 0) return quantity / (elapsed + left / flow);
                    left -= delivered;
                    elapsed = fullAt;
                    flow -= inlet.Value;
                }
                return 0;
            }
        }

        private ReserveBudget ReadReserve(Player player, int product, IEnumerable<MallStock.Box> boxes)
        {
            var factory = player.factory;
            var result = new ReserveBudget { Target = MallStock.Target(product), Collectable = player.package.GetItemCount(product) };
            milestoneConsumption.TryGetValue(product, out result.Due);
            int stack = LDB.items.Select(product).StackSize;
            SurfaceWalkMap paths = null;
            foreach (var box in boxes)
            {
                int held, capacity;
                bool dedicated = box.StockpileRoom(factory, stack, out held, out capacity);
                int pickup = box.PickupCount(factory);
                if (!dedicated && (pickup == 0 || box.Exports > 0 && pickup < 12)) continue;
                Vector3 center = factory.entityPool[box.Entity].pos;
                if ((center - player.position).sqrMagnitude > 64f && SurfaceWalk.FasterPickupFlight(player,center) == null)
                {
                    if (paths == null) paths = SurfaceGround.Survey(player.planetData, player.position);
                    if (!paths.HasApproach(center, 5)) continue;
                }
                // Spare stock above a consumer's protected share can pay research. Only a dedicated,
                // accessible reserve and its measured refill count toward the standing warehouse order.
                result.Collectable += pickup;
                if (!dedicated) continue;
                result.Depots.Add(box.Entity);
                result.Held += held;
                result.Capacity += capacity;
                double intake = FactoryStock.RefillRate(factory, box.Entity);
                result.Refill += intake;
                if (intake > 0 && held < capacity) result.Inlets.Add(new KeyValuePair<int,double>(capacity-held, intake));
            }
            return result;
        }

        private bool TryImproveStorage(Player player, int product, RecipeProto recipe, IEnumerable<MallStock.Box> boxes, SurfaceOutlet[] known,
            double priorityRate = 0)
        {
            return ImproveStorage(player,product,recipe,boxes,known,priorityRate,false);
        }

        private bool ImproveStorage(Player player,int product,RecipeProto recipe,IEnumerable<MallStock.Box> boxes,
            SurfaceOutlet[] known,double priorityRate,bool continuous)
        {
            int stack = LDB.items.Select(product).StackSize, missing = 0;
            var factory = player.factory;
            // Do not add successive sorters solely to shorten the time it
            // takes to fill a reserve. A measured production deficit still
            // comes with an explicit throughput request.
            if (AutomationActor.IsCompanion && priorityRate <= 0 && boxes.Any(b=>b.Supplied)) return false;
            var reserve = ReadReserve(player, product, boxes);
            if (priorityRate <= 0 && reserve.Missing == 0 && reserve.Refill > 0) return false;
            MallStock.Box destination = null;
            double minutes = double.PositiveInfinity, current = 0, inletLimit = 0;
            foreach (var box in boxes)
            {
                int held, capacity;
                if (!reserve.Depots.Contains(box.Entity) || !box.StockpileRoom(factory, stack, out held, out capacity)) continue;
                if (held >= capacity) continue;
                int slots = LDB.items.Select(factory.entityPool[box.Entity].protoId).prefabDesc.slotPoses.Length;
                if (!Enumerable.Range(0, slots).Any(i => box.FreePort(factory, i))) continue;
                double received = FactoryStock.RefillRate(factory, box.Entity);
                double eta = received > 0 ? (capacity - held) / received : double.PositiveInfinity;
                if (destination != null && eta >= minutes) continue;
                double limitAtBox = MallStock.InletLimit(factory, box);
                if (limitAtBox <= 0) continue;
                destination = box; missing = capacity - held; current = received; minutes = eta; inletLimit = limitAtBox;
            }
            if (priorityRate <= 0 && (reserve.Capacity < reserve.Target || reserve.Refill <= 0) &&
                known.Any(o => o.ItemId == product && o.SelfFed && o.PerMinute > 0 && FactoryStock.PickupLoad(factory, o.EntityId) == 0) &&
                (destination == null || reserve.Capacity < reserve.Target && reserve.Held >= reserve.Capacity))
            {
                Box = MallStock.PlanBox(player, product, known);
                if (Box != null) { item = product; rate = 0; return true; }
            }
            if (destination == null) return false;
            item = product;
            double existing = current;
            if (priorityRate <= 0 && reserve.Refill > 0)
            {
                missing = (int)Math.Min(missing, reserve.Missing);
                existing = reserve.RefillFor(missing);
                minutes = existing > 0 ? missing / existing : double.PositiveInfinity;
            }
            // The registered design rate may already be going to the first arm. Only the
            // native survey's downstream remainder can pay for an additional inlet.
            var spare = FactoryStock.SpareOutputs(factory, product);
            if (spare.Length > 0)
            {
                var supply = new SurfaceSupply(player.planetData, GameMain.history, known);
                foreach (var outlet in spare.OrderByDescending(o => o.PerMinute))
                {
                    if (BootstrapPolicy.FillMinutes(missing, existing, outlet.PerMinute, 0) >= minutes) continue;
                    var link = supply.PlanBoxInlet(destination, outlet, 0, known);
                    if (link == null) continue;
                    double finish = BootstrapPolicy.FillMinutes(missing, existing, link.InletCapacity, link.SetupMinutes());
                    if (finish >= minutes) { link.Dispose(); continue; }
                    if (Box != null) Box.Dispose();
                    Box = link; minutes = finish;
                }
                if (Box != null) { rate = Box.InletCapacity; return true; }
            }
            // The measured deficit needs its own paid filtered destination. A failed link
            // survey must not force the same shared-box site search on every review.
            if (Scoped && (product==6002 || NeedsOwnBox(product,boxes)) && priorityRate>0 &&
                boxes.Any(b=>b.Supplied || b.PickupCount(factory)>0 || FactoryStock.RefillRate(factory,b.Entity)>0)) return false;

            if (recipe == null) return false;
            double addition = priorityRate > 0 ? priorityRate : StageRate(recipe, product, missing, existing);
            if (addition < 1) return false;
            rate = continuous ? ContinuousRate(recipe,product,addition,inletLimit) : Math.Min(addition, inletLimit);
            if (continuous) missing=Math.Min(missing,(int)Math.Ceiling(rate*PlanningMinutes));
            double limit;
            if (limits.TryGetValue(product, out limit)) rate = Math.Min(rate, limit);
            if (rate < 1) return false;
            try
            {
                Chain = new ProductionChain(Phase, recipe, product, rate, known, missing, new HashSet<int> { product }, true, true, destination, current)
                    { ResizeCampaignLine = true };
                return true;
            }
            catch (MissingFactoryFeed need) { TryFreight(need, known); return true; }
            catch (ProductionSiteUnavailable error) { Failed(error); return true; }
        }

        private long ownImportHeld;
        private void TryFreight(MissingFactoryFeed need, SurfaceOutlet[] known)
        {
            // The station rows land this ore themselves. A second import base
            // would keep them waiting for an hour. When their first row has
            // no place for an hour, the old way is open again.
            var routes = RemoteIndustry.Current == null ? null : RemoteIndustry.Current.LocalRoutes;
            if (AutomationActor.IsCompanion && routes != null && routes.Blocks != null && (need.Material == 1003 || need.Material == 1004))
            {
                if (ownImportHeld == 0) ownImportHeld = GameMain.gameTick;
                bool lands = routes.Blocks.LandsOre;
                if (lands || GameMain.gameTick - ownImportHeld < 216000)
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: own import left to the station rows tick=" + GameMain.gameTick +
                        " item=" + need.Material + " product=" + item + " since=" + ownImportHeld + " lands=" + lands);
                    Failed(need);
                    return;
                }
            }
            if (!triedFreight.Add(need.Material)) { Failed(need); return; }
            try { Freight = StationSupply.Recurring(need, known); }
            catch (ProductionSiteUnavailable error) { Failed(error); }
        }

        private static AutoBuilder PlanStorage(Player player, int item, SurfaceOutlet[] known)
        {
            var destination = MallStock.Reserves(player.factory).FirstOrDefault(b => b.Item == item && b.Find(player.factory) != null);
            return MallStock.PlanBox(player, item, known, destination: destination);
        }

        // A stocked inlet alone cannot fund the recurring r25 line. Do
        // not remove the forecast unless the two-plastic bill of Y15
        // fits after booked pickups at distinct live exits.
        internal static double FreePlastic(PlanetFactory factory, SurfaceOutlet[] known)
        {
            return Available(1115,known.Where(o=>o.ItemId==1115 && o.SelfFed && !o.Finite &&
                FactoryStock.Generation(factory,o.EntityId)>0 && FactoryStock.Available(factory,o) &&
                o.HasCargo(factory)).GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray(),factory);
        }

        internal static double Available(int product, SurfaceOutlet[] known, PlanetFactory factory)
        {
            return known.Where(outlet => outlet.ItemId == product && !outlet.Finite).Sum(outlet =>
                Math.Max(0, outlet.PerMinute - FactoryStock.PickupLoad(factory, outlet.EntityId)));
        }

        private static double RetryRate(RecipeProto recipe, int product, double failed)
        {
            if (!AutomationActor.IsCompanion || recipe == null) return Math.Max(1, failed / 2);
            int output = Array.IndexOf(recipe.Results, product);
            if (output < 0) return Math.Max(1, failed / 2);
            double one = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null &&
                (p.prefabDesc.isAssembler || p.prefabDesc.isLab) && GameMain.history.ItemUnlocked(p.ID) && LayoutPlanner.Supports(p, recipe))
                .Select(p => LayoutPlanner.CyclesPerMinute(p, recipe) * recipe.ResultCounts[output]).DefaultIfEmpty(0).Max();
            return LearnedPatterns.Factory.RetryRate(recipe.ID, failed, one);
        }

        internal static double Rate(RecipeProto recipe, int product, long quantity, double existing)
        {
            return SizeLine(recipe, product, quantity, existing, 0, 0);
        }

        private double StageRate(RecipeProto recipe, int product, long quantity, double existing)
        {
            var history = GameMain.history;
            double hashes = 0;
            foreach (var tech in milestoneTechs.Where(t => !history.TechUnlocked(t.ID)))
            {
                var state = history.TechState(tech.ID);
                hashes += ResearchSupply.RemainingHashes(tech.GetHashNeeded(Math.Max(tech.Level, state.curLevel)), state.hashNeeded, state.hashUploaded);
            }
            long units;
            milestoneDemand.TryGetValue(product, out units);
            var factory = AutomationActor.Current.factory;
            double researchers = history.autoManageLabItems ? 1 : 0;
            var labs = factory.factorySystem;
            for (int i = 1; i < labs.labCursor; i++)
            {
                var lab = labs.labPool[i];
                if (lab.id == i && lab.researchMode && lab.replicating)
                    researchers += FactorySurvey.NetworkFraction(factory.powerSystem, lab.pcId, lab.entityId);
            }
            double minutes = hashes / (3600 * Math.Max(1, history.techSpeed) * Math.Max(1, researchers));
            sizedItem = product;
            sizingNote = minutes <= 0 ? null : units > 0 ?
                string.Format("\n다음 해금까지 {0:N0}개 필요 · 연구만 {1:0.#}분 · 기존 공급 {2:0.#}개/분", units, minutes, existing) :
                string.Format("\n후속 작업용 비축 · 기존 공급 {0:0.#}개/분",existing);
            return SizeLine(recipe, product, quantity, existing, Math.Max(existing > 0 ? 0L : 1L, units), minutes);
        }

        // Direct launcher demand is already net of the assigned outlets.
        // Include the recipe-derived component debit exactly once.
        internal static double JointRate(double direct,double child) { return direct+child; }

        internal static double QuoteRows(double rate,double one,int width,double capacity,Func<int,double> setup)
        {
            if (!(rate>0) || !(one>0) || width<1 || !(capacity>0) || double.IsInfinity(rate))
                return double.PositiveInfinity;
            double row=Math.Min(width*one,capacity);
            if (!(row>0)) return double.PositiveInfinity;
            double full=Math.Floor(rate/row);
            double tail=rate-full*row;
            double total=full>0 ? full*setup(Math.Max(1,Math.Min(width,(int)Math.Ceiling(row/one-1e-7)))) : 0;
            if (tail>1e-7) total+=setup(Math.Max(1,Math.Min(width,(int)Math.Ceiling(tail/one-1e-7))));
            return total;
        }

        internal static double EstimateSetup(RecipeProto recipe, int product, double additionalRate)
        {
            if (additionalRate <= 0) return 0;
            double minutes = SizeLine(recipe, product, 0, 0, 0, 0, additionalRate);
            return minutes > 0 ? minutes : double.PositiveInfinity;
        }

        private static double SizeLine(RecipeProto recipe, int product, long quantity, double existing, long nearDemand, double researchMinutes,
            double quotedRate = 0, double continuousCap = 0)
        {
            if (!LayoutPlanner.HasMaterialStreams(recipe)) return 0;
            GameHistoryData history = GameMain.history;
            ItemProto[] equipment = LDB.items.dataArray.Where(proto => proto != null && proto.prefabDesc != null && history.ItemUnlocked(proto.ID)).ToArray();
            ItemProto machine = equipment.Where(proto => (proto.prefabDesc.isAssembler || proto.prefabDesc.isLab) && LayoutPlanner.Supports(proto, recipe))
                .OrderByDescending(proto => LayoutPlanner.CyclesPerMinute(proto, recipe)).FirstOrDefault();
            if (machine == null) return 0;
            int output = Array.IndexOf(recipe.Results, product);
            if (output < 0) return 0;
            double beltRate = equipment.Where(proto => proto.prefabDesc.isBelt).Select(LayoutPlanner.BeltPerMinute).DefaultIfEmpty(0).Max();
            int maxStream = Math.Max(recipe.ItemCounts.Max(), recipe.ResultCounts.Max());
            double capacity = beltRate * recipe.ResultCounts[output] / maxStream;
            int ports = recipe.Items.Length + recipe.Results.Length;
            ItemProto sorter = equipment.FirstOrDefault(proto => proto.prefabDesc.isInserter && proto.handcraft != null);
            ItemProto belt = equipment.FirstOrDefault(proto => proto.prefabDesc.isBelt && proto.handcraft != null);
            if (sorter == null || belt == null || machine.maincraft == null) return 0;
            double one = LayoutPlanner.CyclesPerMinute(machine, recipe) * recipe.ResultCounts[output];
            int pitch = LayoutPlanner.MinimumPitch(machine);
            int floors = Math.Min(LabStack.HeightLimit(machine.prefabDesc, history), Math.Max(1,
                (int)(LayoutPlanner.SorterPerMinute(sorter, 1) / (LayoutPlanner.CyclesPerMinute(machine, recipe) * maxStream))));
            var player = AutomationActor.Current;
            var factory = player.factory;
            var feed = new SurfaceSupply(player.planetData, history, FactoryStock.In(factory));
            for (int i = 0; i < recipe.Items.Length; i++)
            {
                int item = recipe.Items[i];
                if (!feed.HasOre(item) && !feed.HasOil(item) && !feed.HasWater(item)) continue;
                double available = Math.Max(feed.OutletCapacity(item), feed.RawCapacity(item, 1));
                if (available > 0) capacity = Math.Min(capacity, available * recipe.ResultCounts[output] / recipe.ItemCounts[i]);
            }
            var budget = new ConstructionBudget(player, feed);
            var extractors = recipe.Items.Select(feed.ExtractorFor).ToArray();
            var existingFeeds = recipe.Items.Select(feed.OutletCapacity).ToArray();
            var box = MallStock.NeedsDepot(factory, product) && !MallStock.Reserves(factory).Any(b => b.Item == product)
                ? equipment.FirstOrDefault(SurfaceSupply.IsStockStorage) : null;
            var anchors = feed.SiteAnchors(recipe).Select(a => a.Position).Concat(new[] { player.position }).ToArray();
            var system = factory.powerSystem;
            long gridSpare = 0;
            for (int i = 1; i < system.nodeCursor; i++)
            {
                var node = system.nodePool[i];
                if (node.id != i || node.networkId <= 0 || node.entityId <= 0) continue;
                var network = system.netPool[node.networkId];
                if (network == null || !anchors.Any(p => (p - factory.entityPool[node.entityId].pos).magnitude <= node.connectDistance)) continue;
                gridSpare = Math.Max(gridSpare, network.energyCapacity - network.energyRequired);
            }
            var wind = equipment.FirstOrDefault(SurfacePower.IsWind);
            long windRate = wind == null ? 0 : (long)(wind.prefabDesc.genEnergyPerTick * player.planetData.windStrength);
            var thermalOptions = SurfacePower.FuelLines(factory, equipment)
                .GroupBy(line => line.SourceEntity).Select(group => group.First())
                .Select(line => new { line.Plant, Net = line.NetCapacity(sorter, 1) })
                .Where(option => option.Net > 0).OrderByDescending(option => option.Net).ToArray();
            var thermalChoices = new[] { thermalOptions }.AsEnumerable();
            foreach(int tier in thermalOptions.Select(o=>o.Plant.ID).Distinct())
            {
                int plant=tier;
                var byPlant=thermalOptions.Where(o=>o.Plant.ID==plant).ToArray();
                if(byPlant.Length!=thermalOptions.Length) thermalChoices=thermalChoices.Concat(new[]{byPlant});
            }
            // At this stage the orbit grid, input belts and coverage are not placed yet.
            // SelectSite prices the actual routed plan again before committing construction.
            Func<int, double> setup = n =>
            {
                int bases = (n + floors - 1) / floors;
                var bill = new Dictionary<int,int> { { machine.ID, n }, { sorter.ID, ports * bases }, { belt.ID, (pitch * bases + 2) * ports } };
                ConstructionBudget.Add(bill, box, 1);
                if (box != null) ConstructionBudget.Add(bill, sorter, 1);
                double outputRate = Math.Min(capacity, n * one);
                for (int i = 0; i < extractors.Length; i++)
                {
                    if (extractors[i] != null && existingFeeds[i] + 0.0001 < outputRate * recipe.ItemCounts[i] / recipe.ResultCounts[output])
                        ConstructionBudget.Add(bill, extractors[i], 1);
                }
                long needed = bill.Sum(entry => (long)entry.Value * LDB.items.Select(entry.Key).prefabDesc.workEnergyPerTick) - gridSpare;
                double cheapest = double.PositiveInfinity;
                int turbines=int.MaxValue;
                foreach (var choices in thermalChoices)
                {
                    long deficit = needed;
                    var fueled = new Dictionary<int, int>(bill);
                    for (int plants = 0; ; plants++)
                    {
                        if (deficit <= 0 || windRate > 0)
                        {
                            var powered = new Dictionary<int, int>(fueled);
                            if (deficit > 0) ConstructionBudget.Add(powered, wind, (int)Math.Ceiling((double)deficit / windRate));
                            bool covered;
                            double minutes = budget.Estimate(powered, out covered);
                            int windNeeded=deficit>0 ? (int)Math.Ceiling((double)deficit/windRate) : 0;
                            if (covered && GridReserve.Prefer(minutes,windNeeded,cheapest,turbines))
                            { cheapest=minutes; turbines=windNeeded; }
                            else if(!covered && plants==0 && turbines==int.MaxValue)
                                cheapest=Math.Min(cheapest,minutes);
                        }
                        if (deficit <= 0 || plants == choices.Length) break;
                        ConstructionBudget.Add(fueled, choices[plants].Plant, 1);
                        ConstructionBudget.Add(fueled, sorter, 1);
                        deficit -= choices[plants].Net;
                    }
                }
                // Other generators and distant networks are evaluated at the candidate site.
                return double.IsInfinity(cheapest) ? budget.Minutes(bill) : cheapest;
            };
            int rowLimit = LayoutPlanner.RowMachineLimit(pitch, ports, floors);
            if (continuousCap > 0)
            {
                double max=Math.Min(continuousCap,Math.Min(capacity,one*rowLimit));
                if (max<1) return 0;
                int machines=(int)Math.Ceiling(max/one);
                while (machines>0 && double.IsInfinity(setup(machines))) machines--;
                return Math.Min(max,machines*one);
            }
            if (quotedRate > 0)
            {
                int machines = (int)Math.Ceiling(quotedRate / one - 0.0000001);
                if (machines<=rowLimit && quotedRate<=capacity+.0001) return setup(Math.Max(1,machines));
                // Additional rows need independent extraction and belt capacity.
                // Never multiply one constrained mining or pumping site.
                if (extractors.Any(x=>x!=null) && quotedRate>capacity+.0001) return double.PositiveInfinity;
                return QuoteRows(quotedRate,one,rowLimit,capacity,setup);
            }
            return BootstrapPolicy.ExpansionRate(quantity, existing, one, capacity, setup, rowLimit, nearDemand, researchMinutes);
        }

        internal void Resume(SurfaceOutlet outlet)
        {
            if (Chain != null) Chain.ResumeAfterExpedition(outlet);
            if (Box != null) Box.ResumeAfterExpedition(outlet);
        }

        internal void Failed(ProductionSiteUnavailable cause)
        {
            if(pendingPlan!=null)
            {
                pendingPlan.Dispose(); pendingPlan=null;
                commissionConnection=false;
                if (oilPlanning) { oilPlanning=false; return; }
                if(districtPlan!=null || fuelConnection)
                {
                    districtPlan=null; districtStock=null; fuelConnection=false;
                    nextDistrict=GameMain.gameTick+1800;
                    districtReview.Refuse("district");
                    return;
                }
            }
            if (item==6001 && Chain!=null && Chain.RefusedBox) refusedBoxes.Add(item);
            bool due=Scoped && Phase.Capture(cause,item);
            if (Scoped && !due && (Chain!=null && Chain.HasCommittedConstruction || Box!=null && Box.HasCommittedConstruction))
            {
                due=Phase.Stuck(cause,item);
                if (!due) { failure=cause.Message; return; }
            }
            if (Chain!=null && Phase!=null && Phase.OpeningQuote==Chain)
            {
                Phase.OpeningQuote=null;
                Debug.Log("DSP Layout Planner site search: opening unpaid item="+item+
                    " tick="+GameMain.gameTick+" reason="+cause.Message);
            }
            if (primingRods)
            {
                primingRods=false;
                Box.Dispose(); Box=null;
                if (!paidRodParcel) starterAttempts++;
                paidRodParcel=false;
                nextFusion=starterRetry=GameMain.gameTick+18000;
                Debug.Log("DSP Layout Planner site search: fusion input failure tick="+GameMain.gameTick+" reason="+cause.Message);
                return;
            }
            if (fusionLine)
            {
                fusionLine=false;
                if (Chain.RecurringFuel)
                {
                    failedLines++;
                    // An expedition can outlast a timed backoff. Consume
                    // this retry only after an actual replacement order.
                    retrySmall=true;
                }
                nextFusion=GameMain.gameTick+(failedLines<2 ? 7200 : 54000);
                Debug.Log("DSP Layout Planner site search: fusion failed tick="+GameMain.gameTick+
                    " bid="+rate+" recipe="+cause.FailedRecipe+" retry="+nextFusion+" reason="+cause.Message);
                Chain.Dispose(); Chain=null;
                return;
            }
            if (bandOrder)
            {
                bandOrder=false;
                retryBand=GameMain.gameTick+600;
                int failedAmmo=item==2312 ? 1503 : item==2311 ? 1501 : item;
                if (packedAmmunition==failedAmmo) packedAmmunition=0;
                if (Chain!=null && rate>=3 && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply)
                {
                    // The solver accepted a block that has no powered
                    // site. Leave the next turn for a real finite lot.
                    lastAmmunition=failedAmmo;
                    workshopAfter[failedAmmo]=GameMain.gameTick+432000;
                }
                blockedRoutes[failedAmmo]=AutomationActor.Current.factory.entityCount;
                retryAmmo[failedAmmo]=GameMain.gameTick+3600;
                UnityEngine.Debug.Log("DSP Layout Planner site search: launch failed tick="+GameMain.gameTick+
                    " product="+item+" reason="+cause.Message);
            }
            if(queuedSupplier!=0)
            {
                DelaySupplier(queuedSupplier);
                EndSupplierTurn();
            }
            failure = LayoutPlanner.ItemName(item) + " 건설 재검토 · " + cause.Message;
            districtMineRate=0;
            UnityEngine.Debug.Log("DSP Layout Planner: " + failure);
            if(district)
            {
                Box.Dispose(); Box=null; district=ignitionRow=false;
                nextDistrict=GameMain.gameTick+3600;
                return;
            }
            if (fuelUpgrade != null) { fuelUpgrade.Dispose(); fuelUpgrade = null; nextFuelUpgrade = GameMain.gameTick + 3600; return; }
            if (Freight != null) { Freight.Dispose(); Freight = null; Defer(item, cause.Message,cause.Conflict,cause.Diagnostic); return; }
            if (Box != null) { Box.Dispose(); Box = null; mine = null; Defer(item, cause.Message,cause.Conflict,cause.Diagnostic); return; }
            RecipeProto failedRecipe = null;
            if (Chain != null)
            {
                rate = Chain.PlannedRate;
                failedRecipe = Chain.TargetRecipe;
                Chain.Dispose();
            }
            Chain = null;
            if (!due && rate > 1) limits[item] = BootstrapPolicy.SingleMachineBlocked(cause.SurveyInputs,
                cause.SurveyMachines,cause.SurveyConnections,cause.NoPoweredDepot) ? 1 : RetryRate(failedRecipe, item, rate);
            if (due || rate <= 1 || researchWork)
                Defer(item,cause.Message,due || rate<=1 || failedRecipe==null ? cause.Conflict : null,cause.Diagnostic);
        }

        internal void Finish(List<SurfaceOutlet> outputs)
        {
            if (Chain!=null && Phase!=null && Phase.OpeningQuote==Chain) Phase.OpeningQuote=null;
            if(pendingPlan!=null)
            {
                var order=pendingPlan.Take();
                pendingPlan.Dispose(); pendingPlan=null;
                if (oilPlanning)
                {
                    oilPlanning=false;
                    if (order!=null) { Box=order; district=true; tankReview.Reset(); }
                    return;
                }
                if(districtPlan!=null) { FinishDistrict(order); return; }
                Box=order;
                if(commissionConnection || fuelConnection) Box.CommissioningPower=true;
                if(fuelConnection)
                {
                    districtReview.Reset();
                    nextPowerCoal=GameMain.gameTick+36000;
                }
                commissionConnection=fuelConnection=false;
                return;
            }
            if (primingRods)
            {
                primingRods=false;
                Box.Dispose(); Box=null;
                nextFusion=GameMain.gameTick+(paidRodParcel ? 600 : 0);
                starterPaid=!paidRodParcel;
                paidRodParcel=false;
                Debug.Log("DSP Layout Planner site search: fusion inputs paid tick="+GameMain.gameTick);
                return;
            }
            if (fusionLine)
            {
                var f=AutomationActor.Current.factory;
                FactoryStock.PowerPath(f,Chain.TerminalWork);
                bool renewable=Chain.RecurringFuel;
                if (renewable)
                {
                    failedLines=0;
                    retrySmall=false;
                    TrackRods(f,Chain.TerminalWork);
                }
                outputs.AddRange(Chain.GetOutputs());
                Chain.Dispose(); Chain=null;
                fusionLine=false;
                starterAwaiting=!renewable && FactoryStock.FusionCount(f)==0;
                starterAttempts=2;
                nextFusion=GameMain.gameTick+(renewable ? 3600 : 0);
                if (starterAwaiting) starterRetry=nextFusion+18000;
                FactoryStock.Changed(f);
                Debug.Log("DSP Layout Planner site search: fusion receipt tick="+GameMain.gameTick+
                    " boxes="+string.Join(",",MallStock.In(f).Where(b=>b.Item==1802 && FactoryStock.PowerRods(f,b.Entity))
                        .Select(b=>b.Entity.ToString()).ToArray()));
                return;
            }
            if (bandOrder)
            {
                bandOrder=false;
                if (Box!=null && item==2312) SiloKitReady=true;
                if (Box!=null && item==2311) EjectorKitReady=true;
                if (item==1503 || item==1501)
                {
                    if (Box!=null) packedAmmunition=item;
                    else { lastAmmunition=item; packedAmmunition=0; }
                }
                UnityEngine.Debug.Log("DSP Layout Planner site search: launch receipt tick="+GameMain.gameTick+
                    " product="+item+" line="+(Chain!=null));
                if (Chain!=null) { outputs.AddRange(Chain.GetOutputs()); Chain.Dispose(); Chain=null; }
                if (Box!=null) { Box.Dispose(); Box=null; }
                FactoryStock.Changed(AutomationActor.Current.factory);
                return;
            }
            nextSupplierReview=0;
            if(queuedSupplier!=0 && queuedSupplier==item)
            {
                supplierFailures.Remove(item);
                supplierRetry[item]=GameMain.gameTick+600;
                EndSupplierTurn();
            }
            if (fuelUpgrade != null)
            {
                fuelUpgrade.Dispose(); fuelUpgrade = null;
                FactoryStock.Changed(AutomationActor.Current.factory);
                return;
            }
            if (Freight != null)
            {
                if (Freight.DirectOutlet == null) throw new ProductionSiteUnavailable("상시 수입 라인의 출력을 확인할 수 없습니다.");
                Freight.Dispose();
                Freight = null;
                FactoryStock.Changed(AutomationActor.Current.factory);
                return;
            }
            if (Box != null)
            {
                if (district)
                {
                    if (ignitionRow)
                    {
                        FactoryStock.NoteIgnition(AutomationActor.Current.factory,Box.ConstructionWork);
                        nextRodParcel=GameMain.gameTick+36000;
                    }
                    Box.Dispose(); Box=null; district=ignitionRow=false;
                    FactoryStock.Changed(AutomationActor.Current.factory);
                    if (Scoped) Phase.PowerCompleted();
                    nextDistrict=GameMain.gameTick+1800;
                    return;
                }
                if (Box.ReturnStation!=null)
                {
                    var hub=Box.ReturnStation;
                    var tail=Box.ReturnTail;
                    var f=AutomationActor.Current.factory;
                    int id=Box.GetBuiltEntity(tail);
                    if (RemoteIndustry.Current==null || !RemoteIndustry.Current.Owns(f.planet,hub) ||
                        !FreightNetwork.StandingDemand(hub,1121) || id<=0 || id>=f.entityCursor ||
                        f.entityPool[id].id!=id || f.entityPool[id].beltId<=0 ||
                        hub.slots[tail.outputToSlot].dir!=IODir.Input ||
                        hub.slots[tail.outputToSlot].beltId!=f.entityPool[id].beltId)
                        throw new ProductionSiteUnavailable("중수소 회수 벨트의 입고 연결 확인 실패");
                    FactoryStock.ConversionReceipt(f,hub,id);
                    ConversionConnected=GameMain.gameTick;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: conversion connected tick="+GameMain.gameTick+
                        " gid="+hub.gid+" port="+tail.outputToSlot+" belt="+id);
                    Box.Dispose(); Box=null;
                    FactoryStock.Changed(f);
                    return;
                }
                if (Box.WorkshopUnavailable)
                {
                    Box.Dispose();
                    Box=null;
                    return;
                }
                bool mined = mine != null;
                if(Box.WorkshopIronRequired && Box.StarterWorkshop)
                    if (Scoped) Phase.Shortage(2001,1101,1);
                    else FactoryStock.InstallationNeeds(AutomationActor.Current.factory).Record(1101,1);
                if (mined)
                {
                    var tail = mine.Tail;
                    var outlet = new SurfaceOutlet(Box.GetBuiltEntity(tail), item, tail.item.ID, tail.lpos, mine.PerMinute, new int[0], surveyedProduction: true);
                    outputs.Add(outlet);
                    FactoryStock.Add(AutomationActor.Current.factory, new[] { outlet });
                    mine = null;
                }
                Box.Dispose();
                Box = null;
                built.Add(item);
                var player = AutomationActor.Current;
                FactoryStock.Changed(player.factory);
                if(mined && districtMineRate>0)
                {
                    double requested=districtMineRate;
                    districtMineRate=0;
                    var held=outputs.Concat(FactoryStock.In(player.factory)).Where(o=>FactoryStock.Available(player.factory,o)).ToArray();
                    pendingPlan=MallStock.SearchDepot(player,item,new[]{outputs.Last()},held,requested,
                        new HashSet<int>(MallStock.In(player.factory).Where(b=>b.Item==item).Select(b=>b.Entity)));
                    commissionConnection=true;
                }
                else if (mined && MallStock.NeedsDepot(player.factory, item))
                {
                    var known = outputs.Concat(FactoryStock.In(player.factory)).Where(o => FactoryStock.Available(player.factory, o)).ToArray();
                    pendingPlan = MallStock.SearchDepot(player, item, known, known);
                }
                else if (MallStock.NeedsDepot(player.factory, item))
                    throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) + " 보관함의 지속 입고를 확인하지 못했습니다.");
                if (Box == null && pendingPlan==null) completedThisStage.Add(item);
                return;
            }
            outputs.AddRange(Chain.GetOutputs());
            built.Add(item);
            var owner = AutomationActor.Current;
            // FinishStockedStage has already witnessed cargo entering the
            // final Green depot. A second export would spend the same tail
            // twice and could throw before the controller records the receipt.
            if (!Chain.GreenTerminal && MallStock.NeedsDepot(owner.factory, item))
            {
                var known = Chain.GetOutputs().Concat(FactoryStock.In(owner.factory)).ToArray();
                pendingPlan = MallStock.SearchDepot(owner, item, known, known, Chain.PlannedRate);
            }
            else completedThisStage.Add(item);
            Chain.Dispose();
            Chain = null;
        }

        internal static double ContinuousRate(RecipeProto recipe,int product,double gap,double feasible)
        {
            if (recipe==null || gap<=0 || double.IsInfinity(gap) || double.IsNaN(gap)) return 0;
            int output=Array.IndexOf(recipe.Results,product);
            if (output<0 || recipe.ResultCounts[output]<=0) return 0;
            double one=LDB.items.dataArray.Where(t=>t!=null && t.prefabDesc!=null && GameMain.history.ItemUnlocked(t.ID) &&
                (t.prefabDesc.isLab || t.prefabDesc.isAssembler) && LayoutPlanner.Supports(t,recipe))
                .Select(t=>LayoutPlanner.CyclesPerMinute(t,recipe)*recipe.ResultCounts[output]).DefaultIfEmpty(0).Max();
            if (one<=0) return 0;
            double requested=ResearchSupply.Floors(gap,one,.8)*one;
            return CapRow(recipe,product,requested,feasible);
        }

        internal static double CapRow(RecipeProto recipe,int product,double requested,double feasible)
        {
            if(!(requested>0 && feasible>0) || double.IsInfinity(requested)) return 0;
            return SizeLine(recipe,product,0,0,0,0,continuousCap:Math.Min(requested,feasible));
        }

        internal bool CanRelease(int itemId)
        {
            Retry retry;
            if (Job!=null) return false;
            if (!retries.TryGetValue(itemId,out retry)) return true;
            var f=AutomationActor.Current.factory;
            return (retry.Evidence==null || retry.Evidence.Changed(f)) &&
                (retry.Conflict==null || retry.Conflict.Due(f));
        }
        internal bool ReleaseMatrixCap(int itemId)
        {
            if (!CanRelease(itemId)) return false;
            limits.Remove(itemId); retries.Remove(itemId); deferred.Remove(itemId);
            completedThisStage.Remove(itemId); triedFreight.Remove(itemId);
            return true;
        }
    }

    internal sealed partial class ProductionChain
    {
        internal bool NeedsEquipment(int item,Dictionary<int,long> ids)
        {
            return !Complete && (item>0 && (product==item || target!=null && target.Items.Contains(item) ||
                plan!=null && plan.Skip(stage).Any(p=>p.Product==item)) ||
                destination!=null && ids.ContainsKey(destination.Entity) ||
                studyInlets.Concat(studyTransfers).Any(r=>ids.ContainsKey(r.EntityId)) ||
                paidOutput!=null && paidOutput.Owners!=null && paidOutput.Owners.Any(ids.ContainsKey) ||
                outlets.Values.Any(group=>group!=null && group.Any(o=>o!=null && ids.ContainsKey(o.EntityId))) ||
                new[]{builder,refill,depot,framePickup}.Any(b=>b!=null && b.UsesEquipment(item,ids)));
        }

        private List<Vector3> openingRefused;

        internal bool OpeningPlaced()
        {
            return CurrentWork!=null || depot!=null && depot.ConstructionWork!=null ||
                refill!=null && refill.ConstructionWork!=null ||
                powerExpansion!=null && powerExpansion.Job!=null && powerExpansion.Job.ConstructionWork!=null;
        }

        internal bool ExcludedOpeningSite(AutoBuilder job,Vector3 center)
        {
            if (openingRefused!=null && builder==job)
                foreach (var at in openingRefused)
                    if ((center-at).sqrMagnitude<=12f*12f) return true;
            return false;
        }

        // Keep the chain, its inputs and the ordinary time-sliced survey.
        // The builder may already have restarted for a changed footprint,
        // or AdvanceChain may have detached a refused mine or box route.
        internal void TickOpening()
        {
            var job=builder;
            int changes=job==null ? 0 : job.OpeningChanges;
            try { Tick(); }
            catch (ProductionSiteUnavailable error)
            {
                if (job==null || job!=builder || !job.OpeningPlacement || HasCommittedConstruction ||
                    error.PaidWork!=null || error.WaitExpired || error.PowerShortage || error.Diagnostic!=null ||
                    error.CargoFull || error.NoBench || error is OreSourceUnavailable ||
                    error is SurfaceRouteUnavailable || error is MissingFactoryFeed ||
                    !RefuseOpeningSite(job,error.Message)) throw;
                job.RetryOpeningSite();
                return;
            }
            if (job!=null && (job.OpeningChanges!=changes || job!=builder && !job.Complete && job.OpeningPlacement) &&
                !HasCommittedConstruction && !RefuseOpeningSite(job,"changed"))
                throw new ProductionSiteUnavailable("착공 예정지 세 곳의 배치 조건 변경");
        }

        private bool RefuseOpeningSite(AutoBuilder job,string reason)
        {
            if (openingRefused==null) openingRefused=new List<Vector3>(3);
            openingRefused.Add(job.OpeningCenter);
            bool retry=openingRefused.Count<3;
            Debug.Log("DSP Layout Planner site search: opening site refused item="+product+" at="+job.OpeningCenter+
                " next="+(retry ? (openingRefused.Count+1).ToString() : "fallback")+" tick="+GameMain.gameTick+
                " reason="+reason);
            return retry;
        }
    }

    internal sealed partial class AutoBuilder
    {
        internal bool UsesEquipment(int item,Dictionary<int,long> ids)
        {
            return Complete ? false : item>0 && (productId==item || stockItem==item || recipe!=null && recipe.Items.Contains(item)) ||
                destination!=null && ids.ContainsKey(destination.Entity) ||
                pickupSources!=null && pickupSources.Any(o=>o!=null && ids.ContainsKey(o.EntityId)) ||
                steps!=null && steps.Any(row=>row.Any(p=>ids.ContainsKey(p.inputObjId) || ids.ContainsKey(p.outputObjId)));
        }

        internal int OpeningChanges { get { return changedSiteRetries; } }
        internal Vector3 OpeningCenter { get { return quotedCenter; } }
        internal bool OpeningPlacement
        {
            get { return quotedCenter.sqrMagnitude>0 && construction!=null && steps!=null && steps.Length>0 &&
                nextStep==0 && !HasCommittedConstruction && (pendingClearance!=null ||
                    suppliesReady && routedGroup==steps[0] && walk==null && fabrication==null && mineBuilder==null &&
                    pickupDepot==null && supplyExpansion==null && refill==null); }
        }
        internal void RetryOpeningSite()
        {
            Phase.Unbind(this,productId);
            RequoteSite();
        }
    }
}
