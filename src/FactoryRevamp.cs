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
            internal double Rate;
            internal byte[] Stamp;
            internal int[] Inputs;
            internal bool OriginalStock(StorageComponent box)
            {
                if(box.entityId==Output) return box.grids.All(g=>g.count==0 || g.itemId==Product);
                if(Inputs==null) return box.isEmpty;
                foreach(int item in box.grids.Where(g=>g.count>0).Select(g=>g.itemId).Distinct())
                {
                    int amount=box.GetItemCount(item);
                    bool found=false;
                    for(int i=0;i+2<Inputs.Length;i+=3)
                        if(Inputs[i]==box.entityId && Inputs[i+1]==item && Inputs[i+2]>=amount) found=true;
                    if(!found) return false;
                }
                return true;
            }
            internal bool SameObjects(PlanetFactory factory)
            {
                if(Factory!=factory || factory==null) return false;
                foreach(var e in Paid)
                {
                    if(e.id<=0 || e.id>=factory.entityCursor || FactoryStock.Generation(factory,e.id)<=0) return false;
                    var now=factory.entityPool[e.id];
                    if(now.id!=e.id || now.protoId!=e.protoId || !now.pos.Equals(e.pos) || e.beltId==0 && !now.rot.Equals(e.rot) ||
                        now.storageId!=e.storageId || now.labId!=e.labId || now.assemblerId!=e.assemblerId || now.inserterId!=e.inserterId ||
                        now.beltId!=e.beltId || now.dispenserId!=0) return false;
                }
                return Machine.labId>0 ? !factory.factorySystem.labPool[Machine.labId].researchMode &&
                    factory.factorySystem.labPool[Machine.labId].recipeId==Recipe :
                    Machine.assemblerId>0 && factory.factorySystem.assemblerPool[Machine.assemblerId].recipeId==Recipe;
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
            if(f==null || f.planet==null || f.entityPool==null || f.factorySystem==null || f.entityConnPool==null ||
                job==null || !job.ByCompanion || job.Planet!=f.planet.id || job.StockItem<=0 ||
                job.StockIndex<0 || job.PaidOnly || job.Retiring || job.Resume || job.Parts==null ||
                job.Parts.Length>160 || job.StockIndex>=job.Parts.Length || job.Issued==null || job.Owners==null ||
                job.Owners.Length!=job.Parts.Length || job.Issued.Length!=job.Parts.Length || job.Issued.Any(v=>!v)) return;
            var paid=new List<EntityData>();
            for(int i=0;i<job.Parts.Length;i++)
            {
                int id=job.Owners[i];
                if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id) return;
                var e=f.entityPool[id];
                if(job.Parts[i]==null || job.Parts[i].item==null || job.Parts[i].item.ID!=e.protoId || (job.Parts[i].lpos-e.pos).sqrMagnitude>.01f)return;
                if(e.powerNodeId>0 || e.powerGenId>0)continue;
                if(e.assemblerId<=0 && e.labId<=0 && e.inserterId<=0 && e.storageId<=0 && e.beltId<=0)return;
                paid.Add(e);
            }
            var machines=paid.Where(e=>e.assemblerId>0 || e.labId>0).ToArray();
            if(machines.Length!=1 || paid.Count(e=>e.storageId>0)<2 || paid.Any(e=>e.dispenserId!=0))return;
            var machine=machines[0];
            int output=job.Owners[job.StockIndex],recipe=machine.labId>0 ?
                f.factorySystem.labPool[machine.labId].recipeId : f.factorySystem.assemblerPool[machine.assemblerId].recipeId;
            var source=LDB.recipes.Select(recipe);
            if(source==null || source.Results.Length!=1 || source.Results[0]!=job.StockItem ||
                !paid.Any(e=>e.id==output && e.storageId>0))return;
            var inputs=new List<int>();
            if(f.factoryStorage==null || f.factoryStorage.storagePool==null) return;
            foreach(var e in paid.Where(p=>p.storageId>0 && p.id!=output))
            {
                var box=f.factoryStorage.storagePool[e.storageId];
                if(box==null || box.entityId!=e.id || box.grids==null) return;
                foreach(int item in source.Items.Distinct())
                {
                    int count=box.GetItemCount(item);
                    if(count>0) inputs.AddRange(new[]{e.id,item,count});
                }
            }
            if(machine.labId==0) FactoryStock.RememberLot(f,output,job.StockItem);
            Forget(f,machine.id);
            lots.Add(new Lot{Factory=f,Machine=machine,Product=job.StockItem,Output=output,Recipe=recipe,Paid=paid.ToArray(),
                Rate=job.StockRate,Inputs=inputs.ToArray(),Stamp=FactoryStock.Proof(f,paid.Select(e=>e.id))});
        }

        internal Lot[] FinishedLots(PlanetFactory f)
        {
            return lots.Where(l=>l.Factory==f).ToArray();
        }

        internal void SaveLots(PlanetFactory f,BlockRecord root)
        {
            if(f==null || root==null) return;
            try
            {
                var section=new BlockRecord { Key="spentSites" };
                foreach(var l in FinishedLots(f))
                {
                    if(l.Stamp==null || l.Stamp.Length!=32 || !l.SameObjects(f)) continue;
                    var ids=l.Paid.Select(e=>e.id).ToArray();
                    if(!FactoryStock.ValidProof(f,ids,l.Stamp)) continue;
                    var r=section.Add("lot",ids);
                    r.Bytes=l.Stamp;
                    r.T=new long[]{l.Machine.id,l.Output,l.Product,l.Recipe};
                    r.D=new[]{l.Rate};
                    if(l.Inputs!=null) r.Add("inputs",l.Inputs);
                }
                LegacyCleanup.SaveSites(f,section);
                root.Children.RemoveAll(r=>r.Key=="spentSites");
                root.Children.Add(section);
            }
            catch(Exception ex) { BlockRecord.Drop("spent sites "+ex.Message); }
        }

        internal void LoadLots(PlanetFactory f,BlockRecord root)
        {
            if(f==null || root==null) return;
            var section=root.Get("spentSites");
            if(section==null) return;
            LegacyCleanup.LoadSites(f,section);
            foreach(var r in section.All("lot"))
            try
            {
                if(r.T.Length!=4 || r.D.Length!=1 || r.I.Length>160 || r.I.Distinct().Count()!=r.I.Length ||
                    r.I.Any(id=>FactoryStock.Generation(f,id)<=0) || !FactoryStock.ValidProof(f,r)) continue;
                var paid=r.I.Select(id=>f.entityPool[id]).ToArray();
                var machine=paid.Single(e=>e.assemblerId>0 || e.labId>0);
                var recipe=LDB.recipes.Select((int)r.T[3]);
                if(machine.id!=r.T[0] || paid.Count(e=>e.storageId>0)<2 || !paid.Any(e=>e.id==r.T[1] && e.storageId>0) ||
                    recipe==null || recipe.Results.Length!=1 || recipe.Results[0]!=r.T[2]) continue;
                var lot=new Lot {Factory=f,Machine=machine,Output=(int)r.T[1],Product=(int)r.T[2],Recipe=recipe.ID,
                    Paid=paid,Rate=r.D[0],Stamp=r.Bytes};
                var inputs=r.Get("inputs");
                if(inputs!=null) lot.Inputs=inputs.I;
                if(!lot.SameObjects(f)) continue;
                Forget(f,machine.id);
                lots.Add(lot);
            }
            catch(Exception ex) { BlockRecord.Drop("finished lot "+ex.Message); }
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
            if(LegacyCleanup.BridgeReplaced(f,recipe.Results[0])) return null;
            float reach=worker.mecha.buildArea-1;
            foreach(var lot in lots.Where(l=>l.Factory==f && (machine==0 || l.Machine.protoId==machine) &&
                (l.Product!=recipe.Results[0] || l.Paid.Any(e=>e.beltId>0)) &&
                (l.Machine.pos-worker.position).sqrMagnitude<=reach*reach).OrderByDescending(l=>l.Paid.Length))
            {
                if(lot.Machine.labId>0 || !lot.SameObjects(f) || lot.Paid.Any(e=>LegacyCleanup.Retained(f,e.id) ||
                    FactoryStock.MeteredPart(f,e.id)))continue;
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
                    !lot.SameObjects(actor.factory) || lot.Paid.Any(e=>LegacyCleanup.Retained(actor.factory,e.id)) ||
                    !Replacement.EnoughInput(actor) ||
                    !LandingGround.FitsAfterRecovery(actor.factory,Layout,new HashSet<int>(lot.Paid.Select(e=>e.id)),true))
                    return false;
                LegacyCleanup.CheckBridge(actor.factory,product);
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
                if(lot.Product>0 && recovered.Count>0) CompanionNews.Tell("clean.workshop",lot.Product);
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
                FactoryStock.RememberLot(lot.Factory,output.entityId,product);
                Debug.Log("DSP Layout Planner site search: conversion receipt tick="+GameMain.gameTick+
                    " item="+product+" box="+output.entityId+" held="+output.GetItemCount(product));
                projects.Show(LayoutPlanner.ItemName(lot.Product)+" 공장 리뱀핑 완료 · "+
                    LayoutPlanner.ItemName(product)+" "+output.GetItemCount(product)+"개 입고 확인",600);
            }
        }
    }
}
