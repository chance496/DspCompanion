using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal interface IInterplanetaryRun
    {
        bool Travelling { get; }
    }

    internal sealed class SupplyShortage : InvalidOperationException
    {
        internal readonly int Item, Needed;
        internal readonly long Outstanding;
        internal readonly Vector3 Inlet;
        internal readonly long BeltQuantity;

        internal SupplyShortage(int item, int needed, long outstanding = 0, Vector3 inlet = default(Vector3), long beltQuantity = 0)
            : base(LayoutPlanner.ItemName(item) + " ×" + needed + " 확보가 필요합니다.")
        {
            Item = item;
            Needed = needed;
            Outstanding = Math.Max(needed, outstanding);
            Inlet = inlet;
            BeltQuantity = beltQuantity;
        }
    }

    internal sealed class OreSourceUnavailable : ProductionSiteUnavailable
    {
        internal readonly int Item;
        internal OreSourceUnavailable(int item) : base(LayoutPlanner.ItemName(item)+" 채굴 가능 광맥과 전력 부지 확인 대기")
        { Item=item; }
    }

    internal sealed class OreExpedition : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly GameData game = GameMain.data;
        private readonly Player player = AutomationActor.Current;
        private readonly PlanetData home = AutomationActor.Planet;
        private readonly Vector3 homeLanding;
        private readonly int item, initial, requested;
        private readonly HashSet<EVeinType> veinTypes;
        private readonly Queue<TechProto> research;
        private readonly PlanetData[] nearby;
        private InterplanetaryFlight flight;
        private AutoBuilder preparation;
        private PlanetData destination;
        private Vector3 deposit;
        private Dictionary<int,int> equipment = new Dictionary<int,int>();
        private readonly ExpeditionReceipts receipts = new ExpeditionReceipts();
        private int deliver;
        private double cruise;
        private long scanDeadline;
        private bool departed, mined;

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        public bool Travelling { get { return flight != null; } }

        internal OreExpedition(int item, int requested)
        {
            if (AutomationActor.IsCompanion) throw new LocalSupplyNeeded(item);
            this.item = item;
            this.requested = requested;
            initial = player.package.GetItemCount(item);
            veinTypes = TypesFor(item);
            if (veinTypes.Count == 0 || requested <= 0 || home == null || player.movementState != EMovementState.Walk ||
                player.currentOrder != null || player.navigation.hasTask)
                throw new InvalidOperationException("행성 간 채굴을 땅에서 시작할 수 있는 상태가 아닙니다.");
            homeLanding = player.position.normalized;
            research = new Queue<TechProto>(NeededResearch(GameMain.history, player.mecha));
            nearby = home.star.planets.Where(planet => planet != home && planet.type != EPlanetType.Gas).ToArray();
            if (nearby.Length == 0)
                throw new InvalidOperationException("현재 항성에 원정 채굴할 수 있는 다른 고체 행성이 없습니다.");
            Status = LayoutPlanner.ItemName(item) + " 원정 준비 중";
        }

        internal enum Source { None, Unscanned, Deposit, Installed }
        internal static Source SourceFor(PlanetFactory f,int item)
        {
            var types=TypesFor(item);
            var result=Source.None;
            foreach (var planet in f.planet.star.planets.Where(p=>p!=f.planet && p.type!=EPlanetType.Gas))
            {
                Vector3 landing;
                if (planet.factory!=null && ExpeditionMineKit.Existing(planet,item,1,out landing)!=ExpeditionMineKit.Source.None)
                    return Source.Installed;
                var groups=planet.runtimeVeinGroups;
                if (groups==null)
                {
                    if (!planet.scanned && result==Source.None) result=Source.Unscanned;
                    continue;
                }
                lock (planet.veinGroupsLock)
                    if ((planet.windStrength>0 || planet.luminosity>0) &&
                        groups.Any(g=>g.amount>0 && types.Contains(g.type) && g.pos.sqrMagnitude>.1f)) result=Source.Deposit;
            }
            return result;
        }

        internal static bool TerrainPending(PlanetData p,HashSet<EVeinType> types)
        {
            if (p.type==EPlanetType.Gas || RemoteTerrain.Available(p) ||
                p.windStrength<=0 && p.luminosity<=0 || p.runtimeVeinGroups==null) return false;
            lock (p.veinGroupsLock)
                return p.runtimeVeinGroups.Any(g=>g.amount>0 && types.Contains(g.type));
        }

        internal static string ScanEvidence(Player worker,int item)
        {
            var types=TypesFor(item);
            var home=worker.factory.planet;
            var key=new System.Text.StringBuilder().Append(home.star.id).Append('/').Append(item);
            foreach (var p in home.star.planets.Where(p=>p.type!=EPlanetType.Gas))
            {
                key.Append('|').Append(p.id).Append(':').Append(p.scanned).Append(':').Append(p.windStrength);
                if (p!=home)
                {
                    key.Append(':').Append(RemoteTerrain.Available(p)).Append(':').Append(p.scanning)
                        .Append(':').Append(p.loading).Append(':').Append(p.factoryLoading)
                        .Append(':').Append(p.factoryLoaded).Append(':').Append(p.physics!=null);
                    if (p.factory!=null) key.Append(':').Append(ConstructionClearance.Observe(p.factory).Revision);
                }
                var groups=p.runtimeVeinGroups;
                if (groups!=null)
                {
                    lock (p.veinGroupsLock)
                        key.Append(':').Append(groups.Count(g=>types.Contains(g.type) && g.amount>0));
                }
                Vector3 landing;
                if (p.factory!=null && p!=home) key.Append(':').Append(ExpeditionMineKit.Existing(p,item,1,out landing));
            }
            if (RemoteIndustry.Current!=null) key.Append(RemoteIndustry.Current.SiteEvidence(item));
            foreach (int id in new[]{item,1405,2301,2203,2205,2011,2001})
                key.Append('/').Append(GameMain.history.ItemUnlocked(id)).Append(':').Append(worker.package.GetItemCount(id)>0);
            return key.Append('/').Append(worker.mecha.thrusterLevel).Append('/').Append(GameMain.history.universeObserveLevel).ToString();
        }

        internal static TechProto[] NeededResearch(GameHistoryData history, Mecha mecha)
        {
            var required = new List<TechProto>();
            if (mecha.thrusterLevel < 2)
                required.Add(Upgrade(4, 2));
            if (history.universeObserveLevel < 2)
                required.Add(Upgrade(23, 2));
            if (CompanionOre.Supported(1004))
                required.Add(CompanionOre.PropulsionResearch());
            return required.Where(tech => tech != null && !history.TechUnlocked(tech.ID)).ToArray();
        }

        private static TechProto Upgrade(int function, int value)
        {
            return LDB.techs.dataArray.Where(tech => tech != null && tech.UnlockFunctions != null && tech.UnlockValues != null &&
                Enumerable.Range(0, Math.Min(tech.UnlockFunctions.Length, tech.UnlockValues.Length))
                    .Any(i => tech.UnlockFunctions[i] == function && Math.Abs(tech.UnlockValues[i] - value) < 0.01))
                .OrderBy(tech => tech.Level).ThenBy(tech => tech.ID).FirstOrDefault();
        }

        internal static HashSet<EVeinType> TypesFor(int item)
        {
            return new HashSet<EVeinType>(LDB.veins.dataArray.Where(vein => vein != null && vein.ID != (int)EVeinType.Oil &&
                vein.MiningItem == item).Select(vein => (EVeinType)vein.ID));
        }

        internal static bool CanImport(PlanetFactory factory, int item)
        {
            HashSet<EVeinType> types = TypesFor(item);
            if (factory == null || types.Count == 0)
                return false;
            for (int i = 1; i < factory.veinCursor; i++)
            {
                VeinData vein = factory.veinPool[i];
                if (vein.id == i && vein.productId == item && vein.amount > 0)
                    return false;
            }
            return factory.planet.star.planets.Any(planet => CanSurvey(factory.planet, planet, types, item));
        }

        private static bool CanSurvey(PlanetData home, PlanetData other, HashSet<EVeinType> types, int item)
        {
            if (home == other || other.type == EPlanetType.Gas)
                return false;
            VeinGroup[] groups = other.runtimeVeinGroups;
            if (groups == null && !other.scanned) return true;
            if (groups != null)
                lock (other.veinGroupsLock)
                    if (groups.Any(group => group.amount > 0 && types.Contains(group.type))) return true;
            Vector3 landing;
            return ExpeditionMineKit.Existing(other,item,1,out landing) != ExpeditionMineKit.Source.None;
        }

        internal static double EstimateMinutes(PlanetFactory factory, int item, long count, Player player)
        {
            if (!CanImport(factory, item))
                return double.PositiveInfinity;
            PlanetData home = factory.planet;
            HashSet<EVeinType> types = TypesFor(item);
            double speed = Math.Max(75, player.mecha.maxSailSpeed * 0.75);
            double distance = home.star.planets.Where(planet => CanSurvey(home, planet, types, item))
                .Select(planet => (planet.uPosition - home.uPosition).magnitude).DefaultIfEmpty(double.PositiveInfinity).Min();
            int period = types.Select(type => LDB.veins.Select((int)type).MiningTime).Min();
            int room = RemoteProcurement.CargoRoom(player, item);
            // The saturated inventory case is a packing constraint for this attempt. The
            // rate estimate can still use one native stack freed during ordinary construction.
            room = Math.Max(room, LDB.items.Select(item).StackSize);
            double mining = ExpeditionSimulation.MiningMinutes(period, count, player.mecha.miningSpeed);
            return mining + LogisticsSimulation.TripsNeeded(count, room) * ExpeditionSimulation.TransitSeconds(distance, speed,
                InterplanetaryFlight.Acceleration) / 30;
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (GameMain.data != game || AutomationActor.Current != player || !player.isAlive)
                throw new InvalidOperationException("원정 채굴을 시작한 플레이어 또는 세이브가 바뀌었습니다.");
            if (flight != null)
            {
                flight.Tick();
                Status = flight.Status;
                if (!flight.Complete)
                    return;
                flight.Dispose();
                flight = null;
                if (mined)
                {
                    int returned = player.package.GetItemCount(item) - initial;
                    if (returned < deliver)
                        throw new InvalidOperationException("귀환한 이카루스의 채굴 물량을 확인할 수 없습니다.");
                    Status = string.Format("{0}에서 {1} {2}개 채굴해 {3}에 귀환했습니다.", destination.displayName,
                        LayoutPlanner.ItemName(item), returned, home.displayName);
                    Complete = true;
                }
                return;
            }
            if (preparation != null)
            {
                preparation.Tick();
                Status = (departed ? destination.displayName + " 채굴" : "원정 준비") + "\n" + preparation.Status;
                if (!preparation.Complete)
                    return;
                preparation.Dispose();
                preparation = null;
                if (departed)
                    mined = true;
                return;
            }
            if (mined)
            {
                flight = new InterplanetaryFlight(home, homeLanding, cruise);
                return;
            }
            if (departed)
            {
                preparation = AutoBuilder.ForMining(item, ExpeditionSimulation.RequiredItems(initial, deliver));
                return;
            }
            if (research.Count > 0)
            {
                TechProto prerequisite = research.Dequeue();
                if (!GameMain.history.TechUnlocked(prerequisite.ID))
                    preparation = new AutoBuilder(prerequisite, new SurfaceOutlet[0]);
                return;
            }
            if (player.mecha.thrusterLevel < 2 || GameMain.history.universeObserveLevel < 2)
                throw new InvalidOperationException("항해 추진기와 항성계 자원 관측에 필요한 연구를 확인할 수 없습니다.");
            if (destination == null && !Survey())
                return;
            if (equipment.Any(part => player.package.GetItemCount(part.Key) < part.Value))
            {
                var procure = receipts.Due(player, equipment, GameMain.gameTick);
                if (procure.Count == 0)
                {
                    Status = "원정 장비의 결제된 생산분이 모성 조립기에서 보관함으로 입고되기를 기다리는 중";
                    return;
                }
                preparation = new AutoBuilder(procure, destination.displayName + " 원정 광산 건설 자재", FactoryStock.In(home.factory));
                Status = "출항 전 모성에서 원정 광산 건설 자재 확보 중";
                return;
            }
            if (!PrepareFuel())
                return;
            flight = new InterplanetaryFlight(destination, deposit, cruise);
            departed = true;
        }

        private bool Survey()
        {
            if (scanDeadline == 0)
            {
                foreach (PlanetData planet in nearby)
                    if (!planet.scanned && planet.runtimeVeinGroups == null)
                        planet.RunScanThread();
                scanDeadline = GameMain.gameTick + 5400;
            }
            if (nearby.Any(planet => planet.scanning) && GameMain.gameTick < scanDeadline)
            {
                Status = "항성계 광맥 스캔 중";
                return false;
            }
            int cargo = Math.Min(requested, CargoRoom());
            if (cargo <= 0)
                throw new InvalidOperationException("광물을 실을 인벤토리 공간이 부족합니다.");
            double best = double.PositiveInfinity;
            bool reused = false;
            bool insufficientPower = false;
            foreach (PlanetData planet in nearby)
            {
                var kit = new ExpeditionMineKit(planet, player);
                Vector3 landing;
                int available, outletBelt;
                var source = ExpeditionMineKit.Existing(planet, item, cargo, out landing, out available, out outletBelt);
                double distance = (home.uPosition - planet.uPosition).magnitude;
                double speed = Math.Max(75, player.mecha.maxSailSpeed * 0.75);
                double travel = 2 * ExpeditionSimulation.TransitSeconds(distance, speed, InterplanetaryFlight.Acceleration);
                if (source != ExpeditionMineKit.Source.None)
                {
                    var remaining = kit.Bill(landing, source, outletBelt);
                    bool completeLoad = available >= cargo;
                    if (remaining != null && (completeLoad && !reused || completeLoad == reused && travel / available < best))
                    {
                        best = travel / available;
                        destination = planet;
                        deposit = landing;
                        deliver = available;
                        equipment = remaining;
                        reused = completeLoad;
                    }
                }
                if (reused) continue;
                VeinGroup[] groups = planet.runtimeVeinGroups;
                if (groups == null)
                    continue;
                lock (planet.veinGroupsLock)
                {
                    foreach (VeinGroup group in groups)
                    {
                        if (!veinTypes.Contains(group.type) || group.amount <= 0 || group.pos.sqrMagnitude < 0.1f)
                            continue;
                        int load = (int)Math.Min(cargo, group.amount);
                        double secondsPerUnit = travel / load;
                        if (secondsPerUnit > best)
                            continue;
                        if (secondsPerUnit == best && destination == planet)
                        {
                            double prior = Vector3.Dot(deposit, planet.birthPoint.normalized);
                            if (Vector3.Dot(group.pos, planet.birthPoint.normalized) <= prior)
                                continue;
                        }
                        var bill = kit.Bill(group.pos, ExpeditionMineKit.Source.None, 0);
                        if (bill == null) { insufficientPower = true; continue; }
                        equipment = bill;
                        best = secondsPerUnit;
                        destination = planet;
                        deposit = group.pos.normalized;
                        deliver = load;
                    }
                }
            }
            if (destination == null)
            {
                if (insufficientPower) throw new ProductionSiteUnavailable("원정 광맥의 풍력과 기존 전력망 여유가 부족하여 채굴기·분류기를 가동할 수 없습니다.");
                throw new InvalidOperationException(LayoutPlanner.ItemName(item) + " 원정 물량을 확보할 같은 항성계의 광맥을 찾지 못했습니다.");
            }
            return true;
        }

        private int CargoRoom()
        {
            return RemoteProcurement.CargoRoom(player, item);
        }

        private bool PrepareFuel()
        {
            int extra;
            ItemProto fuelItem;
            var mecha = player.mecha;
            bool machine = LDB.items.dataArray.Any(p => p != null && p.prefabDesc != null && SurfaceSupply.IsMiner(p) &&
                GameMain.history.ItemUnlocked(p.ID));
            // This is the same branch taken by AutoBuilder.ForMining. A mined stack
            // from a factory costs the mecha no personal mining power.
            double field = 2 * mecha.buildArea / Math.Max(1, mecha.walkSpeed) * mecha.walkPower;
            if (!machine)
            {
                int period = veinTypes.Select(type => LDB.veins.Select((int)type).MiningTime).Min();
                field += 60 * ExpeditionSimulation.MiningMinutes(period, deliver, mecha.miningSpeed) * mecha.miningPower;
            }
            if (PlanMiningFuel(player, field * mecha.reactorPowerConsRatio, out cruise, out fuelItem, out extra))
            {
                ReactorFuel.LoadForTravel(player);
                // Recheck cargo capacity because gathering fuel may have occupied inventory slots.
                deliver = Math.Min(deliver, CargoRoom());
                if (deliver <= 0)
                    throw new InvalidOperationException("연료를 싣고 나면 광물을 담을 인벤토리 공간이 부족합니다.");
                return true;
            }
            preparation = new AutoBuilder(fuelItem.ID, player.package.GetItemCount(fuelItem.ID) + extra, new SurfaceOutlet[0]);
            return false;
        }

        internal static double FundedCruise(Player player, out double shortage)
        {
            Mecha mecha = player.mecha;
            double energyPerDelta = 3 * mecha.thrustPowerPerAcc * mecha.reactorPowerConsRatio;
            double reserve = mecha.coreEnergyCap * 0.30 + energyPerDelta * 400;
            double limit = mecha.maxSailSpeed * 0.75;
            // Materials already loaded can burn. Count only normal travel fuels from the
            // backpack when reserving outbound acceleration/braking and the return leg.
            double energy = TravelEnergy(player);
            double cruise = ExpeditionSimulation.CruiseFromEnergy(energy, reserve, energyPerDelta, limit);
            shortage = cruise >= Math.Min(250, limit) ? 0 : Math.Max(0, reserve + 4 * energyPerDelta * Math.Min(450, limit) - energy);
            return cruise;
        }

        internal static bool FuelPlan(Player player, out double cruise, out ItemProto fuelItem, out int extra)
        {
            double shortage;
            cruise = FundedCruise(player, out shortage);
            return SourceTravelFuel(player, shortage, out fuelItem, out extra);
        }

        private static double TravelEnergy(Player player)
        {
            return ReactorFuel.StoredEnergy(player.mecha) + ReactorFuel.Types().Where(fuel => ReactorFuel.Routine(fuel.ID))
                .Sum(fuel => (double)fuel.HeatValue * player.package.GetItemCount(fuel.ID));
        }

        internal static bool PlanMiningFuel(Player player, double work, out double cruise, out ItemProto fuelItem, out int extra)
        {
            var mecha = player.mecha;
            double perDelta = 3 * mecha.thrustPowerPerAcc * mecha.reactorPowerConsRatio;
            double leg = ExpeditionSimulation.SolidLegOverhead(mecha.thrustPowerPerAcc, mecha.walkPower, mecha.reactorPowerConsRatio);
            double limit = mecha.maxSailSpeed * 0.75, energy = TravelEnergy(player);
            double takeoff = 0.85 * mecha.coreEnergyCap, reserve = Math.Max(0.30 * mecha.coreEnergyCap, ReactorFuel.WorkTarget(mecha) / 4);
            cruise = ExpeditionSimulation.SolidCruise(energy, work, leg, perDelta, takeoff, reserve, limit);
            // Start with any speed supported by the actual controller. A slower
            // paid round trip need not wait for an arbitrary 450 m/s load.
            double shortage = cruise >= 75 ? 0 : Math.Max(0, ExpeditionSimulation.SolidTripEnergy(
                Math.Min(450, limit), work, leg, perDelta, takeoff, reserve) - energy);
            return SourceTravelFuel(player, shortage, out fuelItem, out extra);
        }

        private static bool SourceTravelFuel(Player player, double shortage, out ItemProto fuelItem, out int extra)
        {
            fuelItem = null;
            extra = 0;
            if (shortage <= 0) return true;
            var depot = FuelDepot.Find(player, shortage, true, false, box => ReactorFuel.Routine(box.Item));
            if (depot != null) fuelItem = depot.Fuel;
            else
            {
                var sources = FactoryStock.In(player.factory);
                fuelItem = ReactorFuel.Types().FirstOrDefault(p => ReactorFuel.Routine(p.ID) &&
                    sources.Any(o => o.ItemId == p.ID && o.SelfFed && o.PerMinute > 0));
                if (fuelItem == null)
                {
                    var coal = LDB.veins.Select((int)EVeinType.Coal);
                    fuelItem = coal == null ? null : LDB.items.Select(coal.MiningItem);
                }
            }
            if (fuelItem == null || fuelItem.HeatValue <= 0 || !ItemProto.kFuelAutoReplenishIds.Contains(fuelItem.ID))
                throw new InvalidOperationException("정상 연료로 원정 왕복에 필요한 에너지를 확보할 수 없습니다.");
            extra = Math.Max(1, FuelBudget.Required(shortage, fuelItem.HeatValue));
            return false;
        }

        public void Dispose()
        {
            if (flight != null)
                flight.Dispose();
            if (preparation != null)
                preparation.Dispose();
        }
    }
}
