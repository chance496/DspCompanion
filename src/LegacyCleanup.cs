using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class LegacyCleanup : IDisposable
    {
        private static readonly ConditionalWeakTable<PlanetFactory, Dictionary<int, EntityData>> unused =
            new ConditionalWeakTable<PlanetFactory, Dictionary<int, EntityData>>();
        private static PlanetFactory campaignFactory;
        private readonly Player player;
        private readonly PlanetFactory factory;
        private readonly Dictionary<int, EntityData> selected = new Dictionary<int, EntityData>();
        private bool changed;
        private int removing;
        private string notice;

        internal LegacyCleanup(Player player)
        {
            this.player = player;
            factory = player.factory;
            PlanetFactory.beforeFactoryDismantleObject += BeforeDismantle;
            PlanetFactory.beforeFactoryKillEntity += BeforeDismantle;
            PlanetFactory.onFactoryBuildEntity += OnBuilt;
        }

        internal int Count { get { return selected.Count; } }
        internal string Summary
        {
            get
            {
                string list = string.Join(", ", selected.Values.OrderBy(e => e.id).Select(Label).ToArray());
                return string.IsNullOrEmpty(notice) ? list : list.Length == 0 ? notice : notice + "\n" + list;
            }
        }

        private static string Label(EntityData entity)
        {
            return LayoutPlanner.ItemName(entity.protoId) + " #" + entity.id;
        }

        internal bool TryPick(out int entityId)
        {
            entityId = 0;
            if (player.factory != factory || VFInput.onGUI || !VFInput.inScreen) return false;
            var command = player.controller.cmd;
            if (command.factory == factory && command.raycast != null && command.raycast.castSucceed &&
                command.raycast.castCollider.objType == EObjectType.Entity && command.raycast.castEntity.id > 0)
                entityId = command.raycast.castEntity.id;
            else
            {
                var camera = GameCamera.main;
                RaycastHit hit; ColliderData collider;
                if (camera == null || !Physics.Raycast(camera.ScreenPointToRay(Input.mousePosition), out hit, 800f,
                    LayoutPlanner.SurfaceLayers | 1 << (int)Layer.BuildingCollider | 1 << (int)Layer.Entity, QueryTriggerInteraction.Collide) ||
                    !player.planetData.physics.GetColliderData(hit.collider, out collider) || collider.objType != EObjectType.Entity) return false;
                entityId = collider.objId;
            }
            return Present(entityId);
        }

        internal string Toggle(int entityId)
        {
            return notice = ToggleSelection(entityId);
        }

        private string ToggleSelection(int entityId)
        {
            if (player.factory != factory || !Present(entityId)) return "선택한 시설이 현재 행성에 없습니다.";
            var entity = factory.entityPool[entityId];
            if (selected.Remove(entityId)) return Label(entity) + " 선택 해제";
            string reason = Protected(entity);
            if (reason != null) return Label(entity) + " 회수 불가 · " + reason;
            selected.Add(entityId, entity);
            return Label(entity) + " 선택";
        }

        private bool Present(int id)
        {
            return id > 0 && id < factory.entityCursor && factory.entityPool[id].id == id;
        }

        private string Protected(EntityData entity, int drain=0)
        {
            if (entity.powerGenId > 0)
            {
                var power = factory.powerSystem;
                var gen = power.genPool[entity.powerGenId];
                if (gen.id == entity.powerGenId && gen.entityId == entity.id && (gen.wind || gen.photovoltaic))
                {
                    if (gen.networkId == 0) return null;
                    if (gen.networkId > 0 && gen.networkId < power.netCursor && power.netPool != null && gen.networkId < power.netPool.Length)
                    {
                        var net = power.netPool[gen.networkId];
                        if (net != null && net.id == gen.networkId && net.consumers != null && net.consumers.Count == 0 &&
                            net.accumulators != null && net.accumulators.Count == 0 && net.exchangers != null && net.exchangers.Count == 0 &&
                            net.generators != null && net.generators.All(id => id == gen.id) &&
                            net.nodes != null && net.nodes.All(n => n != null && n.id == entity.powerNodeId))
                            return null;
                    }
                }
                return "운전 중이거나 다른 설비와 전력망을 공유하는 발전기입니다.";
            }
            if (entity.dispenserId > 0 || entity.stationId > 0 || entity.labId > 0 || entity.powerNodeId > 0 ||
                entity.powerAccId > 0 || entity.powerExcId > 0 || entity.minerId > 0)
                return "연구·채굴·물류·전력 시설은 보존합니다.";
            if (entity.storageId > 0)
            {
                var chest = factory.factoryStorage.storagePool[entity.storageId];
                if (chest == null || chest.id != entity.storageId || chest.entityId != entity.id || chest.previous != 0 || chest.next != 0)
                    return "다층 또는 연결 상태가 바뀐 창고입니다.";
                return chest.isEmpty || entity.id==drain ? null : "창고 안에 물품이 있습니다.";
            }
            if (entity.assemblerId > 0)
            {
                var machine = factory.factorySystem.assemblerPool[entity.assemblerId];
                return machine.id == entity.assemblerId && machine.entityId == entity.id && machine.time == 0 && machine.extraTime == 0 &&
                    !machine.replicating && (machine.served == null || !machine.served.Any(n => n > 0)) &&
                    (machine.produced == null || !machine.produced.Any(n => n > 0)) ? null : "투입 자재·생산물 또는 진행 중인 제조가 있습니다.";
            }
            if (entity.inserterId > 0)
            {
                var arm = factory.factorySystem.inserterPool[entity.inserterId];
                return arm.id == entity.inserterId && arm.entityId == entity.id && arm.itemCount == 0 ? null : "분류기에 화물이 있거나 상태가 바뀌었습니다.";
            }
            if (entity.beltId > 0)
            {
                var belt = factory.cargoTraffic.beltPool[entity.beltId];
                var path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
                if (belt.id != entity.beltId || belt.entityId != entity.id || path == null || belt.segLength <= 0)
                    return "벨트 상태를 확인할 수 없습니다.";
                for (int i = Math.Max(0, belt.segIndex); i < Math.Min(path.pathLength, belt.segIndex + belt.segLength); i++)
                {
                    Cargo cargo; int cargoId, offset;
                    if (path.GetCargoAtIndex(i, out cargo, out cargoId, out offset)) return "벨트 위에 화물이 있습니다.";
                }
                return null;
            }
            return "빈 창고·벨트·분류기, 유휴 조립·제련 설비, 전력망을 공유하지 않는 풍력·태양광 발전기를 선택할 수 있습니다.";
        }

        private string Validate(EntityData original, bool requireReach = true,int drain=0)
        {
            if (!Present(original.id)) return "시설이 사라졌습니다.";
            var entity = factory.entityPool[original.id];
            if (entity.protoId != original.protoId || !entity.pos.Equals(original.pos) || entity.beltId != original.beltId ||
                original.beltId == 0 && !entity.rot.Equals(original.rot))
                return "선택 후 시설이 바뀌었습니다.";
            if (requireReach && (entity.pos - player.position).sqrMagnitude > player.mecha.buildArea * player.mecha.buildArea)
                return "이카루스의 건설 사거리 밖입니다.";
            string reason = Protected(entity,drain);
            if (reason != null) return reason;
            for (int slot = 0; slot < 16; slot++)
            {
                bool output; int other, otherSlot;
                factory.ReadObjectConn(entity.id, slot, out output, out other, out otherSlot);
                if (other != 0 && !selected.ContainsKey(other)) return "선택하지 않은 시설 또는 건설 예정지 #" + other + "에 연결되어 있습니다.";
            }
            if (entity.beltId > 0)
            {
                var traffic = factory.cargoTraffic;
                var belt = traffic.beltPool[entity.beltId];
                foreach (int id in new[] { belt.outputId, belt.backInputId, belt.leftInputId, belt.rightInputId })
                    if (id != 0 && (id < 0 || id >= traffic.beltCursor || traffic.beltPool[id].id != id ||
                        !selected.ContainsKey(traffic.beltPool[id].entityId))) return "선택 범위 밖으로 연결된 벨트입니다.";
            }
            return null;
        }

        internal static void SurveyIdle(Player player)
        {
            var factory = player.factory;
            campaignFactory = factory;
            Dictionary<int, EntityData> known;
            if (unused.TryGetValue(factory, out known)) return;
            known = unused.GetOrCreateValue(factory);
            using (var survey = new LegacyCleanup(player))
            {
                for (int i = 1; i < factory.entityCursor; i++)
                {
                    var e = factory.entityPool[i];
                    if (e.id != i || e.protoId <= 0 || e.assemblerId == 0 && e.storageId == 0) continue;
                    // Machines that the other person has set out are not spare
                    // parts, and the unconnected ones here are the workshop.
                    if (AutomationActor.IsCompanion && (e.assemblerId != 0 || FactoryStock.Generation(factory,i) <= 0)) continue;
                    survey.selected.Add(i, e);
                    if (survey.AvailableForReuse(e)) known.Add(i, e);
                    survey.selected.Clear();
                }
            }
        }

        private bool AvailableForReuse(EntityData original)
        {
            if (Validate(original, false) != null) return false;
            if (original.storageId > 0)
            {
                var box = factory.factoryStorage.storagePool[factory.entityPool[original.id].storageId];
                if (box == null || box.grids == null || box.bans != 0 || box.grids.Any(g => g.filter != 0)) return false;
            }
            return ExternalConnection() == null;
        }

        internal static void Forget(PlanetFactory factory, int id)
        {
            Dictionary<int, EntityData> known;
            if (id > 0 && unused.TryGetValue(factory, out known)) known.Remove(id);
        }

        internal static void EndCampaign() { campaignFactory = null; }

        internal static Reuse ForBill(Player player, Dictionary<int,int> bill)
        {
            Dictionary<int, EntityData> known;
            if (campaignFactory == null || player.factory != campaignFactory || !unused.TryGetValue(campaignFactory, out known) ||
                known.Count == 0) return null;
            var needed = new HashSet<int>(bill.Where(p => p.Value > player.package.GetItemCount(p.Key)).Select(p => p.Key));
            foreach (var target in known.Values.Where(e => needed.Contains(e.protoId)).OrderBy(e => (e.pos - player.position).sqrMagnitude).ThenBy(e => e.id))
            {
                if (MallStock.CollectableCount(player.factory, target.protoId) >= bill[target.protoId] - player.package.GetItemCount(target.protoId)) continue;
                return new Reuse(player, target, bill[target.protoId]);
            }
            return null;
        }

        internal sealed class Reuse : IAutomaticConstruction
        {
            private readonly LegacyCleanup site;
            private readonly EntityData target;
            private readonly int required;
            private SurfaceWalk walk;
            public string Status { get; private set; }
            public bool Complete { get; private set; }

            internal Reuse(Player player, EntityData target, int required)
            {
                site = new LegacyCleanup(player);
                this.target = target;
                this.required = required;
                site.selected.Add(target.id, target);
                Status = Label(target) + " · 이번 착공에 필요한 유휴 설비 회수";
            }

            public void Tick()
            {
                if (Complete || GameMain.isPaused) return;
                var player = site.player;
                Dictionary<int, EntityData> known;
                if (site.changed || player.factory != site.factory || !unused.TryGetValue(site.factory, out known) ||
                    !known.ContainsKey(target.id) || player.package.GetItemCount(target.protoId) >= required)
                { Complete = true; return; }
                if (walk != null)
                {
                    try { if (walk.Advance(GameMain.gameTick)) return; }
                    catch (SurfaceRouteUnavailable) { Complete = true; return; }
                    walk.Dispose(); walk = null;
                }
                if (!site.AvailableForReuse(target)) { Complete = true; return; }
                float reach = Math.Max(1f, player.mecha.buildArea - 1f);
                if ((target.pos - player.position).sqrMagnitude > reach * reach)
                {
                    walk = SurfaceWalk.BeginApproach(player, target.pos, Math.Min(5f, reach), reach);
                    return;
                }
                Status = site.Confirm();
                Complete = true;
            }

            public void Dispose()
            {
                if (walk != null) walk.Dispose();
                if (Complete) Forget(site.factory, target.id);
                site.Dispose();
            }
        }

        // The only external connection allowed on a spent lane is its original
        // station input. The miner, if still present, must be selected too.
        private sealed class GhostSurvey
        {
            internal long Tick=-1;
            internal int Revision,Count,Cursor;
            internal int Own;
            internal readonly List<int> Stations=new List<int>();
            internal readonly Dictionary<int,List<Vector3>> Cells=new Dictionary<int,List<Vector3>>();

            private static int Cell(int x,int y,int z) { return (x*4099+y)*4099+z; }
            internal void Add(Vector3 p)
            {
                int key=Cell(Mathf.FloorToInt(p.x/6),Mathf.FloorToInt(p.y/6),Mathf.FloorToInt(p.z/6));
                List<Vector3> cell;
                if(!Cells.TryGetValue(key,out cell)) Cells[key]=cell=new List<Vector3>();
                cell.Add(p);
            }
            internal bool Near(Vector3 p)
            {
                int x=Mathf.FloorToInt(p.x/6),y=Mathf.FloorToInt(p.y/6),z=Mathf.FloorToInt(p.z/6);
                for(int a=x-1;a<=x+1;a++)
                    for(int b=y-1;b<=y+1;b++)
                        for(int c=z-1;c<=z+1;c++)
                        {
                            List<Vector3> cell;
                            if(Cells.TryGetValue(Cell(a,b,c),out cell) && cell.Any(q=>(p-q).sqrMagnitude<=36)) return true;
                        }
                return false;
            }
        }
        private static readonly ConditionalWeakTable<PlanetFactory,GhostSurvey> ghosts=
            new ConditionalWeakTable<PlanetFactory,GhostSurvey>();

        internal static IEnumerable<int> PendingStations(PlanetFactory f)
        {
            GhostSurvey s;
            if(f!=null && PendingBuilds(f) && ghosts.TryGetValue(f,out s))
                foreach(int id in s.Stations)
                    if(CompanionConstruction.Owned(f,id)) yield return id;
        }
        internal static bool PendingBuilds(PlanetFactory f)
        {
            return PendingNear(f,0,false);
        }

        // Throttle surveys during a blueprint paste. Recheck the native
        // revision before dismantling, including reuse of a prebuild slot.
        internal static bool PendingNear(PlanetFactory f,int entity,bool verify=false)
        {
            if(f==null) return true;
            if(f.prebuildCursor<=1) return f.prebuildCount>0;
            if(f.planet==null && f.gameData!=null) return true;
            if(f.prebuildPool==null || f.prebuildCursor>f.prebuildPool.Length) return true;
            var s=ghosts.GetOrCreateValue(f);
            long now=GameMain.gameTick;
            int revision=ConstructionClearance.Observe(f).Revision;
            bool changed=f.prebuildCount!=s.Count || f.prebuildCursor!=s.Cursor;
            if(s.Tick<0 || now<s.Tick || now-s.Tick>=180 || changed && (verify || f.prebuildCursor<=256) ||
                verify && s.Tick!=now && s.Revision!=revision || s.Own>0 && !CompanionConstruction.Owned(f,s.Own))
            {
                s.Cells.Clear();
                s.Own=0;
                s.Stations.Clear();
                for(int i=1;i<f.prebuildCursor;i++)
                {
                    var p=f.prebuildPool[i];
                    if(p.id!=i) continue;
                    if(CompanionConstruction.Owned(f,i))
                    {
                        s.Own=i;
                        if(p.protoId==2103 || p.protoId==2104) s.Stations.Add(i);
                    }
                    s.Add(p.pos);
                    if(p.pos2.sqrMagnitude>0) s.Add(p.pos2);
                }
                s.Tick=now; s.Revision=revision; s.Count=f.prebuildCount; s.Cursor=f.prebuildCursor;
            }
            return s.Own>0 || entity>0 && (f.entityPool==null || entity>=f.entityCursor ||
                entity>=f.entityPool.Length || s.Near(f.entityPool[entity].pos));
        }

        // The game's own removal works on the traffic object of the planet.
        // The approved simulator never completes it, so nothing goes there.
        internal static bool CanRemove(PlanetFactory f)
        {
            return f!=null && f.cargoTraffic!=null && f.cargoTraffic.planet!=null && f.cargoTraffic.factory!=null;
        }

        internal bool SpentLane(int[] ids,StationComponent pad,int port)
        {
            if(!CanRemove(factory) || ids.Any(i=>PendingNear(factory,i)) || ids.Length==0 || port<0 || port>=pad.slots.Length) return false;
            int tail=ids.Last();
            selected.Clear();
            foreach(int id in ids) selected.Add(id,factory.entityPool[id]);
            foreach(var e in selected.Values)
            {
                if(e.protoId==2301 && e.minerId>0)
                {
                    var m=factory.factorySystem.minerPool[e.minerId];
                    if(m.id!=e.minerId || m.entityId!=e.id || m.veinCount!=0 || m.productCount!=0) return false;
                }
                else if(e.beltId>0)
                {
                    if(Protected(e)!=null) return false;
                    var t=factory.cargoTraffic;
                    var b=t.beltPool[e.beltId];
                    foreach(int peer in new[]{b.outputId,b.backInputId,b.leftInputId,b.rightInputId})
                        if(peer!=0 && (peer<0 || peer>=t.beltCursor || !selected.ContainsKey(t.beltPool[peer].entityId))) return false;
                }
                else return false;
                for(int i=0;i<16;i++)
                {
                    bool output; int peer,slot;
                    factory.ReadObjectConn(e.id,i,out output,out peer,out slot);
                    if(peer!=0 && !selected.ContainsKey(peer) &&
                        !(e.id==tail && output && peer==pad.entityId && slot==port)) return false;
                }
            }
            int last=selected[tail].beltId;
            return last>0 && pad.slots[port].beltId==last && ExternalConnection(pad,port)==null;
        }

        // Conservative subset of the old factory. Only isolated, empty,
        // idle units with replacement output actually stocked in the network.
        internal bool Retired(int id,Func<int,bool> replaced)
        {
            var e=factory.entityPool[id];
            if(e.id!=id || !CanRemove(factory) || PendingNear(factory,id) || FactoryStock.MeteredPart(factory,id)) return false;
            selected.Clear();
            selected.Add(id,e);
            if(e.assemblerId>0 && (e.protoId==2302 || e.protoId==2303 || e.protoId==2304))
            {
                var recipe=LDB.recipes.Select(factory.factorySystem.assemblerPool[e.assemblerId].recipeId);
                if(recipe==null || recipe.Results==null || recipe.Results.Length==0 || !recipe.Results.All(replaced)) return false;
            }
            else if(e.protoId==2101 && e.storageId>0)
            {
                if(MatrixBuffers.Reserved(factory,id)) return false;
                var box=MallStock.In(factory).FirstOrDefault(b=>b.Entity==id);
                if(box==null || box.Exports!=0 || box.Locker!=null || !replaced(box.Item)) return false;
            }
            else return false;
            return Validate(e,false)==null && ExternalConnection()==null;
        }

        internal static bool Refund(Player actor,int id,long generation,Action<string> log)
        {
            if(actor==null || actor.factory==null) return false;
            var f=actor.factory;
            if(actor!=AutomationActor.Current || !AutomationActor.IsCompanion || actor.sailing || !actor.isAlive ||
                generation<=0 || FactoryStock.Generation(f,id)!=generation || !CanRemove(f) || PendingNear(f,id,true)) return false;
            var e=f.entityPool[id];
            if((actor.position-e.pos).magnitude>actor.mecha.buildArea-1 ||
                ReactorFuel.Room(actor.package,LDB.items.Select(e.protoId))<1) return false;
            int item=0,left;
            int old=actor.package.GetItemCount(e.protoId);
            // An unloaded worker may have no UI controller. These targets
            // were proven empty, so use the same native component transaction
            // without invoking the two foreground inspection callbacks.
            if(AutomationActor.Away && (actor.controller==null || actor.controller.actionBuild==null ||
                actor.controller.actionInspect==null || GameMain.preferences==null))
            {
                f.BeforeDismantleObject(id);
                item=e.protoId;
                f.RemoveEntityWithComponents(id,true);
                f.OnDismantleObject(id);
            }
            else f.DismantleFinally(actor,id,ref item);
            if(f.entityPool[id].id==id) return false;
            ConstructionRecovery.Invalidate(f,id);
            FactoryStock.Changed(f);
            if(item!=e.protoId || actor.package.AddItemStacked(item,1,0,out left)!=1)
                throw new InvalidOperationException("Missing dismantle refund "+e.protoId);
            int gain=actor.package.GetItemCount(item)-old;
            log("recovered item="+item+" entity="+id+" bagDelta="+gain);
            if(gain!=1) throw new InvalidOperationException("Dismantle bag delta "+gain);
            return true;
        }

        private string ExternalConnection(StationComponent pad=null,int port=-1)
        {
            if(AutomationActor.IsCompanion && selected.Keys.Any(i=>PendingNear(factory,i)))
                return "주변 건설이 끝나면 다시 확인할게요.";
            for (int id = 1; !AutomationActor.IsCompanion && id < factory.prebuildCursor; id++)
            {
                if (factory.prebuildPool[id].id != id) continue;
                for (int slot = 0; slot < 16; slot++)
                {
                    bool output; int other, otherSlot;
                    factory.ReadObjectConn(-id, slot, out output, out other, out otherSlot);
                    if (other > 0 && selected.ContainsKey(other)) return "건설 예정지 #" + id + "가 연결된 설비입니다.";
                }
            }
            var sys = factory.factorySystem;
            for (int id = 1; id < sys.inserterCursor; id++)
            {
                var arm = sys.inserterPool[id];
                if (arm.id != id) continue;
                bool own = selected.ContainsKey(arm.entityId);
                if (arm.pickTarget != 0 && own != selected.ContainsKey(arm.pickTarget) ||
                    arm.insertTarget != 0 && own != selected.ContainsKey(arm.insertTarget))
                    return "분류기 #" + arm.entityId + "가 선택 범위 밖의 설비와 연결되어 있습니다.";
            }
            for (int id = 1; id < sys.minerCursor; id++)
                if (sys.minerPool[id].id == id && (pad==null || !selected.ContainsKey(sys.minerPool[id].entityId)) && selected.ContainsKey(sys.minerPool[id].insertTarget))
                    return "채굴기 #" + sys.minerPool[id].entityId + "의 출구로 쓰는 벨트입니다.";
            var belts = new HashSet<int>(selected.Values.Where(e => e.beltId > 0).Select(e => e.beltId));
            var stores = new HashSet<int>(selected.Values.Where(e => e.storageId > 0).Select(e => e.storageId));
            var logistics = factory.transport;
            if (logistics != null)
            {
                for (int id = 1; id < logistics.dispenserCursor; id++)
                {
                    var d = logistics.dispenserPool[id];
                    if (d != null && d.id == id && stores.Contains(d.storageId)) return "물류 배송기가 사용하는 창고입니다.";
                }
                for (int id = 1; belts.Count > 0 && id < logistics.stationCursor; id++)
                {
                    var station = logistics.stationPool[id];
                    if (station != null && station.id == id && station.slots != null && station.slots.Where((s,i)=>station!=pad || i!=port).Any(s => belts.Contains(s.beltId)))
                        return "물류 스테이션 출입구에 쓰는 벨트입니다.";
                }
            }
            if (belts.Count == 0) return null;
            var traffic = factory.cargoTraffic;
            for (int id = 1; id < traffic.monitorCursor; id++)
                if (traffic.monitorPool[id].id == id && belts.Contains(traffic.monitorPool[id].targetBeltId)) return "유량 모니터가 걸린 벨트입니다.";
            for (int id = 1; id < traffic.spraycoaterCursor; id++)
            {
                var coat = traffic.spraycoaterPool[id];
                if (coat.id == id && (belts.Contains(coat.cargoBeltId) || belts.Contains(coat.incBeltId))) return "분무 코팅기가 사용하는 벨트입니다.";
            }
            for (int id = 1; id < traffic.splitterCursor; id++)
            {
                var split = traffic.splitterPool[id];
                if (split.id == id && (belts.Contains(split.beltA) || belts.Contains(split.beltB) ||
                    belts.Contains(split.beltC) || belts.Contains(split.beltD))) return "분배기에 쓰는 벨트입니다.";
            }
            for (int id = 1; id < traffic.pilerCursor; id++)
            {
                var piler = traffic.pilerPool[id];
                if (piler.id == id && (belts.Contains(piler.inputBeltId) || belts.Contains(piler.outputBeltId))) return "자동 적재기가 사용하는 벨트입니다.";
            }
            for (int id = 1; id < sys.fractionatorCursor; id++)
            {
                var fractionator = sys.fractionatorPool[id];
                if (fractionator.id == id && (belts.Contains(fractionator.belt0) || belts.Contains(fractionator.belt1) ||
                    belts.Contains(fractionator.belt2))) return "분별기가 사용하는 벨트입니다.";
            }
            return null;
        }

        // Reuse the same topology, empty-machine and access checks for an
        // exhausted companion lot. Only its dedicated final store can drain.
        // Simulate all returned cargo and all dismantled parts in one bag.
        internal bool CanRebuild(EntityData[] owned,int output,int product)
        {
            if(player!=AutomationActor.Current || !AutomationActor.IsCompanion || player.factory!=factory ||
                !player.isAlive || player.sailing || owned.Length==0 || factory.prebuildPool==null) return false;
            selected.Clear();
            foreach(var e in owned)
            {
                if(e.id<=0 || selected.ContainsKey(e.id) || !Present(e.id)) return false;
                selected.Add(e.id,e);
            }
            if(!selected.ContainsKey(output) || selected[output].storageId<=0 ||
                owned.Any(e=>Validate(e,true,output)!=null) || ExternalConnection()!=null) return false;
            var live=factory.entityPool[output];
            if(live.storageId!=selected[output].storageId) return false;
            var stock=factory.factoryStorage.storagePool[live.storageId];
            var bag=player.package;
            var preview=new StorageComponent(bag.size) { bans=bag.bans };
            try
            {
                Array.Copy(bag.grids,preview.grids,bag.size);
                int left;
                foreach(var slot in stock.grids)
                    if(slot.count>0 && (slot.itemId!=product ||
                        preview.AddItemStacked(slot.itemId,slot.count,slot.inc,out left)!=slot.count)) return false;
                foreach(var e in owned) if(preview.AddItemStacked(e.protoId,1,0,out left)!=1) return false;
            }
            finally { preview.Free(); }
            return true;
        }

        internal bool RecoverWorkshop(EntityData[] owned,int output,int product,Action<int> recovered)
        {
            if(!CanRebuild(owned,output,product) || changed) return false;
            var stock=factory.factoryStorage.storagePool[selected[output].storageId];
            int amount=stock.GetItemCount(product);
            if(amount>0)
            {
                int inc,rest;
                int taken=stock.TakeItem(product,amount,out inc);
                int added=player.package.AddItemStacked(product,taken,inc,out rest);
                if(added<taken) stock.AddItemStacked(product,taken-added,rest,out inc);
                if(added!=amount || !stock.isEmpty) return false;
            }
            // Use the native factory transaction for the companion, including
            // all removal events. The human's foreground build tool is never
            // bound here. A fully built ordinary object refunds exactly one.
            var targets=owned.OrderBy(e=>e.inserterId>0 ? 0 : e.beltId>0 ? 1 : 2)
                .ThenBy(e=>e.id==output ? 1 : 0).ThenBy(e=>e.id).ToArray();
            try
            {
                foreach(var e in targets)
                {
                    if(changed || PendingNear(factory,e.id,true) || Validate(e)!=null || ExternalConnection()!=null) return false;
                    removing=e.id;
                    int item=0, extra;
                    try { factory.DismantleFinally(player,e.id,ref item); }
                    finally
                    {
                        if(!Present(e.id))
                        {
                            selected.Remove(e.id);
                            ConstructionRecovery.Invalidate(factory,e.id);
                            recovered(e.id);
                            if(player.package.AddItemStacked(e.protoId,1,0,out extra)!=1)
                                throw new InvalidOperationException("회수품의 예약 공간이 바뀌었습니다.");
                        }
                    }
                    if(Present(e.id) || item!=e.protoId) return false;
                }
                return true;
            }
            finally { removing=0; FactoryStock.Changed(factory); }
        }

        internal string Confirm()
        {
            if (factory != player.factory || AutomationActor.Current != player || !player.isAlive || player.sailing)
                return "플레이어나 행성이 바뀌어 회수를 중지했습니다.";
            if (selected.Count == 0) return "회수할 시설을 선택하세요.";
            if (changed) { changed = false; return "선택 후 철거된 시설이 있습니다. 남은 목록을 다시 확인하세요."; }
            var targets = selected.Values.OrderBy(e => e.inserterId > 0 ? 0 : e.beltId > 0 ? 1 : 2).ThenBy(e => e.id).ToArray();
            foreach (var target in targets)
            {
                string reason = Validate(target);
                if (reason != null) return Label(target) + " 회수 중지 · " + reason;
            }
            string external = ExternalConnection();
            if (external != null) return "회수 중지 · " + external;
            var build = NativeConstruction.RecoveryTool(player,factory);
            if (build == null) return "현재 행성에서 철거 도구를 준비할 수 없습니다.";
            var bag = player.package;
            var preview = new StorageComponent(bag.size) { bans = bag.bans };
            try
            {
                Array.Copy(bag.grids, preview.grids, bag.size);
                foreach (var target in targets)
                {
                    int remainder, count = build.ObjectAssetValue(target.id);
                    if (count <= 0 || preview.AddItemStacked(target.protoId, count, 0, out remainder) != count)
                        return Label(target) + " 회수품을 가방에 받을 공간 또는 회수 가능 수량을 확인하세요.";
                }
            }
            finally { preview.Free(); }
            int completed = 0;
            try
            {
                foreach (var target in targets)
                {
                    if (changed) return completed + "개 회수 후 다른 시설 상태가 바뀌었습니다. 남은 목록을 확인하세요.";
                    string reason = Validate(target);
                    if (reason == null && completed > 0) reason = ExternalConnection();
                    removing = target.id;
                    if (reason != null || !build.DoDismantleObject(target.id) || Present(target.id))
                        return completed + "개 회수 후 중지 · " + Label(target) + " · " + (reason ?? "게임이 철거를 거절했습니다.");
                    selected.Remove(target.id);
                    completed++;
                }
            }
            catch (Exception error)
            {
                foreach (var gone in targets.Where(e => selected.ContainsKey(e.id) && !Present(e.id)))
                {
                    selected.Remove(gone.id);
                    completed++;
                }
                return completed + "개 회수 후 게임이 철거를 중단했습니다. 남은 목록과 가방을 확인하세요. " + error.GetBaseException().Message;
            }
            finally { removing = 0; if (completed > 0) FactoryStock.Changed(factory); }
            return "선택한 시설 " + completed + "개를 회수했습니다.";
        }

        private void BeforeDismantle(PlanetFactory source, int entity)
        {
            if (entity != removing && source == factory && selected.Remove(entity))
            {
                changed = true;
                notice = "선택한 시설 #" + entity + "의 상태가 바뀌었습니다. 남은 선택을 확인하세요.";
            }
        }

        private void OnBuilt(PlanetFactory source, int entity, int prebuild)
        {
            BeforeDismantle(source, entity);
        }

        public void Dispose()
        {
            PlanetFactory.beforeFactoryDismantleObject -= BeforeDismantle;
            PlanetFactory.beforeFactoryKillEntity -= BeforeDismantle;
            PlanetFactory.onFactoryBuildEntity -= OnBuilt;
            selected.Clear();
        }
    }
}
