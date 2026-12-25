using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // A pre-ILS trip needs a finite delivery. An already funded assembly cycle and its
    // exclusive outbound belt are evidence even when the factory has no sustained input.
    internal sealed class ExpeditionReceipts
    {
        private readonly Dictionary<int,long> deadlines = new Dictionary<int,long>();
        private readonly HashSet<int> waiting = new HashSet<int>();
        private long nextCheck;

        internal Dictionary<int,int> Due(Player player, Dictionary<int,int> equipment, long tick)
        {
            if (tick >= nextCheck)
            {
                var missing = equipment.Where(p=>player.package.GetItemCount(p.Key) < p.Value)
                    .ToDictionary(p=>p.Key,p=>p.Value-player.package.GetItemCount(p.Key));
                var eta = DeliveryTicks(player.factory, missing);
                waiting.Clear();
                foreach (var receipt in eta)
                {
                    long stop;
                    if (!deadlines.TryGetValue(receipt.Key,out stop))
                        deadlines.Add(receipt.Key,stop = tick + receipt.Value);
                    if (tick < stop) waiting.Add(receipt.Key);
                }
                nextCheck = tick+30;
            }
            if (waiting.Count==0) return equipment;
            var due = equipment.Where(p=>!waiting.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
            return due.Any(p=>player.package.GetItemCount(p.Key)<p.Value) ? due : new Dictionary<int,int>();
        }

        internal static Dictionary<int,long> DeliveryTicks(PlanetFactory f, Dictionary<int,int> missing)
        {
            var best = new Dictionary<int,long>();
            if (f == null || f.entityPool == null || f.entityCursor <= 1 || missing.Count == 0) return best;
            var sys = f.factorySystem;
            if (sys == null || sys.inserterPool == null || sys.assemblerPool == null) return best;
            // Check actual single-product storage, including bans and currently extractable stock.
            var boxes = MallStock.Reserves(f).Where(b=>missing.ContainsKey(b.Item)).ToArray();
            var stored = boxes.GroupBy(b=>b.Item).ToDictionary(g=>g.Key,g=>g.Sum(b=>(long)b.PickupCount(f)));
            var targets = boxes.Where(b=>{
                int held,capacity;
                return stored[b.Item]<missing[b.Item] && b.StockpileRoom(f,LDB.items.Select(b.Item).StackSize,out held,out capacity) &&
                    capacity-held>=missing[b.Item]-stored[b.Item] && !b.FeedsAnotherLine(f);
            }).ToDictionary(b=>b.Entity);
            if (targets.Count==0) return best;
            var access = new Dictionary<int,bool>();
            var arms = sys.inserterPool.Take(sys.inserterCursor).Where(a=>a.id>0 && a.entityId>0 && a.entityId<f.entityCursor &&
                f.entityPool[a.entityId].id==a.entityId && f.entityPool[a.entityId].inserterId==a.id)
                .ToLookup(a=>a.pickTarget);
            for (int i=1; i<sys.assemblerCursor; i++)
            {
                var unit = sys.assemblerPool[i];
                if (unit.id!=i || unit.entityId<=0 || unit.entityId>=f.entityCursor || f.entityPool[unit.entityId].assemblerId!=i) continue;
                var data = unit.recipeExecuteData;
                if (data==null || data.products==null || data.products.Length!=1 || !stored.ContainsKey(data.products[0]) ||
                    unit.speed<=0 || unit.produced==null) continue;
                int item=data.products[0];
                long need=missing[item]-stored[item];
                if (need<=0) continue;
                double power=FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,unit.entityId);
                int batches=unit.served==null || data.requireCounts==null || data.requireCounts.Length==0 ? 0 :
                    Enumerable.Range(0,data.requireCounts.Length).Select(j=>data.requireCounts[j]>0 ? unit.served[j]/data.requireCounts[j] : 0).Min();
                if(unit.replicating && unit.time < data.timeSpend) batches++;
                long funded=(long)batches*data.productCounts[0]+unit.produced[0];
                var outlets = arms[unit.entityId].Where(a=>a.filter==0 || a.filter==item).ToArray();
                if (outlets.Length != 1) continue;
                foreach (var output in outlets)
                {
                    double sent=Cycle(f,output,item);
                    if(sent<=0 || output.insertTarget<=0 || output.insertTarget>=f.entityCursor) continue;
                    int first=f.entityPool[output.insertTarget].beltId;
                    if(first<=0) continue;
                    // A competing extractor on any traversed tile can take this particular batch.
                    var visited = new HashSet<int>();
                    var cargoIds = new HashSet<int>();
                    long inTransit=output.itemCount;
                    double movement=0;
                    for(int beltId=first;beltId>0 && beltId<f.cargoTraffic.beltCursor && visited.Add(beltId);)
                    {
                        var belt=f.cargoTraffic.beltPool[beltId];
                        if(belt.id!=beltId || belt.speed<=0) break;
                        var path=f.cargoTraffic.GetCargoPath(belt.segPathId);
                        if(path==null) break;
                        bool blocked=false;
                        for(int cell=Math.Max(0,belt.segIndex);cell<Math.Min(path.pathLength,belt.segIndex+belt.segLength);cell++)
                        {
                            Cargo cargo; int id,offset;
                            if(!path.GetCargoAtIndex(cell,out cargo,out id,out offset) || !cargoIds.Add(id)) continue;
                            if(cargo.item!=item) { blocked=true; break; }
                            inTransit+=cargo.stack;
                        }
                        if(blocked) break;
                        movement+=(double)belt.segLength/belt.speed;
                        var exits=arms[belt.entityId].ToArray();
                        if(exits.Length==0) { beltId=belt.outputId; continue; }
                        MallStock.Box box;
                        if(exits.Length!=1 || !targets.TryGetValue(exits[0].insertTarget,out box) || box.Item!=item) break;
                        var inlet=exits[0];
                        double received=Cycle(f,inlet,item);
                        if(received<=0) break;
                        long left=Math.Max(0,need-inTransit-inlet.itemCount);
                        if(funded<left || left>unit.produced[0] && power<=0) break;
                        bool reachable;
                        if (!access.TryGetValue(box.Entity,out reachable))
                        {
                            var player=AutomationActor.Current;
                            var pos=f.entityPool[box.Entity].pos;
                            reachable=player!=null && player.factory==f && ((pos-player.position).sqrMagnitude<=64f ||
                                SurfaceWalk.PickupPath(player,SurfaceGround.Map(f.planet,player.position),pos)!=null);
                            access[box.Entity]=reachable;
                        }
                        if (!reachable) break;
                        double cycles=Math.Ceiling(Math.Max(0,left-unit.produced[0])/(double)data.productCounts[0]);
                        double process=cycles*data.timeSpend/Math.Max(1,unit.speed*power);
                        // Allow both arms to finish their existing return stroke plus the native
                        // belt transit. The absolute deadline never extends if a spool is jammed.
                        long ticks=(long)Math.Ceiling(process+(need+1)*(sent+received)+movement)+60;
                        long prior;
                        if(!best.TryGetValue(item,out prior) || ticks<prior) best[item]=ticks;
                        break;
                    }
                }
            }
            return best;
        }

        private static double Cycle(PlanetFactory f, InserterComponent arm, int item)
        {
            if(arm.bidirectional || arm.stt<=0 || arm.filter!=0 && arm.filter!=item ||
                arm.itemCount>0 && arm.itemId!=item) return 0;
            double power=FactorySurvey.NetworkFraction(f.powerSystem,arm.pcId,arm.entityId);
            return power<=0 ? 0 : arm.stt/(5000.0*power);
        }
    }
}
