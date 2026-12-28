using P = DspLayoutPlanner.PhaseADecisions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class DysonForecast
    {
        private const int Rocket = 1503;
        private const int Sail = 1501;
        private const int Silo = 2312;
        private const int Ejector = 2311;
        internal const int StressTech = 1523;
        internal const int MissionTech = 1508;
        private readonly GameHistoryData history = GameMain.history;
        private readonly Player player = AutomationActor.Current;
        private readonly Dictionary<int, RecipeProto[]> recipes;
        private readonly HashSet<int> deposits;
        private readonly Dictionary<int, long> inventory = new Dictionary<int, long>();
        private readonly Dictionary<int, long> warehouseStock = new Dictionary<int, long>();
        private readonly Dictionary<int, List<KeyValuePair<Vector3, int>>> depots =
            new Dictionary<int, List<KeyValuePair<Vector3, int>>>();
        private SurfaceWalkMap warehousePaths;
        private readonly Dictionary<int, long> researchPoints = new Dictionary<int, long>();
        private readonly Dictionary<int, long[]> labPoints = new Dictionary<int, long[]>();
        private readonly Dictionary<int, long> raw = new Dictionary<int, long>();
        private readonly Dictionary<int, long> production = new Dictionary<int, long>();
        internal Dictionary<int, long> ScheduledConsumption { get; private set; }
        internal Dictionary<int,Dictionary<int,long>> StudyConsumption { get; private set; }
        private int activeStudy;
        private readonly HashSet<int> technologies = new HashSet<int>();
        private readonly List<TechProto> researchOrder = new List<TechProto>();
        private readonly HashSet<int> equipment = new HashSet<int>();
        private readonly ItemProto[] machines;
        private double machineMinutes;
        internal long StructureRemaining { get; private set; }
        internal long CellsRemaining { get; private set; }
        internal long ResearchHashes { get; private set; }
        internal int TargetLatitude { get; private set; }
        internal bool MissionFirst { get; private set; }
        // A dedicated enclosure order needs the launch and stress upgrades.
        // The white-matrix mission is a separate goal, not a launch prerequisite.
        internal bool PhysicalLayerOnly { get; set; }
        internal LaunchContext LaunchOrder;
        private LaunchContext.Demand launchDemand;
        internal readonly Dictionary<int,long> LaunchKits=new Dictionary<int,long>();
        private readonly Dictionary<int,int> paid=new Dictionary<int,int>();
        internal PhaseAState Phase;
        internal readonly HashSet<int> OptionalFreight=new HashSet<int>();

        internal static bool CanPlaceFullLayer()
        {
            GameHistoryData current = GameMain.history;
            return current.dysonSphereSystemUnlocked && current.dysonSphereLayerPanelUnlocked &&
                Mathf.RoundToInt(current.dysonNodeLatitude) >= FullSpherePlan.RequiredLatitude;
        }

        internal static DysonSphereLayer EnclosingLayer(DysonSphere sphere)
        {
            if (sphere == null || sphere.layersIdBased == null) return null;
            return sphere.layersIdBased.Where(layer => layer != null && FullSpherePlan.EnclosesStar(layer)).OrderBy(layer =>
            {
                var state = FullSpherePlan.Read(layer);
                return state.Structure - state.Built + state.Cells - state.Absorbed;
            }).FirstOrDefault();
        }

        private static DysonSphereLayer PlanOrbit(StarData star, DysonSphere sphere, out float radius, out int layerId, out FullSpherePlan plan)
        {
            if (sphere != null)
                foreach (var layer in sphere.layersIdBased.Where(l => l != null && FullSpherePlan.HasPlanMarker(l))
                    .OrderBy(l => l.orbitRadius))
                {
                    plan = ExistingPlan(layer);
                    if (plan != null)
                    {
                        radius = layer.orbitRadius;
                        layerId = layer.id;
                        return layer;
                    }
                }
            // GameData.CreateDysonSphere calls ResetNew, which adds the default
            // layer in slot 1 before our first AddLayer. Quote the same free slot.
            layerId = sphere == null ? 2 : sphere.QueryLayerId();
            if (layerId <= 0) throw new InvalidOperationException("사용자가 배치한 레이어를 보존하면서 F7 레이어를 추가할 빈 슬롯이 없습니다.");
            radius = FirstClearRadius(star, sphere);
            plan = PlanAt(radius, layerId);
            return null;
        }

        internal static FullSpherePlan ExistingPlan(DysonSphereLayer layer)
        {
            var silo = LDB.items.Select(Silo).prefabDesc;
            var ejector = LDB.items.Select(Ejector).prefabDesc;
            return FullSpherePlan.Match(layer, silo.siloChargeFrame + silo.siloColdFrame, ejector.ejectorChargeFrame + ejector.ejectorColdFrame);
        }

        internal static FullSpherePlan PlanAt(float radius, int layerId)
        {
            PrefabDesc silo = LDB.items.Select(Silo).prefabDesc, ejector = LDB.items.Select(Ejector).prefabDesc;
            return FullSpherePlan.Select(radius, layerId, silo.siloChargeFrame + silo.siloColdFrame,
                ejector.ejectorChargeFrame + ejector.ejectorColdFrame);
        }

        internal static bool MovePin(LaunchContext order,DysonSphere sphere)
        {
            int slot=sphere.QueryLayerId();
            if(slot>0) try
            {
                float radius=FirstClearRadius(order.Star,sphere);
                order.Repin(radius,slot,PlanAt(radius,slot));
                return true;
            }
            catch(InvalidOperationException) { }
            order.Suspend(order.LayerId);
            return false;
        }

        internal static bool Redraw(LaunchContext order,DysonSphere sphere,int latitude)
        {
            int slot=sphere.QueryLayerId();
            if(slot<=0) return false;
            float radius=FirstClearRadius(order.Star,sphere),speed;
            if(!sphere.QueryLayerRadius(ref radius,out speed) || sphere.CheckLayerRadius(radius)!=0) return false;
            var plan=PlanAt(radius,slot);
            if(!plan.HasNodesAt(latitude)) return false;
            var layer=sphere.AddLayer(radius,Quaternion.identity,speed);
            if(layer==null) return false;
            order.Repin(radius,slot,plan);
            order.Layer=layer;
            plan.PlaceLatitude(layer,latitude);
            order.RememberBand();
            return true;
        }

        internal static void RestorePin(LaunchContext order)
        {
            var sphere=order.Game.dysonSpheres[order.Star.index];
            float radius; int slot; FullSpherePlan plan;
            if (order.Parked) return;
            DysonSphereLayer layer;
            if (order.Pinned && (order.WasPlaced || sphere!=null && sphere.GetLayer(order.LayerId)!=null &&
                sphere.GetLayer(order.LayerId).orbitRadius==order.Radius && FullSpherePlan.HasPlanMarker(sphere.GetLayer(order.LayerId))))
            {
                slot=order.LayerId; radius=order.Radius;
                layer=sphere==null ? null : sphere.GetLayer(slot);
                plan=order.Plan ?? PlanAt(radius,slot);
                order.Plan=plan;
                if (layer==null || layer.dysonSphere!=sphere || layer.orbitRadius!=radius ||
                    order.Layer!=null && order.Layer!=layer || !FullSpherePlan.HasPlanMarker(layer) || !plan.Owns(layer))
                { order.Suspend(slot); return; }
            }
            else if(order.Pinned && sphere!=null)
            {
                if(order.LayerId!=sphere.QueryLayerId() || sphere.CheckLayerRadius(order.Radius)!=0)
                    if(!MovePin(order,sphere)) return;
                layer=null; radius=order.Radius; slot=order.LayerId; plan=order.Plan ?? PlanAt(radius,slot);
            }
            else
            {
                try { layer=PlanOrbit(order.Star,sphere,out radius,out slot,out plan); }
                catch (InvalidOperationException) { order.Suspend(order.LayerId); return; }
            }
            order.Pin(radius,slot,plan,layer);
            order.Check(sphere);
            order.Reconcile();
            order.VerifyFeeds();
        }

        internal static DysonSphereLayer Register(LaunchContext order,bool close)
        {
            RestorePin(order);
            if (order.Parked || !order.Plan.HasNodesAt(Mathf.RoundToInt(GameMain.history.dysonNodeLatitude))) return null;
            if(close && !CanPlaceFullLayer()) throw new InvalidOperationException("응력 연구가 필요합니다.");
            var layer=PlaceOrderLayer(order);
            if (layer==null) throw new InvalidOperationException("Missing registered sphere layer");
            order.Pin(layer.orbitRadius,layer.id,order.Plan,layer);
            order.RememberBand();
            order.Check(layer.dysonSphere);
            if (order.Parked) return null;
            ++order.Revision;
            var progress=FullSpherePlan.Read(layer);
            if (close && !PhaseCPolicy.CanHandoff(Mathf.RoundToInt(GameMain.history.dysonNodeLatitude),
                layer==order.Layer && progress.Structure==order.Plan.Structure && progress.Cells==order.Plan.Cells,
                FullSpherePlan.EnclosesStar(layer),false)) throw new InvalidOperationException("Incomplete sphere registration");
            return layer;
        }

        internal static DysonSphereLayer PlaceFullLayer()
        {
            if (GameMain.isPaused || AutomationActor.Star == null || !CanPlaceFullLayer())
                throw new InvalidOperationException("전면 쉘의 노드 위도에 필요한 응력 연구가 필요합니다.");
            var layer = PlaceUnlockedLayer();
            if (layer == null || !FullSpherePlan.EnclosesStar(layer))
                throw new InvalidOperationException("전면 쉘 등록 후 항성 전체를 덮는 레이어를 확인할 수 없습니다.");
            return layer;
        }

        internal static DysonSphereLayer PlaceUnlockedLayer()
        {
            return PlaceOrderLayer(null);
        }

        private static DysonSphereLayer PlaceOrderLayer(LaunchContext order)
        {
            StarData star = AutomationActor.Star;
            var history = GameMain.history;
            if (GameMain.isPaused || star == null || history == null || !history.dysonSphereSystemUnlocked ||
                !history.dysonSphereLayerPanelUnlocked) return null;
            int latitude = Mathf.RoundToInt(history.dysonNodeLatitude);
            DysonSphere sphere = GameMain.data.dysonSpheres[star.index];
            DysonSphereLayer existing = order==null ? EnclosingLayer(sphere) :
                order.Layer!=null && FullSpherePlan.EnclosesStar(order.Layer) ? order.Layer : null;
            if (existing != null) return existing;
            float radius;
            int layerId;
            FullSpherePlan plan;
            DysonSphereLayer layer;
            if(order==null) layer=PlanOrbit(star,sphere,out radius,out layerId,out plan);
            else { layer=order.Layer; radius=order.Radius; layerId=order.LayerId; plan=order.Plan; }
            if (!plan.HasNodesAt(latitude)) return layer;
            if (sphere == null)
            {
                sphere = GameMain.data.CreateDysonSphere(star.index);
                layer = PlanOrbit(star, sphere, out radius, out layerId, out plan);
                if (!plan.HasNodesAt(latitude)) return layer;
            }
            float angularSpeed = 0;
            if (layer == null)
            {
                if (!sphere.QueryLayerRadius(ref radius, out angularSpeed) || sphere.CheckLayerRadius(radius) != 0)
                    throw new InvalidOperationException("게임이 스피어 레이어 반경을 거절했습니다.");
                plan = PlanAt(radius, layerId);
                layer = sphere.AddLayer(radius, Quaternion.identity, angularSpeed);
            }
            if (layer == null) throw new InvalidOperationException("스피어 레이어를 만들 수 없습니다.");
            plan.PlaceLatitude(layer, latitude);
            return layer;
        }

        internal static void RemainingForLayer(DysonSphereLayer layer, out long rockets, out long sails)
        {
            var progress = FullSpherePlan.Read(layer);
            long structure = progress.Structure, cells = progress.Cells;
            if (!FullSpherePlan.EnclosesStar(layer))
            {
                var plan = ExistingPlan(layer);
                if (plan == null) throw new InvalidOperationException("F7 전면 목표에 속하지 않는 부분 레이어입니다.");
                structure = plan.Structure;
                cells = plan.Cells;
            }
            // Only SP orders addressed here and absorbed/reserved sails belong to this target.
            rockets = LaunchSimulation.Uncommitted(structure - progress.Built, progress.OrderedRockets, 0);
            sails = LaunchSimulation.Uncommitted(cells - progress.Absorbed, progress.OrderedSails, 0);
        }

        internal DysonForecast()
        {
            var factory = player.factory;
            foreach (var box in MallStock.Reserves(factory))
            {
                var storage = box.Find(factory);
                int count = storage == null ? 0 : storage.GetItemCount(box.Item);
                if (count <= 0) continue;
                List<KeyValuePair<Vector3, int>> sources;
                if (!depots.TryGetValue(box.Item, out sources))
                    depots.Add(box.Item, sources = new List<KeyValuePair<Vector3, int>>());
                sources.Add(new KeyValuePair<Vector3, int>(factory.entityPool[box.Entity].pos, count));
            }
            foreach (var box in PlayerStock.Shelves(factory))
            {
                int count = box.PickupCount(factory);
                if (count <= 0) continue;
                List<KeyValuePair<Vector3, int>> sources;
                if (!depots.TryGetValue(box.Item, out sources))
                    depots.Add(box.Item, sources = new List<KeyValuePair<Vector3, int>>());
                sources.Add(new KeyValuePair<Vector3, int>(factory.entityPool[box.Entity].pos, count));
            }
            deposits = new HashSet<int>(LDB.veins.dataArray.Where(vein => vein != null && vein.MiningItem > 0)
                .Select(vein => vein.MiningItem));
            recipes = LDB.recipes.dataArray.Where(recipe => recipe != null && recipe.TimeSpend > 0 &&
                recipe.Items != null && recipe.ItemCounts != null && recipe.ItemCounts.Length == recipe.Items.Length &&
                recipe.Results != null && recipe.Results.Length > 0 && recipe.ResultCounts != null &&
                recipe.ResultCounts.Length == recipe.Results.Length && recipe.ResultCounts.All(count => count > 0) &&
                (recipe.Type == ERecipeType.Smelt || recipe.Type == ERecipeType.Assemble ||
                    recipe.Type == ERecipeType.Chemical || recipe.Type == ERecipeType.Refine ||
                    recipe.Type == ERecipeType.Particle || recipe.Type == ERecipeType.Research))
                .SelectMany(recipe => recipe.Results.Select(item => new { Item = item, Recipe = recipe }))
                .GroupBy(pair => pair.Item).ToDictionary(group => group.Key, group => group.Select(pair => pair.Recipe).ToArray());
            machines = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                (item.prefabDesc.isAssembler || item.prefabDesc.isLab)).ToArray();
        }

        internal string Calculate(bool prioritizeBulkFreight = false)
        {
            StarData star = AutomationActor.Star;
            DysonSphere sphere = GameMain.data.dysonSpheres[star.index];
            long rockets, sails;
            string design;
            if (LaunchOrder!=null)
            {
                RestorePin(LaunchOrder);
                launchDemand=LaunchOrder.ReadLaunchDemand();
                foreach (int item in new[]{Silo,Ejector})
                    paid[item]=LaunchOrder.Installed(item)+ConstructionRecovery.PendingLaunchers(player.factory,item);
            }
            DysonSphereLayer enclosing = LaunchOrder==null ? EnclosingLayer(sphere) :
                !LaunchOrder.Parked && LaunchOrder.Layer!=null && FullSpherePlan.EnclosesStar(LaunchOrder.Layer) ? LaunchOrder.Layer : null;
            MissionFirst = !PhysicalLayerOnly && AutomationActor.IsCompanion && !history.TechUnlocked(MissionTech);
            bool powered = MissionFirst && sphere != null && sphere.energyGenCurrentTick > 0;
            TargetLatitude = MissionFirst ? 0 : FullSpherePlan.RequiredLatitude;
            if (LaunchOrder!=null && LaunchOrder.Parked)
            {
                rockets=sails=0;
                design=LaunchOrder.Conflict;
            }
            else if (powered)
            {
                rockets = sails = 0;
                design = "기존 다이슨 발전으로 임무 완료 연구";
            }
            else if (enclosing != null)
            {
                RemainingForLayer(enclosing, out rockets, out sails);
                design = "항성 전체를 덮는 기존 레이어 " + enclosing.id;
            }
            else
            {
                float radius;
                int layerId;
                FullSpherePlan plan;
                DysonSphereLayer partial;
                if(LaunchOrder==null) partial=PlanOrbit(star,sphere,out radius,out layerId,out plan);
                else { partial=LaunchOrder.Layer; plan=LaunchOrder.Plan; radius=LaunchOrder.Radius; }
                if (MissionFirst) TargetLatitude = plan.FirstNodeLatitude;
                rockets = plan.Structure;
                sails = plan.Cells;
                design = string.Format(CultureInfo.CurrentCulture, "반경 {0:N0}m · 전면 1겹 · 패널 {1}개", radius, plan.Faces.Length);
                if (partial != null)
                {
                    RemainingForLayer(partial, out rockets, out sails);
                    design += " · 선행 건설 레이어 " + partial.id;
                }
            }
            if (MissionFirst && !powered)
            {
                // Price a photon source first. Full shell materials and higher
                // latitude upgrades are repriced when the mission is complete.
                rockets = Math.Min(rockets, PhotonSupply.FrameBudget(star, sphere));
                sails = 0;
                design = "임무 완료 연구용 다이슨 구조물";
            }
            HashSet<int> existingLaunchEquipment = LaunchOrder==null ? FindLaunchEquipment(star) : null;
            StructureRemaining = rockets;
            CellsRemaining = sails;
            bool firstShell = LaunchOrder!=null || enclosing == null && !powered;
            PlanRequirements(star, existingLaunchEquipment, rockets, sails, firstShell, 0, false);
            var home = AutomationActor.Planet;
            bool bulkFreight = prioritizeBulkFreight && NeedsBulkFreight(home.factory);
            int terminals = bulkFreight ? 2 : 0;
            bool ship = bulkFreight;
            var network = PhysicalLayerOnly ? RemoteIndustry.Current : null;
            if (prioritizeBulkFreight && network!=null && (rockets>0 || sails>0))
            {
                // Two resource worlds share a single home dock and ship.
                // Repricing a later technology must not order paid docks again.
                var ores=raw.Where(e=>e.Value>0 && CompanionOre.Supported(e.Key) &&
                    OreExpedition.CanImport(home.factory,e.Key)).Select(e=>e.Key).ToArray();
                if (ores.Length>0)
                {
                    ship=!StationSupply.HasOwnedHub(home);
                    terminals=(ship ? 1 : 0)+ores.Count(id=>network.Exporter(home,id)==null);
                    bulkFreight=terminals>0;
                }
            }
            if (bulkFreight)
            {
                inventory.Clear();
                raw.Clear();
                production.Clear();
                technologies.Clear();
                researchOrder.Clear();
                researchPoints.Clear();
                labPoints.Clear();
                ResearchHashes = 0;
                equipment.Clear();
                machineMinutes = 0;
                // The early logistics queue includes its own material and technology prerequisites.
                // Rebuild the plan before any research starts, so seed freight can arrive before later matrices.
                PlanRequirements(star, existingLaunchEquipment, rockets, sails, firstShell, terminals, ship);
            }

            if(network!=null && (rockets>0 || sails>0) && NeedsOrbitalHydrogen(home))
            {
                int count=FactoryStock.Freight(home.factory).Supplier(1120)==null ? 1 : 0;
                if (network.Scaling && history.TechUnlocked(1606))
                {
                    long h,d;
                    if (!production.TryGetValue(1120,out h)) raw.TryGetValue(1120,out h);
                    if (!production.TryGetValue(1121,out d)) raw.TryGetValue(1121,out d);
                    double minutes=Math.Max(10,Math.Max(rockets/15d,sails/180d));
                    count=Math.Max(count,RemoteGas.Forecast(home,history,h/minutes,d/minutes));
                }
                if (count>0) Demand(ItemProto.stationCollectorId,count,new HashSet<int>());
                if(terminals==0 && !StationSupply.HasOwnedHub(home))
                {
                    Demand(StationSupply.StationItem,1,new HashSet<int>());
                    Demand(StationSupply.ShipItem,1,new HashSet<int>());
                }
            }
            if(network!=null && prioritizeBulkFreight && (rockets>0 || sails>0) &&
                network.PaysForWarp(home,GetForeignOreDemand(home.factory),technologies))
            {
                int first=researchOrder.Count;
                Research(LDB.techs.Select(RemoteIndustry.WarpDriveTech),new HashSet<int>());
                foreach(var step in researchOrder.Skip(first)) OptionalFreight.Add(step.ID);
            }
            var report = new StringBuilder();
            report.AppendLine(star.displayName + " · " + design);
            report.AppendFormat(CultureInfo.CurrentCulture, "목표 레이어 미배정 물량 · 소형 운반 로켓 {0:N0} · 쉘용 태양 돛 {1:N0}\n", rockets, sails);
            report.AppendFormat(CultureInfo.CurrentCulture, "남은 연구 {0}종 · {1:N0}해시 · 기준 설비 작업량 {2:N1} 설비·분\n",
                technologies.Count, ResearchHashes, machineMinutes);
            PrefabDesc silo = LDB.items.Select(Silo).prefabDesc;
            PrefabDesc ejector = LDB.items.Select(Ejector).prefabDesc;
            if (LaunchOrder!=null) report.AppendFormat("발사 목표 · 사일로 {0} · 전자기 발사기 {1} / ",LaunchOrder.Target(Silo),LaunchOrder.Target(Ejector));
            report.AppendFormat(CultureInfo.CurrentCulture, "발사기 각 1대 · 연속 발사만 {0:N1}분(로켓) / {1:N1}분(돛)\n",
                LaunchMinutes(rockets, silo.siloChargeFrame, silo.siloColdFrame),
                LaunchMinutes(sails, ejector.ejectorChargeFrame, ejector.ejectorColdFrame));
            if (bulkFreight)
                report.AppendLine("원정 적재량보다 많은 원료가 필요해 항성계 물류 연구를 앞당깁니다.");
            report.AppendFormat("가방 재고와 회수 가능한 전용 창고 재고({0}종)를 반영한 추가 소요량\n", depots.Keys.Count(id => AccessibleStock(id) > 0));
            foreach (KeyValuePair<int, long> item in raw.OrderByDescending(entry => entry.Value))
                report.AppendFormat(CultureInfo.CurrentCulture, "{0} {1:N0}   ", LayoutPlanner.ItemName(item.Key), item.Value);
            report.AppendLine().Append("광석은 광맥 채굴 기준입니다. 항성 내 운송·채굴·발사 대기와 전체 공장 건설 시간은 별도입니다.");
            return report.ToString();
        }

        private void PlanRequirements(StarData star, HashSet<int> existingLaunchEquipment, long rockets, long sails, bool firstShell, int terminals, bool ship)
        {
            if (Phase!=null && Phase.Local(player.factory) && !history.TechUnlocked(1605))
            {
                int[] order;
                if (TryEarlyOrder(out order))
                    foreach (int id in order) Research(LDB.techs.Select(id),new HashSet<int>());
            }
            foreach (int id in BootstrapPolicy.Technologies)
                Research(LDB.techs.Select(id), new HashSet<int>());
            if (AutomationActor.Planet.factory.veinPool != null &&
                AutomationActor.Planet.factory.veinPool.Take(AutomationActor.Planet.factory.veinCursor).Any(v => v.id > 0 && v.type == EVeinType.Coal && v.amount > 0))
                Research(LDB.techs.Select(1412), new HashSet<int>());
            if (star.planets.Count(planet => planet.type != EPlanetType.Gas) > 1)
                foreach (TechProto technology in OreExpedition.NeededResearch(history, player.mecha))
                    Research(technology, new HashSet<int>());
            if (terminals>0)
            {
                Demand(StationSupply.StationItem, terminals, new HashSet<int>());
                if (ship) Demand(StationSupply.ShipItem, 1, new HashSet<int>());
            }
            if (LaunchOrder==null)
            {
                Demand(Rocket, rockets, new HashSet<int>());
                Demand(Sail, sails, new HashSet<int>());
                foreach (int item in new[] { Silo, Ejector })
                    if ((item == Silo ? rockets : sails) > 0 && !existingLaunchEquipment.Contains(item))
                        Demand(item, 1, new HashSet<int>());
            }
            else
            {
                // Machine rounds are outside Balance. Free flight excludes the CP
                // orders already deducted by RemainingForLayer. Reuse this snapshot
                // on the second freight pass after clearing the stock cursor.
                Demand(Rocket,Math.Max(0,rockets-launchDemand.LoadedR),new HashSet<int>());
                if (LaunchOrder.Layer==null || launchDemand.Trusted)
                    Demand(Sail,Math.Max(0,sails-launchDemand.Free-launchDemand.LoadedE),new HashSet<int>());
                LaunchKits.Clear();
                foreach (int item in new[]{Silo,Ejector})
                {
                    if ((item==Silo ? rockets : sails)<=0) continue;
                    int target=LaunchOrder.Target(item);
                    int due=Math.Max(0,target-paid[item]);
                    long free=Math.Min(Balance(item),player.package.GetItemCount(item)+
                        MallStock.OwnedReserves(player.factory,item).Sum(b=>(long)MallStock.LivePickupCount(player.factory,b)));
                    inventory[item]=free;
                    LaunchKits[item]=PhaseCPolicy.Kits(target,paid[item],free,0);
                    Demand(item,due,new HashSet<int>());
                }
            }
            if (firstShell)
                RequireShellResearch();
            if (!PhysicalLayerOnly && AutomationActor.IsCompanion)
                Research(LDB.techs.Select(MissionTech), new HashSet<int>());
        }

        private bool NeedsBulkFreight(PlanetFactory factory)
        {
            if (history.ItemUnlocked(StationSupply.StationItem) || factory == null || LDB.items.Select(StationSupply.StationItem) == null)
                return false;
            foreach (KeyValuePair<int, long> material in raw)
            {
                ItemProto item = LDB.items.Select(material.Key);
                if (item != null && ExpeditionSimulation.NeedsBulkFreight(material.Value, (long)player.package.size * item.StackSize) &&
                    OreExpedition.CanImport(factory, material.Key))
                    return true;
            }
            return false;
        }

        internal TechProto[] GetResearchOrder()
        {
            return researchOrder.ToArray();
        }

        private bool NeedsOrbitalHydrogen(PlanetData home)
        {
            long amount;
            return (production.TryGetValue(1120,out amount) || raw.TryGetValue(1120,out amount)) &&
                amount>Math.Max(1,history.logisticShipCarries) && ItemProto.stationCollectorId>0 &&
                home.star.planets.Any(p=>p.type==EPlanetType.Gas && p.gasItems!=null && p.gasItems.Contains(1120));
        }

        internal Dictionary<int, long> GetForeignOreDemand(PlanetFactory factory)
        {
            var result=raw.Where(entry => OreExpedition.CanImport(factory, entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value);
            if(PhysicalLayerOnly && RemoteIndustry.Current!=null && (Phase!=null || NeedsOrbitalHydrogen(factory.planet)))
            {
                foreach(int id in new[]{1120,1121,1011})
                {
                    long made,external;
                    production.TryGetValue(id,out made);
                    raw.TryGetValue(id,out external);
                    if(made+external>history.logisticShipCarries && factory.planet.star.planets.Any(p=>
                        p.type==EPlanetType.Gas && p.gasItems!=null && p.gasItems.Contains(id))) result[id]=made+external;
                }
            }
            return result;
        }

        internal IReadOnlyDictionary<int, long> GetProductionDemand()
        {
            return new Dictionary<int, long>(production);
        }

        internal Dictionary<int, long> ThroughNextUnlock(TechProto active, IEnumerable<TechProto> ordered,
            IReadOnlyDictionary<int, long> sphereDemand)
        {
            ScheduledConsumption = new Dictionary<int, long>();
            StudyConsumption=new Dictionary<int,Dictionary<int,long>>();
            activeStudy=active==null?0:active.ID;
            var path = new HashSet<int>();
            foreach (var tech in new[] { active }.Concat(ordered).Where(t => !history.TechUnlocked(t.ID)).Distinct())
            {
                Research(tech, path);
                var tools = UnlockedEquipment(tech).ToArray();
                if (tools.Length == 0 && (tech.UnlockFunctions == null || tech.UnlockFunctions.Length == 0)) continue;
                foreach (var tool in tools.Where(i => sphereDemand.ContainsKey(i.ID) || BootstrapPolicy.Workshop.Contains(i.ID)))
                    Demand(tool.ID, 1, path);
                break;
            }
            return new Dictionary<int, long>(production);
        }

        internal static IEnumerable<ItemProto> UnlockedEquipment(TechProto tech)
        {
            return (tech.UnlockRecipes ?? new int[0]).Select(LDB.recipes.Select).Where(r => r != null)
                .SelectMany(r => r.Results).Distinct().Select(LDB.items.Select)
                .Where(i => i != null && i.IsEntity && i.prefabDesc != null && (i.prefabDesc.isAssembler ||
                    i.prefabDesc.isLab || i.prefabDesc.isBelt || i.prefabDesc.isInserter || i.prefabDesc.isStation ||
                    i.prefabDesc.isPowerGen || i.prefabDesc.isSilo || i.prefabDesc.isEjector || i.prefabDesc.veinMiner ||
                    i.prefabDesc.oilMiner));
        }

        private void RequireShellResearch()
        {
            if (!history.dysonSphereLayerPanelUnlocked)
            {
                TechProto layer = LDB.techs.Select(1522);
                if (layer != null)
                    Research(layer, new HashSet<int>());
            }
            int missing = TargetLatitude - Mathf.RoundToInt(history.dysonNodeLatitude);
            if (missing <= 0) return;
            TechProto stress = LDB.techs.Select(StressTech);
            Research(stress, new HashSet<int>());
            TechState state = history.TechState(stress.ID);
            int level = Math.Max(stress.Level, state.curLevel);
            int increment = (int)stress.UnlockValues[Array.IndexOf(stress.UnlockFunctions, 26)];
            int levels = (missing + increment - 1) / increment;
            for (int step = 1; step < levels && level + step <= stress.MaxLevel; step++)
                ResearchMaterials(stress, stress.GetHashNeeded(level + step), new HashSet<int>());
        }

        // Component slots recycle independently. Restore entity order for
        // equal-score sites, ownership checks and floating point accumulation.
        internal static List<int> LaunchEntities(PlanetFactory f,int type)
        {
            var ids=new List<int>();
            var sys=f.factorySystem;
            if(sys==null || f.entityPool==null) return ids;
            if(type==Silo && sys.siloPool!=null)
                for(int i=1;i<sys.siloCursor && i<sys.siloPool.Length;i++)
                {
                    int id=sys.siloPool[i].entityId;
                    if(sys.siloPool[i].id==i && id>0 && id<f.entityCursor && id<f.entityPool.Length &&
                        f.entityPool[id].id==id && f.entityPool[id].siloId==i && f.entityPool[id].protoId==type) ids.Add(id);
                }
            if(type==Ejector && sys.ejectorPool!=null)
                for(int i=1;i<sys.ejectorCursor && i<sys.ejectorPool.Length;i++)
                {
                    int id=sys.ejectorPool[i].entityId;
                    if(sys.ejectorPool[i].id==i && id>0 && id<f.entityCursor && id<f.entityPool.Length &&
                        f.entityPool[id].id==id && f.entityPool[id].ejectorId==i && f.entityPool[id].protoId==type) ids.Add(id);
                }
            ids.Sort();
            return ids;
        }

        private static HashSet<int> FindLaunchEquipment(StarData star)
        {
            var present = new HashSet<int>();
            foreach (PlanetData planet in star.planets)
            {
                PlanetFactory factory = planet.factory;
                if (factory == null)
                    continue;
                if(!present.Contains(Silo) && LaunchEntities(factory,Silo).Count>0) present.Add(Silo);
                if(!present.Contains(Ejector) && LaunchEntities(factory,Ejector).Count>0) present.Add(Ejector);
            }
            return present;
        }

        private static double LaunchMinutes(long launches, int chargeFrames, int cooldownFrames)
        {
            return launches <= 0 ? 0 : ((launches - 1) * (double)(chargeFrames + cooldownFrames) + chargeFrames) / 3600.0;
        }

        private static float FirstClearRadius(StarData star, DysonSphere sphere)
        {
            float min = Mathf.Max(4000f, star.physicsRadius * 1.5f);
            if (star.type == EStarType.GiantStar)
                min *= 0.6f;
            min = Mathf.Ceil(min / 100f) * 100f;
            float max = Mathf.Round(star.dysonRadius * 800f) * 100f;
            float avoid = star.planets[0].orbitRadius * 40000f;
            if (sphere != null)
            {
                min = sphere.minOrbitRadius;
                max = sphere.maxOrbitRadius;
            }
            for (float radius = min; radius <= max; radius += 100f)
                if (sphere == null ? Mathf.Abs(radius - avoid) >= 2199.95f : sphere.CheckLayerRadius(radius) == 0)
                    return radius;
            throw new InvalidOperationException("현재 항성에 사용할 수 있는 쉘 반경이 없습니다.");
        }

        // The short research forecast may request only a few of the products
        // in a large factory. Do not pathfind to unrelated warehouses each time.
        private long AccessibleStock(int item)
        {
            long available;
            if (warehouseStock.TryGetValue(item, out available)) return available;
            List<KeyValuePair<Vector3, int>> sources;
            if (!depots.TryGetValue(item, out sources)) return 0;
            foreach (var source in sources)
            {
                if ((source.Key - player.position).sqrMagnitude > 64f && SurfaceWalk.FasterPickupFlight(player,source.Key) == null)
                {
                    if (warehousePaths == null) warehousePaths = SurfaceGround.Survey(player.planetData, player.position);
                    if (!warehousePaths.HasApproach(source.Key, 5)) continue;
                }
                available += source.Value;
            }
            warehouseStock[item] = available;
            return available;
        }

        private long Balance(int item)
        {
            long available;
            if (inventory.TryGetValue(item, out available)) return available;
            return AccessibleStock(item) + player.package.GetItemCount(item);
        }

        private void Demand(int item, long count, HashSet<int> active)
        {
            ConsumeFor(item,count,active,null);
        }

        // Follow only this colour's recipe edges. New construction tools
        // and prerequisites have their own orders and keep their reserves.
        private void ConsumeFor(int item,long count,HashSet<int> active,Dictionary<int,long> allocation)
        {
            if (count <= 0)
                return;
            if (ScheduledConsumption != null)
            {
                long used;
                ScheduledConsumption.TryGetValue(item, out used);
                ScheduledConsumption[item] = used + count;
                if(allocation!=null)
                {
                    allocation.TryGetValue(item,out used);
                    allocation[item]=used+count;
                }
            }
            long stock = Balance(item);
            long reuse = Math.Min(stock, count);
            inventory[item] = stock - reuse;
            count -= reuse;
            if (count == 0)
                return;

            RecipeProto[] options;
            if (deposits.Contains(item) || active.Contains(item) || !recipes.TryGetValue(item, out options))
            {
                AddExternal(item, count);
                return;
            }
            active.Add(item);
            ItemProto proto = LDB.items.Select(item);
            RecipeProto main = proto == null ? null : proto.maincraft;
            RecipeProto[] alternatives = options.Where(option => !option.Items.Any(active.Contains) &&
                (option == main || history.RecipeUnlocked(option.ID))).ToArray();
            // A hypothetical unresearched shortcut can depend on production that only
            // exists after the first shell. Expand the game's main recipe in that case.
            if (alternatives.Length == 0)
                alternatives = options.Where(option => !option.Items.Any(active.Contains))
                    .OrderByDescending(option => option.Results[0] == item).ThenBy(option => option.ID).Take(1).ToArray();
            RecipeProto recipe = alternatives
                .Select(option => new { Recipe = option, Cost = CostPerItem(option, item, active, 0) })
                .Where(option => !double.IsInfinity(option.Cost)).OrderBy(option => option.Cost)
                .ThenByDescending(option => history.RecipeUnlocked(option.Recipe.ID))
                .ThenBy(option => option.Recipe.TimeSpend).ThenBy(option => option.Recipe.ID)
                .Select(option => option.Recipe).FirstOrDefault();
            if (recipe == null)
            {
                active.Remove(item);
                AddExternal(item, count);
                return;
            }
            int perCycle = recipe.ResultCounts[Array.IndexOf(recipe.Results, item)];
            long cycles = (count + perCycle - 1) / perCycle;
            long previous;
            production.TryGetValue(item, out previous);
            production[item] = previous + cycles * perCycle;
            for (int i = 0; i < recipe.Items.Length; i++)
                ConsumeFor(recipe.Items[i], cycles * recipe.ItemCounts[i], active, allocation);

            for (int i = 0; i < recipe.Results.Length; i++)
            {
                int product = recipe.Results[i];
                inventory[product] = Balance(product) + cycles * recipe.ResultCounts[i] - (product == item ? count : 0);
            }
            active.Remove(item);

            ItemProto machine = machines.Where(m => recipe.Type == ERecipeType.Research ? m.prefabDesc.isLab :
                    m.prefabDesc.isAssembler && m.prefabDesc.assemblerRecipeType == recipe.Type)
                .OrderByDescending(m => history.ItemUnlocked(m.ID)).ThenBy(m => m.ID).FirstOrDefault();
            if (machine != null)
            {
                int speed = machine.prefabDesc.isLab ? machine.prefabDesc.labAssembleSpeed : machine.prefabDesc.assemblerSpeed;
                if (speed > 0)
                    machineMinutes += (double)cycles * recipe.TimeSpend * 10000 / (3600 * speed);
                if (equipment.Add(machine.ID) && !active.Contains(machine.ID))
                    Demand(machine.ID, 1, active);
            }
            if (!history.RecipeUnlocked(recipe.ID) && recipe.preTech != null)
                Research(recipe.preTech, active);
        }

        // Resolve technology and material edges separately. A trial never debits the forecast ledger.
        private bool TryEarlyOrder(out int[] order)
        {
            order=null;
            Phase.Early.Clear(); Phase.MaterialGates.Clear(); Phase.Unavailable.Clear();
            Phase.Blocker=null;
            if (!history.TechUnlocked(1)) { Phase.Blocker="T1 초기 연구 상태 확인 대기"; return false; }
            var roots=P.Roots.Concat(OreExpedition.NeededResearch(history,player.mecha).Select(t=>t.ID)).Distinct().ToArray();
            // Price the native replication upgrade on the home campaign only.
            if (AutomationActor.IsCompanion && LaunchOrder!=null && LaunchOrder.Scale && LDB.techs.Select(1202)!=null)
                roots=roots.Concat(new[]{1202,2203}.Where(id=>LDB.techs.Select(id)!=null)).Distinct().ToArray();
            var selected=Phase.MaterialGates;
            // Trial balances span the whole prefix. Neither paid lab bundles nor a physical
            // package unit can fund two different levels. ResearchMaterials owns the real forecast.
            var remaining=new MaterialPlan();
            var paid=new Dictionary<int,long>();
            var readers=new List<long[]>();
            var system=player.factory.factorySystem;
            if (system!=null)
                for (int index=1;index<system.labCursor;index++)
                {
                    var lab=system.labPool[index];
                    if (lab.id==index && lab.researchMode && lab.matrixServed!=null &&
                        FactorySurvey.NetworkFraction(player.factory.powerSystem,lab.pcId,lab.entityId)>0)
                        readers.Add(Array.ConvertAll(lab.matrixServed,p=>(long)p));
                }
            var inverse=LDB.techs.dataArray.Where(t=>t!=null && t.UnlockRecipes!=null)
                .SelectMany(t=>t.UnlockRecipes.Select(r=>new { Recipe=r, Tech=t.ID })).ToLookup(p=>p.Recipe,p=>p.Tech);
            for (int pass=0; pass<=LDB.techs.dataArray.Length; ++pass)
            {
                order=P.Close(roots,id=>LDB.techs.Select(id)!=null,id=>LDB.techs.Select(id).PreTechs ?? new int[0],
                    id=>LDB.techs.Select(id).PreTechsImplicit ?? new int[0],id=>Phase.Gates(id));
                if (order==null)
                { Phase.Blocker="T1605 연구·재료 선행 경로 누락 또는 순환"; return false; }
                bool changed=false;
                foreach (int id in order)
                {
                    if (selected.ContainsKey(id)) continue;
                    changed=true;
                    var tech=LDB.techs.Select(id);
                    var trial=remaining.Copy();
                    trial.Gates.Clear();
                    if (!history.TechUnlocked(id))
                    {
                        bool ok=true;
                        long left=HashesRemaining(tech,history.TechState(id));
                        if (tech.Items!=null && (tech.ItemPoints==null || tech.ItemPoints.Length!=tech.Items.Length))
                        { Phase.Blocker="T"+id+" 연구 재료 정보 누락"; return false; }
                        if (tech.IsLabTech && tech.Items!=null)
                            foreach (var account in readers)
                                left-=ResearchSupply.SpendPaidHashes(left,tech.Items,tech.ItemPoints,LabComponent.matrixIds,account);
                        for (int i=0; tech.Items!=null && i<tech.Items.Length; ++i)
                        {
                            int part=tech.Items[i];
                            long points;
                            if (!paid.TryGetValue(part,out points)) points=player.mecha.lab.itemPoints.GetCount(part);
                            long units=ResearchSupply.ReserveItems(left,tech.ItemPoints[i],ref points);
                            paid[part]=points;
                            if (!TryMaterialGates(part,units,id,inverse,new HashSet<int>(),ref trial)) { ok=false; break; }
                        }
                        // Price physical milestone prerequisites, never the finished post-unlock station.
                        int[] kit=id==1605 ? new[]{2103,1107,1406} : id==2902 ? new[]{1405,2301,2203} :
                            id==1111 ? new[]{2307,2308,2106} : id==1124 ? new[]{2309,2306} : new int[0];
                        foreach (int part in kit)
                            if (!TryMaterialGates(part,1,id,inverse,new HashSet<int>(),ref trial)) ok=false;
                        if (ok) remaining=trial;
                        else
                        {
                            Phase.Unavailable.Add(id);
                            Phase.Blocker="T"+id+" 선행 원료 또는 제조 경로 확인 대기";
                        }
                    }
                    selected[id]=trial.Gates.Where(g=>g!=id && g!=1).ToArray();
                }
                if (!changed)
                {
                    Phase.Early.AddRange(order);
                    return true;
                }
            }
            Phase.Blocker="T1605 선행 그래프 확정 대기";
            return false;
        }

        private sealed class MaterialPlan
        {
            internal Dictionary<int,long> Stock=new Dictionary<int,long>();
            internal HashSet<int> Gates=new HashSet<int>(), Equipment=new HashSet<int>();
            internal MaterialPlan Copy()
            {
                return new MaterialPlan { Stock=new Dictionary<int,long>(Stock), Gates=new HashSet<int>(Gates),
                    Equipment=new HashSet<int>(Equipment) };
            }
        }
        private bool TryMaterialGates(int item,long units,int owner,ILookup<int,int> inverse,
            HashSet<int> path,ref MaterialPlan plan)
        {
            if (units<=0) return true;
            long stock;
            if (!plan.Stock.TryGetValue(item,out stock)) stock=Balance(item);
            plan.Stock[item]=Math.Max(0,stock-units);
            units-=stock;
            if (units<=0) return true;
            if (path.Count>=96 || path.Contains(item)) return false;
            var f=player.factory;
            if (item==f.planet.waterItemId || f.veinPool!=null && f.veinPool.Take(f.veinCursor).Any(v=>v.id>0 && v.productId==item && v.amount>0))
                return true;
            if (item==1003 || item==1004)
            {
                var source=OreExpedition.SourceFor(f,item);
                if (source!=OreExpedition.Source.None)
                {
                    // A survey is a dependency only. No unscanned ore enters a quantity balance.
                    foreach (var gate in OreExpedition.NeededResearch(history,player.mecha)) plan.Gates.Add(gate.ID);
                    return true;
                }
            }
            RecipeProto[] variants;
            if (!recipes.TryGetValue(item,out variants))
            {
                if (item==1003 || item==1004) Phase.ParkOre(item);
                return false;
            }
            var active=new HashSet<int>(path) { item };
            var proto=LDB.items.Select(item);
            foreach (var r in variants.Where(r=>r.ItemCounts.All(n=>n>0) && !r.Items.Any(active.Contains) &&
                (r==proto.maincraft || history.RecipeUnlocked(r.ID) || r.ID==34 || r.ID==16))
                .OrderByDescending(r=>history.RecipeUnlocked(r.ID)).ThenByDescending(r=>r==proto.maincraft)
                .ThenBy(r=>r.TimeSpend/(double)r.ResultCounts[Array.IndexOf(r.Results,item)]).ThenBy(r=>r.ID))
            {
                var trial=plan.Copy();
                if (!history.RecipeUnlocked(r.ID))
                {
                    int gate=r.preTech==null ? inverse[r.ID].OrderBy(x=>x).FirstOrDefault() : r.preTech.ID;
                    if (gate<=0 || gate==owner || LDB.techs.Select(gate)==null) continue;
                    trial.Gates.Add(gate);
                }
                if (!r.Handcraft || r.Type==ERecipeType.Research)
                {
                    var machine=machines.Where(m=>LayoutPlanner.Supports(m,r)).OrderByDescending(m=>history.ItemUnlocked(m.ID))
                        .ThenBy(m=>m.Grade).ThenBy(m=>m.ID).FirstOrDefault();
                    if (machine==null) continue;
                    if (trial.Equipment.Add(machine.ID) && !TryMaterialGates(machine.ID,1,owner,inverse,active,ref trial)) continue;
                }
                long cycles=1+(units-1)/r.ResultCounts[Array.IndexOf(r.Results,item)];
                bool legal=true;
                for (int i=0;i<r.Items.Length;++i)
                    if (!TryMaterialGates(r.Items[i],cycles*r.ItemCounts[i],owner,inverse,active,ref trial)) { legal=false; break; }
                if (!legal) continue;
                for (int i=0;i<r.Results.Length;++i)
                {
                    int product=r.Results[i];
                    long prior;
                    if (!trial.Stock.TryGetValue(product,out prior)) prior=Balance(product);
                    trial.Stock[product]=prior+cycles*r.ResultCounts[i]-(product==item ? units : 0);
                }
                plan=trial;
                return true;
            }
            return false;
        }

        private void Research(TechProto tech, HashSet<int> active)
        {
            if (tech == null || history.TechUnlocked(tech.ID) || !technologies.Add(tech.ID))
                return;
            foreach (int id in (tech.PreTechs ?? Array.Empty<int>()).Concat(tech.PreTechsImplicit ?? Array.Empty<int>()))
            {
                TechProto required = LDB.techs.Select(id);
                if (required != null)
                    Research(required, active);
            }
            TechState state;
            history.techStates.TryGetValue(tech.ID, out state);
            ResearchMaterials(tech, HashesRemaining(tech, state), active);
            researchOrder.Add(tech);
        }

        internal static long HashesRemaining(TechProto tech, TechState state)
        {
            return ResearchSupply.RemainingHashes(tech.GetHashNeeded(Math.Max(tech.Level, state.curLevel)), state.hashNeeded, state.hashUploaded);
        }

        private void ResearchMaterials(TechProto tech, long hashes, HashSet<int> active)
        {
            ResearchHashes += hashes;
            if (tech.Items == null || tech.ItemPoints == null) return;
            // Paid points in different labs cannot be exchanged. Each powered lab first
            // funds as many complete multi-color hashes as its own inventory permits.
            var system = player.factory.factorySystem;
            if (tech.IsLabTech && system != null)
                for (int id = 1; id < system.labCursor && hashes > 0; id++)
                {
                    var entry = system.labPool[id];
                    if (entry.id != id || !entry.researchMode || entry.matrixServed == null ||
                        FactorySurvey.NetworkFraction(player.factory.powerSystem, entry.pcId, entry.entityId) <= 0) continue;
                    long[] points;
                    if (!labPoints.TryGetValue(id, out points))
                        labPoints[id] = points = Array.ConvertAll(entry.matrixServed, n => (long)n);
                    hashes -= ResearchSupply.SpendPaidHashes(hashes, tech.Items, tech.ItemPoints, LabComponent.matrixIds, points);
                }
            for (int i = 0; i < tech.Items.Length; i++)
            {
                int item = tech.Items[i];
                long points;
                if (!researchPoints.TryGetValue(item, out points))
                {
                    var account = player.mecha == null || player.mecha.lab == null ? null : player.mecha.lab.itemPoints;
                    points = account == null ? 0 : account.GetCount(item);
                }
                long units = ResearchSupply.ReserveItems(hashes, tech.ItemPoints[i], ref points);
                researchPoints[item] = points;
                Dictionary<int,long> allocation=null;
                if(StudyConsumption!=null && tech.IsLabTech && tech.ID==activeStudy &&
                    !StudyConsumption.TryGetValue(item,out allocation))
                    StudyConsumption.Add(item,allocation=new Dictionary<int,long>());
                ConsumeFor(item,units,active,allocation);
            }
        }

        private double CostPerItem(RecipeProto recipe, int product, HashSet<int> path, int depth)
        {
            double materials = 0;
            for (int i = 0; i < recipe.Items.Length; i++)
                materials += recipe.ItemCounts[i] * EstimateRaw(recipe.Items[i], path, depth + 1);
            return materials / recipe.ResultCounts[Array.IndexOf(recipe.Results, product)];
        }

        private double EstimateRaw(int product, HashSet<int> path, int depth)
        {
            RecipeProto[] options;
            if (deposits.Contains(product) || !recipes.TryGetValue(product, out options))
                return 1;
            if (depth > 24 || !path.Add(product))
                return double.PositiveInfinity;

            double cost = options.Min(recipe => CostPerItem(recipe, product, path, depth));
            path.Remove(product);
            return cost;
        }

        private void AddExternal(int item, long count)
        {
            long previous;
            raw.TryGetValue(item, out previous);
            raw[item] = previous + count;
        }
    }
}
