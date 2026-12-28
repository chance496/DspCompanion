using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfacePower
    {
        private AutoBuilder PlanFuelRow(Player worker,SurfaceOutlet[] stock,float reach,long wind,
            int installed,bool direct)
        {
            foreach(var result in FuelRowSteps(worker,stock,reach,wind,installed,direct))
                if(result!=null) return result;
            return null;
        }

        private IEnumerable<AutoBuilder> FuelRowSteps(Player worker,SurfaceOutlet[] stock,float reach,long wind,
            int installed,bool direct)
        {
            var grid=factory.powerSystem;
            var priced=new HashSet<int>();
            ConstructionBudget budget=null;
            foreach(var feed in fuelLines.Where(f=>f.BoxSlot>=0).OrderByDescending(f=>f.Plant.prefabDesc.genEnergyPerTick).ThenByDescending(f=>f.BoxRate))
            {
                if(!priced.Add(feed.Pickup)) continue;
                yield return null;
                var chest=factory.entityPool[feed.Pickup];
                if(chest.id!=feed.Pickup || chest.storageId<=0) continue;
                var volume=factory.factoryStorage.storagePool[chest.storageId];
                if(volume==null) continue;
                var pos=Position(chest.pos);
                var networks=existing.Where(n=>n.Position.DistanceSquared(pos)<=(n.Cover+2)*(n.Cover+2))
                    .Select(n=>n.Network).Distinct().OrderByDescending(id=>demand[id]-firm[id]);
                long gain=feed.Plant.prefabDesc.genEnergyPerTick-sorters[0].prefabDesc.workEnergyPerTick*2;
                double burn=ThermalFuelBudget.FullLoad(feed.Plant.prefabDesc.useFuelPerTick,feed.Fuel.HeatValue);
                foreach(int id in networks)
                {
                    long available=DistrictCapacity(id);
                    int want=ThermalFuelBudget.DistrictSize(demand[id],available,gain,wind,feed.BoxRate,
                        volume.GetItemCount(feed.Fuel.ID),burn,installed==0?2:6);
                    // SupplyPower crafts at most a pair from stock before the
                    // first Yellow campaign. A third plant used to found a
                    // whole parts industry ahead of the research lines.
                    if(Scoped && AutomationActor.IsCompanion && !GameMain.history.TechUnlocked(1605)) want=Math.Min(want,2);
                    if(want<1 || direct && want<2 || available<0.1*grid.netPool[id].energyRequired) continue;
                    var parts=QuoteFuelRow(feed.Pickup,id,reach,want);
                    if(parts==null) continue;
                    int count=parts.Count(p=>p.item.ID==feed.Plant.ID);
                    if(direct && count<2) continue;
                    if(budget==null) budget=new ConstructionBudget(worker,new SurfaceSupply(planet,GameMain.history,stock));
                    bool paid;
                    budget.Estimate(parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count()),out paid);
                    if(!paid) continue;
                    Vector3 stand; float walk;
                    if(!SurfaceGround.Map(planet,worker.position).TryApproach(chest.pos,6f,out stand,out walk,
                        point=>ConstructionWorksite.CanBuild(point,parts,reach) &&
                            parts.Where(p=>p.desc.isPowerGen).All(p=>SurfaceSupply.OutsideFacility(point,p)))) continue;
                    DistrictSurvey+=" row="+count+" fuel="+feed.Fuel.ID+" source="+feed.Pickup+
                        " belts="+parts.Count(p=>p.desc.isBelt)+" supply="+feed.BoxRate.ToString("0.#");
                    string label="발전 단지 "+count+"대 증설 · "+LayoutPlanner.ItemName(feed.Fuel.ID)+
                        " 창고 #"+feed.Pickup+" → 연료 벨트 → 전력망 "+id;
                    var builder=SupplyPower(worker,stock,installed,parts,stand,label,feed.Plant,count);
                    builder.KeepPaidFuel=SameChest(factory,feed.Pickup,feed.Fuel.ID);
                    builder.CheckDedicatedExport=box=>{
                        var store=box.Find(factory);
                        return box.Entity==feed.Pickup && box.Item==feed.Fuel.ID && store!=null &&
                        ThermalFuelBudget.BufferedUnits(feed.Plant.ID,burn,store.GetItemCount(box.Item)-(box.Exports==0 ? 0 : box.Protected),
                            box.SpareExport(FactoryStock.RefillRate(factory,box.Entity)))>=count;
                    };
                    yield return builder;
                    yield break;
                }
            }
        }

        // The chest a paid row was planned for. One that was replaced, or that feeds a further belt by now, is another
        // chest. The arms of the row itself do not count.
        private static Func<MallStock.Box,int,bool> SameChest(PlanetFactory f,int entity,int item)
        {
            long paid=FactoryStock.Generation(f,entity);
            var chest=MallStock.In(f).FirstOrDefault(b=>b.Entity==entity && b.Item==item);
            int exports=chest==null ? 0 : chest.Exports;
            return (box,own)=>box.Entity==entity && box.Item==item && FactoryStock.Generation(f,entity)==paid && box.Exports-own<=exports;
        }

        // Quote only the unreserved fuel of a live warehouse. The shared
        // export, each branch and the one-minute buffer all need to sustain
        // full burn. The existing grid must start the sorters on its own.
        internal bool RouteFuelRow;

        // A dedicated second branch terminates in a finite number of fuel
        // taps. Keep the first branch's full measured draw, plus a completely
        // paid fill of the new single-stack belt and all of its consumers.
        internal static bool SpareRodRow(PlanetFactory f,MallStock.Box box,double burn)
        {
            if (box==null || box.Item!=1802 || box.Exports!=1 || box.UnfilteredExport ||
                !(burn>0) || box.ReservedExport<burn-.0001 || box.ReservedExport>12*burn+.0001 ||
                box.Protected==int.MaxValue || !FactoryStock.PowerRods(f,box.Entity) ||
                RemoteIndustry.Current==null || !RemoteIndustry.Current.ScalingSupply ||
                !PlanetaryFreight.Enabled(GameMain.history) || GameMain.gameTick<PhaseADecisions.Scheduled(9720000)) return false;
            var store=box.Find(f);
            if (store==null || store.GetItemCount(1802)-box.Protected<256 ||
                box.SpareExport(FactoryStock.RefillRate(f,box.Entity))+.0001<burn) return false;
            var sys=f.factorySystem;
            int live=0;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id!=i || arm.pickTarget!=box.Entity) continue;
                if (arm.bidirectional || arm.filter!=1802 || arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor ||
                    f.entityPool[arm.insertTarget].beltId==0 || FactoryStock.Generation(f,arm.entityId)<=0 ||
                    FactoryStock.Generation(f,arm.insertTarget)<=0 || ++live>1) return false;
            }
            return live==1;
        }

        internal BuildPreview[] QuoteFuelRow(int storage,int network,float reach,int requested)
        {
            var line=fuelLines.FirstOrDefault(f=>f.Pickup==storage && f.BoxSlot>=0);
            if(line==null || requested<=0 || reach<8 || !firm.ContainsKey(network) || firm[network]<=0) return null;
            var box=MallStock.In(factory).FirstOrDefault(b=>b.Entity==storage && b.Item==line.Fuel.ID);
            var volume=box==null ? null : box.Find(factory);
            if(volume==null) return null;
            var belt=LDB.items.Select(2001);
            var desc=line.Plant.prefabDesc;
            double burn=ThermalFuelBudget.FullLoad(desc.useFuelPerTick,line.Fuel.HeatValue);
            int stored=volume.GetItemCount(line.Fuel.ID)-(box.Exports==0 ? 0 : box.Protected);
            double rate=Math.Min(line.BoxRate,LayoutPlanner.BeltPerMinute(belt));
            if(burn<=0 || stored+0.0001<burn || rate+0.0001<burn || !GameMain.history.ItemUnlocked(belt.ID)) return null;
            var entity=factory.entityPool[storage];
            var grid=new BeltSurfaceGrid(planet,entity.pos);
            var sockets=LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
            var local=existing.Where(n=>n.Position.DistanceSquared(Position(entity.pos))<(2*reach+32)*(2*reach+32)).ToArray();
            // A finite starter must leave export slots for its collider.
            // Invest in extended belt runs for recurring loads.
            bool dense=Scoped && proposedLoad>0 && RouteFuelRow;
            bool shared=dense && line.Plant.ID==2211 && FusionOutlet==storage && line.StarterGeneration==0 &&
                SpareRodRow(factory,box,burn);
            var ports=ResearchPort.Sockets(grid,entity.pos,entity.rot,sockets,i=>box.FreePort(factory,i),dense ? planet : null)
                .OrderBy(p=>p.Span).ToArray();
            var reserve=MiningDistrict.In(factory);
            BuildPreview[] best=null;
            int delivered=0;
            int limit=Math.Min(requested,ThermalFuelBudget.BufferedUnits(line.Plant.ID,burn,stored,rate));
            if(limit<1) return null;
            foreach(var port in ports)
            {
                var socket=Position(port.Socket);
                if(!local.Any(n=>n.Network==network && n.Position.DistanceSquared(socket)<=n.Cover*n.Cover)) continue;
                var export=sorters.Where(a=>(SurfaceSupply.CanShareBox(box,a,port.Span,line.BoxRate) ||
                    shared && a.prefabDesc.inserterGrade<=2) &&
                    LayoutPlanner.SorterPerMinute(a,port.Span)+0.0001>=burn)
                    .OrderByDescending(a=>Math.Min(limit,Math.Floor((LayoutPlanner.SorterPerMinute(a,port.Span)+0.0001)/burn)))
                    .ThenBy(a=>a.Grade).FirstOrDefault();
                if(export==null) continue;
                int capacity=Math.Min(limit,(int)Math.Floor((LayoutPlanner.SorterPerMinute(export,port.Span)+0.0001)/burn));
                if(capacity<=delivered) continue;
                // A single straight row runs straight into the neighbouring
                // production block on a developed grid. Permit one level
                // turn after a clear lead-in. Keep taps off the corner.
                // Keep the original preferred routes, then try the
                // remaining near corners before spending the only outlet
                // of a two-burner rod box on a single plant.
                foreach (int bend in dense && line.Plant.ID==2211 && FusionOutlet==storage && limit>=2 ?
                    new[]{0,1,-1,3,-3,6,-6,2,-2,4,-4,5,-5,7,-7,8,-8,9,-9,10,-10,11,-11,12,-12} :
                    dense ? new[]{0,1,-1,3,-3,6,-6} : new[]{0})
                {
                    if (capacity<=delivered) break;
                    var cells=new List<Cell>();
                    var machines=new List<BuildPreview>();
                    var taps=new List<int>();
                    var arms=new List<BuildPreview>();
                    var nodes=new List<PowerSimulation.Node>();
                    var cell=port.Tile;
                    int heading=port.Heading;
                    for(int i=0;i<(dense && limit>6 ? 48 : 24) && grid.Contains(cell);i++,cell=BeltSurfaceGrid.Step(cell,heading))
                    {
                        var pos=grid.World(cell);
                        if((pos-entity.pos).sqrMagnitude>reach*reach || !SupplyRow.FreeTile(planet,pos,machines)) break;
                        cells.Add(cell);
                        if(i==0) continue;
                        if(i==Math.Abs(bend))
                        {
                            heading=FuelHeading(heading,bend);
                            continue;
                        }
                        var side=Vector3.Cross(pos.normalized,grid.World(BeltSurfaceGrid.Step(cell,heading))-pos).normalized;
                        for(int sign=-1;sign<=1;sign+=2)
                        {
                            BuildPreview plant,arm;
                            if(!SupplyRow.TryPair(planet,line.Plant,sorters[0],line.Fuel.ID,pos,side*sign,cells,grid,machines,
                                out plant,out arm)) continue;
                            var sorter=sorters.FirstOrDefault(a=>LayoutPlanner.SorterPerMinute(a,arm.parameters[0])+0.0001>=burn);
                            if(sorter==null || (plant.lpos-entity.pos).sqrMagnitude>reach*reach) continue;
                            arm.item=sorter;
                            arm.desc=sorter.prefabDesc;
                            var node=new PowerSimulation.Node { Position=Position(plant.lpos), Cover=desc.powerCoverRadius,
                                Connect=desc.powerConnectDistance,Clearance=Clearance(desc) };
                            if(reserve!=null && reserve.Loss(plant.lpos,node.Clearance)>0) continue;
                            if(local.Any(n=>PowerSimulation.Conflicts(n,node) || n.Network!=network && WouldConnect(n,node)) ||
                                nodes.Any(n=>PowerSimulation.Conflicts(n,node)) ||
                                !local.Any(n=>n.Network==network && WouldConnect(n,node)) && !nodes.Any(n=>WouldConnect(n,node))) continue;
                            var tap=Position(pos);
                            if(node.Position.DistanceSquared(tap)>node.Cover*node.Cover &&
                                !local.Any(n=>n.Network==network && n.Position.DistanceSquared(tap)<=n.Cover*n.Cover)) continue;
                            nodes.Add(node);
                            machines.Add(plant);
                            arms.Add(arm);
                            taps.Add(i);
                            Vector3 center;
                            var parts=SupplyRow.Layout(grid,cells,belt,line.Fuel.ID,machines,arms,taps,0,storage,port,export,out center);
                            if(!LandingGround.Fits(factory,parts))
                            {
                                nodes.RemoveAt(nodes.Count-1);
                                machines.RemoveAt(machines.Count-1);
                                arms.RemoveAt(arms.Count-1);
                                taps.RemoveAt(taps.Count-1);
                                continue;
                            }
                            if(machines.Count>delivered)
                            {
                                delivered=machines.Count;
                                best=parts;
                                if(delivered>=limit) return best;
                            }
                            if(machines.Count>=capacity) break;
                        }
                        if(machines.Count>=capacity) break;
                    }
            }
            }
            return best;
        }

        internal static int FuelHeading(int heading,int bend)
        {
            return (heading+Math.Sign(bend)+4)&3;
        }
    }
}
