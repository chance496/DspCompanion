using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    internal sealed class PowerOffer
    {
        internal readonly P.Step Step;
        internal readonly BuildPreview[] Parts;
        internal readonly Vector3 Stand;
        internal readonly Func<AutoBuilder> Start;
        internal PowerOffer(P.Step step, BuildPreview[] parts, Vector3 stand, Func<AutoBuilder> start)
        { Step=step; Parts=parts; Stand=stand; Start=start; }
    }

    internal sealed partial class PhaseAState
    {
        private readonly HashSet<AutoBuilder> committed=new HashSet<AutoBuilder>();
        internal void Commit(AutoBuilder job,int product)
        {
            committed.Add(job);
            var remaining=job.Unbuilt().Where(p=>p.objId>=0).GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
            HashSet<int> old;
            if (orders.TryGetValue(product,out old))
                foreach (int id in old.Where(id=>!remaining.ContainsKey(id)).ToArray()) Release(product,id);
            foreach (var entry in remaining) Bill(product,entry.Key,entry.Value);
        }
        internal void Unbind(AutoBuilder job,int product)
        {
            if (committed.Remove(job)) Release(product);
        }
        internal IEnumerable<PowerSimulation.Load> Pending(BuildPreview[] except)
        {
            foreach (var p in committed.SelectMany(j=>j.Unbuilt()).Except(except).Where(p=>p.desc.isPowerConsumer))
            {
                var v=LabStack.PowerPosition(Factory,p).normalized*(home.realRadius+.2f);
                yield return new PowerSimulation.Load { Position=new PowerSimulation.Point(v.x,v.y,v.z),
                    Work=Math.Max(p.desc.workEnergyPerTick,p.desc.idleEnergyPerTick) };
            }
        }
        internal int ReservedWind(int grid,AutoBuilder except)
        {
            var ps=Factory.powerSystem;
            var net=ps.netPool[grid];
            if (net==null || net.nodes==null) return 0;
            return committed.Where(j=>j!=except).SelectMany(j=>j.Unbuilt()).Distinct()
                .Count(p=>p.item.ID==2203 && net.nodes.Any(n=>{
                    if (n==null || n.id<=0 || n.id>=ps.nodeCursor) return false;
                    var other=ps.nodePool[n.id];
                    float span=Math.Max(p.desc.powerConnectDistance,other.connectDistance);
                    return (p.lpos-Factory.entityPool[other.entityId].pos).sqrMagnitude<=span*span;
                }));
        }
        internal long ReservedDraw(int grid)
        {
            var ps=Factory.powerSystem;
            var loads=Pending(new BuildPreview[0]);
            // If coverage is unknown, retain the whole reservation.
            if (ps==null || ps.netPool==null || grid<=0 || grid>=ps.netPool.Length || ps.netPool[grid]==null ||
                ps.netPool[grid].nodes==null || ps.nodePool==null) return loads.Sum(l=>l.Work);
            return loads.Where(l=>ps.netPool[grid].nodes.Any(n=>{
                if (n==null || n.id<=0 || n.id>=ps.nodePool.Length) return true;
                var p=ps.nodePool[n.id];
                return l.Position.DistanceSquared(new PowerSimulation.Point(n.x,n.y,n.z))<=p.coverRadius*p.coverRadius;
            })).Sum(l=>l.Work);
        }

        private EntityData stalled;
        private int target, priorTime;
        private long beforeFirm, beforeLoad, nextPower;
        private SiteConflict.Evidence parked;
        private bool checking;
        internal void ResetPower() { target=0; parked=null; checking=false; nextPower=0; }
        internal void RequestPower(int entity,int grid)
        {
            if (!Local(Factory) || entity<=0 || entity>=Factory.entityCursor || grid<=0 || target!=0) return;
            var e=Factory.entityPool[entity];
            var ps=Factory.powerSystem;
            if (e.id!=entity || e.powerConId<=0 || e.powerConId>=ps.consumerCursor || grid>=ps.netCursor ||
                ps.consumerPool[e.powerConId].entityId!=entity || ps.consumerPool[e.powerConId].networkId!=grid) return;
            stalled=e; target=grid;
        }
        private int Timer()
        {
            var sys=Factory.factorySystem;
            if (stalled.assemblerId>0) return sys.assemblerPool[stalled.assemblerId].time;
            if (stalled.labId>0) return sys.labPool[stalled.labId].time;
            return Factory.powerSystem.consumerPool[stalled.powerConId].requiredEnergy>0 ? 1 : 0;
        }
        internal void PowerCompleted()
        {
            if (target>0) { checking=true; nextPower=GameMain.gameTick+120; }
        }
        internal void ParkPower()
        {
            parked=new SiteConflict.Evidence(Factory,new SiteFailure(P.Failure.NoPower,0,0,1,0,target,
                new[]{ThermalFuelBudget.Coal,2201,2203,2204}),new[]{stalled.pos});
        }
        internal bool PowerDue { get { return target>0 && GameMain.gameTick>=nextPower && Local(Factory); } }
        internal int PowerTarget()
        {
            if (target<=0 || !Local(Factory) || GameMain.gameTick<nextPower) return 0;
            nextPower=GameMain.gameTick+120;
            var ps=Factory.powerSystem;
            var e=Factory.entityPool[stalled.id];
            if (e.id!=stalled.id || e.protoId!=stalled.protoId || !e.pos.Equals(stalled.pos) ||
                e.modelIndex!=stalled.modelIndex || e.powerConId!=stalled.powerConId || e.assemblerId!=stalled.assemblerId ||
                e.labId!=stalled.labId || e.powerConId>=ps.consumerCursor || ps.consumerPool[e.powerConId].entityId!=e.id)
            { ResetPower(); return 0; }
            int grid=ps.consumerPool[e.powerConId].networkId;
            if (grid<=0 || grid>=ps.netCursor || ps.netPool==null || grid>=ps.netPool.Length || ps.netPool[grid]==null ||
                ps.netPool[grid].consumers==null || ps.netPool[grid].generators==null) return 0;
            if (grid!=target) { target=grid; parked=null; checking=false; }
            if (parked!=null && !parked.Changed(Factory)) return 0;
            parked=null;
            var net=ps.netPool[grid];
            long firm=SurfacePower.Firm(Factory,net), draw=SurfacePower.Design(Factory,net);
            int time=Timer();
            bool running=FactorySurvey.NetworkFraction(ps,e.powerConId,e.id)>=.95 &&
                (e.assemblerId>0 || e.labId>0 ? time!=priorTime : time>0);
            bool resumed=checking && P.Restored(target,grid,firm-beforeFirm-Math.Max(0,draw-beforeLoad),running);
            if (firm>=P.GridQuote.Required(draw+ReservedDraw(grid)))
            {
                if (resumed) Debug.Log("DSP power-restored grid="+grid+" consumer="+e.id);
                if (!checking || resumed) ResetPower();
                return 0;
            }
            if (checking && firm<=beforeFirm) { ParkPower(); checking=false; return 0; }
            priorTime=time; beforeFirm=firm; beforeLoad=draw; checking=false;
            return grid;
        }
    }

    // Choose the generation site independently of any one consumer.  The
    // ordinary power solver can subsequently extend this grid with just poles.
    internal sealed partial class SurfacePower
    {
        internal PowerOffer Offer;
        internal int FusionOutlet;
        internal static bool JoinsOnly(PlanetFactory f,BuildPreview[] additions,int grid)
        {
            var ps=f.powerSystem;
            if (ps==null || ps.nodePool==null || f.entityPool==null) return additions.Length==0;
            bool attached=false;
            foreach (var p in additions.Where(p=>p.desc.isPowerNode))
            foreach (var n in ps.nodePool.Take(ps.nodeCursor).Where(n=>n.id>0 && n.entityId>0 && n.entityId<f.entityPool.Length))
            {
                float span=Math.Max(n.connectDistance,p.desc.powerConnectDistance);
                if ((p.lpos-f.entityPool[n.entityId].pos).sqrMagnitude>span*span) continue;
                if (n.networkId!=grid) return false;
                attached=true;
            }
            return attached || additions.Length==0;
        }
        // A row away from the consumer is admissible only through a real, powered export.
        // QuoteFuelRow validates the dedicated buffer, every sorter tap and the network of
        // each added plant. Recheck the export when the selected builder actually starts.
        private long proposedLoad;
        internal static int DensePlants(long shortage,long rating)
        {
            if (shortage<=0 || rating<=0) return 0;
            return (int)Math.Min(6,1+(shortage-1)/rating);
        }

        // This quote is short-lived. Only commissioned native generators
        // contribute to Firm. Prefer an unlocked, fueled fusion row over coal.
        internal static bool FundedTie(long surplus,long gap,long live,long required)
        {
            return gap>0 && surplus>=gap && required>0 && live>=PhaseADecisions.GridQuote.Required(required);
        }

        // Commission actual Tesla towers between two paid networks. A surplus
        // on another island is unavailable until DSP joins the two components.
        internal AutoBuilder TieFusion(Player worker,SurfaceOutlet[] known,out int from,out int to)
        {
            from=to=0;
            if (!Scoped || worker.factory!=factory || !GameMain.history.ItemUnlocked(2201)) return null;
            var ps=factory.powerSystem;
            var pole=LDB.items.Select(2201);
            var desc=pole.prefabDesc;
            float reach=worker.mecha.buildArea-2;
            float hop=desc.powerConnectDistance-.35f;
            var margin=firm.Keys.ToDictionary(i=>i,
                i=>firm[i]-P.GridQuote.Required(demand[i]+Phase.ReservedDraw(i)));
            var nodes=Enumerable.Range(1,ps.nodeCursor-1).Select(i=>ps.nodePool[i])
                .Where(n=>n.id>0 && n.entityId>0 && margin.ContainsKey(n.networkId) &&
                    FactoryStock.Generation(factory,n.entityId)>0).ToArray();
            var donors=new HashSet<int>(margin.Keys.Where(i=>margin[i]>0 && ps.netPool[i].generators.Any(g=>
                ps.genPool[g].entityId>0 && factory.entityPool[ps.genPool[g].entityId].protoId==2211 &&
                FactoryStock.Generation(factory,ps.genPool[g].entityId)>0 && FirmCapacity(factory,g)>0)));
            if (donors.Count==0 || hop<=1) return null;
            var sources=nodes.Where(n=>donors.Contains(n.networkId)).ToArray();
            var sinks=nodes.Where(n=>margin[n.networkId]<0).ToArray();
            var pairs=from a in sources from b in sinks
                where FundedTie(margin[a.networkId],-margin[b.networkId],firm[a.networkId]+firm[b.networkId],
                    demand[a.networkId]+demand[b.networkId]+Phase.ReservedDraw(a.networkId)+Phase.ReservedDraw(b.networkId))
                let start=factory.entityPool[a.entityId].pos
                let end=factory.entityPool[b.entityId].pos
                let distance=Vector3.Distance(start,end)
                where distance<=Math.Min(reach*1.5f,hop*9)
                orderby distance
                select new { A=a,B=b,Start=start,End=end,Distance=distance };
            foreach (var pair in pairs.Take(20))
            {
                var layout=new List<BuildPreview>();
                var start=pair.Start;
                var end=pair.End;
                int spans=Math.Max(2,(int)Math.Ceiling(pair.Distance/(hop*.8f)));
                for (int j=1;j<spans;j++)
                {
                    var center=Vector3.Lerp(start,end,1f/(spans-j+1)).normalized*planet.realRadius;
                    var pos=PlanetPowerSites.Near(planet,center,5).OrderBy(x=>(x-center).sqrMagnitude)
                        .FirstOrDefault(x=>(x-start).magnitude<hop && (x-end).magnitude<hop*(spans-j) &&
                            CanPlace(pole,x,layout.ToArray()) &&
                            !existing.Any(n=>n.Network!=pair.A.networkId && n.Network!=pair.B.networkId &&
                            WouldConnect(PowerNode(pole,x),n)));
                    if (pos.sqrMagnitude<1) break;
                    var rot=Maths.SphericalRotation(pos,0);
                    layout.Add(new BuildPreview {item=pole,desc=desc,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot,
                        parameters=new int[0],condition=EBuildCondition.Ok});
                    start=pos;
                }
                if (layout.Count!=spans-1) continue;
                var parts=layout.ToArray();
                if (!Phase.CanBuild(parts) || !LandingGround.Fits(factory,parts) ||
                    !MeetsMargin(new FactoryPowerSite { Production=parts },new BuildPreview[0])) continue;
                Vector3 stand; float walk;
                if (!SurfaceGround.Map(planet,worker.position).TryApproach(layout[layout.Count/2].lpos,6f,out stand,out walk,
                    p=>ConstructionWorksite.CanBuild(p,parts,reach) && parts.All(x=>SurfaceSupply.OutsideFacility(p,x)))) continue;
                from=pair.A.entityId; to=pair.B.entityId;
                return new AutoBuilder(parts,stand,"핵융합 발전망 연결",known,1) { Phase=Phase,CommissioningPower=true };
            }
            return null;
        }
        internal int FusionLimit=6;
        internal int PrimeDistrict(long work,int requested)
        {
            if (!Scoped || work<=0) return 0;
            int grid=requested>0 ? requested : demand.Keys.Where(id=>firm[id]>0)
                .OrderByDescending(id=>demand[id]).FirstOrDefault();
            if (grid<=0 || !demand.ContainsKey(grid) || !firm.ContainsKey(grid) || firm[grid]<=0 ||
                P.GridQuote.Required(demand[grid]+Phase.ReservedDraw(grid)+work)<=firm[grid]) return 0;
            proposedLoad=work;
            return TargetGrid=grid;
        }

        internal PowerOffer QuoteTargetRow(Player worker,SurfaceOutlet[] stock)
        {
            return QuoteTargetRow(worker,stock,0);
        }

        // A new power pole may join multiple existing networks. The simulator
        // assigns each consumer to a component after all such joins. Only
        // one of its real members may host the additional fuel row.
        internal PowerOffer QuoteComponent(Player worker,SurfaceOutlet[] stock,PowerSimulation.Margin debt,
            BuildPreview[] consumer)
        {
            if (!Scoped || debt==null || !debt.Fundable) return null;
            foreach (int grid in debt.Grids.Where(id=>firm.ContainsKey(id) && firm[id]>0)
                .OrderByDescending(id=>firm[id]))
            {
                TargetGrid=grid;
                proposedLoad=debt.Draw;
                var row=QuoteTargetRow(worker,stock,debt.LiveGap);
                if (row==null || !LandingGround.Fits(factory,row.Parts.Concat(consumer).ToArray())) continue;
                var budget=new ConstructionBudget(worker,new SurfaceSupply(planet,GameMain.history,stock));
                long ticks;
                if (AutoBuilder.QuoteRoute(worker,budget,row.Parts,row.Stand,0,out ticks)) return row;
            }
            return null;
        }

        private PowerOffer QuoteTargetRow(Player worker,SurfaceOutlet[] stock,long componentGap)
        {
            int grid=TargetGrid;
            if (!Scoped || grid<=0 || sorters.Length==0 || !demand.ContainsKey(grid) ||
                !firm.ContainsKey(grid) || firm[grid]<=0 || worker.mecha.buildArea<10) return null;
            long gap=componentGap>0 ? componentGap :
                P.GridQuote.Required(demand[grid]+Phase.ReservedDraw(grid)+proposedLoad)-firm[grid];
            if (gap<=0) return null;
            float reach=worker.mecha.buildArea-2;
            long bestGain=0;
            PowerOffer best=null;
            foreach (var line in fuelLines.Where(l=>l.BoxSlot>=0 && l.BoxRate>0 && (FusionOutlet==0 || l.Pickup==FusionOutlet))
                .GroupBy(l=>l.Pickup).Select(g=>g.First())
                .OrderByDescending(l=>proposedLoad>0 ? l.Plant.prefabDesc.genEnergyPerTick : 0)
                .ThenByDescending(l=>l.BoxRate))
            {
                var source=factory.entityPool[line.Pickup];
                long rated=line.Plant.prefabDesc.genEnergyPerTick;
                if (rated<=0 || FactoryStock.Generation(factory,source.id)==0) continue;
                double burn=ThermalFuelBudget.FullLoad(line.Plant.prefabDesc.useFuelPerTick,line.Fuel.HeatValue);
                if (burn<=0) continue;
                int want=proposedLoad>0 ? DensePlants(gap,rated) : (int)Math.Min(5,1+(gap-1)/rated);
                if (line.Plant.ID==2211 && FactoryStock.PowerRods(factory,source.id))
                {
                    int live=FactoryStock.FusionCount(factory),hot;
                    bool recurring=line.StarterGeneration==0 && line.BoxRate>=burn && FusionOutlet==line.Pickup;
                    bool newOutlet=line.StarterGeneration>0 && FusionOutlet==line.Pickup && live>0;
                    if (!FactoryStock.MeasureFusion(factory,recurring || newOutlet,out hot) && live>0) continue;
                    want=recurring ? Math.Min(FusionLimit,FactoryExpansion.HotWave(hot)) :
                        Math.Min(Math.Min(FusionLimit,want),live<3 ? 2 : 6);
                }
                var parts=QuoteFuelRow(source.id,grid,reach,want);
                if (componentGap>0)
                    Debug.Log("DSP Layout Planner site search: fuel row tick="+GameMain.gameTick+" grid="+grid+
                        " box="+line.Pickup+" fuel="+line.Fuel.ID+" rate="+line.BoxRate+" requested="+want+
                        " fits="+(parts==null ? 0 : parts.Count(p=>p.item.ID==line.Plant.ID))+
                        " attached="+(parts!=null && JoinsOnly(factory,parts,grid)));
                if (parts==null || !JoinsOnly(factory,parts,grid) || !Phase.CanBuild(parts)) continue;
                int count=parts.Count(p=>p.item.ID==line.Plant.ID);
                long aux=parts.Where(p=>p.desc.isPowerConsumer)
                    .Sum(p=>Math.Max(p.desc.workEnergyPerTick,p.desc.idleEnergyPerTick));
                if (count*rated<=P.GridQuote.Required(aux) || firm[grid]<aux) continue;
                Vector3 stand; float walk;
                if (!SurfaceGround.Map(planet,worker.position).TryApproach(source.pos,6f,out stand,out walk,
                    point=>ConstructionWorksite.CanBuild(point,parts,reach) &&
                    parts.Where(p=>p.desc.isPowerGen).All(p=>SurfaceSupply.OutsideFacility(point,p)))) continue;
                // A partial wave pays down district debt. Only a fully funded alternative
                // can count as a replacement row on the original component.
                var step=count*rated-P.GridQuote.Required(aux)>=gap ? P.Step.Row : P.Step.District;
                if (step==P.Step.District && Offer!=null) continue;
                long gain=count*rated-P.GridQuote.Required(aux);
                if (gain<=bestGain) continue;
                bestGain=gain;
                best=new PowerOffer(step,parts,stand,()=>{
                    var job=new AutoBuilder(parts,stand,"전력망 "+grid+" 전용 연료 공급·발전 설비 "+count+"대",stock,0.1);
                    long paid=FactoryStock.Generation(factory,source.id);
                    job.KeepPaidFuel=SameChest(factory,source.id,line.Fuel.ID);
                    job.CheckDedicatedExport=box=>{
                        var store=box.Find(factory);
                        return box.Entity==source.id && box.Item==line.Fuel.ID && store!=null &&
                            (box.Item!=1802 || FactoryStock.RodSource(factory,box.Entity,true) &&
                                (box.Exports==0 || paid>0 && FactoryStock.Generation(factory,source.id)==paid &&
                                 SpareRodRow(factory,box,burn))) &&
                            (line.StarterGeneration!=0 ?
                            box.Exports==0 && FactoryStock.Generation(factory,box.Entity)==line.StarterGeneration &&
                            FactoryExpansion.OpeningPlants(store.GetItemCount(box.Item),burn)>=count :
                            ThermalFuelBudget.BufferedUnits(line.Plant.ID,burn,
                            store.GetItemCount(box.Item)-(box.Exports==0 ? 0 : box.Protected),
                            box.SpareExport(FactoryStock.RefillRate(factory,box.Entity)))>=count);
                    };
                    return job;
                });
                if (componentGap==0 || gain>=gap) break;
            }
            return best;
        }
        internal int TargetFuelSize(int grid)
        {
            if (!Scoped || !thermalUnlocked || !demand.ContainsKey(grid) || usableSites>0) return 0;
            long shortage=P.GridQuote.Required(demand[grid]+Phase.ReservedDraw(grid)+proposedLoad)-firm[grid];
            long plant=LDB.items.Select(ThermalFuelBudget.Plant).prefabDesc.genEnergyPerTick;
            return shortage<=0 || plant<=0 ? 0 : (int)Math.Min(5,1+(shortage-1)/plant);
        }

        internal string DistrictSurvey { get; private set; }
        private int usableSites;
        private readonly Dictionary<int,long> retained=new Dictionary<int,long>();
        private long DistrictCapacity(int id)
        {
            long value;
            if(retained.TryGetValue(id,out value)) return value;
            var grid=factory.powerSystem.netPool[id];
            long current=Scoped ? firm[id] : Math.Max(firm[id],grid.energyCapacity);
            var industry=RemoteIndustry.Current;
            if(industry==null) return current;
            long wind=0,owned=0;
            foreach(int g in grid.generators)
            {
                var gen=factory.powerSystem.genPool[g];
                if(gen.id!=g || !gen.wind) continue;
                long capacity=WindCapacity(gen.genEnergyPerTick);
                wind+=capacity;
                if(industry.Wind.Owns(factory,gen.entityId)) owned+=capacity;
            }
            return retained[id]=GridReserve.RetainedCapacity(demand[id],current,wind,owned);
        }

        internal int NewFuelLineSize
        {
            get
            {
                var plant=LDB.items.Select(ThermalFuelBudget.Plant);
                if(plant==null || !thermalUnlocked || usableSites>0) return 0;
                long wind=equipment.Where(IsWind).Select(p=>WindCapacity(p.prefabDesc.genEnergyPerTick)).FirstOrDefault();
                int size=0;
                foreach(var grid in demand)
                {
                    long ready=DistrictCapacity(grid.Key);
                    size=Math.Max(size,ThermalFuelBudget.NewDistrictPlants(grid.Value,ready,
                        plant.prefabDesc.genEnergyPerTick,wind,fuelLines.Length,usableSites));
                }
                return size;
            }
        }
        private sealed class DistrictSite
        {
            internal BuildPreview Plant, Arm;
            internal int Grid, Neighbours, Units;
            internal long Gain, Shortage;
            internal float Distance;
        }

        internal AutoBuilder PlanDistrict(Player worker,SurfaceOutlet[] stock)
        {
            foreach(var order in DistrictSteps(worker,stock)) if(order!=null) return order;
            return null;
        }

        internal IEnumerable<AutoBuilder> DistrictSteps(Player worker,SurfaceOutlet[] stock)
        {
            return SurfaceSupply.SurveySites(DistrictSites(worker,stock),()=>Offer==null);
        }

        private IEnumerable<AutoBuilder> DistrictSites(Player worker,SurfaceOutlet[] stock)
        {
            usableSites=0;
            DistrictSurvey="fuels="+fuelLines.Length;
            DistrictModel=ThermalFuelBudget.Plant;
            var renewable=PlanNatural(worker,stock);
            if(renewable!=null || Offer!=null) { yield return renewable; yield break; }
            if(sorters.Length==0 || fuelLines.Length==0 || worker.mecha.buildArea<9) yield break;
            long wind=equipment.Where(IsWind).Select(p=>WindCapacity(p.prefabDesc.genEnergyPerTick)).FirstOrDefault();
            var system=factory.powerSystem;
            var connected=existing.ToArray();
            float reach=worker.mecha.buildArea-2;
            var choices=new List<DistrictSite>();
            var occupied=new List<Vector3>();
            for(int i=1;i<system.genCursor;i++)
            {
                var g=system.genPool[i];
                if(g.id!=i || g.entityId<=0 || g.entityId>=factory.entityCursor) continue;
                var e=factory.entityPool[g.entityId];
                if(e.id==g.entityId && e.powerGenId==i && ThermalFuelBudget.FuelFor(e.protoId)>0) occupied.Add(e.pos);
            }
            // One machine per pass. Both the free socket and the remaining
            // measured fuel throughput are re-read after each commissioning.
            int pads=0,linked=0;
            foreach(var feed in fuelLines.GroupBy(x=>x.SourceEntity))
            {
                yield return null;
                var line=feed.First();
                if(line.Pickup<=0 || line.Pickup>=factory.entityCursor || factory.entityPool[line.Pickup].id!=line.Pickup ||
                    line.Outlet!=null && !line.Outlet.HasCargo(factory)) continue;
                var center=factory.entityPool[line.Pickup].pos;
                var options=new List<PowerSimulation.Node>();
                var plants=new List<BuildPreview>();
                var arms=new Dictionary<int,BuildPreview>();
                AddThermalSites(new BuildPreview[0],center,reach,connected,options,plants,arms,feed,true);
                pads+=options.Count;
                for(int i=0;i<options.Count;i++)
                {
                    var node=options[i];
                    var networks=connected.Where(n=>WouldConnect(n,node)).Select(n=>n.Network).Distinct().ToArray();
                    if(networks.Length!=1) continue;
                    linked++;
                    int id=networks[0];
                    if (TargetGrid!=0 && id!=TargetGrid) continue;
                    long net=node.Generation-disconnected.Where(l=>l.Position.DistanceSquared(node.Position)<=node.Cover*node.Cover).Sum(l=>l.Work);
                    long current=DistrictCapacity(id);
                    long debt=Scoped ? P.GridQuote.Required(demand[id]+Phase.ReservedDraw(id))-current : 0;
                    long benefit=Scoped ? Math.Min(net,debt) : ThermalFuelBudget.DistrictDemand(demand[id],current,net,wind);
                    if(benefit<=0) continue;
                    var pos=plants[i].lpos;
                    int units=1;
                    if(line.BoxSlot>=0)
                    {
                        var volume=factory.factoryStorage.storagePool[factory.entityPool[line.Pickup].storageId];
                        if(volume==null) continue;
                        double burn=ThermalFuelBudget.FullLoad(line.Plant.prefabDesc.useFuelPerTick,line.Fuel.HeatValue);
                        int held=volume.GetItemCount(line.Fuel.ID);
                        units=Math.Min(ThermalFuelBudget.DistrictSize(demand[id],current,net,wind,line.BoxRate,held,burn),
                            ThermalFuelBudget.BufferedUnits(line.Plant.ID,burn,held,line.BoxRate));
                        if (Scoped) units=Math.Min(ThermalFuelBudget.BufferedUnits(line.Plant.ID,burn,held,line.BoxRate),
                            (int)Math.Min(5,1+(debt-1)/net));
                        if(units<=0) continue;
                    }
                    choices.Add(new DistrictSite { Plant=plants[i],Arm=arms[i],Grid=id,Gain=benefit,Units=units,
                        Shortage=Scoped ? debt : Math.Max(0,demand[id]-current),
                        Neighbours=occupied.Count(p=>(p-pos).sqrMagnitude<=18*18),
                        Distance=(worker.position-pos).sqrMagnitude });
                }
            }
            DistrictSurvey+=" pads="+pads+" linked="+linked+" needed="+choices.Count+" load="+demand.Values.Sum()+" generation="+firm.Values.Sum()+
                (refusedPads>0 ? " refused="+refusedPads : "");
            usableSites=choices.Count;
            if(TargetGrid==0)
                foreach(var row in FuelRowSteps(worker,stock,reach,wind,occupied.Count,choices.Count>0))
                {
                    yield return row;
                    if(row!=null) yield break;
                }
            if(choices.Count==0) yield break;
            var budget=new ConstructionBudget(worker,new SurfaceSupply(planet,GameMain.history,stock));
            var affordable=new Dictionary<int,bool>();
            foreach(var site in choices.OrderByDescending(c=>Math.Min(c.Shortage,c.Gain))
                .ThenByDescending(c=>c.Gain).ThenByDescending(c=>c.Neighbours).ThenByDescending(c=>c.Units)
                .ThenBy(c=>c.Arm.parameters[0]).ThenBy(c=>c.Distance))
            {
                yield return null;
                bool paid;
                int key=site.Plant.item.ID*10000+site.Arm.item.ID;
                if(!affordable.TryGetValue(key,out paid))
                {
                    double price=budget.Estimate(new Dictionary<int,int> { {site.Plant.item.ID,1},{site.Arm.item.ID,1} },out paid);
                    affordable[key]=paid;
                    DistrictSurvey+=" bill="+price.ToString("0.##")+" paid="+paid;
                }
                if(!paid) continue;
                Vector3 stand; float walk;
                var parts=new[]{site.Plant,site.Arm};
                if(!SurfaceGround.TryApproach(planet,worker.position,site.Plant.lpos,6f,out stand,out walk) ||
                    !ConstructionWorksite.CanBuild(stand,parts,reach)) continue;
                if(site.Units>=2)
                {
                    var bill=new Dictionary<int,int>{{site.Plant.item.ID,2},{site.Arm.item.ID,2}};
                    bool pair;
                    budget.Estimate(bill,out pair);
                    DistrictSurvey+=" pairPaid="+pair+" slots="+string.Join(",",choices.Where(c=>c.Arm.inputObjId==site.Arm.inputObjId)
                        .Select(c=>c.Arm.inputFromSlot+"@"+(c.Plant.lpos-site.Plant.lpos).magnitude.ToString("0.#")));
                    if(pair)
                    foreach(var other in choices.Where(p=>p.Grid==site.Grid && p.Units>=2 &&
                        p.Arm.inputObjId==site.Arm.inputObjId && p.Arm.inputFromSlot!=site.Arm.inputFromSlot &&
                        p.Plant.item.ID==site.Plant.item.ID && p.Arm.item.ID==site.Arm.item.ID)
                        .OrderByDescending(p=>(p.Plant.lpos-site.Plant.lpos).sqrMagnitude))
                    {
                        float clearance=Math.Max(PowerSimulation.NodeSpacing,2*Clearance(site.Plant.desc));
                        if((other.Plant.lpos-site.Plant.lpos).sqrMagnitude<clearance*clearance) continue;
                        var combined=new[]{site.Plant,site.Arm,other.Plant,other.Arm};
                        if(!ConstructionWorksite.CanBuild(stand,combined,reach) ||
                            !LandingGround.Fits(factory,combined)) continue;
                        parts=combined;
                        break;
                    }
                }
                if(!SurfaceSupply.KeepsMiners(factory,parts)) continue;
                DistrictSurvey+=" units="+(parts.Length/2)+" planned="+site.Units+" source="+site.Arm.inputObjId;
                string label="연료 공급지 발전소 "+(parts.Length/2)+"대 증설 · "+LayoutPlanner.ItemName(site.Arm.filterId)+
                    " 자동 공급 → 전력망 "+site.Grid+" · 전력탑으로 공장 연결";
                yield return SupplyPower(worker,stock,occupied.Count,parts,stand,label,site.Plant.item,parts.Length/2);
                yield break;
            }
        }

        private AutoBuilder SupplyPower(Player worker,SurfaceOutlet[] stock,int installed,
            BuildPreview[] parts,Vector3 stand,string label,ItemProto plant,int count)
        {
            bool ready=plant.maincraft!=null && plant.maincraft.Handcraft &&
                plant.maincraft.Items.Select((id,i)=>new {id,need=count*plant.maincraft.ItemCounts[i]})
                    .All(x=>worker.package.GetItemCount(x.id)+MallStock.CollectableCount(factory,x.id)>=x.need);
            // A small grid repair must not wait on a whole new sorter
            // industry while the existing labs are short of power.
            bool first=plant.ID==ThermalFuelBudget.Plant &&
                (FactoryStock.InstallationNeeds(factory).CommissionPlant(installed,count,ready) ||
                 Scoped && count<=2 && !GameMain.history.TechUnlocked(1605));
            // Each wave must receive real fuel. A large deficit may still need
            // more waves and is not a reason to bolt on another local wind farm.
            if (Scoped && TargetGrid>0)
            {
                Offer=new PowerOffer(P.Step.District,parts,stand,
                    ()=>new AutoBuilder(parts,stand,label,stock,0.1){CommissioningPower=first});
                return null;
            }
            return new AutoBuilder(parts,stand,label,stock,0.1){CommissioningPower=first};
        }
    }

    internal sealed partial class FactoryExpansion
    {
        internal bool PendingFuel { get { return heldRows[0]!=null; } }
        private bool fusionLine;
        private bool primingRods;
        private int starterAttempts;
        private long starterRetry;
        internal bool FuelConstruction { get { return fusionLine || primingRods || district && item==2211; } }
        internal bool StarterDue { get { return starterAttempts<2 && GameMain.gameTick>=starterRetry; } }
        internal bool OpeningDue { get { return GameMain.gameTick>=nextFusion && (StarterDue || starterAwaiting); } }
        internal bool FuelDue { get { return PendingFuel || GameMain.gameTick>=nextFusion; } }
        private int failedLines;
        private bool retrySmall;
        private bool starterPaid;
        private int freshFuelBox;
        private long freshFuelKey,freshFuelAt;
        internal static bool CommissionWindow(long receipt,long tick,long generation,long live)
        {
            return receipt>0 && tick>=receipt && tick-receipt<18000 &&
                generation>0 && live==generation;
        }

        // The terminal work identifies one actual, privately owned r41
        // chest. A time window cannot award a rate or install a machine.
        internal bool FollowFuel(PlanetFactory f,long tick)
        {
            return freshFuelBox>0 && CommissionWindow(freshFuelAt,tick,freshFuelKey,
                FactoryStock.Generation(f,freshFuelBox)) && FactoryStock.PowerRods(f,freshFuelBox);
        }

        private void TrackRods(PlanetFactory f,SavedWork terminal)
        {
            freshFuelBox=0;
            if (terminal==null || terminal.Owners==null || !terminal.ByCompanion) return;
            foreach (int id in terminal.Owners)
            {
                if (!FactoryStock.PowerRods(f,id) || f.entityPool[id].storageId<=0) continue;
                if (freshFuelBox>0) { freshFuelBox=0; return; }
                freshFuelBox=id;
                freshFuelKey=FactoryStock.Generation(f,id);
                freshFuelAt=GameMain.gameTick;
            }
        }
        private bool starterAwaiting,ignitionRow;
        internal bool PaidIgnition
        {
            get { return (starterPaid || starterAwaiting || freshFuelBox>0) && FuelDue; }
        }
        internal bool SettlingRods(long tick)
        {
            return starterAwaiting && tick<starterRetry;
        }
        private long nextRodParcel;
        private bool requireLine;
        private bool paidRodParcel;
        internal static int OpeningPlants(int paid,double burn)
        {
            if (!(burn>0) || paid<=0) return 0;
            return Math.Min(2,ThermalFuelBudget.BufferedUnits(2211,burn,paid,2*burn));
        }

        internal static Dictionary<int,int> OpeningBill(RecipeProto recipe,int pairs)
        {
            if (recipe==null || recipe.ID!=41 || recipe.Results.Length!=1 || recipe.Results[0]!=1802 ||
                recipe.ResultCounts[0]!=2 || pairs<1 || pairs>15) return null;
            var bill=new Dictionary<int,int>();
            for (int i=0;i<recipe.Items.Length;i++) bill.Add(recipe.Items[i],checked(recipe.ItemCounts[i]*pairs));
            return bill;
        }

        private bool PrimeRods(Player worker,RecipeProto recipe,SurfaceOutlet[] known,int grid)
        {
            const int pairs=4;
            var bill=OpeningBill(recipe,pairs);
            if (bill==null || !StarterDue || !Phase.Claim()) return false;
            item=sizedItem=1802;
            researchGoal=0;
            rate=3;
            forecastProject=researchComponent=researchWork=false;
            if (bill.Any(p=>RemoteIndustry.Spendable(worker,p.Key)<p.Value))
            {
                Box=new AutoBuilder(bill,"핵융합 발전 기동 연료",known)
                { Phase=Phase,ExpeditionEquipment=true,CommissioningPower=true,LaunchMaterials=true,FuelConstruction=true };
                primingRods=true;
                Debug.Log("DSP Layout Planner site search: fusion inputs tick="+GameMain.gameTick+" grid="+grid);
                return true;
            }
            try
            {
                Chain=ProductionChain.StarterRods(Phase,recipe,known,2*pairs);
                starterPaid=false;
                lastBoundary[0]=0;
                fusionLine=true;
                starterAttempts++;
                starterRetry=GameMain.gameTick+108000;
                Debug.Log("DSP Layout Planner site search: fusion starter tick="+GameMain.gameTick+" grid="+grid+
                    " rods="+2*pairs);
                return true;
            }
            catch (ProductionSiteUnavailable error)
            {
                starterAttempts++;
                starterRetry=GameMain.gameTick+18000;
                Debug.Log("DSP Layout Planner site search: fusion starter rejected tick="+GameMain.gameTick+
                    " reason="+error.Message);
                return false;
            }
        }
        // Reuse the paid starter assembler. No pickup from rocket stores
        // and no recurring credit for a parcel paid for by the worker.
        private bool ReloadIgnition(Player worker,SurfaceOutlet[] known,MallStock.Box[] boxes)
        {
            long now=GameMain.gameTick;
            if (requireLine || now<nextRodParcel || paidRodParcel) return false;
            var f=worker.factory;
            var recipe=LDB.recipes.Select(41);
            var bill=OpeningBill(recipe,2);
            if (bill==null) return false;
            foreach (var box in boxes.Where(b=>b.Exports>0 && !b.UnfilteredExport &&
                b.Find(f).GetItemCount(1802)==0 && FactoryStock.RefillRate(f,b.Entity)<=0))
            {
                int maker=AutoBuilder.RodMaker(f,box.Entity);
                if (maker==0 || !Phase.Claim()) continue;
                Box=new AutoBuilder(bill,"핵융합 기동 연료 보충",known) {
                    Phase=Phase,ExpeditionEquipment=true,CommissioningPower=true,LaunchMaterials=true,FuelConstruction=true,
                    RodStore=box.Entity,RodStoreKey=FactoryStock.Generation(f,box.Entity),
                    RodMachineKey=FactoryStock.Generation(f,maker) };
                item=sizedItem=1802;
                researchGoal=0;
                rate=0;
                primingRods=paidRodParcel=true;
                forecastProject=researchComponent=researchWork=false;
                nextRodParcel=now+54000;
                Debug.Log("DSP Layout Planner site search: fuel reload tick="+now+" box="+box.Entity+" maker="+maker);
                return true;
            }
            return false;
        }
        private long nextFusion;
        internal readonly HashSet<int> MissingFuelInputs=new HashSet<int>();
        internal static int FusionWave(int live,long shortage,long rating,double supply,int stored,double burn)
        {
            int sized=SurfacePower.DensePlants(shortage,rating);
            int paid=ThermalFuelBudget.BufferedUnits(2211,burn,stored,supply);
            return Math.Min(Math.Min(sized,paid),live<1 ? 1 : live<3 ? 2 : 6);
        }

        internal static double[] FuelBids(int live,double burn)
        {
            if (live<0 || !(burn>0) || double.IsInfinity(burn)) return new double[0];
            // Each row needs its own uncommitted D2 and alloy feed.
            return new[]{12,6,2,1}.Where(n=>n<=(live<2 ? 2 : live<6 ? 6 : 12))
                .Select(n=>n*burn).ToArray();
        }
        // Successive independent banks take the commissioned count through
        // 2, 6, 12, 24 and 40. Size the actual build again against this box.
        internal static int HotWave(int hot)
        {
            if (hot<0) return 0;
            int milestone=hot<2 ? 2 : hot<6 ? 6 : hot<12 ? 12 : hot<24 ? 24 : hot<40 ? 40 : hot+6;
            return Math.Min(12,milestone-hot);
        }

        internal static double[] RodBlocks(int hot,double burn)
        {
            int n=HotWave(hot);
            if (n<=0 || !(burn>0) || double.IsInfinity(burn)) return new double[0];
            return new[]{n,6,2,1}.Where(v=>v<=n).Distinct().Select(v=>v*burn).ToArray();
        }

        // r41 consumes twenty deuterium for two rods. Prefer an existing
        // return over a second collider. Reprice a failed large block at
        // the smallest supported burn before taking another full bid.
        internal static double[] RodQuotes(int hot,double burn,double available,bool reduced)
        {
            var blocks=RodBlocks(hot,burn);
            if (blocks.Length==0) return blocks;
            if (reduced) return new[]{blocks.Last()};
            return blocks.OrderByDescending(b=>available+.0001>=10*b).ToArray();
        }

        internal bool TryFusionSupply(Player worker,SurfaceOutlet[] known,int requested,long additional)
        {
            long now=GameMain.gameTick;
            var owner=RemoteIndustry.Current;
            if (!Scoped || Job!=null || heldRows[0]!=null || now<nextFusion || owner==null || !owner.ScalingSupply ||
                !AutoBuilder.CanStartSurfaceOrder(worker) || worker.factory!=Phase.Factory ||
                owner.Launch==null || !owner.Launch.AtHome(worker)) return false;
            var tech=GameMain.history;
            if (!tech.TechUnlocked(1416) || !tech.RecipeUnlocked(41) || !tech.RecipeUnlocked(113) ||
                !new[]{1802,2211,2101,2001,1107,1121,1205,1124,1303}.All(tech.ItemUnlocked)) return false;
            var f=worker.factory;
            var ps=f.powerSystem;
            var plant=LDB.items.Select(2211).prefabDesc;
            double burn=ThermalFuelBudget.FullLoad(plant.useFuelPerTick,LDB.items.Select(1802).HeatValue);
            if (burn<=0 || plant.genEnergyPerTick<=0) return false;
            bool follow=FollowFuel(f,now);
            nextFusion=now+(follow ? 3600 : 1800);
            int plants=FactoryStock.FusionCount(f),hot;
            bool steady=FactoryStock.MeasureFusion(f,true,out hot);
            bool grow=steady && ConversionConnected>0 && owner.Workload!=null && hot<40 && additional<=0;
            int wave=HotWave(hot);
            var boxes=MallStock.In(f).Where(b=>b.Item==1802 && FactoryStock.PowerRods(f,b.Entity) &&
                b.Find(f)!=null).ToArray();
            if (follow)
            {
                boxes=boxes.Where(b=>b.Entity==freshFuelBox && b.Exports==0).ToArray();
                if (boxes.Length==0) { freshFuelBox=0; return false; }
                Debug.Log("DSP Layout Planner site search: hot start tick="+now+" box="+freshFuelBox+
                    " stored="+boxes[0].Find(f).GetItemCount(1802)+" supply="+FactoryStock.RefillRate(f,freshFuelBox)+
                    " burn="+burn+" maker="+AutoBuilder.RodMaker(f,freshFuelBox));
            }
            var grids=Enumerable.Range(1,Math.Max(0,ps.netCursor-1)).Where(i=>ps.netPool[i]!=null &&
                ps.netPool[i].id==i && (requested<=0 || i==requested) && ps.netPool[i].generators!=null &&
                ps.netPool[i].consumers!=null && ps.netPool[i].consumers.Any(c=>c>0 && c<ps.consumerCursor &&
                ps.consumerPool[c].id==c && FactoryStock.Generation(f,ps.consumerPool[c].entityId)>0))
                .OrderByDescending(i=>SurfacePower.Design(f,ps.netPool[i])).ToArray();
            if (grids.Length==0) return false;
            // Reserve the next charged port and conversion circuit on its actual
            // component. An isolated grid can never use another one's spare watts.
            long startup=LDB.items.Select(2310).prefabDesc.workEnergyPerTick;
            long work=additional>0 ? additional : startup+LDB.items.Select(2312).prefabDesc.workEnergyPerTick;
            if (plants==0 && additional<=0 && ConversionConnected>0)
                work+=3*LDB.items.Select(2312).prefabDesc.workEnergyPerTick+
                    18*LDB.items.Select(2311).prefabDesc.workEnergyPerTick;
            // This is a prospective demand for the next block only. No
            // generation is booked until the native arms and fuel flow exist.
            if (grow) work=Math.Max(work,wave*plant.genEnergyPerTick);
            foreach (int grid in grids)
            {
                var net=ps.netPool[grid];
                long firm=SurfacePower.Firm(f,net);
                long load=SurfacePower.Design(f,net)+Phase.ReservedDraw(grid);
                long deficit=P.GridQuote.Required(load+work)-firm;
                if (deficit<=0 || firm<=0) continue;
                foreach (var box in boxes.Where(b=>b.Exports==0 ||
                    grow && hot>0 && SurfacePower.SpareRodRow(f,b,burn)))
                {
                    int stock=box.Find(f).GetItemCount(1802)-(box.Exports==0 ? 0 : box.Protected);
                    double source=box.SpareExport(FactoryStock.RefillRate(f,box.Entity));
                    // Give the second prepaid burner one more collection
                    // interval before committing the sole output port.
                    if (follow && hot==0 && AutoBuilder.RodMaker(f,box.Entity)>0 &&
                        (source<2*burn || stock<Math.Ceiling(10*burn)) &&
                        now-freshFuelAt<14400 && !starterAwaiting) continue;
                    int count=grow ? Math.Min(wave,ThermalFuelBudget.BufferedUnits(2211,burn,stock,source)) :
                        FusionWave(plants,deficit,plant.genEnergyPerTick,source,stock,burn);
                    SurfacePower.FuelLine opening=null;
                    // A new line with a short observation history may have
                    // earned real stock before the continuous graph resolves.
                    // In that case limit ignition to one funded burner, with
                    // no growth credit and no change to the native firm meter.
                    bool trial=follow && now-freshFuelAt>=7200 && stock>=Math.Ceiling(8*burn) &&
                        AutoBuilder.RodMaker(f,box.Entity)>0;
                    if ((plants==0 && starterAwaiting || trial) && count==0 && OpeningPlants(stock,burn)>0)
                    {
                        count=trial ? 1 : OpeningPlants(stock,burn);
                        opening=new SurfacePower.FuelLine { Plant=LDB.items.Select(2211), Fuel=LDB.items.Select(1802),
                            Pickup=box.Entity, BoxSlot=0, BoxRate=count*burn,
                            StarterGeneration=FactoryStock.Generation(f,box.Entity) };
                    }
                    if (count<=0) continue;
                    var planner=new SurfacePower(worker.planetData,tech,0,false,opening)
                        { Phase=Phase, RouteFuelRow=true, FusionOutlet=box.Entity, FusionLimit=count };
                    if (planner.PrimeDistrict(work,grid)!=grid) continue;
                    PowerOffer offer=null;
                    if (!SurfaceSupply.TrySites(()=> (offer=planner.QuoteTargetRow(worker,known))!=null &&
                        SurfaceSupply.KeepsMiners(f,offer.Parts)) || !SurfacePower.JoinsOnly(f,offer.Parts,grid) ||
                        !LandingGround.Fits(f,offer.Parts)) continue;
                    long ticks;
                    var budget=new ConstructionBudget(worker,new SurfaceSupply(worker.planetData,tech,known));
                    if (!AutoBuilder.QuoteRoute(worker,budget,offer.Parts,offer.Stand,0,out ticks) ||
                        !Phase.Claim()) continue;
                    Box=offer.Start();
                    Box.Phase=Phase;
                    Box.CommissioningPower=true;
                    Box.ExpeditionEquipment=true;
                    Box.FuelConstruction=true;
                    Box.LaunchMaterials=true;
                    starterAwaiting=false;
                    ignitionRow=opening!=null;
                    Box.IgnitionOnly=ignitionRow;
                    if (follow) freshFuelBox=0;
                    item=2211;
                    district=true;
                    forecastProject=researchComponent=researchWork=false;
                    Debug.Log("DSP Layout Planner site search: fusion row tick="+now+" grid="+grid+
                        " box="+box.Entity+" supply="+source+" stored="+stock+" firm="+firm+" load="+load+" hot="+hot+
                        " plants="+offer.Parts.Count(p=>p.item.ID==2211));
                    return true;
                }
            }
            // A prepaid first batch can start machines but cannot replace
            // the continuous r41 order. Never wait for it to prove refill.
            if (starterAwaiting && plants==0)
            {
                // A partly discharged batch may still be travelling down the
                // output belt. Leave time for the last rod to reach storage.
                if (now<starterRetry) return false;
                starterAwaiting=false;
            }
            if (follow || !steady || boxes.Any(b=>b.Exports==0 && FactoryStock.RefillRate(f,b.Entity)>=burn)) return false;
            bool allowReload=plants>0 && !requireLine && now>=nextRodParcel && starterAttempts<3;
            requireLine=false;
            int target=grids[0];
            var main=ps.netPool[target];
            if (P.GridQuote.Required(SurfacePower.Design(f,main)+Phase.ReservedDraw(target)+work)<=
                SurfacePower.Firm(f,main)) return false;
            // A paid r41 line is a production order. It is never completed by
            // the coal-mine receipt path or an unverified stockpile.
            var recipe=LDB.recipes.Select(41);
            if (recipe==null || !recipe.Results.Contains(1802)) return false;
            // A solver quote can fail later on its actual circuit. Finish
            // an already paid primer and give the failed circuit a rest.
            if (plants==0 && boxes.Length==0 && ConversionConnected>0 && StarterDue &&
                (starterPaid || failedLines>=2)) return PrimeRods(worker,recipe,known,target);
            var feeds=new SurfaceSupply(worker.planetData,tech,known) { ProcessRouting=true };
            double deuterium=feeds.ProcessFeeds(1121).Select(q=>q.PerMinute).DefaultIfEmpty().Max();
            foreach (double bid in RodQuotes(hot,burn,deuterium,retrySmall))
            {
                try
                {
                    var line=new ProductionChain(Phase,recipe,1802,bid,known,(long)Math.Ceiling(10*bid),
                        ProductionChain.Purpose.PlantFuel);
                    if (!Phase.Claim()) { line.Dispose(); return false; }
                    // The debt belongs to target. Fuel can be produced on another circuit.
                    var starter=Enumerable.Range(1,ps.netCursor-1).Select(i=>ps.netPool[i])
                        .Where(n=>n!=null && n.id>0 && n.nodes!=null && n.generators!=null && n.consumers!=null)
                        .OrderByDescending(n=>SurfacePower.Firm(f,n)-P.GridQuote.Required(SurfacePower.Design(f,n)))
                        .FirstOrDefault(n=>SurfacePower.Firm(f,n)>P.GridQuote.Required(SurfacePower.Design(f,n))) ?? main;
                    line.PreferredCenters=starter.nodes.Where(n=>n!=null && n.id>0 && n.id<ps.nodeCursor)
                        .Select(n=>ps.nodePool[n.id]).Where(n=>n.networkId==starter.id && n.entityId>0)
                        .OrderBy(n=>(f.entityPool[n.entityId].pos-worker.position).sqrMagnitude)
                        .Take(4).Select(n=>f.entityPool[n.entityId].pos).ToArray();
                    Chain=line;
                    item=sizedItem=1802;
                    rate=bid;
                    retrySmall=false;
                    researchGoal=0;
                    lastBoundary[0]=0;
                    fusionLine=true;
                    forecastProject=researchComponent=researchWork=false;
                    Debug.Log("DSP Layout Planner site search: fusion supply tick="+now+" grid="+target+
                        " starter="+starter.id+" recipe=41 rods="+bid+" units="+(int)Math.Ceiling(10*bid));
                    return true;
                }
                catch (ProductionSiteUnavailable error)
                {
                    var need=error as MissingFactoryFeed;
                    if (need!=null) MissingFuelInputs.Add(need.Material);
                    if (error.UnroutedInputs!=null) MissingFuelInputs.UnionWith(error.UnroutedInputs);
                    Debug.Log("DSP Layout Planner site search: fusion rejected tick="+now+" grid="+target+
                        " rods="+bid+" reason="+error.Message);
                }
            }
            if (plants==0 && boxes.Length==0 && ConversionConnected>0 && StarterDue)
                return PrimeRods(worker,recipe,known,target);
            // One rescue parcel is allowed only after every recurring bid
            // failed. A working line or a reserved outlet always wins.
            if (allowReload && ReloadIgnition(worker,known,boxes))
            {
                requireLine=true;
                starterAttempts++;
                return true;
            }
            nextFusion=now+7200;
            return false;
        }

        private sealed class Review
        {
            private PlanetFactory factory;
            private int generators,nodes,coal,removals,terrain,veins,tanks;
            private double generation,demand;
            private long retry;
            private int delay;
            private bool shortage;

            private static double Bucket(long amount)
            {
                return amount<=0 ? 0 : 1+Math.Round(Math.Log(amount)/Math.Log(1.05));
            }

            internal bool Due(PlanetFactory f,SurfaceOutlet[] known,bool refinery)
            {
                var ps=f.powerSystem;
                long output=0,load=0;
                int count=0,poles=0,lines=0;
                shortage=false;
                for(int i=1;i<ps.netCursor;i++)
                {
                    var net=ps.netPool[i];
                    if(net==null || net.id!=i) continue;
                    if(net.generators!=null) count+=net.generators.Count;
                    if(net.nodes!=null) poles+=net.nodes.Count;
                    output+=net.energyCapacity;
                    load+=net.energyRequired;
                    if(net.energyRequired>0 && (net.energyCapacity<=0 || net.consumerRatio<.95)) shortage=true;
                }
                foreach(var o in known)
                    if(o.ItemId==ThermalFuelBudget.Coal && o.SelfFed && o.PerMinute>0) lines++;
                int stores=refinery ? f.factoryStorage.tankCursor : 0;
                if(factory!=f || count!=generators || poles!=nodes || lines!=coal || stores!=tanks ||
                    removals!=GroundNews.Removals(f) || terrain!=GroundNews.Terrain(f) || veins!=f.veinCount ||
                    generation!=Bucket(output) || demand!=Bucket(load) || shortage)
                {
                    factory=f; generators=count; nodes=poles; coal=lines; tanks=stores;
                    removals=GroundNews.Removals(f); terrain=GroundNews.Terrain(f); veins=f.veinCount;
                    generation=Bucket(output); demand=Bucket(load);
                    Reset();
                }
                return GameMain.gameTick>=retry;
            }
            internal void Reset() { retry=delay=0; }
            internal void Refuse(string kind)
            {
                delay=shortage || delay==0 ? 1800 : Math.Min(36000,delay*2);
                retry=GameMain.gameTick+delay;
                Debug.Log("DSP Layout Planner site search: "+kind+" refused tick="+GameMain.gameTick+
                    " wait="+delay+" retry="+retry+" shortage="+shortage);
            }
        }

        private readonly Review districtReview=new Review();
        private long nextDistrict;
        private SurfacePower districtPlan;
        private SurfaceOutlet[] districtStock;
        internal bool PowerRecoveryDue { get { return Scoped && Job==null && Phase.PowerDue; } }
        private long nextPowerCoal;
        private double districtMineRate;
        private bool district;

        private bool StartFuelLine(Player player,SurfaceOutlet[] known,int plants)
        {
            const int coal=ThermalFuelBudget.Coal;
            if(GameMain.gameTick<nextPowerCoal || !GameMain.history.ItemUnlocked(2101) ||
               !GameMain.history.ItemUnlocked(2301) || deferred.Contains(coal)) return false;
            nextPowerCoal=GameMain.gameTick+7200;
            var burner=LDB.items.Select(ThermalFuelBudget.Plant);
            var heat=LDB.items.Select(coal).HeatValue;
            double burn=ThermalFuelBudget.FullLoad(burner.prefabDesc.useFuelPerTick,heat);
            double target=ThermalFuelBudget.DistrictFuelRate(burner.prefabDesc.useFuelPerTick,heat,
                LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)),plants);
            if(burn<=0 || target<burn) return false;
            var outlets=known.Where(o=>o.ItemId==coal && o.SelfFed && !o.Finite && o.PerMinute>=target &&
                FactoryStock.PickupLoad(player.factory,o.EntityId)==0 && FactoryStock.Available(player.factory,o)).ToArray();
            if(outlets.Length>0)
            {
                pendingPlan=MallStock.SearchDepot(player,coal,outlets,known,target,
                    new HashSet<int>(MallStock.In(player.factory).Where(b=>b.Item==coal).Select(b=>b.Entity)));
                fuelConnection=true;
            }
            else
            {
                var source=new SurfaceSupply(player.planetData,GameMain.history,known);
                int lot=(int)Math.Ceiling(target*3);
                var extraction=source.PlanRatedMine(coal,lot,player.position,target) ??
                    (plants>2 ? source.PlanRatedMine(coal,lot,player.position,2*burn) : null) ??
                    source.PlanRatedMine(coal,lot,player.position,burn);
                if(extraction==null || extraction.Tail==null || extraction.PerMinute<burn) return false;
                Box=new AutoBuilder(extraction.Parts,extraction.Stand,"발전 단지용 석탄 채굴·공급선 설치",known,
                    extraction.MinimumPower,existingMiner:extraction.ExistingMiner);
                mine=extraction;
                districtMineRate=Math.Min(extraction.PerMinute,target);
                Box.ApproachMine(mine);
                nextPowerCoal=GameMain.gameTick+36000;
            }
            // Finish this rated mine or its depot before opening any of
            // the suppliers which need the new district's power.
            if(Box!=null) Box.CommissioningPower=true;
            item=coal;
            forecastProject=researchComponent=false;
            return true;
        }
        private PowerOffer QuoteFuel(Player worker,SurfaceOutlet[] stock,SurfacePower planner,int target)
        {
            const int coal=ThermalFuelBudget.Coal;
            int plants=planner.TargetFuelSize(target);
            if (plants<=0 || GameMain.gameTick<nextPowerCoal || !GameMain.history.ItemUnlocked(2101) ||
                !GameMain.history.ItemUnlocked(2301) || deferred.Contains(coal)) return null;
            var burner=LDB.items.Select(ThermalFuelBudget.Plant).prefabDesc;
            double rate=ThermalFuelBudget.DistrictFuelRate(burner.useFuelPerTick,LDB.items.Select(coal).HeatValue,
                LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)),plants);
            if (rate<=0) return null;
            PowerOffer offer=null;
            var outlets=stock.Where(o=>o.ItemId==coal && o.SelfFed && !o.Finite && o.PerMinute>=rate &&
                FactoryStock.PickupLoad(worker.factory,o.EntityId)==0 && FactoryStock.Available(worker.factory,o)).ToArray();
            foreach (var ignored in MallStock.QuoteBoxes(worker,coal,outlets,stock,rate,
                fuelQuote:q=>offer=q,targetGrid:target))
                if (offer!=null) return offer;
            if (offer!=null) return offer;
            var supply=new SurfaceSupply(worker.planetData,GameMain.history,stock);
            var extraction=supply.PlanRatedMine(coal,(int)Math.Ceiling(rate*3),worker.position,rate);
            if (extraction==null || extraction.Tail==null || extraction.PerMinute<rate ||
                !planner.CanStartFuelLine(extraction.Parts) || planner.CoveredGrid(extraction.Parts)!=target) return null;
            var box=MallStock.PlanProductDepot(worker.planetData,extraction.Parts,coal,rate,LDB.items.Select(2101),
                LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null && p.prefabDesc.isInserter &&
                    GameMain.history.ItemUnlocked(p.ID)).ToArray());
            if (box==null) return null;
            var group=extraction.Parts.Concat(box).ToArray();
            if (!SurfacePower.HasFuelPad(worker.planetData,box.Single(p=>p.desc.isStorage),group) ||
                !planner.CanStartFuelLine(group) || !Phase.CanBuild(group) || !LandingGround.Fits(worker.factory,group)) return null;
            return new PowerOffer(P.Step.Fuel,extraction.Parts,extraction.Stand,()=>{
                var job=new AutoBuilder(extraction.Parts,extraction.Stand,"발전 단지용 석탄 채굴·공급선 설치",stock,
                    extraction.MinimumPower,existingMiner:extraction.ExistingMiner);
                job.ApproachMine(extraction);
                mine=extraction; districtMineRate=rate;
                return job;
            });
        }

        internal bool TryLoadRecovery(Player worker,SurfaceOutlet[] stock,int grid,Func<AutoBuilder,bool> fits)
        {
            if(!Scoped || Job!=null || !AutoBuilder.CanStartSurfaceOrder(worker) || !Phase.Claim()) return false;
            var planner=new SurfacePower(worker.planetData,GameMain.history) { Phase=Phase, TargetGrid=grid };
            try
            {
                var offer=planner.QuoteLoadBank(worker,stock);
                long ticks;
                if(offer==null || !LandingGround.Fits(worker.factory,offer.Parts) ||
                    !AutoBuilder.QuoteRoute(worker,new ConstructionBudget(worker,new SurfaceSupply(worker.planetData,
                        GameMain.history,stock)),offer.Parts,offer.Stand,0,out ticks)) return false;
                var job=offer.Start();
                if(job==null) return false;
                if(!fits(job)) { job.Dispose(); return false; }
                Box=job;
                Box.Phase=Phase;
                Box.CommissioningPower=true;
                district=true;
                item=offer.Parts.First(p=>p.desc.isPowerGen).item.ID;
                forecastProject=researchComponent=false;
                SurfacePower.LoadOrdered(worker.factory,grid);
                return true;
            }
            catch(ProductionSiteUnavailable) { return false; }
            finally
            {
                Debug.Log("DSP Layout Planner site search: load order tick="+GameMain.gameTick+
                    " grid="+grid+" accepted="+(Box!=null)+" item="+(Box==null ? 0 : item));
            }
        }

        internal bool TryPowerRecovery(Player worker,SurfaceOutlet[] stock,Func<AutoBuilder,bool> fits)
        {
            if (!Scoped || Job!=null || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            int target=Phase.PowerTarget();
            if (target<=0) return false;
            var planner=new SurfacePower(worker.planetData,GameMain.history) { Phase=Phase, TargetGrid=target };
            try
            {
                // Target mode only records proposals. No builder is instantiated during this pass.
                planner.PlanDistrict(worker,stock);
                var offers=new[]{QuoteFuel(worker,stock,planner,target),planner.Offer,
                    WindRetirement.QuoteOutskirt(worker,stock,target,Phase),planner.QuoteTargetRow(worker,stock)}
                    .Where(q=>q!=null).ToList();
                var options=new List<P.Option>();
                var budget=new ConstructionBudget(worker,new SurfaceSupply(worker.planetData,GameMain.history,stock));
                foreach (var offer in offers)
                {
                    long ticks;
                    if (LandingGround.Fits(worker.factory,offer.Parts) &&
                        AutoBuilder.QuoteRoute(worker,budget,offer.Parts,offer.Stand,0,out ticks))
                        options.Add(new P.Option(target,offer.Step,ticks,true));
                }
                var next=P.NextStep(target,options);
                if (next==P.Step.Park) { Phase.ParkPower(); return false; }
                if (Job!=null || !Phase.Claim()) return false;
                var selected=offers.First(q=>q.Step==next);
                var job=selected.Start();
                if (job==null || fits!=null && !fits(job))
                {
                    if (job!=null) job.Dispose();
                    mine=null; districtMineRate=0;
                    return false;
                }
                Box=job;
                Box.Phase=Phase;
                district=next!=P.Step.Fuel;
                if (!district) Box.CommissioningPower=true;
                item=district ? selected.Parts.Where(p=>p.desc.isPowerGen).Select(p=>p.item.ID)
                    .DefaultIfEmpty(planner.DistrictModel).First() : ThermalFuelBudget.Coal;
                if (!district) nextPowerCoal=GameMain.gameTick+36000;
                forecastProject=researchComponent=false;
                return true;
            }
            catch (ProductionSiteUnavailable) { Phase.ParkPower(); return false; }
        }

        internal static bool NeedsDistrict(int connected,int powered,int noPower,bool margin)
        {
            return connected>0 && powered==0 && (margin || noPower>0);
        }

        private long nextImportBank;
        internal bool FundImportGrid(Player player,StationComponent dock,SurfaceOutlet[] stock)
        {
            if (!Scoped || Job!=null || GameMain.gameTick<nextImportBank ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextImportBank=GameMain.gameTick+1800;
            if (ConversionConnected>0 && TryFusionSupply(player,stock,0,0)) return true;
            var planner=new SurfacePower(player.planetData,GameMain.history) { Phase=Phase };
            var bank=planner.ImportBank(player,dock,stock);
            var owner=RemoteIndustry.Current;
            if (bank==null && owner!=null && owner.GreenReceipt>0 &&
                DysonResearch.StressShift(GameMain.gameTick,GameMain.history.currentTech))
            {
                // A new ore or gas receiver can be on another network.
                // Count only actual import nodes and buy at most one wave.
                var hubs=new[]{1004,1003,1120,1121}.SelectMany(i=>owner.Standing(player.planetData,i))
                    .Distinct().OrderBy(h=>h.gid).ToArray();
                if (hubs.Length>2)
                    foreach (var other in hubs.Where(h=>h!=dock))
                    {
                        bank=planner.ImportBank(player,other,stock);
                        if (bank!=null) break;
                    }
            }
            if (bank==null) return false;
            Box=bank;
            item=planner.DistrictModel;
            district=true;
            forecastProject=researchComponent=false;
            return true;
        }

        private long nextDenseSurvey;
        // Throttle speculative district scans only. A connected site has a
        // specific bill, and may need more than one paid wave on that grid.
        internal static bool ReviewDense(long tick,long next,int grid,long work)
        {
            return work>0 && (grid>0 || tick>=next);
        }
        internal bool FundDenseGrid(Player worker,SurfaceOutlet[] stock,long work,int grid)
        {
            if (!Scoped || Job!=null || !ReviewDense(GameMain.gameTick,nextDenseSurvey,grid,work) ||
                !AutoBuilder.CanStartSurfaceOrder(worker) || !GameMain.history.TechUnlocked(1704) ||
                RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling) return false;
            if (ConversionConnected>0 && TryFusionSupply(worker,stock,grid,work)) return true;
            if (grid<=0) nextDenseSurvey=GameMain.gameTick+3600;
            var planner=new SurfacePower(worker.planetData,GameMain.history) { Phase=Phase };
            int target=planner.PrimeDistrict(work,grid);
            if (target<=0) return false;
            // Search beyond the straight row on the actual debtor grid.
            // QuoteFuelRow still checks reserved fuel, paid arms and live pads.
            planner.RouteFuelRow=true;
            var offer=planner.QuoteTargetRow(worker,stock);
            if (offer==null)
            {
                planner.PlanDistrict(worker,stock);
                if (planner.Offer!=null && SurfacePower.JoinsOnly(worker.factory,planner.Offer.Parts,target))
                    offer=planner.Offer;
            }
            if (offer==null && WindRetirement.Allowance(worker.factory,target)!=int.MaxValue)
                offer=QuoteFuel(worker,stock,planner,target);
            if (offer==null && grid>0) offer=planner.DebtBank(worker,stock,target,work);
            if (offer==null) offer=QuoteFuel(worker,stock,planner,target) ??
                WindRetirement.QuoteOutskirt(worker,stock,target,Phase);
            if (offer==null || !LandingGround.Fits(worker.factory,offer.Parts)) return false;
            var budget=new ConstructionBudget(worker,new SurfaceSupply(worker.planetData,GameMain.history,stock));
            long ticks;
            if (!AutoBuilder.QuoteRoute(worker,budget,offer.Parts,offer.Stand,0,out ticks) || !Phase.Claim()) return false;
            Box=offer.Start();
            if (Box==null) return false;
            Box.CommissioningPower=true;
            Box.Phase=Phase;
            district=offer.Step!=P.Step.Fuel;
            if (!district) nextPowerCoal=GameMain.gameTick+36000;
            item=district ? offer.Parts.First(p=>p.desc.isPowerGen).item.ID : ThermalFuelBudget.Coal;
            forecastProject=researchComponent=false;
            Debug.Log("DSP Layout Planner site search: dense tick="+GameMain.gameTick+" grid="+target+
                " work="+work+" item="+item+" plants="+offer.Parts.Count(p=>p.desc.isPowerGen));
            return true;
        }

        internal bool FundConnectedSite(Player player,SurfaceOutlet[] stock)
        {
            return Scoped && Job==null && AutoBuilder.CanStartSurfaceOrder(player) && TryDistrict(player,stock);
        }

        private bool TryDistrict(Player player,SurfaceOutlet[] known)
        {
            long tick=GameMain.gameTick;
            if(tick<nextDistrict || !AutomationActor.IsCompanion || Job!=null ||
               (!GameMain.history.ItemUnlocked(ThermalFuelBudget.Plant) && !SurfacePower.HasNaturalOption(player.planetData,GameMain.history)) || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextDistrict=tick+1800;
            if(!districtReview.Due(player.factory,known,false)) return false;
            if (ConversionConnected>0 && TryFusionSupply(player,known,0,0)) { districtReview.Reset(); return true; }
            try
            {
                var planner=new SurfacePower(player.planetData,GameMain.history) { Phase=Phase };
                pendingPlan=new MallStock.Search(planner.DistrictSteps(player,known),1);
                districtPlan=planner;
                districtStock=known;
                return true;
            }
            catch(ProductionSiteUnavailable) { districtReview.Refuse("district"); return false; }
        }

        private void FinishDistrict(AutoBuilder order)
        {
            var player=AutomationActor.Current;
            var planner=districtPlan;
            var known=districtStock;
            districtPlan=null; districtStock=null;
            long tick=GameMain.gameTick;
            nextDistrict=tick+1800;
            try
            {
                if(order==null && RemoteIndustry.Current!=null)
                    order=RemoteIndustry.Current.Wind.PlanBridge(player,known);
                Debug.Log("DSP Layout Planner site search: district tick="+tick+" "+planner.DistrictSurvey+" chosen="+(order!=null));
                if(order==null)
                {
                    int size=planner.NewFuelLineSize;
                    if(size<=0 || !StartFuelLine(player,known,size)) { districtReview.Refuse("district"); return; }
                    Debug.Log("DSP Layout Planner site search: district supply tick="+tick+" plants="+size+" mine="+(mine!=null));
                    if(!fuelConnection) districtReview.Reset();
                    return;
                }
                districtReview.Reset();
                Box=order;
                district=true;
                item=planner.DistrictModel;
                forecastProject=researchComponent=false;
            }
            catch(ProductionSiteUnavailable) { districtReview.Refuse("district"); }
        }
    }
}
