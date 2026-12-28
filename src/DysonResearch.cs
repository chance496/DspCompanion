using System;
using System.Collections.Generic;
using System.Linq;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    // Suppress a repeat of the same failed survey, never an unrelated order.
    // Terrain, deposits, other builders, research and new stock can wake it early.
    internal sealed class StudySiteReview
    {
        private SurfaceGround.SiteState site;
        private UnityEngine.Vector3 stand;
        private int technology, item, recipes, seconds;
        private bool funded;
        private string reason;
        internal long Until { get; private set; }

        internal void Clear() { seconds = 0; Until = 0; reason = null; }

        internal int Failed(long now, PlanetFactory factory, UnityEngine.Vector3 position, int tech,
            int product, int unlocked, bool ready, string cause)
        {
            bool repeated = seconds > 0 && now <= Until + 10800 && product == item && cause == reason &&
                SameSite(factory, position, tech, unlocked, ready);
            seconds = repeated ? Math.Min(60, seconds * 2) : 10;
            site = new SurfaceGround.SiteState(factory);
            if (!repeated) stand = position;
            technology = tech; item = product; recipes = unlocked; funded = ready; reason = cause;
            Until = now + 60L * seconds;
            return seconds;
        }

        internal bool SameSite(PlanetFactory factory, UnityEngine.Vector3 position, int tech, int unlocked, bool ready)
        {
            return technology == tech && recipes == unlocked && funded == ready &&
                (position - stand).sqrMagnitude <= 6.25f && site.Matches(factory);
        }

        internal string Message(string techName, long tick)
        {
            return techName + " · " + reason + "\n" + Math.Max(1, (Until - tick + 59) / 60) + "초 뒤 부지 재확인";
        }
    }

    // Campaign-local observations. No state is selected by seed or stored on the player.
    internal sealed partial class PhaseAState
    {
        private readonly GameData game;
        private readonly GameHistoryData history;
        private readonly Player actor;
        private readonly PlanetData home;
        private readonly bool physicalLayerOnly;
        internal readonly PlanetFactory Factory;
        internal readonly List<int> Early=new List<int>();
        internal ProductionChain OpeningQuote;
        internal readonly Dictionary<int,int[]> MaterialGates=new Dictionary<int,int[]>();
        internal readonly HashSet<int> Unavailable=new HashSet<int>();
        internal string Blocker;
        private readonly Dictionary<int,string> parkedOre=new Dictionary<int,string>();
        private long nextOreCheck;
        internal void ParkOre(int item)
        {
            parkedOre[item]=OreExpedition.ScanEvidence(actor,item);
            Blocker=LayoutPlanner.ItemName(item)+" 원료 공급 대기 · T1605 일정 지연";
        }
        internal bool WaitingFor(int item) { return parkedOre.ContainsKey(item); }
        internal bool OreChanged()
        {
            if (parkedOre.Count==0 || GameMain.gameTick<nextOreCheck) return false;
            nextOreCheck=GameMain.gameTick+600;
            bool changed=false;
            foreach (var pair in parkedOre.ToArray())
                if (OreExpedition.ScanEvidence(actor,pair.Key)!=pair.Value)
                { parkedOre.Remove(pair.Key); changed=true; }
            return changed;
        }
        internal int[] Gates(int id)
        {
            int[] selected;
            return P.StandardInputs(id).Concat(MaterialGates.TryGetValue(id,out selected) ? selected : new int[0])
                .Distinct().ToArray();
        }
        internal bool FitsDeadline(long ticks)
        {
            if (!Local(Factory)) return false;
            if (history.TechUnlocked(1605)) return true;
            long committedTicks=6L*committed.Sum(j=>j.Unbuilt().Count());
            long mandatory=0;
            foreach (int id in Early.Where(i=>!history.TechUnlocked(i)))
            {
                var tech=LDB.techs.Select(id);
                if (!tech.IsLabTech && tech.Items!=null)
                {
                    long hashes=DysonForecast.HashesRemaining(tech,history.TechState(id));
                    for (int i=0; i<tech.Items.Length; ++i)
                    {
                        int item=tech.Items[i];
                        long units=ResearchSupply.ItemsNeeded(hashes,tech.ItemPoints[i],actor.mecha.lab.itemPoints.GetCount(item));
                        var r=LDB.items.Select(item).maincraft;
                        if (r!=null && r.Handcraft)
                            mandatory+=(long)Math.Ceiling(Math.Max(0L,units-actor.package.GetItemCount(item))*
                                (double)r.TimeSpend/Math.Max(.01,actor.mecha.replicateSpeed)/r.ResultCounts[Array.IndexOf(r.Results,item)]);
                    }
                }
                if (!P.Slack(P.Deadline(id)-GameMain.gameTick,committedTicks,mandatory,ticks)) return false;
            }
            long elapsed=GameMain.gameTick-P.Scheduled(0);
            return Early.Count>0 && P.OnTime(elapsed) && P.Slack(2051999-elapsed,committedTicks,mandatory,ticks);
        }

        internal PhaseAState(GameData game, Player actor, PlanetData home, bool physicalLayerOnly)
        {
            this.game=game; this.actor=actor; this.home=home; this.physicalLayerOnly=physicalLayerOnly;
            Factory=home.factory; history=game.history;
        }
        internal bool Bound
        {
            get { return AutomationActor.IsCompanion && physicalLayerOnly && actor == AutomationActor.Current &&
                GameMain.data == game && game.history == history && GameMain.history == history && history != null &&
                home.factory == Factory && Factory != null && Factory.gameData == game; }
        }
        internal bool Local(PlanetFactory factory)
        {
            return Bound && factory == Factory && actor.factory == Factory && AutomationActor.Planet == home &&
                !GameMain.isPaused && actor.isAlive && !actor.sailing && !actor.warping &&
                !InterplanetaryFlight.LandingPending(actor) && HasController(actor,game) &&
                !actor.controller.actionBuild.active && actor.inhandItemId == 0;
        }

        internal static bool HasController(Player player, GameData game)
        {
            if (player==null || !player.isAlive || game==null || game!=GameMain.data) return false;
            var controller=player.controller;
            if (object.ReferenceEquals(controller,null) || controller.actionBuild==null) return false;
            // An actor with a scene object always needs a live Unity component, even
            // if that object was destroyed. A managed-only actor has no GameObject.
            return controller!=null || object.ReferenceEquals(player.gameObject,null) &&
                controller.player==player && controller.gameData==game;
        }

        private sealed class Epoch
        {
            internal readonly P.Watch Clock = new P.Watch();
            internal long Generation, Progress, High, Last, DischargeAt=-1;
            internal P.Stage Stage;
            internal readonly HashSet<string> Attempts = new HashSet<string>();
            internal ProductionSiteUnavailable Failure;
        }
        private readonly Dictionary<string,Epoch> clocks = new Dictionary<string,Epoch>();
        private long last = -1, generation, dispatched = -1;
        internal int Topic, Level, BlockedInput;
        internal long Hashes;
        internal bool Claim()
        {
            if (!Local(Factory) || dispatched == GameMain.gameTick) return false;
            dispatched = GameMain.gameTick;
            return true;
        }

        internal bool Discontinuous(long tick) { return !Bound || last>tick; }
        internal void Observe(long tick)
        {
            if (Discontinuous(tick))
            {
                clocks.Clear(); stuck.Clear(); ClearBills(); ResetRates(); ResetTrace(); ResetPower(); parkedOre.Clear(); committed.Clear();
                FactoryStock.ResetOwned(Factory);
                last = dispatched = -1;
                if (!Bound) return;
            }
            if (GameMain.isPaused || tick == last) return;
            last = tick;
            int topic=history.currentTech, level=topic==0 ? 0 : history.TechState(topic).curLevel;
            if (Topic != topic || Level != level)
            {
                // A production chain can outlive the study using it. Its clock keeps the deadline,
                // but hash counts are local to a topic and level.
                foreach(var key in clocks.Where(p=>p.Value.DischargeAt<0).Select(p=>p.Key).ToArray()) clocks.Remove(key);
                foreach(var watch in clocks.Values) watch.High=0;
                if(clocks.Count>0) UnityEngine.Debug.Log("DSP Layout Planner site search: clock hash reset tick="+tick+
                    " topic="+Topic+"/"+Level+" next="+topic+"/"+level+" clocks="+clocks.Count);
                ResetTrace(); Topic=topic; Level=level;
            }
            Hashes = topic==0 ? 0 : history.TechState(topic).hashUploaded;
            foreach (var watch in clocks.Values)
                Sample(watch,0,-1);
            if (Unpaid.Count==0 && !TrackingRates) flows.Clear();
            else if (Local(Factory) && Factory.factorySystem != null) ObserveFlows(tick);
        }
        private void Sample(Epoch watch, long evidence, long eta)
        {
            if (Hashes > watch.High || evidence > watch.Last)
            {
                watch.High=Math.Max(watch.High,Hashes);
                watch.Last=Math.Max(watch.Last,evidence);
                watch.Progress++; watch.Attempts.Clear();
            }
            watch.Stage=watch.Clock.Sample(GameMain.gameTick,watch.Generation,watch.Progress,eta);
        }
        private Epoch Watch(string key, long evidence=0, long eta=-1)
        {
            Epoch watch;
            if (!clocks.TryGetValue(key,out watch))
            {
                if (clocks.Count >= 128) clocks.Remove(clocks.OrderBy(x=>x.Value.Generation).First().Key);
                clocks.Add(key,watch=new Epoch { Generation=++generation });
            }
            Sample(watch,evidence,eta);
            return watch;
        }
        private static string RowKey(ProductionSiteUnavailable error, int product)
        {
            var d = error.Diagnostic;
            return "row/"+product+"/"+(d == null ? error.FailedRecipe+"/0" : d.Recipe+"/"+d.Grid);
        }

        // Research moving forward rewinds every clock below, although it says
        // nothing about a paid row that meets the same refusal over and over.
        // The crew that would build missing power waits for the dark row itself,
        // so that row steps aside after two minutes. Any other row does after ten
        // minutes of refusals without a part of its own placed. The machines stay.
        private sealed class Refusal { internal int Paid; internal long Waited, Last, Aside=-1; }
        private readonly Dictionary<Tuple<string,SavedWork>,Refusal> stuck = new Dictionary<Tuple<string,SavedWork>,Refusal>();
        internal bool Stuck(ProductionSiteUnavailable error, int product)
        {
            if (!Local(Factory)) return false;
            if (error.PaidRowDark || error.WaitExpired) return true;
            long tick=GameMain.gameTick;
            foreach (var old in stuck.Where(p=>tick<p.Value.Last || tick-p.Value.Last>216000).Select(p=>p.Key).ToArray()) stuck.Remove(old);
            var work=error.PaidWork;
            var key=Tuple.Create(RowKey(error,product),work);
            int paid=work==null || work.Issued==null ? 0 : work.Issued.Count(v=>v);
            Refusal row;
            if (!stuck.TryGetValue(key,out row)) stuck.Add(key,row=new Refusal { Paid=paid, Last=tick });
            // Two owners may ask about the same failure in one tick.
            else if (row.Aside==tick) return true;
            else if (row.Aside>=0 || paid>row.Paid) { row.Paid=paid; row.Waited=0; row.Aside=-1; }
            // Other crews take turns in between. Their time is not this row's wait.
            else row.Waited+=Math.Min(600,tick-row.Last);
            row.Last=tick;
            // A fuel belt without a free share does not come back by waiting. Neither does a taken
            // port, nor the ground under another machine.
            if (row.Waited<(error.Message.StartsWith(AutoBuilder.FuelBeltChanged,StringComparison.Ordinal) ? 7200 :
                error.Message.StartsWith(AutoBuilder.BoxLinkChanged,StringComparison.Ordinal) ||
                error.Message.IndexOf("부품과 겹쳐",StringComparison.Ordinal)>=0 ? 3600 : 36000)) return false;
            row.Aside=tick;
            UnityEngine.Debug.Log("DSP Layout Planner site search: paid row put aside tick="+tick+" "+key.Item1+
                " waited="+row.Waited+" parts="+paid+" reason="+error.Message.Replace('\n',' '));
            return true;
        }
        internal bool Capture(ProductionSiteUnavailable error, int product)
        {
            if (!Local(Factory)) return false;
            var watch=Watch(RowKey(error,product));
            watch.Failure=error.Copy();
            return Refused(error as RejectedSorterSite) || watch.Stage==P.Stage.Replan;
        }

        // Research moving forward rewinds every clock above, although it says
        // nothing about a sorter that the game refuses at each open socket.
        // Count the attempts made on the spot, so a courier trip in between
        // neither shortens nor extends the wait.
        private const int RefusalLimit=100;
        private BuildPreview refusedArm;
        private long lastRefusal;
        private int refusals;
        private bool Refused(RejectedSorterSite error)
        {
            if (error==null || error.Arm==null) return false;
            long tick=GameMain.gameTick;
            if (error.Arm!=refusedArm || tick<lastRefusal) { refusedArm=error.Arm; refusals=0; lastRefusal=-1; }
            if (tick==lastRefusal) return refusals>=RefusalLimit;
            lastRefusal=tick;
            if (++refusals==RefusalLimit)
            {
                var arm=error.Arm;
                var choice=SorterPlacement.Select(Factory,arm);
                UnityEngine.Debug.Log("DSP Layout Planner site search: sorter given up tick="+tick+" filter="+arm.filterId+
                    " from="+arm.inputObjId+"/"+arm.inputFromSlot+"@"+arm.lpos+" to="+arm.outputObjId+"/"+arm.outputToSlot+"@"+arm.lpos2+
                    " native="+(choice==null ? "none" : choice.condition+" "+choice.inputObjId+"/"+choice.inputFromSlot+">"+
                        choice.outputObjId+"/"+choice.outputToSlot+"@"+choice.lpos+">"+choice.lpos2)+" reason="+error.Message);
            }
            return refusals>=RefusalLimit;
        }
        internal void PaidProgress(int product,SavedWork work,BuildPreview[] parts)
        {
            if (work==null || !work.ByCompanion || work.PaidOnly || work.Retiring ||
                work.Planet!=home.id || work.Issued==null || work.Owners==null || work.Parts==null) return;
            var watches=clocks.Where(p=>p.Key.StartsWith("row/"+product+"/")).Select(p=>p.Value).ToArray();
            if (watches.Length==0) return;
            // Only native placement receipts count. Repricing, walking in place and the
            // ghost-to-building transition cannot issue another credit for this token.
            int paid=0;
            for (int i=0; i<work.Parts.Length; ++i)
                if (work.Issued[i] && work.Owners[i]!=0 && ConstructionRecovery.Matches(Factory,work.Owners[i],work.Parts[i]))
                    ++paid;
            if (paid>0 && parts.Any(p=>p.objId<0))
                foreach (var watch in watches) Sample(watch,paid,-1);
        }
        internal bool WaitForDischarge(int product,int recipe,int outlet,long eta)
        {
            string key="discharge/"+product+"/"+recipe+"/"+outlet;
            var watch=Watch(key,0,eta);
            long now=GameMain.gameTick;
            if(watch.DischargeAt<0) watch.DischargeAt=now;
            // Hashes keep the ordinary grace period, but cannot prove this outlet delivered.
            if(watch.DischargeAt==long.MaxValue) return false;
            if(now-watch.DischargeAt<108000) return watch.Stage!=P.Stage.Replan;
            UnityEngine.Debug.Log("DSP Layout Planner site search: wait ended item="+product+
                " for=discharge ticks="+(now-watch.DischargeAt)+" cause=empty-outlet entity="+outlet);
            watch.DischargeAt=long.MaxValue;
            return false;
        }
        internal void Discharged(int product,int recipe)
        {
            string key="discharge/"+product+"/"+recipe+"/";
            foreach (var id in clocks.Keys.Where(k=>k.StartsWith(key)).ToArray()) clocks.Remove(id);
        }

        private readonly Dictionary<int,HashSet<int>> orders = new Dictionary<int,HashSet<int>>();
        private readonly HashSet<Tuple<int,int>> shortages = new HashSet<Tuple<int,int>>();
        internal void Bill(int order, int item, int units)
        {
            if (!P.KitItem(item) || !Local(Factory)) return;
            HashSet<int> entries;
            if (!orders.TryGetValue(order,out entries))
            {
                if (orders.Count >= 2) return;
                orders.Add(order, entries=new HashSet<int>());
            }
            entries.Add(item);
            FactoryStock.InstallationNeeds(Factory).SetBill(order,item,units);
        }
        internal void Shortage(int order, int item, int units)
        {
            var kit=FactoryStock.InstallationNeeds(Factory);
            if (shortages.Add(Tuple.Create(order,item))) kit.Record(item,units);
            if (kit.Due(item)==0) Bill(order,item,units);
        }
        internal void Release(int order, int item=0)
        {
            HashSet<int> entries;
            shortages.RemoveWhere(k=>k.Item1==order && (item==0 || k.Item2==item));
            if (!orders.TryGetValue(order,out entries)) return;
            foreach (int id in entries.Where(id=>item==0 || id==item).ToArray())
            {
                FactoryStock.InstallationNeeds(Factory).SetBill(order,id,0);
                entries.Remove(id);
            }
            if (entries.Count==0) orders.Remove(order);
        }
        internal void ClearBills()
        {
            foreach (int order in orders.Keys.ToArray()) Release(order);
            shortages.Clear();
        }
        internal bool CanBuild(BuildPreview[] parts)
        {
            if (!Local(Factory) || parts.Any(p=>!history.ItemUnlocked(p.item.ID))) return false;
            var budget=new ConstructionBudget(actor,new SurfaceSupply(home,history,FactoryStock.In(Factory)));
            bool covered;
            double minutes=budget.Estimate(parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count()),out covered);
            return covered && minutes>=0 && !double.IsInfinity(minutes);
        }
    }

    internal sealed partial class DysonResearch : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly GameData game = GameMain.data;
        private readonly GameHistoryData history = GameMain.history;
        private readonly Player player = AutomationActor.Current;
        private readonly StarData star = AutomationActor.Star;
        private readonly PlanetData home = AutomationActor.Planet;
        private TechProto[] technologies;
        private HashSet<int> freightUpgrades;
        private Dictionary<int, long> foreignOreDemand;
        private readonly Dictionary<int, long> productionDemand = new Dictionary<int, long>();
        private TechProto lastSelected;
        private readonly FactoryExpansion expansion;
        internal CompanionSupport Support;
        private readonly List<SurfaceOutlet> supplies = new List<SurfaceOutlet>();
        private readonly HashSet<int> matrixFallback = new HashSet<int>();
        private readonly HashSet<int> sizedMatrices = new HashSet<int>();
        private readonly HashSet<int> importedMatrixBatches = new HashSet<int>();
        private readonly HashSet<int> fundedStudyLots = new HashSet<int>();
        private readonly ResearchSupply.ShipmentReview shipments=new ResearchSupply.ShipmentReview();
        private long nextShipmentCheck;
        private ResearchSupply.StudyBatch currentBatch;
        private readonly HashSet<int> studyFreightTried = new HashSet<int>();
        private readonly Dictionary<int, double> matrixRateLimits = new Dictionary<int, double>();
        private TechProto active;
        private ProductionChain chain;
        private int optionalMatrix;
        private int lineItem;
        private double lineRate;
        private AutoBuilder research;
        private AutoBuilder labBuilder;
        private ConstructionRecovery labRecovery;
        private BuildPreview plannedLab;
        private ResearchLab lab;
        private bool labSurveyed, attemptedLabBuild;
        private long nextParallelLabSurvey;
        private SurfaceWalk exitWalk;
        private UnityEngine.Vector3 lastSiteFailure;
        private long firstSiteFailure, nextExitCheck;
        private long nextExitFlight;
        private int exitSweep;
        private readonly StudySiteReview siteReview = new StudySiteReview();
        private int lastRunningResearchers;
        private readonly Dictionary<Tuple<int,int>,long> nextLabInletSurvey = new Dictionary<Tuple<int,int>,long>();
        private DysonLaunch launch;
        private DysonLaunch preparation;
        private DysonSphereLayer growingLayer;
        private readonly LaunchContext launchOrder;
        private readonly PhaseCPolicy.Preparation preparationClock=new PhaseCPolicy.Preparation();
        private long bandTick=-1, observedRevision=-1, nextLaunchReview, nextAbsorptionReview;
        private bool launchUrgent;
        private int plannedLatitude = -1;
        private long nextPreparationSurvey;
        private Func<int, long, double, double, bool> launchImprovesSchedule;
        private IAutomaticConstruction expedition;
        private RemoteProject terrainOrder;
        private int terrainItem;
        private bool terrainFreight;
        private bool matrixFreight;
        private int freightTopic, freightLevel, terrainTopic, terrainLevel;

        private void BindShipment()
        {
            freightTopic=active==null ? 0 : active.ID;
            freightLevel=selectedLevel;
        }

        private bool ShipmentCurrent()
        {
            return active!=null && freightTopic==active.ID && freightLevel==selectedLevel &&
                history.currentTech==freightTopic && history.TechState(freightTopic).curLevel==freightLevel &&
                !ResearchDone(active);
        }
        private long nextTick, nextBackgroundSurvey;
        private long nextDeliveryCheck, nextPassingPickup, deliveryUntil, partialDeliveryHashes;
        private long nextStudyStockCheck, stalledStudyWindow;
        private bool fetchingResearchStock;
        private bool yieldingAfterStudyDelivery;
        private readonly ResearchSupply.StudyProgress studyProgress = new ResearchSupply.StudyProgress();
        private readonly PhaseAState phaseA;
        internal PhaseAState CampaignPhase { get { return Phase; } }
        private PhaseAState Phase { get { return phaseA != null && phaseA.Local(home.factory) ? phaseA : null; } }
        private bool studyStalled;
        private long retryResearchRoute;
        private string backgroundNote;
        private long remainingStructure, remainingCells;
        private bool missionFirst, forecastPowered;
        private int targetLatitude = FullSpherePlan.RequiredLatitude;
        private readonly Dictionary<int, long> forecastStock = new Dictionary<int, long>();
        private static readonly int[] SphereProducts = { 1503, 1501, 1502, 1802, 1305, 1125, 1303, 2312, 2311 };
        private static readonly int[] ScienceEquipment = { 2901, 2001, 2011 };
        private int selectedLevel;
        private string timing;
        private string queueDecision;
        private long labStatusUntil;
        private int labStatusTech;
        private string labStatus;
        private readonly Dictionary<int, double> launcherLimits = new Dictionary<int, double>();
        private long nextLauncherSurvey;
        internal string MatrixStatus { get; private set; }

        private WorkCaption workCaption;
        public string Status { get; private set; }
        internal string ScheduleStatus
        {
            get
            {
                if (launch != null || Complete) return null;
                if (temporaryStudy > 0 && active != null && history.currentTech == temporaryStudy)
                    return string.Format("{0} 공급 공사 중 · {1} {2:N0}/{3:N0} 해시", active.name,
                        LDB.techs.Select(temporaryStudy).name,history.TechState(temporaryStudy).hashUploaded,history.TechState(temporaryStudy).hashNeeded);
                string forecast = queueDecision == null || timing == null ? queueDecision ?? timing : queueDecision + "\n" + timing;
                if (active == null || history.currentTech != active.ID) return forecast;
                var state = history.TechState(active.ID);
                long remaining = DysonForecast.HashesRemaining(active, state);
                if (remaining <= 0) return forecast;
                string progress = string.Format("연구 진행 {0:N0}/{1:N0} 해시", state.hashUploaded, state.hashUploaded + remaining);
                if (active.IsLabTech && player.factory != null && player.factory == home.factory && active.Items != null)
                    progress += "\n" + LabStatus();
                if (active.Items != null && active.Items.Length > 0 && active.ItemPoints != null && active.ItemPoints.Length == active.Items.Length)
                {
                    long paid = ResearchSupply.FundedHashes(active.ItemPoints, i => player.mecha.lab.itemPoints.GetCount(active.Items[i]));
                    progress += string.Format(" · 남은 {0:N0}해시 중 기체 연구비 선납 {1:N0}해시", remaining, Math.Min(remaining, paid));
                }
                if (expansion.Job == null && expedition == null && labBuilder == null &&
                    (preparation == null || !preparation.Preparing) && nextBackgroundSurvey > GameMain.gameTick)
                    progress += string.Format(" · 공장 재조사 {0}초 후", (nextBackgroundSurvey - GameMain.gameTick + 59) / 60);
                return forecast == null ? progress : progress + "\n" + forecast;
            }
        }

        private string LabStatus()
        {
            if (labStatusTech == active.ID && GameMain.gameTick < labStatusUntil) return labStatus;
            labStatusTech = active.ID;
            labStatusUntil = GameMain.gameTick + 60;
            var system = home.factory.factorySystem;
            if (system == null || system.labPool == null) return labStatus = "";
            var units = system.labPool.Take(system.labCursor).Where(u => u.id > 0).ToArray();
            var readers = units.Where(u => u.researchMode && u.techId == active.ID).ToArray();
            var counts = new List<string>();
            foreach (int item in active.Items)
            {
                var recipe = LDB.items.Select(item).maincraft;
                if (recipe == null) continue;
                var producers = units.Where(u => !u.researchMode && u.recipeId == recipe.ID).ToArray();
                var stores = home.factory.factoryStorage;
                long stored = 0;
                for (int i = 1; stores != null && stores.storagePool != null && i < stores.storageCursor && i < stores.storagePool.Length; i++)
                    if (stores.storagePool[i] != null && stores.storagePool[i].id == i)
                        stored += stores.storagePool[i].GetItemCount(item);
                counts.Add(string.Format("{0} 제조 {1}/{2} · 창고 {3:N0}개", LayoutPlanner.ItemName(item),
                    producers.Count(u => u.replicating && FactorySurvey.NetworkFraction(home.factory.powerSystem,u.pcId,u.entityId) > 0),
                    producers.Length, stored));
            }
            counts.Add(string.Format("연구 가동 {0}/{1}곳", readers.Count(u => u.replicating &&
                FactorySurvey.NetworkFraction(home.factory.powerSystem,u.pcId,u.entityId) > 0), readers.Length));
            return labStatus = string.Join("  |  ", counts.ToArray());
        }
        public bool Complete { get; private set; }
        public bool Travelling
        {
            get { return expansion.Freight != null && expansion.Freight.Travelling || expedition is IInterplanetaryRun && ((IInterplanetaryRun)expedition).Travelling || launch != null && launch.Travelling; }
        }

        private readonly bool stopAtMission;
        private readonly bool physicalLayerOnly;

        internal DysonResearch() : this(false) { }

        internal DysonResearch(bool stopAtMission)
        {
            this.stopAtMission = stopAtMission;
            physicalLayerOnly = !stopAtMission && RemoteIndustry.Current != null;
            if (AutomationActor.IsCompanion && physicalLayerOnly && player == AutomationActor.Current &&
                GameMain.data == game && history != null && home != null && home.factory != null &&
                PhaseAState.HasController(player,game))
                phaseA = new PhaseAState(game,player,home,physicalLayerOnly);
            if (phaseA!=null)
            {
                phaseA.Controller=this;
                RemoteIndustry.Current.Campaign=phaseA;
                RemoteIndustry.Current.LocalRoutes.Restore(player,home.factory,RemoteIndustry.Current,this);
            }
            if (phaseA!=null) launchOrder=RemoteIndustry.Current.Launch;
            expansion = new FactoryExpansion(productionDemand) { Phase = phaseA };
            RefreshForecast();
            RestoreStudyQueue();
            if(pendingReader!=null)
            {
                try { RestoreReader(pendingReader); }
                catch(Exception ex) { BlockRecord.Drop("reader "+ex.Message); }
                pendingReader=null;
            }
            Status = string.Format("다이슨 스피어 선행 연구 · {0}개", technologies.Length);
        }

        private bool FitsFeedRepair(AutoBuilder repair)
        {
            // Do not interrupt the first matrix line just to manufacture a
            // second mine for a working inlet. A stocked drill or belt can go now.
            if(chain!=null && lab==null && active!=null && active.IsLabTech && !repair.HasMiningEquipment())
                return false;
            return (labBuilder==null || labBuilder.LeavesRoomFor(repair)) &&
                (research==null || research.LeavesRoomFor(repair)) &&
                (chain==null || chain.LeavesRoomFor(repair)) &&
                (expansion.Chain==null || expansion.Chain.LeavesRoomFor(repair)) &&
                (expansion.Box==null || expansion.Box.LeavesRoomFor(repair));
        }

        private long nextOverlapQuote;
        private void RefreshFreightPrices()
        {
            var owner=RemoteIndustry.Current;
            owner.UpdateRates(foreignOreDemand,productionDemand,Math.Max(10,(P.Scheduled(36*216000L)-GameMain.gameTick)/3600d));
            if (history.TechUnlocked(1605) && StationSupply.HasOwnedHub(home))
                owner.PriceOverlap(home,foreignOreDemand,productionDemand,KnownSources(),MatrixProfile>0 ? MatrixProfile : 40);
            if (SharedShift && owner.ScalingSupply) owner.RepriceScale(home);
            nextOverlapQuote=GameMain.gameTick+3600;
        }

        private void RefreshForecast()
        {
            nextIndustryGateQuote = 0;
            timing = null;
            var forecast = new DysonForecast { PhysicalLayerOnly = physicalLayerOnly, Phase=Phase, LaunchOrder=launchOrder };
            forecast.Calculate(true);
            technologies = BootstrapPolicy.Prioritize(forecast.GetResearchOrder(), tech => tech.ID).ToArray();
            if (Phase!=null && !history.TechUnlocked(1605))
                technologies=Phase.Early.Select(LDB.techs.Select).Where(t=>t!=null && !ResearchDone(t))
                    .Concat(technologies).GroupBy(t=>t.ID).Select(g=>g.First()).ToArray();
            freightUpgrades=forecast.OptionalFreight;
            foreignOreDemand = forecast.GetForeignOreDemand(player.factory);
            productionDemand.Clear();
            foreach (var entry in forecast.GetProductionDemand()) productionDemand.Add(entry.Key, entry.Value);
            expansion.LauncherOrders.Clear();
            foreach (var kit in forecast.LaunchKits) expansion.LauncherOrders[kit.Key]=kit.Value;
            remainingStructure = forecast.StructureRemaining;
            remainingCells = forecast.CellsRemaining;
            if(physicalLayerOnly && RemoteIndustry.Current!=null)
                RemoteIndustry.Current.Stars.Target(home,remainingStructure,remainingCells);
            missionFirst = forecast.MissionFirst;
            forecastPowered = missionFirst && HasDysonPower();
            targetLatitude = forecast.TargetLatitude;
            refreshAfterTrip=false;
            if (Scaling) RefreshFreightPrices();
            launcherLimits.Clear();
            forecastStock.Clear();
            foreach (var item in SphereProducts) forecastStock[item] = PhysicalStock(item);
            expansion.TrackUnlocks(technologies);
        }

        // Record the native queue *after* our own actions. Only edits between samples
        // count as outside changes. A level advance consumes exactly one prefix.
        private int[] priorQueue=new int[0];
        private int priorTopic, priorLevel, previousCompletion;
        private long priorTick=-1, priorHashes, nextAwayReview, latestReview=-1, gapStart, returnBy;
        private bool queueEdited, atHomePrep, gapLate;
        // The reader follows the native head. Keep the campaign's next
        // unlock separate, including when all native slots are occupied.
        private int plannedStudy;
        private readonly HashSet<int> queuedHere=new HashSet<int>();
        private readonly HashSet<int> beforeWork=new HashSet<int>();
        private long nextAppend;
        private readonly Dictionary<int,long> deferredStudy=new Dictionary<int,long>();
        private bool WorkingStudy(int topic)
        {
            return topic>0 && topic==history.currentTech && (queueEdited ? temporaryStudy==0 :
                OwnsQueuedStudy(topic,automaticStudy,history.techQueueLength,false,temporaryStudy));
        }

        private void CheckRemoved(int id,long now,bool done)
        {
            if(id<=0 || history.TechInQueue(id) ||
                done && id==priorTopic || history.TechUnlocked(id)) return;
            deferredStudy[id]=now+36000;
        }

        // A native pop advanced exactly our two entries. Reconcile the
        // completed job before binding the new head, preserving any walk.
        private void ResumeStationStudy()
        {
            var topic=LDB.techs.Select(history.currentTech);
            if(topic==null || !topic.IsLabTech || ResearchDone(topic)) return;
            automaticStudy=topic.ID;
            ConstructionRecovery.StudyQueue(game,automaticStudy,0);
            if(active==null && research==null && localFreight!=null && localFreight.Blocks!=null)
            {
                active=lastSelected=topic;
                selectedLevel=history.TechState(topic.ID).curLevel;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: study queue resumed tick="+GameMain.gameTick+
                " topic="+automaticStudy);
        }

        // Native history permits a queued parent. Append only to our own
        // nearly completed head, never to a request or a temporary bridge.
        private void AppendStationStudy(long now)
        {
            if(now<nextAppend || !physicalLayerOnly || queueEdited || temporaryStudy!=0 ||
                history.techQueueLength!=1 || history.currentTech==0 || history.currentTech!=automaticStudy ||
                automaticStudy!=1605 && !history.TechUnlocked(1605) || history.TechUnlocked(3504) ||
                home==null || player.factory!=home.factory || home.factory==null || home.factory.factorySystem==null ||
                active==null || active.ID!=automaticStudy || !active.IsLabTech || !queuedHere.Contains(automaticStudy)) return;
            nextAppend=now+60;
            var blocks=localFreight==null ? null : localFreight.Blocks;
            bool station=blocks!=null && blocks.HasReader;
            long left=DysonForecast.HashesRemaining(active,history.TechState(active.ID));
            if(left>(station ? 1800L : 900L)*Math.Max(1,history.techSpeed) || left<=0 ||
                blocks!=null && (blocks.Revoked || blocks.RequestedStudy(active.ID))) return;
            // While the courier still serves these labs, a second queue
            // entry can disable a delivery. First ensure the head can finish
            // entirely on paid sets on the same floors, including T1605.
            if(!station)
            {
                var account=PaidWindow(active,1800);
                long paid=account.Powered.Sum(row=>ResearchSupply.FundedHashes(account.Costs,i=>row[i]));
                if(paid<left) return;
            }
            nextAppend=now+300;
            foreach(int id in BlockStudies())
            {
                long until;
                if(id==active.ID || id==DysonForecast.StressTech || !history.CanEnqueueTech(id) ||
                    deferredStudy.TryGetValue(id,out until) && now<until || blocks!=null && blocks.RequestedStudy(id)) continue;
                var next=LDB.techs.Select(id);
                if(next==null || !next.IsLabTech || ResearchDone(next) || next.Items==null ||
                    !StudyParents(next).All(p=>p==active.ID || history.TechUnlocked(p))) continue;
                if(station ? !next.Items.All(blocks.StudySource) && !CubesReady(next,blocks) :
                    !FundedInBackground(next) && !next.Items.All(item=>MissingItems(next,item)<=ResearchStock(item))) continue;
                history.EnqueueTech(id);
                if(history.TechInQueue(id))
                    UnityEngine.Debug.Log("DSP Layout Planner site search: study tick="+now+" ahead="+id+
                        " head="+active.ID+" left="+left+" station="+station);
                return;
            }
        }

        private void AppendStudy(long now)
        {
            if(!queueEdited || temporaryStudy!=0 || !AutomationActor.IsCompanion || player.factory==null ||
                home==null || player.factory!=home.factory || player.factory.factoryStorage==null ||
                history.techQueueLength==0 || technologies==null || now<nextAppend) return;
            nextAppend=now+300;
            var blocks=localFreight==null ? null : localFreight.Blocks;
            var plan=blocks==null ? technologies.AsEnumerable() :
                BlockStudies().Select(i=>LDB.techs.Select(i)).Concat(technologies);
            var next=plan.FirstOrDefault(t=>t!=null && !ResearchDone(t) && !freightUpgrades.Contains(t.ID) &&
                StudyParents(t).All(history.TechUnlocked));
            if(next==null) { plannedStudy=0; return; }
            var required=SupplyPrerequisite(next,new HashSet<int>()) ?? next;
            plannedStudy=required.ID;
            long until;
            if(history.currentTech==0 || beforeWork.Any(id=>!queuedHere.Contains(id)) ||
                history.TechInQueue(plannedStudy) ||
                deferredStudy.TryGetValue(plannedStudy,out until) && now<until ||
                !history.CanEnqueueTech(plannedStudy)) return;
            history.EnqueueTech(plannedStudy);
            if(history.TechInQueue(plannedStudy))
                UnityEngine.Debug.Log("DSP Layout Planner site search: study tick="+now+" appended="+plannedStudy);
        }

        private string gapReason;
        private int gapTopic, gapLevel, gapColor, gapPrevious, spanTopic, spanLevel, spanColor;
        private IAutomaticConstruction gapJob;
        private ResearchSupply.GapClock gapClock=new ResearchSupply.GapClock();
        private bool Scaling { get { return phaseA!=null && phaseA.Bound && RemoteIndustry.Current!=null &&
            RemoteIndustry.Current.Campaign==phaseA; } }

        private bool refreshAfterTrip;
        private long fundingSignal;
        private long ServedFunding()
        {
            // Check a possible new arrival without re-running the planner or
            // treating the sum across floors as a valid payment.
            var f=home.factory;
            var sys=f.factorySystem;
            long signal=0;
            for (int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                if (unit.id!=i || !unit.researchMode || unit.matrixServed==null ||
                    FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,unit.entityId)<.1) continue;
                signal=unchecked(31*signal+unit.entityId);
                foreach (int points in unit.matrixServed) signal=unchecked(31*signal+points);
            }
            return signal;
        }
        private bool QueueUnchanged(int consumed)
        {
            if (history.techQueueLength!=priorQueue.Length-consumed) return false;
            for (int i=0;i<history.techQueueLength;i++)
                if (history.techQueue[i]!=priorQueue[i+consumed]) return false;
            return true;
        }
        private int waitingTopic,waitingInput;
        internal bool PlayerQueue { get { return queueEdited || history.currentTech==0 && history.techQueueLength>0; } }

        private void WaitForInput(int item,SurfaceOutlet[] known)
        {
            long now=GameMain.gameTick;
            int topic=history.currentTech;
            bool first=waitingTopic!=topic || waitingInput!=item;
            if(first)
            {
                waitingTopic=topic; waitingInput=item;
                CompanionNews.Tell("tech.wait",item,0,home.id);
                UnityEngine.Debug.Log("DSP Layout Planner site search: study waiting tick="+now+" topic="+topic+" item="+item);
            }
            nextTick=now+300;
            Status=LayoutPlanner.ItemName(item)+" 연구 재료 대기";
            if(expansion.Job!=null || chain!=null || research!=null || expedition!=null || labBuilder!=null ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return;
            var next=plannedStudy==0 || plannedStudy==topic ? null : LDB.techs.Select(plannedStudy);
            if(next==null && technologies!=null)
                next=technologies.FirstOrDefault(t=>t!=null && t.ID!=topic && !t.IsLabTech && !ResearchDone(t) &&
                    StudyParents(t).All(history.TechUnlocked));
            try
            {
                bool working=next!=null && !ResearchDone(next) && next.Items!=null &&
                    expansion.NextResearchPart(next,known,id=>Math.Max(0,MissingItems(next,id)-Collectable(id)));
                if(!working) working=expansion.NextSupplier(known);
                if(working && !first) Status=expansion.Status;
                if(!working) OfferSpareTurn(nextTick);
            }
            catch(InvalidOperationException error)
            {
                if(first) UnityEngine.Debug.Log("DSP Layout Planner site search: study supplier deferred "+error.Message);
            }
        }

        private void ReadQueue(long now)
        {
            if (priorTick>now)
            {
                priorQueue=new int[0]; priorTopic=previousCompletion=0;
                deferredStudy.Clear(); queuedHere.Clear(); plannedStudy=0; nextAppend=0; priorTick=-1;
                queueEdited=atHomePrep=refreshAfterTrip=false; nextAwayReview=returnBy=0; latestReview=-1;
                gapClock=new ResearchSupply.GapClock(); gapReason=null;
                stressLevel=0; budgetTick=-1; watches.Clear(); failedAt.Clear();
                tripRetry.Clear(); watchedTrip=null; checkLandings=true;
            }
            bool done=priorTopic!=0 && (history.TechState(priorTopic).curLevel>priorLevel ||
                history.TechUnlocked(priorTopic) && priorTopic!=DysonForecast.StressTech ||
                priorTopic==DysonForecast.StressTech && history.dysonNodeLatitude>=targetLatitude);
            if (done)
            {
                previousCompletion=priorTopic; nextAwayReview=0;
                if (expedition!=null || expansion.Freight!=null) refreshAfterTrip=true;
            }
            bool changed=priorTick<0 ? history.techQueueLength>0 && (history.currentTech!=automaticStudy || history.techQueueLength>1) :
                !QueueUnchanged(0) && (!done || !QueueUnchanged(1)) || !done && priorTopic!=0 &&
                (history.currentTech!=priorTopic || history.TechState(priorTopic).hashUploaded<priorHashes);
            if(changed)
            {
                if(priorTick>=0 && !done && priorTopic>0 && history.currentTech>0 && history.currentTech!=priorTopic)
                    CompanionNews.Tell("tech.changed",history.currentTech);
                foreach(int id in queuedHere) CheckRemoved(id,now,done);
                queueEdited=true;
            }
            if(changed || done) nextAppend=0;
            if(changed && waitingInput>0) nextTick=now;
            if(changed || done) queuedHere.RemoveWhere(id=>!history.TechInQueue(id));
            beforeWork.Clear();
            for(int i=0;i<history.techQueueLength;i++) beforeWork.Add(history.techQueue[i]);
            if(priorTick<0 && automaticStudy>0 && beforeWork.Contains(automaticStudy)) queuedHere.Add(automaticStudy);
            if(waitingTopic!=history.currentTech || priorTick<0) waitingTopic=waitingInput=0;
            // An explicit request is a player queue entry even if we previously
            // selected the same topic automatically, including after a reload.
            var rows=localFreight==null ? null : localFreight.Blocks;
            if(rows!=null && rows.RequestedStudy(history.currentTech))
            {
                queuedHere.Remove(history.currentTech);
                queueEdited=true;
            }
            if(queueEdited && history.techQueueLength==1 && history.currentTech>0 &&
                queuedHere.Contains(history.currentTech) && temporaryStudy==0)
            {
                queueEdited=false;
                automaticStudy=history.currentTech;
                ConstructionRecovery.StudyQueue(game,automaticStudy,0);
                UnityEngine.Debug.Log("DSP Layout Planner site search: study queue resumed tick="+now+" topic="+automaticStudy);
            }
            if(history.techQueueLength==0)
            {
                queueEdited=false;
                deferredStudy.Clear();
                plannedStudy=0;
            }
        }

        public void Tick()
        {
            // The home goes on working while the companion flies or stands at its bench. Its meter must not
            // stop: after a gap every machine counts with its full rating again.
            if(!GameMain.isPaused && player!=null && home!=null && home.factory!=null && AutomationActor.IsCompanion &&
                player==AutomationActor.Current && GameMain.gameTick%60==0)
                SurfacePower.ObserveStudyPower(home.factory,GameMain.gameTick);
            if(history!=null && (history.currentTech!=0 || studySeen==0 || expedition!=null)) studySeen=GameMain.gameTick;
            if(!GameMain.isPaused && player!=null && AutomationActor.IsCompanion &&
                FlightReturn.ForPilot(player).PayReturn(player,GameMain.gameTick)) return;
            // The drone pass can change the plan pool after TickWork's warm-up.
            // Keep the one-shot lab, power and supplier bids on their current turn.
            if(!GameMain.isPaused && player!=null && home!=null && player.factory==home.factory &&
                MuzzleClearance.WaitForGround(home.factory)) return;
            if(PlanCost.Enabled) PlanCost.Report();
            long campaignAt=PlanCost.Start();
            bool previous=RouteOptions.Active;
            bool keepPaid=history!=null && history.autoManageLabItems && AutomationActor.IsCompanion &&
                player==AutomationActor.Current && physicalLayerOnly && SharedShift;
            RouteOptions.Active=Scaling && AutomationActor.IsCompanion && physicalLayerOnly;
            try
            {
                TickScoped();
                if(studyReceipt!=null && !GameMain.isPaused && (player==null || !studyReceipt.Waiting(player.factory,GameMain.gameTick)))
                    studyReceipt=null;
                if(tidying!=null) Status=tidying.Status;
                if (Scaling && !GameMain.isPaused && player.isAlive && !Complete)
                    { long costAt=PlanCost.Start(); AutoBuilder.SurveyOnTheMove(player,GameMain.gameTick); PlanCost.End("movingSurvey",costAt); }
                if (launchOrder!=null && launchOrder.Parked && Status!=launchOrder.Conflict &&
                    (Status==null || !Status.StartsWith(launchOrder.Conflict)))
                    Status=launchOrder.Conflict+"\n"+Status;
            }
            catch(ForeignOrder error) { if (!DropForeign(error)) throw; }
            finally
            {
                // A new reader trip may switch off auto supply while the
                // worker is carrying a launch kit. Leave its paid cubes in
                // the mecha until native takeback can return all of them.
                if (keepPaid && !history.autoManageLabItems && !queueEdited && player==AutomationActor.Current &&
                    history.currentTech==DysonForecast.StressTech && player.mecha.lab!=null &&
                    player.mecha.lab.itemPoints!=null && !StudyCargo.CanReturnStudy(player.package,
                        player.mecha.lab.itemPoints.items,id=>LDB.items.Select(id)))
                    history.autoManageLabItems=true;
                if (RouteOptions.Counting && GameMain.gameTick%3600==0)
                    UnityEngine.Debug.Log("DSP route totals walk="+RouteOptions.WalkPops+" reused="+RouteOptions.Reused+
                        " planar="+RouteOptions.BeltPops+" prunes="+RouteOptions.Prunes+" pairs="+RouteOptions.Pairs+
                        " patches="+RouteOptions.Patches+" rectangular="+RouteOptions.Uniform);
                RouteOptions.Active=previous;
                PlanCost.End("campaign",campaignAt);
            }
        }

        // Nobody but this mod moves the companion, so another order is left
        // over from one of its own jobs. It used to end the campaign. Drop it
        // and go on, unless the same conflict keeps coming back.
        private long foreignSince;
        private int foreignOrders;
        private bool DropForeign(ForeignOrder error)
        {
            long now=GameMain.gameTick;
            if (!AutomationActor.IsCompanion || AutomationActor.Current!=player) return false;
            if (foreignOrders==0 || now<foreignSince || now-foreignSince>36000) { foreignSince=now; foreignOrders=0; }
            if (++foreignOrders>20) return false;
            UnityEngine.Debug.Log("DSP Layout Planner site search: foreign order dropped tick="+now+" "+error.Message);
            SurfaceWalk.Interrupted=player.currentOrder;
            player.ClearOrders();
            return true;
        }

        private LegacyCleanup.Reuse tidying;
        private long tidyUntil;
        private int tidyTopic;
        private bool shellTidying;
        private long shellDeadline;

        internal void StopTidying()
        {
            if(tidying==null) return;
            tidying.Dispose(); tidying=null;
        }

        // walking: the clean-up is on its own way to the site. That order is its own, not another job.
        private bool SpareTurn(bool walking=false)
        {
            var rows=localFreight==null ? null : localFreight.Blocks;
            return player.factory==home.factory && player.isAlive && !player.sailing && (!Complete || shellTidying) && HelpBoundary() &&
                RemoteIndustry.Current!=null && !RemoteIndustry.Current.PendingRemote &&
                (RemoteIndustry.Current.CollectionInterrupted==null || !RemoteIndustry.Current.CollectionInterrupted()) &&
                studyRoutes==null && terrainOrder==null && (walking ? player.inhandItemId==0 && !player.controller.actionBuild.active :
                    AutoBuilder.CanStartSurfaceOrder(player)) &&
                labRecovery==null && expansion.Job==null && (launch==null || shellTidying && launch.Complete) && (preparation==null || !preparation.Preparing) &&
                chain==null && heldTier==null && heldStation==null && receiverBuilder==null && bufferTrip==null && matrixPickup==null && matrixRun==null &&
                feedRun==null && exitWalk==null && temporaryStudy==0 && (bench==null || !bench.Busy) &&
                (research==null || !research.PreparingResearchFactory && !research.CarryingLabCargo) &&
                (localFreight==null || !localFreight.Busy) && (rows==null || !rows.Running && !rows.Walking &&
                    !rows.Repairing && !rows.HasWish && (shellTidying || !rows.LaunchWaiting)) &&
                player.mecha.forge.tasks.Count==0 && !CompanionConstruction.AttackRunning(home.factory,GameMain.gameTick);
        }

        internal bool NeedsSite(int product,Dictionary<int,long> ids,bool idle)
        {
            if(player!=AutomationActor.Current || home==null || player.factory!=home.factory || Complete && !shellTidying ||
                idle && !SpareTurn() || bench!=null && bench.Busy || expansion.HoldingSite(product,ids) ||
                chain!=null && chain.NeedsEquipment(product,ids) || heldTier!=null && heldTier.NeedsEquipment(product,ids) ||
                matrixRun!=null || feedRun!=null || matrixBox!=null && ids.ContainsKey(matrixBox.Entity) ||
                lab!=null && (ids.ContainsKey(lab.Entity) || ids.ContainsKey(lab.StorageEntity)) ||
                new[]{research,labBuilder,receiverBuilder,bufferTrip}.Any(b=>b!=null && b.UsesEquipment(product,ids))) return true;
            if(product>0 && (active!=null && active.Items!=null && active.Items.Contains(product) &&
                (research==null || !research.ResearchRunsIndependently) ||
                waitingInput==product || currentBatch!=null || fetchingResearchStock)) return true;
            return KnownSources().Any(o=>ids.ContainsKey(o.EntityId) || o.Relays.Any(r=>ids.ContainsKey(r.EntityId)) ||
                o.Producers!=null && o.Producers.Any(m=>ids.ContainsKey(m.Maker) || ids.ContainsKey(m.Arm)));
        }

        internal bool OfferSpareTurn(long until)
        {
            // These are survey wake-ups, not deadlines for paid work. A
            // change of topic, order or available input still preempts us.
            long window=until-GameMain.gameTick;
            if(window>=300) window=Math.Max(window,1800);
            window=Math.Min(3600,window);
            if(window<3 || !AutomationActor.IsCompanion || !Scaling || tidying!=null || home==null || home.factory==null ||
                player==null || player!=AutomationActor.Current || !SpareTurn()) return false;
            tidying=LegacyCleanup.IdleUnit(player,window);
            if(tidying==null) return false;
            tidyUntil=GameMain.gameTick+window;
            tidyTopic=history.currentTech;
            Status=tidying.Status;
            return true;
        }

        internal string CleanupWait()
        {
            if(expansion.Job!=null || chain!=null || labBuilder!=null) return "production";
            if(waitingInput>0 || studyStalled) return "study";
            if(launch!=null || preparation!=null && preparation.Preparing) return "launch";
            if(bench!=null && bench.Busy) return "bench";
            if(player.mecha.forge.tasks.Count>0) return "forge";
            if(research!=null && !research.ResearchRunsIndependently) return "reader";
            return !HelpBoundary() ? "delivery" : "boundary";
        }

        private bool BoundaryCleanup(long now)
        {
            if(!AutomationActor.IsCompanion || !Scaling || player.factory!=home.factory ||
                !LegacyCleanup.BoundaryReady(player,shellTidying) || !SpareTurn() ||
                !shellTidying && (waitingInput>0 || studyStalled || expansion.PowerRecoveryDue ||
                    history.currentTech>0 && active!=null && active.IsLabTech &&
                    (research==null || !research.ResearchRunsIndependently))) return false;
            tidying=LegacyCleanup.BoundaryUnit(player,shellTidying);
            if(tidying==null) return false;
            tidyUntil=now+3600;
            tidyTopic=history.currentTech;
            Status=tidying.Status;
            return true;
        }

        private bool TidyTurn(long now)
        {
            if(tidying==null) return false;
            if(now>=tidyUntil || !SpareTurn(tidying.Walking) || history.currentTech!=tidyTopic || !QueueUnchanged(0) ||
                !shellTidying && waitingInput>0 && (active==null || MissingItems(active,waitingInput)<=Collectable(waitingInput)))
            { StopTidying(); return false; }
            tidying.Tick();
            Status=tidying.Status;
            if(tidying.Complete) StopTidying();
            return true;
        }

        private void TickScoped()
        {
            if (GameMain.isPaused || !player.isAlive) return;
            if (!Scaling && !AutomationActor.IsCompanion) { TickController(); return; }
            if(home==null || home.factory==null || home.factory.factoryStorage==null || history.techQueue==null) return;
            long now=GameMain.gameTick;
            if(AutomationActor.IsCompanion && player==AutomationActor.Current)
            {
                EnergyLedger.Record(player.mecha,now,bench!=null && bench.Busy);
                if(now%30==0) ReactorFuel.BurnFirst(player.mecha.reactorStorage);
            }
            { long costAt=PlanCost.Start(); ReadQueue(now); PlanCost.End("queue",costAt); }
            if(AutomationActor.IsCompanion && player.factory==home.factory)
            {
                { long costAt=PlanCost.Start(); SurfaceSupply.ObserveMiners(home.factory,now); PlanCost.End("miners",costAt); }
                if(Scaling) { long costAt=PlanCost.Start(); LegacyCleanup.ObserveSites(home.factory,this); PlanCost.End("census",costAt); }
            }
            try
            {
                bool wasTidying=tidying!=null;
                if(TidyTurn(now)) return;
                if(shellTidying)
                {
                    if(now<shellDeadline && BoundaryCleanup(now)) return;
                    Complete=true;
                    Status=launch.Status;
                    return;
                }
                if(!wasTidying && AutomationActor.IsCompanion && Scaling && history.currentTech>0 &&
                    history.currentTech==priorTopic && QueueUnchanged(0) && BoundaryCleanup(now)) return;
                TickController();
                // The owner disposes a completed campaign on this same tick.
                // Drain the ready list first, without reopening launch work.
                if(Complete && launch!=null && launch.Complete && Scaling && AutomationActor.IsCompanion)
                {
                    shellTidying=true;
                    shellDeadline=now+36000;
                    if(BoundaryCleanup(now)) Complete=false;
                }
            }
            catch(ForeignOrder) { throw; }
            catch(InvalidOperationException error)
            {
                // A nested recipe quote or the constructor of a required
                // shipment can fail outside the surface shortage handler.
                if(!PlayerQueue || !AutomationActor.IsCompanion || GameMain.data!=game ||
                    AutomationActor.Current!=player || player.sailing || player.factory!=home.factory ||
                    AutomationActor.Planet!=home || AutomationActor.Star!=star || expedition!=null ||
                    launch!=null || expansion.Job!=null || labBuilder!=null) throw;
                var local=error as LocalSupplyNeeded;
                var need=error as SupplyShortage;
                int item=need!=null ? need.Item : local!=null ? local.Item : 0;
                var head=history.currentTech==0 ? null : LDB.techs.Select(history.currentTech);
                if(item==0 && head!=null && head.Items!=null)
                    item=head.Items.FirstOrDefault(i=>MissingItems(head,i)>Collectable(i));
                if(item==0) throw;
                if(research!=null && !research.HasCommittedConstruction && !research.CarryingLabCargo)
                { research.Dispose(); research=null; currentBatch=null; fetchingResearchStock=false; }
                if(chain!=null && !chain.HasCommittedConstruction)
                { chain.Dispose(); chain=null; optionalMatrix=0; }
                WaitForInput(item,KnownSources());
            }
            finally
            {
                // Track ownership independently of the current reader. The
                // player can reorder an entry and remove it much later.
                for(int i=0;i<history.techQueueLength;i++)
                    if(!beforeWork.Contains(history.techQueue[i])) queuedHere.Add(history.techQueue[i]);
                if(queuedHere.Count>0 && !QueueUnchanged(0))
                    queuedHere.RemoveWhere(id=>!history.TechInQueue(id));
                priorTick=now;
                priorTopic=history.currentTech;
                priorLevel=priorTopic==0 ? 0 : history.TechState(priorTopic).curLevel;
                priorHashes=priorTopic==0 ? 0 : history.TechState(priorTopic).hashUploaded;
                if (priorQueue.Length!=history.techQueueLength) priorQueue=new int[history.techQueueLength];
                if (priorQueue.Length>0) Array.Copy(history.techQueue,priorQueue,priorQueue.Length);
                if (expedition==null && expansion.Freight==null)
                {
                    atHomePrep=false; returnBy=0; ReportGap(null,null);
                }
            }
        }

        private void ResumeHome(SurfaceOutlet outlet)
        {
            matrixFreight=false;
            freightTopic=freightLevel=0;
            if (Scaling && Phase!=null && chain==null && expansion.Job==null && labBuilder==null && receiverBuilder==null &&
                (active==null ? refreshAfterTrip : ResearchDone(active) || history.TechState(active.ID).curLevel!=selectedLevel) &&
                (research==null || !research.HasCommittedConstruction && !research.CarryingLabCargo))
            {
                if (research!=null) research.Dispose();
                research=null; fetchingResearchStock=false; currentBatch=null;
                active=lastSelected=null;
                RefreshForecast();
                ResetStudyPlanning();
            }
            if (research!=null) research.ResumeAfterExpedition(outlet);
            if (chain!=null) chain.ResumeAfterExpedition(outlet);
            if (labBuilder!=null) labBuilder.ResumeAfterExpedition(outlet);
            if (receiverBuilder!=null) receiverBuilder.ResumeAfterExpedition(outlet);
            expansion.Resume(outlet);
        }

        private void SyncLaunchBand(long tick)
        {
            if (launchOrder==null || Complete || launch!=null || !launchOrder.AtHome(player) ||
                !history.dysonSphereSystemUnlocked || !history.dysonSphereLayerPanelUnlocked) return;
            int latitude=UnityEngine.Mathf.RoundToInt(history.dysonNodeLatitude);
            if (tick<bandTick) { plannedLatitude=-1; nextLaunchReview=0; launcherLimits.Clear(); }
            bandTick=tick;
            var sphere=game.dysonSpheres[star.index];
            if (growingLayer!=null && (sphere==null || sphere.GetLayer(growingLayer.id)!=growingLayer))
            { launchOrder.Suspend(growingLayer.id); return; }
            if (latitude!=plannedLatitude)
            {
                var layer=DysonForecast.Register(launchOrder,false);
                if (launchOrder.Parked) return;
                if (growingLayer!=null && growingLayer!=layer) { launchOrder.Suspend(growingLayer.id); return; }
                growingLayer=layer;
                if (layer!=null && preparation==null)
                    preparation=DysonLaunch.ForPartialLayer(layer).Attach(launchOrder,true);
                if (preparation!=null) preparation.BandChanged();
                plannedLatitude=latitude;
                if (layer!=null)
                    UnityEngine.Debug.Log("DSP Layout Planner site search: layer band tick="+tick+" latitude="+latitude+
                        " radius="+layer.orbitRadius+" id="+layer.id);
                launcherLimits.Clear();
                nextBandProject=nextBackgroundSurvey=nextPreparationSurvey=nextLaunchReview=tick;
                if (latitude==15 || latitude==45) nextLaunchLine=tick;
            }
            if (preparation==null) return;
            if (!preparationClock.Poll(tick,true))
            {
                if (expedition!=null || expansion.Freight!=null) preparation.Park();
                return;
            }
            if (expedition!=null || expansion.Freight!=null)
            {
                preparation.MaintainPreparation();
                preparation.Park();
            }
            else preparation.MaintainPreparation();
            if (observedRevision!=launchOrder.Revision)
            {
                observedRevision=launchOrder.Revision;
                launcherLimits.Clear();
                nextBackgroundSurvey=nextPreparationSurvey=nextLaunchReview=tick;
            }
        }

        internal static bool OverlapStudy(int current,int automatic,int length,bool edited,int temporary,
            float latitude,bool stalled)
        {
            return current==DysonForecast.StressTech && latitude>=15 && !stalled &&
                (edited && temporary==0 || OwnsQueuedStudy(current,automatic,length,edited,temporary));
        }

        private long PaidLaunchTicks(TechProto topic)
        {
            if (topic==null || !topic.IsLabTech || topic.ID!=history.currentTech || !Scaling ||
                !WorkingStudy(topic.ID) || studyStalled) return 0;
            var a=PaidWindow(topic,36000);
            if (a.Speed<=0 || a.Powered.Count==0 || a.Costs==null || a.Costs.Length==0) return 0;
            long funded=a.Powered.Max(row=>ResearchSupply.FundedHashes(a.Costs,i=>row[i]));
            return Math.Min(36000L,Math.Min(funded/a.Speed,a.Left/(a.Speed*Math.Max(1,a.Powered.Count))));
        }

        private Func<int,long,double,double,bool> LaunchCallback(double window)
        {
            return (type,open,capacity,setup)=>{
                double prior=preparation.InstalledRate(type);
                double before=Math.Min(open,prior*window);
                return setup<window && capacity>prior &&
                    Math.Min(open,prior*setup+capacity*(window-setup))>=before+1;
            };
        }

        // A loaded reader grants a turn. A pausable home supply line
        // amortizes setup over the remaining study, just like parallel
        // launcher placement. This never funds travel or adds lab points.
        internal static double HomeLaunchMinutes(long paid,long left,double speed,double readers)
        {
            if (paid<=0 || left<=0 || !(speed>0) || !(readers>0)) return 0;
            return Math.Min(10d,left/(3600d*speed*readers));
        }

        private double SupplyWindow(TechProto topic,long paid)
        {
            if (topic.ID!=DysonForecast.StressTech || history.dysonNodeLatitude<15 ||
                !physicalLayerOnly || launchOrder==null || !launchOrder.AtHome(player) ||
                !OverlapStudy(history.currentTech,automaticStudy,history.techQueueLength,queueEdited,
                    temporaryStudy,history.dysonNodeLatitude,studyStalled)) return paid/3600d;
            return HomeLaunchMinutes(paid,DysonForecast.HashesRemaining(topic,history.TechState(topic.ID)),
                Math.Max(1,history.techSpeed),Math.Max(1,Researchers(topic)));
        }

        private bool TryLaunchTurn(SurfaceOutlet[] known,long tick,bool urgent)
        {
            if (SharedShift && !launchToken) return false;
            if (launchOrder==null || !launchOrder.Overlap || preparation==null || preparation.Preparing ||
                urgent || launch!=null || !launchOrder.AtHome(player) || tick<nextLaunchReview ||
                !AutoBuilder.CanStartSurfaceOrder(player) || expedition!=null || expansion.Job!=null ||
                labBuilder!=null || chain!=null || labRecovery!=null || exitWalk!=null || receiverBuilder!=null ||
                bufferTrip!=null || matrixRun!=null || feedRun!=null || currentBatch!=null || temporaryStudy!=0 ||
                suspendedForStudy!=0 || fetchingResearchStock || expansion.KitDue() ||
                research!=null && (!research.CanPauseForDelivery || research.HasCommittedConstruction || research.CarryingLabCargo))
                return false;
            var topic=history.currentTech==0 ? null : LDB.techs.Select(history.currentTech);
            long paid=PaidLaunchTicks(topic);
            if (paid<=0 || !preparationClock.Review(tick,plannedLatitude,launchOrder.Revision)) return false;
            nextLaunchReview=tick+1800;
            double window=paid/3600d;
            var compare=launchImprovesSchedule ?? LaunchCallback(window);
            try
            {
                if (preparation.TryPrepareLaunchers(known,window,compare))
                { Status="응력 연구와 발사대 건설 병행"; return true; }
                if (expansion.NextLaunchKit(launchOrder,known,SupplyWindow(topic,paid)))
                { Status=expansion.Status; return true; }
                return false;
            }
            finally { launchImprovesSchedule=null; preparation.ResearchFinish=null; }
        }

        // An accepted pad can span many six-tick reviews. Its walk, drone
        // work and physical magazine delivery own a single surface worker.
        private DysonLaunch padWorker;
        private long firstDischargeUntil;
        internal static long ReviewAfterPad(long tick,int silos,int ejectors,int collectors)
        {
            return silos>0 && ejectors>0 && collectors<2 ? tick+36000 : tick;
        }

        private bool AdvancePadWorker()
        {
            if (padWorker==null) return false;
            if (padWorker!=preparation || launchOrder==null || launchOrder.Parked || !padWorker.Preparing)
            { padWorker=null; return false; }
            if (!launchOrder.AtHome(player)) return true;
            ContinueFundedResearch();
            padWorker.AdvancePreparation();
            Status=padWorker.Status;
            if (!padWorker.Preparing)
            {
                padWorker=null;
                int silos=launchOrder.Installed(2312), ejectors=launchOrder.Installed(2311);
                long now=GameMain.gameTick;
                nextBandProject=Math.Max(nextBandProject,ReviewAfterPad(now,silos,ejectors,RemoteGas.Installed(home)));
                if (firstDischargeUntil==0 && silos>0 && ejectors>0)
                    firstDischargeUntil=now+28800;
                UnityEngine.Debug.Log("DSP Layout Planner site search: pad release tick="+now+
                    " silos="+silos+" ejectors="+ejectors+" next="+nextBandProject);
            }
            return true;
        }

        // One token is awarded only when a real job is accepted. A failed quote
        // cannot spend a turn or postpone the other classes. A paid stage may
        // run longer than its forecast and is never interrupted by a new bid.
        private enum WorkKind { Freight, Power, Gas, Matrix, Launch }
        private readonly int[] skipped=new int[5];
        private readonly long[] waitingSince=new long[5], lead={18000,18000,18000,18000,18000};
        private long reviewAt, startedTurn, revisionAt, nextScaleRelay;
        private int lastTurn=-1, turnLevel, turnEntities, turnKits;
        private RemoteProject stagedCollector;
        private long lastKitYield;
        internal static bool KitYield(long now,long last,int alloy,int ships)
        {
            return now>=last && (now-last>=108000 || ships<40 && (alloy>0 || now-last>=54000));
        }
        // Finish the ring stack together. A turn spent on freight does not
        // age the next collector turn. Only pause at a paid subassembly.
        internal static bool KitBoundary(int rings,int thrusters,int alloy)
        {
            return rings>=50 && thrusters>=0 && thrusters<20 &&
                (thrusters>0 || alloy>=25);
        }

        private void ParkKit(RemoteProject remote)
        {
            RemoteIndustry.Current.ParkCollector(remote);
            stagedCollector=remote;
            if(watchedTrip==remote) watchedTrip=null;
            lastKitYield=GameMain.gameTick;
        }
        private long processBegin;
        internal static bool OilOverdue(long tick,long start,int recipe)
        {
            return recipe==16 && start>0 && tick>=start && tick-start>=36000;
        }
        private bool FinishProcess
        {
            get { return chain!=null && lineItem==1114 && SharedShift &&
                OilOverdue(GameMain.gameTick,processBegin,chain.TargetRecipe.ID); }
        }
        private bool ProtectBatch
        {
            get { return FinishProcess || SharedShift && (expansion.FuelConstruction || expansion.BandOrder); }
        }

        internal static bool HoldCollector(bool scaling,bool padsReady,bool launchDue)
        {
            return scaling && !(padsReady && launchDue);
        }
        private bool launchToken;
        private bool SharedShift
        {
            get { return Scaling && RemoteIndustry.Current.GreenReceipt>0 && launchOrder!=null &&
                launchOrder.Stretch && history.currentTech==DysonForecast.StressTech &&
                (expansion.ConversionConnected>0 || conversionAttempts>=2 && conversionTail==null &&
                 chain==null && GameMain.gameTick<nextConversion); }
        }
        internal static int ChooseTurn(long[] slack,long[] since,int[] skips,int last,int eligible)
        {
            int best=-1;
            for (int i=0;i<5;i++)
            {
                if ((eligible&(1<<i))==0 || i==last && (eligible&~(1<<i))!=0) continue;
                if (best<0) { best=i; continue; }
                // After a miss, prefer the oldest competing bid. Without
                // this bound a succession of zero-flow parents can tie forever.
                if (skips[i]!=skips[best] && Math.Max(skips[i],skips[best])>=3)
                { if (skips[i]>skips[best]) best=i; continue; }
                if (slack[i]<slack[best] || slack[i]==slack[best] && since[i]<since[best]) best=i;
            }
            return best;
        }

        private ProductionChain heldTier;
        private int heldColor,heldStage;
        private double heldRate;

        private bool ContinueTier()
        {
            if (heldTier==null) return false;
            if (chain!=null || expansion.Job!=null || !Phase.Claim()) return false;
            lineRate=heldRate;
            optionalMatrix=lineItem=heldColor;
            chain=heldTier;
            heldTier=null;
            Status=chain.Status;
            return true;
        }

        // At the first conversion receipt, staff the original two hubs
        // before spending a full pilot or collector bill. Then interleave
        // ports and mines at safe handoffs, even during the pilot.
        internal static bool FreightDue(int hubs,int ships,int skippedTurns,long age,bool justServed)
        {
            if (hubs<1 || ships<0 || age<0) return false;
            if (hubs<=2 && ships<10*hubs) return true;
            if (justServed) return false;
            return skippedTurns>=(hubs<3 ? 1 : hubs<4 || ships<40 ? 2 : 4) ||
                age>=(hubs<4 || ships<40 ? 90000L : 180000L);
        }

        // Do not strand a nearly completed fuel bill for a full collector
        // charge. Every handoff still requires the actual paid boundary.
        internal static long ProcessSlice(bool rods,bool ammo,bool kit)
        {
            return rods ? 144000L : ammo ? 90000L : kit ? 54000L : 18000L;
        }

        internal static bool ResumeFuelFirst(bool pending,int skippedTurns,int hubs,int ships)
        {
            return pending && skippedTurns>=1 && hubs>=2 && ships>=20;
        }

        internal static bool LocalWindow(int ships,int docks,long conversion,long now)
        {
            // Only the first paired fleet is a prerequisite. Later ports
            // compete for normal freight turns, never for local permits.
            return docks>=2 && ships>=20 && conversion>0 && now>=conversion;
        }
        private long nextLocalTurn, nextShaftTurn, nextChemistry, nextCollectorPush;
        internal static bool FinishCollector(long now,long paused,int deployed,bool ready,bool padDue)
        {
            return ready && !padDue && deployed>=1 && deployed<10 && paused>0 &&
                now>=paused && now-paused>=18000;
        }
        private long nextFuelRecovery;
        private StationSupply heldStation;
        private int heldRoom;
        private long heldStationAt;

        private bool HoldFreight(StationSupply freight)
        {
            if (freight==null || heldStation!=null || !freight.OptionalParts || !Scaling ||
                RemoteIndustry.Current.GreenReceipt<=0 || player.factory!=home.factory ||
                player.mecha.forge.tasks.Count!=0 || !AutoBuilder.CanStartSurfaceOrder(player))
                return false;
            heldStation=freight;
            if(watchedTrip==freight) watchedTrip=null;
            heldStationAt=GameMain.gameTick;
            heldRoom=StudyCargo.FreeSlots(player.package);
            expedition=null;
            ResumeHome(null);
            UnityEngine.Debug.Log("DSP Layout Planner site search: freight park tick="+heldStationAt+
                " slots="+heldRoom);
            return true;
        }

        private void ResumeFreight()
        {
            if (heldStation==null || expedition!=null || terrainOrder!=null || matrixFreight ||
                !Scaling || !StressShift(GameMain.gameTick,history.currentTech) ||
                !launchOrder.AtHome(player) || matrixRun!=null || bufferTrip!=null || feedRun!=null ||
                fetchingResearchStock || expansion.Job!=null || chain!=null || labBuilder!=null || launch!=null ||
                preparation!=null && preparation.Preparing || Support!=null && !Support.CanPrioritizeDelivery ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                player.mecha.forge.tasks.Count!=0 || !AutoBuilder.CanStartSurfaceOrder(player) ||
                StudyCargo.FreeSlots(player.package)<=heldRoom) return;
            // TickHome rechecks the pinned station and the whole unpaid
            // kit. The worker never detached a prebuild or a ship here.
            expedition=heldStation;
            heldStation=null;
            UnityEngine.Debug.Log("DSP Layout Planner site search: freight resume tick="+GameMain.gameTick+
                " since="+heldStationAt+" slots="+StudyCargo.FreeSlots(player.package));
        }
        internal static bool RetryFuelBeforeKit(bool due,bool paused,long tick,long next,bool padDue)
        {
            return due && !padDue && (paused || tick>=next);
        }

        // The first paid magazine earns a construction turn even if a
        // collector is already between lots. Never hold a turn for a closed
        // band or preempt a committed walk, kit or process row.
        private long nextMagazine,firstMagazine;
        internal static bool PadPriority(int silos,int guns,bool kit,long tick,long due,long first)
        {
            return (silos==0 || guns==0) && tick>=due &&
                (kit || first==0 || tick-first<=540000 || tick-due>=72000);
        }

        private bool PilotTurn(long tick,PlanetFactory f)
        {
            int silos=launchOrder.Installed(2312),guns=launchOrder.Installed(2311);
            bool armed=growingLayer!=null && (silos==0 && player.package.GetItemCount(2312)>0 ||
                guns==0 && player.package.GetItemCount(2311)>0);
            if (!PadPriority(silos,guns,armed,tick,nextMagazine,firstMagazine) ||
                tick<nextBandProject || expansion.PendingFuel || heldTier!=null || !offeredPilot ||
                !expansion.FinishPilot && !armed && startedTurn>0 || f!=home.factory) return false;
            nextMagazine=tick+7200;
            launchToken=true;
            try
            {
                if (!expansion.ResumeScaleRow(false) && !TryBandProject(tick)) return false;
            }
            finally { launchToken=false; }
            if (firstMagazine==0) firstMagazine=tick;
            nextMagazine=tick+(armed ? 3600 : 54000);
            lastTurn=(int)WorkKind.Launch;
            startedTurn=tick;
            waitingSince[lastTurn]=skipped[lastTurn]=0;
            reviewAt=0;
            UnityEngine.Debug.Log("DSP Layout Planner site search: pilot turn tick="+tick+" armed="+armed+
                " silos="+silos+" guns="+guns);
            return true;
        }
        private bool offeredPilot;

        private bool TakeScaleTurn(long tick)
        {
            if (expedition!=null || launch!=null || labBuilder!=null ||
                receiverBuilder!=null || labRecovery!=null || exitWalk!=null || bufferTrip!=null || matrixRun!=null ||
                feedRun!=null || fetchingResearchStock || preparation!=null && preparation.Preparing ||
                research!=null && (!research.CanPauseForDelivery || research.HasCommittedConstruction ||
                research.CarryingLabCargo || research.PreparingResearchFactory) ||
                Support!=null && !Support.CanPrioritizeDelivery || !StressShift(tick,history.currentTech) ||
                !launchOrder.AtHome(player) || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            // The paid turbine line can take another load as soon as a
            // motor or coil slot clears. Keep the worker within reach for
            // that delivery. Never hold paid construction, fuel or labs.
            if (tick<turbineServiceUntil && chain==null && expansion.Job==null && currentBatch==null &&
                !expansion.PendingFuel && active!=null && history.dysonNodeLatitude<15 &&
                !FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
            {
                if (studyStalled && ServiceResearchStock()) return true;
                if (tick>=nextMicroCopper && TryMicroCopper(tick)) return true;
                if (tick<turbineServiceUntil && !feedQuarantined) return true;
            }
            // A dense-grid request may have interrupted an existing science
            // order without starting a Power turn. Yield that job only after
            // a paid stage with no outstanding parts, then finish the caller.
            if (chain!=null && expansion.FuelConstruction && expansion.YieldScaleRow())
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: fuel boundary tick="+tick);
                reviewAt=0;
                return false;
            }
            if (chain!=null || expansion.Job!=null)
            {
                if (startedTurn<=0 && (expansion.FuelConstruction || expansion.BandOrder))
                {
                    startedTurn=tick;
                    lastTurn=(int)(expansion.FuelConstruction ? WorkKind.Power : WorkKind.Launch);
                }
                // Keep a short section of the paid process together so the
                // next machine can take its predecessor's live outlet.
                long quantum=ProcessSlice(expansion.Chain!=null && expansion.Chain.RecurringFuel,
                    expansion.Chain!=null && expansion.BandOrder,expansion.BandOrder);
                if (startedTurn<=0 || tick-startedTurn<quantum) return false;
                if (chain!=null)
                {
                    if (heldTier!=null || lastTurn!=(int)WorkKind.Matrix || lineItem!=optionalMatrix ||
                        !chain.RecurringMatrix || chain.StudyTech!=0 || chain.PaidBoundary<=0 ||
                        chain.PaidBoundary==heldStage || expansion.Job!=null) return false;
                    heldTier=chain;
                    heldColor=lineItem;
                    heldRate=lineRate;
                    heldStage=chain.PaidBoundary;
                    chain=null;
                    optionalMatrix=0;
                }
                else if (!expansion.YieldScaleRow()) return false;
                reviewAt=0;
            }
            var owner=RemoteIndustry.Current;
            var f=home.factory;
            int kits=player.package.GetItemCount(2311)+32*player.package.GetItemCount(2312);
            if (lastTurn>=0 && startedTurn>0)
            {
                long elapsed=tick-startedTurn;
                lead[lastTurn]=Math.Min(108000,Math.Max(600,elapsed));
                UnityEngine.Debug.Log("DSP Layout Planner site search: yield tick="+tick+" kind="+
                    (WorkKind)lastTurn+" elapsed="+elapsed);
                startedTurn=0;
                reviewAt=0;
            }
            // A newly paid rod line gets up to five minutes to prove
            // its flow. Reserve only an idle worker at home, never a kit,
            // research cargo, a committed build or an expedition.
            if (expansion.FollowFuel(f,tick) && WorkingStudy(history.currentTech) &&
                currentBatch==null)
            {
                if (expansion.FuelDue && expansion.TryFusionSupply(player,KnownSources(),0,0))
                {
                    lastTurn=(int)WorkKind.Power;
                    startedTurn=tick;
                    skipped[lastTurn]=0;
                    waitingSince[lastTurn]=0;
                    Status=expansion.Status;
                }
                return true;
            }
            if (tick<reviewAt && selectedLevel==turnLevel && GroundNews.Removals(f)==turnEntities && kits==turnKits &&
                revisionAt==launchOrder.Revision) return false;
            turnLevel=selectedLevel;
            turnEntities=GroundNews.Removals(f);
            turnKits=kits;
            revisionAt=launchOrder.Revision;
            reviewAt=tick+600;
            if (owner.Workload==null) owner.RepriceScale(home);
            if (owner.Workload==null) return false;
            var bill=owner.Workload;
            var stock=KnownSources();
            var freight=FactoryStock.Freight(f);
            Func<int,long> runway=id=>{
                double flow=owner.Rate(id)-freight.Assigned(id);
                if (flow<=0) return 216000;
                long held=owner.Standing(home,id).SelectMany(h=>h.storage).Where(x=>x.itemId==id &&
                    x.remoteLogic==ELogisticStorage.Demand).Sum(x=>(long)RemoteOreStation.Unreserved(x));
                return (long)Math.Min(216000,3600d*held/flow);
            };
            long science=active.Items.Where(id=>id>=6001 && id<=6005)
                .Select(id=>(long)(ResearchStock(id)*3600d/bill.Science)).DefaultIfEmpty(0).Min();
            long launchBy=history.dysonNodeLatitude>=15 ? 0 :
                (long)(DysonForecast.HashesRemaining(active,history.TechState(active.ID))*20d/bill.Science);
            long[] slack={Math.Min(runway(1003),runway(1004)),Math.Min(science,launchBy),
                Math.Min(runway(1120),runway(1121)),science,launchBy};
            // Include the unstaffed ship lots and the remaining pilot
            // stages in the first deadline. A full receiver at rest does
            // not make the next round trip or the next silo instantaneous.
            var docks=new[]{1003,1004,1120,1121}.SelectMany(id=>owner.Standing(home,id)).Distinct().ToArray();
            int shortFleet=docks.Sum(h=>Math.Max(0,10-h.idleShipCount-h.workShipCount));
            bool staffed=LocalWindow(docks.Sum(h=>h.idleShipCount+h.workShipCount),docks.Length,
                expansion.ConversionConnected,tick);
            // A paid collector can need several alloy and thruster lots.
            // Keep that exact order across a yield. Recheck the same home,
            // queue and actor before accepting the next stage.
            bool earlyGas=staffed && owner.LocalRoutes.CanExtend && currentBatch==null && !Phase.Verifying &&
                WorkingStudy(history.currentTech);
            if (earlyGas && !ProtectBatch && localFreight!=null && localFreight.ConnectedStudy &&
                localFreight.ShortCopper && TryMetalTrip(tick,f,true))
            {
                reviewAt=0;
                return true;
            }
            if (earlyGas && !ProtectBatch && localFreight!=null &&
                (localFreight.RenewMines(tick,stock) || localFreight.BridgeGrid(tick,stock) ||
                 !expansion.PendingFuel && heldTier==null && localFreight.PrimeImports(tick,stock)))
            {
                reviewAt=0;
                Status=localFreight.Status;
                return true;
            }
            // When the worker returns with a paid starter parcel or a
            // dedicated rod box, complete the next physical step before
            // pricing launch ammunition against those same ingredients.
            if (earlyGas && heldTier==null && !expansion.PendingFuel && expansion.PaidIgnition &&
                !ProtectBatch && FactoryStock.FusionCount(f)==0 && expansion.TryFusionSupply(player,stock,0,0))
            {
                lastTurn=(int)WorkKind.Power;
                startedTurn=tick;
                skipped[lastTurn]=0;
                waitingSince[lastTurn]=0;
                reviewAt=0;
                Status=expansion.Status;
                return true;
            }
            if (earlyGas && localFreight!=null && localFreight.ConnectedStudy &&
                (expansion.FuelRetryDue || FactoryStock.FusionCount(f)>0 ||
                history.dysonNodeLatitude>=15 || expansion.SiloKitReady) && PilotTurn(tick,f)) return true;
            // A failed fuel row can become due while the worker is
            // between collector lots. New lots and parked launch kits
            // used to consume every such turn. Give the smaller bid one
            // chance here and let an accepted row keep its paid work.
            // A paused order has already received its ignition turn. Yield
            // at the paid stage boundary, so that an empty research input
            // can be serviced before reserving the last r41 site.
            bool coldStart=!expansion.PendingFuel && history.dysonNodeLatitude>=15 &&
                expansion.ConversionConnected>0 && !expansion.FinishPilot &&
                expansion.FuelDue && FactoryStock.FusionCount(f)==0;
            // PowerSupplyReady only proves an existing row. Do not
            // silence a growth bid once its first two reactors are hot.
            int livePlants=FactoryStock.FusionCount(f);
            bool bank=earlyGas && tick>=nextFuelRecovery && expansion.FuelDue &&
                livePlants>=2 && livePlants<40 && FactoryStock.RecurringRowsReady(f,true);
            if (earlyGas && heldTier==null && localFreight!=null && localFreight.ConnectedStudy &&
                RetryFuelBeforeKit(expansion.FuelRetryDue || coldStart || bank,expansion.PendingFuel,
                    tick,nextFuelRecovery,!expansion.PendingFuel && FirstPadsDue(tick)))
            {
                bool resume=expansion.PendingFuel;
                if (!resume) nextFuelRecovery=tick+108000;
                if (resume ? expansion.ResumeScaleRow(true) : expansion.TryFusionSupply(player,stock,0,0))
                {
                    lastTurn=(int)WorkKind.Power;
                    startedTurn=tick;
                    skipped[lastTurn]=0;
                    waitingSince[lastTurn]=0;
                    reviewAt=0;
                    Status=expansion.Status;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: fusion recovery tick="+tick+
                        " resume="+resume+" next="+nextFuelRecovery);
                    return true;
                }
            }
            if (earlyGas && stagedCollector!=null && tick>=nextGasReview &&
                FinishCollector(tick,lastKitYield,RemoteGas.Installed(home),stagedCollector.CanStudyAtHome,FirstPadsDue(tick)))
            {
                owner.ResumeCollector(stagedCollector);
                expedition=stagedCollector;
                stagedCollector=null;
                lastTurn=(int)WorkKind.Gas;
                startedTurn=tick;
                skipped[lastTurn]=0;
                waitingSince[lastTurn]=0;
                reviewAt=0;
                return true;
            }
            // Service the actual crystal shortage before a long kit
            // monopolizes the only carrier. Never interrupt a paid trip.
            if (staffed && tick>=nextChemistry && owner.LocalRoutes.CanExtend &&
                !ProtectBatch && !Phase.Verifying && currentBatch==null &&
                WorkingStudy(history.currentTech))
            {
                nextChemistry=tick+18000;
                if (TryPlasticBuffer(tick,f) || TryOilTrip(tick,f) || TryMetalTrip(tick,f))
                { reviewAt=0; return true; }
            }
            // Try the first paid pilot while the initial chip buffer
            // is still available. All band and ownership gates apply.
            if (!offeredPilot && staffed && active!=null && history.TechState(active.ID).hashUploaded>=90000 &&
                !expansion.PendingFuel && heldTier==null && !expansion.SiloKitReady && owner.LocalRoutes.CanExtend)
            {
                launchToken=true;
                try { offeredPilot=TryBandProject(tick); }
                finally { launchToken=false; }
                if (offeredPilot) { reviewAt=0; return true; }
            }
            if (staffed && tick>=nextShaftTurn && tick>=nextOreBranch && !expansion.PendingFuel &&
                owner.LocalRoutes.CanExtend && new[]{1003,1004}.Any(i=>owner.SitesFor(i)
                    .Any(c=>c.Station>0 && !c.SurveyedShaft && c.Shafts.Count<8 && c.Mills.Count==0)))
            {
                nextShaftTurn=tick+36000;
                if (CommissionMines(tick,stock))
                {
                    reviewAt=0;
                    return true;
                }
            }
            if (localFreight!=null && staffed && tick>=nextLocalTurn && heldTier==null &&
                (expansion.PendingFuel ? earlyGas && localFreight.ServiceReader(tick) : localFreight.Offer(tick,stock)))
            {
                reviewAt=0;
                nextLocalTurn=tick+(localFreight.ConnectedStudy ? 18000 : 1);
                Status=localFreight.Status;
                return true;
            }
            // A packed rocket bill can spend hundreds of thousands of
            // ticks behind a charging rack. Commit the already paid inputs
            // before ordering another trip. Registration remains mandatory
            // for the actual launch.
            if (earlyGas && !expansion.PendingFuel && expansion.FinishPilot && tick>=nextBandProject &&
                localFreight!=null && localFreight.ConnectedStudy)
            {
                launchToken=true;
                try
                {
                    if (TryBandProject(tick))
                    {
                        startedTurn=tick; lastTurn=(int)WorkKind.Launch;
                        waitingSince[lastTurn]=skipped[lastTurn]=0;
                        reviewAt=0;
                        return true;
                    }
                }
                finally { launchToken=false; }
            }
            if (earlyGas && !inspectedConversion && !expansion.PendingFuel &&
                localFreight!=null && localFreight.ConnectedStudy)
            {
                inspectedConversion=true;
                if (ConversionPort(tick,stock)) { reviewAt=0; return true; }
            }
            // The first and second conversion circuits share the same
            // real gas harvest. Commission a second collector once the
            // first latitude is paid, before asking r41 for two burners.
            bool gasFloor=earlyGas && history.dysonNodeLatitude>=15 && expansion.ConversionConnected>0 &&
                RemoteGas.Installed(home)==1 && owner.Standing(home,1120).Skip(1).Any();
            if (earlyGas && tick>=nextCollectorPush && stagedCollector==null && lastTurn!=(int)WorkKind.Gas &&
                (RemoteGas.Installed(home)<2 || launchOrder.Installed(2312)>0 || firstMagazine>0 && tick-firstMagazine>540000) &&
                (gasFloor || FactoryStock.FusionCount(f)>0 || tick-expansion.ConversionConnected>1080000) &&
                !expansion.PendingFuel && RemoteGas.Installed(home)<14 && !FirstPadsDue(tick) && localFreight!=null &&
                (gasFloor || localFreight.ConnectedStudy))
            {
                nextCollectorPush=tick+18000;
                if (TryCampaignGas(tick))
                {
                    nextCollectorPush=tick+180000;
                    lastTurn=(int)WorkKind.Gas;
                    startedTurn=tick;
                    skipped[lastTurn]=0;
                    waitingSince[lastTurn]=0;
                    reviewAt=0;
                    return true;
                }
            }
            slack[(int)WorkKind.Freight]-=shortFleet*18000L;
            if (launchOrder.Installed(2312)==0 && !expansion.SiloKitReady)
                slack[(int)WorkKind.Launch]-=Math.Max(lastTurn<0 ? 18000L : 72000L,lead[(int)WorkKind.Launch])*4;
            bool pair=growingLayer!=null && preparation!=null &&
                (launchOrder.Installed(2312)==0 && player.package.GetItemCount(2312)>0 ||
                 launchOrder.Installed(2312)>0 && launchOrder.Installed(2311)==0 && player.package.GetItemCount(2311)>0);
            // Once staffed, keep the port and the first continuous r41
            // moving between pilot receipts. A pilot is not a fuel line.
            bool opening=expansion.ConversionConnected>0 && expansion.OpeningDue && FactoryStock.FusionCount(f)==0;
            bool pilot=(!expansion.SiloKitReady || !expansion.EjectorKitReady) &&
                (launchOrder.Installed(2312)==0 || launchOrder.Installed(2311)==0);
            bool deploy=staffed && !FirstPadsDue(tick) &&
                (stagedCollector==null ? RemoteGas.Installed(home)<14 :
                    lastTurn!=(int)WorkKind.Gas && tick-lastKitYield>=36000);
            int mask=31;
            for (int k=0;k<5;k++)
            {
                if (waitingSince[k]==0) waitingSince[k]=tick;
                slack[k]-=lead[k]+tick-waitingSince[k];
            }
            int haul=(int)WorkKind.Freight;
            bool staff=expansion.ConversionConnected>0 && FreightDue(docks.Length,
                docks.Sum(h=>h.idleShipCount+h.workShipCount),skipped[haul],tick-waitingSince[haul],lastTurn==haul);
            int powerSkips=skipped[(int)WorkKind.Power];
            bool finishFuel=ResumeFuelFirst(expansion.PendingFuel,powerSkips,docks.Length,
                docks.Sum(h=>h.idleShipCount+h.workShipCount));
            bool starter=FactoryStock.FusionCount(f)<2;
            bool newPort=!inspectedConversion && expansion.ConversionConnected>0 &&
                staffed;
            bool fuel=expansion.ConversionConnected>0 && expansion.FuelDue && powerSkips>=(starter || expansion.PendingFuel ? 1 : 2) &&
                (expansion.PendingFuel || !FactoryStock.PowerSupplyReady(f) || starter);
            // Let a paid ignition batch reach its box before sending the
            // worker to another kit. This window confers no energy credit.
            bool settling=starter && expansion.SettlingRods(tick);
            // Do not let the next ship kit spend the just-paid rocket bill.
            // Resume only at a safe boundary. A waiting lens still yields.
            if (pilot && expansion.FinishPilot && !fuel && !staff && tick>=nextBandProject) pair=true;
            if (pilot && staffed && !settling && !finishFuel && lastTurn!=(int)WorkKind.Launch &&
                expansion.WaitingPilot(tick) && owner.LocalRoutes.CanExtend) pair=true;
            if (!pair && studyStalled && ServiceResearchStock()) return true;
            if (!staff && !pair && !opening && !pilot && !fuel && TryScaleInlet(tick)) return true;
            if (!staff && !newPort && !pair && !opening && !fuel && expansion.TryPowerRecovery(player,stock,FitsFeedRepair))
            { Status=expansion.Status; return true; }
            while (mask!=0)
            {
                // The first two fleets and a paid pair keep their handoff.
                // Once staffed, bound delays even if an abstract r41 quote
                // keeps failing its real grid or the pilot is still shopping.
                int overdue=ChooseTurn(slack,waitingSince,skipped,lastTurn,mask);
                int k=pair ? (int)WorkKind.Launch :
                    finishFuel && (mask&(1<<(int)WorkKind.Power))!=0 ? (int)WorkKind.Power :
                    staffed && overdue>=0 && skipped[overdue]>=5 ? overdue :
                    (staff || newPort) && (mask&(1<<haul))!=0 ? haul :
                    (opening || fuel) && (mask&(1<<(int)WorkKind.Power))!=0 ? (int)WorkKind.Power :
                    pilot && skipped[(int)WorkKind.Launch]>=1 && (mask&(1<<(int)WorkKind.Launch))!=0 ? (int)WorkKind.Launch :
                    deploy && skipped[(int)WorkKind.Gas]>=2 && (mask&(1<<(int)WorkKind.Gas))!=0 ? (int)WorkKind.Gas :
                    ChooseTurn(slack,waitingSince,skipped,lastTurn,mask);
                pair=false;
                mask&=~(1<<k);
                bool accepted=false;
                switch ((WorkKind)k)
                {
                    case WorkKind.Freight:
                        if (newPort)
                        {
                            inspectedConversion=true;
                            accepted=ConversionPort(tick,stock);
                        }
                        else accepted=ScaleFreight(tick,stock);
                        break;
                    case WorkKind.Power:
                        accepted=expansion.ResumeScaleRow(true) || expansion.TryFusionSupply(player,stock,0,0);
                        if (!accepted && !opening && (!pilot || !expansion.FuelDue && docks.Length>=3))
                        {
                            var receiver=owner.Standing(home,1004).FirstOrDefault();
                            if (receiver!=null) accepted=expansion.FundImportGrid(player,receiver,stock);
                        }
                        if (accepted) Status=expansion.Status;
                        break;
                    case WorkKind.Gas:
                        if (stagedCollector!=null && tick>=nextGasReview && stagedCollector.CanStudyAtHome)
                        {
                            owner.ResumeCollector(stagedCollector);
                            expedition=stagedCollector;
                            stagedCollector=null;
                            accepted=true;
                        }
                        else if (stagedCollector==null)
                        {
                            // Do not start another multi-rack charge between
                            // two consecutive stages of the first fuel line.
                            // Existing paid collector claims resume above.
                            if (expansion.PendingFuel && RemoteGas.Installed(home)>=2) break;
                            accepted=priceConversion ? ConvertGas(tick,stock) || TryCampaignGas(tick) :
                                TryCampaignGas(tick) || ConvertGas(tick,stock);
                            if (accepted) priceConversion=expedition!=null;
                        }
                        break;
                    case WorkKind.Matrix:
                        accepted=ServiceFirstBand(tick) || ContinueTier() ||
                            heldTier==null && CommissionTier(tick) || ServiceScaleRelay(tick) || TryGreenProcessors(tick);
                        break;
                    case WorkKind.Launch:
                        if (settling) break;
                        launchToken=true;
                        try
                        {
                            accepted=expansion.ResumeScaleRow(false) || TryBandProject(tick) ||
                                (!launchUrgent && OverlapStudy(history.currentTech,automaticStudy,history.techQueueLength,
                                queueEdited,temporaryStudy,history.dysonNodeLatitude,studyStalled) &&
                                (TryLaunchTurn(stock,tick,false) || OfferLaunchProduction(stock)));
                        }
                        finally { launchToken=false; }
                        break;
                }
                if (!accepted)
                {
                    if (tick-waitingSince[k]>=3600 && (tick-waitingSince[k])%3600<600)
                        UnityEngine.Debug.Log("DSP Layout Planner site search: no bid tick="+tick+
                            " kind="+(WorkKind)k+" next="+reviewAt);
                    continue;
                }
                UnityEngine.Debug.Log("DSP Layout Planner site search: turn tick="+tick+" kind="+(WorkKind)k+
                    " slack="+slack[k]+" skipped="+skipped[k]+" age="+(tick-waitingSince[k]));
                for (int j=0;j<5;j++) skipped[j]=j==k ? 0 : Math.Min(1000,skipped[j]+1);
                waitingSince[k]=0;
                lastTurn=k;
                startedTurn=tick;
                return true;
            }
            return false;
        }

        private long nextBandProject;
        private long heldForBand, firstRegistered;
        private bool HandOffCollector(long tick)
        {
            return heldForBand==0 && StressShift(tick,history.currentTech) && physicalLayerOnly &&
                launchOrder!=null && launchOrder.Overlap && launchOrder.Scale && !launchOrder.Parked &&
                launchOrder.AtHome(player) && launchOrder.Installed(2312)==0 &&
                expansion.SiloKitReady && expansion.EjectorKitReady &&
                WorkingStudy(history.currentTech);
        }

        internal static bool ReservePadTurn(long tick,long staged,long registered,int silos,int ejectors)
        {
            if (staged<=0 || tick<staged || silos>0 && ejectors>0) return false;
            // Release the worker if a changed factory can no longer finish
            // the latitude or the pad. Never credit equipment from a timer.
            return registered<=0 ? tick-staged<4L*216000 :
                tick>=registered && tick-registered<360000;
        }

        internal bool ProtectCrystalLine(int topic)
        {
            double purple,yellow;
            return CampaignStudy(topic) && commissionedTiers.TryGetValue(6004,out purple) &&
                purple>=6 && commissionedTiers.TryGetValue(6003,out yellow) && yellow>=15 &&
                !history.TechUnlocked(1522);
        }

        private long nextOilRelief;
        private bool RelieveOil(long tick)
        {
            if (tick<nextOilRelief || active==null || !ProtectCrystalLine(active.ID) ||
                expansion.Job!=null || chain!=null || launch!=null || expedition!=null || currentBatch!=null ||
                fetchingResearchStock || labBuilder!=null || labRecovery!=null ||
                preparation!=null && preparation.Preparing || Support!=null && !Support.CanPrioritizeDelivery ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                research.HasCommittedConstruction || research.PreparingResearchFactory) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextOilRelief=tick+3600;
            var f=home.factory;
            if (!AutoBuilder.OwnedTanks(f,1120).Any(i=>FactoryExpansion.OilPressure(
                commissionedTiers[6004],f.factoryStorage.tankPool[i].fluidCount,f.factoryStorage.tankPool[i].fluidCapacity))) return false;
            if (!expansion.RelieveHydrogen(player,KnownSources())) return false;
            Status=expansion.Status;
            return true;
        }

        private bool FirstPadsDue(long tick)
        {
            if (launchOrder==null || launchOrder.Parked) return false;
            if (SharedShift && heldForBand<=0 && expansion.SiloKitReady && expansion.EjectorKitReady)
                heldForBand=tick;
            if (heldForBand<=0 || SharedShift && growingLayer==null) return false;
            if (firstRegistered==0 && growingLayer!=null && launchOrder.Layer==growingLayer)
                firstRegistered=tick;
            // Going offworld parks the ejectors. Keep this one finite
            // magazine at home for up to eight minutes while serving labs.
            if (tick<firstDischargeUntil && tick>=firstDischargeUntil-28800 &&
                launchOrder.ReadLaunchDemand().Flight<10) return true;
            return ReservePadTurn(tick,heldForBand,firstRegistered,launchOrder.Installed(2312),launchOrder.Installed(2311));
        }

        // After the collector has finished a paid subassembly, keep the
        // worker available for its two stocked pads. Continue physical
        // reader and factory deliveries until the band actually exists.
        private bool ServiceFirstBand(long tick)
        {
            if (heldForBand<=0 || !physicalLayerOnly || launchOrder==null || launchOrder.Parked ||
                active==null || !StressShift(tick,active.ID) || active.ID!=history.currentTech ||
                !WorkingStudy(history.currentTech) ||
                !launchOrder.AtHome(player) || expedition!=null || chain!=null || expansion.Job!=null ||
                labBuilder!=null || labRecovery!=null || receiverBuilder!=null || exitWalk!=null ||
                preparation!=null && preparation.Preparing || launch!=null || suspendedForStudy!=0 ||
                bufferTrip!=null || feedRun!=null || matrixRun!=null || currentBatch!=null ||
                research!=null && (research.HasCommittedConstruction || research.PreparingResearchFactory) ||
                Support!=null && !Support.CanPrioritizeDelivery) return false;
            if (!FirstPadsDue(tick)) return false;
            if (ServiceStationStudy() || TryFeedMatrixLine(tick)) return true;
            if (research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo)) return false;
            return false;
        }

        internal static bool BandTurn(long tick,int current,int automatic,int length,bool edited,
            int temporary,int suspended,double latitude,bool unlocked,bool ownsBand)
        {
            // The context-free schedule estimate retains the original late window.
            // Actual pad orders always require an independently verified campaign in TryBandProject.
            bool admitted=RemoteIndustry.Current==null ? current==DysonForecast.StressTech && tick>=P.Scheduled(9720000L) :
                StressShift(tick,current);
            return admitted && unlocked && suspended==0 && latitude>=15 && ownsBand &&
                (edited && temporary==0 || OwnsQueuedStudy(current,automatic,length,edited,temporary));
        }

        // Science stalls are a reason to service the readers, but the
        // remaining research is not the wallet for a local factory.
        // Use paid construction and actual delivered ammo independently.
        private bool TryBandProject(long tick)
        {
            if (!Scaling || !physicalLayerOnly || launchOrder==null || !launchOrder.Scale || !launchOrder.Overlap ||
                tick<nextBandProject || !StressShift(tick,history.currentTech) ||
                active==null || active.ID!=history.currentTech || launch!=null || launchOrder.Parked ||
                !launchOrder.AtHome(player) || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                !WorkingStudy(history.currentTech) ||
                suspendedForStudy!=0 || !history.TechUnlocked(1522) || chain!=null || expansion.Job!=null ||
                expedition!=null || labRecovery!=null || labBuilder!=null || receiverBuilder!=null || exitWalk!=null ||
                bufferTrip!=null || feedRun!=null || matrixRun!=null || currentBatch!=null || fetchingResearchStock ||
                preparation!=null && preparation.Preparing || !AutoBuilder.CanStartSurfaceOrder(player) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                research.HasCommittedConstruction || research.PreparingResearchFactory) ||
                Support!=null && !Support.CanPrioritizeDelivery) return false;
            bool available=BandTurn(tick,history.currentTech,automaticStudy,history.techQueueLength,
                queueEdited,temporaryStudy,suspendedForStudy,history.dysonNodeLatitude,history.TechUnlocked(1522),
                preparation!=null && growingLayer!=null && launchOrder.Layer==growingLayer);
            // Stage consumables after the first paid quarter of L1.
            // Only paid stock can be staged. Pads require a registered layer.
            if (!available && (FirstPadsDue(tick) || history.dysonNodeLatitude>=15 || RemoteIndustry.Current.GreenReceipt<=0 ||
                history.TechState(active.ID).hashUploaded<90000 ||
                history.RecipeUnlocked(40) && FactoryStock.Freight(home.factory).SourceRate(1120)>=200 &&
                ConvertingFirst(tick))) return false;
            nextBandProject=tick+600;
            var known=KnownSources();
            var need=launchOrder.ReadLaunchDemand();
            UnityEngine.Debug.Log("DSP Layout Planner site search: band review tick="+tick+
                " registered="+available+" open="+need.OpenSP+"/"+need.OpenCP+" trusted="+need.Trusted+
                " stalled="+studyStalled+" urgent="+launchUrgent+" kitDue="+expansion.KitDue()+
                " paidTicks="+PaidLaunchTicks(active));
            if (available && preparation.CommissionBand(known,expansion))
            {
                if (preparation.Preparing) padWorker=preparation;
                Status=preparation.Preparing ? preparation.Status : expansion.Status;
                return true;
            }
            if (available && FirstPadsDue(tick)) nextBandProject=tick+7200;
            if (!expansion.NextBandProject(launchOrder,known,!available)) return false;
            Status=expansion.Status;
            return true;
        }

        private long nextLaunchLine, nextCoproductReview;
        private bool OfferLaunchProduction(SurfaceOutlet[] known)
        {
            if (SharedShift && !launchToken) return false;
            long tick=GameMain.gameTick;
            if (launchOrder==null || !launchOrder.Scale || !launchOrder.Overlap || launchUrgent ||
                preparation==null || preparation.Preparing || !launchOrder.AtHome(player) || launchOrder.Parked ||
                tick<nextLaunchLine || expansion.Job!=null || expedition!=null || labBuilder!=null || chain!=null ||
                bufferTrip!=null || matrixRun!=null || feedRun!=null || currentBatch!=null || fetchingResearchStock ||
                temporaryStudy!=0 || suspendedForStudy!=0 ||
                research!=null && (research.HasCommittedConstruction || research.CarryingLabCargo) ||
                active==null || active.ID!=DysonForecast.StressTech && (!history.TechUnlocked(1522) ||
                !active.IsLabTech || active.Items==null || active.Items.Any(i=>MissingItems(active,i)>ResearchStock(i))) ||
                expansion.KitDue() ||
                !AutoBuilder.CanStartSurfaceOrder(player) || research!=null && !research.CanPauseForDelivery) return false;
            long paid=PaidLaunchTicks(active);
            if (paid<=0) return false;
            nextLaunchLine=tick+1800;
            expansion.PriceLaunch(launchOrder,known,preparation==null ? 0 : preparation.InstalledRate(2312),
                preparation==null ? 0 : preparation.InstalledRate(2311),false);
            if (!expansion.NextLaunchLine(active.ID,known,SupplyWindow(active,paid))) return false;
            Status=expansion.Status;
            return true;
        }

        private void OfferAbsorption(long tick)
        {
            if (launchOrder==null || !launchOrder.Scale || launch==null || tick<nextAbsorptionReview ||
                !launchOrder.AtHome(player) || history.currentTech!=0 || history.techQueueLength!=0 || queueEdited ||
                history.TechUnlocked(4201) || !history.CanEnqueueTech(4201)) return;
            nextAbsorptionReview=tick+1800;
            var d=launchOrder.ReadLaunchDemand();
            var t=LDB.techs.Select(4201);
            if (t==null || !d.Trusted || d.Interval<=240 || d.Longest<=1 || !FundedInBackground(t) ||
                SupplyPrerequisite(t,new HashSet<int>())!=null) return;
            var account=PaidWindow(t,108000);
            if (!account.Explicit || !account.Implicit || account.Speed<=0 || account.Powered.Count==0) return;
            long paid=account.Powered.Sum(row=>ResearchSupply.FundedHashes(account.Costs,i=>row[i]));
            if (paid<account.Left) return;
            double minutes=account.Left/(3600d*account.Speed);
            if (SphereSchedule.FasterAbsorption(d.PlanSP,d.PlanCP,launch.InstalledRate(2312),launch.InstalledRate(2311),
                d.Nodes,d.Longest,d.Interval,240,minutes) && !queueEdited && history.techQueueLength==0 &&
                history.currentTech==0 && history.CanEnqueueTech(t.ID)) QueueAutomaticStudy(t.ID);
        }

        private int settledStudy, settledLevel;
        // A shared unlock may happen in the middle of a walk or an unpaid
        // matrix layout. Only an issued construction receipt survives the topic.
        private void ReconcileStudy()
        {
            if (history.techQueueLength==0) queueEdited=false;
            if (active==null) return;
            int id=active.ID;
            bool done=ResearchDone(active) || history.TechState(id).curLevel!=selectedLevel;
            bool bridge=!queueEdited && temporaryStudy!=0 && history.currentTech==temporaryStudy &&
                history.techQueueLength>1 && history.techQueue[1]==id;
            if (!done && (bridge || history.currentTech==id || history.currentTech==0 &&
                priorTopic!=id && automaticStudy!=id && (research==null || !research.StudyStarted))) return;
            if (id==DysonForecast.StressTech && (!done || queueEdited || history.TechUnlocked(id)))
            {
                if (heldTier!=null) { heldTier.Dispose(); heldTier=null; }
                expansion.ReleaseScaleRows();
            }
            if (temporaryStudy!=0) EndTemporaryStudy();
            if (automaticStudy==id)
            {
                automaticStudy=0;
                ConstructionRecovery.StudyQueue(game,0,0);
            }
            // A line named after this or an earlier finished study stays, once
            // it stands in part or has its site. It serves the studies to come.
            bool own=chain!=null && chain.StudyTech==id;
            bool kept=done && !queueEdited && chain!=null && chain.StudyTech!=0 && chain.OutlivesStudy &&
                (own || chain.Carried || ResearchDone(LDB.techs.Select(chain.StudyTech)));
            bool settled=kept && chain.Carried && settledStudy==id && settledLevel==selectedLevel;
            if (!settled)
            {
                CancelFeedRun();
                if (matrixRun!=null) { matrixRun.Dispose(); matrixRun=null; }
                if (bufferTrip!=null) { bufferTrip.Dispose(); bufferTrip=null; }
                if (exitWalk!=null) { exitWalk.Dispose(); exitWalk=null; }
            }
            if (research!=null && !research.HasCommittedConstruction)
            { research.Dispose(); research=null; }
            if (kept && !chain.Carried)
            {
                chain.Carried=true;
                UnityEngine.Debug.Log("DSP Layout Planner site search: cube line carried tick="+GameMain.gameTick+
                    " item="+lineItem+" study="+id+" "+chain.LineProgress);
            }
            if (chain!=null && !kept && (own || chain.Carried) && !chain.HasCommittedConstruction)
            { chain.Dispose(); chain=null; optionalMatrix=0; }
            // The finished topic is cleared once. After that the trips and
            // clocks belong to the line that goes on building.
            if (!settled)
            {
                currentBatch=null;
                fetchingResearchStock=false;
                retryResearchRoute=nextTick=nextBufferCheck=nextFeedSurvey=matrixScanAt=0;
                siteReview.Clear();
                backgroundNote=MatrixStatus=null;
                settledStudy=kept && chain.Carried ? id : 0;
                settledLevel=selectedLevel;
            }
            if (chain!=null || research!=null || done && (expansion.Job!=null || labBuilder!=null)) return;
            Status=active.name+(done ? " 연구 완료 · 다음 연구 확인 중" : " 연구 변경 · 대기열 확인 중");
            active=null;
            settledStudy=0;
            ResetStudyPlanning();
        }

        private bool stressObserved;
        internal static bool StressShift(long tick,int topic)
        {
            var industry=RemoteIndustry.Current;
            if (topic!=DysonForecast.StressTech || industry==null || !industry.Scaling) return false;
            var owner=industry.Campaign.Controller;
            return owner!=null && owner.CampaignStudy(topic) && tick==GameMain.gameTick &&
                owner.StressCampaign() && owner.active!=null && owner.active.ID==topic &&
                owner.selectedLevel==owner.history.TechState(topic).curLevel;
        }

        internal bool WorkshopStudy()
        {
            return CampaignStudy(history.currentTech) ||
                Scaling && physicalLayerOnly && !Complete && game==GameMain.data && history==GameMain.history &&
                player==AutomationActor.Current && AutomationActor.IsCompanion && !queueEdited && temporaryStudy==0 &&
                history.currentTech==0 && history.techQueueLength==0;
        }

        internal bool CampaignStudy(int topic)
        {
            return Scaling && physicalLayerOnly && !Complete && game==GameMain.data && history==GameMain.history &&
                player==AutomationActor.Current && AutomationActor.IsCompanion && topic==history.currentTech &&
                WorkingStudy(topic) &&
                history.techQueue!=null && history.techQueue.Length>0 && history.techQueue[0]==topic;
        }

        private bool StressCampaign()
        {
            return launchOrder!=null && launchOrder==RemoteIndustry.Current.Launch && launchOrder.Scale &&
                launchOrder.Overlap && !launchOrder.Parked && history.TechUnlocked(1522) && suspendedForStudy==0 &&
                !GameMain.isPaused && !matrixFreight && currentBatch==null && !RemoteIndustry.Current.PendingRemote;
        }

        internal static bool OwnsQueuedStudy(int current,int automatic,int length,bool edited,int temporary)
        {
            return current>0 && automatic==current && length==1 && !edited && temporary==0;
        }

        // A paid production chain can outlive its original research topic.
        // ReviewAway can enqueue the next topic while that chain is parked.
        // Follow the live reader without resetting the chain's bills,
        // changing the native queue or taking over an outstanding walk.
        private void BindBackgroundReader()
        {
            if (!Scaling || !physicalLayerOnly || !history.TechUnlocked(1606) ||
                !WorkingStudy(history.currentTech) ||
                active!=null && active.ID==history.currentTech || research!=null || currentBatch!=null ||
                active!=null && !ResearchDone(active) || chain==null && expedition==null && expansion.Job==null ||
                matrixFreight || player.factory!=home.factory || player.sailing || AutomationActor.Planet!=home ||
                InterplanetaryFlight.LandingPending(player) || RemoteIndustry.Current.PendingRemote) return;
            var chosen=LDB.techs.Select(history.currentTech);
            if (chosen==null || !chosen.IsLabTech || ResearchDone(chosen)) return;
            active=lastSelected=chosen;
            selectedLevel=history.TechState(chosen.ID).curLevel;
            if (lab==null || !lab.Working() || lab.PreviousDelivery(chosen.ID)) lab=ResearchLab.Find(player);
            research=new AutoBuilder(chosen,KnownSources(),productionDemand,lab) { Phase=Phase };
            nextReaderSet=nextDeliveryCheck=nextStationService=nextTierDelivery=retryResearchRoute=0;
            UnityEngine.Debug.Log("DSP Layout Planner site search: reader tick="+GameMain.gameTick+
                " tech="+chosen.ID+" feeder="+(lab==null ? 0 : lab.StorageEntity));
        }

        internal static bool ContinueLatitude(int topic,int automatic,int priorLength,int current,int length,
            int oldLevel,int level,bool edited,int temporary)
        {
            return topic==DysonForecast.StressTech && OwnsQueuedStudy(topic,automatic,priorLength,edited,temporary) &&
                current==0 && length==0 && oldLevel>0 && level==oldLevel+1;
        }

        // The collider needs frames, so 1503 and 1521 come before 1142. The
        // last topics use blue and red only, or can wait.
        // The yellow cubes of the first hour lie idle until Purple runs.
        // Spent on the collectors they bring the hydrogen two hours sooner.
        private static readonly int[] BlockStudyOrder={1103,1104,1131,1132,1133,1302,1202,1312,1711,1502,1503,1521,1511,1512,1606,
            1142,1134,1416,1125,1126,1143,1703,1141,1303,1704,1705,1151,1152,1153,1522,1523,3601,3501,3602,3502,3503,3401,3504,3603,3402,3403,3604,3505};
        // Larger loads and faster carriers. Green sets the pace of the last
        // topic while thousands of the other cubes lie idle.
        // Every miner, well and collector gives a tenth more per topic.
        private static bool Freight(int topic)
        {
            return topic>=3401 && topic<=3403 || topic>=3501 && topic<=3505 || topic==3603 || topic==3604;
        }
        private static readonly int[] LargerLoads={3501,3502,3401,3503,3504};
        private bool LoadsFirst()
        {
            var blocks=localFreight==null ? null : localFreight.Blocks;
            return blocks!=null && blocks.LoadsFirst;
        }
        private long blockReaderAt;
        // Cubes keep coming while the labs work, so two fifths of a topic's
        // bill are enough to start it.
        private bool CubesReady(TechProto topic,PlanetaryFreight.BlockWorks blocks)
        {
            // Every minute the collectors come earlier saves cracking rows.
            int fifths=topic.ID==1606 ? 1 : Freight(topic.ID) ? 5 : 2;
            return topic.Items.All(item=>(ResearchStock(item)+blocks.Stored(item))*5>=MissingItems(topic,item)*fifths);
        }
        // Yellow decides when the collectors and the green cube are known.
        // The better ore yield costs as much and can follow both.
        private IEnumerable<int> BlockStudies()
        {
            bool early=!history.TechUnlocked(1606) || !history.TechUnlocked(1705);
            var stars=RemoteIndustry.Current==null ? null : RemoteIndustry.Current.Stars;
            if(stars!=null && history.TechUnlocked(1705) && (!history.TechUnlocked(3404) || !history.TechUnlocked(4103)))
            {
                if(stars.Urgent)
                    return WithParents(new[]{3601,3602,3603,3604,4103,3404}.Concat(BlockStudyOrder.Where(i=>
                        (i<1151 || i>1153 || HasCoater()) && (history.TechUnlocked(1522) || !Freight(i)))));
                if(stars.Prepare && history.TechUnlocked(3505) && history.TechUnlocked(1522) && history.TechUnlocked(3403) &&
                    (OreBalance.Shortages.Length==0 || history.TechUnlocked(3604)))
                    return WithParents(BlockStudyOrder.Where(i=>i<1151 || i>1153 || HasCoater()).Concat(new[]{4103,3404}));
            }
            bool fusion=history.TechUnlocked(1705) || history.TechUnlocked(1606) && history.TechUnlocked(1142) &&
                home!=null && home.factory!=null && !PlayerStock.SharedHome(home.factory);
            // Spend the first sustained yellow supply on production and
            // silos, then cargo. Mining and latitude resume below afterwards.
            if(history.TechUnlocked(1605) && !history.TechUnlocked(3504))
            {
                bool freight=history.TechUnlocked(1522) || history.currentTech==1522;
                return WithParents(BlockStudyOrder.Where(i=>i!=1523 && i!=3602 &&
                    (!Freight(i) || freight && i>=3501 && i<=3504) &&
                    (i<1151 || i>1153) && (i!=1416 || fusion)));
            }
            if(OreBalance.Shortages.Length>0)
            {
                var mining=early ? new[]{3601,3602} : new[]{3601,3602,3603,3604};
                bool coater=!early && HasCoater();
                return WithParents(mining.Where(i=>history.CanEnqueueTech(i)).Concat(BlockStudyOrder.Where(i=>early ?
                    i!=3602 && (i<1151 || i>1153) && !Freight(i) && (i!=1416 || fusion) :
                    (coater || i<1151 || i>1153) && (history.TechUnlocked(1522) || !Freight(i)))));
            }
            // The first reactor can burn rods while Green is still in the labs.
            if(early) return WithParents(BlockStudyOrder.Where(i=>i!=3602 && (i<1151 || i>1153) && !Freight(i) && (i!=1416 || fusion)));
            // Proliferators are of use to those with a spray coater only.
            bool coat=HasCoater();
            return WithParents((LoadsFirst() ? LargerLoads.Concat(BlockStudyOrder) : BlockStudyOrder).Where(i=>
                (coat || i<1151 || i>1153) && (history.TechUnlocked(1522) || !Freight(i))));
        }
        // The surface controller hands over with different topics behind it.
        // A topic whose own prerequisite is not on the list would stay closed
        // for good, so a missing prerequisite goes before it.
        private List<int> WithParents(IEnumerable<int> order)
        {
            var found=new List<int>();
            var seen=new HashSet<int>();
            foreach(int id in order) AddStudy(id,seen,found);
            return found;
        }
        private void AddStudy(int id,HashSet<int> seen,List<int> found)
        {
            var topic=LDB.techs.Select(id);
            if(topic==null || !topic.IsLabTech || !seen.Add(id)) return;
            foreach(int parent in StudyParents(topic))
                if(!history.TechUnlocked(parent)) AddStudy(parent,seen,found);
            found.Add(id);
        }
        private long nextStudyYield;
        // A topic that waits for one colour leaves every lab idle. The native
        // history keeps its paid hashes, so a topic with cubes can go first.
        private void YieldStudy(PlanetaryFreight.BlockWorks blocks)
        {
            long tick=GameMain.gameTick;
            if(tick<nextStudyYield && nextStudyYield-tick<=1800) return;
            nextStudyYield=tick+1800;
            if(!blocks.HasReader || active==null || !active.IsLabTech || history.currentTech!=active.ID ||
                !OwnsQueuedStudy(active.ID,automaticStudy,history.techQueueLength,queueEdited,temporaryStudy) ||
                currentBatch!=null || fetchingResearchStock || research!=null && (!research.CanPauseForDelivery ||
                    research.CarryingLabCargo || research.HasCommittedConstruction || research.PreparingResearchFactory)) return;
            int empty=active.Items.FirstOrDefault(i=>ResearchStock(i)+blocks.Stored(i)<Math.Min(20,MissingItems(active,i)));
            int waiting=active.ID;
            // The stress study takes every yellow cube for hours. Its paid part is not lost.
            var choice=waiting!=DysonForecast.StressTech || !blocks.LoadsFirst ? null :
                LargerLoads.Select(i=>LDB.techs.Select(i)).FirstOrDefault(t=>t!=null && !ResearchDone(t) &&
                    history.CanEnqueueTech(t.ID) && StudyParents(t).All(history.TechUnlocked));
            if(choice==null)
            {
            if(empty==0) return;
            choice=BlockStudies().OrderByDescending(i=>i==1606).Select(i=>LDB.techs.Select(i)).FirstOrDefault(t=>t!=null && t.ID!=waiting &&
                !t.Items.Contains(empty) && !ResearchDone(t) && history.CanEnqueueTech(t.ID) &&
                StudyParents(t).All(history.TechUnlocked) && CubesReady(t,blocks));
            }
            if(choice==null) return;
            history.RemoveTechInQueue(0);
            QueueAutomaticStudy(choice.ID);
            if(history.currentTech!=choice.ID)
            {
                if(history.currentTech==0) QueueAutomaticStudy(waiting);
                return;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: study tick="+tick+" swap="+choice.ID+
                " waiting="+waiting+" empty="+empty);
            if(research!=null) research.Dispose();
            research=null;
            RefreshForecast();
            ResetStudyPlanning();
            active=lastSelected=choice;
            selectedLevel=history.TechState(choice.ID).curLevel;
        }
        // BlockTurn keeps the partial layer until the last cell, so the
        // separate launch controller cannot offer these studies in time.
        private TechProto ShellStudy(PlanetaryFreight.BlockWorks blocks)
        {
            if(!blocks.HasReader || !blocks.LaunchWaiting || growingLayer==null ||
                history.dysonNodeLatitude<FullSpherePlan.RequiredLatitude || history.dysonNodeAbsorbInterval<=120) return null;
            int id=history.TechUnlocked(4201) ? 4202 : 4201;
            var tech=LDB.techs.Select(id);
            if(tech==null || !tech.IsLabTech || tech.Items==null || tech.Items.Length==0 ||
                tech.Items.Any(i=>i<6001 || i>6005) || history.TechUnlocked(id) ||
                !history.CanEnqueueTech(id) || !StudyParents(tech).All(history.TechUnlocked)) return null;
            return tech;
        }
        private void QueueBlockStudy(PlanetaryFreight.BlockWorks blocks)
        {
            YieldStudy(blocks);
            if(history.techQueueLength!=0 || history.currentTech!=0 || active!=null || research!=null ||
                queueEdited || temporaryStudy!=0) return;
            var open=BlockStudies().Select(i=>LDB.techs.Select(i)).Where(t=>t!=null &&
                !ResearchDone(t) && history.CanEnqueueTech(t.ID) && StudyParents(t).All(history.TechUnlocked)).ToList();
            var shell=ShellStudy(blocks);
            var latitude=blocks.LatitudeTight ? open.FirstOrDefault(t=>t.ID==DysonForecast.StressTech) : null;
            var choice=shell ?? latitude ?? open.FirstOrDefault(t=>CubesReady(t,blocks)) ?? open.FirstOrDefault();
            if(choice==null) return;
            if(shell==null && latitude==null && choice!=open[0])
                UnityEngine.Debug.Log("DSP Layout Planner site search: study tick="+GameMain.gameTick+" filler="+choice.ID+
                    " waiting="+open[0].ID);
            QueueAutomaticStudy(choice.ID);
            if(history.currentTech!=choice.ID) return;
            if(shell!=null || latitude!=null)
                UnityEngine.Debug.Log("DSP Layout Planner site search: shell study tick="+GameMain.gameTick+
                    " tech="+choice.ID+" latitude="+history.dysonNodeLatitude+" interval="+history.dysonNodeAbsorbInterval);
            active=lastSelected=choice;
            selectedLevel=history.TechState(choice.ID).curLevel;
        }
        private bool BlockTurn()
        {
            var blocks=localFreight==null ? null : localFreight.Blocks;
            // At a paid boundary the new rows supersede speculative supply
            // chains. Keep live construction, study cargo and freight intact.
            if(blocks!=null && expansion.Job!=null &&
                chain==null && labBuilder==null && player.factory==home.factory &&
                AutomationActor.IsCompanion && AutoBuilder.CanStartSurfaceOrder(player) && blocks.Safe() &&
                (expansion.CanYieldToStudy || expansion.Chain!=null && expansion.CanPauseForDelivery &&
                 !expansion.Chain.HasCommittedConstruction && !expansion.Chain.IsFundedStudyLot &&
                 !expansion.Chain.SupplyingStudy))
            {
                AutoBuilder.LogisticsBench.Note("release expansion");
                expansion.Failed(new ProductionSiteUnavailable("block factory ready"));
            }
            if(blocks==null) return false;
            if(research!=null && research.PreparingResearchFactory && expansion.Job==null && chain==null && labBuilder==null &&
                !fetchingResearchStock && player.factory==home.factory && AutomationActor.IsCompanion &&
                AutoBuilder.CanStartSurfaceOrder(player) && blocks.Safe() && research.ReleaseStudyFactory())
                AutoBuilder.LogisticsBench.Note("release study factory");
            string held=RowsHeldBy(blocks);
            if(held!=null) return RowsWait(held);
            long tick=GameMain.gameTick;
            // An optional study may hold the queue for hours after the last
            // cell. Its paid hashes stay in the native history.
            if((research==null || research.CanPauseForDelivery && !research.CarryingLabCargo) &&
                !fetchingResearchStock && AutoBuilder.CanStartSurfaceOrder(player) && FinishStationShell(tick))
            {
                if(research!=null) research.Dispose();
                research=null;
                launch.Tick();
                Status=launch.Status;
                Complete=launch.Complete && !launchForScience;
                UnityEngine.Debug.Log("DSP Layout Planner site search: blocks tick="+tick+" shell closed="+Complete+" "+Status);
                return true;
            }
            QueueBlockStudy(blocks);
            if(queueEdited && active==null && research==null && history.currentTech>0)
            {
                var head=LDB.techs.Select(history.currentTech);
                if(head!=null && head.IsLabTech && !ResearchDone(head))
                {
                    ResetStudyPlanning();
                    active=lastSelected=head;
                    selectedLevel=history.TechState(head.ID).curLevel;
                }
            }
            if(HomeYellow(blocks,tick)) return true;
            if(!blocks.Running && KeepLinesFed(tick)) return true;
            if(!blocks.Running && studyRoutes!=null && labBuilder==null)
            {
                if(tick-studyRoutesAt<600) return false;
                studyRoutes.Dispose();
                studyRoutes=null;
                studySweep=false;
                nextStudyRow=tick+1800;
                UnityEngine.Debug.Log("DSP Layout Planner site search: study routes given up tick="+tick+" after="+(tick-studyRoutesAt));
            }
            if(Support!=null && Support.Enabled && Phase!=null && Phase.Local(player.factory) &&
                SurfacePower.SharedHomeGrid(player.factory,tick) && !blocks.Running && !blocks.Walking && currentBatch==null &&
                !fetchingResearchStock && (research==null || research.CanPauseForDelivery && !research.CarryingLabCargo) &&
                AutoBuilder.CanStartSurfaceOrder(player) && Support.Advance(player,tick,true))
            { Status=Support.Status; return true; }
            if(blocks.RequestedStudy(history.currentTech) && blocks.HasReader && !fetchingResearchStock && currentBatch==null &&
                (research==null || research.CanPauseForDelivery && !research.CarryingLabCargo) &&
                !FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)) &&
                AutoBuilder.CanStartSurfaceOrder(player))
            {
                string wait=studyStalled ? blocks.WishStudyWait(history.currentTech) : null;
                if(!blocks.Turn() && blocks.Purple && !blocks.Pending && TryCampaignGas(tick)) return true;
                Status=blocks.Running ? blocks.Status : wait ?? "연구소에서 요청 기술 연구 중";
                return true;
            }
            if(research==null && (active==null && history.techQueueLength==0 && (blocks.Pending || blocks.LaunchWaiting) ||
                queueEdited && (active==null || !active.IsLabTech) && currentBatch==null && !fetchingResearchStock) &&
                AutoBuilder.CanStartSurfaceOrder(player) && !FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
            {
                rowIdle=rowReport=0;
                return blocks.Turn() || blocks.LaunchWaiting;
            }
            if(active==null || !active.IsLabTech || history.currentTech!=active.ID) return RowsWait("no study");
            if(research==null)
            {
                if(lab==null || !lab.Working() || lab.PreviousDelivery(active.ID)) lab=ResearchLab.Find(player);
                research=new AutoBuilder(active,KnownSources(),productionDemand,lab) { Phase=Phase };
                nextDeliveryCheck=nextReaderSet=retryResearchRoute=blockReaderAt=0;
            }
            if(!blocks.HasReader && (fetchingResearchStock || research.CarryingLabCargo || tick>=blockReaderAt && studyStalled))
            {
                blockReaderAt=tick+900;
                if(ServiceResearchStock()) return true;
            }
            if(fetchingResearchStock || !research.CanPauseForDelivery || research.CarryingLabCargo ||
                FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
                return RowsWait(fetchingResearchStock ? "courier" : !research.CanPauseForDelivery ? "research pause" :
                    research.CarryingLabCargo ? "research cargo" : "fuel");
            if(!AutoBuilder.CanStartSurfaceOrder(player)) return RowsWait("order");
            rowIdle=rowReport=0;
            if(blocks.Turn()) { Status=blocks.Status; return true; }
            if(blocks.LaunchWaiting) return true;
            if(blocks.Purple && !blocks.Pending && TryCampaignGas(tick)) return true;
            // With the labs on station rows, hand refills and new hand-fed
            // factories only keep the builder from the next row.
            if(!blocks.Pending && blocks.HasReader) { Status=blocks.Status; return true; }
            return blocks.Pending;
        }

        private string rowHold;
        private long rowHoldSince,rowIdle,rowReport;
        private string RowsHeldBy(PlanetaryFreight.BlockWorks blocks)
        {
            if(!blocks.Safe()) return "unsafe";
            if(chain!=null) return "chain";
            if(expansion.Job!=null) return "expansion "+expansion.WorkItem;
            if(labBuilder!=null) return "lab";
            if(labRecovery!=null) return "recovery";
            if(launch!=null) return "launch";
            if(preparation!=null && preparation.Preparing) return "preparation";
            if(Support!=null && !Support.CanPrioritizeDelivery && !Support.ExpireQuote(GameMain.gameTick)) return "support";
            if(temporaryStudy!=0) return "side study";
            if(research!=null && research.HasCommittedConstruction) return "research building";
            return research!=null && research.PreparingResearchFactory ? "research factory" : null;
        }
        // Rows that are ready but get no turn. Say what keeps them waiting.
        private bool RowsWait(string cause)
        {
            long tick=GameMain.gameTick;
            if(rowIdle==0) rowIdle=tick;
            if(cause!=rowHold) { rowHold=cause; rowHoldSince=tick; }
            if(tick-rowIdle>=1800 && tick>=rowReport)
            {
                rowReport=tick+36000;
                UnityEngine.Debug.Log("DSP Layout Planner site search: rows wait tick="+tick+" cause="+cause+
                    " for="+(tick-rowHoldSince)+" idle="+(tick-rowIdle));
            }
            return false;
        }

        private PlanetaryFreight localFreight;

        private bool checkLandings=true;
        private IAutomaticConstruction watchedTrip;
        private string watchedStep;
        private long tripSince,tripSample,tripWorkAt,tripWork,tripStudy;
        private int tripStock,tripForge;
        private int watchedKit,watchedItem;
        private UnityEngine.Vector3 tripPoint;
        // A positive deadline allows one retry. A negative one ends the
        // hour off and starts a fresh pair of attempts.
        private readonly Dictionary<int,long> tripRetry=new Dictionary<int,long>();
        private long nextDropLog;

        private bool TripHeld(int item)
        {
            long until;
            return tripRetry.TryGetValue(item,out until) && Math.Abs(until)>GameMain.gameTick;
        }

        private void RecheckWork(bool stop)
        {
            nextTick=GameMain.gameTick;
            if(!stop)
            {
                if(expansion.Job!=null) expansion.Resume(null);
                return;
            }
            var error=new ProductionSiteUnavailable("자재를 다시 준비할게");
            if(expedition!=null) RetireChangedReceiver(error);
            else if(expansion.Job!=null) expansion.Failed(error);
        }

        private void RecheckBench(bool stop)
        {
            nextTick=GameMain.gameTick;
            if(bench==null || !bench.Busy) return;
            if(stop) bench.GiveUp();
            else nextCoilLine=0;
        }

        private bool StalledTrip(IAutomaticConstruction job,int item)
        {
            long now=GameMain.gameTick;
            if(!AutomationActor.IsCompanion || job==null || job.Complete || home==null || home.factory==null ||
                player.factory!=home.factory || player.sailing || player.package==null) return false;
            if(watchedTrip==job && now<tripSample && now>=tripSince) return false;
            var remote=job as RemoteProject;
            var owner=RemoteIndustry.Current;
            if(remote!=null) item=remote.OreItem;
            else if(item==0 && owner!=null) item=owner.TripItem(job);
            if(item==0 && job is StationSupply) item=StationSupply.StationItem;
            if(watchedTrip!=job && TripHeld(item)) return true;
            var run=job as IInterplanetaryRun;
            var builder=job as AutoBuilder;
            var station=job as StationSupply;
            var shipment=remote!=null ? remote.Shipment : station!=null ? station.Shipment : null;
            string step=shipment!=null ? "shipment/"+shipment.ShipmentMark :
                remote!=null ? remote.TripStep : builder!=null ? builder.TripStep : job.Status ?? "";
            var bag=player.package;
            int kit=0,craft=0;
            for(int i=0;i<bag.size;i++) kit=unchecked(31*kit+bag.grids[i].itemId*397+bag.grids[i].count);
            var forge=player.mecha.forge;
            if(forge!=null && forge.tasks!=null && forge.tasks.Count>0)
            {
                var head=forge.tasks[0];
                craft=unchecked((head.recipeId*397+head.count)*397+head.tick);
                kit=unchecked(31*kit+craft);
            }
            bool study=history.techQueueLength>0 && (step.Contains("기존 연구 유지") || step.Contains("연구 중 "));
            bool moving=run!=null && run.Travelling || remote!=null && remote.RealWait ||
                builder!=null && builder.TripBusy || study || shipment!=null && shipment.Ordered;
            // Walking, status changes and reshuffling the bag can keep the short
            // clock alive. Give the actual kit, build or flight its own clock.
            var worker=remote!=null ? remote.TripBuilder : station!=null ? station.TripBuilder : builder;
            long work=shipment!=null ? shipment.ShipmentMark : remote!=null ? remote.TripWork :
                station!=null ? station.TripWork : 0;
            if(worker!=null) work=unchecked(work*397+worker.PaidBlockParts);
            long hashes=(study || worker!=null && worker.NeedsOwnStudy) && history.currentTech>0 ?
                history.TechState(history.currentTech).hashUploaded : 0;
            int stock=remote!=null ? remote.TripKit() : item>0 ? bag.GetItemCount(item) : 0;
            if(watchedTrip!=job || now<tripWorkAt || work!=tripWork || hashes!=tripStudy ||
                stock>tripStock || run!=null && run.Travelling || shipment!=null && shipment.Ordered ||
                worker!=null && !worker.NeedsOwnStudy && worker.TripBusy || craft!=0 && craft!=tripForge)
            {
                tripWorkAt=now;
                if(watchedTrip!=job || work!=tripWork) tripStock=0;
                tripStock=Math.Max(tripStock,stock);
                tripWork=work; tripStudy=hashes;
            }
            tripForge=craft;
            if(moving || watchedTrip!=job || now<tripSince || step!=watchedStep || kit!=watchedKit ||
                (tripPoint-player.position).sqrMagnitude>1)
            {
                watchedTrip=job; watchedItem=item; tripPoint=player.position; watchedStep=step;
                watchedKit=kit; tripSince=now;
            }
            tripSample=now+600;
            bool idle=now-tripWorkAt>=108000 && (remote!=null || station!=null || builder!=null);
            if(!idle && now-tripSince<72000) return false;
            if(shipment!=null) shipment.ShipmentEnded("trip-watch");
            else UnityEngine.Debug.Log("DSP Layout Planner site search: wait ended item="+item+
                " for=trip ticks="+(now-(idle ? tripWorkAt : tripSince))+" cause=no-trip-progress");
            long last;
            bool repeat=tripRetry.TryGetValue(item,out last) && last>0;
            tripRetry[item]=repeat ? -(now+216000) : now+600;
            UnityEngine.Debug.Log("DSP Layout Planner site search: no progress kind="+job.GetType().Name+
                " step="+step.Replace('\n',' ')+" since="+tripSince+" item="+item+" retry="+Math.Abs(tripRetry[item]));
            watchedTrip=null;
            return true;
        }

        private void ForgetTrip(IAutomaticConstruction dropped)
        {
            if(dropped==null) return;
            if(GameMain.gameTick>=nextDropLog)
            {
                nextDropLog=GameMain.gameTick+600;
                UnityEngine.Debug.Log("DSP Layout Planner site search: trip released tick="+GameMain.gameTick+
                    " kind="+dropped.GetType().Name+" commission="+(dropped==commissioning)+" matrix="+matrixFreight);
            }
            if(dropped==commissioning) { commissioning=null; commissionOre=0; }
            if(dropped==yellowFreight) yellowFreight=null;
            if(dropped==watchedTrip) watchedTrip=null;
            if(dropped==gapJob) ReportGap(null,null);
            checkLandings=true;
            if(bufferTrip!=null) { bufferTrip.Dispose(); bufferTrip=null; bufferProduct=0; }
            matrixFreight=false;
            freightTopic=freightLevel=0;
        }

        private long nextGivenUp;
        private void NoteGivenUp(Exception why)
        {
            if(expedition==null || GameMain.gameTick<nextGivenUp) return;
            nextGivenUp=GameMain.gameTick+600;
            var remote=expedition as RemoteProject;
            UnityEngine.Debug.Log("DSP Layout Planner site search: trip given up tick="+GameMain.gameTick+
                " kind="+expedition.GetType().Name+" item="+(remote==null ? 0 : remote.OreItem)+
                " free="+StudyCargo.FreeSlots(player.package)+" reason="+why.GetType().Name+": "+why.Message.Replace('\n',' '));
        }

        private bool DeferTrip()
        {
            var old=expedition;
            if(home==null || home.factory==null || home.factory.factoryStorage==null ||
                !RemoteIndustry.TryDefer(ref expedition,home)) return false;
            // A conversion to a courier keeps the original object alive.
            if(expedition==null)
            {
                ForgetTrip(old);
                if(Scaling) ResumeHome(null);
            }
            return true;
        }

        private void TickController()
        {
            if (Scaling && physicalLayerOnly && home!=null && !GameMain.isPaused)
            {
                var industry=RemoteIndustry.Current;
                localFreight=industry.LocalRoutes;
                localFreight.ObserveHome(player,home.factory,industry);
                if(checkLandings && player.factory==home.factory && history.ItemUnlocked(2104) &&
                    !player.sailing && home.factory.transport!=null && home.factory.transport.stationPool!=null)
                {
                    industry.RecoverLandings(home);
                    checkLandings=false;
                }
            }
            // ReconcileStudy retires the previous level and its automatic ID.
            // Remember a genuine empty-queue level rollover before it does so.
            bool advance=heldForBand>0 && !GameMain.isPaused && AutomationActor.IsCompanion &&
                player==AutomationActor.Current && Scaling && physicalLayerOnly && suspendedForStudy==0 &&
                StressCampaign() && priorTick<GameMain.gameTick &&
                ContinueLatitude(priorTopic,automaticStudy,priorQueue.Length,history.currentTech,history.techQueueLength,
                    priorLevel,history.TechState(priorTopic).curLevel,queueEdited,temporaryStudy);
            if (AutomationActor.IsCompanion && !GameMain.isPaused && GameMain.data==game && AutomationActor.Current==player)
            {
                // Finish a shared unlock before selecting another job on this tick.
                bool finished = !Scaling && active!=null && research!=null && research.StudyFinished;
                bool rollover=Scaling && physicalLayerOnly && !queueEdited && temporaryStudy==0 &&
                    priorQueue.Length==2 && priorTopic>0 && priorTopic==automaticStudy && QueueUnchanged(1) &&
                    history.TechUnlocked(1605) && history.TechUnlocked(priorTopic) &&
                    history.currentTech==priorQueue[1] && queuedHere.Contains(history.currentTech);
                { long costAt=PlanCost.Start(); ReconcileStudy(); PlanCost.End("reconcile",costAt); }
                if(rollover) ResumeStationStudy();
                if(Scaling && !queueEdited) AppendStationStudy(GameMain.gameTick);
                { long costAt=PlanCost.Start(); if(Scaling) AppendStudy(GameMain.gameTick); PlanCost.End("append",costAt); }
                if (finished && active==null && expedition==null && expansion.Freight==null &&
                    player.movementState==EMovementState.Walk) return;
                BindBackgroundReader();
            }
            if (phaseA != null)
            {
                if (phaseA.Discontinuous(GameMain.gameTick)) { CancelFeedRun(); nextFeedSurvey=0; }
                phaseA.Observe(GameMain.gameTick);
                if (GameMain.gameTick%3600==0 && Scaling && !GameMain.isPaused) SampleOpening(GameMain.gameTick);
                if (Scaling && !GameMain.isPaused)
                {
                    RemoteIndustry.Current.ObserveRoutes(home);
                    if (history.currentTech==DysonForecast.StressTech &&
                        WorkingStudy(history.currentTech))
                    {
                    RemoteIndustry.Current.ObserveCollider(home,GameMain.gameTick);
                    if (physicalLayerOnly && StressShift(GameMain.gameTick,history.currentTech))
                    {
                        if (!stressObserved)
                            UnityEngine.Debug.Log("DSP Layout Planner site search: campaign stress tick="+GameMain.gameTick+
                                " level="+selectedLevel);
                        stressObserved=true;
                        MeterGreen(GameMain.gameTick);
                        if (GameMain.gameTick%60==0 && SharedShift && home.factory!=null)
                            FactoryStock.FusionReady(home.factory);
                    }
                }
                }
            }
            if (InterplanetaryFlight.LandingPending(player))
            {
                Status = InterplanetaryFlight.HopStatus(player);
                return;
            }
            if (stopAtMission && history.TechUnlocked(DysonForecast.MissionTech))
            {
                Status = "임무 완료 연구를 마쳤습니다.";
                Complete = true;
                return;
            }
            if (launchOrder!=null && launchOrder.ReviewDue && launchOrder.Reconsider())
            {
                if (preparation!=null) { preparation.Dispose(); preparation=null; }
                if (launch!=null) { launch.Dispose(); launch=null; }
                growingLayer=null; plannedLatitude=-1;
                RefreshForecast();
            }
            if (launchOrder==null || !launchOrder.Parked) SyncLaunchBand(GameMain.gameTick);
            if (advance && launchOrder!=null && !launchOrder.Parked && launchOrder.AtHome(player) &&
                preparation!=null && growingLayer!=null && launchOrder.Layer==growingLayer &&
                active==null && expansion.Job==null && chain==null && research==null && expedition==null &&
                FirstPadsDue(GameMain.gameTick) && history.dysonNodeLatitude<targetLatitude &&
                history.currentTech==0 && history.techQueueLength==0 && history.CanEnqueueTech(priorTopic))
            {
                RefreshForecast();
                QueueAutomaticStudy(priorTopic);
                if (history.currentTech==priorTopic && automaticStudy==priorTopic)
                {
                    active=lastSelected=LDB.techs.Select(priorTopic);
                    selectedLevel=history.TechState(priorTopic).curLevel;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: launch rollover tick="+GameMain.gameTick+
                        " level="+selectedLevel+" topic="+priorTopic);
                }
            }
            if (preparation!=null && !queueEdited && !OwnsQueuedStudy(history.currentTech,automaticStudy,history.techQueueLength,
                queueEdited,temporaryStudy)) preparation.CancelParcel();
            if (launchOrder!=null && launchOrder.Parked)
            {
                if (preparation!=null) { preparation.Dispose(); preparation=null; }
                if (launch!=null) { launch.Dispose(); launch=null; }
                growingLayer=null;
            }
            if (bench!=null && bench.Waiting && !GameMain.isPaused) bench.CheckKit(GameMain.gameTick);
            if (bench!=null && bench.Waiting && history.TechUnlocked(1605) && !GameMain.isPaused &&
                player.factory==home.factory && expedition==null && WorkshopStudy() && !bench.Busy)
                bench.FinishKit();
            if (bench!=null && bench.Busy && !GameMain.isPaused)
            {
                if(bench.Mall)
                {
                    var workshop=localFreight==null ? null : localFreight.Blocks;
                    if(workshop==null || workshop.Revoked) bench.Dispose();
                    else if(!workshop.Safe()) return;
                    else QueueBlockStudy(workshop);
                }
                else ContinueFundedResearch();
                if (bench.Busy && bench.Step())
                {
                    var supply=bench.Trip(); if(supply!=null) expedition=supply;
                    if(JobWatch.Sample!=null && JobWatch.Sample.Untracked && supply==null && bench.Busy)
                    {
                        JobWatch.Sample.Note(bench,"LogisticsBench",bench.Mall ? "mall" : "kit",0,0,RecheckBench);
                        JobWatch.Sample.Worked(bench.StockMark());
                    }
                    Status=bench.Status; return;
                }
            }
            ResumeFreight();
            if (terrainOrder!=null && expedition==null && expansion.Job==null && Phase!=null &&
                !Phase.WaitingFor(terrainItem) && AutoBuilder.CanStartSurfaceOrder(player))
            {
                expedition=terrainOrder;
                terrainOrder=null;
                matrixFreight=terrainFreight;
                freightTopic=terrainTopic; freightLevel=terrainLevel;
                terrainFreight=false; terrainTopic=terrainLevel=0;
            }
            if (expedition != null)
            {
                if(StalledTrip(expedition,expedition==commissioning ? commissionOre : expedition==yellowFreight ? 1004 : 0))
                {
                    RetireChangedReceiver(new ProductionSiteUnavailable("출장 준비를 잠시 미뤘어"));
                    return;
                }
                if (temporaryStudy > 0) { EndTemporaryStudy(); nextAwayReview=0; }
                if (Scaling)
                {
                    ReviewAway(expedition,null);
                    if (bufferTrip!=null)
                    {
                        bool busy=AdvanceBufferTrip();
                        // The trip itself may have consumed the entire service
                        // window. Give the kit time after the actual delivery.
                        if (bufferTrip==null) nextStationService=GameMain.gameTick+1800;
                        if (busy) return;
                    }
                }
                var remote=expedition as RemoteProject;
                if (remote!=null && remote.Needless)
                {
                    if(remote.ReturnUnused()) { Status=remote.Status; return; }
                    // An older version, or a moment without a stock count,
                    // ordered this flight. The goods are at home already.
                    UnityEngine.Debug.Log("DSP Layout Planner site search: trip not needed tick="+GameMain.gameTick+" item="+remote.OreItem);
                    CompanionNews.Tell("trip.skip",remote.OreItem,0,home.id);
                    ForgetTrip(expedition);
                    expedition.Dispose();
                    expedition=null;
                    nextColonyCheck=0;
                    ResumeHome(null);
                    Status=LayoutPlanner.ItemName(remote.OreItem)+" 재고가 이미 충분해서 출장을 취소했습니다.";
                    return;
                }
                if (remote!=null && Phase!=null) remote.Phase=Phase;
                var stationPrep=expedition as StationSupply;
                if (matrixRun!=null && AdvanceMatrixRun(GameMain.gameTick)) return;
                // While an unissued receiver is still gathering parts, the
                // powered return can be waiting on local motors and chips.
                // Run only a bounded parcel at a clean home boundary. Tick
                // the same station job again once the walk returns.
                if (stationPrep!=null && SharedShift && !matrixFreight && !RemoteIndustry.Current.PendingRemote &&
                    history.dysonNodeLatitude<15 && expansion.ConversionConnected>0 &&
                    GameMain.gameTick-expansion.ConversionConnected<216000 &&
                    GameMain.gameTick>=nextMicroCopper && stationPrep.OptionalParts &&
                    stationPrep.CanStudyAtHome && TryMicroCopper(GameMain.gameTick,true)) return;
                // A relay can take longer than its own retry interval. Finish
                // any cargo already in transit above, but do not start a new
                // ingredient trip in the middle of an import station order.
                if (SharedShift && !matrixFreight && !RemoteIndustry.Current.PendingRemote &&
                    remote!=null && !remote.InTransit && remote.CanStudyAtHome &&
                    ServiceScaleRelay(GameMain.gameTick)) return;
                if (Scaling && history.TechUnlocked(1605) && !matrixFreight &&
                    !RemoteIndustry.Current.PendingRemote && active!=null && active.IsLabTech &&
                    WorkingStudy(active.ID) &&
                    (remote!=null && !remote.InTransit && remote.CanStudyAtHome ||
                     stationPrep!=null && !stationPrep.Travelling && stationPrep.CanStudyAtHome) &&
                    expansion.Job==null && labBuilder==null && currentBatch==null &&
                    (chain==null || history.TechUnlocked(1606) && chain.CanPauseForDelivery &&
                        !chain.HasCommittedConstruction && !chain.WaitingForStudyReceipt) &&
                    (fetchingResearchStock || (research==null || research.CanPauseForDelivery &&
                     !research.HasCommittedConstruction) && AutoBuilder.CanStartSurfaceOrder(player)) &&
                    expedition!=commissioning && ServiceStationStudy()) return;
                try { long costAt=PlanCost.Start(); expedition.Tick(); PlanCost.End("expedition",costAt); }
                catch (OreSourceUnavailable blocked)
                {
                    NoteGivenUp(blocked);
                    if (Phase!=null) Phase.ParkOre(blocked.Item);
                    if (!DeferTrip()) RetireChangedReceiver(blocked);
                    Status=Phase==null ? blocked.Message : Phase.Blocker;
                    nextTick=GameMain.gameTick+60;
                    return;
                }
                catch(LocalSupplyNeeded error)
                {
                    NoteGivenUp(error);
                    if(!DeferTrip())
                    {
                        if(!AutomationActor.IsCompanion || player.factory!=home.factory || player.sailing) throw;
                        RetireChangedReceiver(new ProductionSiteUnavailable(error.Message));
                    }
                    Status=error.Message+" · 현지 공급을 보강한 뒤 개척 재개";
                    return;
                }
                catch(SupplyShortage shortage)
                {
                    NoteGivenUp(shortage);
                    if(!DeferTrip())
                    {
                        if(!AutomationActor.IsCompanion || player.factory!=home.factory || player.sailing) throw;
                        RetireChangedReceiver(new ProductionSiteUnavailable(shortage.Message));
                    }
                    Status=LayoutPlanner.ItemName(shortage.Item)+" 조달 후 원격 증설 재개";
                    return;
                }
                catch (ProductionSiteUnavailable error)
                {
                    NoteGivenUp(error);
                    if (remote!=null && remote.CollectorOrder)
                        nextGasReview=GameMain.gameTick+72000;
                    if(DeferTrip())
                    {
                        Status="개척 설비 유지 · 다른 공급 경로 검토 · "+error.Message;
                        return;
                    }
                    if (player.factory!=home.factory || AutomationActor.Planet!=home) throw;
                    if(error.CargoFull && localFreight!=null && localFreight.Blocks!=null)
                        localFreight.Blocks.KitBlocked(player.factory,player);
                    if (!matrixFreight)
                    {
                        if (error.CargoFull && HoldFreight(stationPrep)) return;
                        if (error.CargoFull && SharedShift && stationPrep!=null && stationPrep.OptionalParts)
                        {
                            // Leave paid parts in the companion inventory. Another class can
                            // finish a pending bill before a new freight quote consumes them.
                            nextGrowth=nextScalePort=GameMain.gameTick+18000;
                            UnityEngine.Debug.Log("DSP Layout Planner site search: deferred freight kit tick="+GameMain.gameTick);
                        }
                        else if (!AutomationActor.IsCompanion || player.sailing) throw;
                        RetireChangedReceiver(error);
                        return;
                    }
                    ReplanMatrixShipment(error);
                    return;
                }
                catch(ForeignOrder) { throw; }
                catch(InvalidOperationException error)
                {
                    if(!AutomationActor.IsCompanion || player.factory!=home.factory || AutomationActor.Planet!=home ||
                        player.sailing || remote==null && stationPrep==null) throw;
                    RetireChangedReceiver(new ProductionSiteUnavailable(error.Message));
                    return;
                }
                Status = expedition.Status;
                if(JobWatch.Sample!=null && JobWatch.Sample.Untracked && !expedition.Complete)
                    JobWatch.Sample.Note(expedition,expedition.GetType().Name,Status ?? "trip",watchedItem,0,RecheckWork);
                // A latitude can finish while paying a collector. Keep the
                // exact order across the automatic study rollover, at home.
                if (remote!=null && remote.PaidCollectorStage && !remote.InTransit && remote.CanStudyAtHome &&
                    !matrixFreight && Scaling && heldForBand>0 && growingLayer!=null && launchOrder!=null &&
                    launchOrder.Layer==growingLayer && !launchOrder.Parked && launchOrder.Installed(2312)==0 &&
                    launchOrder.AtHome(player) && stagedCollector==null && player.mecha.forge.tasks.Count==0 &&
                    (history.currentTech==0 && history.techQueueLength==0 ||
                     WorkingStudy(history.currentTech)) &&
                    FirstPadsDue(GameMain.gameTick) && AutoBuilder.CanStartSurfaceOrder(player))
                {
                    ParkKit(remote);
                    expedition=null;
                    nextGasReview=nextCollector=GameMain.gameTick+3600;
                    ResumeHome(null);
                    return;
                }
                if (remote!=null && remote.PaidCollectorStage && !remote.InTransit && !matrixFreight &&
                    stagedCollector==null && player.mecha.forge.tasks.Count==0 &&
                    (!SharedShift || startedTurn<=0 || GameMain.gameTick-startedTurn>=144000 ||
                     HandOffCollector(GameMain.gameTick) || FirstPadsDue(GameMain.gameTick) ||
                     RemoteGas.Installed(home)>=10 || !RemoteIndustry.Current.LocalRoutes.CanExtend) &&
                    (!HoldCollector(SharedShift,expansion.SiloKitReady && expansion.EjectorKitReady,
                        growingLayer!=null && HandOffCollector(GameMain.gameTick)) ||
                        KitBoundary(player.package.GetItemCount(1205),player.package.GetItemCount(1406),
                        player.package.GetItemCount(1107)) &&
                    KitYield(GameMain.gameTick,Math.Max(lastKitYield,startedTurn),
                        player.package.GetItemCount(1406)==0 ? player.package.GetItemCount(1107) : 0,
                            new[]{1003,1004,1120}.SelectMany(id=>RemoteIndustry.Current.Standing(home,id))
                                .Distinct().Sum(h=>h.idleShipCount+h.workShipCount))) &&
                (SharedShift || !StressShift(GameMain.gameTick,history.currentTech) || RemoteGas.Installed(home)>=2 ||
                 HandOffCollector(GameMain.gameTick)) &&
                    Scaling && history.currentTech==DysonForecast.StressTech &&
                    WorkingStudy(history.currentTech) && remote.CanStudyAtHome &&
                    AutoBuilder.CanStartSurfaceOrder(player))
                {
                    if (HandOffCollector(GameMain.gameTick))
                    {
                        heldForBand=GameMain.gameTick;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: launch handoff tick="+heldForBand+
                            " silos="+player.package.GetItemCount(2312)+" ejectors="+player.package.GetItemCount(2311));
                    }
                    if (SharedShift) ParkKit(remote);
                    else { ForgetTrip(remote); remote.Dispose(); }
                    expedition=null;
                    nextGasReview=nextCollector=GameMain.gameTick+(stagedCollector==null ? 36000 : 600);
                    nextTierSurvey=nextGrowth=GameMain.gameTick;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: paid collector stage tick="+GameMain.gameTick);
                    ResumeHome(null);
                    return;
                }
                if (remote!=null && remote.CollectorOrder && remote.Complete && Scaling)
                    nextGasReview=GameMain.gameTick;
                if (remote!=null && Phase!=null && remote.WaitingTerrain>0 && terrainOrder==null &&
                    !remote.Complete && AutomationActor.Planet==home)
                {
                    // Keep the exact paid order. Yield the worker until the scan
                    // key changes, without converting a loading world into absence.
                    terrainItem=remote.WaitingTerrain;
                    Phase.ParkOre(terrainItem);
                    terrainOrder=remote;
                    if(watchedTrip==remote) watchedTrip=null;
                    terrainFreight=matrixFreight;
                    terrainTopic=freightTopic; terrainLevel=freightLevel;
                    freightTopic=freightLevel=0;
                    expedition=null;
                    matrixFreight=false;
                    nextTick=GameMain.gameTick+60;
                    return;
                }
                if (expedition.Complete)
                {
                    if(watchedTrip==expedition) { tripRetry.Remove(watchedItem); watchedTrip=null; }
                if (remote!=null && remote.CollectorOrder)
                    nextCollector=GameMain.gameTick+(RemoteIndustry.Current.GreenReceipt>0 ? 36000 : 108000);
                    SurfaceOutlet outlet = RemoteProcurement.Outlet(expedition);
                    if (expedition==yellowFreight)
                    {
                        yellowShipment=outlet!=null || player.package.GetItemCount(1004)>titaniumBefore;
                        yellowFreight=null;
                    }
                    if (outlet != null)
                        supplies.Add(outlet);
                    expedition.Dispose();
                    expedition = null;
                    matrixFreight = false;
                    ResumeHome(outlet);
                    if(commissioning!=null && commissioning.Complete)
                    {
                        commissioning=null;
                        AutoBuilder.LogisticsBench.Note("dock "+commissionOre);
                        if(commissionOre==1004 && !RemoteIndustry.Current.OreDock(home,1003) &&
                            AutoBuilder.CanStartSurfaceOrder(player))
                        {
                            nextColonyCheck=0;
                            AssignColonyMill(KnownSources());
                        }
                    }
                }
                return;
            }
            try { long costAt=PlanCost.Start(); TickOnSurface(); PlanCost.End("surface",costAt); }
            catch (SupplyShortage shortage)
            {
                long phaseDemand;
                if (Phase!=null && Phase.WaitingFor(shortage.Item))
                {
                    Status=Phase.Blocker;
                    nextTick=GameMain.gameTick+600;
                    if (expansion.Job==null && chain==null && research==null) expansion.NextSupplier(KnownSources());
                    return;
                }
                if (home.factory!=null && history.ItemUnlocked(2104) && PlayerStock.StartOre(home.factory,shortage.Item))
                {
                    // Enough of it stands in the towers as ore or ingots. The
                    // shared hub brings it to the machines, no flight does.
                    Status=LayoutPlanner.ItemName(shortage.Item)+" 재고 있음 · 물류탑으로 연결할 자리 확인 중";
                    nextColonyCheck=0;
                    nextTick=GameMain.gameTick+300;
                    if (expansion.Job==null && chain==null && research==null) expansion.NextSupplier(KnownSources());
                    return;
                }
                if(TripHeld(shortage.Item))
                {
                    nextTick=GameMain.gameTick+300;
                    Status="출장 준비를 잠시 미뤘어";
                    if(expansion.Job==null && chain==null && research==null) expansion.NextSupplier(KnownSources());
                    return;
                }
                if(PlayerQueue && !RemoteProcurement.CanGet(home.factory,shortage.Item))
                { WaitForInput(shortage.Item,KnownSources()); return; }
                foreignOreDemand.TryGetValue(shortage.Item, out phaseDemand);
                // A small delivery to an understocked research line must not take
                // ownership of the worker for an entire two-station build.
                var owner=RemoteIndustry.Current;
                bool courier=(shortage.Item==1004 || shortage.Item==1003) && UnservedYellow() &&
                    owner.Exporter(home,shortage.Item)==null && OreExpedition.CanImport(home.factory,shortage.Item) &&
                    CompanionOre.Supported(shortage.Item) && shortage.Needed<=RemoteProcurement.CargoRoom(player,shortage.Item);
                expedition = courier ? new RemoteProject(shortage.Item,shortage.Needed,Math.Max(shortage.Outstanding,phaseDemand),
                    supplies.ToArray(),shortage.Inlet,shortage.BeltQuantity,true) :
                    RemoteProcurement.Start(shortage.Item, shortage.Needed, supplies.ToArray(), Math.Max(shortage.Outstanding, phaseDemand),
                        shortage.Inlet,shortage.BeltQuantity);
                Status = expedition.Status;
            }
        }

        private BlockRecord pendingReader;
        private void RestoreReader(BlockRecord r)
        {
            var ownership=r.Get("queue");
            if(ownership!=null && automaticStudy==0 && temporaryStudy==0 && ownership.I[0]==r.I[0] &&
                history.currentTech==r.I[0] && history.techQueueLength==1 && history.techQueue[0]==r.I[0] &&
                history.TechState(r.I[0]).curLevel==r.I[1])
            {
                automaticStudy=r.I[0];
                ConstructionRecovery.StudyQueue(game,automaticStudy,0);
            }
            if(history.currentTech!=r.I[0] || history.TechState(r.I[0]).curLevel!=r.I[1] ||
                player.factory!=home.factory || r.I[0]!=automaticStudy || temporaryStudy!=0) return;
            var chosen=LDB.techs.Select(r.I[0]);
            if(chosen==null || !chosen.IsLabTech || ResearchDone(chosen)) return;
            selectedLevel=r.I[1]; active=lastSelected=chosen;
            nextDeliveryCheck=r.T[0]; nextReaderSet=r.T[1]; retryResearchRoute=r.T[2];
            nextTick=r.T[3]; nextBackgroundSurvey=r.T[4]; nextOverlapQuote=r.T[5];
            studyStalled=r.I[3]!=0;
            if(r.Get("progress")!=null)
            {
                studyProgress.LoadWindow(r.Get("progress"));
                lastRunningResearchers=r.I[5]; nextPassingPickup=r.T[6]; deliveryUntil=r.T[7];
                deliveryStarted=r.T[8]; partialDeliveryHashes=r.T[9]; nextStudyStockCheck=r.T[10]; stalledStudyWindow=r.T[11];
            }
            if(r.I[2]>0 && FactoryStock.ValidProof(home.factory,r.Get("lab")))
                lab=ResearchLab.Find(player,r.I[2]);
            if(r.I[4]!=0)
            {
                research=new AutoBuilder(chosen,KnownSources(),productionDemand,lab) { Phase=Phase };
                if(r.Get("courier")!=null) research.LoadReader(r.Get("courier"));
                fetchingResearchStock=r.Get("fetch")!=null;
            }
        }

        internal RemoteProject OreCourier;
        internal void SaveBench(BlockRecord root)
        {
            if(OreCourier!=null) OreCourier.SaveOreTrip(root);
            var returning=expedition as RemoteProject;
            if(returning!=null && (bench==null || returning!=commissioning) && root.Get("carried")==null)
                returning.SavePendingCargo(root);
            if(bench!=null) bench.SaveBench(root.Add("bench"));
            AutoBuilder.SaveCell(home.factory,root);
            BootstrapPolicy.SaveOpening(home.factory,root);
            if (openingPace.Any(p=>p.Attempts!=0 || p.Empty!=0))
                root.Add("openingRows",openingPace.SelectMany(p=>new[]{p.Attempts,p.Empty}).ToArray());
            if(active!=null && active.ID==history.currentTech && active.IsLabTech && player.factory==home.factory)
            {
                int id=lab!=null && lab.Working() ? lab.Entity : 0;
                var reader=root.Add("reader",active.ID,selectedLevel,id,studyStalled ? 1 : 0,research!=null ? 1 : 0,lastRunningResearchers);
                reader.T=new[]{nextDeliveryCheck,nextReaderSet,retryResearchRoute,nextTick,nextBackgroundSurvey,nextOverlapQuote,
                    nextPassingPickup,deliveryUntil,deliveryStarted,partialDeliveryHashes,nextStudyStockCheck,stalledStudyWindow};
                studyProgress.SaveWindow(reader.Add("progress"));
                if(!queueEdited && temporaryStudy==0 && automaticStudy==active.ID && history.techQueueLength==1)
                    reader.Add("queue",automaticStudy);
                if(fetchingResearchStock) reader.Add("fetch");
                if(research!=null) research.SaveReader(reader.Add("courier"));
                if(id>0)
                {
                    var proof=reader.Add("lab",lab.StorageEntity>0 ? new[]{id,lab.StorageEntity} : new[]{id});
                    proof.Bytes=FactoryStock.Proof(home.factory,proof.I);
                }
            }
            if(bench==null) return;
            var trip=commissioning as RemoteProject;
            if(trip!=null && trip==expedition) trip.SaveCommission(root);
            root.Add("study",commissionOre,commissioning!=null ? 1 : 0).T=new[]{blockReaderAt,nextStudyYield};
        }
        internal void LoadBench(BlockRecord root,PlanetaryFreight.BlockWorks blocks)
        {
            OreCourier=RemoteProject.LoadOreTrip(root);
            if(OreCourier!=null) expedition=OreCourier;
            var carried=root.Get("carried");
            if(carried!=null && carried.Get("commission")!=null && OreCourier==null)
                try { expedition=RemoteProject.LoadCommission(carried.Get("commission")); }
                catch(Exception ex) { BlockRecord.Drop("return cargo "+ex.Message); }
            pendingReader=root.Get("reader");
            AutoBuilder.LoadCell(home.factory,root);
            BootstrapPolicy.LoadOpening(home.factory,root);
            var rows=root.Get("openingRows");
            if (rows!=null && rows.I!=null && rows.I.Length>=2*openingPace.Length)
                for (int k=0;k<openingPace.Length;k++)
                {
                    openingPace[k].Attempts=Math.Max(0,Math.Min(2,rows.I[2*k]));
                    openingPace[k].Empty=Math.Max(0,Math.Min(2,rows.I[2*k+1]));
                }
            if(root.Get("bench")==null) return;
            var study=root.Get("study");
            commissionOre=study.I[0]; blockReaderAt=study.T[0];
            if(study.T.Length>1) nextStudyYield=study.T[1];
            bench=new AutoBuilder.LogisticsBench();
            try { bench.RestoreBench(root.Get("bench"),blocks); }
            catch(Exception ex) { bench.Dispose(); bench=null; BlockRecord.Drop("bench "+ex.Message); }
            if(OreCourier==null && study.I[1]!=0 && root.Get("commission")!=null)
                try { expedition=commissioning=RemoteProject.LoadCommission(root.Get("commission")); }
                catch(Exception ex) { BlockRecord.Drop("commission "+ex.Message); }
        }

        private AutoBuilder.LogisticsBench bench;
        internal bool SupportsSpareMines
        {
            get { return bench!=null && bench.KitDelivered || localFreight!=null && localFreight.Blocks!=null; }
        }
        internal bool BenchPending {get {return bench!=null ? bench.Waiting : BenchDue();}}
        // Between T1414 and T1605 there may be no quiet moment to open the bench. Making the first stations
        // by hand takes twice as long and leaves the network without a workshop. The first route waits an hour,
        // unless there is no factory to feed the bench or the worker already carries the kit.
        private bool BenchDue()
        {
            return bench==null && Scaling && physicalLayerOnly && AutomationActor.IsCompanion && history.TechUnlocked(1605) &&
                history.TechUnlocked(1702) && history.TechUnlocked(1414) && home!=null && home.factory!=null &&
                player.factory==home.factory && expedition==null && !StationSupply.HasOwnedHub(home) &&
                home.factory.factorySystem!=null && home.factory.factorySystem.labCursor>1 &&
                (player.package.GetItemCount(StationSupply.StationItem)<2 || player.package.GetItemCount(StationSupply.ShipItem)<1) &&
                GameMain.gameTick<history.TechState(1605).unlockTick+216000;
        }
        internal bool OrderBench(Dictionary<int,int> parts)
        {
            return bench!=null && bench.Finished && StationSupply.HasOwnedHub(home) && bench.Order(parts);
        }
        internal bool BenchDone(out StorageComponent where)
        {
            where=null;
            return bench!=null && bench.Done(out where);
        }
        private bool CanDispatchBench()
        {
            return bench!=null && bench.KitDelivered && history.TechUnlocked(1605) &&
                player.factory==home.factory && AutomationActor.IsCompanion &&
                (!RemoteIndustry.Current.OreDock(home,1004) || !RemoteIndustry.Current.OreDock(home,1003)) &&
                (expansion.CanYieldToStudy || expansion.Chain!=null && expansion.CanPauseForDelivery &&
                    !expansion.Chain.HasCommittedConstruction && !expansion.Chain.IsFundedStudyLot &&
                    !expansion.Chain.SupplyingStudy);
        }

        private IAutomaticConstruction commissioning;
        private int commissionOre;
        // Only the two explicit commissioning jobs can close on a live
        // receiver. Ordinary deliveries still have to collect their cargo.
        internal bool OpeningDock(int item,StationComponent receiver)
        {
            var owner=RemoteIndustry.Current;
            return commissioning!=null && commissioning==expedition && item==commissionOre &&
                !matrixFreight && bench!=null && bench.KitDelivered &&
                player.factory==home.factory && player==AutomationActor.Current && AutomationActor.IsCompanion &&
                owner!=null && owner.Owns(home,receiver) && owner.OreDock(home,item) &&
                owner.Exporter(home,item)!=null;
        }

        internal bool ServeMall(PlanetaryFreight.BlockWorks owner,HashSet<int> feeds,AutoBuilder request,string name)
        {
            if (bench==null && history.TechUnlocked(1605) && StationSupply.HasOwnedHub(home))
            {
                bench=AutoBuilder.LogisticsBench.OpeningBench(home.factory,player);
                if(bench!=null && !bench.Waiting) bench.Skip();
            }
            return bench!=null && bench.Service(owner,feeds,request,name);
        }

        // Blue and the hub kit take the same coils. Once both are dry no study
        // advances, and no background survey would ever add a coil line.
        private long nextCoilLine;
        private bool FeedBench(long tick)
        {
            if (tick<nextCoilLine || !Scaling || !physicalLayerOnly || !AutomationActor.IsCompanion ||
                bench==null || !bench.Waiting || bench.Busy || player.factory!=home.factory || !WorkshopStudy() ||
                expansion.Job!=null || chain!=null || labBuilder!=null || expedition!=null || fetchingResearchStock ||
                currentBatch!=null || Support!=null && !Support.CanPrioritizeDelivery ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                    research.HasCommittedConstruction || research.PreparingResearchFactory) ||
                !AutoBuilder.CanStartSurfaceOrder(player) || player.mecha.forge.tasks.Count!=0) return false;
            nextCoilLine=tick+1200;
            int coils=bench.CoilsMissing();
            if (coils<300 || !expansion.CoilLine(KnownSources(),coils)) return false;
            nextCoilLine=tick+54000;
            Status=expansion.Status;
            return true;
        }

        // T1414 unlocks the alloy smelter. Leave enough ore for the remaining
        // T1605 cubes even if the bench reaches the returning cargo first.
        internal int BenchTitaniumFloor()
        {
            if(history.TechUnlocked(1605)) return 0;
            long cubes=NextYellowDemand()-ResearchStock(6003);
            // Ore in the box of the yellow line already belongs to the study. Beyond that the line keeps
            // the work of a few minutes: the kit takes longer than the study, and it opens the station.
            return (int)Math.Max(0,Math.Min(300,6*cubes)-MatrixBuffers.LineOre(player)-
                MatrixBuffers.ReceiverStock(player.factory,1004));
        }

        // What a common load of titanium holds beyond the need of the studies belongs to the kit.
        private int oreShare;
        internal int BenchOreShare()
        {
            if(bench==null || !bench.Waiting) { oreShare=0; return 0; }
            int due=bench.TitaniumDue();
            if(due<=0) { oreShare=0; return 0; }
            long keep=0;
            if(history.TechUnlocked(1414))
            {
                keep=BenchTitaniumFloor();
                // The last cube can be split over several laboratories. By the count none is missing, yet the study
                // rests, and while it rests the bench has no turn either. The ore must go to the empty line then.
                if(studyStalled && !history.TechUnlocked(1605) && MatrixBuffers.DryTitanium(player))
                    keep=Math.Max(keep,Math.Min(300,Math.Max(120,6*ReceiverBatch())));
            }
            else
            {
                long cubes=MissingItems(LDB.techs.Select(1414),6003)+NextYellowDemand()-ResearchStock(6003);
                keep=Math.Max(0,6*cubes-MatrixBuffers.LineOre(player)-MatrixBuffers.ReceiverStock(player.factory,1004));
            }
            int held=player.package.GetItemCount(1004);
            int share=(int)Math.Min(due,Math.Max(0,held-keep));
            // Ore in the machines of the line and cubes on their way are in none of these counts, so the need
            // of the study looks too large while the line runs. What the kit was given stays with the kit then.
            // An empty line shows the true need.
            if(share<oreShare && !MatrixBuffers.DryTitanium(player)) share=Math.Min(oreShare,Math.Min(due,held));
            oreShare=share;
            return share;
        }

        // The first station outweighs every stock line. From its order until it stands no long job for one of
        // them begins. After three hours without a station the others get their turn again.
        private long stationSince;
        internal bool StationFirst()
        {
            if(bench==null || bench.Mall || !bench.Waiting && !bench.KitDelivered || StationSupply.HasOwnedHub(home))
            { stationSince=0; return false; }
            if(stationSince==0) stationSince=GameMain.gameTick;
            return GameMain.gameTick-stationSince<648000;
        }

        // A silicon flight before the alloy study ends: only while the laboratories are paid for its length,
        // or while they rest anyway, and only when the yellow line has ore for that time.
        internal bool BenchTravelTime()
        {
            if(history.TechUnlocked(1414)) return true;
            if(history.currentTech==0) return MatrixBuffers.LineOre(player)>=240;
            if(active==null || PaidLaunchTicks(active)<36000) return false;
            return !MatrixBuffers.HasMatrixLab(player,6003) || MatrixBuffers.LineOre(player)>=240;
        }

        internal bool BenchLacks(int item)
        {
            return bench!=null && bench.Lacks(item);
        }

        // Nothing can be studied until the first yellow cubes are there. The laboratories rest then, and
        // the order for the first station costs no study time.
        private long studySeen;
        private bool IdleStudy()
        {
            return history.currentTech==0 && studySeen>0 && GameMain.gameTick>=studySeen+1800 &&
                history.TechUnlocked(1703) && !history.TechUnlocked(1605);
        }

        internal bool BenchTripHeld(int item)
        {
            return TripHeld(item);
        }

        private long nextBenchNote;
        private string BenchBlock()
        {
            if(!history.RecipeUnlocked(31) || !history.ItemUnlocked(2012)) return "recipes";
            if(player.factory!=home.factory) return "away";
            if(!WorkshopStudy()) return "study";
            if(studyStalled && !history.TechUnlocked(1605)) return "stalled";
            if(history.currentTech==0) return "no topic";
            var x=expansion.Chain;
            if(expansion.Job!=null && !expansion.CanYieldToStudy && !(x!=null && expansion.CanPauseForDelivery &&
                !x.HasCommittedConstruction && !x.IsFundedStudyLot && !x.SupplyingStudy))
                return "expansion item="+expansion.WorkItem+" chain="+(x!=null)+" pause="+expansion.CanPauseForDelivery+
                    (x==null ? "" : " committed="+x.HasCommittedConstruction+" lot="+x.IsFundedStudyLot+" study="+x.SupplyingStudy);
            if(labBuilder!=null) return "labs";
            if(chain!=null) return "chain item="+lineItem;
            if(fetchingResearchStock) return "fetching";
            if(currentBatch!=null) return "batch";
            if(Support!=null && !Support.CanPrioritizeDelivery) return "support";
            if(research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo || research.HasCommittedConstruction))
                return "research pause="+research.CanPauseForDelivery+" cargo="+research.CarryingLabCargo+" committed="+research.HasCommittedConstruction;
            if(!AutoBuilder.CanStartSurfaceOrder(player)) return "surface";
            if(player.mecha.forge.tasks.Count!=0) return "forge";
            if(active==null) return "no active study";
            var s=history.TechState(active.ID);
            if(s.hashUploaded<Math.Min(36000L,Math.Max(1L,s.hashNeeded/4))) return "hash "+s.hashUploaded+"/"+s.hashNeeded;
            if(PaidLaunchTicks(active)<1800) return "cubes "+PaidLaunchTicks(active);
            return "none";
        }

        private bool WorkBench()
        {
            if(bench==null && GameMain.gameTick>=nextBenchNote && Scaling && physicalLayerOnly && AutomationActor.IsCompanion &&
                history.TechUnlocked(1604) && !StationSupply.HasOwnedHub(home))
            {
                nextBenchNote=GameMain.gameTick+1800;
                UnityEngine.Debug.Log("DSP Layout Planner site search: bench order waits tick="+GameMain.gameTick+
                    " topic="+history.currentTech+" t1703="+history.TechUnlocked(1703)+" t1414="+history.TechUnlocked(1414)+
                    " yellow="+ResearchStock(6003)+" for="+BenchBlock());
            }
            if (!Scaling || !physicalLayerOnly || !AutomationActor.IsCompanion || player.factory!=home.factory ||
                !history.TechUnlocked(1702) || !history.TechUnlocked(1414) &&
                    (!history.TechUnlocked(1703) || !history.RecipeUnlocked(31) || !history.ItemUnlocked(2012)) ||
                bench==null && history.TechUnlocked(1605) && !BenchDue() || !WorkshopStudy() ||
                studyStalled && !history.TechUnlocked(1605) ||
                history.currentTech==0 && !IdleStudy() || expansion.Job!=null && !expansion.CanYieldToStudy && !(expansion.Chain!=null && expansion.CanPauseForDelivery &&
                    !expansion.Chain.HasCommittedConstruction && !expansion.Chain.IsFundedStudyLot && !expansion.Chain.SupplyingStudy) &&
                    !(bench!=null && expansion.CanPauseForDelivery && bench.ReadyToCollect) || labBuilder!=null || chain!=null || fetchingResearchStock ||
                currentBatch!=null || (Support!=null && !Support.CanPrioritizeDelivery) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo || research.HasCommittedConstruction) ||
                !AutoBuilder.CanStartSurfaceOrder(player) || player.mecha.forge.tasks.Count!=0) return false;
            if(bench==null)
            {
                // Require a running, funded reader before the first build. Once
                // stations are possible nothing is worth more than this kit.
                if(!history.TechUnlocked(1605) && !IdleStudy() && (active==null || history.TechState(active.ID).hashUploaded<
                    Math.Min(36000L,Math.Max(1L,history.TechState(active.ID).hashNeeded/4)) ||
                    PaidLaunchTicks(active)<1800)) return false;
                // Let the Yellow depot gain a working reserve before we
                // occupy the worker during the first long Blue/Red row.
                if(!history.TechUnlocked(1605) && !history.TechUnlocked(1703) && ResearchStock(6003)<20) return false;
                bench=AutoBuilder.LogisticsBench.OpeningBench(home.factory,player);
                if(bench==null) return false;
                if(bench.Waiting) AutoBuilder.LogisticsBench.Note("resume opening order");
            }
            if(bench.Finished || bench.Mall || !bench.Step()) return false;
            var trip=bench.Trip();
            if(trip!=null) expedition=trip;
            Status=bench.Status;
            return true;
        }

        private void TickOnSurface()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (GameMain.data != game || AutomationActor.Current != player)
                throw new InvalidOperationException("다이슨 스피어 연구를 시작한 항성이나 세이브가 바뀌었습니다.");
            if (phaseA != null && !phaseA.Local(player.factory)) return;
            if (Scaling && GameMain.gameTick>=nextOverlapQuote && history.TechUnlocked(1605) &&
                player.factory==home.factory && expansion.Freight==null && launch==null &&
                !RemoteIndustry.Current.PendingRemote)
            {
                nextOverlapQuote=GameMain.gameTick+600;
                if (StationSupply.HasOwnedHub(home)) RefreshFreightPrices();
            }
            if (Phase != null)
            {
                if (Phase.OreChanged() || Phase.Early.Count==0 && Phase.Blocker==null && !history.TechUnlocked(1605))
                    RefreshForecast();
                if (Phase.Repaired>0 && expansion.Job==null && chain==null && labBuilder==null)
                {
                    if (Reopen(Phase.Repaired) && Reopen(Phase.RepairedColor))
                        Phase.Repaired=Phase.RepairedColor=0;
                }
                if (Support != null) Support.Phase = Phase;
                if (research != null) research.Phase = Phase;
                if (chain != null) chain.Phase = Phase;
                if (labBuilder != null) labBuilder.Phase = Phase;
                if (receiverBuilder != null) receiverBuilder.Phase = Phase;
                expansion.BindJobs();
                ObserveUnpaid(GameMain.gameTick);
            }
            SurfacePower.ObserveStudyPower(player.factory, GameMain.gameTick);
            if(Support!=null && Phase!=null && home==AutomationActor.Planet)
            {
                Support.CheckVisits(player.factory,GameMain.gameTick);
                if(Support.Visiting)
                {
                    Support.Advance(player,GameMain.gameTick,false);
                    Status=Support.Status;
                    return;
                }
            }
            if(localFreight!=null && localFreight.Blocks!=null) SampleYellow(localFreight.Blocks,GameMain.gameTick);
            if(localFreight!=null && localFreight.Blocks!=null && (localFreight.Blocks.Running || localFreight.Blocks.Walking))
            {
                if(localFreight.Blocks.Safe()) QueueBlockStudy(localFreight.Blocks);
                localFreight.Blocks.Turn(); Status=localFreight.Blocks.Status; return;
            }
            if (localFreight!=null && localFreight.Busy)
            {
                { long costAt=PlanCost.Start(); localFreight.Tick(); PlanCost.End("freight",costAt); }
                if (localFreight.Busy) Status=localFreight.Status;
                return;
            }
            if(AutomationActor.IsCompanion) MachineStock.Observe(player.factory,GameMain.gameTick);
            if (AutomationActor.IsCompanion && research!=null && research.StudyFinished)
            {
                // A completed shared technology invalidates its courier and
                // route cooldown immediately, including a stuck ore-box walk.
                retryResearchRoute=nextTick=0;
                siteReview.Clear();
                if (!research.HasCommittedConstruction)
                {
                    research.Dispose();
                    research=null;
                    fetchingResearchStock=false;
                    currentBatch=null;
                    backgroundNote=null;
                    MatrixStatus=null;
                    if (active!=null && chain==null && expansion.Job==null && labBuilder==null &&
                        temporaryStudy==0 && expansion.Freight==null)
                    {
                        Status=active.name+" 연구 완료 · 다음 연구 확인 중";
                        active=null;
                        if(exitWalk!=null) { exitWalk.Dispose(); exitWalk=null; }
                        return;
                    }
                }
            }
            if (exitWalk != null)
            {
                try
                {
                    if (SurfaceWalk.Pending(ref exitWalk, GameMain.gameTick))
                    {
                        Status = exitWalk.RecoveryStatus ?? "연구 자재 확보 · 좁은 통로에서 벗어나는 중";
                        return;
                    }
                }
                catch (SurfaceRouteUnavailable)
                {
                    exitWalk.Dispose();
                    exitWalk = null;
                }
                nextTick = retryResearchRoute = 0;
                siteReview.Clear();
                nextBackgroundSurvey = GameMain.gameTick + 120;
            }
            if (receiverBuilder != null)
            {
                AdvanceReceiver();
                return;
            }
            if (currentBatch != null)
            {
                long now = GameMain.gameTick;
                if (currentBatch.Item == PhotonSupply.White && currentBatch.Topic == history.currentTech &&
                    currentBatch.CheckDaylight(now) && player.factory != null)
                    currentBatch.AllowDawn(now, PhotonSupply.NextPhotonWindow(player.factory,now));
                if (!currentBatch.Delivering(history.currentTech,history.TechState(currentBatch.Topic).hashUploaded,now))
                    currentBatch = null;
            }
            // Support work and delivery routes can run for more than a full
            // research cycle. Observe actual hash movement before either yields.
            if (AutomationActor.IsCompanion)
            {
                int current = active != null && active.IsLabTech && history.currentTech == active.ID ? active.ID : 0;
                studyStalled = studyProgress.Stalled(current, current == 0 ? 0 : history.TechState(current).hashUploaded, GameMain.gameTick);
            }
            // Claim the tick before any support or reader can issue a walk,
            // including intervening ticks when the pad builder is polling.
            // Native research and layer updates continue independently.
            if (AdvancePadWorker()) return;
            if (research!=null && fetchingResearchStock && research.CarryingLabCargo && ServiceResearchStock()) return;
            if (bufferTrip!=null && AdvanceBufferTrip()) return;
            if (matrixRun!=null && AdvanceMatrixRun(GameMain.gameTick)) return;
            if (feedRun != null && AdvanceFeedRun(GameMain.gameTick)) return;
            if(Scaling && expansion.Job==null && chain==null && labBuilder==null &&
                labRecovery==null && launch==null && currentBatch==null && (Support==null || Support.CanPrioritizeDelivery) &&
                (research==null || research.CanPauseForDelivery && !research.HasCommittedConstruction &&
                    !research.CarryingLabCargo && !research.PreparingResearchFactory))
            {
                int alert=SurfacePower.LoadAlert(player.factory);
                if(alert>0 && expansion.TryLoadRecovery(player,KnownSources(),alert,FitsFeedRepair))
                { Status=expansion.Status; return; }
            }
            // First settle a dry bill at a safe pause. Otherwise a reserve
            // relay may immediately claim every gap between two walks.
            if (studyStalled && MixedCampaignStudy() && (chain!=null || expansion.Job!=null) &&
                (Support==null || Support.CanPrioritizeDelivery) && ServiceResearchStock()) return;
            if(BlockTurn()) return;
            if (Scaling && physicalLayerOnly && active!=null && active.ID==1606 &&
                WorkingStudy(active.ID) &&
                chain==null && expansion.Job==null && currentBatch==null &&
                !fetchingResearchStock && labBuilder==null && labRecovery==null && launch==null &&
                (preparation==null || !preparation.Preparing) && (Support==null || Support.CanPrioritizeDelivery) &&
                (research==null || research.CanPauseForDelivery && !research.CarryingLabCargo &&
                    !research.HasCommittedConstruction && !research.PreparingResearchFactory) &&
                player.factory==home.factory && AutoBuilder.CanStartSurfaceOrder(player) &&
                MatrixBuffers.HasMatrixLab(player,6003) &&
                history.TechUnlocked(1126) && RemoteIndustry.Current.OreDock(home,1004) &&
                FactoryStock.Freight(home.factory).Supplier(1120)==null &&
                expansion.Prefeed(active.ID,player,KnownSources())) { Status=expansion.Status; return; }
            if (active!=null && ProtectCrystalLine(active.ID) && history.TechUnlocked(1606) &&
                FactoryStock.Freight(home.factory).Supplier(1120)==null && TryCampaignGas(GameMain.gameTick)) return;
            if (TryMicroCopper(GameMain.gameTick)) return;
            if (RelieveOil(GameMain.gameTick)) return;
            if (DispatchRed(GameMain.gameTick)) return;
            // There may be no independent study task left once the last
            // reader has run dry. Refill its paid ore inlet at a free boundary.
            if (studyStalled && Scaling && active!=null && GameMain.gameTick>=nextTitaniumReview &&
                (history.TechUnlocked(1605) || active.ID==1605) && expansion.Job==null && labBuilder==null && currentBatch==null &&
                chain==null && !fetchingResearchStock && launch==null && (Support==null || Support.CanPrioritizeDelivery) &&
                PrepareYellowFreight(null)) return;
            if (Scaling && physicalLayerOnly && active!=null &&
                WorkingStudy(active.ID) && active.Items!=null &&
                (expansion.YieldPackaging(1605) && !RemoteIndustry.Current.OreDock(home,1004) ||
                 expansion.YieldPackaging(1606) && FactoryStock.Freight(home.factory).Supplier(1120)==null) &&
                (Support==null || Support.CanPrioritizeDelivery) && AutoBuilder.CanStartSurfaceOrder(player) &&
                (!active.Items.Contains(6003) || MissingItems(active,6003)<=ResearchStock(6003) ||
                 MatrixBuffers.Supplying(player,active.ID,6003,GameMain.gameTick)))
                expansion.Failed(new ProductionSiteUnavailable("물류 설비 해금 · 미착공 증설 재산정"));
            // The first two exporters must not depend on a whole paid study
            // or a call from a consumer of a color that does not yet exist.
            if (Scaling && history.TechUnlocked(1605) && GameMain.gameTick>=nextColonyCheck &&
                physicalLayerOnly && active!=null && WorkingStudy(active.ID) &&
                (expansion.Job==null || CanDispatchBench()) && labRecovery==null &&
                launch==null && (preparation==null || !preparation.Preparing) &&
                (Support==null || Support.CanPrioritizeDelivery) && AutoBuilder.CanStartSurfaceOrder(player) &&
                (!RemoteIndustry.Current.OreDock(home,1004) || !RemoteIndustry.Current.OreDock(home,1003)) &&
                AssignColonyMill(KnownSources())) return;
            // Retire an uncommitted forecast for a previous Yellow study
            // once both imports are standing. Built stages remain installed.
            if (Scaling && history.TechUnlocked(1312) && active!=null &&
                WorkingStudy(active.ID) && active.Items!=null &&
                expansion.Chain!=null && expansion.Chain.TargetRecipe.Results.Contains(1118) &&
                RemoteIndustry.Current.OreDock(home,1004) && RemoteIndustry.Current.OreDock(home,1003) &&
                (expansion.StaleCrystalForecast && (history.TechUnlocked(1126) ||
                    OpeningYellowTurn(active.ID,PaidTier(6003)) && !expansion.Chain.WaitingForStudyReceipt &&
                    !expansion.Chain.IsFundedStudyLot && expansion.Chain.StudyTech==0) || expansion.YieldCrystal(
                    active.Items.Contains(6003) && MissingItems(active,6003)<=ResearchStock(6003),
                    history.TechUnlocked(1126) && MatrixBuffers.Supplying(player,active.ID,6003,GameMain.gameTick))) &&
                AutoBuilder.CanStartSurfaceOrder(player))
                expansion.Failed(new ProductionSiteUnavailable("수입 기지 가동 후 연구 생산망 재산정"));
            if (SharedShift)
            {
                if (TakeScaleTurn(GameMain.gameTick)) return;
                // A surface delivery can also fit between two paid construction stages.
                if (!ProtectBatch && chain!=null && expansion.Job==null && GameMain.gameTick>=nextScaleRelay &&
                    TryGreenProcessors(GameMain.gameTick))
                {
                    nextScaleRelay=GameMain.gameTick+18000;
                    return;
                }
            }
            else
            {
                if (TryBandProject(GameMain.gameTick)) return;
                // A new automatic latitude band gets a paid launcher turn before
                // another remote expedition. The ordinary stock, setup, ownership
                // and powered-reader guards still price both alternatives.
                if (Scaling && physicalLayerOnly &&
                    active!=null && active.ID==DysonForecast.StressTech &&
                    OverlapStudy(history.currentTech,automaticStudy,history.techQueueLength,queueEdited,temporaryStudy,
                        history.dysonNodeLatitude,studyStalled) && !launchUrgent &&
                    (Support==null || Support.CanPrioritizeDelivery) &&
                    launchOrder!=null && launchOrder.Overlap && chain==null && expedition==null &&
                    (GameMain.gameTick>=nextLaunchReview || GameMain.gameTick>=nextLaunchLine))
                {
                    var stock=KnownSources();
                    if (TryLaunchTurn(stock,GameMain.gameTick,false) || OfferLaunchProduction(stock)) return;
                }
                if (TryGreenProcessors(GameMain.gameTick)) return;
                if (ServiceFirstBand(GameMain.gameTick)) return;
                if (!FirstPadsDue(GameMain.gameTick) && TryCampaignGas(GameMain.gameTick)) return;
                if ((Support==null || Support.CanPrioritizeDelivery) && CommissionTier(GameMain.gameTick)) return;
            }
            // Red stops as soon as the refined oil beside it has nowhere to
            // go. The first bank is full after seven hours, long before the
            // hub, and the hub kit then takes hours more.
            if (Scaling && !ProtectBatch && !history.TechUnlocked(1312) && player.factory==home.factory &&
                active!=null && expansion.Job==null && labBuilder==null && !fetchingResearchStock && labRecovery==null &&
                launch==null && (chain==null || chain.CanPauseForDelivery && !chain.HasCommittedConstruction) &&
                (research==null || research.CanPauseForDelivery && !research.HasCommittedConstruction && !research.CarryingLabCargo) &&
                AutoBuilder.CanStartSurfaceOrder(player) && expansion.RefineryDue && expansion.ReviewRefinery(player,KnownSources(),chain))
            {
                if (expansion.Box==null || chain==null || chain.LeavesRoomFor(expansion.Box)) { Status=expansion.Status; return; }
                expansion.Box.Dispose();
                expansion.Box=null;
            }
            // A dry Red line cannot wait for an independent research
            // window. Retain the opening Yellow check and service later
            // studies at the first safe pause in a construction job.
            if (Scaling && !ProtectBatch && GameMain.gameTick>=nextCoproductReview &&
                active!=null && active.ID==history.currentTech && active.Items!=null &&
                (history.TechUnlocked(1605) ? active.Items.Contains(6002) && history.TechUnlocked(1312) :
                    chain!=null && lineItem==6003) &&
                expansion.Job==null && labBuilder==null && !fetchingResearchStock && labRecovery==null &&
                launch==null && (preparation==null || !preparation.Preparing) &&
                (chain==null || chain.CanPauseForDelivery && !chain.HasCommittedConstruction) &&
                (research==null || research.CanPauseForDelivery && !research.HasCommittedConstruction && !research.CarryingLabCargo) &&
                (Support==null || Support.CanPrioritizeDelivery) && AutoBuilder.CanStartSurfaceOrder(player))
            {
                nextCoproductReview=GameMain.gameTick+1800;
                if (history.TechUnlocked(1605))
                {
                    // A later study may need the same Red while the current one
                    // can still run from its stored cubes. Preserve an inlet lot
                    // against the actual outstanding campaign bill.
                    long forecast;
                    productionDemand.TryGetValue(6002,out forecast);
                    long currentRed=MissingItems(active,6002);
                    long debt=MatrixBuffers.RedBufferDebt(currentRed,forecast,ResearchStock(6002));
                    if (active.Items.Contains(6004))
                        debt=MatrixBuffers.RedRunway(debt,forecast,ResearchStock(6002));
                    bufferTrip=MatrixBuffers.RefillRedHydrogen(player,debt,GameMain.gameTick);
                    if (bufferTrip!=null) { bufferProduct=6002; AdvanceBufferTrip(); return; }
                }
                if (expansion.RefineryDue && expansion.ReviewRefinery(player,KnownSources(),chain))
                {
                    if (expansion.Box==null || chain==null || chain.LeavesRoomFor(expansion.Box)) { Status=expansion.Status; return; }
                    expansion.Box.Dispose();
                    expansion.Box=null;
                }
            }
            // Survey the first paid box before starting another delivery.
            if (Scaling && !history.TechUnlocked(1605) && history.TechUnlocked(1111) && studyRoutes==null &&
                GameMain.gameTick>=nextStudyRow && active!=null && active.IsLabTech && history.currentTech==active.ID &&
                labBuilder==null && labRecovery==null && chain==null && expansion.Job==null && !fetchingResearchStock &&
                launch==null && player.factory==home.factory && (Support==null || Support.CanPrioritizeDelivery) &&
                (research==null || research.CanPauseForDelivery && !research.CarryingLabCargo &&
                    !research.HasCommittedConstruction && !research.PreparingResearchFactory) &&
                AutoBuilder.CanStartSurfaceOrder(player))
            {
                plannedLab=null;
                labBuilder=StudyRow(KnownSources());
                if (labBuilder!=null) return;
            }
            if(Support!=null && (Phase == null || Support.Enabled) && AutomationActor.IsCompanion && home==AutomationActor.Planet &&
                    (Support.CanSupplyStudy || studyStalled && Support.CanPrioritizeDelivery) &&
                (ServiceResearchStock() || TryRefillMatrixBuffers(GameMain.gameTick) || TryFeedMatrixLine(GameMain.gameTick)))
                return;
            if(Support!=null && AutomationActor.IsCompanion && home==AutomationActor.Planet)
            {
                if(Support.InterruptForFeed==null) Support.InterruptForFeed=FitsFeedRepair;
                    if(Support.FinishingStudy==null) Support.FinishingStudy=FinishingStudy;
                Support.CanInterrupt=!ProtectBatch && labRecovery==null && launch==null && (preparation==null || !preparation.Preparing) &&
                    expansion.CanPauseForDelivery && (expansion.Job==null || expansion.Chain!=null || expansion.Box!=null) &&
                    (labBuilder==null || labBuilder.CanPauseForDelivery) && (research==null || research.CanPauseForDelivery) &&
                    (chain==null || chain.CanPauseForDelivery) && AutoBuilder.CanStartSurfaceOrder(player);
            }
            if (Phase != null && Support != null && Support.Enabled && Support.CanInterrupt && Support.CanPrioritizeDelivery)
            {
                if (expansion.Job == null && chain == null && labBuilder == null && currentBatch == null &&
                    (research==null || research.CanPauseForDelivery && !research.HasCommittedConstruction &&
                    !research.CarryingLabCargo && !research.PreparingResearchFactory) &&
                    expansion.PowerRecoveryDue && expansion.TryPowerRecovery(player, KnownSources(), FitsFeedRepair)) { Status=expansion.Status; return; }
                if (TryScaleInlet(GameMain.gameTick) || TryTargetedFeed(GameMain.gameTick)) return;
            }
            if (Support != null && AutomationActor.IsCompanion && home == AutomationActor.Planet &&
                (!Scaling || !history.TechUnlocked(1312) || history.currentTech!=0 ||
                    !Support.CanPrioritizeDelivery || queueEdited) &&
                Support.Advance(player, GameMain.gameTick, labRecovery == null && launch == null && (preparation == null || !preparation.Preparing) &&
                    labBuilder == null && expansion.Job == null && chain == null &&
                    (research == null || research.CanPauseForDelivery) && AutoBuilder.CanStartSurfaceOrder(player),
                    currentBatch == null ? 0 : currentBatch.Item))
            {
                if (active==null && Support.Expanding) ContinueFundedResearch();
                Status = Support.Status;
                return;
            }
            if (active != null && active.IsLabTech && history.currentTech == active.ID)
            {
                ResearchLab.ObserveResearch(player.factory,active);
                if (lab != null && lab.Working() && lab.Researching(active.ID))
                {
                    // One new commissioned lab can begin hashing between two general
                    // factory surveys. Price the next increment on that actual event.
                    int running = lab.SharedWorkers();
                    if (lab.StorageEntity == 0) running = 1;
                    if (lastRunningResearchers != running)
                    {
                        lastRunningResearchers = running;
                        nextParallelLabSurvey = nextBackgroundSurvey = GameMain.gameTick;
                    }
                }
            }
            if (labRecovery != null)
            {
                labRecovery.Tick();
                Status = labRecovery.Status;
                if (labRecovery.Complete) { labRecovery.Dispose(); labRecovery = null; }
                return;
            }
            if (launch != null)
            {
                if (launchForScience && (launch.Complete || launch.CanYieldForScience && SciencePowerReady()))
                {
                    launch.Dispose();
                    launch = null;
                    launchForScience = false;
                    RefreshForecast();
                    return;
                }
                OfferAbsorption(GameMain.gameTick);
                launch.Tick();
                Status = launch.Status;
                Complete = launch.Complete && !launchForScience;
                return;
            }
            if (expansion.Freight == null && AutomationActor.Star != star)
                throw new InvalidOperationException("다이슨 스피어 연구를 시작한 항성이 바뀌었습니다.");
            if (launchOrder==null && home != null && AutomationActor.Planet == home && AutomationActor.Star == star && player.factory == home.factory &&
                (!missionFirst || !HasDysonPower() || growingLayer != null) &&
                history.dysonSphereSystemUnlocked && history.dysonSphereLayerPanelUnlocked)
            {
                int latitude = UnityEngine.Mathf.RoundToInt(history.dysonNodeLatitude);
                if (latitude != plannedLatitude || growingLayer != null && growingLayer.dysonSphere.GetLayer(growingLayer.id) != growingLayer)
                {
                    var layer = DysonForecast.PlaceUnlockedLayer();
                    if (layer != growingLayer)
                    {
                        if (preparation != null) preparation.Dispose();
                        growingLayer = layer;
                        preparation = layer == null ? null : DysonLaunch.ForPartialLayer(layer);
                    }
                    plannedLatitude = latitude;
                }
                if (preparation != null)
                {
                    preparation.MaintainPreparation();
                    if (preparation.Preparing)
                    {
                        ContinueFundedResearch();
                        preparation.AdvancePreparation();
                        Status = preparation.Status;
                        return;
                    }
                }
            }
            if (launchOrder!=null && preparation!=null && preparation.Preparing)
            {
                if (!launchOrder.AtHome(player)) return;
                ContinueFundedResearch();
                preparation.AdvancePreparation();
                Status=preparation.Status;
                return;
            }
            if (!queueEdited && (temporaryStudy!=0 || !Scaling || history.TechUnlocked(1605)) && AdvanceTemporaryStudy()) return;
            if (suspendedForStudy!=0 && AdvanceUrgentStudy()) return;
            if ((chain!=null && chain.Parked || expansion.Chain!=null && expansion.Chain.Parked ||
                 expansion.Box!=null && expansion.Box.StockParked || labBuilder!=null && labBuilder.StockParked) &&
                history.TechUnlocked(1522) && PaidTier(6005)>0 && CampaignStudy(history.currentTech) &&
                studyStalled && GameMain.gameTick>=nextParkService)
            {
                nextParkService=GameMain.gameTick+300;
                nextDeliveryCheck=nextTierDelivery=0;
            }
            if ((expansion.Job != null || labBuilder != null || chain != null) && ServiceResearchStock()) return;
            if (TryRefillMatrixBuffers(GameMain.gameTick)) return;
            if (TryFeedMatrixLine(GameMain.gameTick)) return;
            if (ReviewStudyShipment(GameMain.gameTick)) return;
            if (WorkBench()) return;
            if (FeedBench(GameMain.gameTick)) return;
            if (studyRoutes!=null && labBuilder==null && player.factory==home.factory &&
                AutoBuilder.CanStartSurfaceOrder(player))
            {
                // One step takes some twenty microseconds. The search holds up all other work, so it
                // gets half a millisecond of every tick.
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                bool more;
                do more=studyRoutes.MoveNext();
                while (more && studyRoutes.Current==null &&
                    System.Diagnostics.Stopwatch.GetTimestamp()-began<System.Diagnostics.Stopwatch.Frequency/2000);
                if (more)
                {
                    var link=studyRoutes.Current;
                    if (link==null) return;
                    plannedLab=null;
                    labBuilder=link;
                }
                studyRoutes.Dispose();
                studyRoutes=null;
                studySweep=false;
                nextStudyRow=GameMain.gameTick+60;
                return;
            }
            if (HoldForSweep()) return;
            if ((expansion.Job!=null || chain!=null && optionalMatrix>0) && AdvanceUrgentStudy()) return;
            // A matrix or workshop chain can span multiple technologies. Keep paid jobs
            // intact, and check their outstanding footprints before another builder takes over.
            var pendingChain = expansion.Chain ?? chain;
            if (pendingChain!=null && pendingChain.SupplyingStudy && pendingChain.CanPauseForDelivery &&
                expansion.CanPauseForDelivery && pendingChain.StudyTech==history.currentTech)
                PlanFirstBatchLab();
            if (Scaling && physicalLayerOnly && AutomationActor.IsCompanion && labBuilder==null && pendingChain!=null &&
                !history.TechUnlocked(1605) && history.TechUnlocked(1111) &&
                GameMain.gameTick>=nextStudyRow && (expansion.Job==null || expansion.Chain!=null) && !fetchingResearchStock &&
                expansion.CanPauseForDelivery && pendingChain.CanPauseForDelivery && (chain==null || chain.CanPauseForDelivery) &&
                (research==null || research.CanPauseForDelivery && !research.CarryingLabCargo) &&
                player.factory==home.factory && AutoBuilder.CanStartSurfaceOrder(player))
            {
                plannedLab=null;
                labBuilder=StudyRow(KnownSources());
                if (studySweep) return;
                if (labBuilder!=null && (!pendingChain.LeavesRoomFor(labBuilder) || chain!=null && chain!=pendingChain && !chain.LeavesRoomFor(labBuilder)))
                { labBuilder.Dispose(); labBuilder=null; }
            }
            if (labBuilder == null && pendingChain != null && (expansion.Job == null || expansion.Chain != null) &&
                expansion.CanPauseForDelivery && pendingChain.CanPauseForDelivery &&
                GameMain.gameTick >= nextParallelLabSurvey && active != null && active.IsLabTech && history.currentTech == active.ID &&
                (research == null || research.CanPauseForDelivery) && lab != null && lab.Working() && AutoBuilder.CanStartSurfaceOrder(player))
            {
                nextParallelLabSurvey = GameMain.gameTick + 600;
                long left = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                var sources = KnownSources();
                labBuilder = PlanExistingLab(sources);
                if (studySweep) { nextParallelLabSurvey = GameMain.gameTick; return; }
                if (labBuilder==null && !(Scaling && chain!=null && lineItem==6003 && !history.TechUnlocked(1605)))
                    labBuilder=PlanFundedLab(sources,left);
                if (labBuilder != null && (!pendingChain.LeavesRoomFor(labBuilder) || chain != null && chain != pendingChain && !chain.LeavesRoomFor(labBuilder)))
                { labBuilder.Dispose(); labBuilder = null; plannedLab = null; }
            }
            if (expansion.Job != null && labBuilder == null)
            {
                try
                {
                    var trip=expansion.Freight;
                    if(trip!=null && StalledTrip(trip,expansion.WorkItem))
                        throw new ProductionSiteUnavailable("물류 기지 작업을 잠시 미뤘어");
                    if (Scaling && trip!=null) ReviewAway(trip,null);
                    else ContinueFundedResearch();
                    try { long costAt=PlanCost.Start(); TickExpansionJob(); PlanCost.End("expansion",costAt); }
                    catch(ForeignOrder) { throw; }
                    catch(ProductionSiteUnavailable) { throw; }
                    catch(SupplyShortage) { throw; }
                    catch(InvalidOperationException error)
                    {
                        if(trip==null || player.sailing || player.factory!=home.factory || !AutomationActor.IsCompanion) throw;
                        throw new ProductionSiteUnavailable(error.Message);
                    }
                    Status = expansion.Status;
                    if(JobWatch.Sample!=null && JobWatch.Sample.Untracked && !expansion.Job.Complete)
                        JobWatch.Sample.Note(expansion.Job,expansion.Job.GetType().Name,expansion.Job.Status ?? "factory",
                            expansion.WorkItem,0,RecheckWork);
                    if (research != null && history.currentTech > 0)
                        Status = workCaption.Join(LDB.techs.Select(history.currentTech).name," 연구 병행\n",Status);
                    if (expansion.Job.Complete)
                    {
                        if(trip!=null && watchedTrip==trip) { tripRetry.Remove(watchedItem); watchedTrip=null; }
                        var outlet=trip==null ? null : trip.DirectOutlet;
                        // An expansion can own the same recurring Green
                        // construction as CommissionTier. Count it only after
                        // the terminal builder has confirmed a real receipt.
                        bool green=expansion.Chain!=null && expansion.Chain.GreenTerminal;
                        double delivered=green ? expansion.Chain.PlannedRate : 0;
                        if (expansion.BandOrder) nextBandProject=GameMain.gameTick;
                        int completedItem=expansion.WorkItem;
                    expansion.Finish(supplies);
                        if (trip==null && completedItem>0) WakeStudyInlets(completedItem);
                        if (green && Scaling && WorkingStudy(history.currentTech) &&
                            history.TechUnlocked(1705))
                            RecordMatrixReceipt(6005,delivered);
                        if (Scaling && trip!=null) ResumeHome(outlet);
                    }
                }
                catch (ProductionSiteUnavailable cause)
                {
                    if (Phase != null) Phase.Capture(cause, expansion.StudyComponent);
                    int part = expansion.StudyComponent;
                    double rate = part > 0 ? expansion.Chain.PlannedRate : 0;
                    bool wasFreight=expansion.Freight!=null;
                    if(wasFreight && watchedTrip==expansion.Freight) { watchedTrip=null; checkLandings=true; }
                    bool process=SharedShift && expansion.Chain!=null &&
                        (expansion.Chain.RecurringFuel || expansion.BandOrder);
                    expansion.Failed(cause);
                    if (Scaling && wasFreight && expansion.Freight==null) ResumeHome(null);
                    if (Scaling && history.TechUnlocked(1605) && expansion.Job==null &&
                        (cause.PowerShortage || cause.Diagnostic!=null && cause.Diagnostic.Connected>0 &&
                         cause.Diagnostic.Reason==PhaseADecisions.Failure.NoPower) &&
                        (process && cause.Diagnostic!=null && cause.Diagnostic.Grid>0 && cause.GridDraw>0 &&
                            expansion.FundDenseGrid(player,KnownSources(),cause.GridDraw,cause.Diagnostic.Grid) ||
                            expansion.FundConnectedSite(player,KnownSources())))
                    {
                        Status=expansion.Status;
                        return;
                    }
                    if (part > 0 && (cause is BoxRouteUnavailable || cause is OutletRouteUnavailable) &&
                        TryCarryStudyInputs(part, rate)) return;
                    Status = expansion.Status;
                    TryLeaveStudyPocket(cause);
                }
                return;
            }
            if (labBuilder != null)
            {
                ContinueFundedResearch();
                try { long costAt=PlanCost.Start(); labBuilder.Tick(); PlanCost.End("lab",costAt); }
                catch (ProductionSiteUnavailable error)
                {
                    YellowResult("rejected "+error.Message);
                    UnityEngine.Debug.Log("DSP Layout Planner site search: study "+(labBuilder.CheckDedicatedExport!=null ? "" : "tower ")+
                        "rejected tick="+GameMain.gameTick+" reason="+error.Message);
                    // A paid lab whose sorter was rejected still owns a physical footprint.
                    // Resolve that receipt before another project can order the same site.
                    labRecovery = ConstructionRecovery.RetireProject(game, labBuilder.ConstructionWork);
                    ResearchLab.RejectSite(player.factory,plannedLab);
                    plannedLab = null;
                    labBuilder.Dispose();
                    labBuilder = null;
                    nextParallelLabSurvey = GameMain.gameTick + 3600;
                    Status = "연구소 공급 경로 재계산 · " + error.Message;
                    return;
                }
                Status = labBuilder.Status;
                if (labBuilder.Complete)
                {
                    YellowResult("connected");
                    if(labBuilder.BuildingStudyBelt && CompanionNews.Listening)
                        studyReceipt=labBuilder.CompletedInlet();
                    if (labBuilder.CheckDedicatedExport!=null)
                        UnityEngine.Debug.Log("DSP Layout Planner site search: study connected tick="+GameMain.gameTick);
                    if(plannedLab!=null) FinalStudyDelivery.Record(player.factory,labBuilder.GetBuiltEntity(plannedLab));
                    if (lab == null && plannedLab == null && active != null && active.IsLabTech)
                    {
                        lab = ResearchLab.Find(player);
                        if (research != null && lab != null) research.UseResearchLab(lab);
                    }
                    if (plannedLab != null && (lab == null || !lab.Working() || lab.StorageEntity == 0))
                    {
                        lab = ResearchLab.Find(player, labBuilder.GetBuiltEntity(plannedLab));
                        if (research != null && active != null && active.IsLabTech && lab != null) research.UseResearchLab(lab);
                    }
                    if (plannedLab != null && lab != null)
                    {
                        // Price the next increment after the paid row exists. A factory
                        // project may otherwise claim the following minute of construction.
                        lab.RefreshSharedWorkers();
                        lastRunningResearchers = 0;
                        nextBackgroundSurvey = GameMain.gameTick;
                        nextParallelLabSurvey = GameMain.gameTick + 300;
                    }
                    plannedLab = null;
                    FactoryStock.Changed(player.factory);
                    labBuilder.Dispose();
                    labBuilder = null;
                }
                return;
            }
            if (chain != null)
            {
                ContinueFundedResearch();
                // Cancel only an uncommitted search. Once paid, drain this
                // project without accepting more optional courier detours.
                if (FinishProcess && chain.IsUnpaidSurvey && AutoBuilder.CanStartSurfaceOrder(player) &&
                    !fetchingResearchStock && (Support==null || Support.CanPrioritizeDelivery))
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: oil survey yield tick="+GameMain.gameTick+
                        " start="+processBegin);
                    chain.Dispose(); chain=null; optionalMatrix=0;
                    nextOil=GameMain.gameTick+72000;
                    return;
                }
                var previousBlock=chain.BlockedStudyInput;
                try { long costAt=PlanCost.Start(); chain.Tick(); PlanCost.End("chain",costAt); }
                catch (MissingFactoryFeed need)
                {
                    if(TryStudyDepot(need)) return;
                    StartMatrixFreight(need, KnownSources());
                    return;
                }
                catch (ProductionSiteUnavailable error)
                {
                    bool overdue = Phase != null && (Phase.Capture(error,lineItem) ||
                        chain.HasCommittedConstruction && Phase.Stuck(error,lineItem));
                    if (Phase != null && !overdue && chain.HasCommittedConstruction) { Status = error.Message; return; }
                    NoteRefusal(error);
                    if (!overdue && HoldForRoom(error)) { Status=error.Message; return; }
                if (!overdue && Scaling && (lineItem==6005 || lineItem==1121) && !chain.HasCommittedConstruction &&
                    error.Diagnostic!=null && error.Diagnostic.Grid>0 &&
                    (error.PowerShortage || error.Diagnostic!=null && error.Diagnostic.Connected>0 &&
                    error.Diagnostic.Reason==PhaseADecisions.Failure.NoPower) &&
                        expansion.FundDenseGrid(player,KnownSources(),error.GridDraw>0 ? error.GridDraw : chain.RecurringMatrix ? chain.GravityWork() :
                            LDB.items.Select(2310).prefabDesc.workEnergyPerTick,
                    error.Diagnostic.Grid))
                { Status=expansion.Status; return; }
                if (!overdue && Scaling && lineItem!=6005 && history.TechUnlocked(1605) && !chain.HasCommittedConstruction &&
                        (error.PowerShortage || error.Diagnostic!=null && error.Diagnostic.Connected>0 &&
                         error.Diagnostic.Reason==PhaseADecisions.Failure.NoPower) &&
                        expansion.FundConnectedSite(player,KnownSources()))
                    {
                        Status=expansion.Status;
                        return;
                    }
                    // A previous input failure cannot veto a now-connected
                    // route. First try a smaller recurring suffix, retaining
                    // every paid upstream machine and its physical feed.
                    if (!overdue && Scaling && chain.RecurringMatrix &&
                        active!=null && WorkingStudy(active.ID) &&
                        history.TechUnlocked(1312))
                    {
                        var targetRecipe=chain.TargetRecipe;
                        int index=Array.IndexOf(targetRecipe.Results,lineItem);
                        double floor=index<0 ? 0 : LayoutPlanner.CyclesPerMinute(LDB.items.Select(2901),targetRecipe)*
                            targetRecipe.ResultCounts[index];
                        double bid=SmallerRecurringBid(floor,chain.PlannedRate);
                        if (bid>0 && chain.RetryStudyStage(bid))
                        {
                            lineRate=chain.PlannedRate;
                            Status=error.Message+" · "+chain.Status;
                            return;
                        }
                    }
                    // A failed depot re-route on a paid row can repeatedly
                    // rebuild its entire refinery tree. Leave paid equipment
                    // intact and service the existing row before another bid.
                    if (!overdue && Scaling && chain.RecurringMatrix && !chain.HasCommittedConstruction &&
                        chain.CanPauseForDelivery && WorkingStudy(active.ID) &&
                        history.TechUnlocked(1312) &&
                        error.UnroutedInputs!=null && error.UnroutedInputs.Length>0 &&
                        error.Diagnostic!=null && error.Diagnostic.Connected==0 &&
                        MatrixBuffers.HasMatrixLab(player,lineItem))
                    {
                        tierReview[lineItem]=GameMain.gameTick+108000;
                        chain.Dispose();
                        chain=null;
                        optionalMatrix=0;
                        nextBufferCheck=nextShipmentCheck=0;
                        Status=error.Message;
                        return;
                    }
                    if (!overdue && Scaling && chain.PackStudyOre(error))
                    {
                        Status=error.Message+" · "+chain.Status;
                        return;
                    }
                    // Downgrade only the unbuilt suffix of a paid lot. Replacing a
                    // blocked late silicon stage with another first circuit-board
                    // layout wastes the earlier deliveries and occupied sites.
                    if (!overdue && Scaling && history.TechUnlocked(1605) && lineItem>=6003 && lineItem<=6005 &&
                        (chain.IsCarriedStudyLot || chain.OptionalStock) && chain.PlannedRate>1 &&
                        chain.RetryStudyStage(Math.Max(1,chain.PlannedRate/2)))
                    {
                        matrixRateLimits[lineItem]=lineRate=chain.PlannedRate;
                        Status=error.Message+" · "+chain.Status;
                        return;
                    }
                    // A carried ore step at full rate needs more than one basic
                    // sorter can lift. Slow that step of the first Yellow lot and
                    // keep its finished plastics. The next line is priced afresh.
                    if (!overdue && Scaling && !history.TechUnlocked(1605) && lineItem==6003 && optionalMatrix==6003 &&
                        AutomationActor.IsCompanion && !chain.IsCarriedStudyLot && chain.PlannedRate>5 &&
                        chain.RetryStudyStage(Math.Max(5,chain.PlannedRate/2)))
                    {
                        lineRate=chain.PlannedRate;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: opening yellow step rate="+lineRate+
                            " tick="+GameMain.gameTick);
                        Status=error.Message+" · "+chain.Status;
                        return;
                    }
                    if(TryStudyDepot(error)) return;
                    if (!overdue && lineRate > 1 && !chain.IsCarriedStudyLot)
                    {
                        RememberLimit(lineItem);
                        matrixRateLimits[lineItem] = lineItem==6005 && chain.RecurringMatrix && StressShift(GameMain.gameTick,history.currentTech) ?
                            Math.Max(5,SmallerRecurringBid(5,lineRate)) :
                            lineItem==6003 && lineRate==7.5 ? 5 : Math.Max(1, lineRate / 2);
                        if (chain.RetryStudyStage(matrixRateLimits[lineItem]))
                        {
                            lineRate=chain.PlannedRate;
                            Status=active.name+" 연구 · "+error.Message+"\n"+chain.Status;
                            return;
                        }
                        sizedMatrices.Remove(lineItem);
                        chain.Dispose();
                        chain = null;
                        Status = active.name + " 연구 · " + error.Message + "\n" + LayoutPlanner.ItemName(lineItem) + " 생산량 재계산";
                        return;
                    }
                    if (optionalMatrix <= 0 || NeedsImportedMatrixLine(optionalMatrix, KnownSources()))
                    {
                        RetryStudyConstruction(error);
                        return;
                    }
                    HandleMatrixFallback(optionalMatrix);
                    return;
                }
                // A rejected outlet can be handled inside Tick by replanning
                // upstream. Price a paid local buffer before starting that build.
                // An accepted recurring recovery may already be building an
                // export depot or have repriced a cheaper replacement source.
                // Only an actual failure above may switch that job to a lot.
                if (!chain.Complete && !chain.RecurringMatrix && chain.BlockedStudyInput!=null &&
                    chain.BlockedStudyInput!=previousBlock &&
                    TryStudyDepot(chain.BlockedStudyInput)) return;
                Status = workCaption.Join("연구 생산망 · ",active.name,"\n",chain.Status);
                if (chain.Complete)
                {
                    if (chain.RecurringMatrix && Scaling && history.TechUnlocked(1312))
                    {
                        if (lineItem!=6005 || chain.GreenTerminal) RecordMatrixReceipt(lineItem,chain.PlannedRate);
                    }
                    if (chain.IsFundedStudyLot)
                    {
                        fundedStudyLots.Add(lineItem);
                        if (AutomationActor.IsCompanion && history.currentTech == active.ID && chain.StudyTech == active.ID)
                        {
                            int index = Array.IndexOf(active.Items,lineItem);
                            if (index >= 0 && active.ItemPoints[index] > 0)
                                currentBatch = new ResearchSupply.StudyBatch(active.ID,lineItem,history.TechState(active.ID).hashUploaded,
                                    chain.FundedStudyUnits,active.ItemPoints[index],chain.PlannedRate,GameMain.gameTick,chain.StudyStartHashes,
                                    lineItem == PhotonSupply.White ? PhotonSupply.PairWindow(chain.PlannedRate) : 0);
                        }
                    }
                    if (Scaling && (lineItem==1121 || lineItem==1114) && active!=null &&
                        active.ID==DysonForecast.StressTech && RemoteIndustry.Current.GreenReceipt>0)
                        ProcessReceipt(chain);
                    supplies.AddRange(chain.GetOutputs());
                    WakeStudyInlets(lineItem);
                    if (lab == null) { attemptedLabBuild = false; nextFirstLab = 0; }
                    chain.Dispose();
                    chain = null;
                    optionalMatrix = 0;
                }
                return;
            }
            if (research != null)
            {
                if (GameMain.gameTick < retryResearchRoute) return;
                if (PromoteDrive(GameMain.gameTick)) { Status=active.name+" 우선 연구"; return; }
                if (StarvedSurveyDue(GameMain.gameTick))
                {
                    SurveyDuringStudy();
                    if (expansion.Job!=null || labBuilder!=null || chain!=null || expedition!=null) return;
                }
                research.ExpectedStudyItem = currentBatch == null ? 0 : currentBatch.Item;
                if (research.ExpectedStudyItem==0 && Scaling && active!=null && active.Items!=null &&
                    (active.ID==1605 || history.TechUnlocked(1605)) && active.Items.Contains(6003) &&
                    MatrixBuffers.HasMatrixLab(player,6003) && MatrixBuffers.Supplying(player,active.ID,6003,GameMain.gameTick))
                    research.ExpectedStudyItem=6003;
                try
                {
                    long window = StalledStudyWindow(GameMain.gameTick);
                    if (window > 0) research.TickResearchDelivery(window);
                    else research.Tick();
                }
                catch (SurfaceRouteUnavailable error)
                {
                    // Keep the original construction receipts, study and its paid balances. A
                    // different supply project can change both Icarus's position and the stock.
                    retryResearchRoute = GameMain.gameTick + 600;
                    bool otherWork = FindStudySupplyWork();
                    Status = active.name + " 연구 자재 접근 경로 재검토 · " + error.Message +
                        (otherWork ? "\n" + expansion.Status : "");
                    return;
                }
                catch (ProductionSiteUnavailable error)
                {
                    RetryStudyConstruction(error);
                    return;
                }
                Status = AutomationActor.IsCompanion && research.StudyFinished ?
                    (research.Complete ? research.Status : "연구 완료 · 착공한 설비 마무리 중\n" +
                        string.Join("\n",research.Status.Split('\n').Skip(1).ToArray())) :
                    workCaption.Join("기술 연구 · ",research.Status);
                if (!research.Complete && lab != null && lab.AwaitingFirstStudyPulse(player,active))
                {
                    nextParallelLabSurvey = nextBackgroundSurvey = GameMain.gameTick + 1;
                    Status = active.name + " · 연구용 창고에서 첫 큐브를 투입하는 중";
                    return;
                }
                if (research.Complete)
                {
                    research.Dispose();
                    research = null;
                    active = null;
                    backgroundNote = null;
                }
                else if (currentBatch != null) { PlanFirstBatchLab(); return; }
                else if (!research.FiniteStudy && research.ResearchRunsIndependently && history.currentTech == active.ID && GameMain.gameTick >= nextBackgroundSurvey)
                    SurveyDuringStudy();
                else if (!research.ResearchRunsIndependently && active.IsLabTech && history.currentTech == active.ID &&
                    GameMain.gameTick >= nextParallelLabSurvey && research.CanPauseForDelivery && AutoBuilder.CanStartSurfaceOrder(player))
                {
                    // A queue waiting on its first matrix cannot report an independent
                    // research runway. A paid inlet or its missing upstream production
                    // must still be eligible while Icarus is free to build it.
                    var sources = KnownSources();
                    bool firstLab = GameMain.gameTick >= nextFirstLab && FirstLabNeeded(sources);
                    nextParallelLabSurvey = GameMain.gameTick + 600;
                    labBuilder = PlanExistingLab(sources);
                    if (studySweep) { nextParallelLabSurvey = GameMain.gameTick; return; }
                    // The first cubes need a reader before they need a second row.
                    if (labBuilder == null && firstLab)
                    {
                        attemptedLabBuild = true;
                        nextFirstLab = GameMain.gameTick + 3600;
                        labBuilder = ResearchLab.Plan(player, active, sources, out plannedLab);
                    }
                    if (labBuilder == null && lab != null && lab.Working() && lab.Researching(active.ID))
                    {
                        long left = DysonForecast.HashesRemaining(active,history.TechState(active.ID));
                        labBuilder = PlanFundedLab(sources,left);
                    }
                    if (labBuilder != null) Status += "\n" + labBuilder.Status;
                    else if (FirstLaunchProvisioned())
                        Status += "\n첫 다이슨 발전 설비 확보 · 선행 연구 큐브 보급 중";
                    else
                    {
                        double rate;
                        int missing = MatrixPriority(active,sources,out rate);
                        if (missing==0 && launchOrder!=null)
                        {
                            launchImprovesSchedule=null;
                            if (preparation!=null) preparation.ResearchFinish=null;
                            if (TryLaunchTurn(sources,GameMain.gameTick,studyStalled)) return;
                        }
                        if (missing != 0 && expansion.NextForResearchShortfall(active.ID,sources,missing,rate,new HashSet<int>()))
                            Status += "\n" + expansion.Status;
                    }
                }
                // The compact activity reads the last line. A proposed expansion is not the current job.
                if (backgroundNote != null && expansion.Job == null && labBuilder == null)
                    Status = "다음 증설 검토 · " + backgroundNote + "\n" + Status;
                return;
            }

            long tick = GameMain.gameTick;
            if (tick < nextTick)
                return;
            if(AutomationActor.IsCompanion && history.currentTech==0 && history.techQueueLength>0)
            {
                Status="연구 일시 정지 · 다른 자재 준비 중";
                nextTick=tick+300;
                if(expansion.Job==null) expansion.NextSupplier(KnownSources());
                return;
            }
            if(RemoteIndustry.Current!=null && AutoBuilder.CanStartSurfaceOrder(player))
            {
                labRecovery=ConstructionRecovery.ResumeDeferred(game);
                if(labRecovery!=null) { Status=labRecovery.Status; return; }
            }
            // Through ILS, select the next
            // research bill before starting another forecast supplier. The
            // normal background pass still builds while research is running.
            bool selectStudy=Phase!=null && Phase.Local(player.factory) && history.currentTech==0 &&
                history.TechUnlocked(1111) && !queueEdited && (!expansion.KitDue() || history.TechUnlocked(1605));
            if (!selectStudy && Scaling && expansion.RefineryDue && expansion.ExtendRefinery(player,KnownSources()))
            { Status=expansion.Status; return; }
            if(!selectStudy && AutomationActor.IsCompanion && (launchOrder==null || preparation==null || !launchOrder.Overlap || expansion.KitDue()) && (!Scaling || expansion.KitDue() ||
                active!=null && !ResearchDone(active) && expansion.Continuous.Count==0 && history.currentTech!=0) &&
                expansion.SupplierDue() && expansion.NextSupplier(KnownSources()))
            {
                Status=expansion.Status;
                return;
            }
            if ((!Scaling || active!=null && !ResearchDone(active)) && AssignColonyMill(supplies.ToArray())) return;
            // Matrix deliveries, lab work, support and alternate construction
            // run above this point even while the failed survey is on hold.
            if (tick < siteReview.Until)
            {
                if (active != null && !ResearchDone(active) && siteReview.SameSite(player.factory,
                    player.position, active.ID, history.recipeUnlocked.Count, NextStudyHasBatch(active, true, Collectable)))
                {
                    nextTick = Math.Min(siteReview.Until, tick + 60);
                    Status = siteReview.Message(active.name, tick);
                    return;
                }
                siteReview.Clear();
            }
            nextTick = tick + 6;
            if (forecastPowered && !HasDysonPower() && NeedPhotons())
            {
                // A temporary swarm can expire between two white deliveries.
                // Refresh at an idle boundary before looking for a launcher, so a
                // missing first latitude upgrade can re-enter the research queue.
                RefreshForecast();
                plannedLatitude = -1;
                lastSelected = active = null;
                Status = "백색 큐브 · 다이슨 발전 중단, 구조물 선행 연구와 공급망 재계산";
                return;
            }
            if (active == null || ResearchDone(active))
            {
                if (refreshAfterTrip || missionFirst && history.TechUnlocked(DysonForecast.MissionTech) ||
                    lastSelected != null && (ResearchDone(lastSelected) || history.TechState(lastSelected.ID).curLevel != selectedLevel))
                {
                    RefreshForecast();
                    lastSelected = null;
                }
                ResetStudyPlanning();
                queueDecision = null;
                // Once stations are possible, quote research first. AssignColonyMill can
                // offer the station from the next paid window. Preserve final shell freight.
                if (physicalLayerOnly && RemoteIndustry.Current!=null && (remainingStructure>0 || remainingCells>0) &&
                    (!Scaling || !history.TechUnlocked(1605) || !technologies.Any(t=>!ResearchDone(t))))
                {
                    var routes=Phase==null ? foreignOreDemand :
                        foreignOreDemand.Where(x=>!Phase.WaitingFor(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
                    expedition=StartRoute(routes,supplies.ToArray(),false);
                    if (expedition!=null)
                    {
                        Status="스피어 원료 정기 수송 준비 · "+expedition.Status;
                        return;
                    }
                }
                TechProto[] remaining = technologies.Where(tech => !ResearchDone(tech)).ToArray();
                if(freightUpgrades.Count>0)
                {
                    // An optional engine must never gate the shell, reserve an
                    // unfunded late matrix, or displace the player's current tech.
                    bool required=remaining.Any(t=>!freightUpgrades.Contains(t.ID));
                    remaining=remaining.Where(t=>!freightUpgrades.Contains(t.ID) ||
                        required && (history.currentTech==t.ID || history.CanEnqueueTech(t.ID) && FundedInBackground(t,true))).ToArray();
                }
                if (AutomationActor.IsCompanion && remaining.Length > 1 && history.currentTech != DysonForecast.MissionTech &&
                    remaining.Any(t => t.ID == DysonForecast.MissionTech) && !HasDysonPower() && NeedPhotons() &&
                    !CanStartScienceLaunch())
                    remaining = remaining.Where(t => t.ID != DysonForecast.MissionTech).ToArray();
                if (remaining.Length == 0)
                {
                    if (Phase!=null && !history.TechUnlocked(1605) && Phase.Blocker!=null)
                    { Status=Phase.Blocker; nextTick=GameMain.gameTick+600; return; }
                    DysonSphere sphere = game.dysonSpheres[star.index];
                    if (launchOrder!=null && !launchOrder.AtHome(player)) return;
                    if (launchOrder!=null && launchOrder.Parked)
                    { Status=launchOrder.Conflict; nextTick=GameMain.gameTick+600; return; }
                    if (launchOrder!=null && !DysonForecast.CanPlaceFullLayer())
                    { RefreshForecast(); plannedLatitude=-1; return; }
                    DysonSphereLayer layer = launchOrder==null ? DysonForecast.EnclosingLayer(sphere) ?? DysonForecast.PlaceFullLayer()
                        : DysonForecast.Register(launchOrder,true);
                    if (layer==null && launchOrder!=null && launchOrder.Parked)
                    { Status=launchOrder.Conflict; return; }
                    if (launchOrder!=null)
                    {
                        expansion.Continuous.Clear(); expansion.MatrixExpansion.Clear();
                        foreach (int color in watches.Keys.ToArray()) Phase.EndRate(color);
                        watches.Clear(); verified.Clear(); deadlines.Clear();
                        RefreshForecast();
                    }
                    if (preparation != null) { preparation.Dispose(); preparation = null; }
                    launch = new DysonLaunch(layer.dysonSphere, supplies, foreignOreDemand, layer, expansion).Attach(launchOrder,false);
                    return;
                }
                var current = history.currentTech > 0 ? LDB.techs.Select(history.currentTech) : null;
                active = current != null && (AutomationActor.IsCompanion || ImprovesResearchSpeed(current)) ? current :
                    missionFirst && history.CanEnqueueTech(DysonForecast.MissionTech) && remaining.Any(t => t.ID == DysonForecast.MissionTech)
                    ? LDB.techs.Select(DysonForecast.MissionTech) : remaining.FirstOrDefault(tech => history.currentTech == tech.ID) ??
                    SelectStudy(remaining.Where(tech => history.CanEnqueueTech(tech.ID)).ToArray());
                if (active==null && Phase!=null && !history.TechUnlocked(1605))
                {
                    Status=Phase.Blocker ?? "선행 연구 해금 및 원료 대기";
                    nextTick=GameMain.gameTick+600;
                    if (expansion.Job==null && !expansion.NextSupplier(KnownSources())) OfferSpareTurn(nextTick);
                    return;
                }
                if (active==null && AutomationActor.IsCompanion)
                {
                    Status=history.techQueueLength!=0 ? "기존 연구 대기열 유지" : "연구 선행 조건과 대기열 재확인 중";
                    nextTick=tick+60;
                    return;
                }
                if (active == null)
                    throw new InvalidOperationException("현재 연구 대기열에서 스피어 연구를 진행할 수 없습니다. " + remaining[0].name);
                if (BootstrapPolicy.Technologies.All(history.TechUnlocked)) QuoteNextMatrix(KnownSources());
                var prerequisite = SupplyPrerequisite(active, new HashSet<int>());
                if (prerequisite != null)
                {
                    if (history.techQueueLength > 0 && (!AutomationActor.IsCompanion || !queueEdited && automaticStudy==active.ID) &&
                        (Phase==null || history.techQueueLength==1 &&
                        automaticStudy==history.currentTech && history.currentTech==active.ID))
                    {
                        if (!history.TechInQueue(prerequisite.ID) && history.CanEnqueueTech(prerequisite.ID))
                            history.EnqueueTech(prerequisite.ID);
                        int index = Array.IndexOf(history.techQueue, prerequisite.ID);
                        if (index > 0) PromoteStudy(index);
                    }
                    if (history.techQueueLength == 0 || history.currentTech == prerequisite.ID) active = prerequisite;
                }
                lastSelected = active;
                selectedLevel = history.TechState(active.ID).curLevel;
            }

            SurfaceOutlet[] known = KnownSources();
            if(PlayerQueue && history.currentTech==active.ID && active.Items!=null && currentBatch==null)
            {
                foreach(int input in active.Items)
                {
                    var proto=LDB.items.Select(input);
                    var make=proto==null ? null : proto.maincraft;
                    if(make!=null && history.RecipeUnlocked(make.ID) && (make.preTech==null || make.preTech.ID!=active.ID) ||
                        proto!=null && proto.handcraft!=null && history.RecipeUnlocked(proto.handcraft.ID) ||
                        known.Any(o=>o.ItemId==input) || MissingItems(active,input)<=
                            (active.IsLabTech ? ResearchStock(input) : Collectable(input)) ||
                        make==null && (CanAcquireByHand(input) || RemoteProcurement.CanGet(player.factory,input))) continue;
                    WaitForInput(input,known);
                    return;
                }
            }
            if(waitingInput>0 && active.ID==waitingTopic && active.Items!=null && active.Items.Contains(waitingInput) &&
                MissingItems(active,waitingInput)<=(active.IsLabTech ? ResearchStock(waitingInput) : Collectable(waitingInput)))
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: study supplied tick="+tick+" topic="+active.ID+" item="+waitingInput);
                waitingInput=waitingTopic=0;
            }
            if (AutomationActor.IsCompanion && active.ID == DysonForecast.MissionTech && NeedPhotons())
            {
                if (history.techQueueLength == 0 && history.CanEnqueueTech(active.ID) &&
                    (HasDysonPower() || CanStartScienceLaunch())) QueueAutomaticStudy(active.ID);
                // Collect a paid delivery immediately, even if the next photons
                // are waiting for the sun to come up.
                if (currentBatch == null && player.package.GetItemCount(PhotonSupply.White) == 0 &&
                    ResearchStock(PhotonSupply.White) == 0 && EnsurePhotonProduction(known,tick)) return;
            }
            bool carried = active.Items == null || active.Items.All(item => MissingItems(active, item) == 0);
            bool stocked = carried || active.Items.All(item => MissingItems(active, item) <=
                (active.IsLabTech ? ResearchStock(item) : Collectable(item)));
            if (history.techQueueLength == 0 && (carried || BootstrapPolicy.Technologies.All(id => history.TechUnlocked(id))) &&
                history.CanEnqueueTech(active.ID))
                QueueAutomaticStudy(active.ID);
            if (launchOrder!=null && launchOrder.Overlap && preparation!=null && tick>=nextLaunchReview && active.IsLabTech &&
                history.currentTech==active.ID && lab!=null && lab.Working() && !lab.AwaitingFirstStudyPulse(player,active))
            {
                double rate;
                launchImprovesSchedule=null; preparation.ResearchFinish=null;
                int urgent=ReservePriority(active,known,out rate);
                if (urgent==0 && tick>=nextLaunchLine && preparation.EmptyOpenBank() && OfferLaunchProduction(known)) return;
                if (TryLaunchTurn(known,tick,urgent!=0)) return;
                if (urgent==0 && expansion.Continuous.Count==0 && expansion.SupplierDue() && expansion.NextSupplier(known))
                { Status=expansion.Status; return; }
            }
            if (Scaling && history.TechUnlocked(1605) && WorkingStudy(active.ID) &&
                (!RemoteIndustry.Current.OreDock(home,1004) || !RemoteIndustry.Current.OreDock(home,1003)) &&
                AssignColonyMill(known)) return;
            if (SharedShift ? TakeScaleTurn(tick) : TryBandProject(tick) || ServiceFirstBand(tick) ||
                !FirstPadsDue(tick) && TryCampaignGas(tick) || CommissionTier(tick)) return;
            if (active.IsLabTech && !labSurveyed)
            {
                labSurveyed = true;
                if (lab == null || !lab.Working() || lab.PreviousDelivery(active.ID)) lab = ResearchLab.Find(player);
            }
            if (lab != null && lab.AwaitingFirstStudyPulse(player,active))
            {
                research = new AutoBuilder(active,known,productionDemand,lab);
                try { research.Tick(); }
                catch (ProductionSiteUnavailable error) { RetryStudyConstruction(error); return; }
                nextParallelLabSurvey = nextBackgroundSurvey = tick + 1;
                Status = active.name + " · 연구용 창고에서 첫 큐브를 투입하는 중";
                return;
            }
            if (lab == null && active.IsLabTech && history.currentTech == active.ID && tick >= nextParallelLabSurvey)
            {
                labBuilder = PlanIdleLabPower(known);
                if (labBuilder != null) { nextParallelLabSurvey = tick + 600; Status = labBuilder.Status; return; }
            }
            if (active.IsLabTech && active.Items != null && active.Items.Length > 0 && lab != null && lab.Working() &&
                history.currentTech == active.ID && GameMain.gameTick >= nextParallelLabSurvey)
            {
                // A filtered warehouse already supplying a native lab has a protected
                // output. Its research budget cannot be inferred from mecha pickup stock.
                nextParallelLabSurvey = GameMain.gameTick + 600;
                long left = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                labBuilder = PlanExistingLab(known);
                if (studySweep) { nextParallelLabSurvey = GameMain.gameTick; return; }
                if (labBuilder == null) labBuilder = PlanFundedLab(known,left);
                if (labBuilder != null) { Status = labBuilder.Status; return; }
            }
            if (!carried && active.Items != null && history.currentTech == active.ID && BootstrapPolicy.Technologies.All(history.TechUnlocked))
            {
                long left = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                long slice = Math.Min(left, 300L * Math.Max(1, history.techSpeed));
                if (slice > 0 && (AutoBuilder.MechaCanStudy(player, active, slice) || active.IsLabTech && lab != null && lab.Working() &&
                    ResearchSupply.FundedHashes(active.ItemPoints, i => lab.Points(active.Items[i]) +
                        3600L * (player.package.GetItemCount(active.Items[i]) + Collectable(active.Items[i]))) >= slice))
                {
                    research = new AutoBuilder(active, known, productionDemand, active.IsLabTech ? lab : null);
                    try { research.Tick(); }
                    catch (ProductionSiteUnavailable error) { RetryStudyConstruction(error); return; }
                    Status = "스피어 선행 연구 · " + research.Status;
                    return;
                }
            }
            if (FirstLabNeeded(known))
            {
                attemptedLabBuild = true;
                nextParallelLabSurvey = GameMain.gameTick + 3600;
                labBuilder = ResearchLab.Plan(player, active, known, out plannedLab);
                if (labBuilder != null) return;
            }
            if (currentBatch != null && currentBatch.Topic == active.ID)
            {
                research = new AutoBuilder(active,known,productionDemand,active.IsLabTech ? lab : null);
                research.ExpectedStudyItem = currentBatch.Item;
                return;
            }
            if (active.IsLabTech && lab != null && lab.Working())
            {
                labBuilder = PlanMissingInlet(lab, known);
                if (labBuilder != null) { Status = labBuilder.Status; return; }
            }
            bool connected = active.IsLabTech && lab != null && lab.Working() && active.Items.All(item => lab.FeedRate(item) > 0);
            double matrixRate;
            int priority = MatrixPriority(active, known, out matrixRate);
            // A first blue chain needs several hundred belts before it can return
            // a single cube. Build its reusable belt supply while the labs are empty.
            if (AutomationActor.IsCompanion && priority == 6001 && !stocked && !connected &&
                history.TechUnlocked(BootstrapPolicy.BasicAssembling) && MatrixSupply(priority, known) <= 0 &&
                player.package.GetItemCount(2001) < LDB.items.Select(2001).StackSize &&
                !known.Any(o=>o.ItemId==2001 && o.SelfFed && o.PerMinute>0) &&
                !MallStock.Supplied(player.factory).Any(b=>b.Item==2001) &&
                expansion.NextStarterLine(active.ID,known))
            { Status = expansion.Status; return; }
            if (AutoBuilder.QuoteMecha(active,player,history))
            {
                research=new AutoBuilder(active,known,productionDemand) { FiniteStudy=true };
                Status=active.name+" · 보유 재료로 기체 연구 준비";
                return;
            }
            if (!stocked && expansion.NextResearchPart(active, known, item => Math.Max(0, MissingItems(active, item) - Collectable(item))))
            { Status = active.name + " 연구 자재 생산 · " + expansion.Status; return; }
            // Commission a workshop project before gathering an unfunded technology bill. Once it is
            // productive, give its new recipes and science consumers a turn before filling more depots.
            if (active.ID != BootstrapPolicy.BasicAssembling && priority == 0 && !stocked && !connected &&
                (expansion.CompletedProject(active.ID) ? expansion.NextStarterLine(active.ID, known) : expansion.Next(active.ID, known)))
            { Status = expansion.Status; return; }
            foreach (int item in (active.Items ?? new int[0]).Distinct().OrderByDescending(id => id == priority))
            {
                long quantity = MissingItems(active, item);
                if (quantity == 0 || quantity <= (active.IsLabTech ? ResearchStock(item) : Collectable(item)))
                    continue;
                ItemProto proto = LDB.items.Select(item);
                RecipeProto recipe = proto == null ? null : proto.maincraft;
                bool hand = CanAcquireByHand(item);
                SurfaceOutlet[] existing = known.Where(source => source.ItemId == item).ToArray();
                double available = FactoryExpansion.Available(item, known, player.factory);
                bool matrix = active.IsLabTech && Array.IndexOf(LabComponent.matrixIds, item) >= 0;
                if (matrix && Phase!=null && Phase.FlowBlocked(item)) continue;
                // Reuse the paid opening row while a fresh ore or ingredient
                // receipt is being processed. Don't build a second finite lot.
                if (item==6003 && Scaling && active.ID==1605 && MatrixBuffers.HasMatrixLab(player,item) &&
                    (MatrixBuffers.Supplying(player,active.ID,item,tick) || CampaignStudy(active.ID) &&
                     history.TechUnlocked(1202) && MatrixBuffers.DiamondInlet(player)!=null)) continue;
                if (matrix) available = MatrixSupply(item, known);
                double rate = item == priority ? matrixRate : 0;
                double limit;
                if (matrixRateLimits.TryGetValue(item, out limit))
                    rate = Math.Min(rate, limit);
                if ((available > 0 || existing.Length > 0) && (rate <= 0 || sizedMatrices.Contains(item)) ||
                    hand && (rate <= 0 || matrixFallback.Contains(item)))
                    continue;
                if (recipe == null && RemoteProcurement.CanGet(player.factory, item))
                    throw new SupplyShortage(item, (int)Math.Min(quantity, int.MaxValue));
                if(PlayerQueue && (recipe==null || !history.RecipeUnlocked(recipe.ID) ||
                    recipe.preTech!=null && recipe.preTech.ID==active.ID))
                { WaitForInput(item,known); return; }
                if (recipe == null || (recipe.preTech != null && recipe.preTech.ID == active.ID))
                    throw new InvalidOperationException(active.name + " 연구에 필요한 " + LayoutPlanner.ItemName(item) + "의 공급 경로를 찾지 못했습니다.");
                try
                {
                    bool optional = hand || existing.Length > 0;
                    lineItem = item;
                    lineRate = 1;
                    chain = rate > 0 ? PlanMatrixLine(recipe, item, quantity, rate, known) : null;
                    if (chain == null && !optional)
                        chain = new ProductionChain(Phase, recipe, item, 1, known, quantity);
                    if (chain != null && matrix && AutomationActor.IsCompanion)
                    {
                        chain.StudyTech = active.ID;
                        chain.StudyStartHashes = history.TechState(active.ID).hashUploaded;
                        chain.StudyDemand = Math.Max(0, quantity - ResearchStock(item));
                    }
                    if (!Scaling || !expansion.Continuous.ContainsKey(item)) sizedMatrices.Add(item);
                    if (chain == null)
                    {
                        if (NeedsImportedMatrixLine(item, known))
                        {
                            if (TryCarryStudyInputs(item,Math.Max(1,rate))) return;
                            RetryStudyConstruction(new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) +
                                " 원정 자재를 받을 생산망의 상류 재고·부지 재조사"));
                            return;
                        }
                        RememberLimit(item);
                        matrixFallback.Add(item);
                        continue;
                    }
                    optionalMatrix = optional ? item : 0;
                }
                catch (MissingFactoryFeed need) { StartMatrixFreight(need, known); }
                catch (SupplyShortage) { throw; }
                catch (ProductionSiteUnavailable error)
                {
                    if (!AutomationActor.IsCompanion) throw;
                    RetryStudyConstruction(error);
                    return;
                }
                catch (InvalidOperationException error)
                {
                    if(PlayerQueue) { WaitForInput(item,known); return; }
                    throw new InvalidOperationException(active.name + "의 " + LayoutPlanner.ItemName(item) + " 생산망. " + error.Message);
                }
                return;
            }
            research = new AutoBuilder(active, known, productionDemand, active.IsLabTech ? lab : null);
        }

        // Prepaid warehouse stock can pay for a study even if the previous
        // technology emptied the research lab. The station retains its job.
        private void StartStationStudy()
        {
            // A collector can park an unpaid stage across several topics.
            // Its invoices and paused work must survive a study handoff.
            bool parked=chain!=null && Scaling && history.TechUnlocked(1606) &&
                chain.CanPauseForDelivery && !chain.HasCommittedConstruction && !chain.WaitingForStudyReceipt &&
                currentBatch==null && (active==null || ResearchDone(active));
            if (!parked && (active!=null || chain!=null) || research!=null || expansion.Job!=null ||
                labBuilder!=null || matrixFreight || temporaryStudy!=0 ||
                !physicalLayerOnly || !history.TechUnlocked(1605) || !AutomationActor.IsCompanion ||
                player.factory!=home.factory || player.sailing || InterplanetaryFlight.LandingPending(player)) return;
            TechProto chosen=null;
            if (history.currentTech==0 && history.techQueueLength==0)
            {
                var eligible=technologies.Where(t=>t.IsLabTech && !ResearchDone(t) &&
                    !freightUpgrades.Contains(t.ID) && history.CanEnqueueTech(t.ID) &&
                    StudyParents(t).All(history.TechUnlocked)).ToArray();
                var courier=LDB.techs.Select(DepotCourier.Technology);
                if (courier!=null && !ResearchDone(courier) && history.CanEnqueueTech(courier.ID) &&
                    courier.IsLabTech && !eligible.Contains(courier) && StudyParents(courier).All(history.TechUnlocked) &&
                    history.ItemUnlocked(1303) && history.ItemUnlocked(1407) && history.ItemUnlocked(1401))
                    eligible=eligible.Concat(new[]{courier}).ToArray();
                var paid=StudiesWithFirstBatch(eligible,true);
                chosen=paid.OrderBy(t=>CampaignRank(t.ID)).FirstOrDefault(t=>
                    SupplyPrerequisite(t,new HashSet<int>())==null);
                if (chosen!=null && history.techQueueLength==0 && history.CanEnqueueTech(chosen.ID))
                    QueueAutomaticStudy(chosen.ID);
            }
            if (!WorkingStudy(history.currentTech)) return;
            if (parked) { BindBackgroundReader(); return; }
            chosen=LDB.techs.Select(history.currentTech);
            if (chosen==null || !chosen.IsLabTech || ResearchDone(chosen)) return;
            ResetStudyPlanning();
            active=lastSelected=chosen;
            selectedLevel=history.TechState(active.ID).curLevel;
            if (lab==null || !lab.Working() || lab.PreviousDelivery(active.ID)) lab=ResearchLab.Find(player);
            research=new AutoBuilder(active,KnownSources(),productionDemand,lab);
        }

        // Between trips, accumulate a useful parcel while the worker
        // assembles a vessel, generator, or collector. Once a latitude
        // opens, service the short paid launch windows more frequently.
        internal static int GravityDeliveryInterval(bool unlocked,bool stalled)
        {
            return unlocked ? (stalled ? 900 : 3600) : 14400;
        }

        private bool ScalingGravity()
        {
            return Scaling && active!=null && active.ID==DysonForecast.StressTech &&
                history.currentTech==active.ID && RemoteIndustry.Current.GreenReceipt>0 &&
                WorkingStudy(history.currentTech);
        }
        internal static bool KeepCollectorTurn(bool opening,bool dry,long required,long available)
        {
            return opening && !dry && required>=0 && available>=required;
        }

        private long nextStationService;
        private bool ServiceStationStudy()
        {
            long tick=GameMain.gameTick;
            // A nested supplier can require a second expedition. Leave that
            // construction with the surface scheduler until the kit returns.
            if (research!=null && research.PreparingResearchFactory) return false;
            if (!fetchingResearchStock && tick<nextStationService) return false;
            bool buying=SharedShift && expedition is StationSupply;
            if (buying && !fetchingResearchStock && (research==null || !research.CarryingLabCargo) &&
                !studyProgress.Stalled(active.ID,history.TechState(active.ID).hashUploaded,tick)) return false;
            if (!fetchingResearchStock && tick<nextDeliveryCheck && ScalingGravity() &&
                (research==null || !research.CarryingLabCargo)) return false;
            studyStalled=studyProgress.Stalled(active.ID,history.TechState(active.ID).hashUploaded,tick);
            // A speculative hydrogen trip can outlast the current topic.
            // Protect the paid first kit once the active Red bill is covered.
            // This does not interrupt a trip in progress or skip a dry reader.
            var gas=expedition as RemoteProject;
            bool opening=gas!=null && gas.CollectorOrder && gas.PaidCollectorStage && !gas.InTransit && !fetchingResearchStock &&
                active.Items!=null && active.Items.Contains(6002) && history.TechUnlocked(1606) &&
                CampaignStudy(active.ID) && RemoteGas.Installed(home)==0;
            bool fundedRed=opening && KeepCollectorTurn(opening,studyStalled,
                MissingItems(active,6002),ResearchStock(6002));
            // Kit preparation can span several research levels. Give a dry
            // inlet the same drawdown window at home as in surface work.
            if (!fundedRed && !fetchingResearchStock && tick>=nextRedDispatch && MixedCampaignStudy() &&
                active.Items!=null && active.Items.Contains(6002) &&
                (research==null || !research.CarryingLabCargo))
            {
                nextRedDispatch=tick+1800;
                long forecast;
                productionDemand.TryGetValue(6002,out forecast);
                long debt=RedDrawdown(MissingItems(active,6002),forecast,ResearchStock(6002));
                if (debt>0) bufferTrip=MatrixBuffers.RefillRedHydrogen(player,debt,tick);
                if (bufferTrip!=null)
                {
                    bufferProduct=6002;
                    if (AdvanceBufferTrip()) return true;
                }
            }
            bool busy=ServiceResearchStock();
            if (!busy && tick>=nextBufferCheck && active.Items!=null && !BuilderFirst(tick))
            {
                nextBufferCheck=tick+900;
                foreach (int color in ResearchSupply.DeliveryOrder(active.Items,active.ItemPoints,StoredMatrixPoints))
                {
                    bool reserve=color==6002 && !fundedRed && Scaling && WorkingStudy(active.ID) &&
                        (active.Items.Contains(6004) || history.TechUnlocked(1126)) && history.TechUnlocked(1312);
                    if (color!=6003 && (color!=6002 || !studyStalled && !reserve)) continue;
                    long need=MissingItems(active,color)-ResearchStock(color);
                    if (reserve) need=RedDeliveryNeed(need);
                    if (color==6003) need+=ReceiverBatch();
                    if (need<=0) continue;
                    bufferTrip=color==6002 ? MatrixBuffers.RefillRedHydrogen(player,need,tick) :
                        MatrixBuffers.PlanRefill(player,color,need,tick,studyStalled);
                    if (bufferTrip==null) continue;
                    bufferProduct=color;
                    busy=AdvanceBufferTrip();
                    break;
                }
            }
            // Ensure a kit can advance between deliveries even if the lab
            // consumes every arriving cube immediately.
            if (!fetchingResearchStock) nextStationService=tick+(busy ? (buying ? 18000 : 1200) : 60);
            return busy;
        }

        private bool UnservedYellow()
        {
            // An upload clears the stall flag for a few seconds. That does
            // not fund the remaining research or free the worker for a kit.
            return Scaling && RemoteIndustry.Current!=null && active!=null && history.currentTech==active.ID &&
                history.TechUnlocked(1605) && active.Items!=null && Array.IndexOf(active.Items,6003)>=0 &&
                !StationSupply.HasOwnedHub(home) && MissingItems(active,6003)>ResearchStock(6003);
        }

        // Budget worker time through the quoted return. A cargo is not
        // credited here. The receiving station must still verify unloading.
        internal static bool CoversLaunchTrip(int ore,long now,long back,long funded)
        {
            return (ore==1003 || ore==1004 || ore==1120 || ore==1121) &&
                funded>=1200 && now>=0 && back>=now && back-now<=funded-300;
        }

        private IAutomaticConstruction StartRoute(Dictionary<int,long> demand,SurfaceOutlet[] known,bool duringStudy)
        {
            var owner=RemoteIndustry.Current;
            if (!Scaling) return owner.NextRoute(home,demand,known);
            if (history.TechUnlocked(1605) && GameMain.gameTick>=nextOverlapQuote && StationSupply.HasOwnedHub(home))
                RefreshFreightPrices();
            bool holdGas=history.TechUnlocked(1606) && (chain!=null && lineItem==6005 || GameMain.gameTick<nextGasReview);
            var eligible=demand.Where(p=>!TripHeld(p.Key) && !phaseA.WaitingFor(p.Key) &&
                (!holdGas || p.Key!=1120 && p.Key!=1121)).ToDictionary(p=>p.Key,p=>p.Value);
            var snapshot=owner.RouteSnapshot(home,eligible,known,duringStudy);
            // Quote the first two mines separately from later mill and ship
            // upgrades. A reachable start batch is enough to overlap a kit.
            int mine=0;
            if (duringStudy && history.TechUnlocked(1605) && active!=null &&
                WorkingStudy(active.ID))
            {
                if (!owner.OreDock(home,1004)) mine=1004;
                else if (!owner.OreDock(home,1003)) mine=1003;
            }
            var first=mine==0 ? null : RemoteIndustry.QuoteNextRoute(home,snapshot.Where(q=>q.Item==mine));
            var quote=first ?? RemoteIndustry.QuoteNextRoute(home,snapshot);
            if (quote==null || TripHeld(quote.Item)) return null;
            if (duringStudy && first==null && quote.Shortfall.ContainsKey(StationSupply.StationItem))
            {
                if (UnservedYellow()) return null;
                if (history.TechUnlocked(1605) && StationSupply.HasOwnedHub(home))
                {
                    bool urgent=studyStalled && active!=null && active.Items!=null &&
                        (quote.Item==1004 && active.Items.Contains(6003) && MatrixBuffers.DryTitanium(player) ||
                         quote.Item==1003 && active.Items.Any(i=>i==6004 || i==6005) && MatrixBuffers.ReceiverStock(home.factory,1003)==0);
                    if (!urgent && (active==null || history.currentTech!=active.ID ||
                        history.TechState(active.ID).hashUploaded<=0 ||
                        PaidLaunchTicks(active)<Math.Max(1200,quote.Charged-GameMain.gameTick+300) ||
                        active.Items.Any(i=>MissingItems(active,i)>ResearchStock(i)) &&
                        !(launchOrder!=null && launchOrder.Overlap && history.TechUnlocked(1522) &&
                          CoversLaunchTrip(quote.Item,GameMain.gameTick,quote.Return,PaidLaunchTicks(active))))) return null;
                }
            }
            if (temporaryStudy>0) EndTemporaryStudy();
            ReviewAway(null,quote);
            var job=owner.CommitRoute(home,eligible,known,quote);
            if(first!=null && bench!=null && bench.KitDelivered && (job is RemoteProject || job is StationSupply))
            {
                commissioning=job; commissionOre=mine;
                AutoBuilder.LogisticsBench.Note("dispatch "+mine);
            }
            return job;
        }

        private long nextTitaniumReview;
        private bool yellowShipment;
        private IAutomaticConstruction yellowFreight;
        private int titaniumBefore;
        private long NextYellowDemand()
        {
            var next=LDB.techs.Select(1605);
            int index=next==null || next.Items==null ? -1 : Array.IndexOf(next.Items,6003);
            return index<0 ? 0 : ResearchSupply.ItemsNeeded(
                DysonForecast.HashesRemaining(next,history.TechState(next.ID)),next.ItemPoints[index],0);
        }

        internal int FollowingStudy(int topic)
        {
            int id=topic==1414 ? 1605 : NextYellowStudy(topic);
            if (id>0 && !history.TechUnlocked(id)) return id;
            if (technologies==null) return 0;
            var next=technologies.FirstOrDefault(t=>t.ID!=topic && !ResearchDone(t));
            return next==null ? 0 : next.ID;
        }

        internal static int NextYellowStudy(int tech)
        {
            switch (tech)
            {
                case 1605: return 1132;
                case 1132: return 1133;
                case 1125: return 1126;
                case 1126: return 1125;
                case 1142: return 1143;
                case 1143: return 1704;
                case 1704: return 1705;
                default: return 0;
            }
        }

        private long ReceiverBatch()
        {
            if (active==null || !Scaling ||
                !WorkingStudy(active.ID) || history.TechState(active.ID).hashUploaded<=0) return 0;
            int id=NextYellowStudy(active.ID);
            if (id==0) return 0;
            var next=LDB.techs.Select(id);
            int i=next==null || next.Items==null ? -1 : Array.IndexOf(next.Items,6003);
            if (i<0 || ResearchDone(next)) return 0;
            long hashes=DysonForecast.HashesRemaining(next,history.TechState(next.ID));
            int batches=active.ID==1605 || active.ID==1132 ? 2 : 1;
            return Math.Min(batches*ResearchSupply.DeliveryBatch,ResearchSupply.ItemsNeeded(hashes,next.ItemPoints[i],0));
        }

        private bool CanPreloadTitanium()
        {
            // The advance shipment is for the next technology. Never interrupt
            // first delivery of the current one or combine credit across labs.
            return history.TechState(active.ID).hashUploaded>0 && PaidLaunchTicks(active)>=1200;
        }

        private bool PrepareYellowFreight(SurfaceOutlet[] known)
        {
            if(TripHeld(1004) || yellowHub!=null && localFreight!=null && localFreight.Blocks!=null &&
                localFreight.Blocks.YellowHub()==yellowHub) return false;
            if(active==null || GameMain.gameTick<nextTitaniumReview) return false;
            // Fractional credits can strand the last cube across readers
            // even after the advance load was delivered in full.
            bool restock=history.TechUnlocked(1605) || active.ID==1605 && yellowShipment;
            if (restock ? !studyStalled || RemoteIndustry.Current==null || active.Items==null ||
                Array.IndexOf(active.Items,6003)<0 : yellowShipment || active.ID!=1414 && active.ID!=1605) return false;
            if (Phase==null || Phase.WaitingFor(1004) || !WorkingStudy(active.ID) ||
                terrainOrder!=null || expedition!=null || player.factory!=home.factory ||
                research!=null && (!research.CanPauseForDelivery || research.HasCommittedConstruction ||
                    research.PreparingResearchFactory && !restock || research.CarryingLabCargo) ||
                !AutoBuilder.CanStartSurfaceOrder(player) || !CompanionOre.Supported(1004)) return false;
            nextTitaniumReview=GameMain.gameTick+900;
            if (history.ItemUnlocked(2104) && PlayerStock.StartOre(home.factory,1004)) return false;
            if (active.ID==1414 && !CanPreloadTitanium() || !OreExpedition.CanImport(player.factory,1004)) return false;
            long cubes=MissingItems(active,6003)-ResearchStock(6003);
            if (active.ID==1414) cubes+=NextYellowDemand();
            else cubes+=ReceiverBatch();
            int gap=MatrixBuffers.TitaniumShortfall(player,cubes);
            int load=Math.Min(gap,CompanionOre.CourierLimit(1004));
            // Only extend an existing flight. The ordinary parcel and the
            // working room for the study have first claim on the bag.
            if(!restock && load>0 && bench!=null && bench.Waiting)
                load=Math.Min(CompanionOre.CourierLimit(1004),load+bench.TitaniumDue());
            // Unlocking ILS does not connect a finite ore box to a ship.
            // While a paid smelter is dry, use its existing colony until the
            // station can supply it. Never order a second mine for this trip.
            if(restock)
            {
                if (chain!=null && chain.RecurringMatrix && RemoteIndustry.Current.OreDock(home,1004)) return false;
                if(load<=0 || !MatrixBuffers.DryTitanium(player) ||
                    MatrixBuffers.ReceiverStock(home.factory,1004)>0 ||
                    RemoteIndustry.Current.Site(1004).Miner<=0) return false;
                // TitaniumShortfall already deducts physical ore in the bag. A split
                // lot that cannot serve every paid line may need its net balance.
                int carriedOre=player.package.GetItemCount(1004);
                if (carriedOre>=6*ResearchSupply.DeliveryBatch ||
                    carriedOre>=6 && !history.TechUnlocked(1605)) return false;
                load=Math.Min(load,RemoteProcurement.CargoRoom(player,1004));
            }
            // A crowded bag shortens the large load, not the ordinary one.
            int usual=Math.Min(gap,CompanionOre.ShipmentLimit(1004));
            if (load>usual) load=Math.Max(usual,Math.Min(load,RemoteProcurement.CargoRoom(player,1004)-4*LDB.items.Select(1004).StackSize));
            if (load<=0 || RemoteProcurement.CargoRoom(player,1004)<load) return false;
            try
            {
                expedition=restock ? new RemoteProject(1004,load,load,known ?? KnownSources(),UnityEngine.Vector3.zero,0,true) :
                    RemoteProcurement.Start(1004,load,known ?? KnownSources(),load);
                if (expedition==null) return false;
                if(load>gap) AutoBuilder.LogisticsBench.Note("yellow flight study="+gap+" kit="+(load-gap));
                yellowFreight=expedition;
                titaniumBefore=player.package.GetItemCount(1004);
                BindShipment();
                matrixFreight=true;
                Status="성간 물류 연구용 티타늄 광석 추가 수송 · "+load;
                return true;
            }
            catch (LocalSupplyNeeded) { return false; }
            catch (ProductionSiteUnavailable) { return false; }
        }

        private long nextColonyCheck;
        private bool AssignColonyMill(SurfaceOutlet[] known)
        {
            var industry=RemoteIndustry.Current;
            if(!physicalLayerOnly || industry==null || !Scaling && !industry.HasMillRequest && !history.logisticShipWarpDrive && !industry.CanExchange ||
                GameMain.gameTick<nextColonyCheck || expedition!=null || expansion.Job!=null && !CanDispatchBench() ||
                currentBatch!=null || chain!=null || labBuilder!=null || fetchingResearchStock ||
                research!=null && (!research.CanPauseForDelivery || research.HasCommittedConstruction ||
                    research.CarryingLabCargo)) return false;
            nextColonyCheck=GameMain.gameTick+600;
            expedition=Scaling ? StartRoute(foreignOreDemand,known,true) :
                industry.NextWarp(home,foreignOreDemand) ?? industry.NextEnergy(home,known) ?? industry.NextMill(home,known);
            if(expedition==null) return false;
            Status=expedition is WarpSupply || expedition is EnergyRoute ? expedition.Status : "본거지 부지 부족 · 개척 행성에 연구·발사 원료 공장 증설";
            return true;
        }

        private bool ReviewStudyShipment(long tick)
        {
            if (!studyStalled || !AutomationActor.IsCompanion || tick<nextShipmentCheck || active==null ||
                !active.IsLabTech || history.currentTech!=active.ID || active.Items==null || currentBatch!=null ||
                chain!=null || expedition!=null || expansion.Job!=null || labBuilder!=null || fetchingResearchStock ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                    research.PreparingResearchFactory || research.HasCommittedConstruction) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            if (matrixFallback.Count==0 && fundedStudyLots.Count==0 && !shipments.Tried(lineItem)) return false;
            nextShipmentCheck=tick+1800;
            foreach (int id in ResearchSupply.DeliveryOrder(active.Items,active.ItemPoints,StoredMatrixPoints))
            {
                if (!matrixFallback.Contains(id) && !shipments.Tried(id) && !fundedStudyLots.Contains(id)) continue;
                if (StoredMatrixPoints(id)>=3600 || MatrixBuffers.Supplying(player,active.ID,id,tick) ||
                    MatrixBuffers.HasMatrixLab(player,id)) continue;
                double requested;
                // A real stock change restores throughput as well as the right to retry.
                // Preserve any limit learned from the actual site. CarriedStudyLot
                // sizes all stages to the paid machines and one matrix lab.
                if (!matrixRateLimits.TryGetValue(id,out requested))
                {
                    int slot=Array.IndexOf(active.Items,id);
                    requested=ResearchSupply.ExtraMatrixRate(active.ItemPoints[slot],history.techSpeed,1,0);
                }
                if (!TryCarryStudyInputs(id,requested,true)) continue;
                UnityEngine.Debug.Log("DSP Layout Planner site search: study receipt tech="+active.ID+
                    " item="+id+" units="+chain.LotSize+" tick="+tick);
                return true;
            }
            return false;
        }

        private bool CommissioningGravity()
        {
            return Scaling && firstGravityOrder>=0 && WorkingStudy(1523) &&
                history.TechUnlocked(1705) &&
                RemoteIndustry.Current.Standing(home,1120).Any();
        }

        private void RecordMatrixReceipt(int color,double delivered)
        {
            double prior;
            commissionedTiers.TryGetValue(color,out prior);
            commissionedTiers[color]=prior+delivered;
            if (color==6005)
            {
                greenOpening=0;
                RemoteIndustry.Current.GreenReceipt=commissionedTiers[color];
                nextGasReview=nextTierSurvey=nextOreBranch=GameMain.gameTick;
                if (prior==0) nextCollector=GameMain.gameTick;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: terminal receipt color="+color+
                " rate="+delivered+" tick="+GameMain.gameTick);
        }

        private bool TryCarryStudyInputs(int part, double requested, bool review=false)
        {
            if (part==6005 && CommissioningGravity()) return false;
            if (!AutomationActor.IsCompanion || active == null || active.Items == null ||
                !active.Items.Contains(part) || ResearchDone(active) || !review && fundedStudyLots.Contains(part) ||
                chain != null || !review && research != null || !history.ItemUnlocked(2101)) return false;
            var item = LDB.items.Select(part);
            var recipe = item == null ? null : item.maincraft;
            if (recipe == null || item.IsFluid || !history.RecipeUnlocked(recipe.ID)) return false;
            long need = MissingItems(active, part) - (active.IsLabTech ? ResearchStock(part) : Collectable(part));
            if (need <= 0) return false;
            if (active.IsLabTech && (recipe.Type != ERecipeType.Research || MatrixSupply(part, KnownSources()) > 0)) return false;
            long maximum = Math.Min(need, active.IsLabTech ? ResearchSupply.DeliveryBatch : item.StackSize);
            // The same failed port must not be selected again for this order.
            // Do not spend equipment on a token quantity when the bill is large.
            ProductionChain lot;
            try { lot = ProductionChain.CarriedStudyLot(recipe, part, Math.Max(1, requested), KnownSources(), maximum); }
            catch (ProductionSiteUnavailable) { return false; }
            if (lot.LotSize < Math.Min(8L, maximum) || !lot.UsesStockedInput() || !lot.ClaimStudyShipment(shipments))
            {
                lot.Dispose();
                return false;
            }
            if (research!=null) { research.Dispose(); research=null; }
            lot.StudyTech = active.ID;
            lot.StudyStartHashes = history.TechState(active.ID).hashUploaded;
            lot.StudyDemand = need;
            chain = lot;
            lineRate = lot.PlannedRate;
            lineItem = part;
            optionalMatrix = active.IsLabTech ? part : 0;
            siteReview.Clear();
            Status = item.name + (review ? " 입고 재확인 · " : " 투입 경로 재설계 · ") + lot.LotSize + "개 자동 생산 준비 중";
            return true;
        }

        private void RetryStudyConstruction(ProductionSiteUnavailable error)
        {
            if (Phase != null)
            {
                // Give a paid job its progress window. Once overdue, release the
                // failing controller. ConstructionRecovery still owns its receipts.
                if (!Phase.Capture(error,lineItem) && (chain!=null && chain.HasCommittedConstruction ||
                    research!=null && research.HasCommittedConstruction) && !Phase.Stuck(error,lineItem))
                { Status=error.Message; return; }
            }
            // Cargo already received is a valid finite input even if a continuous
            // belt cannot be laid. Keep installed facilities and withdraw only
            // the uncommitted plan. TryCarryStudyInputs books a single attempt.
            if (AutomationActor.IsCompanion && chain!=null && !chain.IsCarriedStudyLot &&
                !chain.HasCommittedConstruction && research==null && active!=null &&
                importedMatrixBatches.Contains(lineItem) && !fundedStudyLots.Contains(lineItem) &&
                (error is BoxRouteUnavailable || error is OutletRouteUnavailable ||
                    NeedsImportedMatrixLine(lineItem,KnownSources())))
            {
                chain.Dispose();
                chain=null;
                if (TryCarryStudyInputs(lineItem,lineRate)) return;
            }
            bool leaving = TryLeaveStudyPocket(error);
            bool assigned = !leaving && FindStudySupplyWork();
            if (research != null) { research.Dispose(); research = null; }
            if (chain != null) { chain.Dispose(); chain = null; }
            optionalMatrix = 0;
            long now = GameMain.gameTick;
            if (AutomationActor.IsCompanion && !leaving && !assigned)
            {
                if(PlayerQueue && active!=null && active.Items!=null && active.Items.Contains(lineItem) &&
                    (error.UnroutedInputs!=null && error.UnroutedInputs.Length>0 ||
                     error.Diagnostic!=null && error.Diagnostic.Missing.Length>0))
                {
                    int missing=error.UnroutedInputs!=null && error.UnroutedInputs.Length>0 ?
                        error.UnroutedInputs[0] : error.Diagnostic.Missing[0];
                    WaitForInput(missing>0 ? missing : lineItem,KnownSources());
                    return;
                }
                siteReview.Failed(now, player.factory, player.position, active.ID, lineItem,
                    history.recipeUnlocked.Count, NextStudyHasBatch(active, true, Collectable), error.Message);
                nextTick = now + 60;
                Status = siteReview.Message(active.name, now);
                return;
            }
            siteReview.Clear();
            nextTick = now + (AutomationActor.IsCompanion ? 6 : 600);
            Status = leaving ? "연구 자재 확보 · 좁은 통로 우회 중" : active.name + " 연구 자재 공장 부지 재검토 · " + error.Message +
                (assigned ? "\n" + expansion.Status : "\n연구 재고·공급 및 건설 부지를 다시 확인합니다.");
        }

        private bool TryLeaveStudyPocket(ProductionSiteUnavailable cause)
        {
            if (Phase != null && (cause.Diagnostic == null ? !(cause is UnreachableWorksite) :
                cause.Diagnostic.Reason != P.Failure.NoAccess)) return false;
            if (!AutomationActor.IsCompanion || player.factory != home.factory || !AutoBuilder.CanStartSurfaceOrder(player) ||
                exitWalk != null || launch != null || labBuilder != null || expedition != null) return false;
            long now = GameMain.gameTick;
            if (firstSiteFailure == 0 || (lastSiteFailure - player.position).sqrMagnitude > 6.25f)
            {
                lastSiteFailure = player.position;
                firstSiteFailure = now;
                return false;
            }
            if (now < nextExitCheck || now - firstSiteFailure < 600) return false;
            nextExitCheck = now + 1800;
            var path = SurfaceGround.Map(home, player.position).LeavePocket();
            // A short corridor may have a 10 m walking exit and still be
            // entirely cut off from every valid factory site. Only try a paid
            // local hop after repeated access failures, never for a bad bill.
            if (path == null && cause is UnreachableWorksite && now >= nextExitFlight)
            {
                path = SurfaceGround.StudyEscapeFlight(player, exitSweep++);
                nextExitFlight = now + (path == null ? 3600 : 7200);
            }
            if (path == null) return false;
            exitWalk = SurfaceWalk.LeaveOverlap(player, path);
            return true;
        }

        private bool FindStudySupplyWork()
        {
            var sources = KnownSources();
            var kit = new HashSet<int>();
            if (research != null) research.AddUnfundedConstruction(kit);
            if (chain != null) chain.AddUnfundedConstruction(kit);
            int product = 0;
            double rate = 0;
            double longest = -1;
            for (int i = 0; active.Items != null && i < active.Items.Length; i++)
            {
                int item = active.Items[i];
                long missing = MissingItems(active, item) - (active.IsLabTech ? ResearchStock(item) : Collectable(item));
                if (missing <= 0) continue;
                double supplied = active.IsLabTech ? MatrixSupply(item, sources) : FactoryExpansion.Available(item, sources, player.factory);
                double wait = supplied > 0 ? missing / supplied : double.PositiveInfinity;
                if (wait <= longest) continue;
                longest = wait;
                product = item;
                rate = active.IsLabTech ? ResearchSupply.ExtraMatrixRate(active.ItemPoints[i], history.techSpeed,
                    Math.Max(1, Researchers(active)), supplied) : 1;
            }
            if (Phase != null && Phase.BlockedInput>0 && expansion.Job==null &&
                expansion.NextForResearchShortfall(active.ID,sources,Phase.BlockedInput,Math.Max(1,rate),kit)) return true;
            if (AutoBuilder.QuoteMecha(active,player,history)) return false;
            return expansion.NextResearchPart(active, sources, item => Math.Max(0, MissingItems(active, item) - Collectable(item))) ||
                expansion.NextForResearchShortfall(active.ID, sources, product, Math.Max(1, rate), kit);
        }

        // The first receipt provides a new site near power and the cube output.
        // Waiting for all renewed lots to finish would starve their own consumer.
        private void PlanFirstBatchLab()
        {
            if(!AutomationActor.IsCompanion || lab!=null || labBuilder!=null || active==null ||
                !active.IsLabTech || history.currentTech!=active.ID || GameMain.gameTick<nextParallelLabSurvey ||
                research!=null && (!research.CanPauseForDelivery || research.HasCommittedConstruction) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return;
            var sources=KnownSources();
            bool build=FirstLabNeeded(sources);
            nextParallelLabSurvey=GameMain.gameTick+3600;
            labBuilder=PlanIdleLabPower(sources);
            if(build && labBuilder==null && (player.package.GetItemCount(2901)>0 ||
                MallStock.CollectableCount(player.factory,2901)>0))
                labBuilder=ResearchLab.Plan(player,active,sources,out plannedLab);
        }

        private long nextFirstLab;
        private bool FirstLabNeeded(SurfaceOutlet[] known)
        {
            return active.IsLabTech && lab == null && (!attemptedLabBuild || GameMain.gameTick >= nextParallelLabSurvey) && active.Items != null &&
                ResearchLab.FindUnpoweredStandalone(player, active) == null &&
                active.Items.Any(item => MissingItems(active, item) > ResearchSupply.DeliveryBatch ||
                    known.Any(o => o.ItemId == item && o.SelfFed && o.PerMinute > 0) || MallStock.Supplied(player.factory).Any(b => b.Item == item));
        }

        private AutoBuilder PlanFundedLab(SurfaceOutlet[] sources, long remaining)
        {
            var system = player.factory.factorySystem;
            double workers = history.autoManageLabItems && AutoBuilder.MechaCanStudy(player,active,1) ? 1 : 0;
            for (int i = 1; i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id == i && unit.researchMode && unit.techId == active.ID && unit.replicating)
                    workers += FactorySurvey.NetworkFraction(player.factory.powerSystem,unit.pcId,unit.entityId);
            }
            if (Scaling && active.Items.Any(id=>watches.ContainsKey(id)) &&
                active.Items.Any(id=>MissingItems(active,id)>ResearchStock(id))) return null;
            var order=lab.PlanFromStock(player,active,sources,remaining,workers,out plannedLab);
            if (order!=null) order.AsQuoted=true;
            return order;
        }

        private void WakeStudyInlets(int item)
        {
            bool removed=false;
            foreach (var key in nextLabInletSurvey.Keys.Where(k=>k.Item2==item).ToArray())
                removed|=nextLabInletSurvey.Remove(key);
            if (deferredStudyRoute!=null && deferredStudyRoute.Item1.Item2==item) { deferredStudyRoute=null; removed=true; }
            if(removed) nextStudyRow=0;
            if (item>=6001 && item<=6005) nextParallelLabSurvey=nextBackgroundSurvey=0;
        }

        private bool StudyLinkSpace()
        {
            return expansion.Job==null || expansion.Chain!=null;
        }

        private long studyRoutesAt;
        private IEnumerator<AutoBuilder> studyRoutes;
        private AutoBuilder.StudyReceipt studyReceipt;
        private Tuple<Tuple<int,int>,int> deferredStudyRoute;
        // A belt waits for ground that a started factory holds: hand refills rest until then.
        private long builderUntil;
        private bool BuilderFirst(long tick)
        {
            return tick<builderUntil && deferredStudyRoute!=null && expansion.Chain!=null &&
                (deferredStudyRoute.Item1.Item2<6001 || deferredStudyRoute.Item1.Item2>6006);
        }

        private IEnumerator<AutoBuilder> SurveyStudyLink(Tuple<int,int> key,IEnumerable<AutoBuilder> routes)
        {
            foreach (var link in routes)
            {
                if (link==null) { yield return null; continue; }
                nextLabInletSurvey[key]=GameMain.gameTick+36000;
                bool held=expansion.Chain!=null && !expansion.Chain.LeavesRoomFor(link);
                if (!StudyLinkSpace() || chain!=null && !chain.LeavesRoomFor(link) || held)
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: study deferred tick="+GameMain.gameTick+" reason=reserved footprint");
                    link.Dispose();
                    if (held && (key.Item2<6001 || key.Item2>6006) && GameMain.gameTick>=builderUntil+25200)
                    {
                        builderUntil=GameMain.gameTick+10800;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: builder first tick="+GameMain.gameTick+" item="+key.Item2);
                    }
                    deferredStudyRoute=Tuple.Create(key,player.factory.entityCursor);
                    yield break;
                }
                yield return link;
            }
            // A paused search may outlive its original retry time.
            nextLabInletSurvey[key]=GameMain.gameTick+(key.Item2==6001 || key.Item2==6002 ? 216000 : 36000);
        }
        private long nextStudyRow;
        private bool studySweep;
        // Each search takes a quarter of a second. A sweep asks one tower and cube per second, and no
        // other order may slip in before the last one has answered.
        private bool HoldForSweep()
        {
            return studySweep && GameMain.gameTick<nextStudyRow && AutoBuilder.CanStartSurfaceOrder(player);
        }
        private readonly Dictionary<Tuple<int,int>,int> dryLooks=new Dictionary<Tuple<int,int>,int>();
        private long nextDryLook;
        // A belt that has run dry still counts as an inlet. Ask the floors: one that holds every other
        // cube of the running study and lacks this one is not supplied, whatever leads to it.
        private static bool FloorLacks(FactorySystem sys,int tower,int item,TechProto study)
        {
            foreach(var floor in LabStack.Members(sys,tower))
            {
                if(!floor.researchMode || floor.matrixServed==null || floor.matrixServed[item-6001]>=3600) continue;
                bool rest=true;
                foreach(int other in study.Items)
                    if(other!=item && other>=6001 && other<=6006 && floor.matrixServed[other-6001]<3600) rest=false;
                if(rest) return true;
            }
            return false;
        }
        // One look a minute, two dry ones more than wet ones. Then the next tower that stands for a cube
        // of which a chest holds plenty.
        private Tuple<int,int> ThirstyTower(long now)
        {
            if(active==null || !active.IsLabTech || active.Items==null) { dryLooks.Clear(); return null; }
            var f=player.factory;
            var sys=f.factorySystem;
            if(now>=nextDryLook)
            {
                nextDryLook=now+3600;
                for(int i=1;i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    if(lab.id!=i || !lab.researchMode || FactoryStock.Generation(f,lab.entityId)<=0 ||
                        LabStack.BaseEntity(f,lab.entityId)!=lab.entityId) continue;
                    foreach(int item in active.Items)
                    {
                        if(item<6001 || item>6005) continue;
                        var look=Tuple.Create(lab.entityId,item);
                        int dry;
                        dryLooks.TryGetValue(look,out dry);
                        dry=FloorLacks(sys,i,item,active) ? Math.Min(4,dry+1) : dry-1;
                        if(dry>0) dryLooks[look]=dry; else dryLooks.Remove(look);
                    }
                }
            }
            if(dryLooks.Count==0) return null;
            MallStock.Box[] boxes=null;
            foreach(var pair in dryLooks.Where(p=>p.Value>=2).OrderByDescending(p=>p.Value).ThenBy(p=>p.Key.Item1).ToArray())
            {
                var key=pair.Key;
                long until;
                if(nextLabInletSurvey.TryGetValue(key,out until) && now<until || !active.Items.Contains(key.Item2)) continue;
                if(boxes==null) boxes=MallStock.In(f);
                var full=boxes.Where(b=>b.Item==key.Item2 && b.Stocked(f,200)).ToArray();
                if(full.Length==0) continue;
                var tower=ResearchLab.Find(player,key.Item1);
                if(tower==null || !tower.Working()) continue;
                // With a shared chest the later colours reach the tower through that chest.
                int inlet=key.Item2>=6003 && tower.SharedDepot() ? tower.StorageEntity : tower.Entity;
                if(MatrixBuffers.FedBox(f,inlet,key.Item2,2,inlet==tower.Entity)) continue;
                nextLabInletSurvey[key]=now+36000;
                UnityEngine.Debug.Log("DSP Layout Planner site search: tower waits tick="+now+" lab="+key.Item1+" item="+key.Item2+
                    " looks="+pair.Value+" fed="+MatrixBuffers.FedBox(f,inlet,key.Item2,1,inlet==tower.Entity)+
                    " chests="+string.Join(",",full.Select(b=>b.Entity+"/"+b.Exports).ToArray()));
                return key;
            }
            return null;
        }
        private IEnumerable<AutoBuilder> ThirstyRoutes(Tuple<int,int> key,SurfaceOutlet[] known)
        {
            return new SurfaceSupply(home,history) { FullOnly=true }.StudyRoutes(ResearchLab.Find(player,key.Item1),key.Item2,known,0);
        }

        private AutoBuilder StudyRow(SurfaceOutlet[] known)
        {
            long now=GameMain.gameTick;
            if (studyRoutes!=null || now<nextStudyRow || !StudyLinkSpace()) return null;
            studySweep=false;
            if (!Scaling || !physicalLayerOnly || !AutomationActor.IsCompanion ||
                !history.TechUnlocked(1111) || history.TechUnlocked(1605) && (active==null || !active.IsLabTech) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return null;
            nextStudyRow=now+3600;
            var f=player.factory;
            var sys=f.factorySystem;
            // A successfully routed cube belt can be blocked by an unpaid
            // plan. Requote once construction has changed the ground.
            if (deferredStudyRoute!=null)
            {
                long until;
                var key=deferredStudyRoute.Item1;
                if (!nextLabInletSurvey.TryGetValue(key,out until) || now>=until) deferredStudyRoute=null;
                else if (chain==null && expansion.Job==null ||
                    f.entityCursor!=deferredStudyRoute.Item2 && now>=until-32400)
                {
                    nextLabInletSurvey.Remove(key);
                    deferredStudyRoute=null;
                }
            }
            bool opening=!history.TechUnlocked(1605);
            var boxes=MallStock.In(f);
            var colors=new[]{6003,6004,6005,6002,6001}.Where(id=>(id<6003 ? opening :
                opening || active.Items.Contains(id) && PaidTier(id)<=0) &&
                boxes.Any(b=>b.Item==id && (b.Exports==0 || b.Stocked(f,200)) && FactoryStock.Generation(f,b.Entity)>0)).ToArray();
            var starved=opening ? MatrixBuffers.StarvedLabs(player) : new List<KeyValuePair<int,int>>();
            if (chain==null && expansion.Chain==null && expansion.Job==null)
            foreach (var need in starved)
            {
                var key=Tuple.Create(need.Key,need.Value);
                long next;
                if (nextLabInletSurvey.TryGetValue(key,out next) && now<next) continue;
                var at=f.entityPool[need.Key].pos;
                var tails=known.Where(o=>o.ItemId==need.Value && !o.Finite && o.SelfFed &&
                        FactoryStock.Generation(f,o.EntityId)>0 && FactoryStock.PickupLoad(f,o.EntityId)==0 &&
                        FactoryStock.Available(f,o) && o.HasCargo(f))
                    .OrderBy(o=>(o.Position-at).sqrMagnitude).Take(6).ToArray();
                if (tails.Length==0) continue;
                nextLabInletSurvey[key]=now+36000;
                studyRoutesAt=now;
                UnityEngine.Debug.Log("DSP Layout Planner site search: red lab waits tick="+now+" base="+need.Key+" item="+need.Value+
                    " tails="+string.Join(",",tails.Select(o=>o.EntityId+"@"+o.PerMinute.ToString("F0")).ToArray()));
                studyRoutes=SurveyStudyLink(key,new SurfaceSupply(home,history,tails).FeedRoutes(null,need.Value,
                    known.Concat(tails).Distinct().ToArray(),0,null,null,null,need.Key));
                studySweep=true;
                return null;
            }
            var thirsty=ThirstyTower(now);
            if (thirsty!=null)
            {
                studyRoutesAt=now;
                studyRoutes=SurveyStudyLink(thirsty,ThirstyRoutes(thirsty,known));
                studySweep=true;
                return null;
            }
            // A pause of a paid chain is for belts only.
            bool between=chain==null && expansion.Chain==null;
            if (between && opening && starved.Count==0 && !colors.Contains(6003) && boxes.Any(b=>b.Item==6002 && b.Exports>0 && FactoryStock.Generation(f,b.Entity)>0))
            {
                var extra=ResearchLab.RaiseMatrix(player,known,18,8);
                if (extra!=null) return extra;
            }
            if (!opening && colors.Length==0 && StationSupply.HasOwnedHub(home)) return null;
            var readers=Enumerable.Range(1,sys.labCursor-1).Select(i=>sys.labPool[i])
                .Where(l=>l.id>0 && l.researchMode && FactoryStock.Generation(f,l.entityId)>0 &&
                    LabStack.BaseEntity(f,l.entityId)==l.entityId)
                .Select(l=>ResearchLab.Find(player,l.entityId)).Where(r=>r!=null && r.Working())
                .OrderByDescending(r=>r.FeedRate(6001)>0).ToArray();
            foreach (int item in colors)
            foreach (var r in readers.OrderByDescending(x=>item>=6003 && x.SharedDepot()))
            {
                bool fed=MatrixBuffers.FedBox(f,r.Entity,item,1,true);
                // A starter refinery pair feeds only 15 Red/min. If it is
                // serving a tower, admit one more independent Red stream.
                bool second=item==6002 && fed && readers.Length==1 && !MatrixBuffers.FedBox(f,r.Entity,item,2,true) &&
                    LabStack.Members(sys,f.entityPool[r.Entity].labId).Count()>=3;
                if (fed && !second) continue;
                bool depot=item>=6003 && r.SharedDepot();
                if (depot && r.DepotInlet(item)) continue;
                var key=Tuple.Create(depot ? r.StorageEntity : r.Entity,item);
                long next;
                if (nextLabInletSurvey.TryGetValue(key,out next) && now<next) continue;
                nextLabInletSurvey[key]=now+36000;
                long demand=0;
                if (technologies!=null)
                    foreach (var tech in technologies.Where(t=>t.IsLabTech && t.Items.Contains(item) && !ResearchDone(t)).Take(4))
                        demand+=MissingItems(tech,item);
                if (item==6003 && opening) demand=Math.Max(demand,OpeningYellowDebt());
                if (active!=null && active.Items.Contains(item)) demand=Math.Max(demand,MissingItems(active,item));
                studyRoutesAt=GameMain.gameTick;
                studyRoutes=SurveyStudyLink(key,new SurfaceSupply(home,history).StudyRoutes(r,item,known,demand));
                studySweep=true;
                return null;
            }
            if (opening || !StationSupply.HasOwnedHub(home))
            foreach (var input in MatrixBuffers.DomesticInputs(player))
            {
                var key=Tuple.Create(input.Box.id,input.Item);
                long next;
                if (nextLabInletSurvey.TryGetValue(key,out next) && now<next) continue;
                var tails=known.Concat(input.Upstream==null ? new SurfaceOutlet[0] : new[]{input.Upstream})
                    .Where(o=>o.ItemId==input.Item && !o.Finite && (o.SelfFed || o==input.Upstream) &&
                        FactoryStock.Generation(f,o.EntityId)>0 && FactoryStock.LoadBeside(f,o.EntityId,input.Box.id)==0 &&
                        FactoryStock.Available(f,o)).Distinct().ToArray();
                if (tails.Length==0 && !boxes.Any(b=>input.CanDraw(f,b))) continue;
                nextLabInletSurvey[key]=now+36000;
                studyRoutesAt=GameMain.gameTick;
                studyRoutes=SurveyStudyLink(key,new SurfaceSupply(home,history,tails).StudyRoutes(null,input.Item,
                    known.Concat(tails).Distinct().ToArray(),0,input));
                studySweep=true;
                return null;
            }
            if (between && opening && history.TechUnlocked(3701) && ResearchStock(6002)>=120)
                return ResearchLab.RaiseMatrix(player,known,0,4);
            return null;
        }

        private AutoBuilder PlanExistingLab(SurfaceOutlet[] known)
        {
            plannedLab = null;
            var row=StudyRow(known);
            if (row!=null) return row;
            if (studySweep) return null;
            if (Scaling && lab!=null && lab.Working() && (active.Items.Contains(6002) && lab.FeedRate(6002)<=0 ||
                active.Items.Contains(6003) && CampaignStudy(active.ID) && !history.TechUnlocked(1142) &&
                active.Items.Any(id=>lab.FeedRate(id)<=0)))
            {
                var link=PlanMissingInlet(lab,known);
                if (link!=null) return link;
            }
            bool redirect = (research == null || research.CanPauseForDelivery) && AutoBuilder.CanStartSurfaceOrder(player);
            var candidates = ResearchLab.WaitingLabs(player,active,true, c => c.StorageEntity == 0 ||
                redirect && (lab == null || lab.Entity != c.Entity) &&
                ResearchSupply.FundedHashes(active.ItemPoints, i => c.Points(active.Items[i]) + 3600L *
                    (player.package.GetItemCount(active.Items[i]) + MallStock.CollectableOutside(player.factory,active.Items[i],c.StorageEntity))) > 0)
                .ToArray();
            if (candidates.Length == 0) return PlanIdleLabPower(known);
            ResearchLab target;
            var arm = ResearchLab.PlanStarvedInput(player, active, known, candidates, out target);
            if (arm != null) return arm;
            foreach (var existing in candidates.Where(c => c.StorageEntity == 0))
            {
                var line = PlanMissingInlet(existing,known);
                if (line != null) return line;
            }
            var waiting = candidates.FirstOrDefault(c => c.StorageEntity > 0);
            if (waiting == null) return null;
            // The existing depot has a functioning input arm. Redirect the courier
            // only at a safe boundary, when it can actually fund a batch there.
            if (lab!=null && lab.DirectStudy(active.ID) && lab.ReadyFor(active.ID)) return null;
            lab = waiting;
            if (research != null) research.UseResearchLab(lab);
            return null;
        }

        private AutoBuilder PlanIdleLabPower(SurfaceOutlet[] known)
        {
            var target = ResearchLab.FindUnpoweredStandalone(player, active);
            if (target == null || !active.Items.All(id => player.package.GetItemCount(id) > 0 || ResearchStock(id) > 0 || MatrixSupply(id, known) > 0)) return null;
            UnityEngine.Vector3 stand;
            float distance;
            if (!SurfaceGround.TryApproach(home, player.position, target.StoragePosition, 6, out stand, out distance)) return null;
            var power = new SurfacePower(home, history, stockedStudy: true);
            var parts = power.PlanRepair(target.Entity, stand, player.mecha.buildArea - 2f);
            if (parts == null || parts.Length == 0) return null;
            return new AutoBuilder(parts, stand, "기존 연구소 전력 연결", known, 1) { StockedStudyPower = true };
        }

        private AutoBuilder PlanMissingInlet(ResearchLab target, SurfaceOutlet[] known)
        {
            SurfaceSupply supply = null;
            foreach (int i in Enumerable.Range(0,active.Items.Length).OrderBy(k=>Scaling && active.Items[k]==6002 ? 0 : 1))
            {
                int item = active.Items[i];
                long next;
                var key = Tuple.Create(target.Entity, item);
                if (nextLabInletSurvey.TryGetValue(key, out next) && GameMain.gameTick < next || target.LiveStudyInlet(item) ||
                    item>=6003 && target.StorageEntity>0 &&
                        nextLabInletSurvey.TryGetValue(Tuple.Create(target.StorageEntity,item),out next) && GameMain.gameTick<next ||
                    !known.Any(o => o.ItemId == item && o.SelfFed && o.PerMinute > 0) &&
                    !MallStock.In(player.factory).Any(box => box.Item == item &&
                        (box.SpareExport(FactoryStock.RefillRate(player.factory, box.Entity)) > 0 ||
                         ResearchLab.StoredStudySaving(player.factory,box) > 0))) continue;
                nextLabInletSurvey[key] = GameMain.gameTick + 3600;
                if (supply == null) supply = new SurfaceSupply(player.planetData, history, known.Where(o => o.SelfFed).ToArray());
                double demand = ResearchSupply.ExtraMatrixRate(active.ItemPoints[i], history.techSpeed, 1, 0);
                var link = supply.PlanResearchInlet(target, item, demand, known);
                if (link != null) { plannedLab = null; return link; }
            }
            return null;
        }

        private IEnumerable<int> StudyParents(TechProto tech)
        {
            var parents=(tech.PreTechs ?? new int[0]).Concat(tech.PreTechsImplicit ?? new int[0]);
            return Phase!=null && !history.TechUnlocked(1605) && Phase.Early.Contains(tech.ID) ?
                parents.Concat(Phase.Gates(tech.ID)).Distinct() : parents;
        }

        private TechProto SupplyPrerequisite(TechProto tech, HashSet<int> visited)
        {
            if (!visited.Add(tech.ID)) return null;
            foreach (int id in StudyParents(tech))
            {
                var required = LDB.techs.Select(id);
                if (required != null && !ResearchDone(required)) return SupplyPrerequisite(required, visited) ?? required;
            }
            if (AutomationActor.IsCompanion && tech.ID == DysonForecast.MissionTech && !HasDysonPower() &&
                NeedPhotons() && !CanStartScienceLaunch())
            {
                foreach (int id in new[] { 1522, DysonForecast.StressTech })
                {
                    var unlock = LDB.techs.Select(id);
                    if (unlock != null && !ResearchDone(unlock) && !visited.Contains(id))
                        return SupplyPrerequisite(unlock, visited) ?? unlock;
                }
            }
            if (!tech.IsLabTech)
            {
                if (history.techQueueLength==0 || automaticStudy==tech.ID)
                    foreach (var input in ComponentStudyGates(tech))
                        if (!visited.Contains(input.ID)) return SupplyPrerequisite(input,visited) ?? input;
                return null;
            }
            if (tech.Items == null) return null;
            foreach (int item in tech.Items)
            {
                if (Array.IndexOf(LabComponent.matrixIds, item) < 0 ||
                    MissingItems(tech, item) <= Collectable(item)) continue;
                if (industryGate != null && item == industryGate.Item && player.package.GetItemCount(item) + Collectable(item) == 0 &&
                    (history.techQueueLength == 0 || automaticStudy == tech.ID))
                    foreach (int id in industryGate.Research)
                    {
                        var input = LDB.techs.Select(id);
                        if (input != null && input != tech && !ResearchDone(input) && !visited.Contains(id))
                            return SupplyPrerequisite(input,visited) ?? input;
                    }
                var material = LDB.items.Select(item);
                if (material == null || material.recipes == null || material.recipes.Any(r => history.RecipeUnlocked(r.ID))) continue;
                var required = material.recipes.Where(r => r.Type == ERecipeType.Research && r.preTech != null)
                    .Select(r => r.preTech).FirstOrDefault(t => t.ID != tech.ID && !ResearchDone(t));
                if (required != null) return SupplyPrerequisite(required, visited) ?? required;
            }
            return null;
        }

        private void OrderStudy(TechProto tech, List<TechProto> queue, HashSet<int> seen)
        {
            if (tech == null || ResearchDone(tech) || !seen.Add(tech.ID)) return;
            foreach (int id in StudyParents(tech))
                OrderStudy(LDB.techs.Select(id), queue, seen);
            if (!tech.IsLabTech)
                foreach(var input in ComponentStudyGates(tech)) OrderStudy(input,queue,seen);
            foreach (int item in tech.Items ?? new int[0])
            {
                if (industryGate != null && item == industryGate.Item && MissingItems(tech,item) > Collectable(item))
                    foreach (int id in industryGate.Research) OrderStudy(LDB.techs.Select(id),queue,seen);
                var r = LDB.items.Select(item).maincraft;
                if (tech.IsLabTech && r != null && !history.RecipeUnlocked(r.ID))
                    OrderStudy(r.preTech, queue, seen);
                if (r != null && r.Type == ERecipeType.Research)
                    foreach (int equipment in ScienceEquipment)
                        if (!history.ItemUnlocked(equipment))
                        {
                            var kit = LDB.items.Select(equipment).maincraft;
                            if (kit != null) OrderStudy(kit.preTech, queue, seen);
                        }
            }
            queue.Add(tech);
        }

        private static bool ImprovesResearchSpeed(TechProto tech)
        {
            if (tech == null || tech.UnlockFunctions == null) return false;
            int index = Array.IndexOf(tech.UnlockFunctions, 22);
            return index >= 0 && tech.UnlockValues[index] >= 1;
        }

        private void ResetStudyPlanning()
        {
            siteReview.Clear();
            firstSiteFailure = nextExitCheck = 0;
            studyProgress.Stalled(0,0,GameMain.gameTick);
            studyStalled = false;
            suspendedForStudy=0;
            nextUrgentStudy=0;
            nextStudyStockCheck = stalledStudyWindow = 0;
            expansion.MatrixExpansion.Clear(); expansion.Continuous.Clear(); budgetTick=-1;
            MatrixStatus = null;
            matrixFallback.Clear();
            depotAttempts.Clear();
            studyFreightTried.Clear();
            sizedMatrices.Clear();
            importedMatrixBatches.Clear();
            fundedStudyLots.Clear();
            shipments.Clear();
            nextShipmentCheck=0;
            currentBatch = null;
            matrixRateLimits.Clear();
            labSurveyed = attemptedLabBuild = false;
            lastRunningResearchers = 0;
            // Physical inlet refusals survive a change of topic.
            nextBackgroundSurvey = nextDeliveryCheck = nextPassingPickup = retryResearchRoute = 0;
            backgroundNote = null;
            fetchingResearchStock = false;
        }

        private bool FundedInBackground(TechProto tech, bool canDeliver = false)
        {
            if (tech.Items == null || tech.Items.Length == 0) return false;
            long remaining = DysonForecast.HashesRemaining(tech, history.TechState(tech.ID));
            if (history.autoManageLabItems && AutoBuilder.MechaCanStudy(player, tech, remaining)) return true;
            // Component research runs in Icarus alone. A powered matrix lab cannot
            // spend these items, even when both types of study use the same warehouse.
            if (!tech.IsLabTech)
                return canDeliver && player.mecha.coreEnergy > 0 &&
                    tech.Items.All(item => MissingItems(tech, item) <= Collectable(item));
            bool poweredLab = lab != null && lab.Working();
            bool warehouseDelivery = canDeliver && (player.mecha.coreEnergy > 0 || poweredLab);
            return tech.Items.All(item => {
                if (Array.IndexOf(LabComponent.matrixIds, item) < 0) return false;
                if (poweredLab && lab.FeedRate(item) > 0) return true;
                if (!history.autoManageLabItems && !warehouseDelivery) return false;
                long needed = MissingItems(tech, item);
                return history.autoManageLabItems && needed == 0 || warehouseDelivery && needed <= Collectable(item);
            });
        }

        private bool NextStudyHasBatch(TechProto tech, bool canDeliver, Func<int,long> reachable)
        {
            if (tech.Items == null || tech.Items.Length == 0 || tech.ItemPoints == null ||
                tech.ItemPoints.Length != tech.Items.Length || tech.ItemPoints.Any(cost => cost <= 0)) return false;
            long window = Math.Min(DysonForecast.HashesRemaining(tech, history.TechState(tech.ID)), 300L * Math.Max(1, history.techSpeed));
            if (window <= 0) return false;
            if ((canDeliver || history.autoManageLabItems) && AutoBuilder.MechaCanStudy(player, tech, window)) return true;
            bool powered = tech.IsLabTech && lab != null && lab.Working();
            if (powered && ResearchSupply.FundedHashes(tech.ItemPoints, i => lab.Points(tech.Items[i])) >= window) return true;
            if (!canDeliver) return false;
            // A worker must be able to pay every color. Points already uploaded to a
            // different researcher cannot complete this worker's first batch.
            Func<int,long> workerPoints=null,labPoints=null;
            Func<int,long> carried=i=>3600L*player.package.GetItemCount(tech.Items[i]);
            if(player.mecha.coreEnergy>0) workerPoints=i=>player.mecha.lab.itemPoints.GetCount(tech.Items[i])+carried(i);
            if(powered && lab.StorageEntity>0) labPoints=i=>lab.Points(tech.Items[i])+carried(i);
            Func<int,long> room=i=>ReactorFuel.Room(player.package,LDB.items.Select(tech.Items[i]))/tech.Items.Length;
            return ResearchSupply.CanShipWindow(window,tech.ItemPoints,workerPoints,labPoints,
                i=>3600L*Math.Min(Collectable(tech.Items[i]),room(i)),
                i=>3600L*Math.Min(reachable(tech.Items[i]),room(i)));
        }

        private TechProto[] StudiesWithFirstBatch(TechProto[] eligible, bool canDeliver)
        {
            var factory = player.factory;
            var checkedStock = new Dictionary<int,long>();
            SurfaceWalkMap map = null;
            Func<int,long> reachable = item => {
                long count;
                if (checkedStock.TryGetValue(item, out count)) return count;
                foreach (var box in MallStock.In(factory).Where(b => b.Item == item && (lab == null || lab.StorageEntity != b.Entity))
                    .OrderBy(b => (factory.entityPool[b.Entity].pos - player.position).sqrMagnitude))
                {
                    int held = box.PickupCount(factory);
                    if (held <= 0 || box.Exports > 0 && held < 12) continue;
                    var position = factory.entityPool[box.Entity].pos;
                    if ((position - player.position).sqrMagnitude > 64)
                    {
                    if (map == null) map = SurfaceGround.Survey(player.planetData,player.position);
                        if (SurfaceWalk.PickupPath(player,map,position) == null) continue;
                    }
                    count += held;
                    if (count >= ResearchSupply.DeliveryBatch) break;
                }
                return checkedStock[item] = count;
            };
            return eligible.Where(tech => NextStudyHasBatch(tech, canDeliver, reachable)).ToArray();
        }

        private TechProto FundedCargoRow(bool canDeliver)
        {
            long green;
            if (!physicalLayerOnly || !AutomationActor.IsCompanion || !history.TechUnlocked(1605) ||
                history.currentTech != 0 || history.techQueueLength != 0 ||
                !productionDemand.TryGetValue(6005, out green) || green < ResearchSupply.DeliveryBatch) return null;
            var package = player.package;
            int slots = 0;
            for (int i = 0; i < package.size; i++)
                if (package.grids[i].count == 0 || package.grids[i].itemId == 1120) slots++;
            var hydrogen = LDB.items.Select(1120);
            if (hydrogen == null || hydrogen.StackSize <= 0) return null;
            for (int id = 2301; id <= 2303; id++)
            {
                if (history.TechUnlocked(id)) continue;
                var tech = LDB.techs.Select(id);
                if (tech == null || tech.UnlockFunctions == null || !history.CanEnqueueTech(id)) break;
                int index = Array.IndexOf(tech.UnlockFunctions, 5);
                if (index < 0 || tech.UnlockValues == null || index >= tech.UnlockValues.Length) break;
                int columns = Math.Max(10, GameMain.mainPlayer.GetPackageColumnCount());
                int added = columns * (int)tech.UnlockValues[index];
                long saved = ResearchSupply.GreenTripSavings(green, slots, added, hydrogen.StackSize);
                double hashes = DysonForecast.HashesRemaining(tech, history.TechState(id));
                // Budget just five seconds per avoided out-and-back. Keep the launch chain ahead
                // of optional capacity upgrades whenever the actual inventory already has room.
                if (saved * 300.0 <= hashes / Math.Max(1, history.techSpeed) ||
                    !FundedInBackground(tech, canDeliver) ||
                    tech.Items.Any(item => MissingItems(tech, item) > Collectable(item))) break;
                return tech;
            }
            return null;
        }

        // At the last decision before green science, price the gas needed by the
        // actual recipe tree. A planet with steady surplus or already paid inputs
        // can start now. Otherwise unlock imports before accepting a multi-hour job.
        private TechProto HydrogenStudy(TechProto[] ready)
        {
            long total;
            var gas=RemoteIndustry.Current;
            if(!physicalLayerOnly || gas==null || history.techQueueLength!=0 || ready.Length<2 ||
                !foreignOreDemand.TryGetValue(1120,out total) || total<=history.logisticShipCarries ||
                history.ItemUnlocked(ItemProto.stationCollectorId)) return null;
            var collector=LDB.items.Select(ItemProto.stationCollectorId);
            var prerequisite=collector==null || collector.maincraft==null ? null : collector.maincraft.preTech;
            if(prerequisite==null || !ready.Any(t=>t.ID==prerequisite.ID)) return null;
            var green=ready.FirstOrDefault(t=>t.IsLabTech && t.Items!=null && t.Items.Contains(6005) &&
                MissingItems(t,6005)>ResearchStock(6005));
            if(green==null || FactoryStock.Freight(home.factory).Supplier(1120)!=null ||
                RemoteGas.Plan(home,1120,total)==null) return null;
            var study=new DysonForecast();
            study.ThroughNextUnlock(green,new TechProto[0],productionDemand);
            Dictionary<int,long> inputs;
            long required;
            if(!study.StudyConsumption.TryGetValue(6005,out inputs) || !inputs.TryGetValue(1120,out required) ||
                required<=Collectable(1120)) return null;
            var sources=KnownSources();
            if(MatrixSupply(6005,sources)>0) return null;
            double minutes=DysonForecast.HashesRemaining(green,history.TechState(green.ID)) /
                (3600d*Math.Max(1,history.techSpeed)*Math.Max(1,Researchers(green)));
            double local=FactoryExpansion.Available(1120,sources,home.factory);
            long lot=Math.Min(required-Collectable(1120),history.logisticShipCarries);
            if (Scaling && local>0 && LogisticsSimulation.LocalFirst(lot/local,0,StationSupply.EstimateGasMinutes(home,1120,lot)))
                return null;
            return local*minutes+Collectable(1120)<required
                ? prerequisite : null;
        }

        private bool EarlyEligible(TechProto tech)
        {
            if (tech==null || ResearchDone(tech) || Phase.Unavailable.Contains(tech.ID) ||
                !history.CanEnqueueTech(tech.ID) || !StudyParents(tech).All(history.TechUnlocked)) return false;
            if (tech.ID==2201 && !history.TechUnlocked(2901) ||
                tech.ID==1202 && !history.TechUnlocked(1703)) return false;
            if (Phase.WaitingFor(1004) && (tech.ID==1414 || tech.ID==1605) && MissingItems(tech,6003)>ResearchStock(6003))
                return false;
            if (tech.Items!=null)
                foreach (int id in tech.Items)
                {
                    if (MissingItems(tech,id)<=ResearchStock(id)) continue;
                    var part=LDB.items.Select(id);
                    if (part==null || !history.ItemUnlocked(id)) return false;
                    if (part.maincraft!=null && !history.RecipeUnlocked(part.maincraft.ID) &&
                        (part.recipes==null || !part.recipes.Any(r=>history.RecipeUnlocked(r.ID)))) return false;
                }
            return true;
        }

        // Three starting drones at 6 m/s place about 27 parts a minute at 20 m.
        // These five studies cost 1,300 Blue and 1,000 Red and multiply that by five.
        internal static readonly int[] FleetStudies={2401,2601,2402,2602,2403};

        // The approved simulator knows the coater by name only.
        internal static bool HasCoater()
        {
            var item=LDB.items.Select(2313);
            return item!=null && item.prefabDesc!=null && item.prefabDesc.isSpraycoster;
        }

        // The game adds the drones of these studies to the module of the
        // player's own mecha. The approved simulator gives it none.
        private static bool HasModule(TechProto tech)
        {
            var human=GameMain.mainPlayer;
            return human!=null && human.mecha!=null && human.mecha.constructionModule!=null ||
                tech.UnlockFunctions==null || !tech.UnlockFunctions.Contains(1);
        }

        // Upgrade the fleet during the first refinery build. The two Blue
        // upgrades can run before the first Red cube reaches a reader.
        private TechProto EarlyFleet(bool delivery)
        {
            if (!AutomationActor.IsCompanion || !physicalLayerOnly) return null;
            foreach (int id in FleetStudies)
            {
                var tech=LDB.techs.Select(id);
                if (tech==null || ResearchDone(tech) || !HasModule(tech)) continue;
                bool blueReady=history.TechUnlocked(1121) || history.TechUnlocked(1805) && ResearchStock(6001)>=200;
                return tech.IsLabTech && tech.Items!=null && (tech.Items.Contains(6002) ? history.TechUnlocked(2102) : blueReady) &&
                    history.CanEnqueueTech(id) && StudyParents(tech).All(history.TechUnlocked) &&
                    FundedInBackground(tech,delivery) ? tech : null;
            }
            return null;
        }

        // Preference only. Keep forecast deadlines and every dependency in StudyParents.
        private static readonly int[] criticalStudies={1805,2101,2102,3701,2902,4101,4102,
            1413,1121,1122,1123,1403,1112,1113,1124,1603,1604,1414,1701,1702,1703,1114,1602,
            1131,1311,1302,1605,2901,2201,2202,2203,1202};
        private static int EarlyPosition(int id)
        {
            int rank=Array.IndexOf(criticalStudies,id);
            return rank<0 ? int.MaxValue : rank;
        }

        private TechProto EarlyStudy(TechProto[] ready,bool fundedOnly,bool canDeliver)
        {
            if (history.techQueueLength>0 || history.currentTech!=0) return null;
            var legal=ready.Where(t=>Phase.Early.Contains(t.ID) && EarlyEligible(t)).ToArray();
            if (Scaling && !queueEdited && history.TechUnlocked(1111))
            {
                bool idle=!fundedOnly && player.factory==home.factory && AutoBuilder.CanStartSurfaceOrder(player);
                var drive=legal.FirstOrDefault(t=>t.ID==2901);
                if (idle && drive!=null && AutoBuilder.QuoteMecha(drive,player,history)) return drive;
                var frame=legal.FirstOrDefault(t=>t.ID==2201);
                if (idle && frame!=null && history.TechUnlocked(1602) && AutoBuilder.QuoteMecha(frame,player,history)) return frame;
                if (!idle) legal=legal.Where(t=>t.IsLabTech).ToArray();
                bool delivery=idle || canDeliver;
                var fleet=EarlyFleet(delivery);
                if (fleet!=null) return fleet;
                var paid=legal.Where(t=>FundedInBackground(t,delivery)).ToList();
                var batch=legal.Where(t=>t.IsLabTech && !paid.Contains(t) && t.Items!=null &&
                    t.Items.All(i=>MissingItems(t,i)<=ResearchStock(i) ||
                        history.ItemUnlocked(i) && LDB.items.Select(i).maincraft!=null &&
                        history.RecipeUnlocked(LDB.items.Select(i).maincraft.ID) && !Phase.FlowBlocked(i))).ToArray();
                if (batch.Length>0) paid.AddRange(StudiesWithFirstBatch(batch,delivery));
                // The first few Yellow cubes can keep the queue occupied for
                // an hour. Spend that window on the fully supplied hub studies.
                var choice=paid.OrderBy(t=>t.Items.Contains(6003) && MissingItems(t,6003)>ResearchStock(6003))
                    .ThenBy(t=>t.Items.Contains(6002) && MissingItems(t,6002)>ResearchStock(6002))
                    .ThenBy(t=>EarlyPosition(t.ID)).ThenBy(t=>Phase.Early.IndexOf(t.ID)).FirstOrDefault();
                if (choice!=null && (choice.ID==1603 || choice.ID==1604) && paid.Any(t=>t.ID==1414 || t.ID==1114))
                    UnityEngine.Debug.Log("DSP Layout Planner site search: station study tick="+GameMain.gameTick+
                        " tech="+choice.ID+" paid="+string.Join(",",paid.Select(t=>t.ID.ToString()).ToArray())+
                        " background="+fundedOnly);
                if (choice!=null || fundedOnly) return choice;
                // Only a foreground worker can procure a missing first bill.
                return legal.OrderBy(t=>EarlyPosition(t.ID)).ThenBy(t=>Phase.Early.IndexOf(t.ID)).FirstOrDefault();
            }
            var funded=legal.Where(t=>FundedInBackground(t,canDeliver)).ToArray();
            if (fundedOnly || funded.Length>0) legal=funded;
            if (legal.Length==0) return null;
            var mobility=FirstDriveStudy();
            if (mobility!=null && legal.Any(t=>t.ID==mobility.ID)) return mobility;
            long tick=GameMain.gameTick;
            var window=legal.GroupBy(t=>Math.Min(0L,P.Deadline(t.ID)-tick-
                (long)Math.Ceiling(DysonForecast.HashesRemaining(t,history.TechState(t.ID))/
                    (Math.Max(1,history.techSpeed)*Math.Max(1,Researchers(t)))))).OrderBy(g=>g.Key).First();
            int first=P.Select(window.Select(t=>t.ID),false,true);
            return first==0 ? window.OrderBy(t=>Phase.Early.IndexOf(t.ID)).First() : LDB.techs.Select(first);
        }

        private void ReportGap(string reason,IAutomaticConstruction job)
        {
            long tick=GameMain.gameTick;
            bool late=gapClock.Sample(tick,reason);
            if (reason==null && gapReason==null) return;
            if (gapReason==reason && gapLate==late && gapJob==job && gapPrevious==previousCompletion &&
                spanTopic==gapTopic && spanLevel==gapLevel && spanColor==gapColor) return;
            if (gapReason!=null)
                UnityEngine.Debug.Log("DSP research gap home="+home.id+" previous="+gapPrevious+
                    " topic="+spanTopic+" level="+spanLevel+" from="+gapStart+" until="+tick+
                    " reason="+gapReason+" color="+spanColor+" job="+(gapJob==null?"departure":gapJob.GetType().Name)+
                    " exceeded300="+(gapLate || late));
            gapStart=tick; gapReason=reason; gapLate=late; gapJob=reason==null ? null : job;
            gapPrevious=previousCompletion; spanTopic=gapTopic; spanLevel=gapLevel; spanColor=gapColor;
        }

        private static readonly ResearchSupply.Arrival[] NoArrivals=new ResearchSupply.Arrival[0];
        private ResearchSupply.AwayStudy PaidWindow(TechProto tech,long ticks)
        {
            // A predicted belt rate is not an arrival guarantee. Count only points
            // already served to this floor, even when more are in a nearby chest.
            var account=AwayAccount(tech,previousCompletion,!freightUpgrades.Contains(tech.ID) &&
                (tech.ID!=DysonForecast.MissionTech || !NeedPhotons() || HasDysonPower()) &&
                (history.TechUnlocked(1605) || phaseA.Early.Contains(tech.ID)) &&
                SupplyPrerequisite(tech,new HashSet<int>())==null,(labId,item)=>NoArrivals,ticks);
            return account;
        }

        private void ReviewAway(IAutomaticConstruction job,RemoteIndustry.RouteQuote quote)
        {
            long now=GameMain.gameTick;
            var project=job as RemoteProject;
            var station=job as StationSupply;
            var charger=job as BatteryCharge;
            bool boundary=quote!=null;
            if (boundary) returnBy=quote.Return;
            bool transit=Phase==null || RemoteIndustry.Current.PendingRemote ||
                project!=null && project.InTransit || station!=null && station.Travelling;
            Func<ResearchSupply.AwayWindow> window=()=>new ResearchSupply.AwayWindow {
                Next=nextAwayReview, Edited=queueEdited, Queue=history.techQueueLength,
                Boundary=boundary, Home=!transit && Phase!=null && !RemoteIndustry.Current.PendingRemote,
                Mining=boundary ? quote.Prerequisite!=0 : project!=null ? !project.CanStudyAtHome :
                    station!=null ? !station.CanStudyAtHome : charger==null || !charger.CanStudyAtHome };
            var w=window();
            bool eligible=w.Home && !w.Mining && !w.Edited && w.Queue==0 && history.currentTech==0;
            if (!eligible)
            {
                atHomePrep=false;
                ReportGap(history.currentTech!=0 && !queueEdited && history.currentTech==automaticStudy ? null :
                    w.Edited || w.Queue!=0 ? "manualQueue" : !w.Home ? "travel" : "actorPrerequisite",job);
                return;
            }
            long served=ServedFunding();
            if (!atHomePrep || served!=fundingSignal) nextAwayReview=0;
            fundingSignal=served;
            atHomePrep=true;
            if (latestReview==now || !boundary && now<nextAwayReview)
            { ReportGap(gapReason,job); return; }
            latestReview=now;
            if (job==expedition && job!=null && history.TechUnlocked(1605)) StartStationStudy();
            if (history.currentTech!=0) { ReportGap(null,job); return; }
            gapTopic=gapLevel=gapColor=0;
            string why=TryFundAwayStudy(window,t=>PaidWindow(t,300),t=>{
                if (returnBy<=now || returnBy==long.MaxValue) return false;
                long span=returnBy-now;
                var a=PaidWindow(t,span);
                return a.Powered.Any(p=>ResearchSupply.FundedHashes(a.Costs,i=>p[i])>=Math.Min(a.Left,span*a.Speed));
            });
            if (why=="queued" && job==expedition && job!=null && history.TechUnlocked(1605)) StartStationStudy();
            nextAwayReview=now+300;
            ReportGap(why=="queued" || !technologies.Any(t=>!ResearchDone(t) && !freightUpgrades.Contains(t.ID)) ? null : why,job);
        }

        // Ready candidates still pass both native and recipe prerequisites.
        // 1125/1126 unlock 1141, 1142/1143 unlock 1704, and 1521 gates 1522.
        private static readonly int[] sphereStudies={1132,1133,1312,1125,1126,1141,1303,
            1142,1143,1704,1705,1521,1522,1511,1512,1606,1134,1416,1523,1608,1501,1502,1711,1503};
        internal static int SphereStudyRank(int tech)
        {
            int i=Array.IndexOf(sphereStudies,tech);
            return i<0 ? int.MaxValue : i;
        }

        // Keep the startup queue stable. Collector and fusion work only
        // move above stress once the campaign can make Green science.
        // Let the first Purple row accumulate chips for T1303 while
        // the other readers pay the collector and collider prerequisites.
        internal static int CollectorStudyRank(int tech)
        {
            switch (tech)
            {
                case 1711: return -12;
                case 1511: return -11;
                case 1512: return -10;
                case 1606: return -9;
                case 1142: return -6;
                case 1143: return -5;
                case 1704: return -4;
                case 1502: case 1503: case 1521: return -3;
                default: return int.MaxValue;
            }
        }

        private int CampaignRank(int tech)
        {
            if (physicalLayerOnly && Scaling && history.TechUnlocked(1141) && !history.TechUnlocked(1705) &&
                commissionedTiers.ContainsKey(6004) && !queueEdited)
            {
                int gas=CollectorStudyRank(tech);
                if (gas!=int.MaxValue) return gas;
            }
            if (physicalLayerOnly && Scaling && history.TechUnlocked(1704))
            {
                // Finish the three import prerequisites before the local
                // Green chain can commit a large collider order.
                if (tech==1511 || tech==1512 || tech==1606) return -3+(tech==1511 ? 0 : tech==1512 ? 1 : 2);
                if (history.TechUnlocked(1705) && (tech==1134 || tech==1416)) return -1;
            }
            if (!history.TechUnlocked(1705) && !history.TechUnlocked(1522))
            {
                if (tech==1416 || tech==1512 || tech==1606) return int.MaxValue;
                if (tech==1134 || tech==1511) return sphereStudies.Length+(tech==1511 ? 1 : 0);
            }
            return SphereStudyRank(tech);
        }

        private TechProto SelectStudy(TechProto[] ready, bool fundedOnly = false, bool canDeliver = false)
        {
            if (Phase!=null && !history.TechUnlocked(1605))
            {
                if (Phase.Early.Count==0) return null;
                var early=EarlyStudy(ready,fundedOnly,canDeliver);
                if (early!=null || Scaling && history.TechUnlocked(1111) && !queueEdited) return early;
                ready=ready.Where(t=>!Phase.Early.Contains(t.ID) && (t.Items==null || !t.Items.Contains(6003)) &&
                    FundedInBackground(t,canDeliver)).ToArray();
                if (ready.Length==0) return null;
                return ready.First();
            }
            if (ready.Length == 0 || !BootstrapPolicy.Technologies.All(history.TechUnlocked)) return ready.FirstOrDefault();
            // A growing factory can isolate the worker before interplanetary
            // research becomes attractive. Unlock local hops after red science.
            var mobility = FirstDriveStudy();
            if (mobility != null && ready.Any(t => t.ID == mobility.ID)) return mobility;
            if (Scaling && history.TechUnlocked(1605) && !queueEdited && history.techQueueLength==0)
            {
                var path=ready.Where(t=>CampaignRank(t.ID)<int.MaxValue &&
                    history.CanEnqueueTech(t.ID) && StudyParents(t).All(history.TechUnlocked))
                    .OrderBy(t=>CampaignRank(t.ID)).ToArray();
                foreach (var t in path)
                {
                    if (t.Items!=null && t.Items.Contains(6003) && !StationSupply.HasOwnedHub(home) &&
                        !fundedOnly && StudiesWithFirstBatch(new[]{t},true).Length==0) continue;
                    if (SupplyPrerequisite(t,new HashSet<int>())==null) return t;
                }
            }
            // Once the first freight route is working, unlock Purple before
            // spending the same Yellow reserves on longer industrial studies.
            if (Scaling && history.TechUnlocked(1132) && !history.TechUnlocked(1312) &&
                !queueEdited && history.techQueueLength==0 && StationSupply.HasOwnedHub(home))
            {
                int gate=history.TechUnlocked(1133) ? 1312 : 1133;
                var next=ready.FirstOrDefault(t=>t.ID==gate && history.CanEnqueueTech(t.ID));
                if (next!=null && SupplyPrerequisite(next,new HashSet<int>())==null &&
                    (fundedOnly || FundedInBackground(next,true) ||
                     StudiesWithFirstBatch(new[]{next},true).Length!=0 ||
                     gate==1133 && MatrixBuffers.HasMatrixLab(player,6003) &&
                     MatrixBuffers.ReceiverStock(home.factory,1004)>0)) return next;
            }
            var hydrogen=HydrogenStudy(ready);
            if(hydrogen!=null) return hydrogen;
            var drive=ready.FirstOrDefault(t=>freightUpgrades.Contains(t.ID) && FundedInBackground(t,true));
            if(drive!=null && ready.Any(t=>!freightUpgrades.Contains(t.ID))) return drive;
            if(AutomationActor.IsCompanion && RemoteIndustry.Current!=null && Support!=null && Support.WantsCouriers &&
                !history.TechUnlocked(DepotCourier.Technology) && history.CanEnqueueTech(DepotCourier.Technology) &&
                history.ItemUnlocked(1303) && history.ItemUnlocked(1407) && history.ItemUnlocked(1401))
            {
                var dispatch=LDB.techs.Select(DepotCourier.Technology);
                if(dispatch!=null && FundedInBackground(dispatch,!fundedOnly || canDeliver)) return dispatch;
            }
            var cargo = FundedCargoRow(!fundedOnly || canDeliver);
            if (cargo != null) return cargo;
            var sources = KnownSources();
            QuoteNextMatrix(sources);
            var optional = LDB.techs.dataArray.Where(tech => ImprovesResearchSpeed(tech) && !ResearchDone(tech) &&
                !technologies.Contains(tech) && history.CanEnqueueTech(tech.ID) && (!fundedOnly || FundedInBackground(tech, canDeliver))).ToArray();
            if (ready.Length == 1 && optional.Length == 0) return ready[0];
            var sphere = game.dysonSpheres[star.index];
            long rockets = remainingStructure, sails = remainingCells;
            if (growingLayer != null && !missionFirst) DysonForecast.RemainingForLayer(growingLayer, out rockets, out sails);
            long openRockets = 0, openSails = 0;
            double earlyRockets = 0, earlySails = 0;
            if (preparation != null)
            {
                preparation.EarlyCapacity(2312, out openRockets, out earlyRockets);
                preparation.EarlyCapacity(2311, out openSails, out earlySails);
            }
            double rocketRate = LaunchRate(2312, sphere), sailRate = LaunchRate(2311, sphere);
            var industry = new Dictionary<int,double>();
            foreach (int product in SphereProducts)
            {
                var recipe = LDB.items.Select(product).maincraft;
                long need;
                if (recipe == null || !productionDemand.TryGetValue(product, out need)) continue;
                long atForecast;
                if (forecastStock.TryGetValue(product, out atForecast)) need += atForecast - PhysicalStock(product);
                if (need <= 0) continue;
                var machine = LDB.items.Select(2303);
                bool open = history.RecipeUnlocked(recipe.ID);
                int key = open ? 0 : recipe.preTech == null ? -1 : recipe.preTech.ID;
                double perMinute = open ? FactoryExpansion.Available(product, sources, player.factory) +
                    MallStock.Reserves(player.factory).Where(box => box.Item == product).Sum(box => FactoryStock.BoxRate(player.factory, box.Entity)) : 0;
                double setup = 0;
                if (perMinute <= 0)
                {
                    if (!LayoutPlanner.Supports(machine, recipe)) continue;
                    perMinute = LayoutPlanner.CyclesPerMinute(machine, recipe) * recipe.ResultCounts[Array.IndexOf(recipe.Results, product)];
                    if (perMinute <= 0) continue;
                    if (open)
                    {
                        setup = FactoryExpansion.EstimateSetup(recipe, product, perMinute);
                        if (double.IsInfinity(setup)) continue;
                    }
                }
                double previous;
                industry.TryGetValue(key, out previous);
                industry[key] = Math.Max(previous, setup + need / perMinute);
            }
            TechProto best = ready[0];
            var setupQuotes = new Dictionary<int,double>();
            double first = double.PositiveInfinity, shortest = double.PositiveInfinity;
            double earliestBox = double.PositiveInfinity;
            double firstBox = double.PositiveInfinity;
            double requiredFinish = double.PositiveInfinity;
            foreach (var candidate in ready.Concat(optional))
            {
                bool extra = optional.Contains(candidate);
                if (extra && double.IsInfinity(requiredFinish)) break;
                var next = SupplyPrerequisite(candidate, new HashSet<int>());
                if (next != null && next.ID != candidate.ID && (industryGate == null || candidate.Items == null ||
                    !candidate.Items.Contains(industryGate.Item) || !history.CanEnqueueTech(next.ID) ||
                    fundedOnly && !ready.Contains(next))) continue;
                List<ResearchSupply.Study> studies;
                List<ResearchSupply.ColorFeed> feeds;
                StudySchedule(sources, out studies, out feeds, firstStudy: candidate, setupQuotes: setupQuotes);
                var release = new Dictionary<int,double>();
                double gate = ResearchSupply.StudyMinutes(studies, feeds, completedAt: release,
                    completedLevels:new Dictionary<Tuple<int,int>,double>());
                double box = industryGate == null ? double.PositiveInfinity : industryGate.FirstDelivery(release);
                if (double.IsInfinity(gate))
                {
                    // A late unresolved feed need not erase a comparable, payable nearer milestone.
                    if (!extra && double.IsInfinity(shortest) && box + 0.0001 < earliestBox)
                    { earliestBox = box; best = next ?? candidate; }
                    continue;
                }
                double launchTime = Math.Max(ResearchSupply.LaunchAfterResearch(rockets, rocketRate, openRockets, earlyRockets, gate),
                    ResearchSupply.LaunchAfterResearch(sails, sailRate, openSails, earlySails, gate));
                double finish = ResearchSupply.ProjectFinish(gate, launchTime, industry, release);
                if (candidate == ready[0]) first = finish;
                if (!extra) requiredFinish = Math.Min(requiredFinish, finish);
                if (candidate == ready[0]) firstBox = box;
                if (finish + 0.0001 >= shortest && (finish > shortest + 0.0001 || extra || box + 0.0001 >= earliestBox)) continue;
                shortest = finish;
                earliestBox = box;
                best = next ?? candidate;
            }
            if (optional.Contains(best))
                queueDecision = string.Format("{0} 선행 · 매트릭스와 연구 시간 지불 후 완공 {1:N1}분 단축 예상", best.name, requiredFinish - shortest);
            else if (best != ready[0] && !double.IsInfinity(first) && first-shortest >= 0.05)
                queueDecision = string.Format("{0} 우선 연구 · {1} 우선 대비 완공 {2:N1}분 단축 예상",
                    best.name, ready[0].name, first - shortest);
            else if (best != ready[0] && industryGate != null && !double.IsInfinity(firstBox) && firstBox-earliestBox >= 0.05)
                queueDecision = string.Format("{0} 우선 연구 · {1} 첫 물량 준비 {2:N1}분 단축 예상",
                    best.name, LayoutPlanner.ItemName(industryGate.Item), firstBox-earliestBox);
            return best;
        }

        private void StudySchedule(SurfaceOutlet[] known, out List<ResearchSupply.Study> studies, out List<ResearchSupply.ColorFeed> colors,
            double extraLab = 0, TechProto firstStudy = null, Dictionary<int,double> setupQuotes = null)
        {
            QuoteNextMatrix(known);
            var order = new List<TechProto>();
            var seen = new HashSet<int>();
            OrderStudy(firstStudy ?? active,order,seen);
            if (industryGate != null)
                foreach (int id in industryGate.Research) OrderStudy(LDB.techs.Select(id),order,seen);
            foreach (var tech in technologies) OrderStudy(tech, order, seen);
            var mecha = new Dictionary<int, long>();
            var accounts = new List<long[]>();
            var primary = new long[LabComponent.matrixIds.Length];
            bool working = lab != null && lab.Working();
            var sys = player.factory.factorySystem;
            for (int i = 1; i < sys.labCursor; i++)
            {
                var unit = sys.labPool[i];
                if (unit.id != i || !unit.researchMode || unit.matrixServed == null ||
                    FactorySurvey.NetworkFraction(player.factory.powerSystem, unit.pcId, unit.entityId) <= 0) continue;
                if (working && unit.entityId == lab.Entity) primary = LabComponent.matrixIds.Select(lab.Points).ToArray();
                else accounts.Add(Array.ConvertAll(unit.matrixServed, n => (long)n));
            }
            studies = new List<ResearchSupply.Study>();
            var peak = new Dictionary<int, double>();
            int speed = Math.Max(1, history.techSpeed);
            foreach (var tech in order)
            {
                var state = history.TechState(tech.ID);
                int level = Math.Max(tech.Level, state.curLevel), levels = 1;
                if (tech.ID == DysonForecast.StressTech)
                {
                    double step = tech.UnlockValues[Array.IndexOf(tech.UnlockFunctions, 26)];
                    levels = Math.Min(tech.MaxLevel - level + 1, Math.Max(1, (int)Math.Ceiling((targetLatitude - history.dysonNodeLatitude) / step)));
                }
                bool covered = extraLab > 0 && tech.IsLabTech && active != null && active.Items != null &&
                    tech.Items.All(color => active.Items.Contains(color));
                double workers = Researchers(tech) + (covered ? extraLab : 0);
                for (int n = 0; n < levels; n++)
                {
                    long hashes = n == 0 ? DysonForecast.HashesRemaining(tech, state) : tech.GetHashNeeded(level + n);
                    double minutes = hashes <= 0 ? 0 : workers > 0 ? hashes / (3600.0 * speed * workers) : double.PositiveInfinity;
                    var needs = new Dictionary<int, long>();
                    var gross = new Dictionary<int, double>();
                    long stageHashes = hashes;
                    if (tech.Items != null)
                    {
                        if (tech.IsLabTech)
                            foreach (var points in accounts)
                                hashes -= ResearchSupply.SpendPaidHashes(hashes, tech.Items, tech.ItemPoints, LabComponent.matrixIds, points);
                        foreach (int item in tech.Items)
                            if (!mecha.ContainsKey(item)) mecha[item] = player.mecha.lab.itemPoints.GetCount(item);
                        var slots = tech.Items.Select(item => Array.IndexOf(LabComponent.matrixIds, item)).ToArray();
                        long share = tech.IsLabTech && working && slots.All(k => k >= 0) ? ResearchSupply.LabShare(hashes, tech.ItemPoints,
                            tech.Items.Select(item => mecha[item]).ToArray(), slots.Select(k => primary[k]).ToArray()) : 0;
                        for (int j = 0; j < tech.Items.Length; j++)
                        {
                            int item = tech.Items[j], k = slots[j];
                            gross[item] = stageHashes * (double)tech.ItemPoints[j] / 3600;
                            long points = mecha[item];
                            needs[item] = ResearchSupply.ReserveItems(hashes - share, tech.ItemPoints[j], ref points);
                            if (share > 0) needs[item] += ResearchSupply.ReserveItems(share, tech.ItemPoints[j], ref primary[k]);
                            mecha[item] = points;
                            double demand = tech.ItemPoints[j] * speed * workers, previous;
                            peak.TryGetValue(item, out previous);
                            peak[item] = Math.Max(previous, demand);
                        }
                    }
                    studies.Add(new ResearchSupply.Study(tech.ID, minutes, needs, gross, level + n) { Hashes=stageHashes });
                    for (int i = 0; tech.UnlockFunctions != null && i < tech.UnlockFunctions.Length; i++)
                        if (tech.UnlockFunctions[i] == 22) speed += (int)tech.UnlockValues[i];
                }
            }
            colors = new List<ResearchSupply.ColorFeed>();
            var releases = order.Select((tech, i) => new { tech.ID, i }).ToDictionary(entry => entry.ID, entry => entry.i);
            foreach (var pair in peak)
            {
                int item = pair.Key;
                var recipe = LDB.items.Select(item).maincraft;
                long stock = ResearchStock(item) + player.package.GetItemCount(item);
                double flow = MatrixSupply(item, known);
                long capacity = Math.Max(stock, MallStock.Target(item));
                if (recipe == null)
                {
                    var vein = LDB.veins.dataArray.FirstOrDefault(v => v != null && v.MiningItem == item && v.ID != (int)EVeinType.Oil);
                    double mining = vein != null && vein.MiningTime > 0 ? 3600.0 * player.mecha.miningSpeed / vein.MiningTime : 0;
                    colors.Add(new ResearchSupply.ColorFeed(item, 0, stock, capacity, flow, mining, 0));
                    continue;
                }
                int unlock = history.RecipeUnlocked(recipe.ID) ? 0 : recipe.preTech == null ? -1 : recipe.preTech.ID;
                if (recipe.Type != ERecipeType.Research)
                {
                    double crafting = recipe.Handcraft ? 3600.0 * player.mecha.replicateSpeed * recipe.ResultCounts[Array.IndexOf(recipe.Results, item)] / recipe.TimeSpend : 0;
                    colors.Add(new ResearchSupply.ColorFeed(item, unlock, stock, capacity, flow, crafting, 0));
                    continue;
                }
                foreach (int equipment in ScienceEquipment)
                {
                    if (history.ItemUnlocked(equipment)) continue;
                    var kit = LDB.items.Select(equipment).maincraft;
                    if (kit == null || kit.preTech == null || !releases.ContainsKey(kit.preTech.ID))
                    { unlock = -1; break; }
                    if (unlock == 0 || releases.ContainsKey(unlock) && releases[kit.preTech.ID] > releases[unlock])
                        unlock = kit.preTech.ID;
                }
                var machine = LDB.items.Select(2901);
                double nominal = LayoutPlanner.CyclesPerMinute(machine, recipe) * recipe.ResultCounts[Array.IndexOf(recipe.Results, item)];
                double setup;
                if (setupQuotes == null || !setupQuotes.TryGetValue(item, out setup))
                {
                    setup = FactoryExpansion.EstimateSetup(recipe, item, nominal);
                    if (setupQuotes != null) setupQuotes[item] = setup;
                }
                if (double.IsInfinity(setup))
                {
                    // Before the first lab unlock, quote the basic installed lab, belt
                    // and sorter kit in replicator work minutes as its setup floor.
                    int ports = 1 + recipe.Items.Length;
                    var belt = LDB.items.Select(2001).maincraft;
                    setup = (machine.maincraft.TimeSpend + ports * (LDB.items.Select(2011).maincraft.TimeSpend +
                        4.0 * belt.TimeSpend / belt.ResultCounts[0])) / (3600 * Math.Max(0.01, player.mecha.replicateSpeed));
                }
                if (industryGate != null && item == industryGate.Item)
                {
                    foreach (int id in industryGate.Research)
                        if (releases.ContainsKey(id) && (unlock == 0 || releases.ContainsKey(unlock) && releases[id] > releases[unlock]))
                            unlock = id;
                    setup = Math.Max(setup,industryGate.Stages.Sum(stage => stage.Minutes));
                }
                colors.Add(new ResearchSupply.ColorFeed(item, unlock, stock, capacity, flow, nominal, setup));
            }
        }

        private sealed class IndustryOption
        {
            internal int Item;
            internal double Rate, Baseline, Earlier;
            internal bool WaitForGate;
            internal int ReleaseTech;
        }

        private sealed class ScienceOption
        {
            internal int Item;
            internal double Rate, Gate;
            internal Dictionary<int,double> Releases;
        }

        private double LaunchRate(int launcher, DysonSphere sphere)
        {
            double cached;
            if (launchOrder!=null) return preparation==null ? 0 : preparation.InstalledRate(launcher);
            if (launcherLimits.TryGetValue(launcher, out cached)) return cached;
            var desc = LDB.items.Select(launcher).prefabDesc;
            double nominal = launcher == 2312 ? 3600.0 / (desc.siloChargeFrame + desc.siloColdFrame) :
                3600.0 / (desc.ejectorChargeFrame + desc.ejectorColdFrame);
            double total = 0;
            bool present = false;
            foreach (var planet in star.planets)
            {
                var factory = planet.factory;
                if (factory == null) continue;
                LaunchWindow window = null;
                foreach (int i in DysonForecast.LaunchEntities(factory,launcher))
                {
                    var entity = factory.entityPool[i];
                    if (entity.id != i || entity.protoId != launcher) continue;
                    present = true;
                    int pc = launcher == 2312 ? factory.factorySystem.siloPool[entity.siloId].pcId :
                        factory.factorySystem.ejectorPool[entity.ejectorId].pcId;
                    double power = FactorySurvey.NetworkFraction(factory.powerSystem, pc, i);
                    if (power <= 0) continue;
                    if (launcher == 2312) total += nominal * power;
                    else if (sphere != null && sphere.swarm != null && sphere.swarm.orbitCursor > 1)
                    {
                        if (window == null) window = new LaunchWindow(planet, sphere, GameMain.gameTick);
                        total += window.Evaluate(entity.pos, desc, power).Shots * 3600.0 / window.WindowTicks;
                    }
                }
            }
            // Before the first bank exists the estimate budgets one future launcher at
            // its nameplate capacity. The launcher placement planner quotes real sites.
            return launcherLimits[launcher] = present ? total : nominal;
        }

        // A second Red row cannot contribute before its graphite and
        // hydrogen inlets are both complete. Stop forecasting that row
        // only when the current physical line covers the residual bill.
        internal bool RedRunway()
        {
            double live;
            if (!CampaignStudy(1124) || active==null || active.ID!=1124 ||
                !verified.TryGetValue(6002,out live) || live<=0 || studyStalled) return false;
            long left=DysonForecast.HashesRemaining(active,history.TechState(1124));
            long gap=MissingItems(active,6002)-ResearchStock(6002);
            return left>0 && gap<=Math.Min(live,20)*left/7200d;
        }

        private int BackgroundPriority(SurfaceOutlet[] known, out double rate, out double extraLabMinutes)
        {
            if (launchOrder!=null && preparation!=null) preparation.ResearchFinish=null;
            launchUrgent=false;
            launchImprovesSchedule=launchOrder!=null && preparation!=null ?
                LaunchCallback(PaidLaunchTicks(active)/3600d) : null;
            extraLabMinutes = 0;
            int urgent = ReservePriority(active,known,out rate);
            if (urgent > 0) { launchUrgent=true; return urgent; }
            List<ResearchSupply.Study> studies;
            List<ResearchSupply.ColorFeed> feeds;
            StudySchedule(known, out studies, out feeds);
            if (Phase!=null && !history.TechUnlocked(1605))
            {
                int priority=EarlyDeficit(studies,feeds,out rate);
                if (priority!=0) return priority;
            }
            var release = new Dictionary<int,double>();
            levelRelease.Clear();
            int blockedTech = 0, blockedItem = 0;
            double gate = ResearchSupply.StudyMinutes(studies, feeds, completedAt: release,
                blocked: (tech, item) => { blockedTech = tech; blockedItem = item; },
                completedLevels:levelRelease);
            double quicker = gate;
            var scienceOptions = new List<ScienceOption>();
            int color = 0;
            rate = 0;
            if (double.IsInfinity(gate))
            {
                timing = (blockedTech>0 ? LDB.techs.Select(blockedTech).name : "연구") + (blockedItem == 0 ? " 연구에 쓸 전력이 필요합니다." :
                    " 연구를 위한 " + LayoutPlanner.ItemName(blockedItem) + "의 수급 경로가 확보되어야 완공 시간을 계산할 수 있습니다.");
                return MatrixPriority(active, known, out rate);
            }
            foreach (var feed in feeds.Where(f => f.Unlock == 0))
            {
                if (Phase!=null && Phase.FlowBlocked(feed.Item)) continue;
                var recipe = LDB.items.Select(feed.Item).maincraft;
                if (recipe == null || recipe.Type != ERecipeType.Research) continue;
                long needed = studies.Sum(s => { long units; return s.Materials.TryGetValue(feed.Item, out units) ? units : 0L; });
                double addition = FactoryExpansion.Rate(recipe, feed.Item, Math.Max(0, needed - (long)feed.Stock), feed.Supply);
                if (addition <= 0) continue;
                double setup = FactoryExpansion.EstimateSetup(recipe, feed.Item, addition);
                if (double.IsInfinity(setup)) continue;
                var nextRelease = new Dictionary<int,double>();
                double candidate = ResearchSupply.StudyMinutes(studies, feeds, feed.Item, addition, setup, nextRelease,
                    completedLevels:new Dictionary<Tuple<int,int>,double>());
                if (double.IsInfinity(candidate)) continue;
                scienceOptions.Add(new ScienceOption { Item = feed.Item, Rate = addition, Gate = candidate, Releases = nextRelease });
                if (candidate + 0.0001 >= quicker) continue;
                quicker = candidate;
                color = feed.Item;
                rate = addition;
            }
            var sphere = game.dysonSpheres[star.index];
            long rockets = remainingStructure, sails = remainingCells;
            var layer = growingLayer ?? DysonForecast.EnclosingLayer(sphere);
            if (layer != null && !missionFirst)
                DysonForecast.RemainingForLayer(layer, out rockets, out sails);
            if (GameMain.gameTick >= nextLauncherSurvey) { launcherLimits.Clear(); nextLauncherSurvey = GameMain.gameTick + 1800; }
            double rocketRate = LaunchRate(2312, sphere), sailRate = LaunchRate(2311, sphere);
            if (rockets > 0 && rocketRate == 0 || sails > 0 && sailRate == 0)
            {
                timing = "기존 발사대의 가동 전력·조준 창이 없어 발사 완료 시간을 산정할 수 없습니다.";
                return color;
            }
            long openRockets = 0, openSails = 0;
            double earlyRocketRate = 0, earlySailRate = 0;
            if (preparation != null)
            {
                preparation.EarlyCapacity(2312, out openRockets, out earlyRocketRate);
                preparation.EarlyCapacity(2311, out openSails, out earlySailRate);
            }
            Func<double,double> launchAfter = duration => Math.Max(
                ResearchSupply.LaunchAfterResearch(rockets, rocketRate, openRockets, earlyRocketRate, duration),
                ResearchSupply.LaunchAfterResearch(sails, sailRate, openSails, earlySailRate, duration));
            double launchMinutes = launchAfter(gate);
            long loadedRockets = 0, loadedSails = 0;
            if (launchOrder!=null)
            {
                var snapshot=launchOrder.ReadLaunchDemand();
                loadedRockets=snapshot.LoadedR;
                loadedSails=snapshot.LoadedE;
            }
            else foreach (var planet in star.planets.Where(p => p.factory != null))
            {
                var system = planet.factory.factorySystem;
                for (int i = 1; i < system.siloCursor; i++)
                    if (system.siloPool[i].id == i && system.siloPool[i].bulletId == 1503)
                        loadedRockets += system.siloPool[i].bulletCount;
                for (int i = 1; i < system.ejectorCursor; i++)
                    if (system.ejectorPool[i].id == i && system.ejectorPool[i].bulletId == 1501)
                        loadedSails += system.ejectorPool[i].bulletCount;
            }
            var options = new List<IndustryOption>();
            foreach (int item in SphereProducts)
            {
                var proto = LDB.items.Select(item);
                if (proto == null || proto.maincraft == null) continue;
                long phase;
                if (!productionDemand.TryGetValue(item, out phase)) continue;
                long stock = PhysicalStock(item);
                long units = Math.Max(0, phase + forecastStock[item] - stock);
                if (item == 1503) units = launchOrder==null ? Math.Max(0, Math.Min(units, rockets - stock) - loadedRockets)
                    : Math.Max(0,Math.Min(units,rockets-stock-loadedRockets));
                if (item == 1501 && launchOrder==null) units = Math.Max(0, units - Math.Min(sails, loadedSails));
                if (units <= 0) continue;
                if (!history.RecipeUnlocked(proto.maincraft.ID))
                {
                    if (item != 1501 && item != 1503 && item != 2311 && item != 2312) continue;
                    int unlock = proto.maincraft.preTech == null ? 0 : proto.maincraft.preTech.ID;
                    double opening;
                    if (!release.TryGetValue(unlock, out opening)) opening = gate;
                    var assembler = LDB.items.Select(2303);
                    int output = Array.IndexOf(proto.maincraft.Results, item);
                    double future = LayoutPlanner.CyclesPerMinute(assembler, proto.maincraft) * proto.maincraft.ResultCounts[output];
                    if (future > 0) options.Add(new IndustryOption { Item = item, ReleaseTech = unlock, WaitForGate = !release.ContainsKey(unlock),
                        Baseline = opening + units / future });
                    continue;
                }
                double existing = FactoryExpansion.Available(item, known, player.factory) +
                    MallStock.Reserves(player.factory).Where(b => b.Item == item).Sum(b => FactoryStock.BoxRate(player.factory, b.Entity));
                double addition = FactoryExpansion.Rate(proto.maincraft, item, units, existing);
                if (addition <= 0) continue;
                double setup = FactoryExpansion.EstimateSetup(proto.maincraft, item, addition);
                if (double.IsInfinity(setup)) continue;
                // Only the physical reserve can be filled before the consuming machines
                // are running. Keep the remaining demand for continuous post-gate output.
                long room = Math.Max(0L, MallStock.Target(item) - stock);
                if (room == 0 && existing == 0) continue;
                double earlier = ResearchSupply.ProductionFinish(units, existing, addition, setup);
                if (existing == 0)
                    earlier = Math.Max(earlier, gate + Math.Max(0, units - room) / addition);
                options.Add(new IndustryOption { Item = item, Rate = addition, Earlier = earlier, WaitForGate = existing == 0,
                    Baseline = existing > 0 ? units / existing : gate + setup + units / addition });
            }
            double production = options.Select(o => o.Baseline).DefaultIfEmpty(0).Max();
            double finish = ResearchSupply.SphereFinish(gate, launchMinutes, production);
            Func<double, Dictionary<int,double>, double> afterGate = (duration, events) => ResearchSupply.SphereFinish(duration, launchAfter(duration),
                options.Select(o => o.Baseline - (o.WaitForGate ? gate - duration : o.ReleaseTech != 0 && events.ContainsKey(o.ReleaseTech)
                    ? release[o.ReleaseTech] - events[o.ReleaseTech] : 0)).DefaultIfEmpty(0).Max());
            double best = finish;
            int chosen = 0;
            rate = 0;
            foreach (var candidate in scienceOptions)
            {
                double after = afterGate(candidate.Gate, candidate.Releases);
                if (after + 0.0001 >= best) continue;
                best = after;
                chosen = candidate.Item;
                rate = candidate.Rate;
            }
            foreach (var candidate in options)
            {
                if (candidate.Rate <= 0) continue;
                double parallel = options.Where(o => o != candidate).Select(o => o.Baseline).DefaultIfEmpty(0).Max();
                double after = ResearchSupply.SphereFinish(gate, launchMinutes, Math.Max(parallel, candidate.Earlier));
                if (after + 0.0001 >= best) continue;
                best = after;
                chosen = candidate.Item;
                rate = candidate.Rate;
            }
            if (active.IsLabTech && history.ItemUnlocked(2901) && (!Scaling ||
                ResearchSupply.CanFeedFloor(active.ItemPoints,PayingFeed(active),NextFloorSpeed(active))))
            {
                List<ResearchSupply.Study> faster;
                List<ResearchSupply.ColorFeed> sameFeeds;
                StudySchedule(known, out faster, out sameFeeds, 1);
                var labRelease = new Dictionary<int,double>();
                double labGate = ResearchSupply.StudyMinutes(faster, sameFeeds, completedAt: labRelease,
                    completedLevels:new Dictionary<Tuple<int,int>,double>());
                if (!double.IsInfinity(labGate)) extraLabMinutes = Math.Max(0, best - afterGate(labGate, labRelease));
            }
            double competingFinish = best - extraLabMinutes;
            if (launchOrder!=null && preparation!=null)
            {
                // Reprice both members together. Two tied streams can improve
                // the same deadline even when neither can do so by itself.
                preparation.ResearchFinish=(r,atR,e,atE)=>{
                    if (r<=rocketRate && e<=sailRate) return competingFinish;
                    double rt=ResearchSupply.LaunchAfterResearch(rockets,Math.Max(rocketRate,r),
                        openRockets,r,gate,atR,openRockets,earlyRocketRate);
                    double et=ResearchSupply.LaunchAfterResearch(sails,Math.Max(sailRate,e),
                        openSails,e,gate,atE,openSails,earlySailRate);
                    return ResearchSupply.SphereFinish(gate,Math.Max(rt,et),production);
                };
            }
            launchImprovesSchedule = (type, open, capacity, setup) =>
            {
                // The new bank remains in service after stress research. An absent bank's
                // existing estimate already includes one nominal launcher, so use the greater rate.
                double rocketTime = type == 2312 ?
                    ResearchSupply.LaunchAfterResearch(rockets, Math.Max(rocketRate, capacity), open, capacity, gate, setup, openRockets, earlyRocketRate) :
                    ResearchSupply.LaunchAfterResearch(rockets, rocketRate, openRockets, earlyRocketRate, gate);
                double sailTime = type == 2311 ?
                    ResearchSupply.LaunchAfterResearch(sails, Math.Max(sailRate, capacity), open, capacity, gate, setup, openSails, earlySailRate) :
                    ResearchSupply.LaunchAfterResearch(sails, sailRate, openSails, earlySailRate, gate);
                return ResearchSupply.SphereFinish(gate, Math.Max(rocketTime, sailTime), production) + 0.0001 < competingFinish;
            };
            string bottleneck = Math.Abs(gate + launchMinutes - production) < 0.01 ? "연구·발사와 생산이 함께 제한" :
                gate + launchMinutes > production ? "연구 해금·남은 발사가 완공 시간 결정" :
                "생산이 제한 (" + LayoutPlanner.ItemName(options.OrderByDescending(o => o.Baseline).First().Item) + ")";
            timing = string.Format("완공 예상 {0:N1}분 · 연구 {1:N1}분 · 생산 {2:N1}분 · 최종 해금 후 남은 발사 {3:N1}분 · {4}",
                finish, gate, production, launchMinutes, bottleneck);
            var limitingLine = options.OrderByDescending(o => o.Baseline).FirstOrDefault();
            double released;
            if (production >= gate + launchMinutes && limitingLine != null && limitingLine.ReleaseTech > 0 &&
                release.TryGetValue(limitingLine.ReleaseTech, out released))
                timing += string.Format(" · {0} 해금까지 {1:N1}분, 이후 {2} 생산 가능",
                    LDB.techs.Select(limitingLine.ReleaseTech).name, released, LayoutPlanner.ItemName(limitingLine.Item));
            if (chosen > 0) timing += string.Format(" · {0} 증설 시 완공 {1:N1}분 단축 예상", LayoutPlanner.ItemName(chosen), finish - best);
            else timing += " · 현재 해금된 생산라인 증설로는 완공 단축이 예상되지 않습니다.";
            return chosen;
        }

        internal static bool DeferStudyCourier(bool busy,bool courierCanPause,bool project)
        {
            return busy && courierCanPause && project;
        }

        private long nextParkService;
        private long nextReaderSet;
        private bool ServiceResearchStock()
        {
            if (fetchingResearchStock && research != null && active != null &&
                (ResearchDone(active) || history.TechState(active.ID).curLevel > selectedLevel))
            {
                // The native lab can finish a level while Icarus is still travelling for it.
                // Release this study's courier before returning control to the paid construction job.
                research.Dispose();
                research = null;
                fetchingResearchStock = false;
                StartBuildTurn(GameMain.gameTick);
                yieldingAfterStudyDelivery = player.currentOrder != null || player.orders.orderCount > 0;
            }
            if (yieldingAfterStudyDelivery)
            {
                // SurfaceWalk preserves a replacement move and any orders queued behind its own.
                if (player.currentOrder != null || player.orders.orderCount > 0)
                {
                    Status = "연구 보급 종료 · 플레이어의 이동이 끝나면 기존 공사 재개";
                    return true;
                }
                yieldingAfterStudyDelivery = false;
            }
            if(!fetchingResearchStock && localFreight!=null && localFreight.Blocks!=null &&
                localFreight.Blocks.RequestedStudy(history.currentTech) && localFreight.Blocks.HasReader) return false;
            if (active == null || ResearchDone(active) || history.currentTech != active.ID || research != null && research.Complete ||
                expansion.Freight != null || GameMain.gameTick < retryResearchRoute)
            { fetchingResearchStock = false; return false; }
            long tick = GameMain.gameTick;
            if (HoldForBuilder(tick)) return false;
            // Cargo can become deliverable while a district builder is
            // already walking. Let the current project tick until it
            // releases the move. Never cancel or adopt another job's order.
            if (AutomationActor.IsCompanion && research!=null &&
                DeferStudyCourier(player.currentOrder!=null || player.orders.orderCount>0,
                    research.CanPauseForDelivery,expansion.Job!=null || chain!=null || labBuilder!=null ||
                    bufferTrip!=null || matrixRun!=null || feedRun!=null)) return false;
            // Ten minutes without one hash is no longer a delivery. Let the
            // builder work and quote the study afresh.
            if (fetchingResearchStock && Scaling && studyStalled && research!=null && tick-deliveryStarted>36000 &&
                AutomationActor.IsCompanion && (research.CanDropDelivery ||
                    tick-deliveryStarted>54000 && player.movementState==EMovementState.Walk))
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: courier abandoned tick="+tick+" topic="+active.ID+
                    " started="+deliveryStarted+" bag="+string.Join(",",active.Items.Select(id=>id+"x"+player.package.GetItemCount(id)).ToArray()));
                research.AbandonDelivery(tick);
                fetchingResearchStock=false;
                nextDeliveryCheck=tick+7200;
                StartBuildTurn(tick);
                return false;
            }
            if (!fetchingResearchStock && research!=null && research.CarryingLabCargo)
            {
                fetchingResearchStock=true;
                deliveryStarted=tick;
                partialDeliveryHashes=0;
            }
            if (!fetchingResearchStock && (FinishProcess || SharedShift &&
                (expansion.BandOrder || expansion.FuelConstruction) && startedTurn>0 &&
                tick>=startedTurn && tick-startedTurn<18000)) return false;
            if (!fetchingResearchStock)
            {
                // Finish the belt before starting another walk for the same cargo.
                if (studyRoutes!=null || labBuilder!=null && (labBuilder.BuildingStudyBelt && !labBuilder.StockParked ||
                    plannedLab!=null && active.IsLabTech && active.Items.Length==1)) return false;
                if (Scaling && !studyStalled && lab!=null && active.IsLabTech && lab.Researching(active.ID)) return false;
                // Let the builder confirm the first actual sorter receipt. A
                // courier taking each cube immediately can otherwise make the
                // newly commissioned output look permanently empty.
                if (chain != null && chain.WaitingForStudyReceipt) return false;
                if (tick >= nextPassingPickup)
                {
                    nextPassingPickup = tick + 60;
                    if (TakePassingResearchItems())
                    {
                        Status = "증설 중 연구 자재 보충 · 근처 보관함에서 연구 재료 수거\n" + ConstructionStatus;
                        return true;
                    }
                }
                if (tick < nextDeliveryCheck) return false;
                // A new supplier must make forward progress between courier
                // trips. Never interrupt a delivery already carrying lab cargo.
                bool upgrading=chain!=null && chain.RecurringMatrix ||
                    expansion.Chain!=null && expansion.Chain.RecurringMatrix;
                if (upgrading && tick<nextTierDelivery) return false;
                if (!AutoBuilder.CanStartSurfaceOrder(player) ||
                    !expansion.CanPauseForDelivery ||
                    labBuilder != null && !labBuilder.CanPauseForDelivery ||
                    chain != null && !chain.CanPauseForDelivery) return false;
                // A construction worker may own only a single tick between successive walks.
                // Poll cheap order state until that point, then inspect inventory and routes.
                nextDeliveryCheck = tick + 60;
                if (upgrading) nextTierDelivery=tick+(MixedCampaignStudy() ? (studyStalled ? 180 : 600) : 1800);
                long hashes = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                // A powered lab can be waiting for its second color even while
                // every warehouse is full. Give surplus stock to the companion's
                // own lab until the new inlet works. Keep paid deliveries intact.
                bool bulk = research!=null && research.BulkReady(hashes,tick);
                SelectStudyReader(tick,hashes);
                long matched = !bulk && studyStalled && AutomationActor.IsCompanion && active.IsLabTech &&
                    active.Items != null && active.Items.Length > 1 && player.mecha.coreEnergy > 0 &&
                    (research == null || research.CanPauseForDelivery && !research.CarryingLabCargo) &&
                    !DirectDelivery(hashes) && !PreferLabDepot(tick) ? StudyCargo.MatchedBatch(player, active, hashes, Collectable) : 0;
                bool bridge = matched > 0;
                if (!bulk && !bridge && research != null && research.CanPauseForDelivery && research.SupplementLabResearch(tick, hashes))
                {
                    fetchingResearchStock = true;
                    deliveryStarted = tick;
                    partialDeliveryHashes = 0;
                    deliveryUntil = tick + 3600;
                    Status = research.Status + "\n" + ConstructionStatus;
                    return true;
                }
                bool mixedLabCargo = lab != null && lab.MixedDelivery(player,active,hashes) != null;
                if (!bulk && !bridge && !mixedLabCargo && research != null &&
                    research.HasResearchRunway(Scaling && active.Items.Contains(6002) ? research.DepotLead : 300)) return false;
                bool physicalLab = active.IsLabTech && lab != null && lab.Working();
                bool fullDelivery = true;
                long availableHashes = hashes;
                if (bridge || !physicalLab && AutomationActor.IsCompanion)
                {
                    long batch = StudyCargo.BatchLimit(active, hashes);
                    availableHashes = bridge ? matched : StudyCargo.LoadableHashes(player, active, batch, Collectable);
                    if (availableHashes <= 0 && !mixedLabCargo) return false;
                    fullDelivery = availableHashes == batch;
                }
                else
                {
                    // A physical lab can receive its items over separate trips.
                    for (int i = 0; i < active.Items.Length; i++)
                    {
                        int item = active.Items[i];
                        int cost = active.ItemPoints[i];
                        if (cost <= 0) continue;
                        long points = player.mecha.lab.itemPoints.GetCount(item);
                        long available = player.package.GetItemCount(item) + Collectable(item);
                        long units = ResearchSupply.ItemsNeeded(hashes, cost, points);
                        if (Math.Min(ResearchSupply.DeliveryBatch, units) > available) fullDelivery = false;
                        availableHashes = Math.Min(availableHashes, (points + available * 3600) / cost);
                    }
                }
                if (!bulk && !fullDelivery && !mixedLabCargo && (player.mecha.coreEnergy <= 0 || availableHashes < Math.Min(hashes, 300L * Math.Max(1, history.techSpeed)))) return false;
                if (research == null)
                {
                    if (player.mecha.coreEnergy <= 0 || availableHashes <= 0 && !mixedLabCargo) return false;
                    research = new AutoBuilder(active, KnownSources(), productionDemand, active.IsLabTech ? lab : null);
                }
                // Auto-managing the mecha can withdraw whole stacks from its backpack. Give
                // a powered lab its physical delivery before allocating any surplus to Icarus.
                partialDeliveryHashes = bulk || !bridge && (physicalLab || fullDelivery && (!active.IsLabTech || player.mecha.coreEnergy <= 0)) ? 0 : availableHashes;
                fetchingResearchStock = true;
                deliveryStarted = tick;
                deliveryUntil = tick + 3600;
            }
            // A courier can reach the first output while the same prepaid line
            // still has transfers outstanding. Never let that delivery start a
            // replacement industry before the earlier stock has been moved.
            research.ExpectedStudyItem = chain != null && chain.IsFundedStudyLot &&
                chain.StudyTech == active.ID ? lineItem : currentBatch == null ? 0 : currentBatch.Item;
            // A two-colour study can stop one hash short with the only
            // missing cube already in the worker's bag. Allow the same
            // physical idle-reader handoff as a mixed study on this turn.
            research.AutomaticDeliveryStudy=Scaling && history.TechUnlocked(1141) &&
                WorkingStudy(history.currentTech)
                ? history.currentTech : 0;
            try { research.TickResearchDelivery(partialDeliveryHashes); }
            catch (SurfaceRouteUnavailable error)
            {
                fetchingResearchStock = false;
                retryResearchRoute = tick + 600;
                Status = "연구 자재 운반을 보류하고 증설 재개 · " + error.Message + "\n" + ConstructionStatus;
                return true;
            }
            catch (ProductionSiteUnavailable error)
            {
                research.Dispose();
                research = new AutoBuilder(active, KnownSources(), productionDemand, active.IsLabTech ? lab : null);
                fetchingResearchStock = false;
                nextDeliveryCheck = tick + 3600;
                Status = "연구 자재 보충 경로 재검토 · " + error.Message + "\n" + ConstructionStatus;
                return true;
            }
            Status = "증설 중 연구 자재 보충 · " + research.Status + "\n" + ConstructionStatus;
            if (research.Complete || !research.CarryingLabCargo &&
                (research.ResearchRunsIndependently || (research.NoStudyCargo || tick >= deliveryUntil) && research.CanPauseForDelivery))
            {
                fetchingResearchStock = false;
                // Give the recurring Yellow installation a work interval
                // after each completed courier run. A carried delivery
                // always bypasses this timer, as does a change of study.
                bool scalingStudy=ScalingGravity();
                bool yellow=chain!=null && lineItem==6003 && chain.RecurringMatrix &&
                    history.TechUnlocked(1303) && MixedCampaignStudy();
                nextDeliveryCheck = tick + (scalingStudy && SharedShift && (expansion.Job!=null || chain!=null)
                    ? 18000 : scalingStudy ? GravityDeliveryInterval(history.dysonNodeLatitude>=15,studyStalled) :
                    yellow ? 14400 : MixedCampaignStudy() ? 300 : Scaling && history.TechUnlocked(1312) &&
                    (chain!=null || expansion.Job!=null) ? 1200 : 300);
                // A trickle of cubes must not hold up the factory that would
                // raise its rate. Building gets three times the last trip.
                StartBuildTurn(tick);
            }
            return true;
        }

        private long deliveryStarted, buildTurn, buildTurnEnd, buildSeen, lastBuildMove;

        // The walk back to a distant site does not count as building time.
        // Without this a courier call met the worker at every arrival and
        // the first part was never placed.
        private void StartBuildTurn(long tick)
        {
            if (!Scaling || !AutomationActor.IsCompanion || !HasSiteWork) return;
            buildTurn=BuildingTurn(tick-deliveryStarted);
            buildTurnEnd=tick+36000;
            buildSeen=lastBuildMove=tick;
        }

        // The hub kit is collected at home like any other order. Its worker
        // stood at the acid belt for one batch and was called away again.
        private bool HasSiteWork
        {
            get { return chain!=null || expansion.Job!=null || expedition!=null && player.factory==home.factory; }
        }

        private bool HoldForBuilder(long tick)
        {
            if (buildTurn<=0) return false;
            if (fetchingResearchStock || !Scaling || !AutomationActor.IsCompanion || !HasSiteWork ||
                tick>=buildTurnEnd || tick<buildSeen || research!=null && research.CarryingLabCargo)
            { buildTurn=0; return false; }
            if (player.currentOrder!=null || player.orders.orderCount>0 || player.movementState==EMovementState.Fly) lastBuildMove=tick;
            if (tick-lastBuildMove>=30) buildTurn-=Math.Min(60,tick-buildSeen);
            buildSeen=tick;
            return buildTurn>0;
        }

        internal static long BuildingTurn(long trip) { return trip<=600 ? 300 : Math.Min(18000,3*trip); }

        // A dry study needs another factory more than another handful of
        // cubes. The courier used to claim every gap here, so the survey that
        // could raise the supply stayed closed for as long as it was needed.
        private long nextStarvedSurvey;
        private bool StarvedSurveyDue(long tick)
        {
            if (!Scaling || !AutomationActor.IsCompanion || !studyStalled || tick<nextStarvedSurvey || tick-nextBackgroundSurvey<1800 ||
                active==null || !active.IsLabTech || history.currentTech!=active.ID || currentBatch!=null || fetchingResearchStock ||
                expansion.Job!=null || labBuilder!=null || chain!=null || expedition!=null || research.FiniteStudy ||
                !research.CanPauseForDelivery || research.CarryingLabCargo || research.HasCommittedConstruction ||
                research.PreparingResearchFactory || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextStarvedSurvey=tick+3600;
            return true;
        }

        // Flying is two and a half times as fast as walking, and the first
        // mechanical frame adds a sixth to both. Neither needs a cube, but
        // only an idle worker can pay for them. A Red line opened first kept
        // the worker on foot for two hours.
        private long nextDriveReview;
        private bool PromoteDrive(long tick)
        {
            if (tick<nextDriveReview || !Scaling || !AutomationActor.IsCompanion || !physicalLayerOnly || Phase==null || queueEdited ||
                temporaryStudy!=0 || player.factory!=home.factory || !history.TechUnlocked(1111) || history.TechUnlocked(1605) ||
                active==null || !active.IsLabTech || history.currentTech!=active.ID || automaticStudy!=active.ID ||
                history.techQueueLength!=1 || currentBatch!=null || fetchingResearchStock || research.FiniteStudy ||
                expansion.Job!=null || labBuilder!=null || chain!=null || expedition!=null || !research.CanPauseForDelivery ||
                research.CarryingLabCargo || research.HasCommittedConstruction || research.PreparingResearchFactory ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextDriveReview=tick+600;
            var drive=LDB.techs.Select(history.TechUnlocked(2901) ? 2201 : 2901);
            if (drive==null || !Phase.Early.Contains(drive.ID) || !EarlyEligible(drive) ||
                !AutoBuilder.QuoteMecha(drive,player,history)) return false;
            // The native history keeps the hashes already paid to the matrix study.
            int waiting=active.ID;
            history.RemoveTechInQueue(0);
            QueueAutomaticStudy(drive.ID);
            if (history.currentTech!=drive.ID)
            {
                if (history.currentTech==0) QueueAutomaticStudy(waiting);
                return false;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: drive first tick="+tick+" tech="+drive.ID+" waiting="+waiting);
            research.Dispose();
            RefreshForecast();
            ResetStudyPlanning();
            active=lastSelected=drive;
            selectedLevel=history.TechState(drive.ID).curLevel;
            research=new AutoBuilder(drive,KnownSources(),productionDemand,null) { AsQuoted=true, FiniteStudy=true };
            return true;
        }

        // The builder found its place and then could not pick up one part, because the bag was full.
        // That says nothing about the place or the rate. The builder empties the bag itself after a
        // minute. Until then the paid stages and the quote stay.
        private long cargoSince=-1,cargoSeen,refusalNote;
        private string refusalText;
        private bool HoldForRoom(ProductionSiteUnavailable error)
        {
            if (!error.CargoFull || error.BenchFull || !AutomationActor.IsCompanion) return false;
            long tick=GameMain.gameTick;
            if (cargoSince<0 || tick<cargoSeen || tick-cargoSeen>3600) cargoSince=tick;
            cargoSeen=tick;
            return tick-cargoSince<36000;
        }
        private void NoteRefusal(ProductionSiteUnavailable error)
        {
            long tick=GameMain.gameTick;
            string text=lineItem+"/"+error.Message;
            if (text==refusalText && tick>=refusalNote && tick-refusalNote<3600) return;
            refusalText=text; refusalNote=tick;
            UnityEngine.Debug.Log("DSP Layout Planner site search: chain refused tick="+tick+" item="+lineItem+" rate="+lineRate+
                " free="+StudyCargo.FreeSlots(player.package)+" full="+error.CargoFull+" study="+(active==null ? 0 : active.ID)+
                " reason="+error.Message.Replace('\n',' '));
        }

        // Native cycle totals survive a change of topic. Keep these separate
        // from the short, per-level windows used for repairs and deliveries.
        private sealed class OpeningPace
        {
            internal long Identity, Total, Since, Made;
            internal int Attempts, Healthy;
            internal int Empty, Samples, Producing;
            internal long Window;
            private readonly long[] minutes=new long[20];

            internal bool FasterThan(OpeningPace slow)
            {
                return Samples==20 && 3*Window>5*slow.Window;
            }

            internal void Measure(long tick,long made,bool stable,bool running)
            {
                if (!stable || made<0) { Samples=Producing=0; Window=0; return; }
                int slot=(int)(tick/3600%20);
                if (Samples==20) Window-=minutes[slot];
                else Samples++;
                minutes[slot]=made;
                Window+=made;
                Producing=running && made>0 ? Producing+1 : 0;
            }
        }
        private readonly OpeningPace[] openingPace={new OpeningPace(),new OpeningPace(),new OpeningPace()};
        private long openingSample, openingReview;
        private int openingShort;
        private int openingOther;

        private static long OpeningLabs(PlanetFactory f,int item,out long total,out bool running)
        {
            long identity=0;
            total=0; running=false;
            var sys=f.factorySystem;
            for (int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                var data=unit.recipeExecuteData;
                if (unit.id!=i || unit.researchMode || data==null || data.products==null || data.products.Length!=1 ||
                    data.products[0]!=item || data.productCounts==null || data.productCounts.Length!=1) continue;
                long generation=FactoryStock.Generation(f,unit.entityId);
                if (generation<=0)
                {
                    // Built by the companion, but not part of a claimed line.
                    if (FactoryStock.Foreign(f,unit.entityId)) continue;
                    generation=-unit.entityId;
                }
                identity=unchecked(identity*31+generation);
                total+=((long)unit.cycleCount+unit.extraCycleCount)*data.productCounts[0];
                running|=unit.produced!=null && unit.produced.Length>0 && unit.produced[0]<10 &&
                    FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,unit.entityId)>.95;
            }
            return identity;
        }

        private void SampleOpening(long tick)
        {
            if (tick==openingSample) return;
            int prior=openingShort, other=openingOther;
            openingShort=openingOther=0;
            if (tick<0 || tick>P.Deadline(1605)-90*3600 || history.TechUnlocked(1605) || !history.RecipeUnlocked(18) || home==null ||
                home.factory==null || home.factory.factorySystem==null || home.factory.powerSystem==null) return;
            var f=home.factory;
            var sys=f.factorySystem;
            if (sys.labPool==null) return;
            int shortCount=0;
            for (int k=0;k<openingPace.Length;k++)
            {
                long total;
                bool running;
                long identity=OpeningLabs(f,6001+k,out total,out running);
                var pace=openingPace[k];
                long made=total-pace.Total;
                bool stable=tick-openingSample==3600 && pace.Identity==identity && pace.Total>0;
                pace.Measure(tick,made,stable,running);
                pace.Healthy=stable && made>=30 ? pace.Healthy+1 : 0;
                if (!running || !stable || made<=0 || made>18)
                { pace.Since=tick; pace.Made=0; }
                else pace.Made+=made;
                pace.Total=total; pace.Identity=identity;
                if (tick-pace.Since<72000) continue;
                shortCount++;
                openingShort=6001+k;
            }
            openingSample=tick;
            bool legacy=tick<=P.Scheduled(1620000);
            if (shortCount!=1 || openingPace[1].Total<=0 || !legacy) openingShort=0;
            if (shortCount<2 || !legacy) CompareOpening();
            if (openingOther!=0 && (prior!=openingShort || other!=openingOther))
                UnityEngine.Debug.Log("DSP Layout Planner site search: opening pace item="+openingShort+
                    " rate="+openingPace[openingShort-6001].Window/20d+" other="+openingOther+
                    " rate="+openingPace[openingOther-6001].Window/20d+" since="+(tick-72000)+" tick="+tick);
        }

        private void CompareOpening()
        {
            if (chain!=null && (lineItem==6002 || lineItem==6003) || heldTier!=null ||
                expansion.WorkItem==6002 || expansion.WorkItem==6003 ||
                !openingPace.Any(p=>p.Producing>=20 && p.Window<=600)) return;
            int needed=0;
            foreach (int id in phaseA.Early)
            {
                var tech=LDB.techs.Select(id);
                if (tech==null || !tech.IsLabTech || tech.Items==null || ResearchDone(tech)) continue;
                foreach (int item in tech.Items)
                    if (item>=6001 && item<=6003) needed|=1<<(item-6001);
            }
            // The two slowest built colours suffice. A new or changed line
            // needs a full window before it can establish a relative deficit.
            int first=-1,second=-1;
            for (int k=0;k<openingPace.Length;k++)
            {
                var pace=openingPace[k];
                if ((needed&(1<<k))==0 || pace.Total<=0 && pace.Identity==0) continue;
                if (pace.Samples<20) return;
                if (first<0 || pace.Window<openingPace[first].Window)
                { second=first; first=k; }
                else if (second<0 || pace.Window<openingPace[second].Window) second=k;
            }
            if (second<0 || openingShort==6001+first || openingPace[first].Producing<20) return;
            // A single 30/min red line can still trail blue by a whole lab.
            // Check the outstanding bill and usable stock in StartOpeningRow.
            bool redGap=first==1 && second==0 && openingPace[first].Window<=600 &&
                openingPace[second].Window-openingPace[first].Window>=200;
            if (!redGap && (openingPace[first].Window>=600 || !openingPace[second].FasterThan(openingPace[first]))) return;
            openingShort=6001+first;
            openingOther=6001+second;
        }

        private bool StartOpeningRow(long tick,SurfaceOutlet[] sources)
        {
            int item=openingShort;
            var pace=openingPace[item-6001];
            bool relative=openingOther!=0;
            if (pace.Attempts>=2 || pace.Empty>=2 || tick<openingReview || tick<openingSample || tick-openingSample>=3600 ||
                tick>(relative ? P.Deadline(1605)-90*3600 : P.Scheduled(1620000)) || !Scaling || home==null ||
                Phase==null || history.TechUnlocked(1605) || relative && heldTier!=null ||
                active==null || !active.IsLabTech || active.ID!=history.currentTech || active.Items==null ||
                research==null || research.Complete || research.FiniteStudy ||
                currentBatch!=null || chain!=null || expansion.Job!=null || labBuilder!=null || expedition!=null ||
                fetchingResearchStock || research.CarryingLabCargo || !research.CanPauseForDelivery ||
                research.PreparingResearchFactory || research.HasCommittedConstruction || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            // A paid row does not give way, and the first yellow line waits behind it.
            if (relative && openingPace[2].Total<=0 && openingPace[2].Identity==0 && !tierReview.ContainsKey(6003) &&
                (history.RecipeUnlocked(27) || active.UnlockRecipes!=null && Array.IndexOf(active.UnlockRecipes,27)>=0)) return false;
            var f=player.factory;
            if (f==null || f!=home.factory || f.factoryStorage==null || f.factoryStorage.storagePool==null ||
                f.powerSystem==null || f.factorySystem==null || f.factorySystem.labPool==null) return false;
            openingReview=tick+3600;
            UnityEngine.Debug.Log("DSP Layout Planner site search: opening review item="+item+" tick="+tick+" active="+active.ID+
                " pace="+string.Join("|",openingPace.Select(q=>q.Total+":"+q.Made+":"+q.Healthy))+
                " stock="+StoredMatrixPoints(6001)/3600+"/"+StoredMatrixPoints(6002)/3600+"/"+StoredMatrixPoints(6003)/3600);
            if (StationSupply.HasOwnedHub(home) || !PlayerStock.Measured(f) ||
                !expansion.CanRelease(item) || !history.ItemUnlocked(2101)) return false;
            long total;
            bool running;
            if (OpeningLabs(f,item,out total,out running)!=pace.Identity || !running || total<pace.Total) return false;
            long since=relative ? openingSample-72000 : pace.Since;
            double rate=relative ? pace.Window/20d : pace.Made*3600d/(openingSample-since);
            if (relative && (OpeningLabs(f,openingOther,out total,out running)!=openingPace[openingOther-6001].Identity ||
                total<openingPace[openingOther-6001].Total)) return false;
            long stock=StoredMatrixPoints(item)/3600;
            // Stock protected for an existing research belt is not collectable.
            // Also accept five consecutive minutes at twice a starter pair's rate.
            if (stock>=40*rate || active.Items.Any(id=>id!=item && StoredMatrixPoints(id)<600L*3600 &&
                (id<6001 || id>6003 || openingPace[id-6001].Healthy<5 &&
                    !(relative && openingPace[id-6001].FasterThan(pace))))) return false;
            int index=Array.IndexOf(active.Items,item);
            if (index>=0 && (active.ItemPoints==null || index>=active.ItemPoints.Length ||
                active.ItemPoints[index]*history.techSpeed*Researchers(active)<=rate)) return false;
            // Only count the opening bill. Leave at least 90 minutes before
            // the station handoff for construction and productive operation.
            double due=0;
            foreach (int id in Phase.Early)
            {
                var tech=LDB.techs.Select(id);
                if (tech==null || !tech.IsLabTech || tech.Items==null || tech.ItemPoints==null || ResearchDone(tech)) continue;
                int slot=Array.IndexOf(tech.Items,item);
                if (slot>=0 && slot<tech.ItemPoints.Length)
                    due+=DysonForecast.HashesRemaining(tech,history.TechState(id))*(double)tech.ItemPoints[slot]/3600;
            }
            if (due-stock<(relative ? 90 : 120)*rate) return false;
            double addition=Math.Min(pace.Attempts==0 ? 30 : 15,45-rate);
            double limit;
            if (matrixRateLimits.TryGetValue(item,out limit)) addition=Math.Min(addition,limit);
            if (addition<1 || PlayerStock.Stands(f,item,addition)) return false;
            // Reserve an empty survey until the first native receipt. Two
            // fruitless surveys also end this colour's work across reloads.
            ++pace.Empty;
            openingReview=tick+72000;
            bool started=expansion.OpeningRow(item,addition,sources);
            UnityEngine.Debug.Log("DSP Layout Planner site search: opening short item="+item+" rate="+rate+
                " wanted="+(rate+addition)+" since="+since+" tick="+tick+" net="+(due-stock)+
                " attempt="+(pace.Attempts+1)+" next="+(started ? "chain+"+expansion.Chain.PlannedRate : "fallback")+
                " paid="+pace.Attempts+" empty="+pace.Empty);
            return started;
        }

        private void TickExpansionJob()
        {
            var row=phaseA==null ? null : phaseA.OpeningQuote;
            if (row==null || row!=expansion.Job) { expansion.Job.Tick(); return; }
            int item=expansion.WorkItem;
            try { row.TickOpening(); }
            finally
            {
                if (row.OpeningPlaced())
                {
                    phaseA.OpeningQuote=null;
                    var pace=openingPace[item-6001];
                    --pace.Empty;
                    ++pace.Attempts;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: opening paid item="+item+
                        " attempt="+pace.Attempts+" tick="+GameMain.gameTick);
                }
            }
        }

        private void SurveyDuringStudy()
        {
            nextBackgroundSurvey = GameMain.gameTick + 300;
            backgroundNote = null;
            var sources = KnownSources();
            double nextRate, extraLabMinutes;
            labBuilder=StudyRow(sources);
            if (labBuilder!=null) return;
            if (studySweep) { nextBackgroundSurvey=GameMain.gameTick-1800; nextStarvedSurvey=0; return; }
            if (Scaling && PrepareYellowFreight(sources)) return;
            if (Scaling && expansion.ExtendRefinery(player,sources))
            { Status+="\n"+expansion.Status; return; }
            if (openingShort!=0 && StartOpeningRow(GameMain.gameTick,sources))
            { Status+="\n"+expansion.Status; return; }
            if (Scaling && (!history.TechUnlocked(1605) ||
                history.TechUnlocked(1312) && !history.TechUnlocked(1141) && !expansion.KitDue() &&
                StationSupply.HasOwnedHub(home) && PaidLaunchTicks(active)>=7200) && PrepareNextMatrix(sources))
            { Status+="\n"+MatrixStatus; return; }
            bool requiredKit=!Scaling || expansion.KitDue();
            bool spareTime=!Scaling || !history.TechUnlocked(1111) || history.TechUnlocked(1605) ||
                PaidLaunchTicks(active)>=1200;
            if (AutomationActor.IsCompanion && requiredKit && expansion.NextSupplier(sources))
            {
                Status+="\n"+expansion.Status;
                return;
            }
            int nextMatrix = BackgroundPriority(sources, out nextRate, out extraLabMinutes);
            if (launchOrder==null && preparation != null && launchImprovesSchedule != null && GameMain.gameTick >= nextPreparationSurvey)
            {
                nextPreparationSurvey = GameMain.gameTick + 1800;
                double hashes = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                double window = hashes / (3600 * Math.Max(1, history.techSpeed) * Math.Max(1, Researchers(active)));
                if (preparation.TryPrepareLaunchers(sources, window, launchImprovesSchedule))
                { Status += "\n응력 연구와 발사대 건설 병행"; return; }
            }
            if (lab == null && active.IsLabTech && GameMain.gameTick >= nextParallelLabSurvey)
            {
                attemptedLabBuild = true;
                bool buildFirst = FirstLabNeeded(sources);
                nextParallelLabSurvey = GameMain.gameTick + 3600;
                labBuilder = PlanIdleLabPower(sources);
                if (labBuilder == null && buildFirst) labBuilder = ResearchLab.Plan(player, active, sources, out plannedLab);
            }
            else if (lab != null && lab.Working() && active.IsLabTech && active.Items != null && active.Items.Length > 0)
            {
                if (GameMain.gameTick >= nextParallelLabSurvey)
                {
                    nextParallelLabSurvey = GameMain.gameTick + 3600;
                    long left = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
                    labBuilder = PlanExistingLab(sources) ?? PlanFundedLab(sources,left);
                    if (labBuilder == null && extraLabMinutes > 0 && lab.CanExpandResearch(active) && active.Items.All(id => lab.FeedRate(id) > 0))
                        labBuilder = Scaling ? lab.PlanAdditional(player,active,sources,extraLabMinutes,
                            PayingFeed(active),NextFloorSpeed(active),out plannedLab) :
                            lab.PlanAdditional(player, active, sources, extraLabMinutes, out plannedLab);
                }
                if (labBuilder == null) labBuilder = PlanMissingInlet(lab, sources);
            }
            if (labBuilder != null) Status += "\n" + labBuilder.Status;
            else if (FirstLaunchProvisioned())
                Status += "\n첫 다이슨 발전 설비 확보 · 선행 연구 큐브 보급 중";
            else if (Scaling && !launchUrgent && nextMatrix==0 && history.TechUnlocked(1522) &&
                preparation!=null && preparation.EmptyOpenBank() &&
                (OfferLaunchProduction(sources) || TryLaunchTurn(sources,GameMain.gameTick,false))) return;
            else if (AssignColonyMill(sources)) return;
            else if (nextMatrix==0 && preparation!=null && GameMain.gameTick>=nextLaunchLine &&
                preparation.EmptyOpenBank() && OfferLaunchProduction(sources)) return;
            else if (TryLaunchTurn(sources,GameMain.gameTick,launchUrgent || nextMatrix>=6001 && nextMatrix<=6005)) return;
            else if (nextMatrix==0 && OfferLaunchProduction(sources)) return;
            else if ((!Scaling || nextMatrix==0) && PrepareNextMatrix(sources))
                Status += "\n"+MatrixStatus;
            else if (spareTime && !requiredKit && nextMatrix==0 && expansion.NextSupplier(sources))
                Status+="\n"+expansion.Status;
            else if ((spareTime || nextMatrix!=0 || requiredKit) &&
                expansion.NextDuringResearch(active.ID, sources, nextMatrix, nextRate))
                Status += "\n" + expansion.Status;
            else
            {
                backgroundNote=expansion.Status;
                OfferSpareTurn(nextBackgroundSurvey);
            }
        }

        private string ConstructionStatus
        {
            get { return expansion.Job != null ? expansion.Status : labBuilder != null ? labBuilder.Status :
                chain!=null ? chain.Status : Support==null ? null : Support.Status; }
        }

        // Native auto-supply can already have taken a full color into the mecha lab.
        // Pricing another whole-level load in that situation sends the worker back
        // to the same warehouse before it ever collects the missing color.
        private bool DirectDelivery(long hashes)
        {
            return lab!=null && lab.DirectStudy(active.ID) && lab.MixedDelivery(player,active,hashes)!=null;
        }

        private bool MixedCampaignStudy()
        {
            return Scaling && active!=null && WorkingStudy(active.ID) &&
                active.IsLabTech &&
                active.Items!=null && active.Items.Length>=2 &&
                (history.TechUnlocked(1126) || history.TechUnlocked(1312) && (active.ID==1125 || active.ID==1126));
        }

        private void SelectStudyReader(long tick,long hashes)
        {
            // A new reader would drop the depot this large load is meant for.
            if (research!=null && research.BulkReady(hashes,tick)) return;
            bool early=active!=null && Phase!=null && (studyStalled || history.TechUnlocked(1605) && lastRunningResearchers<2) && active.Items!=null &&
                active.Items.Contains(6003) && !history.TechUnlocked(1142) && CampaignStudy(active.ID);
            bool mixed=early || MixedCampaignStudy();
            bool parallel=mixed || Scaling && WorkingStudy(active.ID) &&
                active.Items!=null && active.Items.Any(i=>i==6004 || i==6005) && hashes>=3600 &&
                lastRunningResearchers<3;
            if ((!studyStalled && !parallel) || tick<nextReaderSet || !active.IsLabTech || active.Items==null ||
                active.Items.Length<2 || !AutomationActor.IsCompanion || player.factory!=home.factory ||
                !AutoBuilder.CanStartSurfaceOrder(player) || research!=null && (!research.CanPauseForDelivery ||
                research.CarryingLabCargo || research.HasCommittedConstruction || research.PreparingResearchFactory)) return;
            nextReaderSet=tick+(mixed ? 60 : 300);
            // A working shared depot can batch the three early colors. Keep that
            // destination through Yellow studies instead of choosing a new floor
            // on each dry pulse. Reconcile split balances for the later tiers.
            if (!mixed && history.TechUnlocked(1312) && active.Items.All(id=>id<6004) &&
                lab!=null && lab.StorageEntity>0 && lab.ReadyFor(active.ID)) return;
            var reader=mixed && hashes>3600 ? ResearchLab.BufferedReader(player,active,lab) : null;
            if (mixed && (early || studyStalled || lab!=null && lab.Pinned))
                reader=ResearchLab.FundedReader(player,active,hashes,lab,reader) ?? reader;
            if (early && reader==null) return;
            if (reader==null)
                reader=parallel ? ResearchLab.ParallelReader(player,active,hashes,lab,true) :
                    ResearchLab.DirectReader(player,active,hashes,lab);
            if (reader==null || reader==lab) return;
            // FinishIdleReader already delivers one missing color to an
            // idle base served by the opening depot. Keep its bulk pickup
            // when it can reach that same floor. Upper floors and later
            // tiers need their own destination.
            if (!early && !history.TechUnlocked(1312) && active.Items.All(id=>id<6004) &&
                lab!=null && lab.ServesDirectly(reader,active)) return;
            if(active.ID==1605 && reader.Buffered && studyStalled)
                UnityEngine.Debug.Log("DSP Layout Planner site search: study tick="+tick+" matched reader="+reader.Entity+
                    " chest="+reader.StorageEntity+" blueRate="+reader.FeedRate(6001));
            lab=reader;
            if (research!=null) research.UseResearchLab(reader);
        }

        private long StalledStudyWindow(long tick)
        {
            if (MixedCampaignStudy() && tick>=nextReaderSet)
                SelectStudyReader(tick,DysonForecast.HashesRemaining(active,history.TechState(active.ID)));
            if (!studyStalled || !AutomationActor.IsCompanion || active == null ||
                history.currentTech != active.ID || active.Items == null || active.Items.Length < 2 ||
                player.mecha.coreEnergy <= 0 || research.PreparingResearchFactory || research.CarryingLabCargo)
            {
                nextStudyStockCheck = stalledStudyWindow = 0;
                return 0;
            }
            if (!research.CanPauseForDelivery)
            {
                // AdvanceStartupResearch can run in the very tick a walk ends.
                // Keep the missing-color goal through that pickup, then quote again.
                nextStudyStockCheck = 0;
                return stalledStudyWindow;
            }
            if (tick < nextStudyStockCheck) return stalledStudyWindow;
            nextStudyStockCheck = tick + 60;
            long hashes = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
            SelectStudyReader(tick,hashes);
            if (research.BulkReady(hashes,tick) || DirectDelivery(hashes)) return stalledStudyWindow=0;
            return stalledStudyWindow = PreferLabDepot(tick) ? 0 : StudyCargo.MatchedBatch(player, active, hashes, Collectable);
        }

        // The mecha cannot return spent matrix points to a ground lab.
        // When neither side has been funded yet, let the powered depot take
        // an actual mixed batch before auto-management takes whole stacks.
        private bool PreferLabDepot(long tick)
        {
            return lab != null && lab.StorageEntity > 0 && lab.Working() &&
                (research == null || research.CanDeliverToLab(lab, tick)) &&
                    (!active.Items.Any(id => player.mecha.lab.itemPoints.GetCount(id) > 0) ||
                     research!=null && research.PreferStockedLab(DysonForecast.HashesRemaining(active,history.TechState(active.ID)),tick));
        }

        private bool TakePassingResearchItems()
        {
            if (player.mecha.coreEnergy <= 0 || active.Items == null || active.Items.Length == 0 ||
                active.IsLabTech && (lab != null && lab.Working() || active.Items.Any(id => Array.IndexOf(LabComponent.matrixIds, id) < 0))) return false;
            var items = active.Items;
            var costs = active.ItemPoints;
            long remaining = DysonForecast.HashesRemaining(active, history.TechState(active.ID));
            long goal = StudyCargo.BatchLimit(active, remaining);
            if (goal <= 0) return false;
            if (AutoBuilder.MechaCanStudy(player, active, Math.Min(goal, 300L * Math.Max(1, history.techSpeed))))
            {
                if (!history.autoManageLabItems) EnableStudyFromCargo();
                return false;
            }
            var factory = player.factory;
            int dedicated = lab == null ? 0 : lab.StorageEntity;
            var nearby = MallStock.In(factory).Where(box => box.Entity != dedicated && Array.IndexOf(items, box.Item) >= 0 &&
                (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude <= 64f &&
                box.PickupCount(factory) >= (box.Exports == 0 ? 1 : 12)).ToArray();
            if (nearby.Length == 0) return false;
            goal = StudyCargo.LoadableHashes(player, active, goal,
                id => MallStock.CollectableOutside(factory, id, dedicated));
            if (goal <= 0) return false;
            bool took = false;
            foreach (var box in nearby)
            {
                int index = Array.IndexOf(items, box.Item);
                int units = (int)ResearchSupply.ItemsNeeded(goal, costs[index], StudyCargo.HeldPoints(player, box.Item));
                if (units<=0) continue;
                int taken=MallStock.Take(player,box,StudyCargo.Pickup(player,active,box,units));
                if (taken<=0) continue;
                took=true;
                if (box.Item>=6001 && box.Item<=6005)
                    UnityEngine.Debug.Log("DSP Layout Planner site search: cube pickup tick="+GameMain.gameTick+
                        " topic="+active.ID+" via=passing box="+box.Entity+" item="+box.Item+" count="+taken);
            }
            if (took && AutoBuilder.MechaCanStudy(player, active, 1)) EnableStudyFromCargo();
            return took;
        }

        private void EnableStudyFromCargo()
        {
            if (research == null) research = new AutoBuilder(active, KnownSources(), productionDemand, active.IsLabTech ? lab : null);
            research.EnableCarriedResearch();
        }

        private void ContinueFundedResearch()
        {
            // A workshop can take longer to build than the technology it was started under.
            // A paid matrix supply can keep researching while Icarus is still walking or building.
            if (launchOrder!=null && queueEdited) return;
            if (history.techQueueLength!=0 || GameMain.gameTick<nextBackgroundSurvey) return;
            // An own supply line holds the builder that picks the next topic
            // in the foreground. The laboratories must not wait for it.
            bool aside=active==null && Phase!=null && Scaling && history.TechUnlocked(1111) && !history.TechUnlocked(1605) &&
                Support!=null && Support.Expanding && !queueEdited && history.currentTech==0 && research==null && chain==null &&
                labBuilder==null && expansion.Job==null && expansion.Freight==null && expedition==null &&
                player.factory==home.factory;
            if (aside)
            {
                if (lastSelected!=null && (ResearchDone(lastSelected) || history.TechState(lastSelected.ID).curLevel!=selectedLevel))
                {
                    RefreshForecast();
                    lastSelected=null;
                }
            }
            else if (active==null)
            {
                // The previous study can finish just before a district repair is started.
                if (!Scaling || !history.TechUnlocked(1605) || queueEdited || history.currentTech!=0 ||
                    expansion.Job==null || expansion.Freight!=null || research!=null || chain!=null ||
                    labBuilder!=null || expedition!=null || player.factory!=home.factory ||
                    !expansion.CanPauseForDelivery || !AutoBuilder.CanStartSurfaceOrder(player)) return;
                if (lastSelected!=null && ResearchDone(lastSelected))
                {
                    RefreshForecast();
                    lastSelected=null;
                }
            }
            else if (!ResearchDone(active) && history.TechState(active.ID).curLevel==selectedLevel) return;

            nextBackgroundSurvey = GameMain.gameTick + 300;
            bool canDeliver = (expansion.Job != null || labBuilder != null || chain != null || aside) && expansion.Freight == null && player.factory == home.factory;
            var eligible = technologies.Where(tech => !ResearchDone(tech) && history.CanEnqueueTech(tech.ID)).ToArray();
            bool critical=Scaling && history.TechUnlocked(1111) && !history.TechUnlocked(1605);
            var funded = critical ? eligible : eligible.Where(tech => FundedInBackground(tech, canDeliver)).ToArray();
            if (funded.Length == 0) funded = StudiesWithFirstBatch(eligible, canDeliver);
            else if (!critical && Scaling && canDeliver && history.TechUnlocked(1132) &&
                !history.TechUnlocked(1312) && StationSupply.HasOwnedHub(home))
            {
                int gate=history.TechUnlocked(1133) ? 1312 : 1133;
                var batch=eligible.Where(t=>t.ID==gate && !funded.Contains(t)).ToArray();
                if (batch.Length>0) funded=funded.Concat(StudiesWithFirstBatch(batch,true)).ToArray();
            }
            TechProto firstPurple=null;
            if (canDeliver && Scaling && history.TechUnlocked(1312) && !queueEdited)
            {
                var gates=eligible.Where(t=>CampaignRank(t.ID)<int.MaxValue &&
                    StudyParents(t).All(history.TechUnlocked)).ToArray();
                var extra=gates.Where(t=>!funded.Contains(t)).ToArray();
                if (extra.Length>0) funded=funded.Concat(StudiesWithFirstBatch(extra,true)).ToArray();
                // Both ore services and the recipe exist. Give the live
                // Purple project its own study instead of starting a long
                // Yellow bill that can keep redirecting its worker.
                if (physicalLayerOnly && history.TechUnlocked(1125) && history.TechUnlocked(1126) &&
                    !history.TechUnlocked(1303) && RemoteIndustry.Current.OreDock(home,1003) &&
                    RemoteIndustry.Current.OreDock(home,1004) && history.ItemUnlocked(6004) &&
                    (chain==null || lineItem==6004 || chain.CanPauseForDelivery))
                {
                    int gate=history.TechUnlocked(1141) ? 1303 : 1141;
                    firstPurple=gates.FirstOrDefault(t=>t.ID==gate && t.IsLabTech &&
                        t.Items!=null && t.Items.Contains(6004) && SupplyPrerequisite(t,new HashSet<int>())==null);
                }
            }
            if (Scaling && physicalLayerOnly && canDeliver && !queueEdited && history.TechUnlocked(1312) &&
                RemoteIndustry.Current.OreDock(home,1003) && RemoteIndustry.Current.OreDock(home,1004) &&
                !ResearchDone(LDB.techs.Select(1523)))
            {
                var gate=eligible.Where(t=>CampaignRank(t.ID)<=SphereStudyRank(1523) && t.IsLabTech &&
                    StudyParents(t).All(history.TechUnlocked) && SupplyPrerequisite(t,new HashSet<int>())==null)
                    .OrderBy(t=>CampaignRank(t.ID)).FirstOrDefault();
                if (gate!=null) firstPurple=gate;
            }
            // Spend cubes already in stock on the drone fleet before the large
            // rows. A running study and an unpaid bill both keep their turn.
            // Keep the crystal studies in control until the recurring Yellow line is paid.
            if (canDeliver && Scaling && physicalLayerOnly && history.TechUnlocked(1605) && history.currentTech==0 &&
                (PaidTier(6003)>0 || history.TechUnlocked(1126)) &&
                !queueEdited && temporaryStudy==0 && player.factory==home.factory)
            {
                var fleet=FleetStudies.Select(LDB.techs.Select)
                    .FirstOrDefault(t=>t!=null && !ResearchDone(t) && HasModule(t) && history.CanEnqueueTech(t.ID) &&
                        StudyParents(t).All(history.TechUnlocked) && t.IsLabTech && FundedInBackground(t,true));
                if (fleet!=null) firstPurple=fleet;
            }
            if (funded.Length==0 && firstPurple==null) return;
            var mobility = FirstDriveStudy();
            if (mobility != null && eligible.Any(t => t.ID == mobility.ID) && !funded.Any(t => t.ID == mobility.ID)) return;
            queueDecision = null;
            // The stress readers cannot spend a five-colour set before the
            // first cube. Pay short construction upgrades out of existing
            // Blue/Red stock while the recurring installation is in flight.
            if (chain!=null && chain.RecurringMatrix && lineItem==6005 && physicalLayerOnly && Scaling &&
                history.TechUnlocked(1522) && PaidTier(6005)<=0 && history.currentTech==0 &&
                !queueEdited && temporaryStudy==0 && player.factory==home.factory)
            {
                var drone=new[]{2601,2602}.Select(LDB.techs.Select)
                    .FirstOrDefault(t=>t!=null && !ResearchDone(t) && history.CanEnqueueTech(t.ID) &&
                        StudyParents(t).All(history.TechUnlocked) && t.IsLabTech &&
                        FundedInBackground(t,true));
                if (drone!=null) firstPurple=drone;
            }
            var next = firstPurple ?? SelectStudy(funded, true, canDeliver);
            // A kept cube line holds the builder that used to pick the next
            // study in the foreground. Belt-fed labs can start it unpaid.
            if (next==null && critical && canDeliver && (aside || chain!=null && chain.Carried) && !queueEdited && Phase!=null &&
                history.currentTech==0)
                next=eligible.Where(t=>t.IsLabTech && Phase.Early.Contains(t.ID) && EarlyEligible(t))
                    .OrderBy(t=>EarlyPosition(t.ID)).ThenBy(t=>Phase.Early.IndexOf(t.ID)).FirstOrDefault();
            if (next == null) return;
            QueueAutomaticStudy(next.ID);
            if (!canDeliver || history.currentTech != next.ID) return;

            // The construction worker keeps its order. Only the research delivery
            // changes owner when the native queue advances to a funded technology.
            if (research != null) research.Dispose();
            research = null;
            RefreshForecast();
            ResetStudyPlanning();
            active = lastSelected = next;
            selectedLevel = history.TechState(next.ID).curLevel;
            if (next.IsLabTech && (lab == null || !lab.Working())) lab = ResearchLab.Find(player);
            research = new AutoBuilder(next, KnownSources(), productionDemand, next.IsLabTech ? lab : null);
        }

        private TechProto FirstDriveStudy()
        {
            if (!AutomationActor.IsCompanion || player.mecha.thrusterLevel > 0 || !history.TechUnlocked(1111) ||
                history.TechUnlocked(2901) || !technologies.Any(t => t.ID == 2901)) return null;
            foreach (int id in new[] { 2101, 1805, 2901 })
            {
                if (history.TechUnlocked(id)) continue;
                return history.CanEnqueueTech(id) ? LDB.techs.Select(id) : null;
            }
            return null;
        }

        private long sourcesTick=-1;
        private PlanetFactory sourcesFactory;
        private SurfaceOutlet[] tickSources;
        private SurfaceOutlet[] KnownSources()
        {
            if(sourcesTick==GameMain.gameTick && sourcesFactory==player.factory && tickSources!=null) return tickSources;
            var result=supplies.Concat(FactoryStock.In(player.factory)).Where(candidate => FactoryStock.Available(player.factory, candidate))
                .GroupBy(candidate => candidate.EntityId).Select(FactoryStock.Preferred).ToArray();
            sourcesTick=GameMain.gameTick;
            sourcesFactory=player.factory;
            return tickSources=result;
        }

        private long Collectable(int item)
        {
            // The selected lab's Points already includes its dedicated input chest and sorter.
            int dedicated = lab != null && lab.Working() ? lab.StorageEntity : 0;
            return MallStock.CollectableOutside(player.factory, item, dedicated);
        }

        private long PhysicalStock(int item)
        {
            return player.package.GetItemCount(item) + MallStock.Count(player.factory, item);
        }

        private long ResearchStock(int item)
        {
            long stock = Collectable(item);
            if (Array.IndexOf(LabComponent.matrixIds,item) < 0) return stock;
            int dedicated = lab != null && lab.Working() ? lab.StorageEntity : 0;
            return stock + ResearchLab.ReservedMatrixStock(player.factory,item,dedicated);
        }

        private double Researchers(TechProto tech)
        {
            double workers = player.mecha.coreEnergy > 0 ? 1 : 0;
            if (!tech.IsLabTech) return workers;
            var factory = player.factory;
            var system = factory.factorySystem;
            for (int i = 1; i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id != i || !unit.researchMode) continue;
                if (!(lab != null && lab.Entity == unit.entityId) && !unit.replicating &&
                    !tech.Items.All(color => FactoryStock.ResearchRate(factory, unit.entityId, color) > 0)) continue;
                workers += FactorySurvey.NetworkFraction(factory.powerSystem, unit.pcId, unit.entityId);
            }
            return workers;
        }

        private int EarlyDeficit(List<ResearchSupply.Study> studies,List<ResearchSupply.ColorFeed> feeds,out double rate)
        {
            rate=0;
            int first=0;
            foreach (var feed in feeds.Where(f=>f.Item>=6001 && f.Item<=6003 && f.Unlock==0))
            {
                long cumulative=0,setup=double.IsInfinity(feed.Setup) ? 2052000L :
                    (long)Math.Ceiling(3600*Math.Max(0,feed.Setup));
                double required=0;
                long firstYellow=0,secondYellow=0;
                foreach (var study in studies.Where(s=>Phase.Early.Contains(s.Tech)))
                {
                    long units;
                    if (!study.Materials.TryGetValue(feed.Item,out units)) continue;
                    if (study.Tech==1414) firstYellow=units;
                    if (study.Tech==1605) secondYellow=units;
                    cumulative+=units;
                    long due=P.Deadline(study.Tech);
                    required=Math.Max(required,P.PrefixRate(cumulative,(long)feed.Stock,0,due,GameMain.gameTick,setup,
                        feed.LineRate>0 ? (long)Math.Ceiling(3600/feed.LineRate) : 0));
                }
                if (feed.Item==6003)
                {
                    var claims=P.Yellow((long)feed.Stock,firstYellow,secondYellow);
                    if (claims[0]+claims[1]>=firstYellow+secondYellow) continue;
                }
                double measured;
                if (Scaling && feed.Item==6002 && required>0)
                    required=Math.Max(required,verified.TryGetValue(6002,out measured) && measured>=24 ? 70 : 30);
                if (required<=0 || feed.Supply>=required) continue;
                if (Phase.FlowBlocked(feed.Item)) continue;
                var steps=feed.Item==6001 ? new[]{20.0,40} : feed.Item==6002 ? new[]{10.0,30,40,70} : new[]{7.5,15,30,40};
                double step=steps.FirstOrDefault(s=>s>=required);
                double extra=(step>0 ? step : steps.Last())-feed.Supply,limit;
                if (matrixRateLimits.TryGetValue(feed.Item,out limit)) extra=Math.Min(extra,limit);
                if (extra<=0) continue;
                expansion.MatrixExpansion[feed.Item]=extra;
                if (extra>rate) { first=feed.Item; rate=extra; }
            }
            return first;
        }

        private double MatrixSupply(int item, SurfaceOutlet[] known)
        {
            var factory = player.factory;
            // The survey allocates sorter withdrawals first. Only a belt tail's actual
            // unclaimed remainder can be added to material already routed to a lab or box.
            double flow = FactoryStock.SpareOutputs(factory, item).Sum(o => o.PerMinute);
            flow += MallStock.Reserves(factory).Where(b => b.Item == item).Sum(b => FactoryStock.BoxRate(factory, b.Entity));
            var system = factory.factorySystem;
            for (int i = 1; i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id == i && unit.researchMode && FactorySurvey.NetworkFraction(factory.powerSystem, unit.pcId, unit.entityId) > 0)
                    flow += FactoryStock.ResearchRate(factory, unit.entityId, item);
            }
            if (Phase!=null)
            {
                bool blocked;
                flow=Phase.Sustained(item,flow,out blocked);
            }
            return flow;
        }

        // Absolute campaign time. Repeated reviews do not move the finish line.
        internal int MatrixProfile { get; set; } // 0 = automatic, or fixed 30/40/60
        private static long StressStart { get { return P.Scheduled(26L*216000); } }
        private static long StressFinish { get { return P.Scheduled(36L*216000); } }
        private long stressAnchor=StressStart, stressOpeningHashes, budgetTick=-1;
        private int stressLevel, budgetTech, budgetLevel;
        private readonly Dictionary<Tuple<int,int>,double> levelRelease=new Dictionary<Tuple<int,int>,double>();
        private readonly Dictionary<int,ResearchSupply.Deadline> deadlines=new Dictionary<int,ResearchSupply.Deadline>();
        private readonly Dictionary<int,double> verified=new Dictionary<int,double>();
        private readonly Dictionary<int,long> failedAt=new Dictionary<int,long>();
        private readonly ResearchSupply.RestoreGate restore=new ResearchSupply.RestoreGate();
        private readonly Dictionary<int,PhaseAState.ContinuousColor> watches=new Dictionary<int,PhaseAState.ContinuousColor>();
        private bool Reopen(int item)
        {
            if (item<=0) return true;
            if (!expansion.ReleaseMatrixCap(item)) return false;
            matrixRateLimits.Remove(item); sizedMatrices.Remove(item); matrixFallback.Remove(item);
            failedAt.Remove(item);
            return true;
        }
        private void RememberLimit(int item)
        {
            PhaseAState.ContinuousColor row;
            if (!watches.TryGetValue(item,out row)) return;
            failedAt[item]=++row.Generation;
            row.Refills=0; row.Consumed=false;
        }

        private List<ResearchSupply.Due> Bills(List<ResearchSupply.Study> studies,long now)
        {
            var bills=new List<ResearchSupply.Due>();
            var mandatory=studies.Where(s=>!freightUpgrades.Contains(s.Tech)).ToArray();
            var stress=mandatory.Where(s=>s.Tech==DysonForecast.StressTech).ToArray();
            if (stress.Length>0 && stress[0].Level!=stressLevel)
            {
                stressLevel=stress[0].Level;
                stressAnchor=stressLevel>1 ? Math.Min(StressFinish,Math.Max(StressStart,now)) : StressStart;
                stressOpeningHashes=stress[0].Hashes;
            }
            // Uploaded hashes reduce the bill on each review. Only a completed
            // level changes the weights that assigned its absolute deadline.
            long stressHashes=stress.Length==0 ? 0 : stressOpeningHashes+stress.Skip(1).Sum(s=>s.Hashes), done=0;
            long earlier=mandatory.Where(s=>s.Tech!=DysonForecast.StressTech).Sum(s=>s.Hashes), advanced=0;
            foreach (var stage in mandatory)
            {
                long due;
                if (stage.Tech==DysonForecast.StressTech)
                {
                    done+=stage.Level==stressLevel ? stressOpeningHashes : stage.Hashes;
                    due=stressAnchor+(long)((decimal)(StressFinish-stressAnchor)*done/Math.Max(1,stressHashes));
                }
                else
                {
                    advanced+=stage.Hashes;
                    long early=P.Deadline(stage.Tech);
                    long start=P.Scheduled(2052000L);
                    due=early<long.MaxValue ? early : start+(long)((decimal)(StressStart-start)*advanced/Math.Max(1,earlier));
                }
                bills.Add(new ResearchSupply.Due(stage.Tech,stage.Level,Math.Min(StressFinish,due),stage.Materials));
            }
            return bills;
        }

        private void PlanContinuous(TechProto tech,SurfaceOutlet[] known)
        {
            if (!Scaling || tech==null || !tech.IsLabTech || Phase==null || !history.ItemUnlocked(2901)) return;
            long tick=GameMain.gameTick;
            int level=history.TechState(tech.ID).curLevel;
            if (budgetTick==tick && budgetTech==tech.ID && budgetLevel==level) return;
            budgetTick=tick; budgetTech=tech.ID; budgetLevel=level;
            deadlines.Clear(); expansion.Continuous.Clear(); verified.Clear();
            List<ResearchSupply.Study> stages;
            List<ResearchSupply.ColorFeed> feeds;
            StudySchedule(known,out stages,out feeds,firstStudy:tech);
            var bills=Bills(stages,tick);
            foreach (var feed in feeds.Where(c=>c.Item>=6001 && c.Item<=6005))
            {
                int item=feed.Item;
                long free=Math.Max(0,(long)feed.Stock-FactoryStock.InstallationNeeds(home.factory).Due(item));
                long net=bills.Sum(s=>s.Net.ContainsKey(item)?s.Net[item]:0);
                if (net<=free || feed.Unlock!=0 || !history.RecipeUnlocked(LDB.items.Select(item).maincraft.ID))
                {
                    Phase.EndRate(item); watches.Remove(item);
                    continue;
                }
                PhaseAState.ContinuousColor row;
                watches.TryGetValue(item,out row);
                double flow=row==null || row.Recent.Count<2 || Phase.FlowBlocked(item) ? 0 :
                    Math.Min(feed.Supply,Math.Min(row.Measured(1,m=>m.Made),row.Measured(2,m=>m.Made)));
                if (!(flow>0) || double.IsInfinity(flow)) flow=0;
                verified[item]=flow;
                // No speculative inbound credit. Paid points were spent once by StudySchedule.
                long lead=flow>0 || double.IsInfinity(feed.Setup) ? 0 : (long)Math.Ceiling(3600*Math.Max(0,feed.Setup));
                var deadline=deadlines[item]=ResearchSupply.DeadlineRate(item,tick,lead,free,bills,NoArrivals,flow,0);
                int floor=MatrixProfile==30 || MatrixProfile==40 || MatrixProfile==60 ? MatrixProfile :
                    deadline.NeedRate>40 ? 60 : tick>=StressStart || deadline.NeedRate>30 ? 40 : 30;
                double step=row==null ? Math.Min(20,feed.LineRate) : row.Target;
                if (step<=0) step=feed.LineRate;
                if (row!=null && row.Recent.Count>=2 && !row.Cold && flow>=.8*step)
                    step=step<20 ? 20 : step<30 ? 30 : step<40 ? 40 : 60;
                if (MatrixProfile==0) floor=Math.Max(40,floor);
                if (item==6002 && flow>0 || item>=6003 && history.TechUnlocked(1605))
                    step=Math.Max(step,flow>=24 ? 40 : 30);
                step=Math.Min(floor,step);
                if (item==6002 && !history.TechUnlocked(1605) && (flow>0 || row!=null && row.Target==60)) step=60;
                if (step<=0) continue;
                if (row==null && deadline.NeedRate>60)
                    UnityEngine.Debug.Log("DSP research demand above 60/min item="+item+" need="+deadline.NeedRate+
                        " tech="+deadline.Tech+" level="+deadline.Level+" overdue="+deadline.Overdue);
                watches[item]=row=Phase.WatchRate(item,step);
                long failed;
                if (failedAt.TryGetValue(item,out failed) && expansion.CanRelease(item) &&
                    restore.Take(item,failed,row.Generation,row.Refills,row.Consumed,chain!=null || labBuilder!=null || expansion.Job!=null))
                    Reopen(item);
                if (item<=6002 && history.TechUnlocked(1605) && free>=400 ||
                    item==6002 && !history.TechUnlocked(1605) && free>=400 && flow>0 ||
                    row.Recent.Count<2 || Phase.FlowBlocked(item) || flow>=step || net-free<=ResearchSupply.DeliveryBatch ||
                    row.Recent.Reverse().Take(2).Any(m=>m.Saturated>=m.Requested*.8) || matrixFallback.Contains(item)) continue;
                if ((row.Cold || item==6002 && feed.Supply>0) && flow<=0) { FactoryStock.Changed(home.factory); continue; }
                double limit,gap=step-flow;
                if (matrixRateLimits.TryGetValue(item,out limit)) gap=Math.Min(gap,limit);
                if (gap>0) expansion.Continuous[item]=gap;
            }
            foreach (int item in watches.Keys.Where(id=>!deadlines.ContainsKey(id)).ToArray())
            { Phase.EndRate(item); watches.Remove(item); }
        }

        private double[] PayingFeed(TechProto tech)
        {
            if (SharedShift && tech.Items.Length==5 && tech.ID==DysonForecast.StressTech)
            {
                var f=home.factory;
                var labs=f.factorySystem;
                double sets=0;
                for (int j=1;j<labs.labCursor;j++)
                {
                    var l=labs.labPool[j];
                    if (l.id!=j || !l.researchMode || l.techId!=tech.ID) continue;
                    double powered=FactorySurvey.NetworkFraction(f.powerSystem,l.pcId,l.entityId);
                    sets+=Math.Min(20d*history.techSpeed*powered,
                        tech.Items.Min(i=>FactoryStock.ResearchRate(f,l.entityId,i)));
                }
                return tech.Items.Select(i=>verified.ContainsKey(i) ? Math.Min(sets,verified[i]) : 0d).ToArray();
            }
            return tech.Items.Select(item=>{
                double capacity;
                if (!verified.TryGetValue(item,out capacity)) return 0;
                var sys=home.factory.factorySystem;
                double routed=0;
                for (int i=1;i<sys.labCursor;i++)
                {
                    var unit=sys.labPool[i];
                    if (unit.id==i && unit.researchMode &&
                        FactorySurvey.NetworkFraction(home.factory.powerSystem,unit.pcId,unit.entityId)>.1)
                        routed+=FactoryStock.ResearchRate(home.factory,unit.entityId,item);
                }
                return Math.Min(capacity,routed);
            }).ToArray();
        }
        internal static double ReaderBid(double speed,double paying,bool parallel)
        {
            // Admit a second physical reader when a half-reader of spare
            // supply is verified. Forecasts still use measured throughput.
            double working=Math.Max(1,paying);
            return Math.Max(1,speed)*(working+(parallel && working<3 ? .5 : 1));
        }

        private double NextFloorSpeed(TechProto tech)
        {
            var f=home.factory;
            double paying=0;
            for (int i=1;i<f.factorySystem.labCursor;i++)
            {
                var unit=f.factorySystem.labPool[i];
                if (unit.id==i && unit.researchMode && unit.techId==tech.ID && unit.replicating)
                    paying+=FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,unit.entityId);
            }
            return ReaderBid(history.techSpeed,paying,Scaling && WorkingStudy(tech.ID) &&
                tech.Items!=null && tech.Items.Any(id=>id==6004 || id==6005));
        }

        private int ReservePriority(TechProto tech, SurfaceOutlet[] known, out double rate)
        {
            rate = 0;
            expansion.MatrixExpansion.Clear();
            PlanContinuous(tech,known);
            if (Scaling) foreach (var need in expansion.Continuous) expansion.MatrixExpansion[need.Key]=need.Value;
            if (!AutomationActor.IsCompanion || tech == null || !tech.IsLabTech || tech.Items == null ||
                tech.ItemPoints == null || tech.Items.Length != tech.ItemPoints.Length ||
                !history.ItemUnlocked(2901) || !history.ItemUnlocked(2001) || !history.ItemUnlocked(2011)) return 0;
            double speed = history.techSpeed * Researchers(tech);
            if (speed <= 0) return 0;
            bool stalled=studyStalled && tech==active && history.currentTech==tech.ID;
            var reserves = new List<ResearchSupply.Reserve>();
            for (int i=0; i<tech.Items.Length; i++)
            {
                int item = tech.Items[i];
                var proto = LDB.items.Select(item);
                if (proto == null || proto.maincraft == null || proto.maincraft.Type != ERecipeType.Research ||
                    !history.RecipeUnlocked(proto.maincraft.ID) || !stalled && matrixFallback.Contains(item)) continue;
                long demand;
                productionDemand.TryGetValue(item,out demand);
                long stock = ResearchStock(item) + player.package.GetItemCount(item);
                long left = MissingItems(tech,item) + player.package.GetItemCount(item);
                // Forecast demand is net of stock and already includes the current study.
                double draw = tech.ItemPoints[i]*speed;
                reserves.Add(new ResearchSupply.Reserve { Item = item, Stock = stock, Draw = draw,
                    Funded = stalled && tech.ItemPoints[i]>0 ? StoredMatrixPoints(item)/tech.ItemPoints[i] : 0,
                    Flow = MatrixSupply(item,known), Current = left, Remaining = Math.Max(left, Math.Min(demand+stock,draw*10)) });
            }
            if (Phase!=null) reserves.RemoveAll(c=>Phase.FlowBlocked(c.Item));
            int urgent=ResearchSupply.BlockingMaterial(reserves,stalled,out rate);
            if(urgent!=0)
            {
                double limit;
                if(matrixRateLimits.TryGetValue(urgent,out limit)) rate=Math.Min(rate,limit);
                expansion.MatrixExpansion[urgent]=rate;
                return urgent;
            }
            if(stalled) reserves.RemoveAll(c=>matrixFallback.Contains(c.Item));
            ResearchSupply.FocusOnCurrent(reserves);
            int selected = ResearchSupply.Replenish(reserves,out rate);
            if (selected != 0)
            {
                var c = reserves.First(v=>v.Item==selected);
                foreach (var reserve in reserves)
                {
                    double addition,limit;
                    if (ResearchSupply.Replenish(new[] { reserve },out addition)==0) continue;
                    if (matrixRateLimits.TryGetValue(reserve.Item,out limit)) addition=Math.Min(addition,limit);
                    expansion.MatrixExpansion[reserve.Item]=addition;
                }
                rate=expansion.MatrixExpansion[selected];
                MatrixStatus = string.Format("{0} · 공급 {1:0.#} / 소비 목표 {2:0.#}개/분 · 증설 목표 +{3:0.#}개/분",
                    LayoutPlanner.ItemName(selected),c.Flow,c.Draw,rate);
            }
            else MatrixStatus = null;
            if (Scaling && expansion.Continuous.Count>0)
            {
                foreach (var need in expansion.Continuous) expansion.MatrixExpansion[need.Key]=need.Value;
                if (selected==0) selected=expansion.Continuous.Keys.OrderByDescending(i=>deadlines[i].ContinuousGap).ThenBy(i=>i).First();
                rate=expansion.MatrixExpansion[selected];
            }
            return selected;
        }

        private int MatrixPriority(TechProto tech, SurfaceOutlet[] known, out double rate)
        {
            int reserve = ReservePriority(tech,known,out rate);
            if (reserve > 0) return reserve;
            rate = 0;
            if (!tech.IsLabTech || tech.Items == null || !history.ItemUnlocked(2001) || !history.ItemUnlocked(2011) ||
                !history.ItemUnlocked(2901)) return 0;
            double compute = 3600 * history.techSpeed * Researchers(tech);
            if (compute <= 0) return 0;
            var colors = tech.Items.Where(item => {
                if (Phase!=null && Phase.FlowBlocked(item)) return false;
                var proto = LDB.items.Select(item);
                return proto != null && proto.maincraft != null && proto.maincraft.Type == ERecipeType.Research &&
                    history.RecipeUnlocked(proto.maincraft.ID) && (!ReferenceEquals(tech, active) || !matrixFallback.Contains(item));
            }).Select(item => new ResearchSupply.MatrixNeed(item, Math.Max(0, MissingItems(tech, item) - ResearchStock(item)),
                MatrixSupply(item, known))).ToArray();
            long hashes = DysonForecast.HashesRemaining(tech, history.TechState(tech.ID));
            int selected = ResearchSupply.LimitingMatrix(colors, hashes / compute, out rate);
            if (selected == 0) return 0;
            var color = colors.First(c => c.Item == selected);
            long campaign;
            productionDemand.TryGetValue(selected, out campaign);
            if (Math.Max(color.Units, campaign) <= ResearchSupply.DeliveryBatch &&
                (!AutomationActor.IsCompanion || color.Supply > 0)) { rate = 0; return 0; }
            return selected;
        }

        // A worker can be carrying a whole first production batch after a supply
        // run, even before a single warehouse has been filled. Check the near
        // inputs first so an empty backpack doesn't trigger a deep recipe search.
        private bool HasStudyInputs(RecipeProto recipe)
        {
            if (!AutomationActor.IsCompanion || recipe.Items == null) return false;
            foreach (int part in recipe.Items)
            {
                if (player.package.GetItemCount(part) > 0) return true;
                var component = LDB.items.Select(part);
                var make = component == null ? null : component.maincraft;
                if (make != null && make.Items != null && make.Items.Any(id => player.package.GetItemCount(id) > 0)) return true;
            }
            return false;
        }

        private ProductionChain PlanMatrixLine(RecipeProto recipe, int item, long quantity, double rate, SurfaceOutlet[] known)
        {
            return MatrixOrder(recipe,item,quantity,rate,known,false);
        }

        private ProductionChain MatrixOrder(RecipeProto recipe,int item,long quantity,double rate,SurfaceOutlet[] known,bool spareWindow)
        {
            // One laboratory can get the first colour moving. Start within
            // the unclaimed feed of the circuit / coil (or fuel) workshops,
            // then let the normal research forecast buy additional rows.
            if (AutomationActor.IsCompanion && (item == 6001 || item == 6002) &&
                history.ItemUnlocked(2901) && MatrixSupply(item, known) <= 0)
            {
                var labItem = LDB.items.Select(2901);
                int output = Array.IndexOf(recipe.Results, item);
                if (output >= 0 && labItem != null && LayoutPlanner.Supports(labItem, recipe))
                {
                    double one = LayoutPlanner.CyclesPerMinute(labItem, recipe) * recipe.ResultCounts[output];
                    var inputs = new SurfaceSupply(home, history, known.Where(o => o.SelfFed && !o.Finite).ToArray());
                    rate = Math.Min(rate, Math.Max(1, inputs.FirstWorkshopRate(recipe, item, one)));
                }
            }
            // A small, newly powered orbital frame can supply less than one
            // photon per minute. Price one real receiver outlet at its current
            // capacity instead of rounding that input up to a full unit/minute.
            if (item == PhotonSupply.White && AutomationActor.IsCompanion)
            {
                double photons = known.Where(o => (o.ItemId == PhotonSupply.Item || o.ItemId == PhotonSupply.Antimatter) && !o.Finite && o.SelfFed)
                    .Select(o => o.PerMinute).DefaultIfEmpty(0).Max();
                if (photons > 0 && photons < 1) rate = Math.Min(rate, photons);
            }
            bool sustained=Scaling && !spareWindow && expansion.Continuous.ContainsKey(item) && optionalMatrix==0;
            if (sustained)
            {
                rate=FactoryExpansion.ContinuousRate(recipe,item,rate,double.MaxValue);
                if (rate<=0) return null;
            }
            double requested = rate;
            bool depot = history.ItemUnlocked(2101) && !LDB.items.Select(item).IsFluid;
            // A repeat study review must not displace the gravity installation
            // with a finite starter or quote 2,000 sets against one short lane.
            bool gravity=item==6005 && CommissioningGravity();
            // CommissionTier owns the only direct-gas starter exception.
            // A retry must quote whole floors against actual free outlets.
            if (gravity && StressShift(GameMain.gameTick,history.currentTech))
                rate=requested=Math.Min(15,Math.Max(5,Math.Floor(rate/5)*5));
            var openingLot = !gravity && depot && !fundedStudyLots.Contains(item) && !shipments.Tried(item) && MatrixSupply(item, known) <= 0 &&
                (HasStudyInputs(recipe) || MallStock.In(player.factory).Any(b => b.PickupCount(player.factory) > 0))
                ? FirstFundedLot(recipe, item, quantity, rate, known) : null;
            bool useImportedBatch = quantity >= ResearchSupply.DeliveryBatch && studyFreightTried.Count != 0;
            bool continuous = true;
            while (rate > 0)
            {
                try
                {
                    long units = continuous ? (depot ? Math.Max(quantity, MallStock.Target(item)) : quantity) :
                        Math.Min(quantity, ResearchSupply.DeliveryBatch);
                    if (spareWindow) units=Math.Min(quantity,units);
                    if (continuous && (sustained || gravity)) units=Math.Min(quantity,(long)Math.Ceiling(rate*10));
                    var planned = new ProductionChain(Phase, recipe, item, rate, known, units,
                        unlockedOnly: true, continuous: continuous, stockFinalProduct: depot);
                    if (!continuous && depot) planned = planned.SizeForCompanionShipment(quantity);
                    // A non-recurring chain without a freight source cannot supply
                    // the next batch. It may be identical to the fully paid first
                    // lot. A tie must not discard both and start handcrafting.
                    bool needsFreight = !continuous && !planned.UsesOffworldOre && !useImportedBatch &&
                        !ResumesOpeningYellow(planned, recipe, item);
                    // A small opening study may be fully payable before its
                    // permanent upstream factories can deliver the first cube.
                    long forecast;
                    bool recurring = continuous && AutomationActor.IsCompanion && (sustained ||
                        (item == 6001 || item == 6002) && productionDemand.TryGetValue(item, out forecast) && forecast > quantity);
                    if (openingLot != null && (needsFreight || EarlierStudyDelivery(openingLot, planned, recurring ? quantity : 0)))
                    {
                        planned.Dispose();
                        return StartFundedLot(openingLot);
                    }
                    if (openingLot != null) openingLot.Dispose();
                    if (needsFreight) { planned.Dispose(); return null; }
                    if (!continuous && depot && quantity >= ResearchSupply.DeliveryBatch) importedMatrixBatches.Add(item);
                    lineRate = rate;
                    return planned;
                }
                catch (MissingFactoryFeed need)
                {
                    if (openingLot != null) return StartFundedLot(openingLot);
                    if (quantity < ResearchSupply.DeliveryBatch)
                    {
                        if (gravity && StressShift(GameMain.gameTick,history.currentTech)) break;
                        if (rate <= 1) break;
                        rate = item==6003 && rate==7.5 ? 5 : Math.Max(1, rate / 2);
                        continue;
                    }
                    if (!studyFreightTried.Contains(need.Material)) throw;
                    if (gravity || !continuous || !depot || !useImportedBatch) break;
                    continuous = false;
                    rate = requested;
                }
                catch (ProductionSiteUnavailable)
                {
                    if (gravity && StressShift(GameMain.gameTick,history.currentTech))
                    {
                        if (rate<=5) break;
                        rate-=5;
                    }
                    else if (rate > 1) rate = item==6003 && rate==7.5 ? 5 : Math.Max(1, rate / 2);
                    // Before ILS unlock, the research bill can still justify a local factory
                    // supplied from a paid Icarus shipment. Size its inlet for one delivery.
                    else if (!gravity && continuous && depot && quantity > 0 && (!history.ItemUnlocked(StationSupply.StationItem) || useImportedBatch))
                    { continuous = false; rate = requested; }
                    else break;
                }
            }
            return openingLot == null ? null : StartFundedLot(openingLot);
        }

        // A restart can fall between two rows of the first yellow order. The ore of that
        // order is already in the paid titanium rows, so what is left needs no shipment.
        // Without this plan only handcraft remains, which cost two hours in the tests.
        private bool ResumesOpeningYellow(ProductionChain lot, RecipeProto recipe, int item)
        {
            if (item != 6003 || !Scaling || history.TechUnlocked(1605) || !lot.DrawsOn(1106, 1118)) return false;
            var system = player.factory.factorySystem;
            for (int i = 1; i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id == i && !unit.researchMode && unit.recipeId == recipe.ID &&
                    !ConstructionRecovery.Unfinished(player.factory, unit.entityId)) return false;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: opening yellow resumed units=" + lot.LotSize +
                " rate=" + lot.PlannedRate + " tick=" + GameMain.gameTick);
            return true;
        }

        private bool EarlierStudyDelivery(ProductionChain lot, ProductionChain sustained, long openingDemand)
        {
            if (openingDemand > 0)
            {
                // Never repeat this shortcut once a producer exists. Later
                // studies need a sustained supply even if the first lot ran dry.
                if (lot.LotSize < openingDemand) return false;
                var system = player.factory.factorySystem;
                for (int i = 1; i < system.labCursor; i++)
                {
                    var labUnit = system.labPool[i];
                    if (labUnit.id == i && !labUnit.researchMode && labUnit.recipeId == lot.TargetRecipe.ID) return false;
                }
            }
            // Compare the time to deliver the same quantity, including equipment preparation,
            // placement, interplanetary inputs, the first production cycle and the remaining run.
            var unlocked = new Dictionary<int, double>();
            var first = lot.DescribeStudyLot(player);
            if (openingDemand > 0 && first.Stages.Length != 1) return false;
            var continuous = sustained.DescribeStudyLot(player);
            double lotTime = first.FirstDelivery(unlocked) + (lot.LotSize - 1) / lot.PlannedRate;
            double sustainedTime = continuous.FirstDelivery(unlocked) + (lot.LotSize - 1) / sustained.PlannedRate;
            return lotTime < sustainedTime;
        }

        private ProductionChain FirstFundedLot(RecipeProto recipe, int item, long quantity, double rate, SurfaceOutlet[] known)
        {
            long units = Math.Min(quantity, ResearchSupply.DeliveryBatch);
            if (units <= 0) return null;
            while (rate > 0)
            {
                try
                {
                    var lot = ProductionChain.FundedStudyLot(recipe, item, rate, known, units);
                    if (lot.UsesStockedInput()) return lot;
                    lot.Dispose();
                }
                catch (ProductionSiteUnavailable) { }
                if (rate <= 1) break;
                rate = Math.Max(1, rate / 2);
            }
            return null;
        }

        private ProductionChain StartFundedLot(ProductionChain lot)
        {
            lineRate = lot.PlannedRate;
            return lot;
        }

        private void StartMatrixFreight(MissingFactoryFeed need, SurfaceOutlet[] known)
        {
            // Reducing the matrix rate cannot create an absent ore inlet. Commission the
            // same paid supply project a continuous workshop uses, then replan its consumer.
            BindShipment();
            if (!studyFreightTried.Add(need.Material))
            {
                ReplanMatrixShipment(need);
                return;
            }
            try
            {
                // Buy the first matrix train separately from all the future
                // rocket, expansion and fleet demand on this ore.
                double first=Scaling && history.TechUnlocked(1605) && (need.Material==1003 || need.Material==1004)
                    && RemoteIndustry.Current.OreDock(home,need.Material) ? (need.Material==1004 ? 240 : 300) : 0;
                expedition=first>0 ? StationSupply.Connect(need.Material,need.Units,known,first) :
                    StationSupply.Recurring(need,known);
                matrixFreight = true;
                Status = (active==null ? "" : active.name) + " 연구 자재 수입 · " + expedition.Status;
            }
            catch (ProductionSiteUnavailable error) { ReplanMatrixShipment(error); }
        }

        private void RetireChangedReceiver(ProductionSiteUnavailable error)
        {
            var failed=expedition;
            expedition=null;
            ForgetTrip(failed);
            if (failed!=null) failed.Dispose();
            ResumeHome(null);
            nextTick=GameMain.gameTick+60;
            Status=error.Message;
        }

        private void ReplanMatrixShipment(ProductionSiteUnavailable error)
        {
            bool current=ShipmentCurrent();
            var failed=matrixFreight ? expedition : null;
            if (failed!=null)
            {
                expedition=null;
                ForgetTrip(failed);
            }
            matrixFreight=false;
            freightTopic=freightLevel=0;
            if (failed!=null) failed.Dispose();
            if (!current)
            {
                ResumeHome(null);
                Status="종료된 연구의 수입 경로 해제 · "+error.Message;
                return;
            }
            if (chain != null) { chain.Dispose(); chain = null; }
            sizedMatrices.Remove(lineItem);
            optionalMatrix = 0;
            nextTick = GameMain.gameTick + 60;
            Status = (active==null ? "" : active.name) + " 연구 자재 · 입고 가능한 물량으로 생산망 재계산 · " + error.Message;
        }

        private bool NeedsImportedMatrixLine(int item, SurfaceOutlet[] known)
        {
            return importedMatrixBatches.Contains(item) && active!=null && active.Items!=null && Array.IndexOf(active.Items,item)>=0 &&
                MissingItems(active, item) - Collectable(item) >= ResearchSupply.DeliveryBatch &&
                MatrixSupply(item, known) <= 0;
        }

        private void HandleMatrixFallback(int item)
        {
            optionalMatrix = 0;
            chain.Dispose();
            chain = null;
            // The normal, smaller and rearranged belt quotes have failed.
            // Give stocked ingredients one chance to run a real laboratory
            // before falling back to the existing supply or hand forge.
            if (active.Items==null || !active.Items.Contains(item))
            {
                tierReview[item]=GameMain.gameTick+36000;
                return;
            }
            if (TryCarryStudyInputs(item,lineRate)) return;
            RememberLimit(item);
            matrixFallback.Add(item);
            nextShipmentCheck=0;
            Status = active.name + " 연구 · 기존 공급으로 " + LayoutPlanner.ItemName(item) + " 확보 중";
        }

        private long MissingItems(TechProto tech, int item)
        {
            // ReservePriority may suggest a continuous row for a future
            // topic. It has no price or outstanding bill on this level.
            int index = tech==null || tech.Items==null ? -1 : Array.IndexOf(tech.Items, item);
            if (index<0 || tech.ItemPoints==null || tech.ItemPoints.Length!=tech.Items.Length) return 0;
            TechState state = history.TechState(tech.ID);
            long hashes = DysonForecast.HashesRemaining(tech, state);
            var system = player.factory.factorySystem;
            if (tech.IsLabTech && system != null)
                for (int i = 1; i < system.labCursor && hashes > 0; i++)
                {
                    var unit = system.labPool[i];
                    if (unit.id != i || !unit.researchMode || unit.matrixServed == null || lab != null && unit.entityId == lab.Entity ||
                        FactorySurvey.NetworkFraction(player.factory.powerSystem, unit.pcId, unit.entityId) <= 0) continue;
                    hashes -= Math.Min(hashes, ResearchSupply.FundedHashes(tech.ItemPoints, c => {
                        int k = Array.IndexOf(LabComponent.matrixIds, tech.Items[c]);
                        return k < 0 ? 0 : unit.matrixServed[k];
                    }));
                }
            long remaining;
            if (tech.IsLabTech && lab != null && lab.Working())
            {
                long[] mecha = tech.Items.Select(id => (long)player.mecha.lab.itemPoints.GetCount(id)).ToArray();
                long[] laboratory = tech.Items.Select(lab.Points).ToArray();
                long share = ResearchSupply.LabShare(hashes, tech.ItemPoints, mecha, laboratory);
                remaining = ResearchSupply.ItemsNeeded(share, tech.ItemPoints[index], laboratory[index]) +
                    ResearchSupply.ItemsNeeded(hashes - share, tech.ItemPoints[index], mecha[index]);
            }
            else remaining = ResearchSupply.ItemsNeeded(hashes, tech.ItemPoints[index], player.mecha.lab.itemPoints.GetCount(item));
            return Math.Max(0, remaining - player.package.GetItemCount(item));
        }

        private bool ResearchDone(TechProto tech)
        {
            if (tech.ID != DysonForecast.StressTech) return history.TechUnlocked(tech.ID);
            // A player can queue extra levels independently of our minimum.
            int latitude = history.currentTech == tech.ID ? FullSpherePlan.RequiredLatitude : targetLatitude;
            return history.dysonNodeLatitude >= latitude;
        }

        private bool CanAcquireByHand(int item)
        {
            ItemProto proto = LDB.items.Select(item);
            return (proto != null && proto.handcraft != null && proto.handcraft.Handcraft && history.RecipeUnlocked(proto.handcraft.ID)) ||
                LDB.veins.dataArray.Any(vein => vein != null && vein.ID != (int)EVeinType.Oil && vein.MiningItem == item);
        }

        public void Dispose()
        {
            StopTidying();
            if (bench!=null) bench.Dispose();
            if(localFreight!=null && localFreight.Blocks!=null) localFreight.Blocks.Close();
            if (localFreight!=null && localFreight.Busy) localFreight.Finish();
            if (phaseA != null)
            {
                phaseA.ClearBills();
                var owner=RemoteIndustry.Current;
                if (owner!=null && owner.Campaign==phaseA) owner.Campaign=null;
            }
            CancelFeedRun();
            if (bufferTrip!=null) bufferTrip.Dispose();
            if (yellowSearch!=null) yellowSearch.Dispose();
            if (studyRoutes!=null) studyRoutes.Dispose();
            if (matrixRun != null) matrixRun.Dispose();
            if (exitWalk != null) exitWalk.Dispose();
            if (receiverBuilder != null) receiverBuilder.Dispose();
            EndTemporaryStudy();
            ConstructionRecovery.StudyQueue(game,0,0);
            if (heldTier!=null) { heldTier.Dispose(); heldTier=null; }
            expansion.ReleaseScaleRows();
            if (expansion.Job != null) expansion.Job.Dispose();
            if (labBuilder != null)
                labBuilder.Dispose();
            if (labRecovery != null)
                labRecovery.Dispose();
            if (research != null)
                research.Dispose();
            if (chain != null)
                chain.Dispose();
            if (launch != null)
                launch.Dispose();
            if (preparation != null)
                preparation.Dispose();
            if (terrainOrder!=null) terrainOrder.Dispose();
            if (heldStation!=null) heldStation.Dispose();
            if (stagedCollector!=null) stagedCollector.Dispose();
            if (expedition != null)
                expedition.Dispose();
        }

        // feed(lab entity, item) returns only assigned, verified physical arrivals for this horizon.
        private ResearchSupply.AwayStudy AwayAccount(TechProto t,int previous,bool mandatory,
            Func<int,int,IEnumerable<ResearchSupply.Arrival>> feed,long horizon=300)
        {
            var state=history.TechState(t.ID);
            var a=new ResearchSupply.AwayStudy {Previous=previous, Tech=t.ID, Level=state.curLevel,
                Left=DysonForecast.HashesRemaining(t,state), Speed=history.techSpeed, Costs=t.ItemPoints,
                Mandatory=mandatory, Explicit=(t.PreTechs??new int[0]).All(history.TechUnlocked),
                Implicit=(t.PreTechsImplicit??new int[0]).All(history.TechUnlocked), CanEnqueue=history.CanEnqueueTech(t.ID)};
            if(!t.IsLabTech || t.Items==null || t.ItemPoints==null || t.Items.Length!=t.ItemPoints.Length ||
                a.Speed<=0 || t.ItemPoints.Any(k=>k<=0)) return a;
            int[] colors=t.Items.Select(id=>Array.IndexOf(LabComponent.matrixIds,id)).ToArray();
            long hashes=Math.Min(a.Left,checked(horizon*a.Speed));
            var f=home.factory;
            var system=f.factorySystem;
            for(int i=1;i<system.labCursor;i++) {
                var unit=system.labPool[i];
                if(unit.id!=i || !unit.researchMode || unit.matrixServed==null ||
                    unit.entityId<=0 || unit.entityId>=f.entityCursor || f.entityPool[unit.entityId].id!=unit.entityId ||
                    f.entityPool[unit.entityId].labId!=i || LabStack.BaseEntity(f,unit.entityId)<=0 ||
                    colors.Any(k=>k<0 || k>=unit.matrixServed.Length) ||
                    FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,unit.entityId)<.1) continue;
                var row=new long[colors.Length];
                for(int j=0;j<row.Length;j++)
                    row[j]=ResearchSupply.GuaranteedPoints(unit.matrixServed[colors[j]],a.Costs[j],a.Speed,hashes,
                        feed(unit.entityId,t.Items[j]));
                a.Powered.Add(row);
            }
            return a;
        }

        // Live adapters rebuild both snapshots on recheck. Selection may surface an optional tech.
        private string TryFundAwayStudy(Func<ResearchSupply.AwayWindow> window,
            Func<TechProto,ResearchSupply.AwayStudy> funding, Func<TechProto,bool> coversTrip)
        {
            if(!physicalLayerOnly || !AutomationActor.IsCompanion || RemoteIndustry.Current==null ||
                player.factory!=home.factory || AutomationActor.Planet!=home || player.sailing ||
                InterplanetaryFlight.LandingPending(player)) return "travel";
            var w=window();
            if(history.currentTech!=0 || history.techQueueLength!=0 || w.Edited || w.Queue!=0) return "manualQueue";
            if(!w.Home || w.Mining || temporaryStudy!=0) return w.Home ? "actorPrerequisite" : "travel";
            long now=GameMain.gameTick;
            var pool=new List<TechProto>();
            string reason="actorPrerequisite";
            foreach(var t in technologies) {
                if(!t.IsLabTech || ResearchDone(t) || ImprovesResearchSpeed(t) ||
                    freightUpgrades.Contains(t.ID) || !history.CanEnqueueTech(t.ID) ||
                    !(t.PreTechs??new int[0]).Concat(t.PreTechsImplicit??new int[0]).All(history.TechUnlocked)) continue;
                var ledger=funding(t);
                string result=ResearchSupply.AwayDecision(w,ledger,now);
                if (result=="dryLab" && gapTopic==0)
                {
                    gapTopic=t.ID; gapLevel=ledger.Level;
                    gapColor=t.Items.Where((id,i)=>!ledger.Powered.Any(p=>p[i]>=
                        Math.Min(ledger.Left,300L*ledger.Speed)*ledger.Costs[i])).FirstOrDefault();
                }
                if(result=="enqueue") pool.Add(t);
                if(result=="fundedIdle" || result=="dryLab" && reason!="fundedIdle") reason=result;
            }
            if(pool.Count==0) return reason;
            var full=pool.Where(coversTrip).ToArray();
            var choices=(full.Length>0 ? full : pool.ToArray()).OrderByDescending(t=>FundedInBackground(t,false)).ToArray();
            var oldDecision=queueDecision;
            TechProto chosen;
            try { chosen=SelectStudy(choices,true,false); }
            finally { queueDecision=oldDecision; }
            if(!choices.Contains(chosen)) chosen=choices[0];
            var fresh=window();
            if(history.currentTech!=0 || history.techQueueLength!=0 || fresh.Edited) return "manualQueue";
            var account=funding(chosen);
            string gate=ResearchSupply.AwayDecision(fresh,account,now);
            if(gate!="enqueue") return gate;
            if(account.Tech!=chosen.ID || account.Level!=history.TechState(chosen.ID).curLevel ||
                ResearchDone(chosen) || !history.CanEnqueueTech(chosen.ID)) return "actorPrerequisite";
            gapTopic=chosen.ID; gapLevel=account.Level; gapColor=0;
            QueueAutomaticStudy(chosen.ID);
            return history.currentTech==chosen.ID ? "queued" : "fundedIdle";
        }
    }
}
