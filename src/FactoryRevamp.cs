using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Only completed companion lots, never an inference from a nearby human
    // building. Survey proposals do not change live buildings or their cargo.
    internal sealed class FactoryRevamp
    {
        internal sealed class Lot
        {
            internal PlanetFactory Factory;
            internal int Product, Recipe, Output;
            internal EntityData Machine;
            internal EntityData[] Paid;
            internal bool SameObjects(PlanetFactory factory)
            {
                if(Factory!=factory || factory==null) return false;
                foreach(var e in Paid)
                {
                    if(e.id<=0 || e.id>=factory.entityCursor) return false;
                    var now=factory.entityPool[e.id];
                    if(now.id!=e.id || now.protoId!=e.protoId || !now.pos.Equals(e.pos) || e.beltId==0 && !now.rot.Equals(e.rot) ||
                        now.storageId!=e.storageId || now.assemblerId!=e.assemblerId || now.inserterId!=e.inserterId ||
                        now.beltId!=e.beltId || now.dispenserId!=0) return false;
                }
                return Machine.assemblerId>0 && factory.factorySystem.assemblerPool[Machine.assemblerId].recipeId==Recipe;
            }
        }

        private readonly List<Lot> lots=new List<Lot>();
        private long expires;
        private string message;
        private Conversion pending;
        internal string Status { get { return GameMain.gameTick<=expires ? message : null; } }
        internal void RecoveryNotice(string reason)
        {
            Show(reason,180);
        }

        private void Show(string text,long duration)
        {
            message=text;
            expires=GameMain.gameTick+duration;
        }

        internal void Record(PlanetFactory f,SavedWork job)
        {
            if(f==null || job==null || !job.ByCompanion || job.Planet!=f.planet.id || job.StockItem<=0 ||
                job.StockIndex<0 || job.PaidOnly || job.Retiring || job.Resume || job.Parts==null ||
                job.Parts.Length>160 || job.StockIndex>=job.Parts.Length || job.Issued.Any(v=>!v)) return;
            var paid=new List<EntityData>();
            for(int i=0;i<job.Parts.Length;i++)
            {
                int id=job.Owners[i];
                if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id) return;
                var e=f.entityPool[id];
                if(job.Parts[i].item.ID!=e.protoId || (job.Parts[i].lpos-e.pos).sqrMagnitude>.01f)return;
                if(e.powerNodeId>0 || e.powerGenId>0)continue;
                if(e.assemblerId<=0 && e.inserterId<=0 && e.storageId<=0 && e.beltId<=0)return;
                paid.Add(e);
            }
            var machines=paid.Where(e=>e.assemblerId>0).ToArray();
            if(machines.Length!=1 || paid.Count(e=>e.storageId>0)<2 || paid.Any(e=>e.dispenserId!=0))return;
            var machine=machines[0];
            int output=job.Owners[job.StockIndex],recipe=f.factorySystem.assemblerPool[machine.assemblerId].recipeId;
            var source=LDB.recipes.Select(recipe);
            if(source==null || source.Results.Length!=1 || source.Results[0]!=job.StockItem ||
                !paid.Any(e=>e.id==output && e.storageId>0))return;
            Forget(f,machine.id);
            lots.Add(new Lot{Factory=f,Machine=machine,Product=job.StockItem,Output=output,Recipe=recipe,Paid=paid.ToArray()});
        }

        internal void Forget(PlanetFactory f,int id)
        {
            if(id>0)lots.RemoveAll(l=>l.Factory==f && l.Paid.Any(e=>e.id==id));
        }

        internal Conversion Quote(Player worker,RecipeProto recipe,int machine,long quantity,double rate)
        {
            if(RemoteIndustry.Current==null || RemoteIndustry.Current.Workshops!=this || worker!=AutomationActor.Current ||
                worker.factory==null || recipe==null || recipe.Results.Length!=1 || quantity<=0 ||
                !GameMain.history.RecipeUnlocked(recipe.ID) || lots.Count==0 || pending!=null) return null;
            var f=worker.factory;
            float reach=worker.mecha.buildArea-1;
            foreach(var lot in lots.Where(l=>l.Factory==f && (machine==0 || l.Machine.protoId==machine) &&
                (l.Product!=recipe.Results[0] || l.Paid.Any(e=>e.beltId>0)) &&
                (l.Machine.pos-worker.position).sqrMagnitude<=reach*reach).OrderByDescending(l=>l.Paid.Length))
            {
                if(!lot.SameObjects(f))continue;
                using(var old=new LegacyCleanup(worker))
                    if(!old.CanRebuild(lot.Paid,lot.Output,lot.Product)) continue;
                var next=CompactWorkshop.Plan(worker,lot.Machine,recipe,lot.Paid,quantity,rate);
                if(next==null) continue;
                var action=new Conversion(this,lot,worker,next,recipe.Results[0]);
                action.Announce();
                return action;
            }
            return null;
        }

        internal sealed class Conversion
        {
            internal readonly BuildPreview[] Layout;
            internal readonly CompactWorkshop Replacement;
            private readonly FactoryRevamp projects;
            private readonly Lot lot;
            private readonly Player actor;
            private readonly int product;
            private readonly long earliest;
            private readonly HashSet<int> recovered=new HashSet<int>();
            private readonly string reason;
            internal Conversion(FactoryRevamp projects,Lot lot,Player worker,CompactWorkshop next,int product)
            {
                this.projects=projects; this.lot=lot; actor=worker;
                this.product=product; Replacement=next; Layout=next.Parts;
                earliest=GameMain.gameTick+90;
                reason=LayoutPlanner.ItemName(lot.Product)+" 공장 리뱀핑 중 · "+
                    LayoutPlanner.ItemName(product)+" 생산 공간 확보";
            }

            internal void Announce(){projects.Show(reason+" · 철거 전 회수품·연결 확인",180);}
            internal bool Ready {get{return GameMain.gameTick>=earliest;}}
            internal bool Started {get{return recovered.Count>0;}}

            internal bool Recover()
            {
                if(!Ready || RemoteIndustry.Current==null || RemoteIndustry.Current.Workshops!=projects ||
                    actor!=AutomationActor.Current || actor.factory!=lot.Factory || !projects.lots.Contains(lot) ||
                    !lot.SameObjects(actor.factory) || !Replacement.EnoughInput(actor) ||
                    !ConstructionClearance.FitsAfterRecovery(actor.factory,Layout,new HashSet<int>(lot.Paid.Select(e=>e.id)),true))
                    return false;
                projects.Show(reason+" · 재고·설비 회수 중",240);
                using(var old=new LegacyCleanup(actor))
                {
                    if(!old.RecoverWorkshop(lot.Paid,lot.Output,lot.Product,id=>{
                        recovered.Add(id);
                        projects.pending=this;
                    }))
                    {
                        Retry();
                        return false;
                    }
                }
                projects.lots.Remove(lot);
                projects.Show(reason+" · "+recovered.Count+"개 회수 · 재설치 중",600);
                return true;
            }

            internal void Retry()
            {
                projects.Show(reason+(Started ? " · 회수 내역 보존 · 재건 경로 재계산 중" :
                    " · 투입·연결 변경으로 기존 공장 유지 · 다른 부지 탐색 중"),450);
            }

            internal void Update(int count,bool receiving)
            {
                projects.Show(reason+(receiving ? " · 첫 입고 확인 중" :
                    " · 재설치 "+count+"/"+Layout.Length+"개"),600);
            }

            internal void Received(StorageComponent output)
            {
                if(projects.pending!=this || output==null || output.GetItemCount(product)<=0) return;
                projects.pending=null;
                projects.Show(LayoutPlanner.ItemName(lot.Product)+" 공장 리뱀핑 완료 · "+
                    LayoutPlanner.ItemName(product)+" "+output.GetItemCount(product)+"개 입고 확인",600);
            }
        }
    }
}
