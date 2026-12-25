using System;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class GasCollectorTrip : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly Player player = AutomationActor.Current;
        private readonly GameData game = GameMain.data;
        private readonly PlanetData home = GameMain.localPlanet;
        private readonly PlanetData gas;
        private readonly ItemProto collector;
        private readonly int material;
        private readonly Vector3 homeDirection;
        private Vector3 equator;
        private readonly double cruise;
        private InterplanetaryFlight flight;
        private NativeConstruction construction;
        private BuildPreview reservation;
        private PrebuildData paidSite;
        private long deadline;
        private bool departing, returning;

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        public bool Travelling { get { return departing && !Complete; } }

        internal GasCollectorTrip(PlanetData gas, ItemProto collector, int material, double cruise)
        {
            this.gas = gas;
            this.collector = collector;
            this.material = material;
            this.cruise = cruise;
            homeDirection = player.position.normalized;
            VectorLF3 local = Maths.QInvRotateLF(gas.runtimeRotation, home.uPosition - gas.uPosition);
            Vector3 heading = new Vector3((float)local.x, 0, (float)local.z).normalized;
            equator = SelectSite(heading.sqrMagnitude > 0.1f ? heading : Vector3.right);
            Status = gas.displayName + " 궤도 채집 원정 준비 중";
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (GameMain.data != game || AutomationActor.Current != player || !player.isAlive || player.inhandItemId != 0 ||
                player.controller.actionBuild.active)
                throw new InvalidOperationException("궤도 채집기 건설 중 플레이어 상태가 바뀌었습니다.");
            if (!departing)
            {
                flight = new InterplanetaryFlight(gas, equator, cruise, approach => equator = SelectSite(approach));
                departing = true;
            }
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
                    Status = gas.displayName + " 궤도 채집기 등록 확인 · 귀환 완료";
                }
                return;
            }
            if (GameMain.localPlanet != gas || !gas.factoryLoaded || player.movementState != EMovementState.Fly)
                throw new InvalidOperationException("궤도 채집기를 건설할 적도 상공을 벗어났습니다.");
            if (player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.6)
                ReactorFuel.LoadForTravel(player);
            if (reservation == null)
            {
                ReserveCollector();
                return;
            }

            StationComponent[] stations = gas.factory.transport.stationPool;
            for (int id = 1; id < gas.factory.transport.stationCursor; id++)
            {
                StationComponent station = stations[id];
                if (station == null || station.id != id || !station.isCollector || station.gid <= 0 || station.entityId <= 0 ||
                    (gas.factory.entityPool[station.entityId].pos - reservation.lpos).sqrMagnitude > 0.1f ||
                    station.HasRemoteSupply(material) < 0 && !station.storage.Any(slot => slot.itemId == material && slot.remoteLogic == ELogisticStorage.Supply))
                    continue;
                if (construction != null) construction.Dispose();
                construction = null;
                flight = new InterplanetaryFlight(home, homeDirection, cruise);
                returning = true;
                return;
            }
            if (GameMain.gameTick >= deadline)
                throw new InvalidOperationException("건설 드론이 궤도 채집기를 완성하지 못했습니다.");
            Status = gas.displayName + " 드론 건설과 공급 등록 대기 중";
        }

        internal static PrebuildData PaidSite(PlanetData gas, ItemProto collector, Vector3 heading)
        {
            PrebuildData best = default(PrebuildData);
            var factory = gas.factory;
            if (factory == null || factory.prebuildPool == null) return best;
            float bestDot = -2;
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                var site = factory.prebuildPool[id];
                if (site.id != id || site.protoId != collector.ID || site.itemRequired != 0 || site.isDestroyed ||
                    site.ruinId != 0 || Math.Abs(site.pos.y) > 0.1f || site.pos.sqrMagnitude < 1) continue;
                float dot = Vector3.Dot(site.pos.normalized,heading);
                if (dot > bestDot) { best = site; bestDot = dot; }
            }
            return best;
        }

        private Vector3 SelectSite(Vector3 heading)
        {
            var pending = PaidSite(gas, collector, heading);
            if (pending.id > 0) paidSite = pending;
            return paidSite.id > 0 ? paidSite.pos.normalized : PickEquator(heading);
        }

        private Vector3 PickEquator(Vector3 heading)
        {
            float radius = gas.realRadius * 1.025f + 0.2f;
            for (int offset = 0; offset <= 35; offset++)
            {
                float angle = (offset + 1) / 2 * 10f * (offset % 2 == 1 ? 1 : -1);
                Vector3 spot = Quaternion.AngleAxis(angle, Vector3.up) * heading;
                if (Clear(spot * radius))
                    return spot;
            }
            throw new InvalidOperationException(gas.displayName + " 적도에 궤도 채집기를 둘 공간이 없습니다.");
        }

        private bool Clear(Vector3 spot)
        {
            return Clear(gas,collector,spot);
        }

        internal static bool Clear(PlanetData gas,ItemProto collector,Vector3 spot)
        {
            PlanetFactory factory = gas.factory;
            if (factory == null)
                return true;
            const float squaredSpacing = 14297f;
            for (int id = 1; id < factory.transport.stationCursor; id++)
            {
                StationComponent station = factory.transport.stationPool[id];
                if (station != null && station.id == id && (factory.entityPool[station.entityId].pos - spot).sqrMagnitude < squaredSpacing)
                    return false;
            }
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                PrebuildData pending = factory.prebuildPool[id];
                if (pending.id == id && pending.protoId == collector.ID && (pending.pos - spot).sqrMagnitude < squaredSpacing)
                    return false;
            }
            return true;
        }

        private void ReserveCollector()
        {
            if (paidSite.id > 0)
            {
                // A native drone may promote this prebuild while Icarus is in flight.
                // Verify either the original paid site or a completed collector at its position.
                var factory = gas.factory;
                var live = factory.prebuildPool != null && paidSite.id < factory.prebuildCursor && paidSite.id < factory.prebuildPool.Length
                    ? factory.prebuildPool[paidSite.id] : default(PrebuildData);
                bool pending = live.id == paidSite.id && live.protoId == collector.ID && live.pos.Equals(paidSite.pos) &&
                    live.rot.Equals(paidSite.rot) && live.itemRequired == 0 && live.ruinId == 0 && !live.isDestroyed;
                bool built = factory.transport != null && factory.transport.stationPool != null && factory.entityPool != null &&
                    factory.transport.stationPool.Any(s => s != null && s.isCollector && s.entityId > 0 &&
                    s.entityId < factory.entityPool.Length && (factory.entityPool[s.entityId].pos - paidSite.pos).sqrMagnitude < 0.1f);
                if (!pending && !built)
                    throw new ProductionSiteUnavailable("이동 중 기존 궤도 채집기 건설 예정지가 변경됐습니다.");
                reservation = new BuildPreview { lpos = paidSite.pos };
                deadline = GameMain.gameTick + 4500;
                Status = gas.displayName + " 기존 궤도 채집기 드론 작업 재개";
                return;
            }
            Vector3 raw = gas.aux.Snap(equator * gas.realRadius, true);
            Vector3 pos = raw + raw.normalized * (gas.realRadius * 0.025f);
            if (Math.Abs(pos.y) > 0.1f || !Clear(pos))
                throw new InvalidOperationException("도착한 적도 위치의 공간이나 궤도 채집기 간격이 달라졌습니다.");
            if (!player.mecha.CheckEjectConstructionDroneCondition() || !player.mecha.constructionModule.droneEnabled ||
                !player.mecha.constructionModule.droneConstructEnabled)
                throw new InvalidOperationException("적도 상공에서 건설 드론을 보낼 에너지나 드론 설정을 확인하세요.");
            Quaternion rot = Maths.SphericalRotation(pos, 0);
            reservation = new BuildPreview
            {
                item = collector, desc = collector.prefabDesc, lpos = pos, lpos2 = pos, lrot = rot, lrot2 = rot,
                condition = EBuildCondition.Ok, parameters = new int[0]
            };
            construction = new NativeConstruction(player);
            construction.Place(new[] { reservation });
            deadline = GameMain.gameTick + 4500;
            Status = gas.displayName + " 궤도 채집기 건설 예약 완료";
        }

        public void Dispose()
        {
            if (flight != null)
                flight.Dispose();
            if (construction != null)
                construction.Dispose();
        }
    }
}
