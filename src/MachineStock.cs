using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // A finite pickup, never an inlet promise. The change in the output buffer
    // is production minus all withdrawals, including the human player's.
    internal sealed class MachineStock
    {
        private sealed class Meter
        {
            internal long Last,Seen;
            internal int Baseline,Previous,Gain,Outbound,PriorOutbound,Entity,Proto,Recipe,Item;
            internal Vector3 Position;
            internal int[] Buffer;
        }

        private sealed class Survey
        {
            internal long Tick=long.MinValue;
            internal int Cursor;
            internal readonly Dictionary<int,List<int>> Makers=new Dictionary<int,List<int>>();
            internal readonly Dictionary<int,Meter> Readings=new Dictionary<int,Meter>();
        }

        private static readonly ConditionalWeakTable<PlanetFactory,Survey> surveys=new ConditionalWeakTable<PlanetFactory,Survey>();
        private readonly PlanetFactory factory;
        private readonly int index,recipe,proto,opening,dispatch;
        private readonly int[] buffer;
        private readonly Meter reading;
        internal readonly int Entity,Item,Available;
        internal readonly Vector3 Position;

        private MachineStock(PlanetFactory f,int id,Meter sample,int available)
        {
            factory=f;index=id;reading=sample;Entity=sample.Entity;Item=sample.Item;
            recipe=sample.Recipe;proto=sample.Proto;Position=sample.Position;
            buffer=sample.Buffer;opening=buffer[0];Available=available;dispatch=sample.Outbound;
        }

        private static bool Valid(PlanetFactory f,int id,out AssemblerComponent m)
        {
            var sys=f.factorySystem;
            m=default(AssemblerComponent);
            if(id<=0 || id>=sys.assemblerCursor || id>=sys.assemblerPool.Length) return false;
            m=sys.assemblerPool[id];
            if(m.id!=id || m.entityId<=0 || m.entityId>=f.entityCursor || m.recipeId<=0 ||
                m.recipeExecuteData==null || m.produced==null || m.produced.Length!=1 ||
                m.recipeExecuteData.products==null || m.recipeExecuteData.products.Length!=1 ||
                m.recipeExecuteData.productCounts==null || m.recipeExecuteData.productCounts.Length!=1 ||
                m.recipeExecuteData.productCounts[0]<=0 ||
                m.recipeType!=ERecipeType.Smelt && m.recipeType!=ERecipeType.Assemble) return false;
            var e=f.entityPool[m.entityId];
            return e.id==m.entityId && e.assemblerId==id && e.protoId>0 && e.stationId==0;
        }

        private static void Sample(PlanetFactory f,Survey sample,long now)
        {
            var sys=f.factorySystem;
            if(sample.Tick!=long.MinValue && now>=sample.Tick && now-sample.Tick<60 && sample.Cursor==sys.assemblerCursor) return;
            sample.Tick=now;sample.Cursor=sys.assemblerCursor;
            foreach(var list in sample.Makers.Values) list.Clear();
            for(int id=1;id<sys.assemblerCursor;id++)
            {
                AssemblerComponent m;
                if(!Valid(f,id,out m)) {sample.Readings.Remove(id);continue;}
                var e=f.entityPool[m.entityId];
                int item=m.recipeExecuteData.products[0],count=m.produced[0];
                Meter v;
                if(!sample.Readings.TryGetValue(id,out v) || v.Entity!=m.entityId || v.Proto!=e.protoId ||
                    v.Recipe!=m.recipeId || v.Buffer!=m.produced || v.Item!=item || !v.Position.Equals(e.pos) ||
                    now<v.Seen || now-v.Seen>600)
                {
                    sample.Readings[id]=v=new Meter{Last=now,Baseline=count,Entity=e.id,Proto=e.protoId,Recipe=m.recipeId,
                        Item=item,Position=e.pos,Buffer=m.produced};
                }
                else if(count<v.Previous)
                {
                    v.Baseline=count;v.Last=now;v.Gain=0;
                }
                else if(now-v.Last>=120)
                {
                    // Unshipped output persists across a slow craft or a trip to the
                    // factory. Only a withdrawal or a change in dispatch cancels it.
                    v.Gain=Math.Min(count,v.Gain+Math.Max(0,count-v.Baseline));
                    v.Baseline=count;v.Last=now;
                }
                v.PriorOutbound=v.Outbound;v.Outbound=0;v.Seen=now;v.Previous=count;
                if(count<=0) continue;
                List<int> makers;
                if(!sample.Makers.TryGetValue(item,out makers)) sample.Makers[item]=makers=new List<int>();
                makers.Add(id);
            }
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if(arm.id!=i) continue;
                Reserve(f,sample,arm.pickTarget,arm);
                if(arm.bidirectional) Reserve(f,sample,arm.insertTarget,arm);
            }
            foreach(var entry in sample.Readings)
            {
                var v=entry.Value;
                if(v.Outbound==v.PriorOutbound) continue;
                v.Gain=0;v.Baseline=v.Previous;v.Last=now;
            }
        }

        private static void Reserve(PlanetFactory f,Survey sample,int entity,InserterComponent arm)
        {
            if(entity<=0 || entity>=f.entityCursor) return;
            Meter v;
            int id=f.entityPool[entity].assemblerId;
            if(id<=0 || !sample.Readings.TryGetValue(id,out v) || entity!=v.Entity ||
                arm.filter!=0 && arm.filter!=v.Item) return;
            v.Outbound+=Math.Max(1,(int)arm.stackInput);
        }

        private static int Free(AssemblerComponent m,int outbound,int gain)
        {
            int count=m.produced[0];
            if(count<=0 || outbound==0) return Math.Max(0,count);
            int batch=m.recipeExecuteData.productCounts[0];
            int limit=m.recipeType==ERecipeType.Smelt ? 100-batch : 9*batch;
            int excess=Math.Max(0,count-Math.Max(batch,outbound));
            return count>limit && !m.replicating && m.time>=m.recipeExecuteData.timeSpend ? excess :
                Math.Min(excess,gain);
        }

        internal static void Observe(PlanetFactory f,long tick)
        {
            PlayerStock.Observe(f,tick);
            if(f!=null && tick%60==0 && f.factorySystem!=null && f.factorySystem.assemblerPool!=null &&
               f.factorySystem.inserterPool!=null && f.factorySystem.assemblerCursor>1)
                Sample(f,surveys.GetOrCreateValue(f),tick);
        }

        internal static MachineStock Find(Player worker,int item,long tick)
        {
            if(!AutomationActor.IsCompanion || worker==null || worker!=AutomationActor.Current ||
               worker.factory==null || item<=0) return null;
            var f=worker.factory; var sys=f.factorySystem;
            if(sys==null || sys.assemblerPool==null || sys.inserterPool==null || sys.assemblerCursor<=1) return null;
            var sample=surveys.GetOrCreateValue(f);
            Sample(f,sample,tick);
            List<int> makers;
            if(!sample.Makers.TryGetValue(item,out makers)) return null;
            MachineStock best=null;
            float score=float.PositiveInfinity;
            foreach(int id in makers)
            {
                var v=sample.Readings[id];
                AssemblerComponent m;
                if(!Valid(f,id,out m) || m.produced!=v.Buffer || m.recipeId!=v.Recipe || m.entityId!=v.Entity ||
                    !f.entityPool[v.Entity].pos.Equals(v.Position) || m.produced[0]<v.Previous ||
                    MatrixBuffers.Reserved(f,v.Entity)) continue;
                int amount=Math.Min(Free(m,v.Outbound,v.Gain),PlayerStock.Free(f,v.Entity,item,m.produced[0]));
                if(amount<=0) continue;
                float distance=(worker.position-v.Position).magnitude;
                float cost=Math.Max(0,distance-8)/Math.Min(32,amount);
                if(cost<score || cost==score && best!=null && amount>best.Available)
                {
                    score=cost;best=new MachineStock(f,id,v,amount);
                }
            }
            return best;
        }

        internal int Take(Player worker,int due)
        {
            if(due<=0 || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                worker.factory!=factory || (worker.position-Position).sqrMagnitude>64) return 0;
            AssemblerComponent m;
            if(!Valid(factory,index,out m) || m.entityId!=Entity || m.recipeId!=recipe || m.produced!=buffer ||
                m.recipeExecuteData.products[0]!=Item || buffer[0]<opening || factory.entityPool[Entity].protoId!=proto ||
                !factory.entityPool[Entity].pos.Equals(Position) || MatrixBuffers.Reserved(factory,Entity)) return 0;
            var sys=factory.factorySystem;
            int reserve=0;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if(arm.id==i && (arm.pickTarget==Entity || arm.bidirectional && arm.insertTarget==Entity) &&
                    (arm.filter==0 || arm.filter==Item)) reserve+=Math.Max(1,(int)arm.stackInput);
            }
            if(reserve!=dispatch || buffer[0]<reading.Previous) return 0;
            int amount=Math.Min(Math.Min(due,Available),Math.Min(Free(m,reserve,reading.Gain),PlayerStock.Free(factory,Entity,Item,buffer[0])));
            if(amount<=0) return 0;
            int moved=SurfaceOutlet.PickFinished(worker,factory,factory.entityPool[Entity],Item,LDB.items.Select(Item),amount);
            if(moved>0)
            {
                reading.Previous=reading.Baseline=buffer[0];
                reading.Gain=Math.Max(0,reading.Gain-moved);reading.Last=reading.Seen;
                reading.Outbound=reserve;
            }
            return moved;
        }
    }
}
