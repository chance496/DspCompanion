using System;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class InterplanetaryFlight : IDisposable
    {
        internal const double Acceleration = 42;
        private static InterplanetaryFlight active;
        internal static void ForgetFlight() { active=null; }
        private readonly Player player = AutomationActor.Current;
        private readonly GameData game = GameMain.data;
        private readonly PlanetData origin = AutomationActor.Planet;
        private readonly PlanetData target;
        private Vector3 landing;
        private readonly double cruise;
        private readonly bool gasDocking;
        private float surfaceAltitude;
        internal string HopGoal;
        private bool descending;
        private bool diverted;
        private float bestApproach=float.MaxValue;
        private int stalledTurn;
        private bool afloat;
        private double pace;
        private Func<Vector3,Vector3> selectEquator;
        private long deadline;
        private readonly long transitBudget;
        private bool awaitingLift;
        private VectorLF3 aim;
        private VectorLF3 detour;
        private int obstacleId;
        private long nextAim;
        private bool launched;
        private Exception failure;

        internal string Status { get; private set; }
        internal bool Complete { get; private set; }

        internal InterplanetaryFlight(PlanetData target, Vector3 landing, double cruise, bool gasDocking = false)
            : this(target, landing, cruise, gasDocking, false) { }

        internal InterplanetaryFlight(PlanetData target, Vector3 landing, double cruise, Func<Vector3,Vector3> selectEquator)
            : this(target, landing, cruise, true, false) { this.selectEquator = selectEquator; }

        internal static InterplanetaryFlight ResumeAboard(PlanetData target, Vector3 landing)
        {
            var player = AutomationActor.Current;
            if (!(player.sailing || player.movementState == EMovementState.Fly) || player.warping)
                throw new InvalidOperationException("저장된 비행을 재개할 수 있는 상태가 아닙니다.");
            double shortage;
            double speed = OreExpedition.FundedCruise(player, out shortage);
            return new InterplanetaryFlight(target, landing, Math.Max(75, speed), false, true);
        }

        internal InterplanetaryFlight(SurfaceWalkMap.Path hop) : this(hop, false) { }

        internal InterplanetaryFlight(SurfaceWalkMap.Path hop, bool airborne)
        {
            if (active != null || hop == null || hop.FlightAltitude <= 0 || origin == null || origin.type == EPlanetType.Gas ||
                player.mecha.thrusterLevel < 1 || player.movementState != (airborne ? EMovementState.Fly : EMovementState.Walk) || player.currentOrder != null ||
                player.navigation.hasTask || player.inhandItemId != 0 || game.guideRunning)
                throw new SurfaceRouteUnavailable("이카루스가 작업지까지 행성 비행을 시작할 수 없습니다.");
            target = origin;
            launched = airborne;
            landing = hop.Points[0].normalized;
            surfaceAltitude = hop.FlightAltitude;
            deadline = GameMain.gameTick + (long)((30 + 4 * hop.Length / Math.Max(1, player.mecha.walkSpeed * 2.5)) * 60);
            Status = "작업지까지 지상 장애물을 넘어 비행 준비 중";
            active = this;
        }

        private InterplanetaryFlight(PlanetData target, Vector3 landing, double cruise, bool gasDocking, bool airborne)
        {
            if (player != GameMain.mainPlayer)
                throw new InvalidOperationException("동료는 플레이어와 함께 행성을 이동합니다.");
            if (active != null || target == null || (airborne ? GameMain.localStar != target.star :
                origin == null || target == origin || origin.star != target.star) ||
                (target.type == EPlanetType.Gas) != gasDocking || player.mecha.thrusterLevel < 2 || cruise < 75 ||
                player.currentOrder != null || player.navigation.hasTask || player.inhandItemId != 0 || game.guideRunning)
                throw new InvalidOperationException("행성 간 비행을 시작할 수 있는 이카루스 상태가 아닙니다.");
            this.target = target;
            this.landing = landing.normalized;
            this.cruise = cruise;
            this.gasDocking = gasDocking;
            launched = airborne;
            var from = airborne ? player.uPosition : origin.uPosition;
            double seconds = ExpeditionSimulation.TransitSeconds((from - target.uPosition).magnitude, cruise, Acceleration);
            transitBudget = (long)(Math.Max(480, seconds * 4 + 180) * 60);
            awaitingLift = !airborne && player.movementState == EMovementState.Walk;
            double missing = Math.Max(0, player.mecha.coreEnergyCap * 0.85 - player.mecha.coreEnergy);
            double chargeSeconds = player.mecha.corePowerGen > 0 ? missing / player.mecha.corePowerGen : 0;
            deadline = GameMain.gameTick + (awaitingLift ? (long)(Math.Max(60, 2 * chargeSeconds + 60) * 60) : transitBudget);
            Status = target.displayName + " 이륙 준비 중";
            active = this;
        }

        internal void Tick()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (failure != null)
                throw new InvalidOperationException("자동 비행 중 오류가 발생했습니다.", failure);
            if (GameMain.data != game || AutomationActor.Current != player || !player.isAlive || player.warping ||
                player.inhandItemId != 0 || player.controller.actionBuild.active || player.currentOrder != null || player.navigation.hasTask)
                throw new InvalidOperationException("다른 조작이 들어와 행성 간 비행을 정지했습니다.");
            if(EnemyGround.Active && AutomationActor.IsCompanion && !launched && origin!=null && origin!=target &&
                CompanionConstruction.Recent(origin.factory)) throw new ProductionSiteUnavailable("공격이 잦아든 뒤 출발합니다.");
            if (awaitingLift && player.movementState != EMovementState.Walk)
            {
                awaitingLift = false;
                deadline = GameMain.gameTick + transitBudget;
            }
            if (GameMain.gameTick >= deadline)
            {
                if (awaitingLift) throw new InvalidOperationException("원정 이륙에 필요한 코어 충전 또는 이륙을 완료하지 못했습니다.");
                if (surfaceAltitude <= 0) throw new InvalidOperationException(target.displayName + " 항로에서 도착을 확인하지 못했습니다.");
                if (AutomationActor.IsCompanion && launched)
                {
                    if (player.movementState == EMovementState.Fly && !DivertToGround())
                        deadline = GameMain.gameTick + 60;
                }
                else if (diverted || !DivertToGround()) throw new SurfaceRouteUnavailable("행성 비행으로 지정된 작업점에 착륙하지 못했습니다.");
            }
            if (player.mecha.coreEnergy < player.mecha.coreEnergyCap * (awaitingLift ? 0.85 : 0.65) && GameMain.gameTick % 30 < 6)
                ReactorFuel.LoadForTravel(player);

            PlanetData actual = AutomationActor.Planet;
            if (awaitingLift && player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.85)
            {
                Status = string.Format("{0} 이륙 전 코어 충전 {1:N0}/{2:N0} MJ",target.displayName,
                    player.mecha.coreEnergy / 1e6, player.mecha.coreEnergyCap * 0.85 / 1e6);
                return;
            }
            if (surfaceAltitude > 0)
            {
                if (actual != target || player.sailing) throw new SurfaceRouteUnavailable("작업지 비행 중 대상 행성을 벗어났습니다.");
                if (launched && player.movementState == EMovementState.Walk)
                {
                    if (player.controller.softLandingTime > 0 && !AutomationActor.IsCompanion) return;
                    Vector3 ground;
                    if (!SurfaceGround.TryStand(target,player.position,out ground))
                    {
                        // Terrain changed after contact. A fresh takeoff must pay for the jump.
                        if (AutomationActor.IsCompanion)
                        {
                            launched = false;
                            pace = 0;
                            deadline = GameMain.gameTick + 60;
                        }
                        else if (diverted || !DivertToGround()) throw new SurfaceRouteUnavailable("착륙한 위치에 안전한 작업 발판이 없습니다.");
                        return;
                    }
                    Complete = true;
                    Status = "행성 내 비행 착륙 · 작업 지점 확인 중";
                }
                else if (AutomationActor.IsCompanion)
                {
                    Vector3 ground;
                    float height=SurfaceGround.TryStand(target,player.position,out ground) ?
                        Mathf.Max(0,player.position.magnitude-ground.magnitude) : Mathf.Max(0,player.position.magnitude-target.realRadius);
                    Status=string.Format("{0} · 남은 거리 {1:0.#}m · 고도 {2:0.#}m",
                        (HopGoal==null ? "" : "목적지 · "+HopGoal+" · ")+(descending ? "작업지 착륙 중" : "작업지로 비행 중"),LandingDistance(),height);
                }
                else Status = string.Format("작업지까지 행성 비행 · 남은 거리 {0:N0}m", LandingDistance());
                return;
            }
            if (gasDocking && launched && actual == target && player.movementState == EMovementState.Fly && target.factoryLoaded &&
                Vector3.Angle(landing, player.position.normalized) * Mathf.Deg2Rad * target.realRadius <= 22f && player.controller.horzSpeed < 3f)
            {
                Complete = true;
                Status = target.displayName + " 적도 상공 도착";
                return;
            }
            if (launched && actual == target && player.movementState == EMovementState.Walk && actual.factoryLoaded && LandingDistance() <= 12)
            {
                if (player.controller.softLandingTime > 0) return;
                Vector3 ground;
                if (!SurfaceGround.TryStand(target, player.position, out ground))
                {
                    // Sails may hand off near the pad with lateral velocity. Use
                    // the same paid planetary flight controls to clear the vein.
                    if (!DivertToGround()) throw new SurfaceRouteUnavailable("도착한 광맥 주변에서 착륙 발판을 확보하지 못했습니다.");
                    return;
                }
                Complete = true;
                Status = target.displayName + " 착륙 완료";
                return;
            }
            if (actual != null && actual != origin && actual != target && !player.sailing)
                throw new InvalidOperationException("예정에 없던 행성에 착륙했습니다.");
            double distance = (target.uPosition - player.uPosition).magnitude;
            Status = string.Format("{0}까지 {1:N0}m · {2}", target.displayName, distance,
                player.sailing ? "항해 중" : (launched && actual == target ? "착륙 중" : "이륙 중"));
        }

        private double LandingDistance()
        {
            var up=player.position.normalized;
            return Math.Atan2(Vector3.Cross(landing,up).magnitude,Vector3.Dot(landing,up))*target.realRadius;
        }

        private bool DivertToGround()
        {
            var pad = SurfaceGround.LandingFromHover(player,landing);
            if (pad == null) return false;
            if (player.movementState == EMovementState.Walk)
            {
                pad = SurfaceGround.FlightPath(player,pad.Points[0],1,null);
                if (pad == null) return false;
            }
            landing = pad.Points[0].normalized;
            surfaceAltitude = pad.FlightAltitude;
            descending = false;
            bestApproach=float.MaxValue;
            stalledTurn=0;
            diverted = true;
            launched = player.movementState == EMovementState.Fly;
            deadline = GameMain.gameTick + (long)((30 + 4 * pad.Length / Math.Max(1, player.mecha.walkSpeed * 2.5)) * 60);
            return true;
        }

        private void Fly(PlayerMove_Fly flight)
        {
            PlanetData local = GameMain.localPlanet;
            if (local == null)
                return;
            Vector3 radial = player.position.normalized;
            Vector3 direction = Vector3.zero;
            float vertical;
            if (surfaceAltitude > 0)
            {
                launched = true;
                double remaining = LandingDistance();
                if (remaining < 0.8 && player.controller.horzSpeed < 1.4f) descending = true;
                float height = player.position.magnitude - local.realRadius;
                // Native Fly caps target altitude at 50 m before switching to sail.
                // Follow a lower surveyed corridor and come to rest before descending.
                float setting = surfaceAltitude + flight.currentAltitude - height;
                vertical = descending ? -1 : Mathf.Clamp((Mathf.Min(setting, 42) - flight.targetAltitude) * 0.4f, -1, 1);
                if (!descending && remaining > 0.4 && height >= surfaceAltitude - 1f)
                    direction = Vector3.ProjectOnPlane(landing,radial).normalized * (float)Math.Min(1, remaining / 12);
            }
            else if (local == target && launched)
            {
                if (!gasDocking && target.factoryLoaded && GameMain.gameTick >= nextAim)
                {
                    landing = FindLanding(landing);
                    nextAim = GameMain.gameTick + 30;
                }
                double remaining = LandingDistance();
                bool reposition = !gasDocking && (remaining > 0.85 || player.controller.horzSpeed > 1.4f);
                vertical = gasDocking ? 0 : reposition ? (flight.currentAltitude < 10 ? 1 : 0) : -1;
                if (remaining > (gasDocking ? 6 : 0.4))
                    direction = Vector3.ProjectOnPlane(landing, radial).normalized * (float)Math.Min(1, remaining / (gasDocking ? 65 : 12));
            }
            else
            {
                vertical = 1;
                VectorLF3 flightDirection = (target.uPosition - player.uPosition).normalized;
                direction = Vector3.ProjectOnPlane((Vector3)Maths.QInvRotateLF(local.runtimeRotation, flightDirection), radial).normalized;
                if (direction.sqrMagnitude < 0.1f)
                    direction = Maths.SphericalRotation(radial, 0).Forward();
            }
            PlayerController controller = player.controller;
            Vector3 camera = controller.mainCamera.transform.forward;
            Vector3 right = Vector3.Cross(radial, camera).normalized;
            Vector3 forward = Vector3.Cross(right, radial).normalized;
            controller.input0 = new Vector4(Vector3.Dot(direction, right), Vector3.Dot(direction, forward), 0, 0);
            controller.input1 = new Vector4(0, vertical, 0, 0);
        }

        private void Sail(PlayerMove_Sail propulsion, long tick)
        {
            launched = true;
            player.controller.input0 = Vector4.zero;
            player.controller.input1 = Vector4.zero;
            PlanetData local = GameMain.localPlanet;
            bool leavingGas = local != null && local == origin && origin.type == EPlanetType.Gas && origin != target;
            if (player.mecha.thrusterLevel < 2 || (propulsion.sailCounter < 36 && !leavingGas))
                return;
            VectorLF3 desired;
            VectorLF3 here = player.uPosition;
            if (leavingGas)
                desired = LeaveGas(here);
            else if (origin != null && origin != target && local == origin && (here - origin.uPosition).magnitude < origin.realRadius + 700)
            {
                VectorLF3 radial = (here - origin.uPosition).normalized;
                VectorLF3 direction = (target.uPosition - here).normalized;
                desired = PlanetVelocity(origin) + (radial * 2 + direction).normalized * Math.Min(200, cruise);
            }
            else
                desired = Guide(tick, here);
            desired = AvoidNearPlanets(here, desired);

            VectorLF3 delta = desired - player.uVelocity;
            double step = leavingGas && (here - origin.uPosition).magnitude < origin.realRadius + 130 ? Math.Min(delta.magnitude, propulsion.max_acc) :
                ExpeditionSimulation.ThrustStep(delta.magnitude, propulsion.max_acc, Acceleration);
            if (delta.magnitude > step)
                delta = delta.normalized * step;
            if (delta.sqrMagnitude > 0.000001)
            {
                // Use the game's energy debit and resulting thrust ratio. Position, gravity,
                // drag, collision and landing stay in the original PlayerMove_Sail tick.
                propulsion.UseSailEnergy(ref delta, 1.0);
                player.uVelocity += delta;
            }
            propulsion.input_aff_1 = 1;
            propulsion.input_aff_2 = 1;
        }

        private VectorLF3 LeaveGas(VectorLF3 here)
        {
            VectorLF3 offset = here - origin.uPosition;
            VectorLF3 radial = offset.normalized;
            double altitude = offset.magnitude - origin.realRadius;
            Quaternion rotation;
            VectorLF3 nextOrigin, nextTarget;
            double seconds = Math.Min(20, (target.uPosition - here).magnitude / Math.Min(200, cruise));
            origin.PredictUPose(GameMain.gameTime + seconds, out nextOrigin, out rotation);
            target.PredictUPose(GameMain.gameTime + seconds, out nextTarget, out rotation);
            VectorLF3 toward = (nextTarget - nextOrigin - offset).normalized;
            double outward = VectorLF3.Dot(toward, radial);
            VectorLF3 tangent = toward - radial * outward;
            if (tangent.sqrMagnitude < 0.0001)
                tangent = VectorLF3.Cross(radial, Math.Abs(radial.y) < 0.9 ? new VectorLF3(0,1,0) : new VectorLF3(1,0,0));
            double lift = Math.Max(0, Math.Min(1, (500 - altitude) / 300));
            // Fly around the limb when the moon is behind the giant. Only descend
            // again in the target's frame after leaving the giant's gravity well.
            VectorLF3 direction = radial * Math.Max(lift, outward) + tangent.normalized * Math.Max(0.25, tangent.magnitude);
            return PlanetVelocity(origin) + direction.normalized * Math.Min(cruise, 240);
        }

        private VectorLF3 AvoidNearPlanets(VectorLF3 here, VectorLF3 requested)
        {
            // On departure from a moon, clear the parent planet's moving gravity well
            // before following an intercept or a detour expressed in stellar coordinates.
            PlanetData parent = origin == null ? null : origin.orbitAroundPlanet;
            if (parent != null && parent != target && target.orbitAroundPlanet != parent && GameMain.localPlanet != origin)
            {
                VectorLF3 offset = here - parent.uPosition;
                double radius = offset.magnitude;
                if (radius > 1 && radius < parent.realRadius + 3200)
                {
                    obstacleId = 0;
                    VectorLF3 outward = offset / radius;
                    VectorLF3 toward = (target.uPosition - here).normalized;
                    VectorLF3 side = toward - outward * VectorLF3.Dot(toward, outward);
                    return PlanetVelocity(parent) + (outward + side * 0.35).normalized * Math.Min(cruise, 300);
                }
            }
            foreach (PlanetData body in target.star.planets)
            {
                if (body == origin || body == target)
                    continue;
                VectorLF3 offset = here - body.uPosition;
                double distance = offset.magnitude;
                if (distance < 1 || distance > body.realRadius + 3200)
                    continue;
                VectorLF3 away = offset / distance;
                VectorLF3 planetVelocity = PlanetVelocity(body);
                VectorLF3 incoming = player.uVelocity - planetVelocity;
                VectorLF3 wanted = requested - planetVelocity;
                double closing = Math.Max(0, -VectorLF3.Dot(incoming, away));
                double clearance = distance - body.realRadius;
                double buffer = 550 + closing * closing / (2 * Acceleration * 0.65);
                double inward = -VectorLF3.Dot(wanted, away);
                if (clearance > buffer + Math.Max(closing, inward) * 5 || (inward <= 0 && clearance > buffer))
                    continue;
                VectorLF3 tangent = wanted - away * VectorLF3.Dot(wanted, away);
                if (tangent.sqrMagnitude < 1)
                    tangent = VectorLF3.Cross(away, Math.Abs(away.y) < 0.9 ? new VectorLF3(0,1,0) : new VectorLF3(1,0,0));
                double outward = Math.Min(140, Math.Max(25, (buffer + 250 - clearance) * 0.3));
                return planetVelocity + tangent.normalized * Math.Min(cruise, 210) + away * outward;
            }
            return requested;
        }

        private VectorLF3 Guide(long tick, VectorLF3 here)
        {
            VectorLF3 planetOffset = here - target.uPosition;
            double altitude = planetOffset.magnitude - target.realRadius;
            if (altitude < 4200)
            {
                if (gasDocking && selectEquator != null && altitude < 1000)
                {
                    var entry = (Vector3)Maths.QInvRotateLF(target.runtimeRotation, planetOffset);
                    var equatorial = Vector3.ProjectOnPlane(entry, Vector3.up);
                    if (equatorial.sqrMagnitude > 1) landing = selectEquator(equatorial.normalized);
                    selectEquator = null;
                }
                if (!gasDocking && altitude < 300 && target.loaded && GameMain.localPlanet == target && tick >= nextAim)
                {
                    nextAim = tick + 30;
                    landing = FindLanding(landing);
                }
                VectorLF3 radial = planetOffset.normalized;
                VectorLF3 heading = Maths.QRotateLF(target.runtimeRotation, landing);
                VectorLF3 tangent = heading - radial * VectorLF3.Dot(heading, radial);
                double alignment = VectorLF3.Dot(heading, radial);
                // A chord aimed directly at an equatorial site can enter the gas
                // atmosphere on its far side. Stay in sail mode around the limb
                // and descend above the site, carrying the local rotation speed.
                if (gasDocking && alignment < 0.9998)
                {
                    if (tangent.sqrMagnitude < 0.0001)
                        tangent = VectorLF3.Cross(radial, Math.Abs(radial.y) < 0.9 ? new VectorLF3(0,1,0) : new VectorLF3(1,0,0));
                    var localPoint = (Vector3)Maths.QInvRotateLF(target.runtimeRotation, planetOffset);
                    double lift = Math.Max(-65, Math.Min(95, (260 - altitude) * 0.6));
                    double approach = Math.Acos(Math.Max(-1, Math.Min(1, alignment))) * target.realRadius;
                    return target.GetUniversalVelocityAtLocalPoint(GameMain.gameTime, localPoint) + radial * lift +
                        tangent.normalized * Math.Min(cruise, Math.Min(110, approach * 0.55));
                }
                if (alignment < 0.98 && altitude < 750)
                {
                    double lift = Math.Max(-35, Math.Min(70, (165 - altitude) * 0.5));
                    if (tangent.sqrMagnitude < 0.0001)
                        tangent = VectorLF3.Cross(radial, new VectorLF3(0, 1, 0));
                    return PlanetVelocity(target) + radial * lift + tangent.normalized * Math.Min(95, cruise);
                }
                VectorLF3 touchdown = target.uPosition + heading * (target.realRadius + (gasDocking ? 32 : 8));
                double speed = ExpeditionSimulation.ApproachSpeed(altitude, cruise, Acceleration * 0.6);
                if (altitude < 34)
                    speed = Math.Min(speed, 8);
                return target.GetUniversalVelocityAtLocalPoint(GameMain.gameTime, landing * target.realRadius) +
                    (touchdown - here).normalized * speed;
            }
            if (tick >= nextAim)
            {
                nextAim = tick + 15;
                aim = Intercept(here);
                aim = AvoidBodies(here, aim);
            }
            double brake = ExpeditionSimulation.ApproachSpeed(altitude - 2600, cruise, Acceleration * 0.6);
            return (aim - here).normalized * brake;
        }

        private Vector3 FindLanding(Vector3 direction)
        {
            Vector3 center = direction * target.realRadius;
            if (LandingClear(center))
                return direction;
            for (int radius = 5; radius <= 30; radius += 5)
                for (int angle = 0; angle < 360; angle += 30)
                {
                    Vector3 nearby = center + Maths.SphericalRotation(direction, angle).Forward() * radius;
                    if (LandingClear(nearby))
                        return nearby.normalized;
                }
            return direction;
        }

        private bool LandingClear(Vector3 point)
        {
            Vector3 ground;
            if (!SurfaceGround.TryStand(target, point, out ground))
                return false;
            // Account for the final few metres of drift when sail control hands over to flight.
            for (int angle = 0; angle < 360; angle += 90)
                if (!SurfaceGround.TryStand(target, point + Maths.SphericalRotation(point, angle).Forward() * 2.5f, out ground))
                    return false;
            return true;
        }

        private VectorLF3 Intercept(VectorLF3 here)
        {
            double seconds = ExpeditionSimulation.InterceptSeconds(time => (FuturePosition(time) - here).magnitude, cruise, Acceleration);
            return FuturePosition(seconds);
        }

        private VectorLF3 FuturePosition(double seconds)
        {
            Quaternion rotation;
            VectorLF3 position;
            target.PredictUPose(GameMain.gameTime + seconds, out position, out rotation);
            return position;
        }

        private VectorLF3 AvoidBodies(VectorLF3 here, VectorLF3 destination)
        {
            if (obstacleId != 0 && (detour - here).magnitude > 350)
                return detour;
            obstacleId = 0;
            StarData star = target.star;
            VectorLF3 offset = destination - here;
            VectorLF3 forward = offset.normalized;
            VectorLF3 point;
            if (Obstacle(here, forward, offset.magnitude, star.uPosition, Math.Max(star.physicsRadius, star.viewRadius) + 3000, out point))
            {
                obstacleId = star.id * 100;
                return detour = point;
            }
            foreach (PlanetData body in star.planets)
            {
                if (body == origin || body == target)
                    continue;
                double closest = Math.Max(0, VectorLF3.Dot(forward, body.uPosition - here) / cruise);
                VectorLF3 center;
                Quaternion rotation;
                body.PredictUPose(GameMain.gameTime + closest, out center, out rotation);
                if (Obstacle(here, forward, offset.magnitude, center, body.realRadius + 900, out point))
                {
                    obstacleId = body.id;
                    return detour = point;
                }
            }
            return destination;
        }

        private static bool Obstacle(VectorLF3 start, VectorLF3 forward, double length, VectorLF3 center, double radius, out VectorLF3 point)
        {
            VectorLF3 delta = center - start;
            double along = VectorLF3.Dot(delta, forward);
            if (!ExpeditionSimulation.Obstructs(along, length, delta.sqrMagnitude, radius))
            {
                point = VectorLF3.zero;
                return false;
            }
            VectorLF3 lateral = delta - forward * along;
            if (lateral.sqrMagnitude < 1)
                lateral = VectorLF3.Cross(forward, new VectorLF3(0, 1, 0));
            if (lateral.sqrMagnitude < 0.01)
                lateral = VectorLF3.Cross(forward, new VectorLF3(1, 0, 0));
            point = center - lateral.normalized * (radius * 1.5) - forward * (radius * 0.5);
            return true;
        }

        private static VectorLF3 PlanetVelocity(PlanetData planet)
        {
            return planet.GetUniversalVelocityAtLocalPoint(GameMain.gameTime, Vector3.zero);
        }

        private static InterplanetaryFlight Driving()
        {
            InterplanetaryFlight flight = active;
            return flight == null || flight.failure != null || flight.Complete || GameMain.data != flight.game ||
                AutomationActor.Current != flight.player || GameMain.isPaused || VFInput.inFullscreenGUI || !flight.player.isAlive ||
                flight.player.warping || flight.player.navigation.hasTask || flight.player.currentOrder != null ? null : flight;
        }

        // A research change or a finished construction wave can retire the
        // original walk while a hop is still in progress. Do not issue a new
        // surface order until the paid flight has reached a legal landing.
        internal static bool LandingPending(Player worker)
        {
            if (!AutomationActor.IsCompanion || worker != AutomationActor.Current || worker == null) return false;
            var hop = active;
            if (hop == null && worker.movementState == EMovementState.Fly && worker.planetData != null)
            {
                var path = SurfaceGround.LandingFromHover(worker, worker.position);
                if (path == null) return true;
                hop = new InterplanetaryFlight(path, true);
            }
            if (hop == null || hop.player != worker || hop.surfaceAltitude <= 0 || !hop.launched)
                return worker.movementState == EMovementState.Fly;
            try { hop.Tick(); }
            catch (Exception)
            {
                // The next call surveys a new landing from where the body is now.
                hop.Dispose();
                throw;
            }
            if (!hop.Complete) return true;
            hop.Dispose();
            return false;
        }

        internal static void Drop(Player worker)
        {
            if (active != null && active.player == worker) active = null;
        }

        internal static bool Free(Player worker)
        {
            return active == null && worker.currentOrder == null && worker.inhandItemId == 0 && !worker.navigation.hasTask &&
                !GameMain.data.guideRunning && worker.planetData != null && worker.planetData == AutomationActor.Planet;
        }

        // The NPC does not run the human flight controller. Follow the same
        // surveyed clearance and landing point in planet-local coordinates.
        internal static string HopStatus(Player worker)
        {
            var hop=active;
            return hop!=null && hop.player==worker && hop.surfaceAltitude>0 ? hop.Status : "작업지 착륙 지점 재확인 중";
        }

        internal static void AdvanceCompanionHop(Player worker)
        {
            var hop = active;
            if (hop == null || hop.player != worker || hop.surfaceAltitude <= 0 || hop.Complete ||
                hop.launched && worker.movementState == EMovementState.Walk) return;
            // Numbers of the native PlayerMove_Fly: 2.5 times the walking speed, 2.2%
            // of the missing speed gained per tick, hover thrust against gravity and
            // walking power for the horizontal part. The climb stays below that speed.
            var mecha = worker.mecha;
            var up = worker.position.normalized;
            double surface = hop.target.realRadius, height = worker.position.magnitude - surface;
            double top = Math.Max(0.1, mecha.walkSpeed) * 2.5, lift = top / 90;
            double cost = 3.5 * Math.Sqrt(surface) * mecha.thrustPowerPerAcc / 60;
            if (!hop.launched) cost += mecha.jumpEnergy;
            if (!hop.launched && mecha.coreEnergy < cost * mecha.reactorPowerConsRatio) { ReactorFuel.LoadForTravel(worker); return; }
            hop.launched = true;
            worker.movementState = worker.controller.movementStateInFrame = EMovementState.Fly;
            double remaining = hop.LandingDistance();
            Vector3 ground;
            // The mecha floats without thrust. With an empty core it waits on the
            // water for the reactor instead of burning every joule on a hover that
            // cannot lift it.
            if (!hop.descending && height <= 0.01 && !SurfaceGround.TryStand(hop.target, worker.position, out ground))
            {
                double full = cost * mecha.reactorPowerConsRatio;
                if (mecha.coreEnergy < full) hop.afloat = true;
                else if (mecha.coreEnergy >= Math.Min(mecha.coreEnergyCap / 2, 120 * full)) hop.afloat = false;
                if (hop.afloat)
                {
                    hop.pace = 0;
                    ReactorFuel.LoadForTravel(worker);
                    return;
                }
            }
            if (!hop.descending)
            {
                double floor = 0;
                if (remaining < top && SurfaceGround.TryStand(hop.target, hop.landing * (float)(surface + height), out ground))
                    floor = ground.magnitude - surface;
                // Let go where the glide ends on the landing point. At a standstill
                // the last 35 cm, measured at flight level, are left to the descent.
                double fall = Math.Max(0, height - floor) / lift;
                double glide = Math.Min(hop.pace, top * 0.745) * 0.978 * (1 - Math.Pow(0.978, fall)) / 0.022 / 60;
                hop.descending = remaining <= Math.Max(glide, 0.3475 * surface / (surface + height));
                // Measure *observed* progress. An engine rounding problem, or a pose
                // written back by another component, must not burn fuel until timeout.
                if (remaining + 0.02 < hop.bestApproach)
                {
                    hop.bestApproach = (float)remaining;
                    hop.stalledTurn = 0;
                }
                else if (++hop.stalledTurn >= 15)
                {
                    if (SurfaceGround.TryStand(hop.target, worker.position, out ground))
                    {
                        hop.landing = ground.normalized;
                        hop.descending = true;
                    }
                    else if (hop.DivertToGround()) remaining = hop.LandingDistance();
                }
            }
            double climb = hop.descending ? -lift : Math.Max(-lift, Math.Min(lift, hop.surfaceAltitude - height));
            hop.pace += ((hop.descending ? 0 : top) - hop.pace) * 0.022;
            hop.pace = Math.Min(hop.pace, Math.Sqrt(Math.Max(0, top * top - 3600 * climb * climb)));
            double share = 1.25 * hop.pace / top;
            if (!hop.descending) cost += mecha.walkPower * share * share * Math.Max(1, hop.pace / 6) / 60;
            if (climb > 0) cost += 15 * mecha.thrustPowerPerAcc * climb;
            float paid = EnergyLedger.Pay(mecha,cost * mecha.reactorPowerConsRatio,4);
            if (paid < 0.99f)
            {
                // An empty core holds neither its height nor its speed. Come down
                // and walk the rest, or drift on the water until the reactor catches up.
                ReactorFuel.LoadForTravel(worker);
                climb = -lift;
                hop.pace *= Math.Max(0, Math.Min(1, paid));
                if ((!hop.descending || remaining > 1) && SurfaceGround.TryStand(hop.target, worker.position, out ground))
                {
                    hop.landing = ground.normalized;
                    hop.descending = true;
                }
            }
            var direction = Vector3.ProjectOnPlane(hop.landing, up);
            if (direction.sqrMagnitude > 0.000001f)
                worker.transform.localRotation = Quaternion.LookRotation(direction, up);
            // The last centimetres of a landing are a slow correction, not a stride.
            double stride = hop.descending && paid >= 0.99f ? Math.Max(hop.pace, 1.5) : hop.pace;
            double rise = Math.Max(0, climb);
            stride = Math.Min(stride, Math.Sqrt(Math.Max(0, top * top - 3600 * climb * climb)));
            var next = CompanionTransit.Turn(up, hop.landing, stride / (60 * (surface + height + Math.Abs(climb))));
            double altitude = height + climb;
            if (!hop.descending && height >= 0) altitude = Math.Max(0, altitude);
            if (hop.descending || altitude < 8)
            {
                if (!SurfaceGround.TryStand(hop.target, next * (float)(surface + Math.Max(altitude, 0)), out ground))
                {
                    // A glide may cross water before reaching its surveyed pad.
                    if (hop.descending && !SurfaceGround.TryStand(hop.target, hop.landing * (float)surface, out ground))
                    {
                        hop.pace = 0;
                        hop.DivertToGround();
                        if (paid >= 0.99f) return;
                        hop.descending = false;
                        next = up;
                    }
                    altitude = Math.Max(Math.Min(0, height), altitude);
                }
                else if (altitude <= ground.magnitude - surface)
                {
                    double step = ground.magnitude - surface - height;
                    // Climb in place before crossing a ledge. Only the planned rise was paid above.
                    if (step > rise)
                    {
                        double extra = (Math.Min(step, lift) - rise) * 15 * mecha.thrustPowerPerAcc * mecha.reactorPowerConsRatio;
                        if (paid < 0.99f || mecha.coreEnergy < extra)
                        {
                            ReactorFuel.LoadForTravel(worker);
                            return;
                        }
                        EnergyLedger.Pay(mecha,extra,4);
                        if (step > Math.Abs(climb))
                        {
                            worker.position = up * (float)(surface + height + Math.Min(step, lift));
                            return;
                        }
                    }
                    altitude = ground.magnitude - surface;
                    if (hop.descending)
                    {
                        worker.controller.softLandingTime = 0;
                        worker.movementState = worker.controller.movementStateInFrame = EMovementState.Walk;
                        CompanionTransit.Touchdown();
                    }
                }
            }
            worker.position = next * (float)(surface + altitude);
        }

        internal static void Install(Harmony harmony)
        {
            harmony.PatchAll(typeof(WalkPatch));
            harmony.PatchAll(typeof(FlyPatch));
            harmony.PatchAll(typeof(SailPatch));
        }

        [HarmonyPatch(typeof(PlayerMove_Walk), "GameTick")]
        private static class WalkPatch
        {
            private static void Postfix(PlayerMove_Walk __instance)
            {
                InterplanetaryFlight flight = Driving();
                if (flight != null && __instance == flight.player.controller.actionWalk && flight.player.movementState == EMovementState.Walk &&
                    (flight.surfaceAltitude > 0 ? !flight.launched :
                    flight.player.mecha.coreEnergy >= flight.player.mecha.coreEnergyCap * 0.85 &&
                    (GameMain.localPlanet == flight.origin && flight.origin != flight.target ||
                    GameMain.localPlanet == flight.target && flight.launched && !flight.gasDocking && flight.LandingDistance() > 12)))
                    __instance.SwitchToFly();
            }
        }

        private sealed class InputSnapshot
        {
            internal readonly PlayerController Controller;
            private readonly Vector4 a, b;
            internal InputSnapshot(PlayerController controller)
            {
                Controller = controller;
                a = controller.input0;
                b = controller.input1;
            }
            internal void Restore()
            {
                Controller.input0 = a;
                Controller.input1 = b;
            }
        }

        [HarmonyPatch(typeof(PlayerMove_Fly), "GameTick")]
        private static class FlyPatch
        {
            private static void Prefix(PlayerMove_Fly __instance, out InputSnapshot __state)
            {
                __state = null;
                InterplanetaryFlight flight = Driving();
                if (flight == null || __instance != flight.player.controller.actionFly || flight.player.movementState != EMovementState.Fly)
                    return;
                __state = new InputSnapshot(flight.player.controller);
                try { flight.Fly(__instance); }
                catch (Exception error) { flight.failure = error; __state.Restore(); }
            }
            private static void Finalizer(InputSnapshot __state) { if (__state != null) __state.Restore(); }
        }

        [HarmonyPatch(typeof(PlayerMove_Sail), "GameTick")]
        private static class SailPatch
        {
            private static void Prefix(PlayerMove_Sail __instance, long timei, out InputSnapshot __state)
            {
                __state = null;
                InterplanetaryFlight flight = Driving();
                if (flight == null || __instance != flight.player.controller.actionSail || !flight.player.sailing)
                    return;
                __state = new InputSnapshot(flight.player.controller);
                try { flight.Sail(__instance, timei); }
                catch (Exception error) { flight.failure = error; __state.Restore(); }
            }
            private static void Finalizer(InputSnapshot __state) { if (__state != null) __state.Restore(); }
        }

        public void Dispose()
        {
            if (active == this)
                active = null;
        }
    }
}
