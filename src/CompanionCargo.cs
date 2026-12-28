using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed partial class PlanetaryFreight
    {
        internal sealed partial class BlockWorks
        {
            // Room requests are independent of planning failures. A walk owns
            // the body, never a reservation on the contents of either end.
            private string stowCause;
            private bool returnManifest;
            private int manifestRoom,stowGoal;
            private UnityEngine.Vector3 stowOrigin;
            private readonly Dictionary<string,long> refusedKit=new Dictionary<string,long>();
            private long stowStart,stowAfter,stowNews;
            private int stowItem,stowFree,stowEntity,refundFree;
            private long stowGeneration;
            private IEnumerator<bool> stowing;
            private SurfaceWalk stowWalk;
            private AutoBuilder stowBuild;
            private BuildPreview[][] stowPlan;
            private StorageComponent spareStore;
            private readonly Dictionary<int,int> stowDue=new Dictionary<int,int>();
            private FabricationPlan.Recipe chestRecipe;
            private const int Chest=CompanionLocker.Chest;
            // Per tower: until when no further attempt, and how many failed.
            private readonly Dictionary<long,long[]> removalRooms=new Dictionary<long,long[]>();
            private readonly HashSet<long> unreached=new HashSet<long>();
            private bool RoomPaused(int id)
            {
                long[] pause;
                return removalRooms.TryGetValue(FactoryStock.Generation(f,id),out pause) && GameMain.gameTick<pause[0];
            }

            internal void RefundBlocked(PlanetFactory factory,Player worker)
            {
                if(factory==f && worker==actor) RequestRoom("refund",0);
            }
            internal void KitBlocked(PlanetFactory factory,Player worker)
            {
                if(factory==f && worker==actor) RequestRoom("kit",0);
            }
            private void RequestRoom(string cause,int id)
            {
                if(stowCause!=null || cause!="manifest" && GameMain.gameTick<stowAfter || id>0 && RoomPaused(id)) return;
                if(actor==null || actor.package==null || actor.package.grids==null)
                {
                    Log("bag stow skipped reason=package away="+AutomationActor.Away);
                    stowAfter=GameMain.gameTick+18000;
                    return;
                }
                stowCause=cause; stowEntity=id; stowOrigin=actor.position;
                stowGoal=Math.Max(6,manifestRoom);
                if(cause=="manifest") manifestRoom=0;
                stowFree=StudyCargo.FreeSlots(actor.package);
                var kept=new List<BuildPreview[]>();
                if(parts!=null) kept.Add(parts.Where(p=>p!=null && p.desc!=null).ToArray());
                foreach(var line in suspended.Keys)
                {
                    var hole=HoleParts(line);
                    if(hole.Length>0) kept.Add(hole);
                }
                stowPlan=kept.Count==0 ? null : kept.ToArray();
                if(cause=="manifest")
                    foreach(var group in kept.SelectMany(a=>a).Where(p=>p.item!=null).GroupBy(p=>p.item.ID))
                        stowDue[group.Key]=group.Count();
                stowGeneration=id>0 ? FactoryStock.Generation(f,id) : 0;
                stowItem=id>0 ? f.entityPool[id].protoId : Chest;
                if(job!=null)
                    foreach(int item in actor.package.grids.Where(g=>g.count>0 && g.itemId>0).Select(g=>g.itemId).Distinct())
                        stowDue[item]=job.StowReserve(item);
            }
            private static BuildPreview[] HoleParts(BlockRecord line)
            {
                var a=line.Get("layout");
                if(a==null || a.Bytes==null || a.Bytes.Length==0) return new BuildPreview[0];
                var plan=ConstructionLedger.Read(a.Bytes).SingleOrDefault();
                return plan==null ? new BuildPreview[0] :
                    plan.Parts.Where((p,k)=>p!=null && p.desc!=null && k<a.I.Length && a.I[k]==0).ToArray();
            }
            private void StopStow()
            {
                var walk=stowWalk;
                var build=stowBuild;
                var steps=stowing;
                stowWalk=null; stowBuild=null; stowing=null; stowCause=null;
                stowDue.Clear(); stowPlan=null;
                foreach(IDisposable resource in new IDisposable[]{walk,build,steps})
                {
                    if(resource==null) continue;
                    try { resource.Dispose(); }
                    catch(ForeignOrder) { throw; }
                    catch(Exception ex) { stowAfter=GameMain.gameTick+18000; CampaignSave.Warn("bag",ex); }
                }
            }
            private bool Tidy(long now)
            {
                try { return AdvanceStow(now); }
                catch(ForeignOrder) { StopStow(); throw; }
                catch(Exception ex)
                {
                    stowAfter=now+18000;
                    StopStow();
                    CampaignSave.Warn("bag",ex);
                    Log("bag stow skipped reason="+ex.GetType().Name+" away="+AutomationActor.Away+" next="+stowAfter);
                    return true;
                }
            }
            private bool AdvanceStow(long now)
            {
                if(stowCause==null) return false;
                var bag=actor==null ? null : actor.package;
                if(bag==null || bag.grids==null || actor.mecha==null || f==null || f.planet==null ||
                    f.planet.factory!=f || f.entityPool==null || f.factorySystem==null ||
                    f.cargoTraffic==null || f.powerSystem==null || GameMain.history==null)
                {
                    Log("bag stow skipped reason=factory away="+AutomationActor.Away);
                    StopStow(); stowAfter=now+18000; return false;
                }
                string reason="no destination";
                try
                {
                    if(stowing==null)
                    {
                        stowStart=now;
                        Log("bag stow cause="+stowCause+" free="+stowFree+" away="+AutomationActor.Away+" size="+bag.size);
                        stowing=StowSteps().GetEnumerator();
                    }
                    if(now-stowStart>=10800 && !(stowBuild!=null && stowBuild.HasCommittedConstruction)) reason="timeout";
                    else if(stowing.MoveNext()) return true;
                }
                catch(ProductionSiteUnavailable ex) { reason=ex.Message; }
                int free=StudyCargo.FreeSlots(bag),freed=free-stowFree;
                bool ready=RoomReady();
                if(freed>0 || ready) removalRooms.Remove(stowGeneration);
                else if(stowEntity>0)
                {
                    long[] pause;
                    int misses=removalRooms.TryGetValue(stowGeneration,out pause) ? (int)pause[1] : 0;
                    if(removalRooms.Count>=64) removalRooms.Clear();
                    removalRooms[stowGeneration]=new[]{now+(18000L<<Math.Min(4,misses)),misses+1L};
                }
                if(freed<=0 && !ready)
                {
                    stowAfter=now+18000;
                    Log("bag stow skipped reason="+reason+" away="+AutomationActor.Away+" next="+stowAfter);
                    if(free==0) CompanionNews.Tell("bag.full");
                }
                Log("bag stow done freed="+freed+" elapsed="+(now-stowStart));
                StopStow();
                return true;
            }
            private bool RoomReady()
            {
                if(stowCause=="manifest" || wish!=null && stowCause=="kit" && wish.BagRounds>0 && stowGoal>=9)
                    return StudyCargo.FreeSlots(actor.package)>=stowGoal;
                if(stowEntity==0) return StudyCargo.FreeSlots(actor.package)>=stowFree+4;
                if(stowGeneration<=0 || FactoryStock.Generation(f,stowEntity)!=stowGeneration) return true;
                var e=f.entityPool[stowEntity];
                return RefundRoom(e) && refundFree>=4 && (e.stationId==0 || ChestReady());
            }
            private bool ChestReady()
            {
                if(f==null || f.factoryStorage==null || f.factoryStorage.storagePool==null ||
                    actor==null || actor.package==null || actor.package.grids==null || GameMain.history==null) return false;
                if(CompanionLocker.Available(f,spareStore) && FactoryStock.Generation(f,spareStore.entityId)>0 &&
                    spareStore.grids.Any(g=>g.count==0)) return true;
                if(Spare(Chest)>0) return true;
                if(chestRecipe==null)
                    chestRecipe=AutoBuilder.FabricationRecipes(GameMain.history,Chest,false).FirstOrDefault(r=>r.Handcraft && r.Output==1);
                if(chestRecipe==null) return false;
                for(int k=0;k<chestRecipe.Inputs.Length;k++)
                    if(Spare(chestRecipe.Inputs[k])<chestRecipe.Counts[k]) return false;
                return true;
            }
            private int Spare(int item)
            {
                int due;
                stowDue.TryGetValue(item,out due);
                if(JobWatch.Trading!=null) due=Math.Max(due,JobWatch.Trading.TradeReserve(item));
                due=Math.Max(due,RemoteProject.KitReserve(actor,item));
                due=Math.Max(due,SiloReserve(item));
                return Math.Max(0,RemoteIndustry.Spendable(actor,item)-due);
            }
            private static bool Carry(int item)
            {
                return item<=0 || item==1099 || item==1210 || item==5002 || item==2206 || item==2207 ||
                    item>=6001 && item<=6006;
            }
            private int Loose(int item)
            {
                if(Carry(item)) return 0;
                int keep=item==Chest ? 1 : !ReactorFuel.Routine(item) && item!=1802 ? 0 :
                    PlayerStock.Grown(f) ? 3*LDB.items.Select(item).StackSize :
                    item==1802 ? 2*LDB.items.Select(item).StackSize : int.MaxValue;
                if(item==1802 && !PlayerStock.Grown(f))
                    return Math.Min(Spare(item),Math.Max(0,RemoteIndustry.Spendable(actor,item)-keep));
                if(item>=2001 && item<=2003 || item>=2011 && item<=2014 || item==2201 || item==2202 || item==2212)
                    keep=LDB.items.Select(item).StackSize;
                if(chestRecipe!=null && Spare(Chest)==0)
                {
                    int k=Array.IndexOf(chestRecipe.Inputs,item);
                    if(k>=0) keep=chestRecipe.Counts[k];
                }
                return Math.Max(0,Spare(item)-keep);
            }
            private bool ApproachStore(int id,int item,bool tower)
            {
                stowItem=item;
                var e=f.entityPool[id];
                float reach=tower ? Math.Min(22,actor.mecha.buildArea-2) : 8;
                if(reach<=0 || (actor.position-e.pos).sqrMagnitude<=reach*reach) return false;
                float d=tower ? StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc) : 5;
                stowWalk=SurfaceWalk.BeginApproach(actor,e.pos,d,reach);
                return true;
            }
            private bool StillWalking()
            {
                try { return SurfaceWalk.Pending(ref stowWalk,GameMain.gameTick); }
                catch(ProductionSiteUnavailable)
                {
                    if(stowWalk!=null) stowWalk.Dispose();
                    stowWalk=null;
                    return false;
                }
            }
            // A dismantled tower can hold more than one bag. Carry its stock
            // in lots only while the original slot and removal are still ours.
            private int RefundSlot(StationComponent h,int item)
            {
                if(h==null || h.storage==null || h.entityId!=stowEntity || stowGeneration<=0 ||
                    FactoryStock.Generation(f,stowEntity)!=stowGeneration || h.workDroneCount+h.workShipCount!=0 ||
                    h.storage.Any(s=>s.localOrder!=0 || s.remoteOrder!=0)) return -1;
                var saved=checking==null ? null : checking.Get("refundStock");
                if(saved==null || !removals.Contains(checking) || saved.I.Length!=7+5*h.storage.Length ||
                    saved.I[0]!=h.id || saved.I[1]!=h.entityId || saved.I[2]!=h.gid ||
                    !saved.I.Skip(7).SequenceEqual(Settings(h).Skip(7))) return -1;
                return Array.FindIndex(h.storage,s=>s.itemId==item && s.count>0);
            }
            private IEnumerable<bool> LiftRefund(StationComponent h,int item,int limit)
            {
                if(limit<=0 || Carry(item) || RefundSlot(h,item)<0 || Loose(item)>0) yield break;
                var proto=LDB.items.Select(item);
                var bag=actor.package;
                if(ReactorFuel.Room(bag,proto)<=0) yield break;
                if(ApproachStore(stowEntity,item,true)) while(StillWalking()) yield return true;
                int k=RefundSlot(h,item);
                float reach=Math.Min(22,actor.mecha.buildArea-2);
                if(k<0 || reach<=0 || (actor.position-f.entityPool[stowEntity].pos).sqrMagnitude>reach*reach ||
                    f.hashSystemStatic==null || JoinedByPlayer(stowEntity)) yield break;
                int room=ReactorFuel.Room(bag,proto);
                if(room>4*proto.StackSize) room-=4*proto.StackSize;
                else room=Math.Min(room,proto.StackSize);
                int n=RemoteOreStation.TakeAvailable(h,actor,item,Math.Min(room,limit),k);
                if(n>0) Log("bag stow pickup item="+item+" n="+n+" entity="+stowEntity);
                yield return true;
            }
            private int StoreRoom(StationComponent h,int k,int item)
            {
                int[] prior;
                int p=7+5*k;
                if(!Standing(h) || h.entityId==stowEntity || k>=6 || k>=h.storage.Length ||
                    !settings.TryGetValue(h,out prior) || prior.Length<p+5 || PrivateSlot(h,k) ||
                    Array.FindIndex(h.storage,x=>x.itemId==item)!=k) return -1;
                var s=h.storage[k];
                if(prior[p]!=item || prior[p+1]!=s.max || prior[p+2]!=(int)s.localLogic ||
                    prior[p+3]!=(int)s.remoteLogic || prior[p+4]!=s.keepMode) return -1;
                return s.max-s.count-Math.Max(0,s.localOrder)-Math.Max(0,s.remoteOrder);
            }
            private void Stored(int item,int units,int id,bool tower)
            {
                if(units<=0) return;
                FactoryStock.Changed(f);
                if(stowCause=="manifest")
                    Log("manifest returned item="+item+" n="+units+" free="+StudyCargo.FreeSlots(actor.package));
                Log("bag stow item="+item+" n="+units+" to="+(tower ? "tower" : "chest")+" entity="+id+
                    " originDist2="+(int)StowDistance(id));
                if(!tower && GameMain.gameTick>=stowNews)
                {
                    stowNews=GameMain.gameTick+108000;
                    CompanionNews.Tell("bag.stow",item,units);
                }
            }
            private IEnumerable<bool> StowSteps()
            {
                AutoBuilder.CompactCargo(actor);
                yield return true;
                var bag=actor.package;
                var paid=new Dictionary<int,int>();
                ConstructionRecovery.ReserveUnfinished(f,paid);
                foreach(var p in paid)
                {
                    int due; stowDue.TryGetValue(p.Key,out due);
                    stowDue[p.Key]=Math.Max(p.Value,due);
                }
                chestRecipe=AutoBuilder.FabricationRecipes(GameMain.history,Chest,false).FirstOrDefault(r=>r.Handcraft && r.Output==1);
                bool rodsFirst=stowCause=="manifest" && Loose(1802)>0;
                if(!rodsFirst && RoomReady()) yield break;
                var stops=towers.OrderBy(p=>(p.Value.Position-stowOrigin).sqrMagnitude).Select(p=>p.Key).ToArray();
                int source=stowEntity>0 ? f.entityPool[stowEntity].stationId : 0;
                var refund=source>0 && source<f.transport.stationCursor ? f.transport.GetStationComponent(source) : null;
                int scanned=0;
                // A failed trip releases all surplus rods, even if the first
                // tower already freed six slots. Then use normal stow order.
                for(int pass=rodsFirst ? 0 : 1;pass<=1;pass++)
                foreach(var h in stops)
                {
                    if(pass==1 && rodsFirst && h==stops[0] && RoomReady()) yield break;
                    if(refund!=null && refundFree>=4) break;
                    if(++scanned%16==0) yield return true;
                    if(!Standing(h) || removals.Any(r=>r.I[0]==h.entityId)) continue;
                    for(int k=0;h.storage!=null && k<h.storage.Length;k++)
                    {
                        int item=h.storage[k].itemId;
                        if(rodsFirst && (pass==0)!=(item==1802)) continue;
                        if(item<=0 || StoreRoom(h,k,item)<=0) continue;
                        if(refund!=null && refundFree<4)
                            foreach(bool step in LiftRefund(refund,item,StoreRoom(h,k,item))) yield return step;
                        if(StoreRoom(h,k,item)<=0 || Loose(item)<=0) continue;
                        if(ApproachStore(h.entityId,item,true))
                            while(StillWalking()) yield return true;
                        float reach=Math.Min(22,actor.mecha.buildArea-2);
                        if(!Standing(h) || reach<=0 || (actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) continue;
                        int n=Loose(item),inc;
                        lock(h.storage)
                        {
                            n=Math.Min(n,StoreRoom(h,k,item));
                            if(n<=0) continue;
                            n=bag.TakeItem(item,n,out inc);
                            if(n>0 && h.AddItem(item,n,inc)==0) { bag.AddItemStacked(item,n,inc,out inc); n=0; }
                        }
                        Stored(item,n,h.entityId,true);
                        yield return true;
                        if(pass==1 && RoomReady()) yield break;
                    }
                }
                var boxes=new List<StorageComponent>();
                if(f.factoryStorage==null || f.factoryStorage.storagePool==null || f.entityConnPool==null ||
                    f.digitalSystem==null || f.digitalSystem.extraInfoes==null || f.digitalSystem.extraInfoes.buffer==null)
                {
                    Log("bag stow skipped reason=locker-data away="+AutomationActor.Away);
                    yield break;
                }
                for(int i=1;f.factoryStorage!=null && f.factoryStorage.storagePool!=null &&
                    i<Math.Min(f.factoryStorage.storageCursor,f.factoryStorage.storagePool.Length);i+=32)
                {
                    boxes.AddRange(CompanionLocker.Stores(f,i,i+32));
                    yield return true;
                }
                foreach(var box in boxes.OrderBy(s=>StowDistance(s.entityId)))
                {
                    if(refund!=null && refund.storage!=null && refundFree<4 && CompanionLocker.Available(f,box) &&
                        FactoryStock.Generation(f,box.entityId)>0 && box.grids.Any(g=>g.count==0))
                    {
                        spareStore=box;
                        foreach(int item in refund.storage.Where(s=>s.count>0 && s.itemId>0).Select(s=>s.itemId).ToArray())
                        {
                            if(!CompanionLocker.Available(f,box)) break;
                            foreach(bool step in LiftRefund(refund,item,ReactorFuel.Room(box,LDB.items.Select(item)))) yield return step;
                        }
                    }
                    foreach(bool step in FillLocker(box)) yield return step;
                    if(RoomReady()) yield break;
                }
                bool use=bag.grids.Any(g=>g.count>0 && g.filter==0 && g.itemId>0 && Loose(g.itemId)>0);
                if(refund==null ? Spare(Chest)==0 && !use : !use && (refund.storage==null || !refund.storage.Any(s=>s.count>0 && s.itemId>0 && !Carry(s.itemId)))) yield break;
                // An own store with a free place that did not help would not help twice.
                if((PlayerStock.Grown(f) || stowCause=="manifest") && boxes.Any(b=>CompanionLocker.Available(f,b) && StowDistance(b.entityId)<3600f &&
                    FactoryStock.Generation(f,b.entityId)>0 && !unreached.Contains(FactoryStock.Generation(f,b.entityId)) &&
                    b.grids.Count(g=>g.count==0)>=8)) yield break;
                if(boxes.Count>=8 || !GameMain.history.ItemUnlocked(Chest) ||
                    f.digitalSystem==null || f.digitalSystem.extraInfoes==null) yield break;
                foreach(bool step in AddLocker(stops)) yield return step;
            }
            private IEnumerable<bool> FillLocker(StorageComponent box)
            {
                if(!CompanionLocker.Available(f,box) || FactoryStock.Generation(f,box.entityId)<=0) yield break;
                if(box.grids.Any(g=>g.count==0)) spareStore=box;
                if(RoomReady()) yield break;
                int id=box.entityId;
                var bag=actor.package;
                var items=bag.grids.Where(g=>g.count>0 && g.itemId>0 && g.filter==0).GroupBy(g=>g.itemId)
                    .OrderByDescending(g=>g.Count()).Select(g=>g.Key).ToArray();
                foreach(int item in items)
                {
                    if(!CompanionLocker.Available(f,box) || box.entityId!=id) yield break;
                    var proto=LDB.items.Select(item);
                    if(Loose(item)<=0 || ReactorFuel.Room(box,proto)<=0) continue;
                    if(ApproachStore(id,item,false)) while(StillWalking()) yield return true;
                    if(!CompanionLocker.Available(f,box) || box.entityId!=id || FactoryStock.Generation(f,id)<=0) yield break;
                    if((actor.position-f.entityPool[id].pos).sqrMagnitude>64) { unreached.Add(FactoryStock.Generation(f,id)); yield break; }
                    unreached.Remove(FactoryStock.Generation(f,id));
                    int n=Math.Min(Loose(item),ReactorFuel.Room(box,proto));
                    if(n>0) Stored(item,AutoBuilder.StoreLoose(actor,f,box,item,n,bag.GetItemCount(item)-n),id,false);
                    yield return true;
                    if(RoomReady()) yield break;
                }
            }
            private float StowDistance(int entity)
            {
                return GroundNews.Live(f,entity) ? (f.entityPool[entity].pos-stowOrigin).sqrMagnitude : float.MaxValue;
            }
            private IEnumerable<bool> AddLocker(StationComponent[] stops)
            {
                if(AutomationActor.Away && (!RemoteTerrain.Idle(f.planet) || f.planet.aux==null ||
                    actor.controller==null || actor.controller.actionBuild==null || actor.navigation==null))
                {
                    Log("bag stow skipped reason=locker-build away="+AutomationActor.Away);
                    yield break;
                }
                stowItem=Chest;
                var bag=actor.package;
                MallStock.Box depot=null;
                if(Spare(Chest)==0)
                {
                    if(bag.GetItemCount(Chest)>0) yield break;
                    var sources=MallStock.Reserves(f).Where(b=>b.Item==Chest ||
                        chestRecipe!=null && Array.IndexOf(chestRecipe.Inputs,b.Item)>=0)
                        .OrderBy(b=>StowDistance(b.Entity)).ToArray();
                    foreach(var box in sources)
                    {
                        if(box.Item!=Chest || box.Find(f)==null || box.PickupCount(f)<=0 || box.FeedsAnotherLine(f)) continue;
                        if(ApproachStore(box.Entity,Chest,false)) while(StillWalking()) yield return true;
                        if(box.Find(f)==null || box.PickupCount(f)<=0 || box.FeedsAnotherLine(f) ||
                            (actor.position-f.entityPool[box.Entity].pos).sqrMagnitude>64) continue;
                        Log("bag stow source item="+Chest+" entity="+box.Entity+" originDist2="+(int)StowDistance(box.Entity));
                        depot=box; break;
                    }
                    if(depot==null && chestRecipe!=null)
                    {
                        for(int k=0;k<chestRecipe.Inputs.Length;k++)
                        {
                            int item=chestRecipe.Inputs[k],need=chestRecipe.Counts[k];
                            var proto=LDB.items.Select(item);
                            foreach(var box in sources)
                            {
                                if(Spare(item)>=need) break;
                                if(box.Item!=item || box.Find(f)==null || box.PickupCount(f)<=0 ||
                                    box.FeedsAnotherLine(f) || ReactorFuel.Room(bag,proto)<=0) continue;
                                if(ApproachStore(box.Entity,item,false)) while(StillWalking()) yield return true;
                                if(box.Find(f)!=null && !box.FeedsAnotherLine(f) &&
                                    MallStock.Take(actor,box,Math.Min(need-Spare(item),ReactorFuel.Room(bag,proto)))>0)
                                    Log("bag stow source item="+item+" entity="+box.Entity+" originDist2="+(int)StowDistance(box.Entity));
                                yield return true;
                            }
                            int checkedStops=0;
                            foreach(var h in stops)
                            {
                                if(++checkedStops%16==0) yield return true;
                                if(Spare(item)>=need) break;
                                if(!Standing(h) || ReactorFuel.Room(bag,proto)<=0) continue;
                                int slot=Array.FindIndex(h.storage,s=>s.itemId==item);
                                if(slot<0 || StoreRoom(h,slot,item)<0 || ForKit(h,slot)<=0) continue;
                                if(ApproachStore(h.entityId,item,true)) while(StillWalking()) yield return true;
                                float reach=Math.Min(22,actor.mecha.buildArea-2);
                                if(!Standing(h) || reach<=0 || slot>=h.storage.Length || h.storage[slot].itemId!=item ||
                                    StoreRoom(h,slot,item)<0 || ForKit(h,slot)<=0 ||
                                    (actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) continue;
                                if(RemoteOreStation.TakeAvailable(h,actor,item,Math.Min(need-Spare(item),ReactorFuel.Room(bag,proto)),slot)>0)
                                    Log("bag stow source item="+item+" entity="+h.entityId+" originDist2="+(int)StowDistance(h.entityId));
                                yield return true;
                            }
                            if(Spare(item)<need) yield break;
                        }
                    }
                    if(depot==null && (chestRecipe==null || !ChestReady() || actor.mecha.forge==null ||
                        actor.mecha.forge.tasks.Count!=0 || !AutoBuilder.LockerFits(bag,chestRecipe))) yield break;
                }
                if(RoomReady()) yield break;
                while(MuzzleClearance.WaitForGround(f)) yield return true;
                stowItem=Chest;
                stowBuild=AutoBuilder.BuildLocker(actor,depot,stowPlan);
                if(stowBuild==null) yield break;
                while(!stowBuild.Complete)
                {
                    stowBuild.Tick();
                    yield return true;
                }
                int id=stowBuild.BuiltLocker();
                if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id) yield break;
                int storage=f.entityPool[id].storageId;
                if(storage<=0 || storage>=f.factoryStorage.storageCursor) yield break;
                var store=f.factoryStorage.storagePool[storage];
                if(!CompanionLocker.Available(f,store)) yield break;
                Log("bag stow chest built entity="+id);
                foreach(bool step in FillLocker(store)) yield return step;
            }

            private long nextParcel;

            // A permanent outlet would draw through the player's reserve.
            // Quote one walk instead and recheck both ends on arrival.
            // Cargo stays in the native package. The receipt protects only the units
            // actually accepted there, even if the original tower disappears.
            private sealed class KitParcel
            {
                internal int For,Item,From,To,Count,ReturnAfter;
                internal long Source,Target;
            }
            private KitParcel relief;
            internal bool CarryingRelief { get { return relief!=null && relief.Count>0; } }
            private long nextRelief;
            private readonly Queue<KeyValuePair<long,long>> reliefTrips=new Queue<KeyValuePair<long,long>>();
            internal int ReliefReserve(int item)
            {
                return relief!=null && relief.Item==item ? relief.Count : 0;
            }
            private int ReliefSlot(StationComponent h,int item,bool returning)
            {
                int[] prior;
                if(f==null || f.transport==null || !Standing(h) || !owned.Contains(h) ||
                    h.id<=0 || h.id>=f.transport.stationCursor || f.transport.GetStationComponent(h.id)!=h ||
                    removalStores.ContainsKey(h.entityId) || FactoryStock.Foreign(f,h.entityId) ||
                    !PlayerStock.Allowed(f,h.entityId,item) || PrivateItem(h,item) || !settings.TryGetValue(h,out prior)) return -1;
                int i=Array.FindIndex(h.storage,s=>s.itemId==item);
                int at=7+5*i;
                if(i<0 || at+4>=prior.Length || PrivateSlot(h,i)) return -1;
                var slot=h.storage[i];
                return slot.max>0 && slot.keepMode==0 && (slot.localLogic==ELogisticStorage.Demand ||
                    returning && slot.localLogic==ELogisticStorage.Supply) && slot.remoteLogic==ELogisticStorage.None &&
                    prior[at]==item && prior[at+1]==slot.max && prior[at+2]==(int)slot.localLogic &&
                    prior[at+3]==(int)slot.remoteLogic && prior[at+4]==0 ? i : -1;
            }
            private int ReliefRoom(StationComponent h,int item,bool returning)
            {
                int i=ReliefSlot(h,item,returning);
                if(i<0) return 0;
                var s=h.storage[i];
                Flow line;
                if(!returning && (!flows.TryGetValue(h,out line) || !line.In.Contains(item) || line.Missing!=item ||
                    s.count>=Math.Max(1,Math.Min(s.max/10,60)) ||
                    h.storage.Any(x=>line.Out.Contains(x.itemId) && x.max>0 && x.count*2>=x.max))) return 0;
                return Math.Max(0,s.max-s.count-Math.Max(0,s.localOrder)-Math.Max(0,s.remoteOrder));
            }
            private int ReliefSpare(StationComponent h,int item)
            {
                int i=ReliefSlot(h,item,false);
                Flow line;
                if(i<0 || !flows.TryGetValue(h,out line) || !line.In.Contains(item)) return 0;
                int free=RemoteOreStation.Unreserved(h.storage[i]);
                if(free<=0) return 0;
                // Use the live output and other inputs again at pickup. A running
                // row keeps ten minutes at the installed rate in its paid receipt.
                if(h.storage.Any(s=>s.max>0 && (line.Out.Contains(s.itemId) && s.count>=s.max ||
                    line.In.Contains(s.itemId) && s.itemId!=item && s.localLogic==ELogisticStorage.Demand && s.count==0)))
                    return Math.Max(0,free-10);
                var paid=lines.FirstOrDefault(l=>l.I[0]==h.id && l.S[0]==line.Key);
                var draw=paid==null ? null : paid.Get("used");
                int index=draw==null ? -1 : Array.IndexOf(draw.I,item);
                if(index<0 || index>=draw.D.Length || draw.D[index]<=0) return 0;
                int spare=free-Math.Max(10,(int)Math.Ceiling(10*draw.D[index]));
                return spare>=30 ? spare : 0;
            }
            private bool FindRelief(int root,int product,HashSet<int> seen)
            {
                if(seen.Count>=14 || !seen.Add(product)) return false;
                foreach(var p in flows)
                {
                    var line=p.Value;
                    int item=line.Missing;
                    if(item<=0 || line.Full!=0 || !line.Out.Contains(product) || GameMain.gameTick-line.Since<7200) continue;
                    long pair=((long)root<<32)+(uint)item;
                    if(ReliefRoom(p.Key,item,false)>0 && reliefTrips.Count(t=>t.Key==pair)<6 &&
                        ReactorFuel.Room(actor.package,LDB.items.Select(item))>0)
                    {
                        int best=0;
                        StationComponent source=null;
                        foreach(var h in flows.Keys)
                        {
                            if(h==p.Key) continue;
                            int spare=ReliefSpare(h,item);
                            if(spare>best) { best=spare; source=h; }
                            if(best>=300) break;
                        }
                        if(source!=null)
                        {
                            relief=new KitParcel { For=root,Item=item,From=source.id,To=p.Key.id,
                                Source=towers[source].Serial,Target=towers[p.Key].Serial };
                            return true;
                        }
                    }
                    if(FindRelief(root,item,seen)) return true;
                }
                return false;
            }
            private bool PlanRelief()
            {
                long now=GameMain.gameTick;
                if(now<nextRelief || actor==null || actor.factory!=f || actor.package==null) return false;
                if(relief!=null && relief.Count>0)
                {
                    // Other jobs may have used the parcel while it waited in the bag.
                    // The parcel is a reserve itself. Look at the bag without it.
                    int count=relief.Count;
                    relief.Count=0;
                    int held=RemoteIndustry.Spendable(actor,relief.Item);
                    relief.Count=count;
                    if(held<count)
                    {
                        Log("kit relief parcel item="+relief.Item+" count="+count+" held="+held);
                        relief.Count=held;
                        if(held<=0) relief=null;
                    }
                }
                if(relief==null)
                {
                    if(kitNeeds.Count==0) return false;
                    while(reliefTrips.Count>0 && now-reliefTrips.Peek().Value>=216000) reliefTrips.Dequeue();
                    bool shortKit=false;
                    foreach(int id in KitShortages())
                    {
                        if(!feeds.Contains(id)) continue;
                        shortKit=true;
                        if(FindRelief(id,id,new HashSet<int>())) break;
                    }
                    if(relief==null)
                    {
                        if(shortKit)
                        {
                            Log("kit relief refused reason=no eligible load");
                            nextRelief=now+18000;
                        }
                        return false;
                    }
                }
                else if(relief.Count>0 && relief.To==0 && !owned.Any(h=>ReliefRoom(h,relief.Item,true)>0))
                {
                    // No tower takes it back. From now on it is ordinary stock.
                    Log("kit relief parcel kept item="+relief.Item+" count="+relief.Count);
                    relief=null;
                    nextRelief=now+18000;
                    return false;
                }
                name="KitRelief"; phase="relief"; start=now;
                return true;
            }
            private void RefuseRelief(string reason)
            {
                nextRelief=GameMain.gameTick+18000;
                if(relief!=null && relief.Count>0)
                {
                    relief.To=0;
                    if(relief.ReturnAfter<0) relief.ReturnAfter=-relief.ReturnAfter;
                }
                else relief=null;
                Log("kit relief refused reason="+reason);
            }
            private bool CarryRelief()
            {
                long now=GameMain.gameTick;
                var q=relief;
                if(q==null || now-start>=7200 || f==null || f.transport==null || actor==null ||
                    actor.factory!=f || actor.package==null) { End("walk expired"); return true; }
                var target=Station(q.To);
                int room=target==null || towers[target].Serial!=q.Target ? 0 : ReliefRoom(target,q.Item,false);
                if(q.Count==0)
                {
                    var source=Station(q.From);
                    if(PlayerStock.Grown(f) || room==0 || source==null || towers[source].Serial!=q.Source ||
                        !KitShortages().Contains(q.For)) { End("changed"); return true; }
                    if(!Near(source)) return true;
                    lock(source.storage)
                    {
                        int limit=q.Item==1116 ? 100 : q.Item==1123 ? 200 : q.Item==1006 ? 600 : 300;
                        int n=Math.Min(Math.Min(room,limit),Math.Min(ReliefSpare(source,q.Item),
                            ReactorFuel.Room(actor.package,LDB.items.Select(q.Item))));
                        q.Count=RemoteOreStation.TakeAvailable(source,actor,q.Item,n,ReliefSlot(source,q.Item,false));
                    }
                    if(q.Count<=0) { End("empty"); return true; }
                    reliefTrips.Enqueue(new KeyValuePair<long,long>(((long)q.For<<32)+(uint)q.Item,now));
                    FactoryStock.Changed(f);
                    return true;
                }
                if(room<=0 || PlayerStock.Grown(f))
                {
                    if(q.To!=0) Log("kit relief refused reason=target changed id="+q.To);
                    q.To=0;
                    // A negative cursor pins one return walk. On refusal advance
                    // past that tower so an unreachable stop cannot win forever.
                    target=q.ReturnAfter<0 ? Station(-q.ReturnAfter) : null;
                    if(ReliefRoom(target,q.Item,true)<=0)
                    {
                        int after=Math.Abs(q.ReturnAfter);
                        target=owned.Where(h=>ReliefRoom(h,q.Item,true)>0)
                            .OrderBy(h=>h.id<=after).ThenBy(h=>h.id).FirstOrDefault();
                        if(target==null) { End("no return slot"); return true; }
                        q.ReturnAfter=-target.id;
                    }
                }
                if(!Near(target)) return true;
                int put=0;
                lock(target.storage)
                {
                    int n=Math.Min(q.Count,Math.Min(ReliefRoom(target,q.Item,q.To==0),RemoteIndustry.Spendable(actor,q.Item)));
                    if(n>0)
                    {
                        int inc;
                        n=actor.package.TakeItem(q.Item,n,out inc);
                        if(n>0)
                        {
                            put=target.AddItem(q.Item,n,inc);
                            if(put<n) actor.package.AddItemStacked(q.Item,n-put,(int)((long)inc*(n-put)/n),out inc);
                            q.Count-=put;
                        }
                    }
                }
                if(put<=0) { q.ReturnAfter=target.id; End("delivery changed"); return true; }
                FactoryStock.Changed(f);
                Log("kit relief item="+q.Item+" from="+q.From+" to="+target.id+" count="+put+" for="+q.For+(q.To==0 ? " returned" : ""));
                if(q.Count==0)
                {
                    relief=null;
                    nextRelief=now+(q.To==0 ? 18000 : 1800);
                    End("delivered");
                }
                else q.To=0;
                return true;
            }
            private bool SharedParcel()
            {
                if(!PlayerStock.Active(f) || GameMain.gameTick<nextParcel || f.transport==null ||
                    actor==null || actor.factory!=f || actor.package==null) return false;
                nextParcel=GameMain.gameTick+1800;
                foreach(var h in owned)
                {
                    if(h==null || h.storage==null || f.transport.GetStationComponent(h.id)!=h ||
                        FactoryStock.Generation(f,h.entityId)<=0) continue;
                    foreach(var s in h.storage)
                    {
                        if(s.itemId<=0 || s.localLogic!=ELogisticStorage.Demand || s.count*5>=s.max || PrivateItem(h,s.itemId) ||
                            s.localOrder>0 || s.remoteOrder>0) continue;
                        if(s.itemId==1007 && (Supply(1007)>0 || PlayerStock.Offered(f,1007) || PlayerStock.Options(f,1007).Any(e=>OpenTap(e.Entity)))) continue;
                        int source=PlayerStock.Pickup(f,s.itemId);
                        if(source<=0 || SurfaceWalk.UnreachableDepot(f,source) ||
                            ReactorFuel.Room(actor.package,LDB.items.Select(s.itemId))<=0) continue;
                        name="공동 자재"; phase="수거"; start=GameMain.gameTick; dock=h;
                        items=new[]{s.itemId,source,0};
                        return true;
                    }
                }
                return false;
            }

            private bool MoveParcel()
            {
                if(GameMain.gameTick-start>3600 || f==null || f.transport==null || actor==null || actor.factory!=f ||
                    actor.package==null || dock==null || dock.storage==null || items==null || items.Length!=3 ||
                    !owned.Contains(dock) || f.transport.GetStationComponent(dock.id)!=dock ||
                    FactoryStock.Generation(f,dock.entityId)<=0)
                { End("parcel cancelled"); return true; }
                int item=items[0],source=items[1];
                var slot=dock.storage.FirstOrDefault(s=>s.itemId==item && s.localLogic==ELogisticStorage.Demand);
                int room=slot.max-slot.count-Math.Max(0,slot.localOrder)-Math.Max(0,slot.remoteOrder);
                if(room<=0 || PrivateItem(dock,item)) { End("parcel covered"); return true; }
                if(phase=="수거")
                {
                    room=Math.Min(room,ReactorFuel.Room(actor.package,LDB.items.Select(item)));
                    if(room<=0 || !PlayerStock.Allowed(f,source,item) || FactoryStock.Generation(f,source)>0)
                    { End("source changed"); return true; }
                    var pos=f.entityPool[source].pos;
                    if((pos-actor.position).sqrMagnitude>64)
                    {
                        route=SurfaceWalk.BeginApproach(actor,pos,5,8);
                        return true;
                    }
                    int before=actor.package.GetItemCount(item);
                    var box=MallStock.In(f).FirstOrDefault(b=>b.Item==item && b.Entity==source && b.Locker==null);
                    if(box!=null) MallStock.Take(actor,box,room);
                    else
                    {
                        var tail=FactoryStock.In(f).FirstOrDefault(o=>o.ItemId==item && o.EntityId==source &&
                            o.SelfFed && !o.Finite && FactoryStock.PickupLoad(f,source)==0);
                        if(tail!=null && FactoryStock.Available(f,tail)) tail.Pickup(actor,f,room);
                    }
                    items[2]=actor.package.GetItemCount(item)-before;
                    if(items[2]<=0) { End("parcel empty"); return true; }
                    phase="운반";
                }
                if(!Near(dock)) return true;
                int inc;
                int n=Math.Min(items[2],Math.Min(room,RemoteIndustry.Spendable(actor,item)));
                if(n>0)
                {
                    n=actor.package.TakeItem(item,n,out inc);
                    if(n>0 && dock.AddItem(item,n,inc)==0)
                    {
                        actor.package.AddItemStacked(item,n,inc,out inc);
                        n=0;
                    }
                }
                nextParcel=GameMain.gameTick+1800;
                End("parcel "+item+" x"+n);
                return true;
            }
        }
    }

    internal sealed partial class AutoBuilder
    {
        internal bool TradeActive { get { return !disposed && !Complete; } }
        private Dictionary<int,long> stowBill;
        private long stowTick;
        internal int StowReserve(int item)
        {
            long due;
            return stowTick==GameMain.gameTick && stowBill!=null && stowBill.TryGetValue(item,out due)
                ? Math.Max(TradeReserve(item),(int)Math.Min(int.MaxValue,due)) : TradeReserve(item);
        }
        internal int TradeReserve(int item)
        {
            int count=0;
            if(bill!=null) bill.TryGetValue(item,out count);
            if(bulkBill!=null)
            {
                int cargo;
                if(bulkBill.TryGetValue(item,out cargo)) count=Math.Max(count,cargo);
            }
            return Math.Max(PaymentRequired(item,count),FuelBill(item));
        }

        // An in-flight export is not in the ordinary surveyed source list.
        internal void ResumeEnd(PlayerStock.End end)
        {
            sources=new[]{end.Outlet()};
        }
        // An active bench has already taken its inputs. Resume that lot before
        // repricing the bill. Recheck the paid machines and their connections.
        internal void SaveWishLot(BlockRecord work)
        {
            if(craftLot==null) return;
            var lot=work.Add("wishLot",craftLot.Machines);
            lot.Bytes=FactoryStock.Proof(factory,lot.I);
            lot.Add("batch",craftLot.Recipe,craftLot.Item,craftLot.Goal,craftLot.Done).T=new[]{craftLot.Moved,craftLot.Mark};
        }
        internal void LoadWishLot(BlockRecord lot)
        {
            if(lot==null || lot.I.Length==0 || factory.entityConnPool==null || !FactoryStock.ValidProof(factory,lot)) return;
            var batch=lot.Get("batch");
            if(batch==null || batch.I.Length!=4 || batch.T.Length!=2 || lot.I.Any(id=>id<=0 ||
                id>=factory.entityConnPool.Length/16 || !Loose(factory,id))) return;
            craftLot=new CraftLot { Machines=lot.I,Recipe=batch.I[0],Item=batch.I[1],Goal=batch.I[2],Done=batch.I[3],
                Moved=batch.T[0],Mark=batch.T[1] };
            PlanetaryFreight.BlockWorks.Log("wish resume bench item="+craftLot.Item+" done="+craftLot.Done);
        }
        private bool NetworkKit { get { return BlockKit!=null && BlockKit.BuyingKit; } }
        private readonly Queue<int> kitCircuit=new Queue<int>();
        private StationComponent kitDestination;

        // Price one nearest-neighbour circuit, keeping item IDs rather than
        // reservations. Recheck the current bill and the live dock on arrival.
        private bool RouteKit(FabricationPlan.Work[] plan,long tick,int forging)
        {
            if(!NetworkKit || walk!=null || player!=AutomationActor.Current ||
                !AutomationActor.IsCompanion || player.factory!=factory) return false;
            var want=new Dictionary<int,int>();
            foreach(var w in plan)
            {
                if(w.Recipe!=null || w.Item==forging || w.Units<=0) continue;
                int room=StudyCargo.ParcelRoom(player,LDB.items.Select(w.Item));
                int units=Math.Min(w.Units,room);
                if(units<=0 || forging!=0 && !FitsDuringCraft(w.Item,units)) continue;
                want[w.Item]=units;
            }
            if(want.Count==0) return false;
            if(kitDestination!=null)
            {
                var dock=kitDestination;
                kitDestination=null;
                if(forging==0 && BlockKit.LoadKit(dock,want,true)) return true;
            }
            bool planned=false;
            while(true)
            {
                if(kitCircuit.Count==0)
                {
                    if(planned) return false;
                    planned=true;
                    var remaining=new Dictionary<int,int>(want);
                    UnityEngine.Vector3 start=player.position;
                    while(remaining.Count>0)
                    {
                        int best=0;
                        float distance=float.MaxValue;
                        UnityEngine.Vector3 point=start;
                        foreach(var entry in remaining)
                        {
                            var supplier=BlockKit.KitStop(entry.Key,entry.Value,start);
                            if(supplier==null || PickupBlocked(supplier.entityId,tick)) continue;
                            var pos=factory.entityPool[supplier.entityId].pos;
                            float d=(pos-start).sqrMagnitude;
                            if(d>=distance) continue;
                            best=entry.Key;
                            point=pos;
                            distance=d;
                        }
                        if(best==0) break;
                        kitCircuit.Enqueue(best);
                        remaining.Remove(best);
                        start=point;
                    }
                    if(kitCircuit.Count==0) return false;
                }
                int item=kitCircuit.Dequeue(),due;
                if(!want.TryGetValue(item,out due)) continue;
                var h=BlockKit.KitStop(item,due,player.position);
                if(h==null || PickupBlocked(h.entityId,tick)) continue;
                var e=factory.entityPool[h.entityId];
                float reach=Math.Min(22,player.mecha.buildArea-2);
                if(reach<=0) return false;
                if((player.position-e.pos).sqrMagnitude<=reach*reach)
                {
                    if(forging==0) return BlockKit.LoadKit(h,want,true);
                    return LoadDuringCraft(h,item,due);
                }
                if(forging!=0)
                    craftPickup=new CraftPickup{Item=item,Count=due,Entity=h.entityId,Dock=h,
                        Target=player.package.GetItemCount(item)+due};
                kitDestination=h;
                walk=SurfaceWalk.BeginApproach(player,e.pos,
                    StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),reach);
                walkingToOutput=h.entityId;
                Status=summary+" · station "+LayoutPlanner.ItemName(item);
                return true;
            }
        }

        private int KitBoxLot(MallStock.Box box,int wanted)
        {
            if(NetworkKit && BlockKit.ShoppingWish) return Math.Min(wanted,BlockKit.WishRoom(box.Item));
            if(!NetworkKit || box.Exports!=0 || box.Locker!=null) return wanted;
            int id=box.Item;
            if(id!=2001 && id!=2011 && id!=2012 && id!=2103 && id!=2308) return wanted;
            int extra=Math.Min(BlockKit.SpareRoom(id),BlockKit.Target(id)-RemoteIndustry.Spendable(player,id));
            return Math.Max(wanted,Math.Min(extra,box.PickupCount(factory)/2));
        }

        private sealed class CraftPickup
        {
            internal int Item,Count,Entity,Target;
            internal MallStock.Box Box;
            internal MachineStock Maker;
            internal StationComponent Dock;
        }
        private CraftPickup craftPickup;

        // A physical pickup only. Count no machine as a recurring feed.
        // Preserve sorter capacity and working stock, including the entire
        // normal output of an active reader line.
        private static bool KitMaterial(int item)
        {
            return item==1116 || item==1123 || item==1124 || item==1103 || item==1105 ||
                item==1106 || item==1107 || item==1203 || item==1204 || item==1205 || item==1206 || item==1303;
        }

        internal static int KitSurplus(int item,int held,int batch,int outbound,bool dedicated)
        {
            if (batch<=0 || held<=0 || outbound<0) return 0;
            bool chemical=item==1116 || item==1123 || item==1124;
            if (!KitMaterial(item)) return 0;
            long floor=Math.Max(2L*batch,2L*outbound);
            if (dedicated) floor=Math.Max(floor,held/2);
            int threshold=chemical ? 8 : item==1103 || item==1105 || item==1106 ? 16 : 3;
            return held<Math.Max(2L*batch,threshold) ? 0 : (int)Math.Max(0,held-floor);
        }

        internal static int LaunchSurplus(int item,int held,int batch,int outbound,bool running)
        {
            if (running || batch<=0 || held<=0 || outbound<0 ||
                item!=1305 && item!=1209 && item!=1127 && item!=1304 &&
                item!=1126 && item!=1501 && item!=1502 && item!=1802 && item!=1121) return 0;
            long reserve=Math.Max((held+1L)/2,2L*Math.Max(batch,outbound));
            return (int)Math.Max(0,held-reserve);
        }

        private long kitWait,kitOpened;
        private int enRouteMaker,enRouteItem;
        private long enRouteSince;
        private bool OpeningExport(Dictionary<int,int> required)
        {
            var owner=RemoteIndustry.Current;
            return ExpeditionEquipment && !CommissioningPower && Phase==null && owner!=null && owner.Scaling &&
                owner.Campaign.Local(factory) && owner.Campaign.Controller!=null &&
                owner.Campaign.Controller.CampaignStudy(history.currentTech) && history.TechUnlocked(1605) &&
                !history.TechUnlocked(1312) && !owner.HasDock(factory.planet) &&
                required.ContainsKey(StationSupply.StationItem) && required.ContainsKey(StationSupply.ShipItem);
        }

        // One filtered, metered export on an owned matrix line. Release only
        // measured growth above its peak draw and the installation ledger.
        internal static int ComponentParcel(int item,int held,int capacity,int floor,double draw,long reserved)
        {
            if (item!=1202 && item!=1201 && item!=1301 || held>capacity || capacity<=0 ||
                floor<0 || !(draw>0) || draw>=capacity || reserved<0 || reserved>=held) return 0;
            long keep=Math.Max(Math.Max(floor,(long)Math.Ceiling(draw*2)),(capacity*2L+2)/3);
            return (int)Math.Max(0,held-keep-reserved);
        }

        private int ComponentStock(MallStock.Box box)
        {
            if(!PlayerStock.Allowed(factory,box.Entity,box.Item)) return 0;
            int held,capacity;
            if (box.Item==1201 && box.Locker==null && FactoryStock.Generation(factory,box.Entity)>0 &&
                !MatrixBuffers.Reserved(factory,box.Entity) && !FactoryStock.MatrixPart(factory,box.Entity))
                return Math.Max(0,box.PickupCount(factory));
            if (box.Exports!=1 || box.UnfilteredExport || !box.Supplied || box.Locker!=null ||
                !FactoryStock.MatrixPart(factory,box.Entity) || FactoryStock.BoxRate(factory,box.Entity)<=0 ||
                !box.ProductCapacity(box.Find(factory),LDB.items.Select(box.Item).StackSize,out held,out capacity)) return 0;
            var sys=factory.factorySystem;
            int arms=0;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if (a.id!=i || a.pickTarget!=box.Entity && a.insertTarget!=box.Entity) continue;
                if (a.bidirectional || a.filter!=box.Item || FactoryStock.Generation(factory,a.entityId)<=0 ||
                    FactoryStock.Generation(factory,a.pickTarget)<=0 || FactoryStock.Generation(factory,a.insertTarget)<=0) return 0;
                if (a.pickTarget==box.Entity) arms++;
            }
            return arms==1 ? ComponentParcel(box.Item,held,capacity,box.Protected,box.ReservedExport,
                FactoryStock.InstallationNeeds(factory).Due(box.Item)) : 0;
        }

        private bool ComponentRoute(FabricationPlan.Work[] work,long tick)
        {
            var owner=RemoteIndustry.Current;
            if (!AutomationActor.IsCompanion || player!=AutomationActor.Current || player.factory!=factory ||
                owner==null || !owner.Scaling || owner.Campaign==null || !owner.Campaign.Local(factory) ||
                owner.Campaign.Controller==null || !owner.Campaign.Controller.CampaignStudy(history.currentTech) ||
                owner.GreenReceipt>0 || !history.TechUnlocked(1604) || expansionBudget!=null || relayDestination!=null ||
                researchOnly || walk!=null || player.currentOrder!=null || player.mecha.forge.tasks.Count!=0) return false;
            bool pack=history.TechUnlocked(1605) && !history.TechUnlocked(1312) && ExpeditionEquipment;
            var lots=work.Where(w=>(w.Recipe!=null && w.Recipe.Handcraft || pack && w.Recipe==null && w.Item==1201) &&
                (w.Item==1202 || w.Item==1201 || w.Item==1301)).GroupBy(w=>w.Item).ToDictionary(g=>g.Key,g=>g.Sum(w=>w.Units));
            if (lots.Count==0) return false;
            var stops=MallStock.In(factory).Where(box=>lots.ContainsKey(box.Item) && !PickupBlocked(box.Entity,tick) &&
                !SurfaceWalk.UnreachableDepot(factory,box.Entity)).Select(box=>new { Box=box, Available=ComponentStock(box),
                    At=factory.entityPool[box.Entity].pos }).Where(x=>x.Available>=12).ToArray();
            // Compare two-stop walks with separate trips for the same
            // work order. Reprice the next stop after the actual transfer.
            var route=stops.OrderBy(x=>(x.At-player.position).sqrMagnitude).ToArray();
            if (pack && stops.Length>1 && StudyCargo.FreeSlots(player.package)>5)
            {
                var pairs=from a in stops from b in stops
                    where a.Box.Item!=b.Box.Item
                    let first=Math.Min(lots[a.Box.Item],a.Available)
                    let second=Math.Min(lots[b.Box.Item],b.Available)
                    where first>=12 && second>=12 && StudyCargo.Fits(player,new Dictionary<int,int> {
                        {a.Box.Item,first+player.package.GetItemCount(a.Box.Item)},
                        {b.Box.Item,second+player.package.GetItemCount(b.Box.Item)}})
                    let here=(a.At-player.position).magnitude
                    let there=(b.At-player.position).magnitude
                    let via=(a.At-b.At).magnitude
                    select new { A=a,B=b,Gain=there+here-via,Distance=here+via };
                var best=pairs.Where(p=>p.Gain>0).OrderBy(p=>p.Distance).FirstOrDefault();
                if (best!=null) route=new[]{best.A,best.B}.Concat(route.Where(r=>r!=best.A && r!=best.B)).ToArray();
            }
            foreach (var stop in route)
            {
                var box=stop.Box;
                int n=Math.Min(lots[box.Item],Math.Min(stop.Available,StudyCargo.ParcelRoom(player,LDB.items.Select(box.Item))));
                var make=LDB.items.Select(box.Item).maincraft;
                if (n<=0 || make==null || !history.RecipeUnlocked(make.ID) ||
                    StudyCargo.FreeSlots(player.package)<=3 && n>ReactorFuel.Room(player.package,LDB.items.Select(box.Item))%LDB.items.Select(box.Item).StackSize) continue;
                if ((stop.At-player.position).sqrMagnitude>64)
                {
                    double cost=60*Math.Max(0,(stop.At-player.position).magnitude-8)/CompanionTransit.WalkSpeed(player);
                    if (cost>=(double)make.TimeSpend*n/(make.ResultCounts[0]*Math.Max(.1f,player.mecha.replicateSpeed))) continue;
                    SurfaceWalkMap.Path path;
                    if (!PollCargoPath(stop.At,5,tick,out path)) return true;
                    if (path==null) { ParkPickup(box.Entity,tick); continue; }
                    walk=new SurfaceWalk(player,path,stop.At,5,8);
                    walkingToBox=box.Entity;
                    Status=summary+" \u00b7 "+LayoutPlanner.ItemName(box.Item)+" \uc790\uc7ac \uc218\uac70";
                    return true;
                }
                FactoryStock.Changed(factory);
                var live=MallStock.In(factory).FirstOrDefault(b=>b.Entity==box.Entity && b.Storage==box.Storage && b.Item==box.Item);
                if (live==null) continue;
                int moved=MallStock.Transfer(live.Find(factory),player.package,box.Item,Math.Min(n,ComponentStock(live)));
                if (moved<=0) continue;
                FactoryStock.Collected(factory,live.Find(factory),box.Item,moved);
                UnityEngine.Debug.Log("DSP Layout Planner site search: component pickup tick="+tick+" item="+box.Item+
                    " box="+box.Entity+" paid="+moved+" speed="+player.mecha.replicateSpeed);
                return true;
            }
            return false;
        }

        private bool KitStock(long tick,int item,int due)
        {
            return KitStock(tick,item,due,false);
        }

        private bool KitStock(long tick,int item,int due,bool opening)
        {
            if(NetworkKit && BlockKit.Stock(item)!=null) return false;
            if (due<1 || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                player.factory!=factory || RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling ||
                !opening && !history.TechUnlocked(1606) || RemoteIndustry.Current.Campaign==null ||
                !RemoteIndustry.Current.Campaign.Local(factory)) return false;
            var sys=factory.factorySystem;
            var type=LDB.items.Select(item);
            int room=ReactorFuel.Room(player.package,type);
            bool launch=LaunchMaterials && DysonResearch.StressShift(tick,history.currentTech);
            bool recurring=launch && RemoteIndustry.Current.ScalingSupply;
            // A moving sorter may remove the quoted surplus during the
            // walk. Do not bounce indefinitely between two such machines.
            if (recurring && enRouteMaker!=0 && enRouteItem==item && tick-enRouteSince>=3600)
            {
                if (FactoryStock.Generation(factory,enRouteMaker)>0) ParkPickup(enRouteMaker,tick);
                enRouteMaker=0;
                return false;
            }
            if (room<=0 || !KitMaterial(item) && !launch) return false;
            float best=float.PositiveInfinity;
            int entity=0,count=0;
            bool making=false;
            for (int a=1;a<sys.assemblerCursor;a++)
            {
                var m=sys.assemblerPool[a];
                if (m.id!=a || m.recipeId<=0 || m.recipeExecuteData==null || m.produced==null ||
                    m.produced.Length!=1 || m.recipeExecuteData.products.Length!=1 ||
                    m.recipeExecuteData.products[0]!=item || FactoryStock.Generation(factory,m.entityId)<=0 ||
                    factory.entityPool[m.entityId].assemblerId!=a || PickupBlocked(m.entityId,tick)) continue;
                if (MotorReserved(factory,m.entityId) || item==1802 && !FactoryStock.RodSource(factory,m.entityId,false)) continue;
                int batch=m.recipeExecuteData.productCounts[0],arms=0;
                if (m.replicating && item==1124) making=true;
                if (m.produced[0]<2*batch) continue;
                for (int k=1;k<sys.inserterCursor;k++)
                {
                    var arm=sys.inserterPool[k];
                    if (arm.id!=k || arm.pickTarget!=m.entityId && (!arm.bidirectional || arm.insertTarget!=m.entityId)) continue;
                    if (FactoryStock.Generation(factory,arm.entityId)<=0) { arms=-1; break; }
                    arms+=Math.Max(1,(int)arm.stackInput);
                }
                int take=Math.Min(Math.Min(due,room),KitSurplus(item,m.produced[0],batch,arms,
                    MatrixBuffers.Reserved(factory,m.entityId)));
                if (launch && take==0)
                    take=Math.Min(Math.Min(due,room),LaunchSurplus(item,m.produced[0],batch,arms,m.replicating));
                if (take<=0) continue;
                float range=(factory.entityPool[m.entityId].pos-player.position).magnitude;
                if (range>8 && take<Math.Min(frameParcel ? 12 : 4,due)) continue;
                if (opening && (take<1 || batch<=0 || LDB.recipes.Select(m.recipeId)==null ||
                    MatrixBuffers.Reserved(factory,m.entityId) ||
                    Math.Max(0,range-8)*60/CompanionTransit.WalkSpeed(player)>=
                    (long)LDB.recipes.Select(m.recipeId).TimeSpend*take/batch)) continue;
                float score=Math.Max(0,range-8)/take;
                if (score>=best) continue;
                entity=m.entityId;
                count=take;
                best=score;
            }
            if (entity==0)
            {
                if (frameParcel || !making || item!=1124) return false;
                if (kitWait==0) kitWait=tick+7200;
                if (tick>=kitWait) return false;
                WaitStock(item,tick);
                nextTick=tick+60;
                Status=summary+" · "+LayoutPlanner.ItemName(item)+" 기존 설비 생산 대기";
                return true;
            }
            var maker=factory.entityPool[entity];
            if ((maker.pos-player.position).sqrMagnitude>64)
            {
                SurfaceWalkMap.Path path;
                if (!PollCargoPath(maker.pos,5,tick,out path)) return true;
                if (path==null) { ParkPickup(entity,tick); return false; }
                if (recurring && (enRouteMaker==0 || enRouteItem!=item))
                {
                    enRouteMaker=entity;
                    enRouteItem=item;
                    enRouteSince=tick;
                }
                walk=new SurfaceWalk(player,path,maker.pos,5,8);
                walkingToOutput=entity;
                Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 잉여분 수거 이동";
                return true;
            }
            int moved=SurfaceOutlet.PickFinished(player,factory,maker,item,type,count);
            if (moved==0) return false;
            kitWait=0;
            enRouteMaker=0;
            pickupProgress.Reset();
            UnityEngine.Debug.Log("DSP Layout Planner site search: kit surplus tick="+tick+
                " item="+item+" maker="+entity+" moved="+moved+" needed="+due);
            return true;
        }

        internal bool LaunchMaterials;
        private long lensDeadline, gasDeadline, lastLens;
        internal bool WaitingForLens
        {
            get { return LaunchMaterials && lensDeadline>0 && lastLens>0 &&
                GameMain.gameTick-lastLens>=18000 && CanPauseForDelivery && !HasCommittedConstruction; }
        }
        internal void ResumeLens(long paused)
        {
            if (lensDeadline>0) lensDeadline+=Math.Max(0,GameMain.gameTick-paused);
            lastLens=GameMain.gameTick;
        }

        internal static int LaunchParcel(int item,int due,int available,int room)
        {
            if (due<=0 || available<=0 || room<=0) return 0;
            int cap=item==1121 ? 40 : item==1209 ? 20 : item==1305 ? 10 : 0;
            return Math.Min(Math.Min(available,room),Math.Min(due,cap));
        }

        // Restrict the refill to the original filtered path. An added tap
        // or a changed destination requires a fresh production order.
        // Follow a private, unsplit output lane backwards. A second writer,
        // reader or foreign belt makes this ineligible for fuel service.
        private static int RodLane(PlanetFactory f,int tap,int sink,out int outlet)
        {
            outlet=0;
            int path=StudySurplus.PathId(f,tap);
            var traffic=f.cargoTraffic;
            if (path<=0 || path>=traffic.pathCursor) return 0;
            var lane=traffic.GetCargoPath(path);
            if (lane==null || lane.belts.Count==0 || lane.outputPath!=null || lane.closed) return 0;
            foreach (int id in lane.belts)
            {
                if (id<=0 || id>=traffic.beltCursor) return 0;
                var b=traffic.beltPool[id];
                if (b.id!=id || b.leftInputId!=0 || b.rightInputId!=0 ||
                    StudySurplus.PathId(f,b.entityId)!=path || !FactoryStock.PowerRods(f,b.entityId)) return 0;
            }
            var sys=f.factorySystem;
            int source=0;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if (a.id!=i || a.entityId==sink) continue;
                if (StudySurplus.PathId(f,a.pickTarget)==path) return 0;
                if (StudySurplus.PathId(f,a.insertTarget)!=path) continue;
                if (source!=0 || a.filter!=1802 || a.bidirectional ||
                    !FactoryStock.PowerRods(f,a.entityId) || !FactoryStock.PowerRods(f,a.pickTarget)) return 0;
                source=a.pickTarget;
                outlet=a.insertTarget;
            }
            return source;
        }

        internal static int RodMaker(PlanetFactory f,int store)
        {
            if (!FactoryStock.PowerRods(f,store)) return 0;
            var sys=f.factorySystem;
            int maker=0,outlet=store;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if (a.id!=i || a.insertTarget!=store) continue;
                if (a.bidirectional || a.filter!=1802 || !FactoryStock.PowerRods(f,a.entityId) ||
                    !FactoryStock.PowerRods(f,a.pickTarget) || maker!=0) return 0;
                maker=a.pickTarget;
                if (f.entityPool[maker].beltId>0)
                {
                    maker=RodLane(f,maker,a.entityId,out outlet);
                    if (maker==0) return 0;
                }
            }
            if (maker==0) return 0;
            int k=f.entityPool[maker].assemblerId;
            if (k<=0 || k>=sys.assemblerCursor || sys.assemblerPool[k].id!=k ||
                sys.assemblerPool[k].entityId!=maker || sys.assemblerPool[k].recipeId!=41) return 0;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if (a.id==i && (a.pickTarget==maker && a.insertTarget!=outlet ||
                    a.bidirectional && a.insertTarget==maker)) return 0;
            }
            return maker;
        }

        private bool DeliverRodInputs(long tick)
        {
            int maker=RodMaker(factory,RodStore);
            if (maker==0 || !Scoped || !FuelConstruction || !AutomationActor.IsCompanion ||
                player!=AutomationActor.Current || player.factory!=factory || !Phase.Local(factory) ||
                FactoryStock.Generation(factory,RodStore)!=RodStoreKey ||
                FactoryStock.Generation(factory,maker)!=RodMachineKey)
                throw new ProductionSiteUnavailable("핵융합 연료 생산기 연결 변경");
            var pos=factory.entityPool[maker].pos;
            if ((player.position-pos).sqrMagnitude>64)
            {
                walk=SurfaceWalk.BeginApproach(player,pos,4f,8f);
                return false;
            }
            var m=factory.factorySystem.assemblerPool[factory.entityPool[maker].assemblerId];
            var req=m.recipeExecuteData;
            var due=FactoryExpansion.OpeningBill(LDB.recipes.Select(41),2);
            if (due==null || req==null || req.requires==null || m.served==null ||
                req.requires.Length!=m.served.Length || req.requires.Any(id=>!due.ContainsKey(id)) ||
                !WithinSelectRange(player,maker) || factory.entityNeeds==null || maker>=factory.entityNeeds.Length ||
                factory.entityNeeds[maker]==null || m.incServed==null || m.incServed.Length!=m.served.Length ||
                due.Any(x=>RemoteIndustry.Spendable(player,x.Key)<x.Value))
                throw new ProductionSiteUnavailable("핵융합 연료 투입 재료 재확인");
            // Check the entire two-cycle bill before paying the first ingredient.
            for(int i=0;i<req.requires.Length;i++)
            {
                int part=req.requires[i],n=due[part]-m.served[i];
                if(n>0 && (n>ResearchSupply.DeliveryBatch || n>ManualRoom(factory,maker,part)))
                    throw new ProductionSiteUnavailable("핵융합 연료 투입 여유 확인");
            }
            for (int i=0;i<req.requires.Length;i++)
            {
                int part=req.requires[i],old=m.served[i],amount=Math.Max(0,due[part]-old);
                if (amount==0) continue;
                CargoReceipt receipt;
                int paid=InsertCarriedCargoWithReceipt(player,maker,part,amount,out receipt);
                if (!receipt.Balanced || m.served[i]-old!=paid || paid!=amount)
                    throw new ProductionSiteUnavailable("핵융합 연료 투입 여유 확인");
                UnityEngine.Debug.Log("DSP Layout Planner site search: rod input tick="+tick+" maker="+maker+
                    " item="+part+" units="+paid+" balanced="+receipt.Balanced);
            }
            RodStore=0;
            return true;
        }

        // StudyImport quotes only surplus. PickupImport rechecks the slot.
        private bool LaunchFuel(long tick,int due)
        {
            const int gas=1121;
            var industry=RemoteIndustry.Current;
            int room=StudyCargo.CampaignRoom(player,LDB.items.Select(gas));
            if (room<=0 || due<=0 || industry.GreenReceipt<=0) return false;
            int stock;
            var hub=industry.StudyImport(planet,gas,out stock);
            if (!FuelConstruction && industry.Workload!=null && FactoryStock.FusionCount(factory)>0)
                stock=Math.Max(0,stock-(int)Math.Ceiling(industry.Workload.PlantRods*20));
            int count=LaunchParcel(gas,due,stock,room);
            if (hub!=null && count>0)
            {
                if (!ApproachStudyPort(hub,gas)) return true;
                int moved=industry.PickupImport(planet,hub,gas,count);
                if (moved<=0) return false;
                UnityEngine.Debug.Log("DSP Layout Planner site search: launch import tick="+tick+
                    " gid="+hub.gid+" item="+gas+" units="+moved);
                return true;
            }
            if (gasDeadline==0) gasDeadline=tick+72000;
            if (tick>=gasDeadline) return false;
            nextTick=tick+60;
            Status=summary+" / "+LayoutPlanner.ItemName(gas);
            return true;
        }

        // A single silo may buy a small part of our own lens output. Collect
        // the actual cargo where the sorter drops it. No belt is disconnected,
        // no input is removed from a lab and no recurring capacity is booked.
        private bool CollectSiloLenses(long tick,int due)
        {
            return CollectBandPart(tick,1209,due);
        }

        private bool CollectBandPart(long tick,int part,int due)
        {
            int room=StudyCargo.CampaignRoom(player,LDB.items.Select(part));
            if (room<1 || due<1 || due>20 || lensDeadline>0 && tick>=lensDeadline) return false;
            int sourceRecipe=part==1305 ? 52 : 101;
            var sys=factory.factorySystem;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if (a.id!=i || a.bidirectional || a.filter!=0 && a.filter!=part ||
                    !FactoryStock.MatrixPart(factory,a.pickTarget)) continue;
                var machine=factory.entityPool[a.pickTarget];
                if (machine.assemblerId<=0 || sys.assemblerPool[machine.assemblerId].recipeId!=sourceRecipe ||
                    FactoryStock.Generation(factory,a.entityId)<=0 ||
                    FactoryStock.Generation(factory,a.insertTarget)<=0 || PickupBlocked(a.insertTarget,tick)) continue;
                var b=factory.entityPool[a.insertTarget];
                if (b.beltId<=0 || b.beltId>=factory.cargoTraffic.beltCursor) continue;
                var lane=factory.cargoTraffic.beltPool[b.beltId];
                if (lane.id!=b.beltId || lane.entityId!=b.id ||
                    lane.leftInputId!=0 || lane.rightInputId!=0) continue;
                var traffic=factory.cargoTraffic;
                var upstream=lane;
                for (int j=0;j<64 && upstream.backInputId>0 && upstream.backInputId<traffic.beltCursor;j++)
                {
                    int id=upstream.backInputId;
                    var prior=traffic.beltPool[id];
                    if (prior.id!=id || prior.outputId!=upstream.id || prior.leftInputId!=0 ||
                        prior.rightInputId!=0 || FactoryStock.Generation(factory,prior.entityId)<=0) break;
                    upstream=prior;
                }
                if (upstream.backInputId!=0) continue;
                // Observe two adjacent paid tiles so fast belts cannot cross
                // the entire pickup span between worker updates.
                if (lane.outputId>0 && lane.outputId<traffic.beltCursor)
                {
                    var after=traffic.beltPool[lane.outputId];
                    if (after.id==lane.outputId && after.backInputId==lane.id &&
                        after.segPathId==lane.segPathId && after.leftInputId==0 && after.rightInputId==0 &&
                        FactoryStock.Generation(factory,after.entityId)>0)
                        b=factory.entityPool[after.entityId];
                }
                if (lensDeadline==0) { lensDeadline=tick+324000; lastLens=tick; }
                if ((b.pos-player.position).sqrMagnitude>64)
                {
                    SurfaceWalkMap.Path path;
                    if (!PollCargoPath(b.pos,5,tick,out path)) return true;
                    if (path==null) { ParkPickup(b.id,tick); continue; }
                    walk=new SurfaceWalk(player,path,b.pos,5,8);
                    walkingToOutput=b.id;
                    return true;
                }
                var output=new SurfaceOutlet(b.id,part,b.protoId,b.pos,0,new int[0],true);
                int capacity;
                long transit;
                int held=output.Buffered(player,factory,out capacity,out transit);
                int count=LaunchParcel(part,due,held,room);
                if (count>0)
                {
                    int before=player.package.GetItemCount(part);
                    output.Pickup(player,factory,count);
                    int received=player.package.GetItemCount(part)-before;
                    if (received>0) lastLens=tick;
                    if (received>0) UnityEngine.Debug.Log("DSP Layout Planner site search: launch "+(part==1305 ? "chip" : "lens")+" tick="+tick+
                        " source="+b.id+" units="+received+" due="+due);
                }
                nextTick=tick+2;
                Status=summary+" / "+LayoutPlanner.ItemName(part);
                return true;
            }
            return false;
        }

        // A single physical errand, with no synthetic order or reserved
        // stock. Requote the collider against the real bag after each trip.
        private bool frameParcel;
        internal bool FetchFrame(long tick,long until)
        {
            if (walk!=null)
            {
                // This pickup shares the parked job's fixed one-minute window.
                roadFuel.Visit(player,this,null,tick,ref walk,false);
                try { if (walk.Advance(tick)) return true; }
                catch (ProductionSiteUnavailable) { ParkPickup(walkingToOutput,tick); }
                walk.Dispose();
                walk=null;
                walkingToOutput=0;
            }
            if (tick>=until || !Scoped || Phase.Controller==null || !Phase.Controller.CampaignStudy(history.currentTech) ||
                !CanStartSurfaceOrder(player) || player.mecha.forge.tasks.Count!=0 ||
                StudyCargo.FreeSlots(player.package)<7 || RemoteIndustry.Spendable(player,2310)>0) return false;
            int due=FrameTubes(RemoteIndustry.Spendable(player,1125),RemoteIndustry.Spendable(player,1124));
            if (due<=0 || StudyCargo.ParcelRoom(player,LDB.items.Select(1124))<due) return false;
            frameParcel=true;
            int before=player.package.GetItemCount(1124);
            try
            {
                if (!KitStock(tick,1124,due)) return false;
                int moved=player.package.GetItemCount(1124)-before;
                if (moved>0)
                    UnityEngine.Debug.Log("DSP Layout Planner site search: async parcel tick="+tick+
                        " item=1124 delta="+moved+" remaining="+(due-moved));
                return moved==0;
            }
            finally { frameParcel=false; }
        }

        internal static int FrameTubes(int frames,int tubes)
        {
            return Math.Max(0,4*(20-Math.Min(20,Math.Max(0,frames)))-Math.Max(0,tubes));
        }

        private bool ColliderBill(FabricationPlan.Work[] work,long tick)
        {
            if (!ExpeditionEquipment || !history.TechUnlocked(1606)) return false;
            bool collider=GravityRouting && work.Any(w=>w.Item==2310);
            // A staged thruster can present just its alloy bill. Allow its
            // ordinary live surplus check before ordering a new refinery.
            bool alloy=CommissioningPower && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.GreenReceipt>0 && DysonResearch.StressShift(tick,history.currentTech) &&
                work.Any(w=>w.Item==1107);
            if (!collider && !alloy && !LaunchMaterials && !work.Any(w=>w.Item==ItemProto.stationCollectorId ||
                w.Item==StationSupply.StationItem || w.Item==StationSupply.ShipItem ||
                w.Item==1406 || w.Item==1205)) return false;
            if (collider && kitOpened==0)
            {
                kitOpened=tick;
                UnityEngine.Debug.Log("DSP Layout Planner site search: collider order tick="+tick+" row="+recipe.ID);
            }
            foreach (var w in work.Reverse())
                if (KitStock(tick,w.Item,w.Units))
                {
                    if (parkedItem==w.Item && walk==null && nextTick==tick+60 && collider)
                    {
                        // Visit another paid supplier while the nanotube
                        // plant runs. Never remove w from the parent's bill.
                        foreach (var peer in work.Reverse())
                            if (peer.Item!=w.Item && KitMaterial(peer.Item) &&
                                KitStock(tick,peer.Item,peer.Units))
                            {
                                nextTick=tick+6;
                                break;
                            }
                    }
                    return true;
                }
            if (LaunchMaterials && AutomationActor.IsCompanion && player==AutomationActor.Current &&
                player.factory==factory && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                RemoteIndustry.Current.Campaign!=null && RemoteIndustry.Current.Campaign.Local(factory) &&
                DysonResearch.StressShift(tick,history.currentTech) && history.techQueueLength==1)
            {
                // A finite launch bill can use actual chips already made on the
                // owned Green belt. Prevent the primitive crystal recipe from
                // stocking hundreds of hydrogen before discovering missing wood.
                if (RemoteIndustry.Current.ScalingSupply)
                {
                    foreach (var w in work)
                        if (w.Item==1305 && w.Units<=10 && CollectBandPart(tick,1305,w.Units)) return true;
                    if (work.Any(w=>w.Recipe!=null && w.Recipe.Id==54))
                        throw new ProductionSiteUnavailable("양자 칩 생산을 기다리는 동안 다른 공급 작업을 진행합니다.");
                }
                foreach (var w in work)
                    if (w.Item==1121 && LaunchFuel(tick,w.Units)) return true;
                foreach (var w in work)
                    if (w.Item==1209 && CollectSiloLenses(tick,w.Units)) return true;
            }
            return false;
        }

        // The arm of a small maker can keep step with the walk: stock in sight
        // from the next box, nothing left on arrival, and back without end.
        // From the second empty visit in a row the maker rests for a minute.
        private int finishedStop,emptyStops;
        private void MissedStop(int entity,long tick)
        {
            if(entity<=0 || ++emptyStops<2) return;
            var e=factory.entityPool[entity];
            blockedPickups.GetOrCreateValue(factory)[entity]=new BlockedPickup {
                Dry=true, Tick=tick, Position=e.pos, Proto=e.protoId };
            UnityEngine.Debug.Log("DSP Layout Planner site search: empty maker rests tick="+tick+" entity="+entity+" visits="+emptyStops);
        }

        // A queued forge has already debited its inputs. The spare space cannot
        // be spent twice when an independent material arrives before the output.
        private bool CollectFinished(FabricationPlan.Work[] plan,long tick,Func<int,BoxPickup[]> depots)
        {
            if(!AutomationActor.IsCompanion || walk!=null || relayDestination!=null || expansionBudget!=null ||
                player!=AutomationActor.Current || player.factory!=factory || plan==null) return false;
            int went=finishedStop;
            finishedStop=0;
            // Prefer an already made end product to all its ingredients. Do not
            // book the machine as an unlimited source for a continuous factory.
            for(int i=plan.Length-1;i>=0;i--)
            {
                var need=plan[i];
                if(need.Units<=0) continue;
                if(NetworkKit && (BlockKit.Stock(need.Item)!=null ||
                    need.Recipe!=null && need.Recipe.Handcraft && BlockKit.Target(need.Item)>0 ||
                    (need.Item==2103 || need.Item==2001 || need.Item==2011) && depots(need.Item).Any(d=>d.Count>=need.Units))) continue;
                var source=MachineStock.Find(player,need.Item,tick);
                if(source==null || PickupBlocked(source.Entity,tick)) continue;
                int count=Math.Min(need.Units,Math.Min(source.Available,ReactorFuel.Room(player.package,LDB.items.Select(need.Item))));
                if(count<=0) continue;
                float distance=(source.Position-player.position).magnitude;
                if(distance>8)
                {
                    if(count<Math.Min(need.Units,4) && distance>36 ||
                        depots(need.Item).Any(box=>box.Count>=count && !SurfaceWalk.UnreachableDepot(factory,box.Box.Entity) &&
                            (factory.entityPool[box.Box.Entity].pos-player.position).magnitude/Math.Min(need.Units,box.Count)
                            <=distance/count)) continue;
                    // A small partial stop can lose its surplus to a sorter before arrival.
                // Prefer a single stocked stop if it can cover the entire shortfall.
                if(count<need.Units && (count<4 || went>0) && depots(need.Item).Any(box=>
                    box.Count>=need.Units && !SurfaceWalk.UnreachableDepot(factory,box.Box.Entity) &&
                    (factory.entityPool[box.Box.Entity].pos-player.position).magnitude<=distance+36))
                {
                    if(tick>=farMakerLog)
                    {
                        farMakerLog=tick+3600;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: whole box tick="+tick+" item="+need.Item+
                            " maker="+source.Entity+" partial="+count+" need="+need.Units);
                    }
                    continue;
                }
                if(distance>36 && distance>TripReach(plan,need,count,depots))
                    {
                        if(tick>=farMakerLog)
                        {
                            farMakerLog=tick+3600;
                            UnityEngine.Debug.Log("DSP Layout Planner site search: far maker left item="+need.Item+" count="+count+
                                " need="+need.Units+" metres="+(int)distance+" entity="+source.Entity+" tick="+tick);
                        }
                        continue;
                    }
                    SurfaceWalkMap.Path path;
                    if(!PollCargoPath(source.Position,5,tick,out path)) { finishedStop=went; return true; }
                    if(path==null) continue;
                    MissedStop(went,tick);
                    went=0;
                    if(PickupBlocked(source.Entity,tick)) continue;
                    walk=new SurfaceWalk(player,path,source.Position,5,8);
                    walkingToOutput=finishedStop=source.Entity;
                    Status=summary+"\n"+LayoutPlanner.ItemName(need.Item)+" 생산 설비의 잉여 완제품 수거하러 이동 중";
                    return true;
                }
                int taken=source.Take(player,count);
                if(taken<=0) continue;
                emptyStops=0;
                RecordStudyCollection(need.Item,taken);
                Status=summary+"\n생산 설비에서 "+LayoutPlanner.ItemName(need.Item)+" 잉여분 "+taken+"개 수거";
                return true;
            }
            MissedStop(went,tick);
            return false;
        }

        // Two ingots are not worth crossing half the planet, the last part
        // that nobody can forge is. Walking there and back may take as long
        // as the work it saves, never longer.
        private long farMakerLog;
        private float TripReach(FabricationPlan.Work[] plan,FabricationPlan.Work need,int count,Func<int,BoxPickup[]> depots)
        {
            bool forged=need.Recipe!=null && need.Recipe.Handcraft;
            if(!forged && count>=need.Units && depots(need.Item).Length==0) return float.PositiveInfinity;
            double seconds=Math.Min(3600,count*HandSeconds(plan,need.Item,depots,0));
            return (float)(36+.5*CompanionTransit.WalkSpeed(player)*seconds);
        }

        private double HandSeconds(FabricationPlan.Work[] plan,int item,Func<int,BoxPickup[]> depots,int depth)
        {
            FabricationPlan.Work step=null;
            foreach(var w in plan)
                if(w.Item==item && w.Units>0 && (step==null || step.Recipe==null)) step=w;
            // Already in the bag.
            if(step==null) return 0;
            if(step.Recipe==null)
                return depots(item).Length>0 || inventorySources.Concat(FactoryStock.In(factory)).Any(o=>
                    o.ItemId==item && FactoryStock.Available(factory,o)) ? 1.5 : 10;
            if(!step.Recipe.Handcraft || step.Recipe.Output<=0 || depth>8) return 10;
            double work=step.Recipe.Duration/60.0/Math.Max(.1,player.mecha.replicateSpeed);
            for(int i=0;i<step.Recipe.Inputs.Length;i++)
                work+=step.Recipe.Counts[i]*HandSeconds(plan,step.Recipe.Inputs[i],depots,depth+1);
            return work/step.Recipe.Output;
        }

        private bool FitsDuringCraft(int item,int amount)
        {
            if(amount<=0) return false;
            if(craft==null) return player.mecha.forge.tasks.Count==0 &&
                StudyCargo.Fits(player,new Dictionary<int,int>{{item,checked(player.package.GetItemCount(item)+amount)}});
            if(player.mecha.forge.tasks.Count!=1) return false;
            var recipe=LDB.recipes.Select(craft.recipeId);
            if(recipe==null || recipe.Results==null || recipe.Results.Length!=1 || recipe.Results[0]==item) return false;
            int result=recipe.Results[0];
            var bill=new Dictionary<int,int>{
                {item,checked(player.package.GetItemCount(item)+amount)},
                {result,checked(player.package.GetItemCount(result)+craft.count*recipe.ResultCounts[0])}
            };
            return StudyCargo.Fits(player,bill);
        }

        private bool BeginCraftPickup(FabricationPlan.Work[] plan,FabricationPlan.Work forging,long tick,
            Func<int,BoxPickup[]> depots)
        {
            if(plan.Length<2 || !CompanionTransit.On(planet) || walk!=null || player.currentOrder!=null ||
                relayDestination!=null || expansionBudget!=null || player.mecha.coreEnergy<=0) return false;
            if(NetworkKit && RouteKit(plan,tick,forging.Item)) return true;
            CraftPickup best=null;
            float range=planet.realRadius*2+8;
            foreach(var next in plan)
            {
                if(next.Recipe!=null || next.Item==forging.Item || next.Units<=0) continue;
                int count=Math.Min(next.Units,LDB.items.Select(next.Item).StackSize);
                if(!FitsDuringCraft(next.Item,count)) continue;
                if(NetworkKit && BlockKit.Stock(next.Item)!=null) continue;
                var sourceMachine=MachineStock.Find(player,next.Item,tick);
                if(sourceMachine!=null && !PickupBlocked(sourceMachine.Entity,tick))
                {
                    float d=(sourceMachine.Position-player.position).magnitude;
                    if(d<range && (d<=36 || sourceMachine.Available>=Math.Min(count,4)))
                    {
                        range=d;
                        best=new CraftPickup{Item=next.Item,Count=Math.Min(count,sourceMachine.Available),
                            Entity=sourceMachine.Entity,Maker=sourceMachine};
                    }
                }
                int mine=BufferedMine(next.Item,count,tick,range);
                if(mine>0)
                {
                    var m=factory.factorySystem.minerPool[mine];
                    range=(factory.entityPool[m.entityId].pos-player.position).magnitude;
                    best=new CraftPickup{Item=next.Item,Count=Math.Min(count,SharedOre(m)),Entity=m.entityId};
                }
                foreach(var source in depots(next.Item))
                {
                    var box=source.Box;
                    if(source.Count<=0 || box.Exports>0 || SurfaceWalk.UnreachableDepot(factory,box.Entity)) continue;
                    float distance=(factory.entityPool[box.Entity].pos-player.position).magnitude;
                    if(distance>=range) continue;
                    range=distance;
                    best=new CraftPickup{Item=next.Item,Count=Math.Min(count,source.Count),Box=box,Entity=box.Entity};
                }
            }
            if(best==null) return false;
            best.Target=checked(player.package.GetItemCount(best.Item)+best.Count);
            craftPickup=best;
            if(range<=8) return FinishCraftPickup(tick);
            var point=factory.entityPool[best.Entity].pos;
            var path=CompanionTransit.Approach(planet,player.position,point,5,8);
            if(path==null) { craftPickup=null; return false; }
            walk=new SurfaceWalk(player,path,point,5,8);
            if(best.Box==null) walkingToOutput=best.Entity;
            else walkingToBox=best.Entity;
            Status+="\n제작과 병행해 "+LayoutPlanner.ItemName(best.Item)+" 수거하러 이동 중";
            return true;
        }

        internal static int RemainingPickup(int target,int held,int quoted)
        {
            return held<0 || target<=held || quoted<=0 ? 0 : Math.Min(target-held,quoted);
        }

        private bool LoadDuringCraft(StationComponent h,int item,int due)
        {
            int lot=BlockKit.ForgeLot(h,item,due);
            if(lot>due && !FitsDuringCraft(item,lot)) lot=due;
            return BlockKit.LoadKit(h,new Dictionary<int,int>{{item,lot}},false);
        }

        private bool FinishCraftPickup(long tick)
        {
            var stop=craftPickup;
            craftPickup=null;
            if(stop==null) return false;
            stop.Count=RemainingPickup(stop.Target,player.package.GetItemCount(stop.Item),stop.Count);
            if(!FitsDuringCraft(stop.Item,stop.Count)) return false;
            if(stop.Dock!=null)
                return NetworkKit && LoadDuringCraft(stop.Dock,stop.Item,stop.Count);
            if(stop.Maker!=null)
            {
                int moved=stop.Maker.Take(player,stop.Count);
                if(moved<=0) return false;
                RecordStudyCollection(stop.Item,moved);
                Status=summary+"\n제작과 병행해 "+LayoutPlanner.ItemName(stop.Item)+" 잉여분 "+moved+"개 수거";
                return true;
            }
            if(stop.Box==null)
            {
                if(!TryBufferedOre(stop.Item,stop.Count,tick,8)) return false;
                Status+=" · 기체 제작 병행 중";
                return true;
            }
            int lot=KitBoxLot(stop.Box,stop.Count);
            if(lot>stop.Count && !FitsDuringCraft(stop.Item,lot)) lot=stop.Count;
            int taken=MallStock.Take(player,stop.Box,lot);
            if(taken<=0) return false;
            Status=summary+"\n제작과 병행해 "+LayoutPlanner.ItemName(stop.Item)+" "+taken+"개 수거";
            return true;
        }

        // Miners release to their belt from the same buffer. Keep one pickup
        // batch for a connected line and re-read stock after travelling.
        private int SharedOre(MinerComponent m)
        {
            return Math.Min(SpareOre(m),PlayerStock.Free(factory,m.entityId,m.productId,m.productCount));
        }

        private static int SpareOre(MinerComponent miner)
        {
            return Math.Max(0,miner.productCount-(miner.insertTarget==0 ? 0 : 12));
        }

        private int BufferedMine(int item,int units,long tick,float reach)
        {
            if(!AutomationActor.IsCompanion || player!=AutomationActor.Current || player.factory!=factory ||
                units<=0 || player==GameMain.mainPlayer) return 0;
            var system=factory.factorySystem;
            float best=reach*reach;
            int found=0;
            for(int id=1;id<system.minerCursor;id++)
            {
                var m=system.minerPool[id];
                if(m.id!=id || m.type!=EMinerType.Vein || m.productId!=item || m.entityId<=0 ||
                    m.entityId>=factory.entityCursor || SharedOre(m)==0) continue;
                var e=factory.entityPool[m.entityId];
                if(e.id!=m.entityId || e.minerId!=id || e.stationId!=0 || PickupBlocked(e.id,tick)) continue;
                float d=(e.pos-player.position).sqrMagnitude;
                // A new standalone miner still needs its startup batch. A dead
                // mine's last units are handled by TryCollectFromMine below.
                if(d>best || (d>64 || m.insertTarget==0) && SharedOre(m)<Math.Min(12,units)) continue;
                found=id; best=d;
            }
            return found;
        }

        private bool TryBufferedOre(int item,int units,long tick,float reach)
        {
            int id=BufferedMine(item,units,tick,reach);
            if(id<=0 || ReactorFuel.Room(player.package,LDB.items.Select(item))==0) return false;
            var m=factory.factorySystem.minerPool[id];
            var target=factory.entityPool[m.entityId].pos;
            if((target-player.position).sqrMagnitude>64)
            {
                SurfaceWalkMap.Path route;
                if(!PollCargoPath(target,5,tick,out route)) return true;
                if(route==null) return false;
                walk=new SurfaceWalk(player,route,target,5,8);
                walkingToOutput=m.entityId;
                Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 채굴기 잉여분 직접 수거하러 이동 중";
                return true;
            }
            int taken=TakeMinedProduct(player,factory,id,item,Math.Min(units,SharedOre(m)));
            if(taken<=0) return false;
            Status=summary+"\n채굴기에서 "+LayoutPlanner.ItemName(item)+" "+taken+"개 직접 수거";
            return true;
        }

        // Under inventory pressure, return one loose stack to a dedicated,
        // reachable stockpile that already accepts the same product. Never
        // create a chest or drop cargo on the ground as a side effect of pickup.
        private bool MakePickupRoom(int wanted, IDictionary<int,int> requirements, long tick)
        {
            return StowSurplus(wanted,requirements,tick,null);
        }

        // Compact only stacks that will actually free an unrestricted slot.
        // Native moves preserve proliferation without sorting filtered cargo.
        internal static int CompactCargo(Player worker)
        {
            if(!AutomationActor.IsCompanion || worker!=AutomationActor.Current || worker==GameMain.mainPlayer) return 0;
            var bag=worker.package;
            int freed=0;
            for(int source=bag.size-bag.bans-1;source>0;source--)
            {
                var stack=bag.grids[source];
                if(stack.filter!=0 || stack.itemId<=0 || stack.count<=0) continue;
                var proto=LDB.items.Select(stack.itemId);
                if(proto==null || stack.count>=proto.StackSize) continue;
                int free=0;
                for(int target=0;target<source && free<stack.count;target++)
                {
                    var other=bag.grids[target];
                    if(other.filter==0 && other.itemId==stack.itemId && other.count>0)
                        free+=Math.Max(0,proto.StackSize-other.count);
                }
                if(free<stack.count) continue;
                for(int target=0;target<source && bag.grids[source].count>0;target++)
                {
                    var other=bag.grids[target];
                    if(other.filter!=0 || other.itemId!=stack.itemId || other.count<=0 || other.count>=proto.StackSize) continue;
                    int item=stack.itemId,inc,rest;
                    int n=Math.Min(bag.grids[source].count,proto.StackSize-other.count);
                    bag.TakeItemFromGrid(source,ref item,ref n,out inc);
                    if(n<=0) break;
                    int left=n-bag.AddItem(item,n,target,1,inc,out rest);
                    if(left<=0) continue;
                    if(bag.AddItem(item,left,source,1,rest,out inc)!=left)
                        throw new InvalidOperationException("동료 가방 정리 중 원래 칸에 남은 물자를 되돌리지 못했습니다.");
                    break;
                }
                if(bag.grids[source].count==0) freed++;
            }
            return freed;
        }

        // AddTask removes the inputs immediately. Count only slots that must
        // become usable, even if this storage takes from a filtered slot first.
        private static int FittingCrafts(StorageComponent bag,int product,FabricationPlan.Recipe recipe,int batches)
        {
            var proto=LDB.items.Select(product);
            int room=ReactorFuel.Room(bag,proto);
            if(recipe.Output<=0) return 0;
            if(room>=(long)batches*recipe.Output) return batches;
            for(int n=batches;n>0;n--)
                if(room+(long)SlotsFreed(bag,product,recipe,n)*proto.StackSize>=(long)n*recipe.Output) return n;
            return 0;
        }

        // Slots that are empty after the inputs are gone, whatever order they are taken in:
        // the biggest stacks go first, after those whose slot is kept for its item anyway.
        private static int SlotsFreed(StorageComponent bag,int product,FabricationPlan.Recipe recipe,int batches)
        {
            int slots=0;
            for(int i=0;i<recipe.Inputs.Length;i++)
            {
                int item=recipe.Inputs[i];
                if(item==product || Array.IndexOf(recipe.Inputs,item)!=i) continue;
                long need=(long)batches*recipe.Counts[i];
                if(bag.GetItemCount(item)<need) continue;
                var stacks=new List<int>();
                for(int g=0;g<bag.size;g++)
                {
                    if(bag.grids[g].itemId!=item || bag.grids[g].count<=0) continue;
                    if(bag.grids[g].filter!=0 || g>=bag.size-bag.bans) need-=bag.grids[g].count;
                    else stacks.Add(bag.grids[g].count);
                }
                stacks.Sort();
                for(int k=stacks.Count-1;k>=0 && stacks[k]<=need;k--) { need-=stacks[k]; slots++; }
            }
            return slots;
        }

        private static long packedSince,packedSeen=-1;
        private static readonly int[][] OreAndIngot={new[]{1003,1105},new[]{1004,1106},new[]{1002,1104},new[]{1001,1101}};
        // The ore of a given up kit can fill the bag while every box is full and no chest is at hand.
        // Then nothing can be fetched or built any more, not even the chest.
        private bool MeltForRoom(long tick)
        {
            return MeltUnreserved(tick,0,new Dictionary<int,long>());
        }

        private bool MeltUnreserved(long tick,int wanted,Dictionary<int,long> reserve)
        {
            if(packedSeen<0 || tick<packedSeen || tick-packedSeen>1800) packedSince=tick;
            packedSeen=tick;
            var forge=player.mecha.forge;
            if(tick-packedSince<3600 || StockOnly || craft!=null || craftLot!=null || forge==null || forge.tasks.Count>0 ||
                StudyCargo.FreeSlots(player.package)>0) return false;
            foreach(var pair in OreAndIngot)
            {
                int ore=pair[0],ingot=pair[1],held=RemoteIndustry.Spendable(player,ore);
                // What this very job still needs stays ore for three minutes. After that any room is better than none.
                if(tick-packedSince<10800)
                {
                    long promised;
                    if(ore==wanted) continue;
                    if(reserve.TryGetValue(ore,out promised)) held=(int)Math.Max(0,held-promised);
                }
                var melt=held<2 ? null : FabricationRecipes(history,ingot,false).FirstOrDefault(r=>r.Handcraft && r.Output==1 &&
                    r.Inputs.Length==1 && r.Inputs[0]==ore);
                if(melt==null) continue;
                var proto=LDB.items.Select(ingot);
                int room=ReactorFuel.Room(player.package,proto),most=Math.Min(200,held/melt.Counts[0]);
                for(int n=Math.Min(10,most);n>0;n=n<most ? Math.Min(most,n+10) : 0)
                {
                    int filled=(Math.Max(0,n-room)+proto.StackSize-1)/proto.StackSize;
                    if(SlotsFreed(player.package,ingot,melt,n)<=filled || forge.PredictTaskCount(melt.Id,n)<n) continue;
                    craft=forge.AddTask(melt.Id,n);
                    if(craft==null) return false;
                    deadline=tick+3600;
                    packedSince=tick;
                    Status=summary+"\n가방 정리 · "+LayoutPlanner.ItemName(ingot)+" "+n+"개 제련 중";
                    UnityEngine.Debug.Log("DSP Layout Planner site search: bag melted ore="+ore+" ingots="+n+" tick="+tick);
                    return true;
                }
            }
            return false;
        }

        private bool StowSurplus(int wanted,IDictionary<int,int> requirements,long tick,FabricationPlan.Work[] work,int needed=1)
        {
            if (!AutomationActor.IsCompanion || AutomationActor.Current != player || player.factory != factory ||
                wanted <= 0 || StudyCargo.CampaignRoom(player,LDB.items.Select(wanted)) >= needed) return false;
            int freed=CompactCargo(player);
            if(freed>0)
            {
                Status=summary+"\n가방 정리 · 같은 재료를 모아 "+freed+"칸 확보";
                return true;
            }
            var keep = new HashSet<int> { wanted, productId, stockItem, 1003, 1004, 1122, 1208 };
            var reserve = new Dictionary<int,long>();
            Action<int,long> add=(id,n)=>{ long used; reserve.TryGetValue(id,out used); reserve[id]=used+n; };
            if(requirements!=null) foreach(var part in requirements) add(part.Key,part.Value);
            // Include paid components for the pending steps, not just the
            // finished station. Otherwise pickup can undo its own progress.
            if(work!=null)
                foreach(var order in work.Where(o=>o.Recipe!=null))
                    for(int i=0;i<order.Recipe.Inputs.Length;i++)
                        add(order.Recipe.Inputs[i],(long)order.Batches*order.Recipe.Counts[i]);
            if(BlockKit!=null) { stowBill=reserve; stowTick=tick; }
            foreach (int id in new[]{1107,1205,1406,2207})
                if (RemoteIndustry.Spendable(player,id)<player.package.GetItemCount(id)) keep.Add(id);
            if (expansionBudget != null) keep.UnionWith(expansionBudget.ReservedItems);
            // AutoBuilder copies its bill. Protect a second reservation if it
            // exceeds the quoted amount, not every stack of a quoted input.
            foreach(var other in new[]{bill,stockBill,mineBeltBill})
                if(other!=null && other!=requirements)
                    foreach(var part in other)
                    {
                        int requested;
                        if(requirements==null || !requirements.TryGetValue(part.Key,out requested) ||
                            requested<part.Value) keep.Add(part.Key);
                    }
            if (fabricationPath != null) keep.UnionWith(fabricationPath);
            if (recipe != null && recipe.Items != null) keep.UnionWith(recipe.Items);
            if (packedBacklog != null) keep.UnionWith(packedBacklog.Where(kv => kv.Value > 0).Select(kv => kv.Key));
            if (relayDestination != null) keep.Add(relayDestination.Item);
            bool studyTrip=researchOnly && wanted>=6001 && wanted<=6006 && requirements!=null;
            if (heldLabColor>0) keep.Add(heldLabColor);
            if (!studyTrip && activeResearch != null && activeResearch.Items != null) keep.UnionWith(activeResearch.Items);
            if (!studyTrip && history.currentTech > 0)
            {
                var current = LDB.techs.Select(history.currentTech);
                if (current != null && current.Items != null)
                {
                    foreach(int color in current.Items)
                    {
                        // A shipping kit can occupy many stacks of fluid. Keep
                        // a full stack of each study color with the worker, and
                        // let only the excess return to its dedicated warehouse.
                        if(!ExpeditionEquipment || researchOnly || activeResearch!=null ||
                            color<6001 || color>6006 || wanted>=6001 && wanted<=6006)
                        {
                            keep.Add(color);
                            continue;
                        }
                        long promised;
                        reserve.TryGetValue(color,out promised);
                        reserve[color]=Math.Max(promised,LDB.items.Select(color).StackSize);
                    }
                }
            }
            bool scale=RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                RemoteIndustry.Current.Campaign.Local(factory);
            if (scale)
            {
                // Don't let another row stow a prepaid collector or launch subassembly.
                keep.UnionWith(new[]{1205,1406,1107,1116,1305,1209,1502,1802});
                if(PlayerStock.Grown(factory))
                {
                    keep.Add(1125);
                }
                // A later craft is already included in the work bill. Recursively
                // pinning the parents of every spare part can lock the whole bag.
            }
            else foreach (int item in keep.Concat(reserve.Keys).Where(id => id > 0).ToArray())
            {
                var proto = LDB.items.Select(item);
                if (proto != null && proto.maincraft != null && proto.maincraft.Items != null)
                    foreach(int input in proto.maincraft.Items)
                        if(!reserve.ContainsKey(input)) keep.Add(input);
            }
            // Parts for the silos and ejectors of a grown home come one kind at a time. They stay,
            // whatever job needs room. Added last, so that their own ingredients are not held as well.
            var launchRows=BlockKit ?? (RemoteIndustry.Current==null ? null : RemoteIndustry.Current.LocalRoutes.Blocks);
            if(launchRows!=null && PlayerStock.Grown(factory) && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Campaign.Local(factory))
                foreach(int part in new[]{1103,1106,1107,1125,1201,1205,1206,1209,1303,1305})
                {
                    int launch=launchRows.PartsDue(part);
                    if(launch>0) add(part,launch);
                }
            foreach(var part in LogisticsBench.KitParts(factory,player))
                if(part.Value==int.MaxValue) keep.Add(part.Key);
                else add(part.Key,part.Value);
            var bag = player.package;
            var loose = new Dictionary<int,int>();
            for (int i = 0; i < bag.size; i++)
            {
                var slot = bag.grids[i];
                int item = slot.itemId;
                if (item <= 0 || item >= 1800 && (item<6001 || item>6006) &&
                    !(scale && (item==2001 || item==2011 || item==2201 || item==2012)) ||
                    slot.count <= 0 || keep.Contains(item) || ReactorFuel.Routine(item) || RemoteIndustry.Parked(player,item)>0) continue;
                if (slot.filter != 0 || i >= bag.size - bag.bans)
                {
                    keep.Add(item);
                    loose.Remove(item);
                }
                else loose[item] = slot.count;
            }
            var routes=RemoteIndustry.Current==null ? null : RemoteIndustry.Current.LocalRoutes;
            var rows=routes==null ? null : routes.Blocks;
            bool resting=routes!=null && routes.PendingRecord!=null;
            if(resting || rows!=null && (rows.HasWish || rows.CarryingRelief)) foreach(int id in loose.Keys.ToArray())
            {
                int n=resting ? Companion.PendingGoods(player,id) : rows.WishReserve(id)+rows.ReliefReserve(id);
                if(n>0) add(id,n);
            }
            // Transfer the whole tail slot or none. A partial move leaves
            // the bag just as full and invites a return trip for the same item.
            foreach(var entry in reserve)
                if(loose.ContainsKey(entry.Key) && bag.GetItemCount(entry.Key)-loose[entry.Key]<entry.Value)
                    loose.Remove(entry.Key);
            if (loose.Count == 0) return MeltUnreserved(tick,wanted,reserve);
            var origin = player.position;
            var stores = MallStock.Reserves(factory).Where(box => box.Supplied && loose.ContainsKey(box.Item) &&
                (excludedBoxes == null || !excludedBoxes.Contains(box.Entity)) && !PickupBlocked(box.Entity,tick) &&
                box.Find(factory) != null).OrderBy(box => (factory.entityPool[box.Entity].pos - origin).sqrMagnitude);
            foreach (var box in stores)
            {
                int item = box.Item, count = loose[item], held, capacity;
                var pos = factory.entityPool[box.Entity].pos;
                float distance = (pos - origin).sqrMagnitude;
                // We are already blocked at zero free slots. An earlier locality
                // cutoff left viable warehouses on the far side unreachable.
                var store = box.Find(factory);
                if (store==null || store.bans != 0 || box.FeedsAnotherLine(factory) ||
                    !box.StockpileRoom(factory,LDB.items.Select(item).StackSize,out held,out capacity) ||
                    capacity - held < count) continue;
                if (distance > 64)
                {
                    SurfaceWalkMap.Path route;
                    if(!SurfaceWalk.PollPickup(player,pos,5f,out route))
                    {
                        Status=summary+"\n가방 정리 · 전용 보관함 경로 조사 중";
                        nextTick=tick+1;
                        return true;
                    }
                    if (route == null) continue;
                    walk = new SurfaceWalk(player,route,pos,5f,8f);
                    walkingToBox = box.Entity;
                    Status = summary + "\n가방 정리 · " + LayoutPlanner.ItemName(item) + " 전용 보관함으로 이동";
                    return true;
                }
                int accepted = MallStock.Transfer(bag,store,item,count);
                if (accepted <= 0) continue;
                Status = summary + "\n가방 정리 · " + LayoutPlanner.ItemName(item) + " " + accepted + "개 반납";
                return true;
            }
            return PlanLocker(loose,reserve,tick) || MeltUnreserved(tick,wanted,reserve);
        }
    }
}
