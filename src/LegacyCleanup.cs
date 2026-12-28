using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class ConstructionRecovery
    {
        internal static bool SiteBooked(PlanetFactory f,Dictionary<int,long> ids)
        {
            World w;
            if(f==null || f.gameData==null || f.planet==null) return true;
            if(!worlds.TryGetValue(f.gameData,out w)) return false;
            Func<SavedWork,bool> uses=j=>j!=null && j.Planet==f.planet.id &&
                (j.Owners!=null && j.Owners.Any(ids.ContainsKey) || j.Parts!=null && j.Parts.Any(p=>p!=null &&
                    (ids.ContainsKey(p.inputObjId) || ids.ContainsKey(p.outputObjId))));
            return w.Jobs.Any(uses) || w.Order!=null && uses(w.Order.Terminal);
        }
    }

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

        // The census belongs to one factory. A pool index alone never carries
        // age, a player's veto, or a removal quote over to a new building.
        internal sealed class Census
        {
            internal readonly Dictionary<long,long> Since=new Dictionary<long,long>();
            internal readonly Dictionary<int,long> Hands=new Dictionary<int,long>();
            internal readonly Dictionary<int,Tuple<long,int>> Mines=new Dictionary<int,Tuple<long,int>>();
            internal readonly Dictionary<int,Tuple<long,int>> Inlets=new Dictionary<int,Tuple<long,int>>();
            internal readonly Dictionary<long,Motion> Machines=new Dictionary<long,Motion>();
            internal readonly Dictionary<long,Flow> Lines=new Dictionary<long,Flow>();
            internal readonly Dictionary<long,Tuple<long,int>> Refused=new Dictionary<long,Tuple<long,int>>();
            internal readonly HashSet<int> Replaced=new HashSet<int>();
            internal List<Unit> Ready=new List<Unit>();
            internal Dictionary<long,long> ReadySince=new Dictionary<long,long>();
            internal HashSet<long> Islands=new HashSet<long>();
            internal readonly Dictionary<Tuple<long,string>,long> Notices=new Dictionary<Tuple<long,string>,long>();
            internal long NextDue,Boundary,LastWalk,FirstDue;
            internal bool ShortPower;
            // Only one survey per census. Units retain generations, never these
            // lists. Clear buckets as the next slice touches them, in arm order.
            internal readonly Dictionary<int,List<int>> Arms=new Dictionary<int,List<int>>();
            private readonly List<List<int>> buckets=new List<List<int>>();
            private int usedBuckets;
            internal void BeginArms()
            {
                Arms.Clear();
                usedBuckets=0;
            }
            internal void IndexArm(int id,int arm)
            {
                if(id<=0) return;
                List<int> list;
                if(!Arms.TryGetValue(id,out list))
                {
                    if(usedBuckets==buckets.Count) buckets.Add(new List<int>(2));
                    list=buckets[usedBuckets++];
                    list.Clear();
                    Arms.Add(id,list);
                }
                list.Add(arm);
            }
            internal IEnumerator<int> Survey;
            internal long Next,IdleAt,OfferAt;
            internal DysonResearch Controller;
        }
        internal sealed class Motion
        {
            internal long Last,Cycles,Seen;
            internal int Time,Entity;
        }
        internal sealed class Flow
        {
            internal int Product,Arm,End,Maker;
            internal long Start,Seen,Last,Base,Count,ArmKey,EndKey;
            internal readonly Queue<KeyValuePair<long,long>> Window=new Queue<KeyValuePair<long,long>>();
            internal double Rate;
        }
        internal sealed class Unit
        {
            internal string Kind;
            internal int Item,Root,Join,Ore;
            internal long Key,JoinKey,WantedUntil;
            internal double Rate;
            internal readonly Dictionary<int,long> Parts=new Dictionary<int,long>();
            internal byte[] Stamp;
            internal Vector3 Center;
            internal float Radius;
            internal FactoryRevamp.Lot Lot;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,Census> surveys=new ConditionalWeakTable<PlanetFactory,Census>();

        internal static bool Retained(PlanetFactory f,int id)
        {
            Census s; long key;
            return f!=null && surveys.TryGetValue(f,out s) && s.Hands.TryGetValue(id,out key) && key==FactoryStock.Generation(f,id);
        }

        internal static void SaveSites(PlanetFactory f,BlockRecord r)
        {
            Census s;
            if(!surveys.TryGetValue(f,out s)) return;
            r.Add("replaced",s.Replaced.ToArray()).T=new[]{s.IdleAt,s.NextDue};
            foreach(var u in s.Ready)
            {
                long since;
                if(FactoryStock.Generation(f,u.Root)!=u.Key || !s.ReadySince.TryGetValue(u.Key,out since)) continue;
                var a=r.Add("clearReady",u.Root);
                a.T=new[]{since};
                a.Bytes=FactoryStock.Proof(f,a.I);
            }
            foreach(var p in s.Machines)
            {
                var m=p.Value;
                if(FactoryStock.Generation(f,m.Entity)!=p.Key) continue;
                var a=r.Add("rest",m.Entity);
                a.T=new[]{m.Last,m.Cycles,m.Seen,m.Time};
                a.Bytes=FactoryStock.Proof(f,a.I);
            }
            var products=new HashSet<int>(r.All("lot").Select(l=>(int)l.T[2]).Concat(s.Replaced));
            foreach(var p in s.Lines)
            {
                var l=p.Value;
                if(!products.Contains(l.Product) || l.Rate<=0 || GameMain.gameTick-l.Seen>1800 ||
                    FactoryStock.Generation(f,l.Maker)!=p.Key || FactoryStock.Generation(f,l.End)!=l.EndKey ||
                    FactoryStock.Generation(f,l.Arm)!=l.ArmKey) continue;
                var a=r.Add("flow",l.Maker,l.Arm,l.End);
                a.T=new[]{(long)l.Product,l.Start,l.Base,l.Last,l.Seen,l.Count};
                a.Bytes=FactoryStock.Proof(f,a.I);
            }
            foreach(var pair in s.Hands)
                if(Retained(f,pair.Key)) r.Add("keep",pair.Key);
            foreach(var map in new[]{s.Mines,s.Inlets})
                foreach(var p in map)
                {
                    if(FactoryStock.Generation(f,p.Key)!=p.Value.Item1) continue;
                    var child=r.Add(map==s.Mines ? "mine" : "inlet",p.Key);
                    long since,repair;
                    s.Since.TryGetValue(p.Value.Item1,out since);
                    s.Since.TryGetValue(-p.Value.Item1,out repair);
                    child.T=new[]{(long)p.Value.Item2,since,repair};
                    child.Bytes=FactoryStock.Proof(f,child.I);
                }
        }

        internal static void LoadSites(PlanetFactory f,BlockRecord r)
        {
            var s=surveys.GetOrCreateValue(f);
            foreach(var child in r.Children)
            try
            {
                if(child.Key=="replaced")
                {
                    s.Replaced.UnionWith(child.I);
                    if(child.T.Length>=1) s.IdleAt=Math.Min(GameMain.gameTick+3600,child.T[0]);
                    if(child.T.Length>=2) s.NextDue=Math.Min(GameMain.gameTick+36000,child.T[1]);
                    continue;
                }
                if(child.Key=="flow" && child.I.Length==3 && child.T.Length==6 && child.T[4]>child.T[1] &&
                    child.I.All(i=>FactoryStock.Generation(f,i)>0) && FactoryStock.ValidProof(f,child))
                {
                    var t=child.T;
                    s.Lines[FactoryStock.Generation(f,child.I[0])]=new Flow { Maker=child.I[0],Arm=child.I[1],End=child.I[2],
                        Product=(int)t[0],Start=t[1],Base=t[2],Last=t[3],Seen=t[4],Count=t[5],
                        Rate=(t[5]-t[2])*3600.0/(t[4]-t[1]),ArmKey=FactoryStock.Generation(f,child.I[1]),
                        EndKey=FactoryStock.Generation(f,child.I[2]) };
                }
                if(child.I.Length!=1) continue;
                int id=child.I[0];
                long key=FactoryStock.Generation(f,id);
                if(key<=0) continue;
                if(child.Key=="clearReady" && child.T.Length==1 && child.T[0]>=0 && child.T[0]<=GameMain.gameTick &&
                    FactoryStock.ValidProof(f,child)) s.ReadySince[key]=child.T[0];
                if(child.Key=="keep") s.Hands[id]=key;
                if(child.Key=="rest" && child.T.Length==4 && FactoryStock.ValidProof(f,child))
                    s.Machines[key]=new Motion { Entity=id,Last=child.T[0],Cycles=child.T[1],Seen=child.T[2],Time=(int)child.T[3] };
                if((child.Key=="mine" || child.Key=="inlet") && child.T.Length==3 && FactoryStock.ValidProof(f,child))
                {
                    (child.Key=="mine" ? s.Mines : s.Inlets)[id]=Tuple.Create(key,(int)child.T[0]);
                    if(child.T[1]>0) s.Since[key]=child.T[1];
                    if(child.T[2]>0) s.Since[-key]=child.T[2];
                }
            }
            catch(Exception ex) { BlockRecord.Drop("spent site "+ex.Message); }
        }

        private static void TraceClear(string text)
        {
            Debug.Log("DSP Layout Planner site search: "+text+" tick="+GameMain.gameTick);
        }

        internal static void ObserveHands(Player human)
        {
            if(human==null || human.controller==null || human.controller.actionInspect==null || human.factory==null) return;
            var f=human.factory;
            int id=human.controller.actionInspect.inspectId;
            if(id<=0 || f.entityPool==null || id>=f.entityCursor || id>=f.entityPool.Length || f.entityPool[id].id!=id ||
                f.factorySystem==null || f.entityConnPool==null) return;
            // The same item returned by hand is indistinguishable from
            // production in a save. Retain even a read-only inspection.
            long key=FactoryStock.Generation(f,id);
            if(key>0) surveys.GetOrCreateValue(f).Hands[id]=key;
        }

        internal static void ObserveSites(PlanetFactory f,DysonResearch controller)
        {
            if(f==null || f.factorySystem==null || f.factoryStorage==null || f.planet==null || f.entityPool==null ||
                f.gameData==null || f.cargoTraffic==null || f.powerSystem==null || RemoteIndustry.Current==null) return;
            var s=surveys.GetOrCreateValue(f);
            if(s.Controller!=controller)
            {
                if(s.Survey!=null) s.Survey.Dispose();
                s.Survey=null; s.Controller=controller; s.Ready.Clear(); s.Next=0;
            }
            long now=GameMain.gameTick;
            try
            {
                if(now<s.Next) return;
                if(s.Survey==null) s.Survey=SurveySites(f,s,RemoteIndustry.Current).GetEnumerator();
                if(s.Survey.MoveNext()) return;
                s.Survey.Dispose(); s.Survey=null; s.Next=now+600;
            }
            catch(Exception ex)
            {
                s.Survey=null; s.Ready.Clear(); s.Next=now+216000;
                TraceClear("clear stopped unit=survey reason="+ex.GetType().Name);
            }
        }

        private static bool Rested(PlanetFactory f,Census s,int id,long delay)
        {
            FactoryInspection.Sample a=new FactoryInspection.Sample();
            if(!a.Read(f,id) || a.Recipe<=0 || a.Products==null || a.Products.Length!=1) return false;
            long key=FactoryStock.Generation(f,id),now=GameMain.gameTick;
            Motion m;
            if(key<=0) return false;
            if(!s.Machines.TryGetValue(key,out m)) s.Machines[key]=m=new Motion { Last=now,Entity=id };
            long cycles=(long)a.Cycles+a.Extra;
            if(a.Working || m.Cycles!=cycles || m.Time!=a.Time || now<m.Seen || now-m.Seen>3600) m.Last=now;
            m.Cycles=cycles; m.Time=a.Time; m.Seen=now;
            return now-m.Last>=delay;
        }

        private static bool Row(PlanetFactory f,int id)
        {
            var owner=RemoteIndustry.Current;
            var rows=owner==null ? null : owner.LocalRoutes.Blocks;
            return rows!=null && rows.RowPart(f,id);
        }

        // A rated belt alone may be backed up or empty. Count finished
        // cycles less the product still in the machine and its discharge arm.
        private static void Measure(PlanetFactory f,Census s,InserterComponent arm,Dictionary<int,SurfaceOutlet> ends)
        {
            var sys=f.factorySystem;
            int id=arm.pickTarget;
            long key=FactoryStock.Generation(f,id),armKey=FactoryStock.Generation(f,arm.entityId);
            if(key<=0 || armKey<=0 || arm.bidirectional || FactoryStock.Generation(f,arm.insertTarget)<=0) return;
            var e=f.entityPool[id];
            if(e.assemblerId<=0 && e.labId<=0 || f.entityPool[arm.insertTarget].beltId<=0) return;
            FactoryInspection.Sample a=new FactoryInspection.Sample();
            if(!a.Read(f,id) || a.Recipe<=0 || a.Products==null || a.Products.Length!=1) return;
            int product=a.Products[0],end=arm.insertTarget;
            if(arm.filter!=0 && arm.filter!=product) return;
            SurfaceOutlet outlet;
            if(!Row(f,id))
            {
                if(!ends.TryGetValue(StudySurplus.PathId(f,end),out outlet) || outlet.ItemId!=product) return;
                end=outlet.EntityId;
            }
            var stored=e.labId>0 ? sys.labPool[e.labId].produced : sys.assemblerPool[e.assemblerId].produced;
            var data=e.labId>0 ? sys.labPool[e.labId].recipeExecuteData : sys.assemblerPool[e.assemblerId].recipeExecuteData;
            if(stored==null || stored.Length==0 || data==null || data.productCounts==null || data.productCounts.Length!=1) return;
            long count=((long)a.Cycles+a.Extra)*data.productCounts[0]-stored[0]-arm.itemCount;
            long now=GameMain.gameTick,endKey=FactoryStock.Generation(f,end);
            Flow flow;
            if(!s.Lines.TryGetValue(key,out flow) || flow.EndKey!=endKey || flow.ArmKey!=armKey || flow.Product!=product ||
                count<flow.Count || now<flow.Seen || now-flow.Last>1800)
                s.Lines[key]=flow=new Flow { Start=now,Last=now,Base=count,Count=count,Product=product,
                    End=end,EndKey=endKey,Arm=arm.entityId,ArmKey=armKey,Maker=id };
            if(count>flow.Count) flow.Last=now;
            flow.Count=count; flow.Seen=now;
            flow.Window.Enqueue(new KeyValuePair<long,long>(now,count));
            while(flow.Window.Count!=0 && flow.Window.Peek().Key<=now-36000)
            {
                var sample=flow.Window.Dequeue();
                flow.Start=sample.Key; flow.Base=sample.Value;
            }
            if(now>flow.Start) flow.Rate=(count-flow.Base)*3600.0/(now-flow.Start);
        }

        private static bool Delivering(PlanetFactory f,Census s,int item,double rate,bool sustained,bool verify=false)
        {
            long now=GameMain.gameTick;
            Dictionary<int,double> rates=null;
            SurfaceOutlet[] outlets=null;
            foreach(var p in s.Lines)
            {
                var line=p.Value;
                if(line.Product!=item || now-line.Last>1800 || now-line.Seen>1800 || line.Rate<=0 ||
                    sustained && line.Seen-line.Start<36000 ||
                    FactoryStock.Generation(f,line.Maker)!=p.Key || FactoryStock.Generation(f,line.End)!=line.EndKey ||
                    FactoryStock.Generation(f,line.Arm)!=line.ArmKey) continue;
                var a=f.factorySystem.inserterPool[f.entityPool[line.Arm].inserterId];
                int path=StudySurplus.PathId(f,a.insertTarget);
                if(a.pickTarget!=line.Maker || path==0 || path!=StudySurplus.PathId(f,line.End) ||
                    FactoryStock.Generation(f,a.insertTarget)<=0) continue;
                if(verify && !Row(f,line.Maker))
                {
                    if(outlets==null) outlets=FactoryStock.In(f);
                    if(!outlets.Any(o=>o.EntityId==line.End && o.ItemId==item && o.SelfFed && !o.Finite && o.PerMinute>0)) continue;
                }
                if(!sustained || line.Rate>=rate) return true;
                // Several smelters discharging to the same path form one line.
                if(rates==null) rates=new Dictionary<int,double>();
                double prior;
                rates.TryGetValue(path,out prior);
                if((rates[path]=prior+line.Rate)>=rate) return true;
            }
            return false;
        }

        internal static void CheckBridge(PlanetFactory f,int product)
        {
            if(BridgeReplaced(f,product))
                throw new ProductionSiteUnavailable("벨트 생산 중 · 임시 작업장 재설치 생략");
        }

        internal static bool BridgeReplaced(PlanetFactory f,int product)
        {
            Census s;
            return AutomationActor.IsCompanion && f!=null && RemoteIndustry.Current!=null && RemoteIndustry.Current.Campaign!=null &&
                RemoteIndustry.Current.Campaign.Local(f) && surveys.TryGetValue(f,out s) && s.Replaced.Contains(product) &&
                Delivering(f,s,product,0,false,true);
        }

        private static bool Spent(PlanetFactory f,MinerComponent m,ref int ore)
        {
            if(m.type!=EMinerType.Vein || m.veinCount<0 || f.gameData==null || f.gameData.gameDesc==null ||
                f.gameData.gameDesc.isInfiniteResource || GameMain.history==null || GameMain.history.miningCostRate<=0 ||
                m.veinCount>0 && (m.veins==null || m.veinCount>m.veins.Length || f.veinPool==null)) return false;
            if(m.productId>0) ore=m.productId;
            for(int i=0;i<m.veinCount;i++)
            {
                int v=m.veins[i];
                if(v==0) continue;
                if(v<0 || v>=f.veinCursor || v>=f.veinPool.Length) return false;
                var vein=f.veinPool[v];
                if(vein.id==0) continue;
                if(vein.id!=v) return false;
                ore=vein.productId;
                if(vein.amount>0) return false;
            }
            return true;
        }

        private static bool Paid(PlanetFactory f,int id)
        {
            return FactoryStock.Generation(f,id)>0 && !FactoryStock.Foreign(f,id) && !Retained(f,id) && !Row(f,id) && !RemoteIndustry.BenchMachine(f,id);
        }

        private static bool OldEnough(Census s,long key,long delay)
        {
            long first,now=GameMain.gameTick;
            if(!s.Since.TryGetValue(key,out first) || first>now) s.Since[key]=first=now;
            return now-first>=delay;
        }

        private static void LinkArm(Dictionary<int,List<int>> links,int id,int arm)
        {
            if(id<=0) return;
            List<int> list;
            if(!links.TryGetValue(id,out list)) links[id]=list=new List<int>();
            list.Add(arm);
        }

        private static IEnumerable<int> SurveySites(PlanetFactory f,Census s,RemoteIndustry owner)
        {
            var sys=f.factorySystem;
            var ready=new List<Unit>();
            var ends=new Dictionary<int,SurfaceOutlet>();
            foreach(var outlet in FactoryStock.In(f))
            {
                if(!outlet.SelfFed || outlet.Finite || outlet.PerMinute<=0 || FactoryStock.Generation(f,outlet.EntityId)<=0) continue;
                int path=StudySurplus.PathId(f,outlet.EntityId);
                if(path>0) ends[path]=outlet;
            }
            yield return 1;
            s.BeginArms();
            var links=s.Arms;
            for(int k=1;k<sys.inserterCursor;k++)
            {
                if(k%64==0) yield return 1;
                var a=sys.inserterPool[k];
                if(a.id!=k) continue;
                s.IndexArm(a.pickTarget,a.entityId);
                s.IndexArm(a.insertTarget,a.entityId);
                if(StudySurplus.PathId(f,a.insertTarget)>0) Measure(f,s,a,ends);
            }
            var feeds=new Dictionary<int,List<int>>();
            var dry=new List<int>();
            for(int k=1;k<sys.minerCursor;k++)
            {
                if(k%32==0) yield return 1;
                var m=sys.minerPool[k];
                if(m.id!=k) continue;
                LinkArm(feeds,m.insertTarget,m.entityId);
                int id=m.entityId;
                if(m.type!=EMinerType.Vein || !Paid(f,id) || f.entityPool[id].protoId!=2301) continue;
                long key=FactoryStock.Generation(f,id);
                Tuple<long,int> old;
                int ore=s.Mines.TryGetValue(id,out old) && old.Item1==key ? old.Item2 : 0;
                bool gone=Spent(f,m,ref ore);
                if(old==null || old.Item1!=key || old.Item2!=ore) s.Mines[id]=Tuple.Create(key,ore);
                if(!gone) { s.Since.Remove(key); s.Since.Remove(-key); continue; }
                if(OldEnough(s,key,36000)) dry.Add(id);
                else if(s.Since[key]==GameMain.gameTick) TraceClear("clear dry miner="+id+" ore="+ore);
            }
            foreach(int id in dry)
            {
                yield return 1;
                if(!Paid(f,id) || s.Mines[id].Item1!=FactoryStock.Generation(f,id)) continue;
                var u=MineUnit(f,id,s.Mines[id].Item2,links,feeds);
                if(u==null) { Notice(s,"mine",FactoryStock.Generation(f,id),id,s.Mines[id].Item2,"linked"); continue; }
                // DryTaps needs the original miner and path to quote a new
                // inlet. Preserve both through the first repair window.
                if(u.Join>0 && links.ContainsKey(u.Join))
                {
                    // The 36,000 ticks since exhaustion already gave repair its turn.
                    if(u.Item<=0)
                        foreach(int arm in links[u.Join])
                        {
                            if(!Paid(f,arm) || f.entityPool[arm].inserterId<=0) continue;
                            var a=sys.inserterPool[f.entityPool[arm].inserterId];
                            if(a.pickTarget==u.Join && a.filter>0) { u.Item=u.Ore=a.filter; break; }
                        }
                }
                AddSite(f,s,u,ready);
            }
            foreach(var pair in s.Inlets.ToArray())
            {
                yield return 1;
                if(FactoryStock.Generation(f,pair.Key)!=pair.Value.Item1) { s.Inlets.Remove(pair.Key); continue; }
                var line=DryLine(f,s,pair.Key,pair.Value.Item2,links,feeds);
                if(line!=null) AddSite(f,s,line,ready);
                else Notice(s,"line",pair.Value.Item1,pair.Key,pair.Value.Item2,"active-or-linked");
            }
            foreach(var lot in owner.Workshops.FinishedLots(f))
            {
                yield return 1;
                int id=lot.Machine.id;
                if(lot.Product==6003 && FactoryStock.MatrixPart(f,id)) continue;
                if(!lot.SameObjects(f) || !Rested(f,s,id,36000)) continue;
                var recipe=LDB.recipes.Select(lot.Recipe);
                double rate=lot.Rate>0 ? lot.Rate : LayoutPlanner.CyclesPerMinute(LDB.items.Select(lot.Machine.protoId),recipe)*recipe.ResultCounts[0];
                if(!(rate>0) || !Delivering(f,s,lot.Product,rate,true)) continue;
                var u=new Unit {Kind="lot",Lot=lot,Item=lot.Product,Root=id,Rate=rate,Key=FactoryStock.Generation(f,id)};
                foreach(var e in lot.Paid) u.Parts[e.id]=FactoryStock.Generation(f,e.id);
                if(FactoryStock.ValidProof(f,lot.Paid.Select(e=>e.id).ToArray(),lot.Stamp)) AddSite(f,s,u,ready);
            }
            var ps=f.powerSystem;
            var empty=new HashSet<long>();
            bool shortage=false;
            var shortGrids=new HashSet<int>();
            for(int k=1;k<ps.netCursor;k++)
            {
                if(k%16==0) yield return 1;
                var grid=ps.netPool[k];
                if(grid!=null && grid.id==k && grid.consumers!=null && grid.consumers.Count>0 &&
                    (SurfacePower.ShortAverage(grid) || grid.energyRequired>grid.energyCapacity)) shortGrids.Add(k);
                if(grid==null || grid.id!=k || grid.nodes==null || grid.nodes.Count==0 || grid.nodes.Count>32 ||
                    grid.consumers==null || grid.consumers.Count!=0 || grid.nodes[0]==null || grid.nodes[0].id<=0 ||
                    grid.nodes[0].id>=ps.nodeCursor) continue;
                int id=ps.nodePool[grid.nodes[0].id].entityId;
                if(!Paid(f,id)) continue;
                long key=FactoryStock.Generation(f,id);
                if(!WindRetirement.EmptyIsland(f,grid,null)) continue;
                empty.Add(key);
                if(!OldEnough(s,key,36000)) continue;
                var u=new Unit {Kind="power",Root=id,Item=f.entityPool[id].protoId,Key=key};
                foreach(var n in grid.nodes)
                {
                    int part=ps.nodePool[n.id].entityId;
                    u.Parts[part]=FactoryStock.Generation(f,part);
                }
                AddSite(f,s,u,ready);
                yield return 1;
            }
            foreach(long key in s.Islands) if(!empty.Contains(key)) s.Since.Remove(key);
            s.Islands=empty;
            // A disconnected player outpost must not suppress a due turn.
            for(int k=1;shortGrids.Count>0 && k<ps.consumerCursor;k++)
            {
                if(k%128==0) yield return 1;
                var c=ps.consumerPool[k];
                if(c.id!=k || !shortGrids.Contains(c.networkId) || FactoryStock.Generation(f,c.entityId)<=0) continue;
                shortage=true;
                break;
            }
            s.ShortPower=shortage;
            var ages=new Dictionary<long,long>();
            var wanted=new Dictionary<long,long>();
            foreach(var prior in s.Ready) if(prior.WantedUntil>GameMain.gameTick) wanted[prior.Key]=prior.WantedUntil;
            long earliest=long.MaxValue;
            foreach(var u in ready)
            {
                long first;
                if(!s.ReadySince.TryGetValue(u.Key,out first))
                {
                    first=GameMain.gameTick;
                    TraceClear("clear ready unit="+u.Kind+" root="+u.Root+" parts="+u.Parts.Count+" radius="+Math.Round(u.Radius));
                }
                ages[u.Key]=first;
                wanted.TryGetValue(u.Key,out u.WantedUntil);
                earliest=Math.Min(earliest,ages[u.Key]+72000);
                if(GameMain.gameTick>=ages[u.Key]+72000 && !Cooling(f,s,u) && GameMain.gameTick>=s.NextDue)
                    Notice(s,u.Kind,u.Key,u.Root,u.Item,shortage ? "power" : s.Controller.CleanupWait());
            }
            s.FirstDue=earliest;
            s.ReadySince=ages;
            s.Ready=ready;
        }

        // A terminal ore bin has no next consumer. Its only links must
        // be the paid unloaders from this one tile (or the miner itself).
        private static bool OreBin(PlanetFactory f,Unit u,int source,Dictionary<int,List<int>> links)
        {
            List<int> arms;
            if(!links.TryGetValue(source,out arms) || arms.Count==0) return false;
            foreach(int id in arms)
            {
                if(!Paid(f,id) || f.entityPool[id].inserterId<=0) return false;
                var a=f.factorySystem.inserterPool[f.entityPool[id].inserterId];
                if(a.pickTarget!=source || a.bidirectional || !Paid(f,a.insertTarget) ||
                    f.entityPool[a.insertTarget].storageId<=0 || !links.ContainsKey(a.insertTarget) ||
                    links[a.insertTarget].Any(x=>!arms.Contains(x))) return false;
                if(a.filter>0 && u.Item!=0 && a.filter!=u.Item) return false;
                if(a.filter>0) u.Item=u.Ore=a.filter;
            }
            foreach(int id in arms)
            {
                int box=f.factorySystem.inserterPool[f.entityPool[id].inserterId].insertTarget;
                u.Parts[id]=FactoryStock.Generation(f,id);
                u.Parts[box]=FactoryStock.Generation(f,box);
            }
            return true;
        }

        private static Unit MineUnit(PlanetFactory f,int id,int ore,Dictionary<int,List<int>> arms,Dictionary<int,List<int>> feeds)
        {
            var e=f.entityPool[id];
            if(e.minerId<=0) return null;
            var m=f.factorySystem.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=id || !Spent(f,m,ref ore)) return null;
            var u=new Unit {Kind="mine",Item=ore,Ore=ore,Root=id,Key=FactoryStock.Generation(f,id)};
            u.Parts.Add(id,u.Key);
            if(arms.ContainsKey(id) && !OreBin(f,u,id,arms)) return null;
            int next=m.insertTarget,previous=0;
            var t=f.cargoTraffic;
            while(next!=0)
            {
                if(u.Parts.ContainsKey(next) || !Paid(f,next) || StudySurplus.PathId(f,next)<=0) return null;
                var b=t.beltPool[f.entityPool[next].beltId];
                List<int> others;
                bool shared=feeds.TryGetValue(next,out others) && others.Any(x=>x!=id) ||
                    new[]{b.backInputId,b.leftInputId,b.rightInputId}.Any(i=>i!=0 && i!=previous);
                if(shared || arms.ContainsKey(next) && (b.outputId!=0 || !OreBin(f,u,next,arms)))
                {
                    u.Join=next; u.JoinKey=FactoryStock.Generation(f,next);
                    break;
                }
                if(u.Parts.Count>=160) return null;
                u.Parts.Add(next,FactoryStock.Generation(f,next));
                previous=b.id;
                if(b.outputId<0 || b.outputId>=t.beltCursor) return null;
                next=b.outputId==0 ? 0 : t.beltPool[b.outputId].entityId;
            }
            return u;
        }

        // Only a closed, single-ore smelting component behind an inlet
        // that we disconnected ourselves. A replacement source, a second
        // recipe or any other downstream consumer disqualifies the line.
        private static Unit DryLine(PlanetFactory f,Census s,int first,int ore,Dictionary<int,List<int>> links,Dictionary<int,List<int>> feeds)
        {
            var u=new Unit { Kind="line",Root=first,Ore=ore,Key=FactoryStock.Generation(f,first) };
            var todo=new Queue<int>(); todo.Enqueue(first);
            var sys=f.factorySystem;
            bool idle=true;
            while(todo.Count!=0)
            {
                int id=todo.Dequeue();
                if(u.Parts.ContainsKey(id)) continue;
                if(u.Parts.Count>=160 || !Paid(f,id) || feeds.ContainsKey(id)) return null;
                u.Parts.Add(id,FactoryStock.Generation(f,id));
                var e=f.entityPool[id];
                if(e.assemblerId>0)
                {
                    var m=sys.assemblerPool[e.assemblerId];
                    var d=m.recipeExecuteData;
                    if(m.recipeType!=ERecipeType.Smelt || d==null || d.requires.Length!=1 || d.products.Length!=1 ||
                        ore>0 && d.requires[0]!=ore || u.Item>0 && u.Item!=d.products[0]) return null;
                    u.Item=d.products[0]; u.Ore=d.requires[0];
                    idle&=Rested(f,s,id,72000);
                    if(m.served==null || m.served[0]>=d.requireCounts[0]) idle=false;
                }
                else if(e.inserterId>0)
                {
                    var a=sys.inserterPool[e.inserterId];
                    if(a.bidirectional || !Paid(f,a.pickTarget) || !Paid(f,a.insertTarget) || f.entityPool[a.pickTarget].storageId>0) return null;
                    todo.Enqueue(a.pickTarget); todo.Enqueue(a.insertTarget);
                }
                else if(e.storageId<=0 && e.beltId<=0) return null;
                List<int> arms;
                if(links.TryGetValue(id,out arms)) foreach(int arm in arms) todo.Enqueue(arm);
                for(int slot=0;slot<16;slot++)
                {
                    bool output; int peer,port;
                    f.ReadObjectConn(id,slot,out output,out peer,out port);
                    if(peer!=0) todo.Enqueue(peer);
                }
            }
            return idle && u.Item>0 && Delivering(f,s,u.Item,0,false) ? u : null;
        }

        private static void AddSite(PlanetFactory f,Census s,Unit u,List<Unit> ready)
        {
            if(u.Parts.Count==0 || u.Parts.Count>160 || u.Parts.Any(p=>p.Value<=0 || !Paid(f,p.Key)))
            { Notice(s,u.Kind,u.Key,u.Root,u.Item,"protected"); return; }
            var ps=f.powerSystem;
            var consumers=new HashSet<int>(u.Parts.Keys.Select(i=>f.entityPool[i].powerConId).Where(c=>c>0));
            foreach(int grid in consumers.Select(c=>ps.consumerPool[c].networkId).Distinct())
            {
                if(grid<=0 || grid>=ps.netCursor) continue;
                var net=ps.netPool[grid];
                if(net==null || net.id!=grid || net.nodes==null || net.nodes.Count>256) continue;
                bool island=WindRetirement.EmptyIsland(f,net,u.Parts);
                foreach(var n in net.nodes)
                {
                    if(n==null || n.consumers==null || !island && (n.consumers.Count==0 || !n.consumers.All(consumers.Contains))) continue;
                    int id=ps.nodePool[n.id].entityId;
                    if(!Paid(f,id) || !island && (f.entityPool[id].protoId!=2201 && f.entityPool[id].protoId!=2203 || n.conns==null ||
                        n.conns.Count>1 || n.conns.Any(p=>p==null || !Paid(f,ps.nodePool[p.id].entityId)))) continue;
                    if(island || RemoteIndustry.Current.Wind.UnusedNode(f,id,u.Parts)) u.Parts[id]=FactoryStock.Generation(f,id);
                }
            }
            var bounds=new Bounds(f.entityPool[u.Root].pos,Vector3.zero);
            foreach(int id in u.Parts.Keys) bounds.Encapsulate(f.entityPool[id].pos);
            u.Center=bounds.center.normalized*f.entityPool[u.Root].pos.magnitude;
            u.Radius=u.Parts.Keys.Max(id=>(f.entityPool[id].pos-u.Center).magnitude);
            u.Stamp=FactoryStock.Proof(f,u.Parts.Keys);
            if(u.Stamp.Length==32) ready.Add(u);
            else Notice(s,u.Kind,u.Key,u.Root,u.Item,"proof");
        }

        // The row planner has already isolated a collision with the scene.
        internal static void WantedGround(PlanetFactory f,Vector3 point)
        {
            Census s;
            if(f==null || !surveys.TryGetValue(f,out s)) return;
            foreach(var u in s.Ready)
                if((u.Center-point).sqrMagnitude<=(u.Radius+6)*(u.Radius+6) &&
                    u.Parts.Keys.Any(i=>GroundNews.Live(f,i) && (f.entityPool[i].pos-point).sqrMagnitude<=36))
                    u.WantedUntil=GameMain.gameTick+36000;
        }

        private static void Notice(Census s,string kind,long key,int root,int item,string reason)
        {
            var id=Tuple.Create(key,reason);
            long now=GameMain.gameTick,last;
            if(s.Notices.TryGetValue(id,out last) && now>=last && now-last<36000) return;
            s.Notices[id]=now;
            TraceClear("clear refused unit="+kind+" item="+item+" reason="+reason+" root="+root);
        }

        private static bool Cooling(PlanetFactory f,Census s,Unit u)
        {
            Tuple<long,int> pause;
            return s.Refused.TryGetValue(u.Key,out pause) && GameMain.gameTick<pause.Item1 &&
                !GroundNews.Touched(f,pause.Item2,u.Center,u.Radius+6);
        }

        // Where the companion happens to stand and how long this pause lasts can change within a minute.
        private static void Decline(PlanetFactory f,Census s,Unit u,string reason)
        {
            long wait=reason=="time" ? 1800 : reason=="reach" || reason=="craft" ? 7200 : 216000;
            s.Refused[u.Key]=Tuple.Create(GameMain.gameTick+wait,GroundNews.Revision(f));
            Notice(s,u.Kind,u.Key,u.Root,u.Item,reason);
        }

        private static bool Here(Player actor,PlanetFactory f)
        {
            var owner=RemoteIndustry.Current;
            return actor!=null && actor==AutomationActor.Current && AutomationActor.IsCompanion && actor.isAlive &&
                !actor.sailing && actor.mecha!=null && actor.package!=null && actor.package.grids!=null && f!=null &&
                actor.factory==f && owner!=null && owner.Campaign!=null && owner.Campaign.Local(f) &&
                owner.LocalRoutes.PendingRecord==null && f.planet!=null && f.factoryStorage!=null &&
                f.factoryStorage.storagePool!=null && f.factorySystem!=null && f.powerSystem!=null && CanRemove(f) &&
                !CompanionConstruction.AttackRunning(f,GameMain.gameTick);
        }

        internal static Reuse IdleUnit(Player actor,long window)
        {
            return Offer(actor,null,null,0,window);
        }

        internal static bool BoundaryReady(Player actor,bool final)
        {
            Census s;
            long now=GameMain.gameTick;
            if(actor==null || actor.factory==null || !surveys.TryGetValue(actor.factory,out s)) return false;
            if(actor.currentOrder!=null) { s.LastWalk=now; return false; }
            if(s.Ready.Count==0 || !final && (now<s.Boundary || now<s.IdleAt || s.ShortPower)) return false;
            return final || s.LastWalk>0 && now-s.LastWalk<600 || now>=s.NextDue && now>=s.FirstDue;
        }

        internal static Reuse BoundaryUnit(Player actor,bool final)
        {
            return Offer(actor,null,null,final ? -2 : -1,3600);
        }

        internal static Reuse ForConstruction(Player actor,Dictionary<int,int> bill,BuildPreview[][] steps,int product)
        {
            return Offer(actor,bill,steps,product,1800) ?? KnownSpare(actor,bill);
        }

        private static Reuse Offer(Player actor,Dictionary<int,int> bill,BuildPreview[][] steps,int product,long window)
        {
            if(actor==null || actor.planetData==null) return null;
            var f=actor.factory;
            Census s;
            long now=GameMain.gameTick;
            bool idle=bill==null, boundary=product==-1, final=product==-2;
            if(f==null || f.planet==null || f.entityPool==null || !surveys.TryGetValue(f,out s) || s.Ready.Count==0 || !final && now<(idle ? s.IdleAt : s.OfferAt) ||
                !AutomationActor.IsCompanion || actor!=AutomationActor.Current) return null;
            if(boundary) s.Boundary=now+120;
            if(!CanRemove(f))
            {
                var held=s.Ready.FirstOrDefault(u=>!Cooling(f,s,u));
                if(held!=null) Decline(f,s,held,"native");
                s.OfferAt=now+600;
                if(idle) s.IdleAt=now+600;
                return null;
            }
            if(!idle) s.OfferAt=now+60; else if(!boundary) s.IdleAt=now+30;
            string blocked=!Here(actor,f) ? "context" : actor.controller==null || actor.controller.actionBuild==null ?
                "controller" : !AutoBuilder.CanStartSurfaceOrder(actor) ? "order" : PendingBuilds(f) ? "building" : null;
            if(blocked!=null)
            {
                var held=s.Ready[0];
                Notice(s,held.Kind,held.Key,held.Root,held.Item,blocked);
                return null;
            }
            var tr=f.transport;
            bool stellar=false;
            if(boundary && now>=s.FirstDue && tr!=null && tr.stationPool!=null)
                for(int k=1;k<tr.stationCursor;k++)
                {
                    var station=tr.stationPool[k];
                    if(station!=null && station.id==k && station.isStellar && FactoryStock.Generation(f,station.entityId)>0)
                    { stellar=true; break; }
                }
            float max=boundary && !stellar ? 120 : float.MaxValue;
            foreach(var u in s.Ready.OrderByDescending(x=>x.WantedUntil>now).ThenBy(x=>(x.Center-actor.position).sqrMagnitude))
            {
                float distance=(u.Center-actor.position).magnitude;
                bool due=boundary && now>=s.NextDue && now-s.ReadySince[u.Key]>=72000;
                if(due && distance>max) { Notice(s,u.Kind,u.Key,u.Root,u.Item,"distance"); continue; }
                bool passing=boundary && s.LastWalk>0 && now-s.LastWalk<600;
                if(boundary && !due && !passing) continue;
                if(Cooling(f,s,u) || FactoryStock.Generation(f,u.Root)!=u.Key ||
                    u.Parts.Any(p=>FactoryStock.Generation(f,p.Key)!=p.Value) ||
                    u.Item>0 && product==u.Item || steps!=null && steps.Any(row=>row.Any(p=>u.Parts.ContainsKey(p.inputObjId) ||
                        u.Parts.ContainsKey(p.outputObjId) || (p.lpos-u.Center).sqrMagnitude<(u.Radius+6)*(u.Radius+6)))) continue;
                int item=0;
                if(!idle)
                {
                    item=u.Parts.Keys.Select(i=>(int)f.entityPool[i].protoId).Distinct().FirstOrDefault(i=>
                        bill.ContainsKey(i) && bill[i]>actor.package.GetItemCount(i)+MallStock.CollectableCount(f,i) &&
                        !LDB.items.Select(i).prefabDesc.isBelt && !LDB.items.Select(i).prefabDesc.isInserter);
                    if(item==0) continue;
                }
                try
                {
                    float reach=ClearRange(actor,f,u);
                    bool close=reach>0 && u.Parts.Keys.All(i=>(f.entityPool[i].pos-actor.position).magnitude<=reach);
                    if(!close && (actor.mecha.walkSpeed<=0 || 60*Math.Max(0,distance-5)/actor.mecha.walkSpeed>=
                        (boundary && !due ? 300 : window)))
                    { Notice(s,u.Kind,u.Key,u.Root,u.Item,"time"); continue; }
                    float length=0;
                    Vector3 approach;
                    if(!close && (reach-u.Radius<2 || actor.mecha.walkSpeed<=0 ||
                        !SurfaceGround.TryApproach(actor.planetData,actor.position,u.Center,Math.Min(5,reach-u.Radius),out approach,out length)))
                    { Decline(f,s,u,"reach"); continue; }
                    double travel=close ? 0 : 60*length/actor.mecha.walkSpeed;
                    double cost=travel+u.Parts.Count+12;
                    passing=passing && cost+travel<600;
                    if(cost>=window || boundary && !due && !passing)
                    { Notice(s,u.Kind,u.Key,u.Root,u.Item,"time"); continue; }
                    if(!idle)
                    {
                        int count=checked(1+actor.package.GetItemCount(item)+(int)MallStock.CollectableCount(f,item));
                        var budget=new ConstructionBudget(actor,new SurfaceSupply(f.planet,GameMain.history,FactoryStock.In(f)));
                        double ticks=3600*(budget.Minutes(new Dictionary<int,int>{{item,count}})-ConstructionBudget.PlacementMinutes(count));
                        if(!(ticks>travel*2+u.Parts.Count+6)) { Notice(s,u.Kind,u.Key,u.Root,u.Item,"craft"); continue; }
                    }
                    string why;
                    using(var test=new LegacyCleanup(actor)) why=test.Preflight(s,u,idle);
                    if(why!=null)
                    {
                        if(why=="job" || why=="room" || why=="study" || why=="reserved")
                            Notice(s,u.Kind,u.Key,u.Root,u.Item,why);
                        else Decline(f,s,u,why);
                        continue;
                    }
                    if(idle) s.IdleAt=now+3600;
                    if(due && !passing) s.NextDue=now+36000;
                    string from=final ? "shell" : passing ? "walk" : due ? "due" : idle ? "idle" : "bill";
                    TraceClear("clear unit="+u.Kind+" item="+u.Item+" parts="+u.Parts.Count+" from="+from+
                        " root="+u.Root+" age="+(now-s.ReadySince[u.Key])+" cost="+(long)cost+" wanted="+(u.WantedUntil>now));
                    var work=new Reuse(actor,f.entityPool[u.Root],item);
                    work.Assign(u,s,bill,now);
                    return work;
                }
                catch(Exception ex) { Decline(f,s,u,ex.GetType().Name); return null; }
            }
            return null;
        }

        private bool LinksInside(EntityData e,Unit u)
        {
            for(int slot=0;slot<16;slot++)
            {
                bool output; int other,port;
                factory.ReadObjectConn(e.id,slot,out output,out other,out port);
                if(other!=0 && !selected.ContainsKey(other) && !(output && other==u.Join)) return false;
            }
            if(e.beltId>0)
            {
                var t=factory.cargoTraffic;
                var b=t.beltPool[e.beltId];
                if(b.id!=e.beltId || b.entityId!=e.id || b.segLength<=0) return false;
                foreach(int peer in new[]{b.outputId,b.backInputId,b.leftInputId,b.rightInputId})
                {
                    if(peer==0) continue;
                    if(peer<0 || peer>=t.beltCursor || t.beltPool[peer].id!=peer) return false;
                    int other=t.beltPool[peer].entityId;
                    if(!selected.ContainsKey(other) && !(peer==b.outputId && other==u.Join)) return false;
                }
            }
            return true;
        }

        private static bool SafeJoin(PlanetFactory f,Unit u)
        {
            // Belt taps have no reciprocal building slot. Check both sides
            // of the preserved junction including arms and other miners.
            if(StudySurplus.PathId(f,u.Join)<=0 || PendingNear(f,u.Join,true)) return false;
            var sys=f.factorySystem;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if(a.id==i && (a.pickTarget==u.Join || a.insertTarget==u.Join) &&
                    (!Paid(f,a.entityId) || !Paid(f,a.pickTarget) || !Paid(f,a.insertTarget))) return false;
            }
            for(int i=1;i<sys.minerCursor;i++)
            {
                var m=sys.minerPool[i];
                if(m.id==i && m.insertTarget==u.Join && !Paid(f,m.entityId)) return false;
            }
            for(int slot=0;slot<16;slot++)
            {
                bool output; int other,port;
                f.ReadObjectConn(u.Join,slot,out output,out other,out port);
                if(other!=0 && !Paid(f,other)) return false;
            }
            return true;
        }

        private bool checkingMine;
        private string Preflight(Census s,Unit u,bool idle)
        {
            var f=factory;
            if(changed || !Here(player,f) || GameMain.sandboxToolsEnabled && GameMain.preferences!=null &&
                GameMain.preferences.instantDismantle || !FactoryStock.ValidProof(f,u.Parts.Keys.ToArray(),u.Stamp) ||
                u.Join!=0 && (FactoryStock.Generation(f,u.Join)!=u.JoinKey || !Paid(f,u.Join))) return "changed";
            if(s.Controller==null || s.Controller.NeedsSite(u.Item,u.Parts,idle) ||
                ConstructionRecovery.SiteBooked(f,u.Parts)) return "job";
            if(u.Join>0 && !SafeJoin(f,u)) return "shared";
            if(u.Kind=="lot" || u.Kind=="line")
            {
                if(u.Item==6003 && FactoryStock.MatrixPart(f,u.Root)) return "yellow";
                if(u.Lot!=null && !RemoteIndustry.Current.Workshops.FinishedLots(f).Contains(u.Lot)) return "lot";
                if(!Delivering(f,s,u.Item,u.Rate,u.Kind=="lot",true)) return "replacement";
            }
            selected.Clear();
            foreach(var p in u.Parts)
            {
                if(FactoryStock.Generation(f,p.Key)!=p.Value || !Paid(f,p.Key) || PendingNear(f,p.Key,true)) return "reserved";
                var e=f.entityPool[p.Key];
                bool matrix=u.Kind=="lot" && u.Item>=6001 && u.Item<=6006 && FactoryStock.MatrixPart(f,e.id);
                if(e.stationId!=0 || e.dispenserId!=0 || e.extraInfoId>0 ||
                    !matrix && (FactoryStock.MeteredPart(f,e.id) || MatrixBuffers.Reserved(f,e.id)) ||
                    FactoryStock.PowerRods(f,e.id) || e.beltId>0 && FactoryStock.PickupLoad(f,e.id)>0 ||
                    EnemyGround.Active && CompanionConstruction.Unsafe(f,e.pos)) return "protected";
                selected.Add(e.id,e);
            }
            var sys=f.factorySystem;
            foreach(var e in selected.Values)
            {
                if(!LinksInside(e,u)) return "link";
                if(e.minerId>0)
                {
                    var m=sys.minerPool[e.minerId];
                    int ore=u.Item;
                    if(u.Kind!="mine" || m.id!=e.minerId || m.entityId!=e.id || !Spent(f,m,ref ore) ||
                        m.productCount>0 && (u.Ore==0 || m.productId!=u.Ore) ||
                        m.insertTarget!=0 && !selected.ContainsKey(m.insertTarget) && m.insertTarget!=u.Join) return "vein";
                }
                else if(e.labId>0 || e.assemblerId>0)
                {
                    if(u.Lot!=null && GameMain.history.currentTech>0 &&
                        MatrixBuffers.Supplying(player,GameMain.history.currentTech,u.Item,GameMain.gameTick)) return "study";
                    if(e.labId>0 && (sys.labPool[e.labId].researchMode || sys.labPool[e.labId].nextLabId!=0 ||
                        LabStack.BaseEntity(f,e.id)!=e.id) || !Rested(f,s,e.id,u.Kind=="lot" ? 36000 : 72000)) return "working";
                }
                else if(e.storageId>0)
                {
                    var box=f.factoryStorage.storagePool[e.storageId];
                    if(box==null || box.id!=e.storageId || box.entityId!=e.id || box.next!=0 || box.previous!=0 ||
                        box.bans!=0 || box.grids==null || box.grids.Any(g=>g.filter!=0) ||
                        (u.Lot==null ? box.grids.Any(g=>g.count>0 && g.itemId!=u.Item) : !u.Lot.OriginalStock(box))) return "box";
                }
                else if(e.inserterId>0)
                {
                    var a=sys.inserterPool[e.inserterId];
                    if(a.bidirectional || !selected.ContainsKey(a.pickTarget) || !selected.ContainsKey(a.insertTarget)) return "arm";
                }
                else if(e.powerNodeId>0)
                {
                    if(u.Kind=="power")
                    {
                        var ps=f.powerSystem;
                        int k=ps.nodePool[e.powerNodeId].networkId;
                        if(k<=0 || k>=ps.netCursor || !WindRetirement.EmptyIsland(f,ps.netPool[k],null) ||
                            ps.netPool[k].nodes.Any(n=>!selected.ContainsKey(ps.nodePool[n.id].entityId))) return "grid";
                    }
                    if(!RemoteIndustry.Current.Wind.UnusedNode(f,e.id,u.Parts)) return "grid";
                }
                else if(e.beltId<=0) return "type";
            }
            checkingMine=u.Kind=="mine";
            if(ExternalConnection()!=null) return "external";
            return BagFits(u) ? null : "room";
        }

        // Native removal of a loaded sorter or machine must have its own
        // worker-bound recovery tool. DismantleFinally alone returns no cargo.
        private bool BagFits(Unit u)
        {
            var bag=player.package;
            var copy=new StorageComponent(bag.size){bans=bag.bans};
            try
            {
                Array.Copy(bag.grids,copy.grids,bag.size);
                Func<int,int,bool> fits=(item,n)=>{
                    int left;
                    return n==0 || item>0 && n>0 && copy.AddItemStacked(item,n,0,out left)==n;
                };
                var sys=factory.factorySystem;
                bool loaded=false;
                var cargoes=new HashSet<int>();
                foreach(var e in selected.Values)
                {
                    if(!fits(e.protoId,1)) return false;
                    if(e.storageId>0 && factory.factoryStorage.storagePool[e.storageId].grids.Any(g=>!fits(g.itemId,g.count))) return false;
                    if(e.minerId>0)
                    {
                        var m=sys.minerPool[e.minerId];
                        if(!fits(m.productId,m.productCount)) return false;
                    }
                    if(e.inserterId>0)
                    {
                        var arm=sys.inserterPool[e.inserterId];
                        if(!fits(arm.itemId,arm.itemCount)) return false;
                        loaded|=arm.itemCount>0;
                    }
                    if(e.beltId>0)
                    {
                        var b=factory.cargoTraffic.beltPool[e.beltId];
                        var path=factory.cargoTraffic.GetCargoPath(b.segPathId);
                        if(path==null || path.buffer==null || path.closed) return false;
                        for(int i=Math.Max(0,b.segIndex-6);i<Math.Min(path.pathLength,b.segIndex+b.segLength+7);i++)
                        {
                            Cargo cargo; int id,offset;
                            if(!path.GetCargoAtIndex(i,out cargo,out id,out offset)) continue;
                            if(u.Kind=="mine" && (u.Ore<=0 || cargo.item!=u.Ore)) return false;
                            if(u.Join!=0 && b.outputId==factory.entityPool[u.Join].beltId &&
                                i>=b.segIndex+b.segLength) return false;
                            if(cargoes.Add(id) && !fits(cargo.item,cargo.stack)) return false;
                        }
                    }
                    if(e.assemblerId>0 || e.labId>0)
                    {
                        var m=sys.assemblerPool[e.assemblerId];
                        var l=sys.labPool[e.labId];
                        var data=e.labId>0 ? l.recipeExecuteData : m.recipeExecuteData;
                        if(data==null) return false;
                        for(int i=0;i<data.products.Length;i++)
                            if(!fits(data.products[i],e.labId>0 ? l.produced[i] : m.produced[i])) return false;
                        for(int i=0;i<data.requires.Length;i++)
                            if(!fits(data.requires[i],(e.labId>0 ? l.served[i] : m.served[i])+
                                ((e.labId>0 ? l.time : m.time)>0 ? data.requireCounts[i] : 0))) return false;
                        loaded|=e.labId>0 || Protected(e)!=null;
                    }
                }
                var lab=player.mecha.lab;
                return (!loaded || !AutomationActor.Away && NativeConstruction.RecoveryTool(player,factory)!=null) &&
                    StudyCargo.FreeSlots(copy)>=4 && (lab==null || lab.itemPoints==null ||
                    StudyCargo.CanReturnStudy(copy,lab.itemPoints.items,id=>LDB.items.Select(id)));
            }
            finally { copy.Free(); }
        }

        private bool TakeCargo(EntityData e)
        {
            var bag=player.package;
            if(e.storageId>0)
            {
                var box=factory.factoryStorage.storagePool[e.storageId];
                foreach(int item in box.grids.Where(g=>g.count>0).Select(g=>g.itemId).Distinct().ToArray())
                {
                    int count=box.GetItemCount(item);
                    if(MallStock.Transfer(box,bag,item,count)!=count) return false;
                }
                return box.isEmpty;
            }
            if(e.minerId>0)
            {
                var m=factory.factorySystem.minerPool[e.minerId];
                return m.productCount==0 || AutoBuilder.TakeMinedProduct(player,factory,e.minerId,m.productId,m.productCount)==m.productCount;
            }
            if(e.beltId<=0) return true;
            var b=factory.cargoTraffic.beltPool[e.beltId];
            var path=factory.cargoTraffic.GetCargoPath(b.segPathId);
            if(path==null) return false;
            for(int i=Math.Min(path.pathLength,b.segIndex+b.segLength)-1;i>=Math.Max(0,b.segIndex);i--)
            {
                Cargo c; int id,off,left;
                if(!path.GetCargoAtIndex(i,out c,out id,out off) || off!=CargoPath.kCargoLeftMargin) continue;
                byte stack,inc;
                if(path.TryPickItem(i,1,c.item,out stack,out inc)!=c.item) return false;
                int moved=bag.AddItemStacked(c.item,stack,inc,out left);
                if(moved!=stack) { path.TryInsertItem(i,c.item,(byte)(stack-moved),(byte)left); return false; }
            }
            return true;
        }

        // Emptying a miner has a shorter reach than dismantling its shell.
        private static float ClearRange(Player actor,PlanetFactory f,Unit group)
        {
            float reach=actor.mecha.buildArea-1;
            foreach(int id in group.Parts.Keys)
            {
                if(id<=0 || id>=f.entityCursor || f.entityPool==null || id>=f.entityPool.Length || f.entityPool[id].id!=id) return 0;
                var e=f.entityPool[id];
                var sys=f.factorySystem;
                if(e.minerId>0 && (sys==null || sys.minerPool==null || e.minerId>=sys.minerCursor ||
                    e.minerId>=sys.minerPool.Length || sys.minerPool[e.minerId].entityId!=id)) return 0;
                if(e.storageId>0 || e.minerId>0 && sys.minerPool[e.minerId].productCount>0)
                    reach=Math.Min(reach,AutoBuilder.SelectRange(f,id));
            }
            return reach;
        }

        private bool ReturnPart(EntityData e,long generation)
        {
            if(e.beltId>0 ? Protected(e)!=null : !TakeCargo(e)) return false;
            if(e.labId<=0 && ((e.assemblerId<=0 && e.inserterId<=0) || Protected(e)==null))
                return Refund(player,e.id,generation,ignored=>{});
            var build=NativeConstruction.RecoveryTool(player,factory);
            int held=player.package.GetItemCount(e.protoId);
            if(build==null || !build.DoDismantleObject(e.id) || Present(e.id)) return false;
            ConstructionRecovery.Invalidate(factory,e.id);
            FactoryStock.Changed(factory);
            return player.package.GetItemCount(e.protoId)>=held+1;
        }

        private string ClearSite(Census s,Unit u,bool idle,long start)
        {
            string why=Preflight(s,u,idle);
            if(why!=null) return why;
            var order=selected.Values.OrderBy(e=>e.inserterId>0 ? 0 : e.beltId>0 ? 1 :
                e.powerNodeId>0 ? 4 : e.storageId>0 ? 3 : 2).ToArray();
            float reach=ClearRange(player,factory,u);
            if(reach<=0 || order.Any(e=>(player.position-e.pos).magnitude>reach)) return "reach";
            try
            {
                // Drain across tile boundaries before splitting any cargo path.
                foreach(var e in order) if(e.beltId>0 && !TakeCargo(e)) return "cargo";
                foreach(var e in order) if(e.beltId>0 && Protected(e)!=null) return "cargo";
                foreach(var e in order)
                {
                    if(changed || !Here(player,factory) || !Present(e.id) || FactoryStock.Generation(factory,e.id)!=u.Parts[e.id] ||
                        PendingNear(factory,e.id,true) || e.powerNodeId>0 && !RemoteIndustry.Current.Wind.UnusedNode(factory,e.id,u.Parts))
                        return "changed";
                    removing=e.id;
                    if(!ReturnPart(e,u.Parts[e.id])) return "refund";
                    selected.Remove(e.id);
                    if(e.id==u.Root && u.Kind=="mine" && u.Join>0) s.Inlets[u.Join]=Tuple.Create(u.JoinKey,u.Ore);
                }
            }
            finally { removing=0; FactoryStock.Changed(factory); }
            if(u.Kind=="line" || u.Kind=="lot") s.Replaced.Add(u.Item);
            if(u.Kind=="lot") CompanionNews.Tell("clean.lot",u.Item);
            if(u.Kind=="line" && u.Item>0 && order.Any(e=>e.assemblerId>0 || e.labId>0))
                CompanionNews.Tell("clean.line",u.Item);
            if(u.Kind=="mine" && u.Item>0)
            {
                int belts=order.Count(e=>e.beltId>0);
                if(belts>0) CompanionNews.Tell("clean.belts",u.Item,belts);
                else CompanionNews.Tell("clean.mine",u.Item);
            }
            TraceClear("cleared unit="+u.Kind+" item="+u.Item+" parts="+order.Length+" root="+u.Root+" ticks="+(GameMain.gameTick-start));
            return null;
        }

        internal static Reuse ForBill(Player player, Dictionary<int,int> bill)
        {
            return ForConstruction(player,bill,null,0);
        }

        private static Reuse KnownSpare(Player player,Dictionary<int,int> bill)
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

            internal bool Walking { get { return walk!=null; } }

            private Unit group;
            private Census census;
            private Dictionary<int,int> kit;
            private long started;
            private bool approached;

            internal void Assign(Unit unit,Census observed,Dictionary<int,int> bill,long tick)
            {
                group=unit; census=observed; kit=bill; started=tick;
                Status="다 쓴 시설 정리 · "+(unit.Kind=="mine" ? "채굴기" : unit.Kind=="power" ?
                    "전력 시설" : LayoutPlanner.ItemName(unit.Item));
            }

            private void StopUnit(string why)
            {
                Complete=true;
                long wait=why=="order" || why=="interrupted" ? 600 : 3600;
                census.Refused[group.Key]=Tuple.Create(GameMain.gameTick+wait,GroundNews.Revision(site.factory));
                Notice(census,group.Kind,group.Key,group.Root,group.Item,why);
                TraceClear("clear stopped unit="+group.Kind+" root="+group.Root+" ticks="+(GameMain.gameTick-started)+" why="+why);
            }

            private void AdvanceUnit()
            {
                var actor=site.player;
                var f=site.factory;
                long now=GameMain.gameTick;
                // A far site is reached by a short flight. Until it has landed the campaign is not at home and
                // nothing can be taken down. The flight watches the body, the spare turn watches the reason to go.
                if(walk!=null && InterplanetaryFlight.LandingPending(actor)) return;
                if(!Here(actor,f) || site.changed || now<started || now-started>=(kit==null ? 3600 : 1800) ||
                    FactoryStock.Generation(f,group.Root)!=group.Key || kit!=null && (!kit.ContainsKey(required) ||
                    actor.package.GetItemCount(required)+MallStock.CollectableCount(f,required)>=kit[required]))
                { StopUnit("interrupted"); return; }
                if(walk!=null)
                {
                    if(walk.Advance(now)) return;
                    walk.Dispose(); walk=null;
                }
                float reach=ClearRange(actor,f,group);
                if(reach<=0) { StopUnit("reach"); return; }
                if(!approached && group.Parts.Keys.Any(i=>(actor.position-f.entityPool[i].pos).magnitude>reach))
                {
                    if(reach-group.Radius<2) { StopUnit("reach"); return; }
                    approached=true;
                    walk=SurfaceWalk.BeginApproach(actor,group.Center,Math.Min(5,reach-group.Radius),reach-group.Radius);
                    return;
                }
                if(!AutoBuilder.CanStartSurfaceOrder(actor)) { StopUnit("order"); return; }
                string why=site.ClearSite(census,group,kit==null,started);
                if(why!=null) StopUnit(why);
                else Complete=true;
            }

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
                if(group!=null)
                {
                    try { AdvanceUnit(); }
                    catch(Exception ex) { StopUnit(ex.GetType().Name); }
                    return;
                }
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
                if(group!=null && !Complete) StopUnit("order");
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
                generation<=0 || FactoryStock.Generation(f,id)!=generation || FactoryStock.ReservedCell(f,id) ||
                !CanRemove(f) || PendingNear(f,id,true)) return false;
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
                if (sys.minerPool[id].id == id && (pad==null && !checkingMine || !selected.ContainsKey(sys.minerPool[id].entityId)) && selected.ContainsKey(sys.minerPool[id].insertTarget))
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
