using System;
using System.Collections.Generic;
using System.Linq;
using Lane = DspLayoutPlanner.FactoryThroughput.Lane;
using Machine = DspLayoutPlanner.FactoryThroughput.Machine;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    internal sealed class FactorySurvey
    {
        internal sealed class Output
        {
            internal int Entity, Item;
            internal double Rate;
            internal int[] Tanks;
            internal bool SharedMine;
        }

        private readonly PlanetFactory factory;
        private readonly FactorySystem system;
        private readonly BeltComponent[] belts;
        private readonly Lane[] lanes;
        private readonly int[] order;
        private readonly Dictionary<int, Machine> machines = new Dictionary<int, Machine>();
        private readonly Dictionary<int, Machine[]> coproducts = new Dictionary<int, Machine[]>();
        private sealed class TankLink
        {
            internal int Id, Head;
            internal Lane In, Out;
        }
        private readonly Dictionary<Lane, TankLink> tankInlets = new Dictionary<Lane, TankLink>();
        private readonly Dictionary<Lane, TankLink> tankOutlets = new Dictionary<Lane, TankLink>();
        private readonly Dictionary<int, int> tankHeads = new Dictionary<int, int>();
        internal MallStock.Box[] Boxes;
        internal readonly Dictionary<Tuple<int, int>, double> StationInputs = new Dictionary<Tuple<int, int>, double>();
        private Dictionary<int, MallStock.Box> boxesByEntity;
        internal readonly Dictionary<Tuple<int, int>, double> ResearchRates = new Dictionary<Tuple<int, int>, double>();
        internal readonly Dictionary<int, double> LauncherRates = new Dictionary<int, double>();
        private readonly List<KeyValuePair<int, FactoryThroughput.Port>> launcherArms = new List<KeyValuePair<int, FactoryThroughput.Port>>();
        private readonly List<KeyValuePair<int, FactoryThroughput.Port>> researchArms = new List<KeyValuePair<int, FactoryThroughput.Port>>();
        internal readonly Dictionary<int, double> BoxRates = new Dictionary<int, double>();
        internal readonly Dictionary<int, double> BoxInletRates = new Dictionary<int, double>();
        internal readonly Dictionary<int, KeyValuePair<int, double>> BoxExports = new Dictionary<int, KeyValuePair<int, double>>();
        private readonly List<KeyValuePair<int, FactoryThroughput.Port>> boxArms = new List<KeyValuePair<int, FactoryThroughput.Port>>();
        internal readonly HashSet<int> FuelBelts = new HashSet<int>();
        internal readonly Dictionary<int, double> ThermalFuel = new Dictionary<int, double>();
        internal readonly Dictionary<Tuple<int,int>, double> GeneratorFeeds = new Dictionary<Tuple<int,int>, double>();
        private readonly List<InserterComponent> boxFuelArms = new List<InserterComponent>();
        private sealed class Export
        {
            internal MallStock.Box Box;
            internal Machine Source;
            internal Lane Lane;
            internal int Arm;
            internal double Draw;
        }
        private readonly List<Export> exports=new List<Export>();
        private readonly List<KeyValuePair<int, FactoryThroughput.Port>> fuelArms = new List<KeyValuePair<int, FactoryThroughput.Port>>();
        private readonly List<int> heads = new List<int>(), tails = new List<int>();
        private readonly HashSet<int> deposits = new HashSet<int>();

        internal FactorySurvey(PlanetFactory factory)
        {
            this.factory = factory;
            system = factory.factorySystem;
            belts = factory.cargoTraffic.beltPool;
            int count = Math.Min(factory.cargoTraffic.beltCursor, belts.Length);
            lanes = new Lane[count];
            order = new int[count];
        }

        // Short-lived reverse index. No traversal result survives an actor boundary.
        internal sealed class InputTrace
        {
            internal readonly Dictionary<int,P.Consumer> Nodes=new Dictionary<int,P.Consumer>();
            internal int Root, Color;
            internal P.Gap Gap;
            internal string Signature;
            internal CompanionSupport.Request Request;
        }

        private ILookup<int,InserterComponent> inbound, outbound;
        private bool Link(int entity,int slot,int expected,bool output)
        {
            bool sends,reverse; int peer,port,back,origin;
            if (!Entity(entity) || !Entity(expected) || slot<0 || slot>=16) return false;
            factory.ReadObjectConn(entity,slot,out sends,out peer,out port);
            if (sends!=output || peer!=expected || port<0 || port>=16) return false;
            factory.ReadObjectConn(peer,port,out reverse,out back,out origin);
            return reverse!=output && back==entity && origin==slot;
        }

        private bool Endpoint(InserterComponent a,int item)
        {
            if (a.id<=0 || !Entity(a.entityId) || a.bidirectional || a.stt<=0 ||
                factory.entityPool[a.entityId].inserterId!=a.id || a.filter!=0 && a.filter!=item ||
                a.itemCount>0 && a.itemId!=item || Power(a.pcId,a.entityId)<.95 ||
                !Entity(a.pickTarget) || !Entity(a.insertTarget)) return false;
            // Conveyor taps have no exclusive building slot. Validate the path and exact offset separately.
            return ArmPort(a.entityId,1,a.pickTarget,a.pickOffset) && ArmPort(a.entityId,0,a.insertTarget,a.insertOffset);
        }
        private bool ArmPort(int arm,int slot,int target,int offset)
        {
            int belt=factory.entityPool[target].beltId;
            if (belt==0) return Link(arm,slot,target,slot==0);
            if (belt<=0 || belt>=lanes.Length || belts[belt].id!=belt || belts[belt].entityId!=target) return false;
            var b=belts[belt];
            if (b.segPathId<=0 || b.segPathId>=factory.cargoTraffic.pathCursor) return false;
            var path=factory.cargoTraffic.GetCargoPath(b.segPathId);
            int at=b.segIndex+b.segPivotOffset+offset;
            if (path==null || path.closed || path.outputPath!=null || at<0 || at>=path.pathLength) return false;
            bool sends; int peer,port;
            factory.ReadObjectConn(arm,slot,out sends,out peer,out port);
            return peer==target && sends==(slot==0) && (port<0 || Link(arm,slot,target,slot==0));
        }
        // -1 is ambiguous or live ingress. Zero is reserved for a proven dry terminal.
        private int Origin(int receiver,int item,out int incoming,System.Text.StringBuilder signature)
        {
            incoming=0;
            var links=inbound[receiver].Where(a=>a.filter==0 || a.filter==item).ToArray();
            if (links.Length==0) return 0;
            if (links.Length!=1 || !Endpoint(links[0],item)) return -1;
            var arm=links[0];
            signature.Append('/').Append(arm.entityId).Append(':').Append(arm.filter).Append(':').Append(arm.pickOffset);
            incoming=arm.itemCount;
            int source=arm.pickTarget;
            int belt=factory.entityPool[source].beltId;
            if (belt>0)
            {
                var visited=new HashSet<int>();
                var cargoIds=new HashSet<int>();
                int pathId=belts[belt].segPathId;
                int end=belts[belt].segIndex+belts[belt].segPivotOffset+arm.pickOffset;
                var path=factory.cargoTraffic.GetCargoPath(pathId);
                source=0;
                while (belt>0)
                {
                    if (belt>=lanes.Length || !visited.Add(belt)) return -1;
                    var b=belts[belt];
                    if (b.id!=belt || !Entity(b.entityId) || factory.entityPool[b.entityId].beltId!=belt ||
                        b.speed<=0 || b.segPathId!=pathId || b.segIndex<0 || b.segLength<=0 ||
                        b.segIndex>path.pathLength-b.segLength || b.leftInputId!=0 || b.rightInputId!=0 ||
                        b.backInputId!=b.mainInputId || outbound[b.entityId].Any(a=>a.id!=arm.id)) return -1;
                    signature.Append('>').Append(b.entityId);
                    foreach (var feed in inbound[b.entityId])
                    {
                        if (source!=0 || !Endpoint(feed,item) || b.segIndex+b.segPivotOffset+feed.insertOffset>end) return -1;
                        incoming+=feed.itemCount;
                        source=feed.pickTarget;
                        signature.Append('/').Append(feed.entityId).Append(':').Append(feed.filter).Append(':').Append(feed.insertOffset);
                    }
                    for (int n=b.segIndex; n<Math.Min(b.segIndex+b.segLength,end+1); ++n)
                    {
                        Cargo cargo; int id,offset;
                        if (!path.GetCargoAtIndex(n,out cargo,out id,out offset) || !cargoIds.Add(id)) continue;
                        if (cargo.item!=item || cargo.stack<=0) return -1;
                        incoming+=cargo.stack;
                    }
                    int previous=b.mainInputId;
                    if (previous==0)
                    {
                        for (int port=1;port<=3;port++)
                        {
                            bool output; int peer,slot;
                            factory.ReadObjectConn(b.entityId,port,out output,out peer,out slot);
                            if (peer==0) continue;
                            if (source!=0 || output || !Link(b.entityId,port,peer,false)) return -1;
                            source=peer;
                        }
                    }
                    else if (previous<0 || previous>=lanes.Length || belts[previous].outputId!=belt ||
                        !Link(belts[previous].entityId,0,b.entityId,true)) return -1;
                    belt=previous;
                }
                if (source==0) return arm.filter==item ? 0 : -1;
            }
            if (!Entity(source)) return -1;
            var e=factory.entityPool[source];
            if (e.storageId>0 && e.storageId<factory.factoryStorage.storageCursor)
            {
                var store=factory.factoryStorage.storagePool[e.storageId];
                if (store==null || store.entityId!=source || store.grids.Any(g=>g.count>0 && g.itemId!=item) ||
                    store.GetItemCount(item)>0 || inbound[source].Any()) return -1;
                return arm.filter==item && FactoryStock.Generation(factory,source)>0 ? 0 : -1;
            }
            // Raw extractors, stations and tanks may resume autonomously. No guaranteed dry gap there.
            if (e.assemblerId<=0 && e.labId<=0) return -1;
            return source;
        }

        private void TraceMachine(InputTrace trace,int entity,int output,int depth,System.Text.StringBuilder signature)
        {
            if (depth>96 || !Entity(entity)) return;
            var e=factory.entityPool[entity];
            P.Consumer prior;
            if (trace.Nodes.TryGetValue(entity,out prior)) { if (prior.Output!=output) prior.Safe=false; return; }
            RecipeExecuteData data; int recipe,pc; int[] served,produced; bool ready;
            if (e.assemblerId>0 && e.assemblerId<system.assemblerCursor)
            {
                var m=system.assemblerPool[e.assemblerId];
                if (m.id!=e.assemblerId || m.entityId!=entity) return;
                recipe=m.recipeId; data=m.recipeExecuteData; pc=m.pcId; served=m.served; produced=m.produced;
                ready=!m.replicating && m.speed>0 && data!=null && m.time<data.timeSpend;
            }
            else if (e.labId>0 && e.labId<system.labCursor && LabStack.BaseEntity(factory,entity)==entity)
            {
                var lab=system.labPool[e.labId];
                if (lab.id!=e.labId || lab.entityId!=entity || lab.researchMode) return;
                recipe=lab.recipeId; data=lab.recipeExecuteData; pc=lab.pcId; served=lab.served; produced=lab.produced;
                ready=!lab.replicating && lab.speed>0 && data!=null && lab.time<data.timeSpend;
                int below=0, next=e.labId;
                foreach (var floor in LabStack.Members(system,e.labId))
                {
                    if (floor.researchMode || floor.recipeId!=recipe || !Entity(floor.entityId) ||
                        factory.entityPool[floor.entityId].labId!=floor.id ||
                        below!=0 && !Link(below,LabStack.TopSlot,floor.entityId,true)) return;
                    below=floor.entityId; next=floor.nextLabId;
                }
                if (next!=0) return;
            }
            else return;
            if (recipe<=0 || data==null || data.timeSpend<=0 || data.requires==null || data.requireCounts==null ||
                data.products==null || data.productCounts==null || data.products.Length!=data.productCounts.Length ||
                data.requires.Length!=data.requireCounts.Length || data.requireCounts.Any(n=>n<=0) ||
                served==null || served.Length<data.requires.Length || produced==null || produced.Length<data.products.Length ||
                !data.products.Contains(output) || data.products.Length>1 && !outbound[entity].Any(a=>a.filter==output)) return;
            long gen=FactoryStock.Generation(factory,entity);
            var node=new P.Consumer(entity,recipe,output,data.requires.ToArray(),data.requireCounts.ToArray(),
                served.ToArray(),new int[data.requires.Length]) { Safe=gen>0,
                Ready=ready && !produced.Any(n=>n>0) && Power(pc,entity)>=.95 };
            trace.Nodes.Add(entity,node);
            signature.Append('|').Append(entity).Append(':').Append(gen).Append(':').Append(recipe);
            for (int i=0;i<node.Items.Length;++i)
            {
                if (node.Served[i]>=node.Counts[i]) continue;
                int source=Origin(entity,node.Items[i],out node.Incoming[i],signature);
                node.Producer[i]=source;
                if (source>0) TraceMachine(trace,source,node.Items[i],depth+1,signature);
            }
        }

        internal IEnumerable<InputTrace> TraceInputs(Player player,int color)
        {
            if (system==null || system.inserterPool==null || system.labPool==null || factory.entityPool==null) yield break;
            var arms=system.inserterPool.Take(system.inserterCursor).Where(a=>a.id>0).ToArray();
            inbound=arms.ToLookup(a=>a.insertTarget);
            outbound=arms.ToLookup(a=>a.pickTarget);
            var roots=new HashSet<int>();
            foreach (var lab in system.labPool.Take(system.labCursor).Where(l=>l.id>0 && l.researchMode &&
                l.techId==GameMain.history.currentTech && Entity(l.entityId)))
            {
                int units;
                int source=Origin(lab.entityId,color,out units,new System.Text.StringBuilder());
                if (source>0 && units==0) roots.Add(source);
            }
            foreach (var lab in system.labPool.Take(system.labCursor).Where(l=>l.id>0 && !l.researchMode &&
                l.recipeExecuteData!=null && l.recipeExecuteData.products!=null && l.recipeExecuteData.products.Contains(color)))
                if (MatrixBuffers.PaidLot(player,lab.entityId,color) || outbound[lab.entityId].Any(a=>Endpoint(a,color) &&
                    factory.entityPool[a.insertTarget].storageId>0 && FactoryStock.Generation(factory,a.insertTarget)>0))
                    roots.Add(lab.entityId);
            foreach (var box in MallStock.OwnedReserves(factory,color))
            {
                int units;
                int source=Origin(box.Entity,color,out units,new System.Text.StringBuilder());
                if (source>0 && units==0) roots.Add(source);
            }
            foreach (int root in roots)
            {
                var trace=new InputTrace { Root=root, Color=color };
                var signature=new System.Text.StringBuilder();
                TraceMachine(trace,root,color,0,signature);
                var gap=trace.Gap=P.FirstGap(trace.Nodes,root);
                if (gap==null || MatrixBuffers.Registered(player,gap.Entity,gap.Recipe,gap.Item)) continue;
                var target=factory.entityPool[gap.Entity];
                if (target.assemblerId<=0) continue; // Production labs retain their dedicated rescue path.
                var machine=system.assemblerPool[target.assemblerId];
                trace.Request=new CompanionSupport.Request { Entity=gap.Entity, Position=target.pos, Item=gap.Item,
                    Recipe=gap.Recipe, Network=factory.powerSystem.consumerPool[machine.pcId].networkId,
                    Demand=3600.0*machine.speed*trace.Nodes[gap.Entity].Counts[gap.Slot]/machine.recipeExecuteData.timeSpend };
                trace.Signature=signature.ToString();
                yield return trace;
            }
        }

        internal Output[] Read(float miningSpeed,Func<StationComponent,int,double> importRate=null)
        {
            return ReadPorts(miningSpeed,importRate,null);
        }

        internal Output[] ReadPorts(float miningSpeed,Func<StationComponent,int,double> importRate,
            Func<StationComponent,int,int,int,double> portRate)
        {
            foreach(int step in PortSteps(miningSpeed,importRate,portRate)) { }
            return Outputs;
        }

        internal Output[] Outputs;
        internal IEnumerable<int> PortSteps(float miningSpeed,Func<StationComponent,int,double> importRate,
            Func<StationComponent,int,int,int,double> portRate,FreightNetwork freight=null)
        {
            int work=0;
            foreach(int step in LaneSteps()) yield return step;
            foreach(int step in TankSteps()) yield return step;
            for (int i = 1; i < system.minerCursor; i++)
            {
                if ((++work & 63)==0) yield return 0;
                ReadMine(i, miningSpeed);
            }
            foreach (int head in heads)
            {
                if ((++work & 15)==0) yield return 0;
                int entity = belts[head].entityId;
                for (int slot = 1; slot <= 3; slot++)
                {
                    bool output; int other, otherSlot;
                    factory.ReadObjectConn(entity, slot, out output, out other, out otherSlot);
                    if (other == 0 || Entity(other) && deposits.Contains(other) &&
                        factory.factorySystem.minerPool[factory.entityPool[other].minerId].insertTarget == entity) continue;
                    int tank;
                    if (!output && tankHeads.TryGetValue(head, out tank) && tank == other) continue;
                    if (!output && Entity(other) && factory.entityPool[other].powerGenId > 0)
                    {
                        double photons = PhotonRate(factory, other);
                        if (photons > 0)
                        {
                            FactoryThroughput.Deposit(lanes[head], order[head], 1208, photons);
                            continue;
                        }
                    }
                    var station = output ? null : StationPort(other, otherSlot, head, IODir.Output);
                    int store = station == null ? -1 : station.slots[otherSlot].storageIdx - 1;
                    if (store >= 0 && store < station.storage.Length && (portRate != null || importRate != null))
                    {
                        int item = station.storage[store].itemId;
                        double rate=0;
                        if (portRate!=null) rate=portRate(station,item,otherSlot,head);
                        else if (freight==null) rate=importRate(station,item);
                        else foreach(int step in freight.ImportSteps(station,item,false,q=>rate=q)) yield return step;
                        if (rate > 0) { FactoryThroughput.Deposit(lanes[head], order[head], item, rate); continue; }
                    }
                    lanes[head].Unknown = true;
                }
            }
            for (int i = 1; i < system.assemblerCursor; i++)
            {
                if ((++work & 15)==0) yield return 0;
                var m = system.assemblerPool[i];
                if (m.id == i && Entity(m.entityId) && factory.entityPool[m.entityId].assemblerId == i)
                    ReadMachine(m.entityId, m.pcId, m.recipeId, m.recipeExecuteData, m.speed, m.speedOverride, m.extraSpeed);
            }
            var stacked = new HashSet<int>();
            for (int i = 1; i < system.labCursor; i++)
            {
                if ((++work & 127)==0) yield return 0;
                if (system.labPool[i].id == i && system.labPool[i].nextLabId > 0)
                {
                    stacked.Add(system.labPool[i].nextLabId);
                }
            }
            for (int i = 1; i < system.labCursor; i++)
            {
                if ((++work & 15)==0) yield return 0;
                var m = system.labPool[i];
                if (m.id != i || m.researchMode || stacked.Contains(i) || !Entity(m.entityId) || factory.entityPool[m.entityId].labId != i)
                    continue;
                ReadMachine(m.entityId, m.pcId, m.recipeId, m.recipeExecuteData, m.speed, m.speedOverride, m.extraSpeed);
                Machine tower;
                if (m.nextLabId == 0 || !machines.TryGetValue(m.entityId, out tower)) continue;
                foreach (var upper in LabStack.Members(system, m.nextLabId))
                {
                    if (upper.researchMode || upper.recipeId != m.recipeId || !Entity(upper.entityId) ||
                        factory.entityPool[upper.entityId].labId != upper.id) break;
                    tower.Cycles += 3600.0 * Math.Floor(Power(upper.pcId, upper.entityId) * upper.speed) / m.recipeExecuteData.timeSpend;
                    tower.MaxCycles += 3600.0 * Math.Max(upper.speed, Math.Max(upper.speedOverride, upper.speed + (double)upper.extraSpeed)) / m.recipeExecuteData.timeSpend;
                }
            }
            var uncertain = new HashSet<Lane>();
            for (int i = 1; i < system.inserterCursor; i++)
            {
                if ((++work & 15)==0) yield return 0;
                var arm = system.inserterPool[i];
                if (arm.id != i || !Entity(arm.entityId) || factory.entityPool[arm.entityId].inserterId != i) continue;
                int put = Belt(arm.insertTarget);
                if (put == 0) continue;
                Machine source = Source(arm.pickTarget, arm.filter);
                if (!arm.bidirectional && source != null)
                    lanes[put].Declare(source.Product);
                else uncertain.Add(lanes[put]);
            }
            foreach(int step in MallStock.ScanSteps(factory, entity => {
                int belt = Belt(entity);
                return belt > 0 && !lanes[belt].Unknown && !uncertain.Contains(lanes[belt]) ? lanes[belt].Item : 0;
            }, b=>Boxes=b)) yield return step;
            boxesByEntity = new Dictionary<int,MallStock.Box>();
            foreach (var box in Boxes)
            {
                if ((++work & 63)==0) yield return 0;
                boxesByEntity.Add(box.Entity,box);
                if (box.Exports<=0) continue;
                machines[box.Entity] = new Machine { Product = box.Item, Yield = 1, Inputs = new[] { box.Item },
                    Counts = new[] { 1 }, Cycles = double.PositiveInfinity, MaxCycles = double.PositiveInfinity };
            }
            for (int i = 1; i < system.inserterCursor; i++)
            {
                if ((++work & 63)==0) yield return 0;
                ReadArm(i);
            }
            if (BufferedScience) ReserveBufferedScience();
            foreach(int step in ExportSteps()) yield return step;
            foreach(int step in CoproductSteps()) yield return step;
            foreach(int step in ConnectSteps()) yield return step;
            var result = new List<Output>();
            foreach (int tail in tails)
            {
                if ((++work & 15)==0) yield return 0;
                Lane lane = lanes[tail];
                double rate = FactoryThroughput.Resolve(lane);
                if (order[tail]>0 && lane.Item==1114) OilEnd(lane,tail);
                int fluid;
                if (!lane.Unknown && order[tail]>0 && needsTank.TryGetValue(lane,out fluid) &&
                    (lane.Item==0 || lane.Item==fluid))
                {
                    var end=factory.entityPool[belts[tail].entityId];
                    var tanks=UpstreamTanks(lane);
                    if (tanks.Length>0 && FactoryStock.Generation(factory,end.id)>0 &&
                        tanks.All(id=>FactoryStock.Generation(factory,id)>0))
                        TankTails.Add(new SurfaceOutlet(end.id,fluid,end.protoId,end.pos,0,tanks));
                }
                if (rate <= 0 || lane.Unknown) continue;
                int entity = belts[tail].entityId;
                bool output; int other, slot;
                factory.ReadObjectConn(entity, 0, out output, out other, out slot);
                var destination = output ? StationPort(other, slot, tail, IODir.Input) : null;
                if (destination != null && destination.storage.Any(s => s.itemId == lane.Item))
                {
                    var key = Tuple.Create(destination.id, lane.Item);
                    double previous;
                    StationInputs.TryGetValue(key, out previous);
                    StationInputs[key] = previous + rate;
                }
                if (other == 0 && order[tail] > 0)
                    result.Add(new Output { Entity = entity, Item = lane.Item, Rate = rate, Tanks = UpstreamTanks(lane),
                        SharedMine=lane.VeinSource && lane.Ports.Any(p=>p.Take && p.Allocated>0) });
            }
            foreach (var entry in boxArms)
            {
                if ((++work & 15)==0) yield return 0;
                var port = entry.Value;
                FactoryThroughput.Resolve(port.Lane);
                if (port.Lane.Unknown || port.Lane.Item != port.Filter || port.Allocated <= 0) continue;
                double current;
                int box = system.inserterPool[factory.entityPool[entry.Key].inserterId].insertTarget;
                BoxInletRates[entry.Key] = port.Allocated;
                BoxRates.TryGetValue(box, out current);
                BoxRates[box] = current + port.Allocated;
            }
            foreach (var arm in researchArms)
            {
                if ((++work & 15)==0) yield return 0;
                var port = arm.Value;
                FactoryThroughput.Resolve(port.Lane);
                if (port.Lane.Unknown || port.Allocated <= 0 || Array.IndexOf(LabComponent.matrixIds, port.Lane.Item) < 0) continue;
                var key = Tuple.Create(arm.Key, port.Lane.Item);
                double previous;
                ResearchRates.TryGetValue(key, out previous);
                ResearchRates[key] = previous + port.Allocated;
            }
            foreach (var arm in launcherArms)
            {
                if ((++work & 15)==0) yield return 0;
                var port = arm.Value;
                FactoryThroughput.Resolve(port.Lane);
                if (port.Lane.Unknown || port.Allocated <= 0 || port.Lane.Item != port.Filter) continue;
                double previous;
                LauncherRates.TryGetValue(arm.Key, out previous);
                LauncherRates[arm.Key] = previous + port.Allocated;
            }
            foreach (var arm in fuelArms)
            {
                if ((++work & 15)==0) yield return 0;
                var port = arm.Value;
                FactoryThroughput.Resolve(port.Lane);
                if (port.Lane.Unknown || port.Lane.Item != port.Filter || port.Allocated <= 0) continue;
                RecordFuel(arm.Key, port.Filter, port.Allocated);
            }
            foreach (var arm in boxFuelArms)
            {
                if ((++work & 15)==0) yield return 0;
                var box = boxesByEntity[arm.pickTarget];
                double inlet;
                if (!BoxRates.TryGetValue(box.Entity, out inlet)) continue;
                double draw = MallStock.Box.FuelDraw(factory, arm);
                double spare = Math.Max(0, inlet - Math.Max(0, box.ReservedExport - draw));
                double armRate = 18000000.0 / arm.stt * Power(arm.pcId, arm.entityId);
                RecordFuel(factory.entityPool[arm.insertTarget].powerGenId, box.Item, Math.Min(draw, Math.Min(armRate, spare)));
            }
            Outputs=result.ToArray();
        }

        internal bool BufferedScience;

        // Quote against backed-up science only for another matrix row. No
        // inventory is converted to a rate. Upstream production still has
        // to resolve through powered arms, all ingredients and actual belts.
        private void ReserveBufferedScience()
        {
            var buffered=new HashSet<Lane>();
            foreach (var entry in boxArms)
            {
                var arm=system.inserterPool[factory.entityPool[entry.Key].inserterId];
                MallStock.Box box;
                if (!boxesByEntity.TryGetValue(arm.insertTarget,out box) || box.Exports!=0 ||
                    (box.Item!=6003 && box.Item!=6004) || !FactoryStock.MatrixPart(factory,box.Entity) ||
                    !FactoryStock.MatrixPart(factory,entry.Key) || entry.Value.Lane.Unknown) continue;
                int held,capacity;
                if (box.ProductCapacity(box.Find(factory),LDB.items.Select(box.Item).StackSize,out held,out capacity)
                    && held>=2000 && held*2>=capacity) buffered.Add(entry.Value.Lane);
            }
            foreach (var pair in machines)
            {
                var m=pair.Value;
                if (m.Diverted || !buffered.Contains(m.Destination) ||
                    !FactoryStock.MatrixPart(factory,pair.Key) || factory.entityPool[pair.Key].labId<=0) continue;
                // Keep half the original reader supply and its entire belt.
                // The downstream tap can only take what those arms pass on.
                m.MaxCycles*=.5;
                m.Cycles=Math.Min(m.Cycles,m.MaxCycles);
            }
        }

        private void ReserveExports()
        {
            foreach(int step in ExportSteps()) { }
        }

        private IEnumerable<int> ExportSteps()
        {
            int work=0;
            if (exports.Count==0) yield break;
            var closed=new HashSet<Lane>();
            foreach (int tail in tails)
            {
                if ((++work & 63)==0) yield return 0;
                bool output; int other,slot;
                factory.ReadObjectConn(belts[tail].entityId,0,out output,out other,out slot);
                if (other==0 && !tankInlets.ContainsKey(lanes[tail])) closed.Add(lanes[tail]);
            }
            var privateDraws=new Dictionary<int,double>();
            foreach (var export in exports)
            {
                if ((++work & 63)==0) yield return 0;
                var box=export.Box;
                if (box.UnfilteredExport || !closed.Contains(export.Lane)) continue;
                double recipe=export.Lane.RecipeDraw(box.Item,export.Draw);
                double demand=SurfaceSupply.SharedDepot.AssignedDraw(factory,box,export.Arm,export.Lane,recipe);
                if (demand>=export.Draw) continue;
                // An allocated slice is private to this paid branch. The
                // general box survey must retain the physical recipe debit.
                box.ReservedExport-=export.Draw-recipe;
                double delta;
                privateDraws.TryGetValue(box.Entity,out delta);
                privateDraws[box.Entity]=delta+recipe-demand;
                export.Draw=demand;
                // Do not offer the same slack both at the box and at the tail.
                foreach (var port in export.Lane.Ports)
                    if (!port.Take && port.Machine==export.Source) port.Rate=Math.Min(port.Rate,demand);
            }
            // All branches must see the final reservations of their siblings.
            foreach (var export in exports)
            {
                if ((++work & 63)==0) yield return 0;
                var box=export.Box;
                if (box.Exports==1) BoxExports[box.Entity]=new KeyValuePair<int,double>(export.Arm,export.Draw);
                else
                {
                    double delta;
                    privateDraws.TryGetValue(box.Entity,out delta);
                    double reserved=box.ReservedExport-delta;
                    export.Source.CompetingDraw=double.IsInfinity(reserved) ? double.PositiveInfinity :
                        Math.Max(0,reserved-export.Draw);
                }
            }
        }

        private void RecordFuel(int generator, int item, double rate)
        {
            if (rate <= 0) return;
            var key = Tuple.Create(generator, item);
            double previous;
            GeneratorFeeds.TryGetValue(key, out previous);
            GeneratorFeeds[key] = previous + rate;
            ThermalFuel.TryGetValue(generator, out previous);
            ThermalFuel[generator] = previous + rate;
        }

        // Resolve already subtracts downstream draws and caps production
        // by powered cycles, hydrogen deliveries and inserter throughput.
        // Stock, a station loop, or a diverted machine is not a return.
        internal static double DirectConversion(Lane lane,Func<int,bool> ownedCollider)
        {
            if (lane==null || lane.Unknown || lane.Item!=1121 || lane.State!=2 ||
                !(lane.Remainder>0) || double.IsInfinity(lane.Remainder)) return 0;
            bool found=false;
            foreach (var p in lane.Ports.Where(p=>!p.Take))
            {
                var m=p.Machine;
                if (m==null || m.Diverted || m.Destination!=lane || m.Product!=1121 ||
                    m.Inputs==null || m.Inputs.Length!=1 || m.Inputs[0]!=1120 ||
                    m.Entity<=0 || !ownedCollider(m.Entity)) return 0;
                found=true;
            }
            return found ? lane.Remainder : 0;
        }

        private static bool SharedReturn(StationComponent hub)
        {
            var owner=RemoteIndustry.Current;
            return owner!=null && owner.LocalRoutes.LocalImport(hub,1121);
        }
        internal double ConversionFlow(StationComponent hub,int tail)
        {
            int belt=Belt(tail);
            if (hub==null || belt<=0 || !tails.Contains(belt)) return 0;
            bool output; int other,slot;
            factory.ReadObjectConn(tail,0,out output,out other,out slot);
            if (!output || StationPort(other,slot,belt,IODir.Input)!=hub ||
                !FreightNetwork.StandingDemand(hub,1121) || StationFeed.HasActive(hub,1121) ||
                !hub.storage.Any(v=>v.itemId==1121 && v.max>0 && v.keepMode==0 &&
                    v.remoteLogic==ELogisticStorage.Demand && (v.localLogic==ELogisticStorage.None || SharedReturn(hub)))) return 0;
            return DirectConversion(lanes[belt],id=>{
                if (FactoryStock.Generation(factory,id)<=0) return false;
                int machine=factory.entityPool[id].assemblerId;
                return machine>0 && system.assemblerPool[machine].recipeId==40;
            });
        }

        internal static double ReturnShare(StationComponent hub,int port,int head,double flow)
        {
            if (hub==null || hub.slots==null || hub.storage==null || head<=0 || port<0 ||
                port>=hub.slots.Length || !(flow>0) || double.IsInfinity(flow)) return 0;
            var socket=hub.slots[port];
            int index=socket.storageIdx-1;
            if (socket.dir!=IODir.Output || socket.beltId!=head || index<0 || index>=hub.storage.Length ||
                hub.storage[index].itemId!=1121 || hub.storage[index].remoteLogic!=ELogisticStorage.Demand ||
                hub.storage[index].localLogic!=ELogisticStorage.None && !SharedReturn(hub) || hub.storage[index].keepMode!=0) return 0;
            if (hub.storage.Count(s=>s.itemId==1121)!=1) return 0;
            int outlets=hub.slots.Count(s=>s.dir==IODir.Output && s.beltId>0 && s.storageIdx==socket.storageIdx);
            return flow/(outlets+(SharedReturn(hub) ? 1 : 0));
        }

        private StationComponent StationPort(int entity, int slot, int belt, IODir dir)
        {
            if (!Entity(entity) || factory.transport == null) return null;
            int id = factory.entityPool[entity].stationId;
            if (id <= 0 || id >= factory.transport.stationCursor) return null;
            var station = factory.transport.stationPool[id];
            return station != null && station.id == id && station.entityId == entity && station.storage != null && station.slots != null &&
                slot >= 0 && slot < station.slots.Length && station.slots[slot].dir == dir && station.slots[slot].beltId == belt ? station : null;
        }

        private void ReadTankPorts()
        {
            foreach(int step in TankSteps()) { }
        }

        private IEnumerable<int> TankSteps()
        {
            int work=0;
            var storage = factory.factoryStorage;
            if (storage == null || storage.tankPool == null) yield break;
            for (int id = 1; id < storage.tankCursor; id++)
            {
                if ((++work & 63)==0) yield return 0;
                var tank = storage.tankPool[id];
                if (tank.id != id || !Entity(tank.entityId) || factory.entityPool[tank.entityId].tankId != id ||
                    tank.lastTankId != 0 || tank.nextTankId != 0 || !tank.inputSwitch) continue;
                var link = new TankLink { Id = id };
                var ports = new[] { tank.belt0, tank.belt1, tank.belt2, tank.belt3 };
                var exports = new[] { tank.isOutput0, tank.isOutput1, tank.isOutput2, tank.isOutput3 };
                bool valid = true;
                for (int slot = 0; slot < ports.Length && valid; slot++)
                {
                    if ((++work & 63)==0) yield return 0;
                    int belt = ports[slot];
                    if (belt == 0) continue;
                    bool output; int other, otherSlot;
                    factory.ReadObjectConn(tank.entityId, slot, out output, out other, out otherSlot);
                    if (belt < 0 || belt >= lanes.Length || lanes[belt] == null || Belt(other) != belt || output != exports[slot])
                        valid = false;
                    else if (output)
                    {
                        if (link.Head != 0 || order[belt] != 0) { valid = false; continue; }
                        link.Head = belt;
                        if (tank.outputSwitch) link.Out = lanes[belt];
                    }
                    else
                    {
                        if (link.In != null || belts[belt].outputId != 0) { valid = false; continue; }
                        link.In = lanes[belt];
                    }
                }
                if (!valid || link.In == null) continue;
                tankInlets[link.In] = link;
                if (link.Out != null)
                {
                    tankHeads[link.Head] = tank.entityId;
                    tankOutlets[link.Out] = link;
                }
            }
        }

        private int[] UpstreamTanks(Lane lane)
        {
            if (!tankOutlets.ContainsKey(lane)) return Array.Empty<int>();
            var entities = new List<int>();
            var seen = new HashSet<Lane>();
            TankLink link;
            while (seen.Add(lane) && tankOutlets.TryGetValue(lane, out link))
            {
                entities.Add(factory.factoryStorage.tankPool[link.Id].entityId);
                lane = link.In;
            }
            return entities.ToArray();
        }

        private void ConnectTanks()
        {
            foreach(int step in ConnectSteps()) { }
        }

        private IEnumerable<int> ConnectSteps()
        {
            int work=0;
            // A full tank may deliver stock immediately, but only an independently supplied
            // input can sustain its outlet. Resolve the inlet before passing its rate downstream.
            var pending = tankInlets.Values.Where(t => t.Out != null).ToList();
            int before;
            do
            {
                before = pending.Count;
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    if ((++work & 63)==0) yield return 0;
                    var link = pending[i]; int item = link.In.Item;
                    if (link.In.Unknown || item <= 0) continue;
                    var tank = factory.factoryStorage.tankPool[link.Id];
                    var fluid = LDB.items.Select(item);
                    if (fluid == null || !fluid.IsFluid || tank.fluidCount > 0 && tank.fluidId != item) continue;
                    var pass = new Machine { Product = item, Yield = 1, Inputs = new[] { item }, Counts = new[] { 1 },
                        Cycles = link.Out.Capacity, MaxCycles = link.Out.Capacity };
                    FactoryThroughput.Pickup(link.In, int.MaxValue, item, link.In.Capacity, pass);
                    FactoryThroughput.Deposit(link.Out, -1, item, link.Out.Capacity, pass);
                    pending.RemoveAt(i);
                }
            } while (pending.Count < before);
            foreach (var link in pending) link.Out.Unknown = true;
        }

        // A tank buys a finite number of cycles. Reprice the same reserve
        // on each survey, even when the production belt has not moved.
        internal const double BufferMinutes=10;
        internal static double DischargeRate(double free,double draw,double minutes)
        {
            return minutes>0 ? Math.Max(0,draw)+Math.Max(0,free)/minutes : 0;
        }
        // Track the physical bank even when it can still discharge at full rate.
        internal sealed class OilBank
        {
            internal SurfaceOutlet End;
            internal int Tank, Grid, Stock, Capacity, Initial;
            internal bool Blocked, Ready, Running=true;
            internal long Since, Sample, Retry;
            internal double Load, Burn, Incoming, Rise, Nominal, Ratio, Output, Draw, Size;
            internal int Pairs=2;
            internal readonly List<int> Plants=new List<int>();

            internal void Measure(OilBank prior,long tick)
            {
                Since=Sample=tick; Initial=Stock;
                if (prior==null || prior.Grid!=Grid || tick<prior.Sample) return;
                Retry=prior.Retry;
                if (prior.Capacity!=Capacity || !Plants.SequenceEqual(prior.Plants) || !Running || !prior.Running) return;
                Since=prior.Since; Initial=prior.Initial;
                double weight=(tick-prior.Sample)/(double)Math.Max(1L,tick-Since);
                Ratio=prior.Ratio+(Ratio-prior.Ratio)*weight;
                Output=prior.Output+(Output-prior.Output)*weight;
                Rise=prior.Rise; Incoming=prior.Incoming; Ready=prior.Ready; Load=prior.Load; Draw=prior.Draw;
                if (tick-Since<3600) return;
                Load=Ratio;
                Draw=Output;
                Rise=(Stock-Initial)*3600d/(tick-Since);
                Incoming=Math.Max(0,Rise+(Draw>0 ? Draw : Plants.Count*Burn*Load));
                Ready=true; Since=tick; Initial=Stock;
            }

            // The plants of a grid share its load. Oil per minute that each plant of the next
            // pair would add, with `count` oil plants standing and `ahead` pairs before it.
            internal double Gain(int count,int ahead)
            {
                double size=Size+2*ahead;
                return size<=0 ? 0 : Burn*Load*Size*Math.Max(0,Size-count)/(size*(size+2));
            }

            internal bool Due(bool shortage)
            {
                if (!Ready || !Running || Stock<=0 || Load<=0 || GameMain.gameTick<Retry ||
                    !shortage && Stock<=Capacity/2) return false;
                // At the ceiling the missing rise sits in stopped output buffers.
                double surplus=Blocked && Stock>=Capacity*.98 ? Math.Max(Nominal,Incoming) : Incoming;
                return (Rise>.5 || Blocked && Stock>=Capacity*.98) && Plants.Count*Burn*Load+.5<surplus;
            }
        }
        internal readonly List<OilBank> OilBanks=new List<OilBank>();
        internal readonly HashSet<Lane> RedRows=new HashSet<Lane>();
        private readonly Dictionary<Lane,OilBank> oilEnds=new Dictionary<Lane,OilBank>();

        private void OilEnd(Lane lane,int tail)
        {
            OilBank bank;
            if (!oilEnds.TryGetValue(lane,out bank) || bank.Grid<=0 || lane.Unknown || lane.Item!=1114) return;
            var ps=factory.powerSystem;
            var net=ps!=null && ps.netPool!=null && bank.Grid<ps.netCursor && bank.Grid<ps.netPool.Length ?
                ps.netPool[bank.Grid] : null;
            var end=factory.entityPool[belts[tail].entityId];
            var tanks=UpstreamTanks(lane);
            if (net==null || net.id!=bank.Grid || tanks.Length==0 || FactoryStock.Generation(factory,end.id)<=0) return;
            foreach (int entity in tanks)
            {
                int id=factory.entityPool[entity].tankId;
                if (id<=0 || id>=factory.factoryStorage.tankCursor || FactoryStock.Generation(factory,entity)<=0) return;
                var t=factory.factoryStorage.tankPool[id];
                if (t.id!=id || t.entityId!=entity || !t.outputSwitch || t.fluidCount>0 && t.fluidId!=1114) return;
                bank.Stock+=t.fluidCount; bank.Capacity+=t.fluidCapacity;
            }
            bank.Tank=tanks[0];
            bank.Ratio=net.energyCapacity>0 ? Math.Min(1,(double)net.energyRequired/net.energyCapacity) : 0;
            var plant=LDB.items.Select(2204);
            if (plant==null || plant.prefabDesc==null) return;
            bank.Burn=ThermalFuelBudget.FullLoad(plant.prefabDesc.useFuelPerTick,LDB.items.Select(1114).HeatValue);
            bank.Size=plant.prefabDesc.genEnergyPerTick>0 ? net.energyCapacity/(double)plant.prefabDesc.genEnergyPerTick : 0;
            foreach (var p in lane.Ports.Where(p=>p.Fuel && p.Filter==1114))
            {
                if (!Entity(p.Picker) || FactoryStock.Generation(factory,p.Picker)<=0) return;
                int arm=factory.entityPool[p.Picker].inserterId;
                if (arm<=0 || arm>=system.inserterCursor) return;
                var a=system.inserterPool[arm];
                if (!Entity(a.insertTarget) || FactoryStock.Generation(factory,a.insertTarget)<=0 ||
                    FactoryStock.Generation(factory,a.pickTarget)<=0) return;
                int id=factory.entityPool[a.insertTarget].powerGenId;
                if (id<=0 || id>=ps.genCursor || bank.Plants.Contains(id)) return;
                var g=ps.genPool[id];
                if (g.id!=id || g.entityId!=a.insertTarget || g.networkId!=bank.Grid) return;
                bank.Plants.Add(id);
                if (g.genEnergyPerTick>0 && g.curFuelId==1114)
                    bank.Output+=bank.Burn*g.generateCurrentTick/g.genEnergyPerTick;
                bank.Running &= g.curFuelId==1114 && g.fuelEnergy>0 || g.fuelId==1114 && g.fuelCount>0;
            }
            bank.End=new SurfaceOutlet(end.id,1114,end.protoId,end.pos,Math.Max(.01,lane.Remainder),tanks);
            OilBanks.Add(bank);
        }

        private readonly Dictionary<Lane,int> needsTank=new Dictionary<Lane,int>();
        internal readonly List<SurfaceOutlet> TankTails=new List<SurfaceOutlet>();
        private readonly HashSet<Machine> consuming=new HashSet<Machine>();

        // Associate a constrained coproduct tail with its own refinery.
        // Look through the actual inlets, including tank and box pass-throughs.
        internal IEnumerable<SurfaceOutlet> ConstrainedTanks(int entity)
        {
            int id=Belt(entity);
            if (id<=0 || id>=lanes.Length || lanes[id]==null) yield break;
            var seen=new HashSet<Lane>();
            var pending=new Stack<Lane>();
            var production=new HashSet<Machine>();
            pending.Push(lanes[id]);
            while (pending.Count>0)
            {
                var lane=pending.Pop();
                if (lane==null || lane.Unknown || !seen.Add(lane)) continue;
                foreach (var p in lane.Ports)
                    if (!p.Take && p.Machine!=null && production.Add(p.Machine))
                        foreach (var inlet in p.Machine.Feeders) pending.Push(inlet.Lane);
            }
            var affected=new HashSet<Lane>();
            foreach (var row in coproducts.Values.Where(g=>g.Any(production.Contains)))
                foreach (var stream in row)
                {
                    if (production.Contains(stream) || stream.Destination==null) continue;
                    Lane tail;
                    Discharge(stream.Destination,stream.Product,out tail);
                    if (tail!=null && needsTank.ContainsKey(tail)) affected.Add(tail);
                }
            foreach (var tank in TankTails)
            {
                int i=Belt(tank.EntityId);
                if (i>0 && affected.Contains(lanes[i])) yield return tank;
            }
        }

        private void LimitCoproducts()
        {
            foreach(int step in CoproductSteps()) { }
        }

        private IEnumerable<int> CoproductSteps()
        {
            int work=0;
            // A refinery cycle creates every product in the same proportions. Each stream
            // can serve a new consumer only while all its siblings can discharge somewhere.
            var limits = new Dictionary<Machine, double>();
            foreach (var entry in coproducts)
            {
                if ((++work & 3)==0) yield return 0;
                var streams = entry.Value;
                int assemblerId = factory.entityPool[entry.Key].assemblerId;
                var drain = new double[streams.Length];
                for (int i = 0; i < streams.Length; i++)
                {
                    if ((++work & 3)==0) yield return 0;
                    var stream = streams[i]; var lane = stream.Destination;
                    if (stream.Diverted || lane == null || lane.Unknown || lane.Item != stream.Product) continue;
                    if (assemblerId > 0)
                    {
                        var machine = system.assemblerPool[assemblerId];
                        // The native assembler keeps a completed cycle pending when one output buffer is full.
                        int limit = machine.recipeType == ERecipeType.Smelt ? 100 - stream.Yield :
                            (machine.recipeType == ERecipeType.Assemble ? 9 : 19) * stream.Yield;
                        if (!machine.replicating && machine.time >= machine.recipeExecuteData.timeSpend && machine.produced[i] > limit &&
                            !tankInlets.ContainsKey(lane)) continue;
                    }
                    Lane tail;
                    double capacity = Discharge(lane,stream.Product,out tail);
                    // Several refineries may discharge into the same bank of tanks.
                    // Allocate its capacity once across all source machines on this belt.
                    double nominal = lane.Ports.Where(p => !p.Take).GroupBy(p => p.Machine)
                        .Sum(g => Math.Min(g.Sum(p => p.Rate), g.Key == null ? double.PositiveInfinity : g.Key.Cycles * g.Key.Yield));
                    if (tail!=null && capacity+.0001<nominal && assemblerId>0 &&
                        system.assemblerPool[assemblerId].recipeId==16 && FactoryStock.Generation(factory,entry.Key)>0)
                        needsTank[tail]=stream.Product;
                    if (tail!=null && stream.Product==1114 && assemblerId>0 && system.assemblerPool[assemblerId].recipeId==16 &&
                        FactoryStock.Generation(factory,entry.Key)>0)
                    {
                        var unit=system.assemblerPool[assemblerId];
                        OilBank bank;
                        if (!oilEnds.TryGetValue(tail,out bank)) oilEnds[tail]=bank=new OilBank();
                        int grid=unit.pcId>0 && unit.pcId<factory.powerSystem.consumerCursor ?
                            factory.powerSystem.consumerPool[unit.pcId].networkId : -1;
                        bank.Grid=bank.Grid==0 || bank.Grid==grid ? grid : -1;
                        bank.Nominal+=stream.Cycles*stream.Yield;
                        bank.Blocked |= unit.produced[i]>19*stream.Yield;
                    }
                    double arms = lane.Ports.Where(p => !p.Take && p.Machine == stream).Sum(p => p.Rate);
                    if (nominal > 0) drain[i] = Math.Min(arms, stream.Cycles * stream.Yield) / stream.Yield * Math.Min(1, capacity / nominal);
                }
                for (int i = 0; i < streams.Length; i++)
                    limits[streams[i]] = Math.Min(streams[i].Cycles, drain.Where((value, j) => j != i).Min());
            }
            foreach (var value in limits) value.Key.Cycles = value.Value;
        }

        // Preserve the scalar query for existing offline callers.
        private double Drain(Lane lane,int item)
        {
            Lane tail;
            return Discharge(lane,item,out tail);
        }

        private double Discharge(Lane lane, int item,out Lane tail)
        {
            tail=null;
            var seen = new HashSet<Lane>();
            var sinks=new HashSet<Machine>();
            double capacity=lane.Capacity, free=0, draw=0;
            while (lane != null && !lane.Unknown && (lane.Item == 0 || lane.Item == item) && seen.Add(lane))
            {
                foreach (var p in lane.Ports.Where(p => p.Take && p.Machine != null && (p.Filter == 0 || p.Filter == item)))
                {
                    int slot = Array.IndexOf(p.Machine.Inputs, item);
                    // A directly fed production row may be between cycles
                    // waiting for this very input. Require a powered inlet for
                    // every other ingredient. Beyond a tank require actual draw.
                    if (slot>=0 && (consuming.Contains(p.Machine) || tail==null &&
                        !double.IsInfinity(p.Machine.Cycles) && p.Machine.Inputs.All(id=>id==item ||
                            p.Machine.Feeders.Any(arm=>arm.Rate>0 && !arm.Lane.Unknown && arm.Lane.Item==id))) &&
                        sinks.Add(p.Machine))
                        draw+=Math.Min(p.Rate,p.Machine.Cycles*p.Machine.Counts[slot]);
                }
                foreach (var arm in boxArms.Where(a => a.Value.Lane == lane && a.Value.Filter == item && a.Value.Machine == null))
                {
                    int entity = system.inserterPool[factory.entityPool[arm.Key].inserterId].insertTarget;
                    MallStock.Box box; int held, room;
                    if (boxesByEntity.TryGetValue(entity, out box) && box.StockpileRoom(factory, LDB.items.Select(item).StackSize, out held, out room))
                        free+=Math.Min(arm.Value.Rate*BufferMinutes,Math.Max(0,room-held));
                }
                if (item==1114) draw+=lane.Ports.Where(p=>p.Fuel && p.Filter==1114).Sum(p=>Math.Min(p.Rate,p.MaxDraw));
                TankLink link;
                if (!tankInlets.TryGetValue(lane, out link)) break;
                var tank = factory.factoryStorage.tankPool[link.Id];
                var fluid = LDB.items.Select(item);
                if (fluid == null || !fluid.IsFluid || tank.fluidCount > 0 && tank.fluidId != item) break;
                free+=Math.Max(0,tank.fluidCapacity-tank.fluidCount);
                tail=link.Out;
                if (tail==null) break;
                capacity=Math.Min(capacity,DischargeRate(free,draw,BufferMinutes)+tail.Capacity);
                lane=tail;
            }
            return Math.Min(capacity,DischargeRate(free,draw,BufferMinutes));
        }

        private void ReadLanes()
        {
            foreach(int step in LaneSteps()) { }
        }

        private IEnumerable<int> LaneSteps()
        {
            int work=0;
            for (int id = 1; id < lanes.Length; id++)
            {
                if ((++work & 255)==0) yield return 0;
                var first = belts[id];
                if (first.id != id || first.backInputId != 0 || first.leftInputId != 0 || first.rightInputId != 0) continue;
                var lane = new Lane();
                int belt = id, previous = 0, index = 0;
                while (belt > 0 && belt < lanes.Length)
                {
                    if ((++work & 255)==0) yield return 0;
                    var b = belts[belt];
                    int inputs = (b.backInputId == 0 ? 0 : 1) + (b.leftInputId == 0 ? 0 : 1) + (b.rightInputId == 0 ? 0 : 1);
                    if (b.id != belt || lanes[belt] != null || inputs > 1 || b.mainInputId != previous ||
                        !Entity(b.entityId) || factory.entityPool[b.entityId].beltId != belt) break;
                    if (previous == 0) heads.Add(belt);
                    lanes[belt] = lane;
                    order[belt] = index++;
                    lane.Capacity = Math.Min(lane.Capacity, Math.Max(0, b.speed) * 360.0);
                    if (b.outputId == 0) { tails.Add(belt); break; }
                    previous = belt;
                    belt = b.outputId;
                }
            }
        }

        internal bool RecurringMining;

        // GameTick derives speedDamper from the miner's product queue
        // (down to 2% at 50 items). Only discount that reversible throttle
        // when quoting a draining belt, never for an empty or stopped mine.
        internal static double MiningDuty(bool recurring,int queued,double damper)
        {
            if (!recurring || queued<=0 || !(damper>0) || damper>=1) return damper;
            double throttle=Math.Min(1,2.47-2.45*Math.Min(50,queued)/50d);
            return Math.Abs(damper-throttle)<=.0001 ? 1 : damper;
        }

        private void ReadMine(int id, float miningSpeed)
        {
            var m = system.minerPool[id];
            if (m.id != id || !Entity(m.entityId) || factory.entityPool[m.entityId].minerId != id) return;
            int belt = Belt(m.insertTarget);
            if (belt == 0 || factory.entityPool[m.entityId].stationId != 0 || m.type != EMinerType.Vein && m.type != EMinerType.Oil && m.type != EMinerType.Water) return;
            deposits.Add(m.entityId);
            int item = 0, count = 0, smallest = int.MaxValue;
            if (m.type == EMinerType.Water) { item = factory.planet.waterItemId; count = 1; }
            else if (m.veins != null)
            {
                for (int i = 0; i < Math.Min(m.veinCount, m.veins.Length); i++)
                {
                    int vein = m.veins[i];
                    if (vein <= 0 || vein >= factory.veinCursor) continue;
                    var data = factory.veinPool[vein];
                    if (data.id != vein || data.amount <= 0) continue;
                    if (item != 0 && item != data.productId) { lanes[belt].Unknown = true; return; }
                    item = data.productId;
                    smallest = Math.Min(smallest, data.amount);
                    count++;
                }
            }
            double duty=MiningDuty((RecurringMining || AutomationActor.IsCompanion) && m.productId==item,m.productCount,m.speedDamper);
            double speed = Power(m.pcId, m.entityId) * miningSpeed * m.speed * duty;
            double rate = m.period > 0 && count > 0 ? 3600.0 * Math.Floor(speed * count) / m.period : 0;
            if (m.type == EMinerType.Oil && count > 0)
            {
                var scale = (float)(speed / 10000.0);
                rate = ProductionSimulation.OilPerMinute(m.period, scale, smallest, VeinData.oilSpeedMultiplier, 0, 0);
                if (factory.gameData == null || factory.gameData.gameDesc == null || !factory.gameData.gameDesc.isInfiniteResource)
                    rate = ProductionSimulation.OilPerMinute(m.period, scale, smallest, VeinData.oilSpeedMultiplier, 1,
                        (long)Math.Ceiling(rate / 12.0));
            }
            if (m.type==EMinerType.Vein && rate>0) lanes[belt].VeinSource=true;
            FactoryThroughput.Deposit(lanes[belt], order[belt], item, rate);
        }

        private void ReadMachine(int entity, int pc, int recipe, RecipeExecuteData data, int speed, int boosted, int extra)
        {
            if (recipe <= 0 || data == null || data.timeSpend <= 0 || data.products == null || data.products.Length == 0 ||
                data.productCounts == null || data.productCounts.Length != data.products.Length || data.productCounts.Any(n => n <= 0) ||
                data.requires == null || data.requires.Length == 0 || data.requireCounts == null ||
                data.requires.Length != data.requireCounts.Length || data.requireCounts.Any(n => n <= 0)) return;
            double factor = Power(pc, entity);
            var first = machines[entity] = new Machine { Entity=entity, Product = data.products[0], Yield = data.productCounts[0], Inputs = data.requires,
                Counts = data.requireCounts, Cycles = 3600.0 * Math.Floor(factor * speed) / data.timeSpend,
                MaxCycles = 3600.0 * Math.Max(speed, Math.Max(boosted, speed + (double)extra)) / data.timeSpend };
            // Only a powered downstream machine actually processing a cycle
            // is a sink. A pass-through tank or a stopped assembler is not.
            var e=factory.entityPool[entity];
            if (factor>=.95 && (e.assemblerId>0 && system.assemblerPool[e.assemblerId].replicating ||
                e.labId>0 && system.labPool[e.labId].replicating)) consuming.Add(first);
            if (data.products.Length == 1) return;
            var streams = new Machine[data.products.Length]; streams[0] = first;
            for (int i = 1; i < streams.Length; i++)
                streams[i] = new Machine(first.Feeders) { Product = data.products[i], Yield = data.productCounts[i], Inputs = first.Inputs,
                    Counts = first.Counts, Cycles = first.Cycles, MaxCycles = first.MaxCycles };
            coproducts[entity] = streams;
        }

        private Machine Source(int entity, int filter)
        {
            Machine[] streams;
            if (coproducts.TryGetValue(entity, out streams)) return Array.Find(streams, s => s.Product == filter);
            Machine source;
            return machines.TryGetValue(entity, out source) ? source : null;
        }

        private void ReadArm(int id)
        {
            var arm = system.inserterPool[id];
            if (arm.id != id || !Entity(arm.entityId) || factory.entityPool[arm.entityId].inserterId != id) return;
            int pick = Belt(arm.pickTarget), put = Belt(arm.insertTarget);
            Machine source = Source(arm.pickTarget, arm.filter), dest = null;
            if (arm.insertTarget > 0) machines.TryGetValue(arm.insertTarget, out dest);
            double rate = arm.stt > 0 ? 18000000.0 * Power(arm.pcId, arm.entityId) / arm.stt : 0;
            double maxDraw = arm.stt > 0 ? 18000000.0 / arm.stt * Math.Max(1, Math.Max((int)arm.stackInput, (int)arm.stackOutput)) : 0;
            MallStock.Box exporting;
            if (boxesByEntity.TryGetValue(arm.pickTarget, out exporting) && exporting.Item == arm.filter && MallStock.Box.FuelDraw(factory, arm) > 0)
            {
                boxFuelArms.Add(arm);
                return;
            }
            if (!arm.bidirectional && put > 0 && source != null && boxesByEntity.TryGetValue(arm.pickTarget, out exporting))
            {
                if (exporting.Exports>1)
                    source = new Machine(source.Feeders) { Product = exporting.Item, Yield = 1, Inputs = source.Inputs,
                        Counts = source.Counts, Cycles = source.Cycles, MaxCycles = source.MaxCycles };
                exports.Add(new Export { Box=exporting, Source=source, Lane=lanes[put], Arm=arm.entityId,
                    Draw=MallStock.Box.MaximumDraw(arm) });
            }
            Machine[] streams;
            if ((arm.filter == 0 || arm.bidirectional) && coproducts.TryGetValue(arm.pickTarget, out streams))
                foreach (var stream in streams) stream.Diverted = true;
            if (arm.bidirectional && coproducts.TryGetValue(arm.insertTarget, out streams))
                foreach (var stream in streams) stream.Diverted = true;
            if (arm.bidirectional)
            {
                if (pick > 0) lanes[pick].Unknown = true;
                if (put > 0) lanes[put].Unknown = true;
                if (source != null) source.Diverted = true;
                if (dest != null) dest.Diverted = true;
                return;
            }
            if (pick > 0 && !Entity(arm.insertTarget)) lanes[pick].Unknown=true;
            if (pick > 0 && Entity(arm.insertTarget))
            {
                var target = factory.entityPool[arm.insertTarget];
                MallStock.Box box;
                if (target.storageId > 0 && (arm.filter > 0 || boxesByEntity.ContainsKey(target.id)))
                {
                    int item = boxesByEntity.TryGetValue(target.id, out box) ? box.Item : arm.filter;
                    boxArms.Add(new KeyValuePair<int, FactoryThroughput.Port>(arm.entityId,
                        FactoryThroughput.Pickup(lanes[pick], order[pick], item, rate, dest, maxDraw)));
                }
                else if (target.labId > 0 && target.labId < system.labCursor && system.labPool[target.labId].id == target.labId &&
                    system.labPool[target.labId].researchMode && (arm.filter == 0 || Array.IndexOf(LabComponent.matrixIds, arm.filter) >= 0))
                {
                    researchArms.Add(new KeyValuePair<int, FactoryThroughput.Port>(target.id,
                        FactoryThroughput.Pickup(lanes[pick], order[pick], arm.filter, rate, null, maxDraw)));
                }
                else if ((target.siloId > 0 || target.ejectorId > 0) &&
                    LDB.items.Select(target.protoId) != null && LDB.items.Select(target.protoId).prefabDesc != null)
                {
                    var desc = LDB.items.Select(target.protoId).prefabDesc;
                    int ammo = target.siloId > 0 ? desc.siloBulletId : desc.ejectorBulletId;
                    int cycle = target.siloId > 0 ? desc.siloChargeFrame + desc.siloColdFrame : desc.ejectorChargeFrame + desc.ejectorColdFrame;
                    if (ammo > 0 && cycle > 0 && (arm.filter == 0 || arm.filter == ammo))
                    {
                        var port = FactoryThroughput.Pickup(lanes[pick], order[pick], ammo, rate, null, Math.Min(maxDraw, 3600.0 / cycle));
                        launcherArms.Add(new KeyValuePair<int, FactoryThroughput.Port>(target.id, port));
                    }
                    else FactoryThroughput.Pickup(lanes[pick], order[pick], arm.filter, rate, null, maxDraw);
                }
                else if (target.powerGenId > 0 && target.powerGenId < factory.powerSystem.genCursor &&
                    ThermalFuelBudget.FuelFor(target.protoId) != 0)
                {
                    var gen = factory.powerSystem.genPool[target.powerGenId];
                    int fuelId = arm.filter > 0 ? arm.filter : lanes[pick].Item;
                    var fuel = ThermalFuelBudget.Accepts(target.protoId, fuelId) ? LDB.items.Select(fuelId) : null;
                    if (gen.id == target.powerGenId && gen.entityId == target.id && fuel != null && fuel.HeatValue > 0 &&
                        (gen.fuelMask & fuel.FuelType) != 0 && (arm.filter == 0 || arm.filter == fuel.ID))
                    {
                        var port = FactoryThroughput.FuelPickup(lanes[pick], order[pick], fuel.ID, rate,
                            Math.Min(maxDraw, ThermalFuelBudget.FullLoad(gen.useFuelPerTick, fuel.HeatValue)));
                        if (fuel.ID==1114 && arm.filter==1114)
                        {
                            port.Picker=arm.entityId;
                            var net=gen.networkId>0 && gen.networkId<factory.powerSystem.netCursor ?
                                factory.powerSystem.netPool[gen.networkId] : null;
                            if (net!=null && net.energyCapacity>0)
                                port.MaxDraw*=Math.Min(1,(double)net.energyRequired/net.energyCapacity);
                        }
                        FuelBelts.Add(arm.pickTarget);
                        fuelArms.Add(new KeyValuePair<int, FactoryThroughput.Port>(gen.id, port));
                    }
                    else FactoryThroughput.Pickup(lanes[pick], order[pick], arm.filter, rate, null, maxDraw);
                }
                else FactoryThroughput.Pickup(lanes[pick], order[pick], arm.filter, rate, dest, maxDraw).Picker=arm.entityId;
            }
            if (source != null && Entity(arm.insertTarget) && (arm.filter == 0 || arm.filter == source.Product))
            {
                if (put == 0) source.Diverted = true;
                else
                {
                    FactoryThroughput.Deposit(lanes[put], order[put], source.Product, rate, source);
                    if (source.Product==6002 && factory.entityPool[arm.pickTarget].labId>0 &&
                        FactoryStock.Generation(factory,arm.pickTarget)>0) RedRows.Add(lanes[put]);
                }
            }
            else if (put > 0 && source == null && arm.pickTarget != 0) lanes[put].Unknown = true;
        }

        private bool Entity(int id) { return id > 0 && id < factory.entityCursor && factory.entityPool[id].id == id; }

        private int Belt(int entity)
        {
            if (!Entity(entity)) return 0;
            int belt = factory.entityPool[entity].beltId;
            return belt > 0 && belt < lanes.Length && belts[belt].entityId == entity && lanes[belt] != null ? belt : 0;
        }

        private double Power(int pc, int entity)
        {
            return NetworkFraction(factory.powerSystem, pc, entity);
        }

        internal static double PhotonRate(PlanetFactory f, int entity)
        {
            var power=f.powerSystem;
            var e=f.entityPool[entity];
            if (e.id!=entity || e.protoId!=2208 || power==null || e.powerGenId<=0 || e.powerGenId>=power.genCursor) return 0;
            var g=power.genPool[e.powerGenId];
            if (g.id!=e.powerGenId || g.entityId!=entity || !g.gamma || g.productId!=1208 ||
                g.productHeat<=0 || g.capacityCurrentTick<=0) return 0;
            int outputs=0;
            var ports = LDB.items.Select(2208).prefabDesc.portPoses;
            for(int i=0; ports!=null && i<ports.Length; i++)
            {
                int to,slot; bool output;
                f.ReadObjectConn(entity,i,out output,out to,out slot);
                if(output && to>0) outputs++;
            }
            return outputs == 0 ? 0 : 3600.0 * g.capacityCurrentTick / g.productHeat / outputs;
        }

        internal static double NetworkFraction(PowerSystem power, int pc, int entity, double minimum = 0.1)
        {
            if (power == null || pc <= 0 || pc >= power.consumerCursor) return 0;
            var consumer = power.consumerPool[pc];
            if (consumer.id != pc || consumer.entityId != entity || consumer.networkId <= 0 || consumer.networkId >= power.netCursor) return 0;
            var net = power.netPool[consumer.networkId];
            if (net == null || net.id != consumer.networkId || net.energyCapacity <= 0) return 0;
            double ratio = net.energyRequired == 0 ? 1 : net.consumerRatio;
            return ratio < minimum ? 0 : Math.Min(1, ratio);
        }
    }
}
