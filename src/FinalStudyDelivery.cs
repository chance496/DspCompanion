using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Short, local transfers between stopped labs commissioned by this companion.
    // A quote contains no writes. Recompute at the depot after any walk.
    internal sealed class FinalStudyDelivery
    {
        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<Vector3,int>>> installed =
            new ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<Vector3,int>>>();
        private readonly List<LabComponent> labs=new List<LabComponent>();
        private int[] slots;
        private int[][] shift;
        internal static void Record(PlanetFactory factory,int entity)
        {
            if(!AutomationActor.IsCompanion || entity<=0 || entity>=factory.entityCursor) return;
            var e=factory.entityPool[entity];
            if(e.id==entity && e.labId>0 && factory.factorySystem.labPool[e.labId].researchMode)
                installed.GetOrCreateValue(factory)[entity]=Tuple.Create(e.pos,e.labId);
        }

        private static bool ReachableAfterWalk(Vector3 worker,Vector3 box,Vector3 target,float reach)
        {
            // The route can stop eight metres short of the chest on the far side.
            if((worker-box).sqrMagnitude<=64) return (target-worker).sqrMagnitude<=reach*reach;
            return reach>=8 && (target-box).sqrMagnitude<=(reach-8)*(reach-8);
        }

        internal static FinalStudyDelivery Plan(Player worker,TechProto tech,StorageComponent store,long remaining)
        {
            var f=worker.factory;
            Dictionary<int,Tuple<Vector3,int>> own;
            if(f==null || f.factorySystem==null || f.factorySystem.inserterPool==null || f.entityPool==null ||
                store==null || store.entityId<=0 || store.entityId>=f.entityCursor || store.entityId>=f.entityPool.Length ||
                !installed.TryGetValue(f,out own) || tech.Items.Any(id=>store.GetItemCount(id)>0)) return null;
            var sys=f.factorySystem;
            var plan=new FinalStudyDelivery();
            var seen=new HashSet<int>();
            plan.slots=tech.Items.Select(id=>Array.IndexOf(LabComponent.matrixIds,id)).ToArray();
            if(plan.slots.Any(i=>i<0)) return null;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if(arm.id!=i || arm.pickTarget!=store.entityId) continue;
                if(arm.itemCount>0 || arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor || arm.bidirectional ||
                    arm.filter!=0) return null;
                foreach(var lab in LabStack.Members(sys,f.entityPool[arm.insertTarget].labId))
                {
                    if(!seen.Add(lab.id)) continue;
                    float reach=Math.Min(worker.mecha.buildArea,AutoBuilder.SelectRange(f,lab.entityId));
                    if(reach<=0) return null;
                    if(!ReachableAfterWalk(worker.position,f.entityPool[store.entityId].pos,
                        f.entityPool[lab.entityId].pos,reach)) continue;
                    Tuple<Vector3,int> id;
                    if(!lab.researchMode || lab.techId!=tech.ID || lab.replicating || !own.TryGetValue(lab.entityId,out id) ||
                        id.Item2!=lab.id || (f.entityPool[lab.entityId].pos-id.Item1).sqrMagnitude>0.01f ||
                        lab.matrixServed==null || lab.matrixIncServed==null ||
                        plan.slots.Any(c=>c>=lab.matrixServed.Length || c>=lab.matrixIncServed.Length || lab.matrixIncServed[c]!=0))
                        return null;
                    plan.labs.Add(lab);
                }
            }
            if(plan.labs.Count==0) return null;
            var paid=plan.labs.Select(unit=>plan.slots.Select(color=>(long)unit.matrixServed[color]).ToArray()).ToList();
            // Two idle arms can hold a complete batch between them while
            // the mecha still runs. Spend it before taking another batch.
            long usable=ResearchSupply.FundedHashes(tech.ItemPoints,c=>paid.Sum(row=>row[c]));
            plan.shift=ResearchSupply.RedistributeIdle(Math.Min(remaining,usable),tech.ItemPoints,paid.ToArray());
            if(plan.shift==null)
            {
                paid.Add(tech.Items.Select(item=>(long)worker.mecha.lab.itemPoints.GetCount(item)).ToArray());
                plan.shift=ResearchSupply.RedistributeIdle(remaining,tech.ItemPoints,paid.ToArray(),true);
            }
            if(plan.shift==null) return null;
            for(int i=0;i<plan.labs.Count;i++)
                for(int k=0;k<tech.Items.Length;k++)
                if(plan.shift[i][k]>0 && paid[i][k]+plan.shift[i][k]*3600L>ResearchSupply.LabInputLimit) return null;
            return plan;
        }

        internal int Deliver(Player worker,TechProto tech)
        {
            float reach=worker.mecha.buildArea;
            if(!AutomationActor.IsCompanion || worker!=AutomationActor.Current || GameMain.history.currentTech!=tech.ID ||
                labs.Any(l=>!AutoBuilder.WithinSelectRange(worker,l.entityId) ||
                    worker.factory.entityPool[l.entityId].labId!=l.id ||
                    worker.factory.factorySystem==null || worker.factory.factorySystem.labPool==null ||
                l.id<=0 || l.id>=worker.factory.factorySystem.labCursor || l.id>=worker.factory.factorySystem.labPool.Length ||
                worker.factory.factorySystem.labPool[l.id].matrixServed!=l.matrixServed ||
                    (worker.factory.entityPool[l.entityId].pos-worker.position).sqrMagnitude>reach*reach)) return 0;
            // Native lab UI also denominates an unproliferated cube in 3,600 points.
            // All donors are debited before any credit. No statistic or tech state is edited.
            int moved=0;
            foreach(int sign in new[]{-1,1})
                for(int i=0;i<shift.Length;i++)
                    for(int k=0;k<slots.Length;k++)
                    {
                        int amount=shift[i][k];
                        if(Math.Sign(amount)!=sign) continue;
                        if(i==labs.Count) worker.mecha.lab.itemPoints.Alter(tech.Items[k],3600*amount);
                        else labs[i].matrixServed[slots[k]]+=3600*amount;
                        if(amount>0) moved+=amount;
                    }
            return moved;
        }
    }
}
