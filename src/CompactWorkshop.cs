using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Direct storage ports are useful for paid, finite jobs. Keep the old
    // power connection and free the long belt runs on both sides of the row.
    internal sealed class CompactWorkshop
    {
        internal BuildPreview[] Parts;
        internal BuildPreview Output;
        internal List<SurfaceSupply.StockFeeder> Inputs;
        private readonly List<BuildPreview> parts=new List<BuildPreview>();
        private readonly HashSet<int> sockets=new HashSet<int>();
        private readonly HashSet<Vector3> used=new HashSet<Vector3>();
        private int attempts;
        private PlanetFactory factory;
        private RecipeProto recipe;
        private ItemProto arm,store;
        private HashSet<int> ignored;
        private Vector3 origin;
        private float reach;
        private double rate;
        private int cycles;

        internal static CompactWorkshop Plan(Player worker,EntityData machine,RecipeProto recipe,
            EntityData[] paid,long quantity,double target)
        {
            var proto=LDB.items.Select(machine.protoId);
            if(!LayoutPlanner.Supports(proto,recipe) || recipe.Results.Length!=1 || recipe.Items.Length>3 ||
                recipe.Items.Length==0 || quantity<=0 || quantity>int.MaxValue || target<=0 ||
                target>LayoutPlanner.CyclesPerMinute(proto,recipe)*recipe.ResultCounts[0]+0.0001) return null;
            int ports=recipe.Items.Length+1;
            var boxes=paid.Where(e=>e.storageId>0 && e.protoId==2101).ToArray();
            var arms=paid.Where(e=>e.inserterId>0).GroupBy(e=>e.protoId).Where(g=>g.Count()>=ports)
                .OrderByDescending(g=>g.Key).FirstOrDefault();
            if(boxes.Length<ports || arms==null || proto.prefabDesc.slotPoses==null) return null;
            var plan=new CompactWorkshop {factory=worker.factory,recipe=recipe,origin=worker.position,
                ignored=new HashSet<int>(paid.Select(e=>e.id)),rate=target,reach=worker.mecha.buildArea-1f,
                arm=LDB.items.Select(arms.Key),store=LDB.items.Select(2101),
                Inputs=new List<SurfaceSupply.StockFeeder>(),
                cycles=checked((int)((quantity+recipe.ResultCounts[0]-1)/recipe.ResultCounts[0]))};
            if(plan.store.prefabDesc.slotPoses==null || plan.reach<3 ||
                !plan.EnoughInput(worker))return null;
            var core=Part(proto,machine.pos,machine.rot);
            core.recipeId=recipe.ID;
            plan.parts.Add(core);
            if(!plan.Socket(core,0))return null;
            plan.Parts=plan.parts.ToArray();
            return plan;
        }

        internal bool EnoughInput(Player worker)
        {
            for(int i=0;i<recipe.Items.Length;i++)
            {
                int id=recipe.Items[i];
                var item=LDB.items.Select(id);
                long count=(long)cycles*recipe.ItemCounts[i];
                if(item==null || item.IsFluid || count<=0 || count>worker.package.GetItemCount(id) ||
                    count>item.StackSize*30L) return false;
            }
            return (long)cycles*recipe.ResultCounts[0]<=LDB.items.Select(recipe.Results[0]).StackSize*30L;
        }

        internal static BuildPreview Part(ItemProto proto,Vector3 pos,Quaternion rot)
        {
            return new BuildPreview {item=proto,desc=proto.prefabDesc,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot};
        }

        internal static BuildPreview Link(ItemProto arm,BuildPreview core,BuildPreview chest,ResearchPort link,
            int slot,int boxSlot,bool input,int item)
        {
            Vector3 a=input ? link.Start : link.End, b=input ? link.End : link.Start;
            return new BuildPreview {item=arm,desc=arm.prefabDesc,filterId=item,
                lpos=a,lpos2=b,lrot=Quaternion.LookRotation(b-a,a.normalized),lrot2=Quaternion.LookRotation(a-b,b.normalized),
                input=input ? chest : core,output=input ? core : chest,
                inputFromSlot=input ? boxSlot : slot,inputToSlot=1,outputFromSlot=0,outputToSlot=input ? slot : boxSlot,
                paramCount=1,parameters=new[]{link.Span}};
        }

        private bool Socket(BuildPreview core,int index)
        {
            bool inbound=index<recipe.Items.Length;
            int id=inbound ? recipe.Items[index] : recipe.Results[0];
            int units=inbound ? recipe.ItemCounts[index] : recipe.ResultCounts[0];
            double demand=rate*units/recipe.ResultCounts[0];
            var slots=core.desc.slotPoses;
            var storage=store.prefabDesc.slotPoses;
            var planet=factory.planet;
            // Opposite sides first. Try side ports when the old belt occupied
            // a corner or when more than one material must reach the machine.
            var preferred=index==0 ? -Vector3.right : !inbound ? Vector3.right : index==1 ? Vector3.back : Vector3.forward;
            foreach(int i in Enumerable.Range(0,slots.Length).OrderByDescending(i=>Vector3.Dot(slots[i].forward,preferred)))
            {
                if(sockets.Contains(i))continue;
                for(int j=0;j<storage.Length;j++)
                foreach(float gap in ResearchPort.FacilityGaps(planet,core.lpos,core.lrot*slots[i].forward))
                {
                    if(attempts>=256)return false;
                    ResearchPort link;
                    if(!ResearchPort.TryConnect(planet,core.lpos,core.lrot,slots[i],storage[j],gap,out link) ||
                        used.Contains(link.Storage) || (link.Storage-origin).sqrMagnitude>reach*reach ||
                        LayoutPlanner.SorterPerMinute(arm,link.Span)+0.0001<demand) continue;
                    attempts++;
                    var chest=Part(store,link.Storage,link.Facing);
                    var sorter=Link(arm,core,chest,link,i,j,inbound,id);
                    if(!RemoteMineSite.Dry(factory,chest) || !RemoteMineSite.Dry(factory,sorter)) continue;
                    parts.Add(chest);
                    parts.Add(sorter);
                    if(ConstructionClearance.FitsAfterRecovery(factory,parts.ToArray(),ignored,false))
                    {
                        if(!inbound) { Output=chest;return true; }
                        sockets.Add(i);
                        used.Add(link.Storage);
                        Inputs.Add(new SurfaceSupply.StockFeeder{Storage=chest,Item=id,Count=checked(cycles*units),
                            PerMinute=demand,PlannedInput=cycles*units});
                        if(Socket(core,index+1))return true;
                        Inputs.RemoveAt(Inputs.Count-1);
                        sockets.Remove(i);
                        used.Remove(link.Storage);
                    }
                    parts.RemoveRange(parts.Count-2,2);
                }
            }
            return false;
        }
    }
}
