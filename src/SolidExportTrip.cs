using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class SolidExportTrip : IAutomaticConstruction, IInterplanetaryRun
    {
        private static readonly ConditionalWeakTable<StationComponent, HashSet<int>> Verified =
            new ConditionalWeakTable<StationComponent, HashSet<int>>();
        private readonly Player player = AutomationActor.Current;
        private readonly PlanetData home = GameMain.localPlanet;
        private readonly GameHistoryData history = GameMain.history;
        private readonly PlanetData[] worlds;
        private readonly Vector3 homeDirection;
        private readonly int item, needed;
        private readonly SurfaceOutlet[] sources;
        private readonly ItemProto hub, miner, belt, wind, pole;
        private readonly StationComponent receiver;
        private readonly double receiverPower;
        private readonly HashSet<EVeinType> types;
        private PlanetData destination;
        private Vector3 landing;
        private AutoBuilder builder;
        private InterplanetaryFlight flight;
        private SurfaceWalk leaveLanding;
        private StationComponent station;
        private long scanDeadline, cargoDeadline;
        private double cruise, requestedRate, plannedRate;
        private bool departed, returning;

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        public bool Travelling { get { return departed && !Complete; } }
        internal bool Installed { get; private set; }
        internal string Failure { get; private set; }

        internal SolidExportTrip(int item, int needed, SurfaceOutlet[] sources, StationComponent receiver)
        {
            this.item = item;
            this.needed = needed;
            this.sources = sources;
            this.receiver = receiver;
            receiverPower = new SurfacePower(home, history).AvailableFraction(receiver.entityId, false);
            homeDirection = player.position.normalized;
            hub = LDB.items.Select(StationSupply.StationItem);
            ItemProto[] owned = LDB.items.dataArray.Where(proto => proto != null && proto.prefabDesc != null && history.ItemUnlocked(proto.ID))
                .OrderBy(proto => proto.Grade).ThenBy(proto => proto.ID).ToArray();
            miner = owned.FirstOrDefault(SurfaceSupply.IsMiner);
            belt = owned.FirstOrDefault(proto => proto.prefabDesc.isBelt);
            wind = owned.FirstOrDefault(SurfacePower.IsWind);
            pole = owned.FirstOrDefault(proto => proto.prefabDesc.isPowerNode && !proto.prefabDesc.isPowerGen &&
                !proto.prefabDesc.isPowerCharger && proto.prefabDesc.powerCoverRadius > 0);
            worlds = home.star.planets.Where(planet => planet != home && planet.type != EPlanetType.Gas && planet.windStrength > 0).ToArray();
            types = new HashSet<EVeinType>(LDB.veins.dataArray.Where(vein => vein != null && vein.ID != (int)EVeinType.Oil &&
                vein.MiningItem == item).Select(vein => (EVeinType)vein.ID));
            Status = LayoutPlanner.ItemName(item) + " 수출용 광맥과 운송 경로 확인 중";
        }

        internal static bool KnownSupply(StationComponent station, int item)
        {
            HashSet<int> items;
            return Verified.TryGetValue(station, out items) && items.Contains(item) && station.slots != null &&
                station.slots.Any(slot => slot.dir == IODir.Input && slot.beltId > 0);
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (flight != null)
            {
                flight.Tick();
                Status = flight.Status;
                if (!flight.Complete)
                    return;
                flight.Dispose();
                flight = null;
                if (returning)
                {
                    Complete = true;
                    Status = destination.displayName + (Installed ? " 광물 수출 기지 가동 확인 · 귀환 완료" : " 수출 부지 확보 실패 · 귀환 완료");
                }
                return;
            }
            if (builder != null)
            {
                try { builder.Tick(); }
                catch (InvalidOperationException failure)
                {
                    if (!departed || !(failure is ProductionSiteUnavailable || failure is SupplyShortage)) throw;
                    builder.Dispose();
                    builder = null;
                    Failure = failure.Message;
                    ReturnHome();
                    return;
                }
                Status = (departed ? destination.displayName + " 광물 수출 기지" : "수출 기지 자재 제작") + "\n" + builder.Status;
                if (!builder.Complete)
                    return;
                if (departed)
                    Configure(builder.GetFacility(hub.ID));
                builder.Dispose();
                builder = null;
                return;
            }

            if (departed)
                TickExport();
            else
                TickPreparation();
        }

        private void TickPreparation()
        {
            if (destination == null && !Survey())
                return;
            var bill = new Dictionary<int, int> { { hub.ID, 1 }, { miner.ID, 2 }, { belt.ID, 64 } };
            long generation = Math.Max(1, (long)(wind.prefabDesc.genEnergyPerTick * destination.windStrength));
            double remoteLoad = miner.prefabDesc.workEnergyPerTick * 2 + hub.prefabDesc.workEnergyPerTick;
            bill.Add(wind.ID, Math.Min(8, Math.Max(2, (int)Math.Ceiling(remoteLoad / generation))));
            if (pole != null)
                bill.Add(pole.ID, 3);
            ItemProto fuel;
            int extra;
            if (!OreExpedition.FuelPlan(player, out cruise, out fuel, out extra))
                bill.Add(fuel.ID, player.package.GetItemCount(fuel.ID) + extra);
            if (bill.Any(entry => player.package.GetItemCount(entry.Key) < entry.Value))
            {
                builder = new AutoBuilder(bill, "수출 기지 공동 자재 명세", sources);
                return;
            }
            ReactorFuel.LoadForTravel(player);
            flight = new InterplanetaryFlight(destination, landing, cruise);
            departed = true;
        }

        private bool Survey()
        {
            if (hub == null || miner == null || belt == null || wind == null || types.Count == 0 || worlds.Length == 0 || receiverPower <= 0)
            {
                Complete = true;
                return false;
            }
            if (scanDeadline == 0)
            {
                foreach (PlanetData world in worlds)
                    if (!world.scanned && world.runtimeVeinGroups == null)
                        world.RunScanThread();
                scanDeadline = GameMain.gameTick + 5400;
            }
            if (worlds.Any(world => world.scanning) && GameMain.gameTick < scanDeadline)
                return false;

            double best = double.PositiveInfinity;
            foreach (PlanetData world in worlds)
            {
                VeinGroup[] groups = world.runtimeVeinGroups;
                if (groups == null)
                    continue;
                double distance = (home.uPosition - world.uPosition).magnitude;
                double shippingDistance = distance + home.galaxy.astrosData[home.id].uRadius + home.galaxy.astrosData[world.id].uRadius;
                float sail = Math.Max(1f, history.logisticShipSailSpeedModified);
                long energy = receiver.CalcTripEnergyCost(shippingDistance, sail, false);
                if (energy > receiver.energyMax)
                    continue;
                double charge = energy / (Math.Max(1, receiver.energyPerTick) * receiverPower * 60);
                double voyage = 2 * ExpeditionSimulation.TransitSeconds(distance, Math.Max(75, player.mecha.maxSailSpeed * 0.75),
                    InterplanetaryFlight.Acceleration);
                lock (world.veinGroupsLock)
                {
                    foreach (VeinGroup group in groups)
                    {
                        if (!types.Contains(group.type) || group.amount < needed || group.pos.sqrMagnitude < 0.1f)
                            continue;
                        double mining = ProductionSimulation.MiningPerMinute(miner.prefabDesc.minerPeriod, history.miningSpeedScale, group.count);
                        double rate = LogisticsSimulation.ExportRate(Math.Min(mining, 2 * LayoutPlanner.BeltPerMinute(belt)),
                            receiver.idleShipCount + receiver.workShipCount, history.logisticShipCarries, 2 * shippingDistance / sail, charge);
                        double score = voyage + needed * 60 / Math.Max(0.01, rate);
                        if (rate <= 0 || score >= best)
                            continue;
                        best = score;
                        destination = world;
                        landing = ApproachToDeposit(world, group, groups);
                        requestedRate = rate;
                    }
                }
            }
            Complete = destination == null;
            return !Complete;
        }

        // A scanned group is the deposit center. Leave room for the station footprint
        // and flight's 12 m landing tolerance while keeping the ore inside drone range.
        private Vector3 ApproachToDeposit(PlanetData world, VeinGroup target, VeinGroup[] groups)
        {
            Vector3 center = target.pos.normalized * world.realRadius;
            float offset = Math.Min((player.mecha.buildArea - 2) * 0.5f, 12f + StationPlacement.ApproachDistance(hub.prefabDesc));
            Vector3 best = center;
            float bestClearance = -1;
            for (int heading = 0; heading < 360; heading += 30)
            {
                var position = (center + Maths.SphericalRotation(center, heading).Forward() * offset).normalized * world.realRadius;
                if (world.waterItemId != 0 && world.factoryLoaded && world.data != null &&
                    world.data.QueryModifiedHeight(position.normalized) <= world.radius + world.waterHeight)
                    continue;
                float clearance = float.PositiveInfinity;
                foreach (var adjacent in groups)
                {
                    if (adjacent.count <= 0 || adjacent.amount <= 0 || (adjacent.pos - target.pos).sqrMagnitude < 0.000001f) continue;
                    clearance = Math.Min(clearance, (adjacent.pos.normalized * world.realRadius - position).sqrMagnitude);
                }
                if (clearance <= bestClearance) continue;
                best = position;
                bestClearance = clearance;
            }
            return best.normalized;
        }

        private void TickExport()
        {
            if (GameMain.localPlanet != destination || player.factory != destination.factory)
                throw new InvalidOperationException("수출 기지를 건설할 행성이 바뀌었습니다.");
            if (station == null)
            {
                StationPlacement site;
                try
                {
                    if (leaveLanding != null)
                    {
                        if (SurfaceWalk.Pending(ref leaveLanding, GameMain.gameTick))
                            Status = "광맥에서 보행 가능한 지면으로 이동 중";
                        return;
                    }
                    Vector3 ground;
                    SurfaceWalkMap.Path exit;
                    if (!SurfaceGround.TryWorkOrigin(destination, player.position, player.position, out ground, out exit))
                        throw new ProductionSiteUnavailable("광물 수출 기지 착지점에서 걸어 나갈 지면을 찾지 못했습니다.");
                    if (exit != null)
                    {
                        leaveLanding = SurfaceWalk.LeaveOverlap(player, exit);
                        Status = "광맥에서 보행 가능한 지면으로 이동 중";
                        return;
                    }
                    if(MuzzleClearance.WaitForGround(destination.factory)) return;
                    var survey = new SurfaceSupply(destination, history);
                    site = StationPlacement.Find(player, hub, (preview, stand, reach) => survey.PlanExport(preview, belt, item, requestedRate,
                        player.package.GetItemCount(miner.ID), player.package.GetItemCount(belt.ID), stand, reach), requestedRate);
                }
                catch (ProductionSiteUnavailable error)
                {
                    if (leaveLanding != null) { leaveLanding.Dispose(); leaveLanding = null; }
                    Failure = error.Message;
                    ReturnHome();
                    return;
                }
                plannedRate = site.ExtractionPerMinute;
                builder = new AutoBuilder(site.Parts, site.Stand, "채굴기·벨트·수출 물류 기지 건설", new SurfaceOutlet[0], site.MinimumPower)
                    { PassiveExportStation = site.PassiveStation };
                return;
            }
            if (station.storage[0].count <= 0)
            {
                Status = "채굴기에서 수출 기지로 첫 화물이 도착하기를 기다리는 중";
                if (GameMain.gameTick >= cargoDeadline)
                {
                    Failure = "채굴기 벨트에서 수출 기지에 첫 화물이 들어오지 않았습니다.";
                    ReturnHome();
                }
                return;
            }
            destination.factory.transport.SetStationStorage(station.id, 0, item, hub.prefabDesc.stationMaxItemCount,
                ELogisticStorage.None, ELogisticStorage.Supply, player);
            Installed = station.storage[0].itemId == item && station.storage[0].remoteLogic == ELogisticStorage.Supply;
            if (Installed)
                Verified.GetValue(station, key => new HashSet<int>()).Add(item);
            ReturnHome();
        }

        private void Configure(int entity)
        {
            PlanetFactory factory = destination.factory;
            station = entity <= 0 ? null : factory.transport.GetStationComponent(factory.entityPool[entity].stationId);
            if (station == null || !station.isStellar || station.isCollector || station.gid <= 0)
                throw new InvalidOperationException("건설된 수출 기지가 항성 간 물류망에 등록되지 않았습니다.");
            factory.transport.SetStationStorage(station.id, 0, item, hub.prefabDesc.stationMaxItemCount,
                ELogisticStorage.None, ELogisticStorage.None, player);
            cargoDeadline = GameMain.gameTick + (long)(Math.Max(120, 60 / Math.Max(0.1, plannedRate) * 3) * 60);
        }

        private void ReturnHome()
        {
            flight = new InterplanetaryFlight(home, homeDirection, cruise);
            returning = true;
        }

        public void Dispose()
        {
            if (leaveLanding != null) leaveLanding.Dispose();
            if (flight != null)
                flight.Dispose();
            if (builder != null)
                builder.Dispose();
        }
    }
}
