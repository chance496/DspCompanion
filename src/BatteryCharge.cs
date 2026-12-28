using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class BatteryCharge : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly Player player = AutomationActor.Current;
        private readonly PlanetFactory factory = AutomationActor.Planet.factory;
        private readonly GameData game = GameMain.data;
        private readonly ItemProto battery;
        private readonly int fullItem;
        private int goal;
        private readonly SurfaceOutlet[] sources;
        private SavedWork rack;
        private List<BuildPreview> pendingRack;
        private IEnumerator<bool> generatorSites;
        private SavedWork priorRack;
        private SurfaceWalk walk;
        private AutoBuilder builder;
        private IAutomaticConstruction ore;
        private readonly HashSet<int> rackNetworks = new HashSet<int>();
        private long lastEnergy, networkHighWater, timeout, nextTick, recoveryAt;

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal bool Parked { get { return rack!=null && rack.RetryCharge>GameMain.gameTick; } }
        // Only an orbital lot may reserve more than the normal rack. Once
        // every paid drone has landed, the native grid can charge unattended.
        internal int CollectorCells;
        internal bool Gathering { get; private set; }

        // A standing collector rack is finished, paid equipment. Only its
        // owner may redeem it. Generations are local to this load.
        private long[] rackOwners;
        internal bool StandingRack { get { return rackOwners!=null && rack!=null; } }
        internal int RackCount { get { return rack.Parts.Where((p,i)=>rack.Owners[i]>0 && p.item.ID==battery.ID).Count(); } }

        private void ReserveRack(bool hold)
        {
            for(int i=0;i<rack.Owners.Length;i++)
                if(rackOwners[i]>0) FactoryStock.HoldCell(factory,rack.Owners[i],rackOwners[i],hold);
        }

        private void SignRack()
        {
            rackOwners=rack.Owners.Select(id=>id>0 ? FactoryStock.Generation(factory,id) : 0).ToArray();
        }

        // -1 means changed. Zero means the grid still has work to do.
        internal int RackState()
        {
            if(factory==null) return -1;
            var ps=factory.powerSystem;
            if(!StandingRack || !rack.ByCompanion || rack.Invalidated || rack.Retiring || rack.PaidOnly || factory.planet==null ||
                rack.Planet!=factory.planet.id || ps==null || ps.accPool==null || factory.entityPool==null) return -1;
            bool ready=true;
            for(int i=0;i<rack.Owners.Length;i++)
            {
                int id=rack.Owners[i];
                if(id==0 && rackOwners[i]==0) continue; // Already returned by this job.
                var p=rack.Parts[i];
                if(id<=0 || !rack.Issued[i] || !ConstructionRecovery.Matches(factory,id,p) ||
                    FactoryStock.Foreign(factory,id) || rackOwners[i]<=0 ||
                    FactoryStock.Generation(factory,id)!=rackOwners[i]) return -1;
                if(p.item.ID!=battery.ID) continue;
                int a=factory.entityPool[id].powerAccId;
                if(a<=0 || a>=ps.accCursor || a>=ps.accPool.Length) return -1;
                var cell=ps.accPool[a];
                if(cell.id!=a || cell.entityId!=id || cell.maxEnergy!=battery.prefabDesc.maxAcuEnergy) return -1;
                if(!LogisticsSimulation.BatteryReady(cell.curEnergy,cell.maxEnergy) || cell.networkId<=0 ||
                    ps.netPool==null || cell.networkId>=ps.netCursor || cell.networkId>=ps.netPool.Length ||
                    ps.netPool[cell.networkId]==null) ready=false;
            }
            return ready ? 1 : 0;
        }
        private int Batch(int missing)
        {
            int cap=CollectorCells>0 && GameMain.history.TechUnlocked(1606) ?
                Math.Min(200,CollectorCells) : RackLimit();
            return Math.Min(cap,missing);
        }

        private void ParkRack(long tick)
        {
            rack.RetryCharge=nextTick=tick+600;
            Status="축전지 랙 전력망 재연결 대기 · 결제한 설비 보존";
            if (walk!=null) { walk.Dispose(); walk=null; }
        }

        public bool Travelling { get { return ore is IInterplanetaryRun && ((IInterplanetaryRun)ore).Travelling; } }

        internal BatteryCharge(int item, int needed, SurfaceOutlet[] sources)
        {
            battery = EmptyItem(item);
            if (battery == null || needed <= 0)
                throw new InvalidOperationException("요청한 물품을 일반 축전지 충전으로 확보할 수 없습니다.");
            fullItem = item;
            goal = player.package.GetItemCount(item) + needed;
            this.sources = sources;
            Status = battery.name + " 충전 준비 중";
        }

        internal static bool CanMake(int id) { return EmptyItem(id) != null; }

        internal void SaveCharge(BlockRecord r)
        {
            r.I=new[]{fullItem,goal,CollectorCells,Gathering ? 1 : 0};
            r.T=new[]{lastEnergy,networkHighWater,timeout,nextTick,recoveryAt};
            if(StandingRack)
            {
                bool intact=RackState()>=0;
                r.Add("standing",intact ? 1 : 0);
                if(!intact) return;
            }
            SaveRack(r,rack,"live");
            SaveRack(r,priorRack ?? (builder==null ? null : builder.PreviousChargingWork),"prior");
            if(builder!=null) builder.SaveBlockJob(r.Add("builder"));
        }
        private void SaveRack(BlockRecord r,SavedWork work,string key)
        {
            if(work==null) return;
            var a=r.Add(key,work.Owners.Where(i=>i>0).ToArray());
            a.Bytes=FactoryStock.Proof(factory,a.I);
            a.Add("plan").Bytes=ConstructionLedger.Write(new[]{work});
        }
        private static SavedWork LoadRack(PlanetFactory f,BlockRecord r)
        {
            if(r==null) return null;
            var plan=ConstructionLedger.Read(r.Get("plan").Bytes).Single();
            var work=ConstructionRecovery.BlockJob(f,plan);
            if(work==null || !FactoryStock.ValidProof(f,r)) throw new System.IO.InvalidDataException("changed rack");
            return work;
        }
        internal static BatteryCharge LoadCharge(PlanetFactory f,BlockRecord r)
        {
            var c=new BatteryCharge(r.I[0],1,FactoryStock.In(f)) { goal=r.I[1],CollectorCells=r.I[2],Gathering=r.I[3]!=0,
                lastEnergy=r.T[0],networkHighWater=r.T[1],timeout=r.T[2],nextTick=r.T[3],recoveryAt=r.T[4],
                priorRack=LoadRack(f,r.Get("prior")) };
            var standing=r.Get("standing");
            var live=r.Get("live");
            if(standing==null) c.rack=LoadRack(f,live);
            else
            {
                if(standing.I.Length!=1 || standing.I[0]!=1 || c.CollectorCells<=0 || c.fullItem!=2207 ||
                    live==null || r.Get("builder")!=null || c.priorRack!=null || !FactoryStock.ValidProof(f,live))
                    throw new System.IO.InvalidDataException("changed collector rack");
                c.rack=ConstructionLedger.Read(live.Get("plan").Bytes).Single();
                if(c.rack.ChargeItem!=c.fullItem || !c.rack.Owners.Where(i=>i>0).SequenceEqual(live.I))
                    throw new System.IO.InvalidDataException("collector receipt");
                c.SignRack();
                if(c.RackState()<0) throw new System.IO.InvalidDataException("collector ownership");
                c.ReserveRack(true);
                c.Status="궤도 채집기용 축전지 충전 중";
            }
            if(r.Get("builder")!=null)
            {
                BuildPreview[] parts;
                var job=c.builder=AutoBuilder.LoadBlockJob(f,r.Get("builder"),out parts);
                job.ChargeItem=c.fullItem; job.ChargeGoal=c.goal;
                job.PreviousChargingWork=c.priorRack; c.priorRack=null;
                job.Phase=RemoteIndustry.Current.Campaign;
                job.ExpeditionEquipment=job.CommissioningPower=true;
            }
            return c;
        }
        internal static BatteryCharge ResumeRack(SavedWork saved)
        {
            var job = new BatteryCharge(saved.ChargeItem, 1, FactoryStock.In(AutomationActor.Planet.factory));
            job.goal = saved.ChargeGoal;
            job.rack = saved;
            job.timeout = GameMain.gameTick + 7200;
            return job;
        }

        private static int RackLimit()
        {
            return RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling && GameMain.history.TechUnlocked(1606) ? 20 : 8;
        }

        internal static double EstimateMinutes(int item, long count)
        {
            if (count <= 0) return 0;
            ItemProto battery = EmptyItem(item);
            if (battery == null || battery.prefabDesc.inputEnergyPerTick <= 0 || GameMain.data == null)
                return double.PositiveInfinity;
            var player = AutomationActor.Current;
            if (player == null || player.factory == null) return double.PositiveInfinity;
            BuildPreview wind;
            long surplus;
            RackPlan plan;
            var sites = RackSites(player, battery, (int)Math.Min(RackLimit(), count), out wind, out surplus,count,out plan);
            if (plan!=null) return plan.Ticks/3600;
            return sites == null ? double.PositiveInfinity : ChargeMinutes(count, sites.Length, battery.prefabDesc, surplus);
        }

        // The grid gives the first cell its accepted input before offering the remaining joules
        // to the next. Jump to each rate change; no need to simulate thousands of identical ticks.
        private static long RackTicks(int cells, PrefabDesc desc, long surplus)
        { return LogisticsSimulation.SerialTicks(cells,desc.maxAcuEnergy,desc.inputEnergyPerTick,surplus); }

        private static double ChargeMinutes(long count, int slots, PrefabDesc desc, long surplus)
        {
            return ((double)(count / slots) * RackTicks(slots, desc, surplus) +
                RackTicks((int)(count % slots), desc, surplus)) / 3600.0;
        }

        private static ItemProto EmptyItem(int full)
        {
            ItemProto charged = LDB.items.Select(full);
            ItemProto empty = LDB.items.Select(full - 1);
            if (charged == null || empty == null || empty.prefabDesc == null || !empty.prefabDesc.isAccumulator ||
                !empty.prefabDesc.isPowerNode || empty.ModelIndex != charged.ModelIndex || empty.HeatValue != 0 ||
                charged.HeatValue <= 0 || charged.HeatValue != empty.prefabDesc.maxAcuEnergy)
                return null;
            return empty;
        }

        internal void PauseReturn()
        {
            if(walk!=null) { walk.Dispose(); walk=null; }
            Gathering=false;
            Status="궤도 채집기용 축전지 충전 중";
        }

        private void FinishCollectorRack()
        {
            if(!rack.ByCompanion || rack.Owners.Any(i=>i<0)) return;
            // Never let generic recovery compete with the orbit record,
            // even if saved in the middle of a withdrawal.
            bool changed=rack.Owners.Any(i=>i==0) || ConstructionRecovery.Edits(rack)!=null;
            if(!changed && rack.Owners.Any(id=>FactoryStock.Generation(factory,id)<=0))
                FactoryStock.RecordStanding(factory,rack,false,true);
            ConstructionRecovery.Finished(game,rack);
            if(changed) throw new ProductionSiteUnavailable("축전지 랙 변경 · 남은 설비 보존");
            SignRack();
            ReserveRack(true);
            Status="궤도 채집기용 축전지 충전 중";
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (ore != null)
            {
                ore.Tick();
                Status = ore.Status;
                if (ore.Complete)
                {
                    ore.Dispose();
                    ore = null;
                    builder.ResumeAfterExpedition();
                }
                return;
            }
            if (GameMain.data != game || AutomationActor.Current != player || player.factory != factory || player.sailing ||
                player.inhandItemId != 0 || player.controller.actionBuild.active)
                throw new InvalidOperationException("축전지를 충전하던 이카루스의 상태가 바뀌었습니다.");
            long tick = GameMain.gameTick;
            if (walk != null)
            {
                if (walk.Advance(tick)) return;
                walk.Dispose(); walk = null;
                timeout = tick + 7200;
            }
            if((generatorSites!=null || builder==null && tick>=nextTick) && MuzzleClearance.WaitForGround(factory)) return;
            if(generatorSites!=null) { ExtendRack(); return; }
            if (builder != null)
            {
                try { builder.Tick(); }
                catch (SupplyShortage shortage)
                {
                    if (!OreExpedition.CanImport(factory, shortage.Item))
                        throw;
            if (AutomationActor.IsCompanion)
            {
                // A collector's rack can be the job which needs the ore.
                // Keep its paid work alive while the local station handles
                // this finite bill, just as for the outer expedition kit.
                var owner=RemoteIndustry.Current;
                var home=factory.planet;
                int item=shortage.Item;
                if (owner==null || !owner.Scaling || !owner.Campaign.Local(factory) ||
                    (item!=1003 && item!=1004) || !owner.OreDock(home,item) ||
                    owner.Exporter(home,item)==null || StationSupply.SourcePlanet(home,item)==null ||
                    !StationSupply.HasOwnedHub(home)) throw;
                ore=new StationSupply(item,shortage.Needed,FactoryStock.In(factory));
                Debug.Log("DSP Layout Planner site search: rack freight tick="+GameMain.gameTick+
                    " item="+item+" units="+shortage.Needed);
                return;
            }
            ore = new OreExpedition(shortage.Item, shortage.Needed);
                    return;
                }
                Status = builder.Status;
                if (!builder.Complete)
                    return;
                rack = builder.ConstructionWork;
                if (rack == null || rack.ChargeItem != fullItem)
                    throw new InvalidOperationException("이 작업이 지불한 축전지 랙의 건설 기록을 찾지 못했습니다.");
                builder.Dispose();
                builder = null;
                if(CollectorCells>0 && AutomationActor.IsCompanion && PlayerStock.Grown(factory))
                    FinishCollectorRack();
                lastEnergy = networkHighWater = 0;
                timeout = tick + 7200;
                return;
            }
            if (tick < nextTick)
                return;
            nextTick = tick + 15;
            if (rack == null)
            {
                int remaining = goal - player.package.GetItemCount(fullItem);
                if (remaining <= 0)
                {
                    Status = LayoutPlanner.ItemName(fullItem) + " 충전 완료";
                    Complete = true;
                    return;
                }
                StartRack(Batch(remaining));
                return;
            }
            // A rack that already gives its cells back in a young home finishes that way.
            if(!StandingRack && CollectorCells>0 && AutomationActor.IsCompanion && PlayerStock.Grown(factory) && rack.ByCompanion &&
                !rack.Owners.Any(i=>i==0))
            {
                FinishCollectorRack();
                if(StandingRack) return;
                if(tick>=timeout) throw new ProductionSiteUnavailable("축전지 랙 건설 드론 대기 시간 초과");
                // Drones only reach a part near the worker.
                for(int i=0;i<rack.Owners.Length;i++)
                    if(rack.Owners[i]<0 && !InReach(rack.Parts[i].lpos)) return;
                return;
            }
            if(StandingRack && RackState()!=1) return;
            long energy = 0, capacity = 0, stored = 0, withdrawn = 0;
            rackNetworks.Clear();
            bool waitingDrone = false;
            for (int i = 0; i < rack.Parts.Length; i++)
            {
                int id = rack.Owners[i];
                var part = rack.Parts[i];
                if (!rack.Issued[i] || id == 0 || id > 0 && part.item.ID != battery.ID) continue;
                if (!ConstructionRecovery.Matches(factory, id, part)) { rack.Owners[i] = 0; continue; }
                if (id < 0)
                {
                    if (!InReach(part.lpos)) return;
                    waitingDrone = true;
                    continue;
                }
                EntityData entity = factory.entityPool[id];
                if (entity.powerAccId <= 0 || entity.powerAccId >= factory.powerSystem.accCursor)
                { rack.Owners[i] = 0; continue; }
                PowerAccumulatorComponent state = factory.powerSystem.accPool[entity.powerAccId];
                if (state.id != entity.powerAccId || state.entityId != id || state.maxEnergy != battery.prefabDesc.maxAcuEnergy)
                { rack.Owners[i] = 0; continue; }
                if (state.networkId<=0 || factory.powerSystem.netPool==null ||
                    state.networkId>=factory.powerSystem.netCursor || state.networkId>=factory.powerSystem.netPool.Length ||
                    factory.powerSystem.netPool[state.networkId]==null)
                {
                    ParkRack(tick);
                    return;
                }
                if (rackNetworks.Add(state.networkId)) stored += factory.powerSystem.netPool[state.networkId].energyStored;
                energy += state.curEnergy;
                capacity += state.maxEnergy;
                if (!LogisticsSimulation.BatteryReady(state.curEnergy, state.maxEnergy))
                    continue;
                if (!InReach(entity.pos)) return;
                ItemProto full = LDB.items.Select(fullItem);
                if (!player.package.grids.Any(slot => slot.itemId == fullItem && slot.count < full.StackSize ||
                    slot.itemId == 0 && (slot.filter == 0 || slot.filter == fullItem)))
                    throw new InvalidOperationException("충전한 축전지를 넣을 인벤토리 공간이 부족합니다.");
                int held = player.package.GetItemCount(fullItem);
                if(AutomationActor.IsCompanion && RemoteIndustry.Current!=null)
                {
                    Status=StandingRack ? "궤도 채집기용 축전지 회수 중" : "궤도 채집기 제작용 축전지 · 충전 완료 설비 회수 중";
                    RemoteIndustry.Current.Workshops.RecoveryNotice(Status);
                    if(recoveryAt==0) recoveryAt=tick+90;
                    if(tick<recoveryAt) return;
                }
                if(AutomationActor.Away)
                {
                    if(!rack.ByCompanion || rack.Planet!=factory.planet.id || battery.ID!=entity.protoId ||
                        !AutomationActor.IsCompanion || state.curEnergy!=full.HeatValue ||
                        full.ModelIndex!=battery.ModelIndex || battery.HeatValue!=0 || full.ID!=battery.ID+1)
                        throw new ProductionSiteUnavailable("충전 설비 소유권과 규격을 다시 확인합니다.");
                    // Match the charged variant selection of DoDismantleObject.
                    // Only DismantleFinally is scene-independent.
                    int removed=0,unused;
                    factory.DismantleFinally(player,id,ref removed);
                    if(removed!=battery.ID || factory.entityPool[id].id==id)
                        throw new ProductionSiteUnavailable("작업 전용 축전지 회수를 다시 확인합니다.");
                    ConstructionRecovery.Invalidate(factory,id);
                    if(player.package.AddItemStacked(fullItem,1,0,out unused)!=1)
                        throw new InvalidOperationException("충전된 축전지의 예약 공간이 바뀌었습니다.");
                }
                else
                {
                    var recovery = NativeConstruction.RecoveryTool(player,factory);
                    if (recovery == null) { Status = "축전지 보존 · 현지 회수 도구 연결 확인 중"; return; }
                    if(!recovery.DoDismantleObject(id)) throw new ProductionSiteUnavailable("충전 설비 회수 재검토 중");
                }
                if (player.package.GetItemCount(fullItem) != held + 1)
                    throw new InvalidOperationException("게임이 충전된 축전지를 반환하지 않았습니다.");
                rack.Owners[i] = 0;
                if(StandingRack) rackOwners[i]=0;
                withdrawn += state.curEnergy;
                timeout = tick + 7200;
            }
            if (waitingDrone)
            {
                timeout = tick + 7200;
                Status = "지불한 축전지 랙에 건설 드론 대기 중";
                return;
            }
            if (capacity == 0)
            {
                int remaining = goal - player.package.GetItemCount(fullItem);
                // Orbit reprices the balance before opening a second rack.
                if (remaining > 0 && !StandingRack)
                {
                    StartRack(Batch(remaining));
                    // Keep the last paid receipt across saves until a successor actually spends a kit.
                    if(builder!=null) builder.PreviousChargingWork=rack;
                    else priorRack=rack;
                }
                else
                {
                    ConstructionRecovery.Finished(game, rack);
                    Complete = true;
                    Status = LayoutPlanner.ItemName(fullItem) + " 충전 완료";
                }
                rack = null;
                return;
            }
            // Native charging is sequential. Another owner's accumulator can receive the grid's
            // entire surplus while the next paid unit legitimately gains zero joules.
            if (energy > lastEnergy || stored > networkHighWater)
                timeout = tick + 7200;
            networkHighWater = Math.Max(0, Math.Max(stored, networkHighWater) - withdrawn);
            lastEnergy = energy;
            if (tick>=timeout)
            {
                ParkRack(tick);
                return;
            }
            rack.RetryCharge=0;
            Gathering=CollectorCells>0 && withdrawn==0 && tick<timeout;
            Status = string.Format("축전지 실제 충전 {0:P0} · 수거 {1}/{2}", capacity > 0 ? (double)energy / capacity : 0,
                player.package.GetItemCount(fullItem), goal);
        }

        private bool InReach(Vector3 point)
        {
            float range = player.mecha.buildArea;
            if ((point - player.position).sqrMagnitude <= range * range) return true;
            walk = SurfaceWalk.BeginApproach(player, point, Math.Min(5f, range / 2), Math.Max(2f, range - 2));
            Status = "저장된 축전지 랙으로 이동 중";
            return false;
        }

        private void StartRack(int count)
        {
            recoveryAt=0;
            Gathering=false;
            if(CollectorCells>0 && count>0)
            {
                var large=CollectorRack(count);
                if(large!=null)
                {
                    pendingRack=large.Parts;
                    Debug.Log("DSP Layout Planner site search: imports tick="+GameMain.gameTick+
                        " gas rack="+pendingRack.Count+" requested="+count+" serialMinutes="+
                        (large.Ticks/3600d).ToString("0.00"));
                    ExtendRack();
                    return;
                }
                // A new isolated grid is a last resort. Bound its search
                // separately from the large existing-grid survey.
                count=Math.Min(count,RackLimit());
            }
            BuildPreview wind;
            long surplus;
            RackPlan plan;
            var sites = RackSites(player, battery, count, out wind, out surplus,goal-player.package.GetItemCount(fullItem),out plan);
            if (plan!=null)
            {
                pendingRack=plan.Parts;
                ExtendRack();
                return;
            }
            if (sites == null)
                throw new ProductionSiteUnavailable("축전지를 연결할 잉여 전력망이나 별도 풍력 부지를 찾지 못했습니다.");
            var parts = new List<BuildPreview>();
            if (wind != null) parts.Add(wind);
            parts.AddRange(sites.Select(pos => Preview(battery, pos)));
            pendingRack=parts;
            var planet=factory.planet;
            if(AutomationActor.IsCompanion && RemoteIndustry.Current!=null && planet.windStrength>0 &&
                game.history.ItemUnlocked(2203))
            {
                long available=player.package.GetItemCount(2203)+MallStock.CollectableCount(factory,2203);
                long kits=available-(wind==null ? 0 : 1);
                long shortfall=sites.Length*battery.prefabDesc.inputEnergyPerTick-surplus;
                long output=(long)(LDB.items.Select(2203).prefabDesc.genEnergyPerTick*planet.windStrength);
                if(kits>0 && output>0 && shortfall>0)
                {
                    // Each cell is a power node. Include the native connect
                    // range, wind separation and the worker's construction area.
                    var nodes=parts.Select(part=>part.lpos).ToList();
                    generatorSites=RemoteMineSite.ExtendGridSteps(factory,player.position,parts,
                        Math.Min(shortfall,kits*output),nodes,null,false,new RemoteMineSite.PowerSites(),
                        0,player.mecha.buildArea-2).GetEnumerator();
                }
            }
            ExtendRack();
        }

        private void ExtendRack()
        {
            if(generatorSites!=null)
            {
                long allowance=SearchBudget.Ticks(1.25);
                if(allowance<=0) return;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                while(generatorSites.MoveNext())
                {
                    if(generatorSites.Current) break;
                    if(System.Diagnostics.Stopwatch.GetTimestamp()-start<allowance) continue;
                Status="축전지 충전 속도 개선 · 창고와 보유 발전기 연결 위치 조사 중";
                    return;
                }
                generatorSites.Dispose();
                generatorSites=null;
            }
            // The rack is a finite expedition kit. A commissioning flag without
            // a local phase cannot enter OpeningKit and starts a new r103 line
            // on every rack. Keep ordinary PowerLoop and foreign grids separate.
            var owner=RemoteIndustry.Current;
            bool kit=owner!=null && owner.Scaling && GameMain.history.TechUnlocked(1606) &&
                owner.OreDock(factory.planet,1004) && owner.Campaign.Local(factory);
            string title=CollectorCells>0 && AutomationActor.IsCompanion && PlayerStock.Grown(factory) ?
                "궤도 채집기용 축전지 충전 설비" : "축전지 충전 설비";
            builder = new AutoBuilder(pendingRack.ToArray(), player.position, title, sources, 0.12)
                { ChargeItem = fullItem, ChargeGoal = goal, PreviousChargingWork=priorRack,
                    Phase=kit ? owner.Campaign : null, ExpeditionEquipment=kit, CommissioningPower=kit };
            pendingRack=null;
            priorRack=null;
        }

        private RackPlan CollectorRack(int count)
        {
            var power=factory.powerSystem;
            var planet=factory.planet;
            var desc=battery.prefabDesc;
            var origin=player.position;
            float range=player.mecha.buildArea-2;
            var rotation=Maths.SphericalRotation(origin,0);
            var nodes=new List<int>();
            for(int i=1;i<power.nodeCursor;i++)
            {
                var node=power.nodePool[i];
                if(node.id!=i || node.networkId<=0 || node.networkId>=power.netCursor) continue;
                float reach=range+Math.Max(node.connectDistance,desc.powerConnectDistance)+1;
                if((factory.entityPool[node.entityId].pos-origin).sqrMagnitude<=reach*reach) nodes.Add(i);
            }
            // Link every site directly to an existing node. Taking one full
            // accumulator away must not sever a path to another cell.
            var sites=new Dictionary<int,List<Vector3>>();
            var seen=new HashSet<Vector3>();
            for(float r=5;r<range;r+=4.8f)
            for(int i=0,n=Mathf.CeilToInt(r*2*Mathf.PI/4.8f);i<n;i++)
            {
                float a=i*2*Mathf.PI/n;
                var pos=planet.aux.Snap(origin+rotation*new Vector3(r*Mathf.Cos(a),0,r*Mathf.Sin(a)),true);
                if((pos-origin).sqrMagnitude>=range*range || !seen.Add(pos)) continue;
                int net=0;
                bool attached=false;
                foreach(int id in nodes)
                {
                    var node=power.nodePool[id];
                    float d=Math.Max(node.connectDistance,desc.powerConnectDistance);
                    float dist=(factory.entityPool[node.entityId].pos-pos).sqrMagnitude;
                    if(dist>(d+.1f)*(d+.1f)) continue;
                    if(net!=0 && node.networkId!=net) { net=0; break; }
                    net=node.networkId;
                    if(dist<(d-.3f)*(d-.3f)) attached=true;
                }
                if(net==0 || !attached) continue;
                List<Vector3> chosen;
                if(!sites.TryGetValue(net,out chosen)) sites.Add(net,chosen=new List<Vector3>());
                Vector3 ground;
                if(chosen.Count<count && !chosen.Any(p=>(p-pos).sqrMagnitude<16) &&
                    SurfaceGround.TryDry(planet,pos,out ground) && Fits(planet,desc,pos)) chosen.Add(pos);
            }
            RackPlan best=null;
            foreach(var pair in sites)
            {
                var grid=power.netPool[pair.Key];
                if(grid==null || pair.Value.Count==0 || grid.accumulators==null ||
                    grid.accumulators.Any(i=>power.accPool[i].curEnergy<power.accPool[i].maxEnergy)) continue;
                long spare=grid.energyCapacity-grid.energyRequired;
                if(spare<=0) continue;
                var parts=pair.Value.Select(p=>Preview(battery,p)).ToArray();
                if(!LandingGround.Fits(factory,parts)) continue;
                // ChargeTicks has an eight-slot limit for small racks.
                // ChargeMinutes uses the same serial allocation for any size.
                double time=3600d*ChargeMinutes(count,parts.Length,desc,spare);
                if(best==null || time<best.Ticks || time==best.Ticks && parts.Length>best.Parts.Count)
                    best=new RackPlan { Ticks=time,Parts=parts.ToList() };
            }
            return best;
        }

        private sealed class RackPlan
        {
            internal double Ticks;
            internal List<BuildPreview> Parts;
        }

        private static void RankRack(Player player,ItemProto battery,long missing,Vector3[] possible,
            int network,long surplus,BuildPreview isolated,ref RackPlan best)
        {
            var f=player.factory;
            var desc=battery.prefabDesc;
            var wind=LDB.items.Select(2203);
            long output=GameMain.history.ItemUnlocked(wind.ID) ? (long)(wind.prefabDesc.genEnergyPerTick*f.planet.windStrength) : 0;
            long stock=output<=0 ? 0 : player.package.GetItemCount(2203)+MallStock.CollectableCount(f,2203)
                -FactoryStock.InstallationNeeds(f).Due(2203);
            // Always price the largest fit, then sample smaller layouts.
            for (int n=possible.Length;n>0;n-=n>30 ? 10 : n>10 ? 3 : 1)
            {
                long batches=(missing+n-1)/n;
                double setup=ConstructionBudget.PlacementMinutes(n)*3600*batches+90d*missing;
                double ideal=setup+LogisticsSimulation.ChargeTicks(missing,n,desc.maxAcuEnergy,desc.inputEnergyPerTick,
                    surplus+Math.Max(0,stock)*output);
                if (best!=null && ideal>=best.Ticks) continue;
                var parts=new List<BuildPreview>();
                if (isolated!=null) parts.Add(isolated);
                parts.AddRange(possible.Take(n).Select(p=>Preview(battery,p)));
                int start=parts.Count;
                long more=Math.Min(n*desc.inputEnergyPerTick-surplus,output*(stock-(isolated!=null ? 1 : 0)));
                if (more>0)
                {
                    var nodes=parts.Select(p=>p.lpos).ToList();
                    foreach (bool done in RemoteMineSite.ExtendGridSteps(f,player.position,parts,more,nodes,null,false,
                        RemoteMineSite.Ground(f),0,player.mecha.buildArea-2)) if (done) break;
                }
                long power=surplus;
                for (int k=start;k<=parts.Count;k++)
                {
                    if (k>start)
                    {
                        var extension=parts[k-1];
                        if (extension.item.ID!=2203 || TouchesOtherNetwork(f,extension.lpos,wind.prefabDesc.powerConnectDistance,network)) break;
                        power+=output;
                    }
                    double ticks=setup+LogisticsSimulation.ChargeTicks(missing,n,desc.maxAcuEnergy,desc.inputEnergyPerTick,power)
                        +ConstructionBudget.PlacementMinutes(k-n)*3600;
                    if (double.IsInfinity(ticks) || best!=null && ticks>=best.Ticks) continue;
                    best=new RackPlan { Ticks=ticks,Parts=parts.Take(k).ToList() };
                }
            }
        }

        private static Vector3[] RackSites(Player player, ItemProto battery, int count, out BuildPreview wind, out long surplus,
            long missing,out RackPlan plan)
        {
            plan=null;
            bool campaign=RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling;
            wind = null;
            surplus = 0;
            var factory = player.factory;
            Vector3 origin = player.position;
            PlanetData planet = factory.planet;
            PowerSystem power = factory.powerSystem;
            if (power == null || power.netPool == null || power.nodePool == null || factory.entityPool == null) return null;
            var candidates = new List<Vector3>();
            Quaternion rotation = Maths.SphericalRotation(origin, 0);
            for (float radius = 5f; radius < player.mecha.buildArea - 2; radius += radius < 11 ? 3 : radius < 30 ? 4 : 6)
                for (int step = 0, sectors = Math.Max(12, Mathf.CeilToInt(radius * Mathf.PI * 2 / 9f)); step < sectors; step++)
                {
                    float angle = step * Mathf.PI * 2 / sectors;
                    Vector3 pos = planet.aux.Snap(origin + rotation * new Vector3(radius * Mathf.Cos(angle), 0, radius * Mathf.Sin(angle)), true);
                    Vector3 ground;
                    if ((pos - origin).sqrMagnitude < (player.mecha.buildArea - 2) * (player.mecha.buildArea - 2) &&
                        SurfaceGround.TryDry(planet, pos, out ground) && Fits(planet, battery.prefabDesc, pos))
                        candidates.Add(pos);
                }
            if (candidates.Count == 0) return null;
            float furthest = candidates.Max(p => Vector3.Distance(p, origin));
            Vector3[] best = null;
            double bestMinutes = double.PositiveInfinity;
            for (int id = 1; id < power.nodeCursor; id++)
            {
                PowerNodeComponent link = power.nodePool[id];
                if (link.id != id || link.networkId <= 0)
                    continue;
                Vector3 source = factory.entityPool[link.entityId].pos;
                float reach = Math.Max(link.connectDistance, battery.prefabDesc.powerConnectDistance);
                if ((source - origin).sqrMagnitude > (furthest + reach) * (furthest + reach)) continue;
                if (link.networkId >= power.netPool.Length) continue;
                PowerNetwork network = power.netPool[link.networkId];
                if (network == null || network.accumulators == null || network.accumulators.Count > 0 && power.accPool == null) continue;
                long free = network.energyCapacity - network.energyRequired;
                if ((!campaign && free<=0 || campaign && free<0) || network.accumulators.Any(accumulator =>
                    power.accPool[accumulator].curEnergy < power.accPool[accumulator].maxEnergy))
                    continue;
                Vector3[] possible = Pick(candidates.Where(pos => !TouchesOtherNetwork(factory,pos,battery.prefabDesc.powerConnectDistance,link.networkId)), source, reach, count);
                if (possible.Length == 0) continue;
                if (campaign)
                {
                    RankRack(player,battery,missing,possible,link.networkId,free,null,ref plan);
                    continue;
                }
                double minutes = ChargeMinutes(count, possible.Length, battery.prefabDesc, free);
                if (minutes > bestMinutes || minutes == bestMinutes && best != null && possible.Length <= best.Length) continue;
                bestMinutes = minutes;
                surplus = free;
                best = possible;
            }
            if (best == null || campaign)
            {
                ItemProto generator = LDB.items.dataArray.FirstOrDefault(item => item != null && item.prefabDesc != null &&
                    SurfacePower.IsWind(item) && GameMain.history.ItemUnlocked(item.ID));
                if (generator != null && planet.windStrength > 0)
                {
                    var isolated = candidates.Where(pos => !TouchesOtherNetwork(factory,pos,battery.prefabDesc.powerConnectDistance,0)).ToArray();
                    foreach (Vector3 source in candidates)
                    {
                        if (!Fits(planet, generator.prefabDesc, source) || Enumerable.Range(1, power.nodeCursor - 1).Any(id =>
                        {
                            PowerNodeComponent node = power.nodePool[id];
                            return node.id == id && (source - factory.entityPool[node.entityId].pos).sqrMagnitude <
                                Mathf.Pow(Math.Max(10.5f, Math.Max(node.connectDistance, generator.prefabDesc.powerConnectDistance)), 2);
                        }))
                            continue;
                        var eligible = isolated.Where(pos => (pos - source).sqrMagnitude > 16);
                        Vector3[] possible = Pick(eligible, source, Math.Max(generator.prefabDesc.powerConnectDistance,
                            battery.prefabDesc.powerConnectDistance), count);
                        if (possible.Length == 0 || best != null && possible.Length <= best.Length)
                            continue;
                        if (campaign)
                        {
                            RankRack(player,battery,missing,possible,0,(long)(generator.prefabDesc.genEnergyPerTick*planet.windStrength),
                                Preview(generator,source),ref plan);
                            continue;
                        }
                        best = possible;
                        wind = Preview(generator, source);
                        surplus = (long)(generator.prefabDesc.genEnergyPerTick * planet.windStrength);
                        if (best.Length == count) break;
                    }
                }
            }
            return surplus > 0 ? best : null;
        }

        private static bool TouchesOtherNetwork(PlanetFactory factory, Vector3 point, float distance, int network)
        {
            var grid = factory.powerSystem;
            for (int id = 1; id < grid.nodeCursor; id++)
            {
                var node = grid.nodePool[id];
                if (node.id != id || network > 0 && node.networkId == network) continue;
                float reach = Math.Max(node.connectDistance,distance) + 0.1f;
                if ((factory.entityPool[node.entityId].pos - point).sqrMagnitude <= reach * reach) return true;
            }
            return false;
        }

        private static Vector3[] Pick(IEnumerable<Vector3> candidates, Vector3 source, float reach, int count)
        {
            var selected = new List<Vector3>();
            float limit = Math.Max(0, reach - 0.3f);
            foreach (Vector3 pos in candidates.Where(point => (point - source).sqrMagnitude < limit * limit))
            {
                if (selected.Any(point => (point - pos).sqrMagnitude < 16))
                    continue;
                selected.Add(pos);
                if (selected.Count == count)
                    break;
            }
            return selected.ToArray();
        }

        private static bool Fits(PlanetData planet, PrefabDesc desc, Vector3 position)
        {
            return SurfaceGround.FacilityFits(planet, desc, position, Maths.SphericalRotation(position, 0));
        }

        private static BuildPreview Preview(ItemProto item, Vector3 position)
        {
            Quaternion rotation = Maths.SphericalRotation(position, 0);
            return new BuildPreview
            {
                item = item, desc = item.prefabDesc, lpos = position, lpos2 = position, lrot = rotation, lrot2 = rotation,
                condition = EBuildCondition.Ok, parameters = new int[0]
            };
        }

        public void Dispose()
        {
            if(StandingRack) ReserveRack(false);
            if(generatorSites!=null) generatorSites.Dispose();
            if (walk != null) walk.Dispose();
            if (builder != null)
                builder.Dispose();
            if (ore != null)
                ore.Dispose();
        }

        internal bool CanStudyAtHome
        { get {return ore==null && !player.sailing && player.factory==factory && (builder==null || !builder.NeedsOwnStudy);} }
    }
}
