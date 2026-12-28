using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class SurfaceRouteUnavailable : ProductionSiteUnavailable
    {
        internal SurfaceRouteUnavailable(string message) : base(message) { }
    }

    // The worker walks for somebody else than the job that wants to go on.
    internal sealed class ForeignOrder : InvalidOperationException
    {
        internal ForeignOrder(string message) : base(message) { }
    }

    internal sealed class SurfaceWalk : IDisposable
    {
        // A downstream consumer can ask about the same distant relay every
        // six ticks. Keep one incremental search for each exact query, with
        // both positive and negative results tied to the obstacle snapshot.
        internal sealed class RelayPath
        {
            private readonly PlanetData view;
            private readonly SurfaceGround.SiteState ground;
            private readonly Vector3 from, target;
            private GroundNews.Bounds corridor;
            private readonly float preferred;
            private IEnumerator<int> pending;
            private long expires;
            internal SurfaceWalkMap.Path Route;
            private bool rejected;
            private readonly bool direct;
            private int thrust;
            private double energy;

            internal RelayPath(Player actor,Vector3 point,float distance)
            {
                view=actor.planetData;
                ground=new SurfaceGround.SiteState(actor.factory);
                from=actor.position; target=point; preferred=distance;
                corridor.Include(from); corridor.Include(target);
                direct=CompanionTransit.On(view);
                if(direct)
                {
                    Route=CompanionTransit.Approach(view,from,target,preferred,8);
                    expires=GameMain.gameTick+300;
                }
                else pending=Steps(actor).GetEnumerator();
            }
            internal bool Current(Player actor)
            {
                return actor.planetData==view && actor.position.Equals(from) &&
                    (pending==null ? ground.Matches(actor.factory) : ground.Clear(actor.factory,corridor)) &&
                    direct==CompanionTransit.On(view) &&
                    (pending!=null || rejected || AutomationActor.Away || GameMain.gameTick<expires);
            }
            internal bool Matches(Vector3 point,float distance) { return target.Equals(point) && distance==preferred; }
            internal void ReportReachability(Player actor,bool failed)
            {
                rejected=failed;
                thrust=actor.mecha.thrusterLevel;
                energy=actor.mecha.coreEnergy;
                if(failed) expires=GameMain.gameTick+3600;
            }
            internal bool Unreachable(Player actor)
            {
                // A new takeoff opportunity is a meaningful change even when
                // the walking map and the worker's position have not changed.
                return rejected && actor.mecha.thrusterLevel<=thrust &&
                    (thrust==0 || actor.mecha.coreEnergy<=energy);
            }
            internal void Cancel()
            {
                var work=pending;
                pending=null;
                if(work!=null) work.Dispose();
            }
            internal bool Advance(long budget)
            {
                if(pending==null) return true;
                if(budget<=0) return false;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                do
                {
                    bool more;
                    try { more=pending.MoveNext(); }
                    catch { Cancel(); throw; }
                    if(!more)
                    {
                        Cancel();
                        expires=GameMain.gameTick+300;
                        return true;
                    }
                } while(System.Diagnostics.Stopwatch.GetTimestamp()-began<budget);
                return false;
            }
            private IEnumerable<int> Steps(Player actor)
            {
                // Two suspended searches can share the origin. They must not
                // overwrite each other's open heap and visited nodes.
                var map=SurfaceGround.Map(view,from);
                map.BeginWorkSurvey();
                foreach(var step in map.PickupSteps(target,preferred,8,true,path=>Route=path)) yield return step;
                if(Route!=null) yield break;
                if ((target-from).sqrMagnitude>96f*96f)
                {
                    var wide=new SurfaceWalkMap(view.realRadius,from,
                        (Vector3 p,out Vector3 dry)=>SurfaceGround.TryWalkPoint(view,p,out dry),6f,true);
                    wide.BeginWorkSurvey();
                    foreach(var step in wide.PickupSteps(target,preferred,8,true,path=>Route=path)) yield return step;
                    if(Route!=null) yield break;
                    foreach(var step in FollowReturnTrail(actor)) yield return step;
                    if(Route!=null) yield break;
                }
                var result=new SurfaceWalkMap.DetourPlan();
                foreach(var step in RetraceSteps(actor,target,8,p=>(p-target).sqrMagnitude<=64,null,result,true))
                    yield return step;
                if(result.Route==null)
                    foreach(var step in map.ShorePickup(target,8,result)) yield return step;
                if(result.Route==null)
                    foreach(var step in SurfaceWalkMap.DetourSteps(view.realRadius,from,target,
                        (Vector3 point,out Vector3 dry)=>SurfaceGround.TryWalkPoint(view,point,out dry),
                        new List<Vector3>(),preferred,false,null,8,result,true,true)) yield return step;
                Route=result.Route;
            }

            // A real inbound walk is a candidate corridor across narrow land bridges.
            // Validate every segment again: construction may have closed the way back.
            private IEnumerable<int> FollowReturnTrail(Player actor)
            {
                WalkHistory history;
                if(!histories.TryGetValue(actor,out history) || history.Planet!=view) yield break;
                var recent=history.Positions.ToArray();
                if(recent.Length<2 || (recent[recent.Length-1]-from).sqrMagnitude>16) yield break;
                float direct=SurfaceGround.ArcLength(view,from,target);
                float walked=0,closest=direct,length=0;
                var back=new List<Vector3>();
                int best=0;
                var previous=from;
                for(int i=recent.Length-1;i>=0 && walked<direct*2;i--)
                {
                    var point=recent[i];
                    if((point-previous).sqrMagnitude<.16f) continue;
                    if(!SurfaceGround.SegmentOpen(view,previous,point)) break;
                    back.Add(point);
                    walked+=SurfaceGround.ArcLength(view,previous,point);
                    previous=point;
                    float left=SurfaceGround.ArcLength(view,point,target);
                    if(left<closest) { closest=left; best=back.Count; length=walked; }
                    if(left<7.5f) break;
                    if((i&7)==0) yield return 0;
                }
                if(best==0 || closest>direct*.65f) yield break;
                back.RemoveRange(best,back.Count-best);
                var near=back[best-1];
                if((near-target).sqrMagnitude>64)
                {
                    var local=SurfaceGround.Map(view,near);
                    local.BeginWorkSurvey();
                    SurfaceWalkMap.Path onward=null;
                    foreach(var step in local.PickupSteps(target,preferred,8,true,path=>onward=path)) yield return step;
                    if(onward==null) yield break;
                    back.AddRange(onward.Points);
                    length+=onward.Length;
                }
                Route=new SurfaceWalkMap.Path { Points=back.ToArray(),Length=length };
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player,List<RelayPath>> relayPaths=
            new System.Runtime.CompilerServices.ConditionalWeakTable<Player,List<RelayPath>>();

        private static RelayPath FindRelay(Player actor,Vector3 target,float preferred)
        {
            List<RelayPath> cache;
            if(!relayPaths.TryGetValue(actor,out cache)) return null;
            for(int i=cache.Count-1;i>=0;i--)
            {
                var query=cache[i];
                if(!query.Current(actor)) { query.Cancel(); cache.RemoveAt(i); }
                else if(query.Matches(target,preferred)) return query;
            }
            return null;
        }
        internal static RelayPath RelaySurvey(Player actor,Vector3 target,float preferred)
        {
            var query=FindRelay(actor,target,preferred);
            if(query!=null) return query;
            var cache=relayPaths.GetOrCreateValue(actor);
            // Keep negative answers separate from the twelve live route searches.
            // Otherwise scanning more than twelve depots restarts the first failure.
            if(cache.Count>=12)
            {
                int first=-1,live=0;
                for(int i=0;i<cache.Count;i++)
                {
                    if(cache[i].Unreachable(actor)) continue;
                    if(first<0) first=i;
                    live++;
                }
                if(live>=12) { cache[first].Cancel(); cache.RemoveAt(first); }
                else if(cache.Count>=256) { cache[0].Cancel(); cache.RemoveAt(0); }
            }
            cache.Add(query=new RelayPath(actor,target,preferred));
            return query;
        }

        // False means there is more work. True with a null path means the
        // reachable stands were exhausted, so another warehouse can be tried.
        internal static bool PollPickup(Player actor,Vector3 target,float preferred,out SurfaceWalkMap.Path route)
        {
            if (!AutomationActor.IsCompanion || actor!=AutomationActor.Current)
            {
                route=PickupPath(actor,SurfaceGround.Survey(actor.planetData,actor.position),target,preferred);
                return true;
            }
            RelayPath probe;
            if (EarlyPickup(actor,target,preferred,out probe,out route)) return true;
            if(probe==null) probe=RelaySurvey(actor,target,preferred);
            if (!probe.Advance(SearchBudget.Ticks(1))) return false;
            route=probe.Route ?? SurfaceGround.FlightPath(actor,target,8,p=>(p-target).sqrMagnitude<=7.5f*7.5f);
            probe.ReportReachability(actor,route==null);
            return true;
        }

        internal static bool UnreachableDepot(PlanetFactory factory,int entity)
        {
            if(!AutomationActor.IsCompanion || entity<=0 || entity>=factory.entityCursor) return false;
            var actor=AutomationActor.Current;
            if(actor==null || actor.factory!=factory) return false;
            var pos=factory.entityPool[entity].pos;
            if((actor.position-pos).sqrMagnitude<=64) return false;
            return RejectedPickup(actor,pos,5f);
        }

        internal static bool RejectedPickup(Player actor,Vector3 pos,float preferred)
        {
            var previous=FindRelay(actor,pos,preferred);
            return previous!=null && previous.Unreachable(actor);
        }
        private const float ArrivalSquared = 6.25f;
        private readonly Player player;
        private readonly PlanetData planet;
        private readonly Vector3 target;
        private Func<Vector3, bool> canWork;
        private ConstructionWorksite.Choice preferredSite;
        private int preferredDetours;
        private Vector3 workCenter;
        private int failedSearches;
        private int repeatedFailures;
        private bool repeatedCorner;
        private float approachRadius, interactionRange;
        private Vector3[] points;
        private int index;
        private readonly List<Vector3> blockedAhead = new List<Vector3>();
        private readonly List<Vector3> rejectedTurns = new List<Vector3>();
        private readonly List<Vector3> rejectedWorkStands = new List<Vector3>();
        private Vector3 legStart;
        private long retryAt;
        private IEnumerator<int> detour;
        private Vector3 detourOrigin;
        private SurfaceWalkMap.Path detourResult;
        // A local hop can outlive this walk. Retain its destination on the flight itself.
        internal void DescribeHop(string status)
        {
            if(flight==null || flight.HopGoal!=null || string.IsNullOrEmpty(status)) return;
            string line=status.Substring(status.LastIndexOf('\n')+1);
            int split=line.IndexOf(" 수거",StringComparison.Ordinal);
            if(split>0)
            {
                string item=line.Substring(0,split).Replace("제작과 병행해 ","");
                int maker=item.IndexOf(" 생산 설비",StringComparison.Ordinal);
                if(maker>0) item=item.Substring(0,maker);
                if(item.Length<=30) flight.HopGoal=item+" 수거";
            }
            else if(line.Contains("조립기") || line.Contains("작업대")) flight.HopGoal="조립기";
            else if(line.Contains("연구소")) flight.HopGoal="연구소";
            else if(line.Contains("벨트")) flight.HopGoal="벨트 설치 지점";
            else if(line.Contains("풍력")) flight.HopGoal="풍력 발전기 설치 지점";
            else if(line.Contains("채굴")) flight.HopGoal="채굴 지점";
            else if(canWork!=null || line.Contains("건설") || line.Contains("부지")) flight.HopGoal="건설 현장";
        }

        internal bool LookingForRoute { get { return detour != null; } }
        internal bool Travelling { get { return flight!=null || plannedFlight!=null || jumping; } }
        internal bool Driving { get { return fuelWalk!=null ? fuelWalk.Driving : issued!=null && player.currentOrder==issued && player.orders.orderCount==0; } }
        internal static OrderNode Interrupted;
        private OrderNode issued;
        private long deadline;
        private float closestSquared;
        private bool exitingOverlap;
        private SurfaceWalkMap.Path plannedFlight;
        private InterplanetaryFlight flight;
        private int flightAttempts;
        private bool priced;
        private static SurfaceWalk jumpRequest;
        internal static void ForgetWalk() { jumpRequest=null; Interrupted=null; }
        private readonly List<Vector3> jumpSites = new List<Vector3>();
        private Vector3? failedJumpSite;
        private bool jumping, airborne;
        private long jumpDeadline;
        private Vector3 jumpOrigin, jumpDirection;
        private sealed class WalkHistory
        {
            internal PlanetData Planet;
            internal WalkRouting.EscapeProgress Motion;
            internal readonly List<Vector3> Positions = new List<Vector3>();
        }
        private bool backingUp;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, WalkHistory> histories =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Player, WalkHistory>();
        internal string RecoveryStatus { get { return flight != null ? flight.Status : jumping ? "막힌 지점에서 전진 점프 시도 중" :
            backingUp ? "운반 경로가 막혀 열린 곳으로 이동 후 재접근 중" : repeatedCorner ? "같은 길이 다시 막혀 목적지까지 이어지는 외곽 우회로 탐색·이동 중" :
            detour != null || retryAt > 0 ? "장애물로 막혀 우회로를 다시 찾는 중" :
            blockedAhead.Count > 0 ? "막힌 지점을 피해 원래 작업 위치로 이동 중" : null; } }

        internal SurfaceWalk(Player player, SurfaceWalkMap.Path path)
        {
            if (path == null || path.Points.Length == 0 || player.currentOrder != null)
                throw new InvalidOperationException("이카루스가 지상 경로를 시작할 수 없습니다.");
            this.player = player;
            planet = player.planetData;
            points = path.Points;
            if (path.FlightAltitude > 0) plannedFlight = path;
            exitingOverlap = path.ExitingOverlap;
            target = points[points.Length - 1];
        }

        internal static SurfaceWalk LeaveOverlap(Player player, SurfaceWalkMap.Path path)
        {
            var destination = path.Points[path.Points.Length - 1];
            return new SurfaceWalk(player, path) { workCenter = destination, canWork = p => {
                Vector3 ground;
                return (p - destination).sqrMagnitude <= ArrivalSquared && SurfaceGround.TryWalkPoint(player.planetData, p, out ground);
            } };
        }

        internal static SurfaceWalk Begin(Player player, Vector3 target, Func<Vector3, bool> canWork = null, Vector3? jobCenter = null)
        {
            var map = SurfaceGround.Map(player.planetData, player.position);
            var center = jobCenter ?? target;
            var path = canWork == null ? map.Find(target) : map.FindWorkArea(target, player.mecha.buildArea, canWork);
            return new SurfaceWalk(player, path ?? new SurfaceWalkMap.Path { Points = new[] { target } })
                { canWork = canWork, workCenter = center };
        }

        internal static SurfaceWalk BeginApproach(Player player, Vector3 facility, float distance, float interactionRange = 0)
        {
            if(interactionRange>0 && player==AutomationActor.Current && CompanionTransit.On(player.planetData))
            {
                var direct=CompanionTransit.Approach(player.planetData,player.position,facility,distance,interactionRange);
                if(direct!=null) return new SurfaceWalk(player,direct,facility,distance,interactionRange);
            }
            return new SurfaceWalk(player, new SurfaceWalkMap.Path { Points = new[] { facility } })
                { approachRadius = distance, interactionRange = interactionRange, retryAt = 1 };
        }

        internal static SurfaceWalk ToWorksite(Player player, ConstructionWorksite.Choice site, Vector3 center, Func<Vector3, bool> inRange)
        {
            return new SurfaceWalk(player, site.Path) { canWork = inRange, workCenter = center, preferredSite = site };
        }

        internal SurfaceWalk(Player player, SurfaceWalkMap.Path path, Vector3 facility, float distance, float range)
            : this(player, path)
        {
            target = facility;
            approachRadius = distance;
            interactionRange = range;
        }

        // Keep the original pickup, mining order or worksite intact.
        // Only a fresh companion leg may take one short side trip.
        private SurfaceWalk fuelWalk;
        internal bool FuelFirst(long tick,AutoBuilder owner,ref AutoBuilder.RoadFuel supply)
        {
            if(FlightReturn.Owed(player)) return false;
            if(priced)
            {
                if(owner==null) supply.Visit(player,null,null,tick,ref fuelWalk,false);
                return false;
            }
            if(exitingOverlap || player!=AutomationActor.Current || !CompanionTransit.On(planet)) return false;
            if(fuelWalk==null)
            {
                if(supply.Destination!=0 || !supply.SelectFuel(player,owner,null,tick,ref fuelWalk,true,target,false))
                    return false;
                supply.Destination=0;
                deadline=tick+3600;
            }
            else supply.Visit(player,owner,null,tick,ref fuelWalk,false);
            try
            {
                if(tick<deadline && fuelWalk.Advance(tick)) return true;
            }
            catch(ProductionSiteUnavailable)
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: energy detour blocked tick="+tick);
            }
            fuelWalk.Dispose();
            fuelWalk=null;
            supply.EndFuelLeg(tick);
            supply.Visit(player,owner,null,tick,ref fuelWalk,false);
            // Replan from the fuel stop before issuing any old ground waypoint.
            plannedFlight=null;
            retryAt=1;
            return false;
        }

        // Return true while the native movement order is still active.
        internal bool Advance(long tick)
        {
            if (AutomationActor.Current != player || player.planetData != planet || player.sailing || !player.isAlive)
                throw new InvalidOperationException("이동 중 플레이어 또는 행성이 바뀌었습니다.");
            if (player.currentOrder != null && player.currentOrder != issued)
            {
                // Its own order is gone already. The next step orders the leg anew.
                issued = null;
                throw new ForeignOrder("다른 이동 명령이 들어와 자동 이동을 정지했습니다.");
            }
            // The order was cleared to settle a conflict between two jobs. The
            // way is open, so the same leg is ordered once more.
            if (issued != null && issued == Interrupted) issued = Interrupted = null;
            if(EnemyGround.Active && AutomationActor.IsCompanion && flight==null && !exitingOverlap &&
                (CompanionConstruction.Unsafe(player.factory,target) || canWork!=null && CompanionConstruction.Unsafe(player.factory,workCenter)))
            {
                bool reached=interactionRange>0 && (player.position-target).sqrMagnitude<=interactionRange*interactionRange ||
                    canWork!=null && canWork(player.position) || canWork==null && approachRadius<=0 &&
                    (player.position-target).sqrMagnitude<=ArrivalSquared;
                if(reached) { CancelOwnOrder(); return false; }
                Dispose();
                EnemyGround.Note(player.factory,"far","walk refused");
                throw new SurfaceRouteUnavailable(EnemyGround.WalkHold);
            }
            if (!priced)
            {
                priced = true;
                if (plannedFlight == null && flight == null && issued == null && !jumping && !backingUp && !exitingOverlap && retryAt == 0 &&
                    points.Length > 0 && CompanionTransit.On(planet) && !(interactionRange > 0 &&
                    (player.position - target).sqrMagnitude <= interactionRange * interactionRange) &&
                    !(canWork != null && preferredSite == null && canWork(player.position)))
                {
                    plannedFlight = CompanionTransit.Flight(player, points[points.Length - 1]);
                    if (plannedFlight != null) points = plannedFlight.Points;
                }
            }
            if (plannedFlight != null)
            {
                CancelOwnOrder();
                flight = new InterplanetaryFlight(plannedFlight);
                plannedFlight = null;
                flightAttempts++;
            }
            if (flight != null)
            {
                flight.Tick();
                if (!flight.Complete) return true;
                flight.Dispose();
                flight = null;
                if (canWork == null && approachRadius <= 0 && (player.position - target).sqrMagnitude <= ArrivalSquared) return false;
                // A hop ends within a stride of its stand. Walk the rest directly.
                retryAt = CompanionTransit.On(planet) && index < points.Length &&
                    (player.position - points[points.Length - 1]).sqrMagnitude <= 36f ? 0 : tick;
            }
            if (jumping)
            {
                var action = player.controller.actionWalk;
                if (action != null && !action.isGrounded) airborne = true;
                if (!airborne && tick < jumpDeadline || airborne && action != null && !action.isGrounded && tick < jumpDeadline + 1800)
                    return true;
                EndJump();
                if (airborne && Vector3.Dot(player.position - jumpOrigin, jumpDirection) > 1f &&
                    SurfaceGround.SegmentOpen(planet, player.position, points[index]))
                {
                    closestSquared = (player.position - points[index]).sqrMagnitude;
                    deadline = tick + ProgressTimeout();
                }
                else
                {
                    failedJumpSite = jumpOrigin;
                    RememberObstruction(true);
                    CancelOwnOrder();
                    if (!Replan(tick)) return true;
                }
            }
            RememberPosition();
            if (interactionRange > 0 && (player.position - target).sqrMagnitude <= interactionRange * interactionRange ||
                canWork != null && canWork(player.position) && (preferredSite == null || (player.position - target).sqrMagnitude <= ArrivalSquared))
            {
                histories.GetOrCreateValue(player).Motion=default(WalkRouting.EscapeProgress);
                CancelOwnOrder();
                return false;
            }
            if(AutomationActor.IsCompanion && detour==null && interactionRange>0 && canWork==null &&
                player.movementState==EMovementState.Walk && RecoverBlockedPickup(tick)) return true;
            if (detour != null || retryAt > 0)
            {
                if (tick < retryAt || !Replan(tick)) return true;
            }
            if (issued != null)
            {
                float distance = (player.position - points[index]).sqrMagnitude;
                bool last = index == points.Length - 1;
                if (last && canWork != null && distance <= ArrivalSquared &&
                    (issued.targetReached || player.currentOrder == null || tick >= deadline))
                {
                    // RTS can finish within its arrival tolerance while the outermost belt
                    // tile is still beyond drone reach. Only canWork above completes this trip.
                    rejectedWorkStands.Add(points[index]);
                    if (rejectedWorkStands.Count >= 8)
                    {
                        CancelOwnOrder();
                        throw new SurfaceRouteUnavailable("작업 위치 여덟 곳에서 드론 사거리를 충족하지 못해 부지를 재계산합니다.");
                    }
                    CancelOwnOrder();
                    Replan(tick);
                    return true;
                }
                float reach = approachRadius + 1.9f;
                bool arrived = canWork == null && (approachRadius > 0 ? distance <= 1f || issued.targetReached && distance <= ArrivalSquared &&
                    (player.position - target).sqrMagnitude <= reach * reach : (player.position - target).sqrMagnitude <= ArrivalSquared);
                if (last ? arrived : distance <= 0.0625f || issued.targetReached && distance <= ArrivalSquared)
                {
                    // RTS can acknowledge a waypoint before physically reaching the corner. If
                    // that leaves the next leg obstructed, aim just past the corner on this leg.
                    if (!last && distance > 0.04f && !SurfaceGround.SegmentOpen(planet, player.position, points[index + 1]))
                    {
                        Vector3 beyond = (points[index] + (points[index] - legStart).normalized *
                            Mathf.Max(0.3f, player.mecha.walkSpeed * 0.1f)).normalized * points[index].magnitude;
                        if ((issued.target - beyond).sqrMagnitude > 0.01f && SurfaceGround.SegmentOpen(planet, player.position, beyond))
                        {
                            CancelOwnOrder();
                            issued = OrderNode.MoveTo(beyond);
                            player.Order(issued, false);
                            deadline = tick + ProgressTimeout();
                            return true;
                        }
                    }
                    CancelOwnOrder();
                    index++;
                }
                else if (player.currentOrder == issued)
                {
                    if (Math.Sqrt(distance) + 0.35 < Math.Sqrt(closestSquared))
                    {
                        closestSquared = distance;
                        deadline = tick + ProgressTimeout();
                    }
                    if (tick < deadline)
                        return true;
                    if (TryJump(tick, true)) return true;
                    RememberObstruction(true);
                    CancelOwnOrder();
                    if (!Replan(tick)) return true;
                }
                else
                {
                    if (TryJump(tick, false)) return true;
                    RememberObstruction(true);
                    issued = null;
                    if (!Replan(tick)) return true;
                }
            }

            if (index >= points.Length)
            {
                if(!backingUp) return false;
                backingUp=false;
                retryAt=tick;
                return true;
            }
            if (!(exitingOverlap && index == 0) && !SurfaceGround.SegmentOpen(planet, player.position, points[index]))
            {
                if (TryJump(tick, false)) return true;
                RememberObstruction(false);
                if (!Replan(tick)) return true;
            }
            closestSquared = (player.position - points[index]).sqrMagnitude;
            deadline = tick + ProgressTimeout();
            legStart = player.position;
            issued = OrderNode.MoveTo(points[index]);
            player.Order(issued, false);
            return true;
        }

        private bool RecoverBlockedPickup(long tick)
        {
            var history=histories.GetOrCreateValue(player);
            var p=player.position;
            int attempt=history.Motion.Recovery(tick,p.x,p.y,p.z);
            if(attempt==0) return false;
            CancelOwnOrder();
            CancelDetour();
            if(attempt>1 && flightAttempts<2)
                plannedFlight=SurfaceGround.StudyEscapeFlight(player,attempt-2);
            if(plannedFlight!=null) { backingUp=false; return true; }
            var route=SurfaceGround.Map(planet,p).BackUp(target,attempt-1);
            if(route==null || attempt>4)
                throw new SurfaceRouteUnavailable("같은 지점의 운반 경로가 막혀 다른 출발 지점과 보급처를 찾습니다.");
            index=0;
            points=route.Points;
            exitingOverlap=route.ExitingOverlap;
            backingUp=true;
            retryAt=0;
            return false;
        }

        internal static bool Pending(ref SurfaceWalk walk, long tick)
        {
            if (walk == null)
                return false;
            if (walk.Advance(tick))
                return true;
            walk.Dispose();
            walk = null;
            return false;
        }

        private long ProgressTimeout()
        {
            return 180 + (long)Math.Ceiling(60 / Math.Max(0.5, player.mecha.walkSpeed));
        }

        private bool TryJump(long tick, bool stalled)
        {
            if(AutomationActor.IsCompanion) return false;
            var action = player.controller.actionWalk;
            var mecha = player.mecha;
            if (action == null || !action.isGrounded || action.jumpCoolTime > 0 || action.flyUpChance > 0 ||
                player.movementState != EMovementState.Walk || mecha.jumpSpeed <= 0 || mecha.coreEnergy < mecha.jumpEnergy * mecha.reactorPowerConsRatio)
                return false;
            Vector3 here = player.position;
            if (failedJumpSite.HasValue && (failedJumpSite.Value - here).sqrMagnitude < 100f ||
                jumpSites.Exists(p => (p - here).sqrMagnitude < 16f)) return false;
            Vector3 direction = Vector3.ProjectOnPlane(points[index] - here, here.normalized).normalized;
            if (direction.sqrMagnitude < 0.5f) return false;
            Vector3 ahead = here + direction * Math.Min(3f, Vector3.Distance(points[index], here));
            Vector3 dry;
            if (!SurfaceGround.TryDry(planet, ahead, out dry) || !stalled && SurfaceGround.SegmentOpen(planet, here, dry)) return false;
            if (jumpSites.Count == 16) jumpSites.RemoveAt(0);
            jumpSites.Add(here);
            jumpOrigin = here;
            jumpDirection = direction;
            if (issued == null || player.currentOrder == null || issued.targetReached)
            {
                CancelOwnOrder();
                issued = OrderNode.MoveTo(points[index]);
                player.Order(issued, false);
            }
            airborne = false;
            jumping = true;
            jumpRequest = this;
            jumpDeadline = tick + 150;
            return true;
        }

        private void EndJump()
        {
            if (jumpRequest == this) jumpRequest = null;
            jumping = false;
        }

        [HarmonyPatch(typeof(PlayerMove_Walk), "UpdateJump")]
        internal static class JumpPatch
        {
            internal static void Prefix(PlayerMove_Walk __instance, out bool __state)
            {
                __state = false;
                var trip = jumpRequest;
                if (trip == null || __instance != trip.player.controller.actionWalk || AutomationActor.Current != trip.player ||
                    GameMain.isPaused || VFInput.inFullscreenGUI || trip.player.currentOrder != trip.issued ||
                    !__instance.isGrounded || __instance.jumpCoolTime > 0 || __instance.flyUpChance > 0) return;
                jumpRequest = null;
                if (__instance.controller.input0.z != 0) return;
                __instance.controller.input0.z = 1;
                __state = true;
            }

            internal static void Finalizer(PlayerMove_Walk __instance, bool __state)
            {
                if (__state) __instance.controller.input0.z = 0;
            }
        }

        private void RememberObstruction(bool orderFailed)
        {
            Vector3 here = player.position;
            bool seen = rejectedTurns.Exists(point => (point - here).sqrMagnitude <= 9);
            if (seen)
            {
                repeatedCorner = true;
                if (++repeatedFailures >= 8)
                {
                    CancelOwnOrder();
                    throw new SurfaceRouteUnavailable("외곽 우회 후에도 같은 지점에서 이동이 반복되어 다른 작업 위치를 찾습니다.");
                }
            }
            else
            {
                if (!rejectedTurns.Exists(point => (point - here).sqrMagnitude < 144)) repeatedFailures = 0;
                if (rejectedTurns.Count == 16) rejectedTurns.RemoveAt(0);
                rejectedTurns.Add(here);
            }
            if (orderFailed || seen)
            {
                Vector3 obstacle = SurfaceWalkMap.BlockedAhead(here, points[index]);
                if (blockedAhead.Exists(point => (point - obstacle).sqrMagnitude < 0.25f)) return;
                if (blockedAhead.Count == 16) blockedAhead.RemoveAt(0);
                blockedAhead.Add(obstacle);
            }
        }

        private void RememberPosition()
        {
            var history = histories.GetValue(player, key => new WalkHistory());
            var points = history.Positions;
            if (history.Planet != planet || points.Count > 0 && (player.position - points[points.Count - 1]).sqrMagnitude > 100)
            {
                history.Planet = planet;
                history.Motion=default(WalkRouting.EscapeProgress);
                points.Clear();
            }
            if (points.Count > 0 && (player.position - points[points.Count - 1]).sqrMagnitude < 1.44f) return;
            for (int i = points.Count - 2; i >= 0; i--)
            {
                if ((player.position - points[i]).sqrMagnitude >= 1.44f) continue;
                points.RemoveRange(i, points.Count - i);
                break;
            }
            if (points.Count >= 640) points.RemoveRange(0, 64);
            points.Add(player.position);
        }

        // The NPC already has a paid, planet-local flight controller. On a
        // long haul check a safe landing and actual charge before surveying
        // thousands of walking cells through the surrounding factory.
        internal static SurfaceWalkMap.Path FasterPickupFlight(Player player, Vector3 target)
        {
            if (!AutomationActor.IsCompanion || player != AutomationActor.Current || player.mecha.thrusterLevel < 1 ||
                player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.65 ||
                (target - player.position).sqrMagnitude < 120f * 120f) return null;
            var hop = SurfaceGround.FlightPath(player, target, 8, p => (p - target).sqrMagnitude <= 7.5f * 7.5f);
            if (hop == null) return null;
            double walking = (SurfaceGround.ArcLength(player.planetData,player.position,target) - 8) /
                Math.Max(0.1f,player.mecha.walkSpeed);
            return hop.FlightSeconds + 1 < walking ? hop : null;
        }

        // Rejection belongs to the requested port and the current starting point.
        // A faster travel mode must also honor it until the site or capabilities change.
        private static bool EarlyPickup(Player actor,Vector3 target,float preferred,
            out RelayPath previous,out SurfaceWalkMap.Path route)
        {
            previous=FindRelay(actor,target,preferred);
            route=null;
            if(previous!=null && previous.Unreachable(actor)) return true;
            route=FasterPickupFlight(actor,target);
            if(route!=null) return true;
            if(!CompanionTransit.On(actor.planetData)) return false;
            if(previous==null) previous=RelaySurvey(actor,target,preferred);
            route=previous.Route;
            if(route==null) previous.ReportReachability(actor,true);
            return true;
        }

        internal static SurfaceWalkMap.Path PickupPath(Player player, SurfaceWalkMap map, Vector3 target, float preferred = 5)
        {
            if (AutomationActor.IsCompanion && player == AutomationActor.Current)
            {
                RelayPath previous;
                SurfaceWalkMap.Path hop;
                if(EarlyPickup(player,target,preferred,out previous,out hop)) return hop;
                if(previous!=null && previous.Route!=null) return previous.Route;
                var local = map.FindPickup(target,preferred,8);
                if (local != null) return local;
                // Exhausted the normal grid. Price an actual safe flight before
                // searching the history and the fine grids at each possible exit.
                hop = SurfaceGround.FlightPath(player,target,8,p => (p-target).sqrMagnitude <= 7.5f * 7.5f);
                return hop ?? RetraceApproach(player,target,8) ??
                    SurfaceWalkMap.Detour(player.planetData.realRadius,player.position,target,
                        (Vector3 point, out Vector3 dry) => SurfaceGround.TryWalkPoint(player.planetData,point,out dry),
                        new List<Vector3>(),preferred,pickupRange:8);
            }
            Vector3 stand;
            float length;
            var path = map.TryApproach(target, preferred, out stand, out length) ? map.Find(stand) : null;
            return path ?? RetraceApproach(player, target, 8) ?? map.FindInteraction(target, preferred, 8) ??
                SurfaceGround.FlightPath(player, target, 8, p => (p - target).sqrMagnitude <= 7.5f * 7.5f);
        }

        internal static SurfaceWalkMap.Path RetraceApproach(Player player, Vector3 target, float range)
        {
            var plan = new SurfaceWalkMap.DetourPlan();
            foreach (var step in RetraceSteps(player, target, range, p => (p - target).sqrMagnitude <= range * range,
                null, plan, false)) { }
            return plan.Route;
        }

        private static IEnumerable<int> RetraceSteps(Player player, Vector3 target, float range,
            Func<Vector3, bool> eligible, List<Vector3> failedHeadings, SurfaceWalkMap.DetourPlan result, bool sliced)
        {
            WalkHistory history;
            var planet = player.planetData;
            if (!histories.TryGetValue(player, out history) || history.Planet != planet || history.Positions.Count == 0) yield break;
            var recent = sliced ? new List<Vector3>(history.Positions) : history.Positions;
            var from = player.position;
            if ((from - recent[recent.Count - 1]).sqrMagnitude > 16) yield break;
            var back = new List<Vector3>();
            var avoid = failedHeadings == null ? new List<Vector3>() : new List<Vector3>(failedHeadings);
            avoid.Add(from);
            float walked = 0, nextCheck = 5;
            Vector3 ground;
            bool overlap = !SurfaceGround.TryWalkPoint(planet, from, out ground);
            for (int i = recent.Count - 1; i >= 0 && walked < 48; i--)
            {
                var point = recent[i];
                float step = (point - from).magnitude;
                if (step < 0.4f) continue;
                if (back.Count == 0 && overlap && !SurfaceGround.TryWalkPoint(planet, point, out ground))
                {
                    if (step > 4) break;
                    continue;
                }
                if ((back.Count > 0 || !overlap) && !SurfaceGround.SegmentOpen(planet, from, point)) break;
                back.Add(point);
                walked += step;
                from = point;
                if (walked < nextCheck) continue;
                nextCheck += 8;
                SurfaceWalkMap.Path onward;
                if (failedHeadings == null)
                {
                    // Limit speculative pickup surveys to the nearby walking grid.
                    var local = new SurfaceWalkMap(planet.realRadius, point, (Vector3 candidate, out Vector3 dry) =>
                        SurfaceGround.TryWalkPoint(planet, candidate, out dry) && (dry - player.position).sqrMagnitude > 4);
                    local.BeginWorkSurvey();
                    if(AutomationActor.IsCompanion && range==8)
                    {
                        onward=null;
                        foreach(var stepSearch in local.PickupSteps(target,5,range,sliced,path=>onward=path))
                            yield return stepSearch;
                    }
                    else onward=local.FindWorkArea(target,range,eligible);
                }
                else
                {
                    // The history already supplies distinct exits. Do not branch
                    // into another sixteen alternative starts at every waypoint.
                    var rest = new SurfaceWalkMap.DetourPlan();
                    foreach (var stepSearch in SurfaceWalkMap.DetourSteps(planet.realRadius, point, target,
                        (Vector3 candidate, out Vector3 dry) => SurfaceGround.TryWalkPoint(planet, candidate, out dry),
                        avoid, range, true, eligible, 0, rest, sliced, !sliced)) yield return stepSearch;
                    onward = rest.Route;
                }
                if (onward == null) continue;
                back.AddRange(onward.Points);
                result.Route = new SurfaceWalkMap.Path { Points = back.ToArray(), Length = walked + onward.Length, ExitingOverlap = overlap };
                yield break;
            }
        }

        private IEnumerable<int> PlanDetour(bool sliced)
        {
            SurfaceWalkMap.Path path = null;
            var plan = new SurfaceWalkMap.DetourPlan();
            SurfaceWalkMap.GroundProbe groundProbe = (Vector3 point, out Vector3 ground) =>
                SurfaceGround.TryWalkPoint(planet, point, out ground);
            Func<Vector3, bool> eligible = canWork == null ? null : (Func<Vector3, bool>)(candidate => canWork(candidate) &&
                !rejectedWorkStands.Exists(rejected => (candidate - rejected).sqrMagnitude <= ArrivalSquared));
            var avoid = blockedAhead;
            if (repeatedCorner)
            {
                avoid = new List<Vector3>(blockedAhead);
                // Keep a way out of the current corner, but do not route back into the last one.
                foreach (var corner in rejectedTurns)
                    if ((corner - player.position).sqrMagnitude > 16 && (corner - target).sqrMagnitude > ArrivalSquared)
                        avoid.Add(corner);
            }
            Vector3 destination = canWork == null ? target : workCenter;
            float range = canWork == null ? approachRadius : player.mecha.buildArea;
            bool pickup = AutomationActor.IsCompanion && canWork == null && interactionRange > 0;
            bool blocked = repeatedCorner && repeatedFailures >= 2 || failedSearches > 0;
            if (AutomationActor.IsCompanion && flightAttempts < 2 && player.mecha.thrusterLevel > 0 &&
                (blocked || (destination-player.position).sqrMagnitude >= 120f*120f &&
                    player.mecha.coreEnergy >= player.mecha.coreEnergyCap * 0.65))
            {
                float landingRange = pickup ? interactionRange : range;
                var hop = SurfaceGround.FlightPath(player, destination, landingRange,
                    pickup ? (Func<Vector3,bool>)(p => (p-target).sqrMagnitude <= interactionRange*interactionRange) : eligible);
                double walkSeconds = (SurfaceGround.ArcLength(planet,player.position,destination)-landingRange) /
                    Math.Max(0.1f,player.mecha.walkSpeed);
                if (hop != null && (blocked || hop.FlightSeconds + 1 < walkSeconds))
                {
                    CancelOwnOrder();
                    preferredSite = null;
                    plannedFlight = hop;
                    yield break;
                }
            }
            if (preferredSite != null)
            {
                if (preferredDetours++ < 2 && eligible(target))
                {
                    foreach (var step in SurfaceWalkMap.DetourSteps(planet.realRadius, player.position, target, groundProbe,
                        avoid, 0, repeatedCorner, null, 0, plan, sliced, !sliced)) yield return step;
                    path = plan.Route;
                    if (path != null)
                    {
                        var end = path.Points[path.Points.Length - 1];
                        if ((end - target).sqrMagnitude > ArrivalSquared || !eligible(end) || !preferredSite.WorthDetour(path))
                            path = null;
                    }
                }
                if (path == null) preferredSite = null;
            }
            if (path == null)
            {
                foreach (var step in SurfaceWalkMap.DetourSteps(planet.realRadius, player.position, destination, groundProbe,
                    avoid, range, repeatedCorner, eligible, pickup ? interactionRange : 0, plan, sliced, true)) yield return step;
                path = plan.Route;
            }
            if (path == null && interactionRange > 0 && !pickup)
                path = SurfaceWalkMap.Detour(planet.realRadius, player.position, target, groundProbe, avoid, interactionRange, repeatedCorner,
                    point => (point - target).sqrMagnitude <= interactionRange * interactionRange);
            if (path == null)
            {
                if (eligible == null && interactionRange > 0)
                {
                    range = interactionRange;
                    eligible = point => (point - target).sqrMagnitude <= interactionRange * interactionRange;
                }
                if (sliced && flightAttempts < 2)
                {
                    var hop = SurfaceGround.FlightPath(player, destination, range, eligible);
                    if (hop != null)
                    {
                        CancelOwnOrder();
                        preferredSite = null;
                        plannedFlight = hop;
                        yield break;
                    }
                }
                plan.Route = null;
                foreach (var step in RetraceSteps(player, destination, range, eligible, avoid, plan, sliced)) yield return step;
                path = plan.Route;
            }
            if (path == null && !sliced || repeatedCorner && repeatedFailures >= 2)
            {
                if (flightAttempts < 2)
                {
                    var hop = SurfaceGround.FlightPath(player, destination, range, eligible);
                    if (hop != null)
                    {
                        CancelOwnOrder();
                        preferredSite = null;
                        plannedFlight = hop;
                        yield break;
                    }
                }
            }
            detourResult = path;
        }

        private void CancelDetour()
        {
            if (detour != null) detour.Dispose();
            detour = null;
            detourResult = null;
        }

        private bool Replan(long tick)
        {
            backingUp=false;
            bool sliced = AutomationActor.IsCompanion;
            if (detour != null && (detourOrigin - player.position).sqrMagnitude > 0.25f)
                CancelDetour();
            if (detour == null)
            {
                detourOrigin = player.position;
                detour = PlanDetour(sliced).GetEnumerator();
            }
            long allowance=SearchBudget.Ticks(2);
            if(allowance<=0) return false;
            long end = System.Diagnostics.Stopwatch.GetTimestamp() + allowance;
            int remaining = 24;
            try
            {
                while (detour.MoveNext())
                    if (sliced && (--remaining == 0 || System.Diagnostics.Stopwatch.GetTimestamp() >= end)) return false;
            }
            catch { CancelDetour(); throw; }
            var path = detourResult;
            CancelDetour();
            if (plannedFlight != null) return false;
            if (path == null)
            {
                if (++failedSearches >= 3)
                    throw new SurfaceRouteUnavailable("현재 위치에서 목적지까지 이어지는 지상 우회로를 찾지 못해 작업 위치를 재계산합니다.");
                retryAt = tick + 180;
                return false;
            }
            failedSearches = 0;
            retryAt = 0;
            points = path.Points;
            exitingOverlap = path.ExitingOverlap;
            index = 0;
            return true;
        }

        private void CancelOwnOrder()
        {
            if (issued != null && AutomationActor.Current == player && player.currentOrder == issued && player.orders.orderCount == 0)
                player.ClearOrders();
            issued = null;
        }

        public void Dispose()
        {
            if(fuelWalk!=null) { fuelWalk.Dispose(); fuelWalk=null; }
            EndJump();
            CancelDetour();
            if (flight != null) { flight.Dispose(); flight = null; }
            CancelOwnOrder();
        }
    }
}
