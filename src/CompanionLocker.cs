using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // A named, unconnected box holds finite cargo. It never supplies a rate.
    // The in-game label survives reload and lets the player revoke access.
    internal static class CompanionLocker
    {
        internal const string Tag="동료 자재 보관함";
        internal const int Chest=2101;

        private static bool Isolated(PlanetFactory f,StorageComponent s)
        {
            if(f==null || f.entityPool==null || f.entityConnPool==null || f.factoryStorage==null ||
                f.factoryStorage.storagePool==null || s==null || s.id<=0 || s.id>=f.factoryStorage.storagePool.Length ||
                s.entityId<=0 || s.entityId>=f.entityCursor || s.entityId>=f.entityPool.Length || s.entityId>=f.entityConnPool.Length/16 ||
                s.previous!=0 || s.next!=0 || s.bans!=0 || s.grids==null) return false;
            var e=f.entityPool[s.entityId];
            if(e.id!=s.entityId || e.storageId!=s.id || e.protoId!=Chest ||
                s.id>=f.factoryStorage.storageCursor || f.factoryStorage.storagePool[s.id]!=s) return false;
            for(int slot=0;slot<16;slot++)
            {
                bool output; int other,port;
                f.ReadObjectConn(e.id,slot,out output,out other,out port);
                if(other!=0) return false;
            }
            for(int i=0;i<s.grids.Length;i++)
                if(s.grids[i].filter!=0) return false;
            return true;
        }

        internal static bool Available(PlanetFactory f,StorageComponent s)
        {
            return f!=null && f.factoryStorage!=null && f.factoryStorage.storagePool!=null && f.entityPool!=null &&
                f.digitalSystem!=null && f.digitalSystem.extraInfoes!=null && f.digitalSystem.extraInfoes.buffer!=null &&
                s!=null && s.entityId>0 && s.entityId<f.entityCursor && s.entityId<f.entityPool.Length &&
                f.entityPool[s.entityId].extraInfoId>0 && f.entityPool[s.entityId].extraInfoId<f.digitalSystem.extraInfoes.buffer.Length &&
                f.digitalSystem.extraInfoes.buffer[f.entityPool[s.entityId].extraInfoId]!=null &&
                f.ReadExtraInfoOnEntity(s.entityId)==Tag && Isolated(f,s);
        }

        internal static void NameNew(PlanetFactory f,int entity,BuildPreview part)
        {
            if(f.digitalSystem==null || f.digitalSystem.extraInfoes==null ||
                entity<=0 || entity>=f.entityCursor || f.factoryStorage==null) return;
            var e=f.entityPool[entity];
            if(e.id!=entity || e.protoId!=Chest || (e.pos-part.lpos).sqrMagnitude>0.01f ||
                e.storageId<=0 || e.storageId>=f.factoryStorage.storageCursor || e.extraInfoId>0) return;
            var s=f.factoryStorage.storagePool[e.storageId];
            if(!Isolated(f,s) || s.grids.Any(g=>g.count>0)) return;
            f.WriteExtraInfoOnEntity(entity,Tag);
        }

        internal static bool AvailableForTrip(Player worker)
        {
            var f=worker.factory;
            if(f==null || f.digitalSystem==null || f.digitalSystem.extraInfoes==null ||
                !GameMain.history.ItemUnlocked(Chest)) return false;
            int placed=0;
            foreach (var store in Stores(f))
            {
                placed++;
                if (store.grids.Any(g=>g.count==0)) return true;
            }
            return placed<8 && (worker.package.GetItemCount(Chest)>0 ||
                MallStock.Reserves(f).Any(b=>b.Item==Chest && b.Find(f)!=null &&
                    b.PickupCount(f)>0 && !b.FeedsAnotherLine(f)));
        }

        internal static IEnumerable<StorageComponent> Stores(PlanetFactory f)
        {
            if(f==null || f.factoryStorage==null) yield break;
            foreach(var s in Stores(f,1,f.factoryStorage.storageCursor)) yield return s;
        }

        internal static IEnumerable<StorageComponent> Stores(PlanetFactory f,int start,int end)
        {
            if(f==null || f.factoryStorage==null || f.factoryStorage.storagePool==null ||
                f.digitalSystem==null || f.digitalSystem.extraInfoes==null) yield break;
            var storage=f.factoryStorage;
            for(int i=start;i<end && i<storage.storageCursor && i<storage.storagePool.Length;i++)
            {
                var s=storage.storagePool[i];
                if(s!=null && s.id==i && Available(f,s)) yield return s;
            }
        }

        internal static MallStock.Box[] WithStock(PlanetFactory f,MallStock.Box[] regular)
        {
            List<MallStock.Box> all=null;
            foreach(var store in Stores(f))
            {
                foreach(int item in store.grids.Where(g=>g.count>0 && g.itemId>0).Select(g=>g.itemId).Distinct())
                {
                    if(all==null) all=new List<MallStock.Box>(regular);
                    all.Add(new MallStock.Box{Storage=store.id,Entity=store.entityId,Item=item,Locker=Available});
                }
            }
            return all==null ? regular : all.ToArray();
        }

        internal static BuildPreview Site(Player player,BuildPreview[][] queued)
        {
            var f=player.factory;
            var world=f.planet;
            if(world==null || world.aux==null || !ConstructionClearance.Warm(f)) return null;
            var proto=LDB.items.Select(Chest);
            var origin=player.position;
            var facing=Maths.SphericalRotation(origin,0);
            var visited=new HashSet<Vector3>();
            for(int i=0;i<256;i++)
            {
                float angle=i*2.39996323f;
                float radius = i < 60 ? 4.5f + 0.06f*i : 3.5f + ((i-60)%37)*0.125f;
                var pos=world.aux.Snap(origin+facing*new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*radius,true);
                float d=(pos-origin).sqrMagnitude;
                if(d<12 || d>60 || !visited.Add(pos)) continue;
                var rot=Maths.SphericalRotation(pos,0);
                if(queued!=null && queued.Any(group=>group.Any(p=>
                    (pos-p.lpos).sqrMagnitude<49 || p.desc.isInserter && (pos-p.lpos2).sqrMagnitude<49))) continue;
                if(!SurfaceGround.FacilityFits(world,proto.prefabDesc,pos,rot)) continue;
                var part=CompactWorkshop.Part(proto,pos,rot);
                if(AutomationActor.Away && !RemoteMineSite.Dry(f,part)) continue;
                if(LandingGround.Fits(f,new[]{part})) return part;
            }
            return null;
        }
    }

    internal sealed partial class AutoBuilder
    {
        private AutoBuilder lockerJob;
        private BuildPreview newLocker;
        private MallStock.Box lockerDepot;
        private StorageComponent lockerStore;
        private int lockerItem,lockerUnits,lockerFloor;
        private long nextLocker;

        private bool StoreLoose(StorageComponent s,int item,int amount,int floor)
        {
            int moved=StoreLoose(player,factory,s,item,amount,floor);
            if(moved<1) return false;
            FactoryStock.Changed(factory);
            Status=summary+"\n가방 정리 · "+LayoutPlanner.ItemName(item)+" "+moved+"개 동료 창고에 보관";
            return true;
        }

        internal static int StoreLoose(Player worker,PlanetFactory f,StorageComponent s,int item,int amount,int floor)
        {
            if(!CompanionLocker.Available(f,s) || worker.factory!=f ||
                (f.entityPool[s.entityId].pos-worker.position).sqrMagnitude>64) return 0;
            var bag=worker.package;
            int count=Math.Min(amount,bag.GetItemCount(item)-floor);
            if(count<1 || ReactorFuel.Room(s,LDB.items.Select(item))<count) return 0;
            return MallStock.Transfer(bag,s,item,count);
        }

        internal static AutoBuilder BuildLocker(Player worker,MallStock.Box depot,BuildPreview[][] queued)
        {
            if(!CanStartSurfaceOrder(worker)) return null;
            var site=CompanionLocker.Site(worker,queued);
            if(site==null) return null;
            var build=new AutoBuilder(new[]{site},worker.position,"동료 자재 보관함 건설",new SurfaceOutlet[0],1){newLocker=site};
            if(depot!=null)
            {
                build.lockerDepot=depot;
                build.lockerStore=depot.Find(worker.factory);
                build.suppliesReady=true;
                build.routedGroup=build.steps[0];
            }
            return build;
        }

        internal static bool LockerFits(StorageComponent bag,FabricationPlan.Recipe recipe)
        {
            return FittingCrafts(bag,CompanionLocker.Chest,recipe,1)==1;
        }

        internal int BuiltLocker() { return GetBuiltEntity(newLocker); }

        private bool CanFundLocker(Dictionary<int,long> reserve)
        {
            var bag=player.package;
            long promised;
            reserve.TryGetValue(CompanionLocker.Chest,out promised);
            if(bag.GetItemCount(CompanionLocker.Chest)>promised) return true;
            if(promised>0 || player.mecha.forge==null || player.mecha.forge.tasks.Count>0) return false;
            var build=AutoBuilder.FabricationRecipes(history,CompanionLocker.Chest,false)
                .FirstOrDefault(r=>r.Handcraft && r.Output==1);
            if(build==null) return false;
            for(int i=0;i<build.Inputs.Length;i++)
            {
                int id=build.Inputs[i];
                reserve.TryGetValue(id,out promised);
                if(bag.GetItemCount(id)-promised<build.Counts[i]) return false;
            }
            return FittingCrafts(bag,CompanionLocker.Chest,build,1)==1;
        }

        private bool PlanLocker(Dictionary<int,int> loose,Dictionary<int,long> reserve,long tick)
        {
            if(newLocker!=null || lockerJob!=null || tick<nextLocker || !CanStartSurfaceOrder(player) ||
                factory.digitalSystem==null || factory.digitalSystem.extraInfoes==null || !history.ItemUnlocked(CompanionLocker.Chest))
                return false;
            var bag=player.package;
            var spare=loose.Keys.Select(id=>{
                long due; reserve.TryGetValue(id,out due);
                int total=bag.GetItemCount(id);
                return new { Item=id, Floor=(int)Math.Min(total,due), Total=total,
                    Slots=(total-(int)Math.Min(total,due)-loose[id])/Math.Max(1,LDB.items.Select(id).StackSize)+1 };
            }).OrderByDescending(x=>x.Slots).ThenByDescending(x=>x.Total-x.Floor).ToArray();
            if(spare.Length==0) return false;
            var stores=CompanionLocker.Stores(factory).OrderBy(s=>
                (factory.entityPool[s.entityId].pos-player.position).sqrMagnitude).ToArray();
            foreach(var choice in spare)
            {
                int item=choice.Item;
                int amount=choice.Total-choice.Floor;
                foreach(var s in stores)
                {
                    if(PickupBlocked(s.entityId,tick) || ReactorFuel.Room(s,LDB.items.Select(item))<amount) continue;
                    if(StoreLoose(s,item,amount,choice.Floor)) return true;
                    var point=factory.entityPool[s.entityId].pos;
                    SurfaceWalkMap.Path path;
                    if(!SurfaceWalk.PollPickup(player,point,5f,out path))
                    {
                        Status=summary+"\n동료 창고까지 자재 운반 경로 확인 중";
                        nextTick=tick+1;
                        return true;
                    }
                    if(path==null) continue;
                    walk=new SurfaceWalk(player,path,point,5,8);
                    walkingToBox=s.entityId;
                    Status=summary+"\n가방 정리 · "+LayoutPlanner.ItemName(item)+" 동료 창고로 운반 중";
                    return true;
                }
            }
            if(waiting.Count>0 || stores.Length>=8) return false;
            MallStock.Box depot=null;
            if(!CanFundLocker(reserve))
            {
                if(bag.GetItemCount(CompanionLocker.Chest)>0) return false;
                depot=MallStock.Reserves(factory).Where(b=>b.Item==CompanionLocker.Chest &&
                    !PickupBlocked(b.Entity,tick) && b.Find(factory)!=null && b.PickupCount(factory)>0 &&
                    (excludedBoxes==null || !excludedBoxes.Contains(b.Entity)) && !b.FeedsAnotherLine(factory))
                    .OrderBy(b=>(factory.entityPool[b.Entity].pos-player.position).sqrMagnitude).FirstOrDefault();
                if(depot==null) return false;
                var pos=factory.entityPool[depot.Entity].pos;
                if((pos-player.position).sqrMagnitude>64)
                {
                    SurfaceWalkMap.Path route;
                    if(!SurfaceWalk.PollPickup(player,pos,5f,out route))
                    { nextTick=tick+1; Status=summary+"\n보관함 생산 창고 경로 확인 중"; return true; }
                    if(route==null) return false;
                    walk=new SurfaceWalk(player,route,pos,5,8);
                    walkingToBox=depot.Entity;
                    Status=summary+"\n가방 정리 · 보관함 생산 창고로 이동";
                    return true;
                }
            }
            if(MuzzleClearance.WaitForGround(factory)) { nextTick=tick+1; return true; }
            nextLocker=tick+600;
            lockerJob=BuildLocker(player,depot,steps);
            if(lockerJob==null) return false;
            lockerItem=spare[0].Item; lockerFloor=spare[0].Floor; lockerUnits=spare[0].Total-lockerFloor;
            Status=summary+"\n가방 정리 · "+LayoutPlanner.ItemName(lockerItem)+" 보관 공간 마련 중";
            return true;
        }

        private void AdvanceLocker()
        {
            var job=lockerJob;
            try
            {
                job.Tick();
                Status=summary+"\n가방 정리 · "+job.Status;
                if(!job.Complete) return;
                int entity=job.GetBuiltEntity(job.newLocker);
                if(entity>0 && entity<factory.entityCursor)
                {
                    int k=factory.entityPool[entity].storageId;
                    if(k>0 && k<factory.factoryStorage.storageCursor)
                        StoreLoose(factory.factoryStorage.storagePool[k],lockerItem,lockerUnits,lockerFloor);
                }
                nextLocker=0;
            }
            catch(ProductionSiteUnavailable changed)
            {
                if(job.HasCommittedConstruction) throw;
                job.Dispose();
                lockerJob=null;
                nextLocker=GameMain.gameTick+60;
                FactoryStock.Changed(factory);
                Status=summary+"\n가방 정리 · "+changed.Message+" 다른 보관 위치 확인 중";
            }
            finally
            {
                if(lockerJob!=null && job.Complete) {job.Dispose();lockerJob=null;}
            }
        }
    }
}
