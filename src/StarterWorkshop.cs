using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed partial class AutoBuilder
    {
        // Commission the first two assemblers on a single iron feed. The
        // upstream gear arm must leave a guaranteed share for the belt recipe.
        // If the local grid or the real inlet cannot do that, use the ordinary
        // independently routed production chain.
        internal bool StarterWorkshop { get; private set; }
        internal bool WorkshopUnavailable { get; private set; }
        internal bool ReserveWorkshopPlates { get; set; }
        private MallStock.Box workshopPlates;
        private bool reviewedPlates;
        internal bool WorkshopIronRequired { get; private set; }
        private const int Plate = 1101, Gear = 1201, Conveyor = 2001;

        // One paid box-to-box route. The receiving arm must actually deliver
        // before the depot is advertised by the normal factory survey.
        internal AutoBuilder(Vector3 iron,Vector3 copper,SurfaceOutlet[] known) : this(known)
        {
            standalone=true;
            productId=stockItem=1104;
            stockRate=1;
            summary="철 주괴 생산지로 구리 잉곳 공급";
            Status=summary+" · 벨트 경로 조사 중";
            siteSearch=SurfaceSupply.SurveySites(FindPlateLink(iron,copper),RetryWorkshop).GetEnumerator();
        }

        private IEnumerable<int> SurveyProduction(LayoutPlanner planner)
        {
            return SurfaceSupply.SurveySites(SelectSite(planner));
        }

        private bool RetryWorkshop()
        {
            if(!WorkshopUnavailable) return false;
            Complete=WorkshopUnavailable=false;
            return true;
        }

        private IEnumerable<int> FindPlateLink(Vector3 iron,Vector3 copper)
        {
            long began=GameMain.gameTick;
            float reach=player.mecha.buildArea-2;
            var paths=SurfaceGround.Map(planet,player.position);
            paths.BeginWorkSurvey();
            var power=new SurfacePower(planet,history) { Phase=Phase };
            power.BeginPlacementSurvey();
            sources=FactoryStock.In(factory).Where(o=>o.ItemId==stockItem && o.SelfFed && !o.Finite &&
                !FactoryStock.Foreign(factory,o.EntityId) && FactoryStock.PickupLoad(factory,o.EntityId)==0 &&
                FactoryStock.Available(factory,o)).ToArray();
            var excluded=new HashSet<int>(MallStock.In(factory).Where(b=>b.Item!=stockItem ||
                FactoryStock.Foreign(factory,b.Entity)).Select(b=>b.Entity));
            var supply=new SurfaceSupply(planet,history,sources,excludedBoxes:excluded) { JointRouting=true,ExtendedRouting=true };
            var budget=new ConstructionBudget(player,new SurfaceSupply(planet,history,inventorySources));
            var feed=new SurfaceSupply.OpeningFeed { Item=stockItem,Rate=stockRate };
            string result="no-route";
            foreach(var site in FactorySiteMap.Infill(planet,iron).Take(48).OrderBy(s=>(s.Position-copper).sqrMagnitude))
            {
                yield return 0;
                if (supply.DistantAttempts>=8 || GameMain.gameTick-began>=1800 || StationSupply.HasOwnedHub(planet)) break;
                var grid=new BeltSurfaceGrid(planet,site.Position,site.Position-copper,true);
                var lane=WorkshopLane(grid,LDB.items.Select(Conveyor),stockItem,0,0,1,0,4);
                if (lane.Any(p=>!OpenTile(p.lpos))) continue;
                var route=new SurfaceSupply.RoutedFeed();
                foreach(int step in supply.PlateLink(lane,stockRate,route)) yield return step;
                var parts=route.Parts;
                if (parts==null) continue;
                yield return 0;
                feed.Head=lane[0];
                feed.Parts=parts;
                feed.Cells=parts.Count(p=>p.desc.isBelt);
                if (feed.Cells>SurfaceSupply.LongestFeed) { result="limit"; continue; }
                var box=parts.Single(p=>p.desc.isStorage);
                Vector3 stand; float walk;
                result="clearance";
                if (!paths.TryApproach(box.lpos,6,out stand,out walk,p=>SurfaceSupply.OutsideFacility(p,box,.8f)) ||
                    !SurfaceSupply.PreservesExits(factory,parts) || !LandingGround.Fits(factory,parts) ||
                    parts[0].desc.isInserter && !BoxLinkAvailable(parts[0])) continue;
                yield return 0;
                long watts; int cost; double extra,drones;
                var gridParts=power.PlanFactory(parts,box.lpos,stand,reach,out watts,out cost,out extra,out drones);
                result="power";
                if (gridParts==null || !power.MeetsMargin(new FactoryPowerSite {Production=parts},gridParts) ||
                    !WindRetirement.Fits(factory,gridParts,this)) continue;
                var all=gridParts.Concat(parts).ToArray();
                yield return 0;
                result="unreachable";
                if (!SurfaceSupply.KeepsMiners(factory,all) || !LandingGround.Fits(factory,all) || !WorksitesReachable(paths,all,stand,reach)) continue;
                yield return 0;
                feed.Parts=parts.Concat(gridParts).ToArray();
                feed.Cells=feed.Parts.Count(p=>p.desc.isBelt);
                result=feed.Cells>SurfaceSupply.LongestFeed ? "limit" : PriceInlet(feed,budget,new Dictionary<int,int>());
                if (result=="too-costly" || result==null)
                {
                    feed.Cost+=extra+drones+walk/(60*Math.Max(.1,player.mecha.walkSpeed));
                    result=feed.Cost<=10 ? null : "too-costly";
                }
                if (result!=null) break;
                yield return 0;
                if (StationSupply.HasOwnedHub(planet) || Scoped && !Phase.CanBuild(all)) { result="unfunded"; break; }
                stockBox=box;
                standingPoint=stand;
                longInletCells=feed.Cells;
                longInletStart=GameMain.gameTick;
                PrepareConstruction(all);
                CompanionNews.Tell("belt.long.start",productId,longInletCells);
                LogInlet(feed,feed.Cells>400 ? "bridge-selected-long" : "bridge-selected");
                yield break;
            }
            LogInlet(feed,"bridge-"+result);
            WorkshopUnavailable=true;
            Complete=true;
        }

        internal AutoBuilder(MallStock.Box[] depots, SurfaceOutlet[] known) : this(known)
        {
            standalone = true;
            StarterWorkshop = true;
            stockItem = Conveyor;
            stockRate = 12;
            fabricationPath = new HashSet<int> { Conveyor, Gear };
            summary = "기어·벨트 첫 생산 라인";
            Status = summary + " · 철 주괴 보관함 옆 부지 확인 중";
            siteSearch = SurfaceSupply.SurveySites(FindStarterWorkshop(depots),RetryWorkshop).GetEnumerator();
        }

        // Parallel 08611 recipe rails are only a search hint. Every row gets a fresh, independent bill.
        internal static Vector3[] StarterCenters(PlanetData planet,Vector3 outlet)
        {
            var grid=new BeltSurfaceGrid(planet,outlet);
            var result=new HashSet<Vector3>();
            foreach (int sign in new[]{1,-1})
            foreach (var cell in new[]{new Cell(0,4*sign),new Cell(4*sign,0),new Cell(4,4*sign),new Cell(-4,4*sign)})
                if (grid.Contains(cell)) result.Add(planet.aux.Snap(grid.World(cell),true));
            return result.ToArray();
        }

        private IEnumerable<int> FindStarterWorkshop(MallStock.Box[] depots)
        {
            var conveyor = LDB.items.Select(Conveyor);
            var assembler = LDB.items.Select(2303);
            var gear = LDB.items.Select(Gear).maincraft;
            var belt = conveyor.maincraft;
            var sorter = LDB.items.Select(2011);
            var chest = LDB.items.Select(2101);
            int surveyed=0;
            float reach = player.mecha.buildArea-2;
            var power = new SurfacePower(planet,history) { Phase=Phase };
            power.BeginPlacementSurvey();
            var paths = SurfaceGround.Map(planet,player.position);
            paths.BeginWorkSurvey();
            foreach (var source in depots)
            {
                if (surveyed >= 320) break;
                double feed=FactoryStock.RefillRate(factory,source.Entity);
                if (feed<=30 || source.Find(factory)==null || source.FeedsAnotherLine(factory)) continue;
                var entity=factory.entityPool[source.Entity];
                var sockets=LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
                var origin=new BeltSurfaceGrid(planet,entity.pos);
                var ports=ResearchPort.Sockets(origin,entity.pos,entity.rot,sockets,
                    slot=>source.FreePort(factory,slot),planet).Where(p=>p.Span<=2).OrderBy(p=>p.Span).ToArray();
                foreach(int offset in new[]{2,4,6,8})
                foreach(var port in ports.TakeWhile(p => surveyed < 320))
                {
                    yield return 0;
                    var first=origin.World(port.Tile);
                    var ahead=BeltSurfaceGrid.Step(port.Tile,port.Heading);
                    if(!origin.Contains(ahead) || !OpenTile(first)) continue;
                    var grid=new BeltSurfaceGrid(planet,first,origin.World(ahead)-first);
                    if((grid.World(new Cell(0,0))-first).sqrMagnitude>0.02f) continue;
                    foreach(int side in new[]{1,-1})
                    foreach(int depth in new[]{4,3})
                    {
                        if (surveyed >= 320) break;
                        surveyed++;
                        yield return 0;
                        int row=side*depth;
                        if (!grid.Contains(new Cell(offset+8,row+2*side))) continue;
                        var gearMachine=WorkshopBuilding(grid,assembler,gear,offset,row);
                        var beltMachine=WorkshopBuilding(grid,assembler,belt,offset+4,row);
                        var box=WorkshopBuilding(grid,chest,null,offset+8,row+side);
                        var facilities=new[]{gearMachine,beltMachine,box};
                        if (facilities.Any(p=>!SurfaceGround.FacilityFits(planet,p.desc,p.lpos,p.lrot))) continue;
                        var input=WorkshopLane(grid,conveyor,Plate,0,0,1,0,offset+5);
                        var gears=WorkshopLane(grid,conveyor,Gear,offset,row+2*side,1,0,5);
                        var output=WorkshopLane(grid,conveyor,Conveyor,offset+6,row,0,side,2);
                        var lanes=input.Concat(gears).Concat(output).ToArray();
                        if (lanes.Any(p=>!OpenTile(p.lpos) || facilities.Any(f=>!SurfaceSupply.OutsideFacility(p.lpos,f)))) continue;
                        var arms=new[] {
                            BoxFeedPort.Export(source.Entity,port.Slot,port.Socket,port.Span,sorter,Plate,input[0]),
                            WorkshopArm(sorter,gearMachine,input[offset],Plate,true),
                            WorkshopArm(sorter,beltMachine,input[offset+4],Plate,true),
                            WorkshopArm(sorter,gearMachine,gears[0],Gear,false),
                            WorkshopArm(sorter,beltMachine,gears[4],Gear,true),
                            WorkshopArm(sorter,beltMachine,output[0],Conveyor,false),
                            WorkshopArm(sorter,box,output[1],Conveyor,true)
                        };
                        if (arms.Any(a=>a==null)) continue;
                        // Two different tiles on the iron lane, with finite draw
                        // even during startup while both assemblers are empty.
                        Func<int,double> capacity=i=>LayoutPlanner.SorterPerMinute(sorter,arms[i].parameters[0]);
                        double iron=Math.Min(feed,capacity(0));
                        double draw=Math.Min(capacity(1),LayoutPlanner.CyclesPerMinute(assembler,gear)*gear.ItemCounts[0]);
                        double viaGear=Math.Min(draw*gear.ResultCounts[0]/gear.ItemCounts[0],Math.Min(capacity(3),capacity(4)));
                        double direct=Math.Min(iron-draw,capacity(2));
                        double rate=belt.ResultCounts[0]*Math.Min(viaGear/belt.ItemCounts[Array.IndexOf(belt.Items,Gear)],
                            direct/belt.ItemCounts[Array.IndexOf(belt.Items,Plate)]);
                        rate=Math.Min(Math.Min(rate,capacity(5)),capacity(6));
                        if (rate+0.0001<stockRate) continue;
                        var parts=facilities.Concat(lanes).Concat(arms).ToArray();
                        if (!LandingGround.Fits(factory,parts)) continue;
                        Vector3 center=grid.World(new Cell(offset+2,row));
                        Vector3 stand; float distance;
                        if (!paths.TryApproach(center,7,out stand,out distance,point=>
                            parts.All(p=>(p.lpos-point).sqrMagnitude<=reach*reach && (p.lpos2-point).sqrMagnitude<=reach*reach) &&
                            facilities.All(f=>SurfaceSupply.OutsideFacility(point,f,0.8f)))) continue;
                        yield return 0;
                        long watts; int cost;
                        var gridParts=power.Plan(parts,center,stand,reach,out watts,out cost);
                        if (gridParts==null || !power.MeetsMargin(new FactoryPowerSite{Production=parts},gridParts)) continue;
                        var all=gridParts.Concat(parts).ToArray();
                        if (!SurfaceSupply.KeepsMiners(factory,all) || !LandingGround.Fits(factory,all) || !BoxLinkAvailable(arms[0])) continue;
                        stockBox=box;
                        if (ReserveWorkshopPlates) workshopPlates=source;
                        standingPoint=stand;
                        summary="기어·벨트 첫 생산 라인 · 조립기 2대 · 벨트 "+lanes.Length+"개";
                        PrepareConstruction(all);
                        yield break;
                    }
                    if(surveyed>=320) break;
                }
            }
            if (BootstrapPolicy.Start(factory).Spread)
                Debug.Log("DSP Layout Planner site search: opening workshop result=no-layout surveyed="+surveyed+
                    " retry="+BootstrapPolicy.Start(factory).NextWorkshop+" tick="+GameMain.gameTick);
            WorkshopUnavailable=true;
            Complete=true;
            Status="공유 투입구 확인 완료 · 개별 생산 라인 검토";
        }

        // The workshop itself is fully paid at this point. A future reserve
        // can justify an extra smelter, but must never hold up the first belt.
        private bool PickingUpWorkshopPlates(long tick)
        {
            if(workshopPlates==null || nextStep!=0 || built.Count!=0 || savedWork!=null) return false;
            var source=workshopPlates;
            var plate=LDB.items.Select(Plate);
            int held=player.package.GetItemCount(Plate);
            int needed=Math.Max(0,2*plate.StackSize-held);
            if(source.Find(factory)==null || source.FeedsAnotherLine(factory) ||
                FactoryStock.RefillRate(factory,source.Entity)<=0 || PickupBlocked(source.Entity,tick))
                return false;
            int count=source.PickupCount(factory);
            if(!reviewedPlates)
            {
                reviewedPlates=true;
                var load=new FactoryLoad(factory);
                foreach(var part in steps.SelectMany(group=>group).Where(p=>p.recipeId>0 && p.desc.isAssembler))
                    load.Include(part.item,LDB.recipes.Select(part.recipeId));
                double shortfall=load.Shortfall(Plate,held+count,2*plate.StackSize);
                WorkshopIronRequired=shortfall>0.01;
                if(WorkshopIronRequired)
                {
                    var known=inventorySources.Concat(FactoryStock.In(factory)).Where(o=>FactoryStock.Available(factory,o))
                        .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
                    // The old line will be feeding two consumers during the payback
                    // period. Their gross order is larger than the capacity deficit.
                    int target=Math.Max(needed,count)+(int)Math.Ceiling(load.Demand(Plate)*RestockPlan.Horizon);
                    if(TryExpandWaitingSupply(source,target,SupplyBill,known,tick)) return true;
                }
            }
            // Keep the first gear and belt inputs at the newly connected line.
            int available=Math.Min(needed,Math.Min(Math.Max(0,count-4),ReactorFuel.Room(player.package,plate)));
            var pos=factory.entityPool[source.Entity].pos;
            if(available>0 && (pos-player.position).sqrMagnitude>64f && !WorkshopIronRequired)
            {
                SurfaceWalkMap.Path path;
                if(!PollCargoPath(pos,5f,tick,out path)) return true;
                if(path!=null)
                {
                    walk=new SurfaceWalk(player,path,pos,5f,8f);
                    walkingToBox=source.Entity;
                    Status=summary+"\n철 주괴 수거하러 이동 중";
                    return true;
                }
            }
            if(available>0 && (pos-player.position).sqrMagnitude<=64f) MallStock.Take(player,source,available);
            workshopPlates=null;
            return false;
        }
        private bool OpenTile(Vector3 position)
        {
            Vector3 dry;
            Vector3 center=position+position.normalized*0.4f;
            const int mask=(1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.Vein) | (1 << (int)Layer.Prebuild);
            return LandingGround.BeltFits(factory,center,0) && SurfaceGround.TryDry(planet,position,out dry) &&
                !ConstructionClearance.CheckSphere(center,0.48f,mask,QueryTriggerInteraction.Collide);
        }

        private static BuildPreview WorkshopBuilding(BeltSurfaceGrid grid,ItemProto item,RecipeProto recipe,int x,int y)
        {
            Vector3 pos=grid.World(new Cell(x,y));
            var rot=Maths.SphericalRotation(pos,0);
            return new BuildPreview { item=item,desc=item.prefabDesc,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot,
                recipeId=recipe==null?0:recipe.ID,parameters=recipe==null?new int[0]:new[]{0},paramCount=recipe==null?0:1 };
        }

        private static BuildPreview[] WorkshopLane(BeltSurfaceGrid grid,ItemProto conveyor,int item,int x,int y,int dx,int dy,int length)
        {
            var cells=Enumerable.Range(0,length).Select(i=>new Cell(x+i*dx,y+i*dy)).ToArray();
            var line=SurfaceSupply.MakeBelt(conveyor,null,cells,grid);
            var end=line[length-1];
            end.lrot=end.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end.lpos-line[length-2].lpos,end.lpos.normalized),end.lpos.normalized);
            end.parameters=new[]{item,0}; end.paramCount=2;
            return line;
        }

        private BuildPreview WorkshopArm(ItemProto sorter,BuildPreview building,BuildPreview tile,int item,bool input)
        {
            var poses=building.desc.slotPoses;
            var outward=Vector3.ProjectOnPlane(tile.lpos-building.lpos,building.lpos.normalized).normalized;
            for (int i=0;i<poses.Length;i++)
            {
                var pose=poses[i];
                if (Vector3.Dot(building.lrot*pose.forward,outward)<0.98f) continue;
                var socket=building.lpos+building.lrot*pose.position;
                var delta=tile.lpos-socket;
                if (Vector3.Dot(delta.normalized,outward)<0.98f || Mathf.Abs(Vector3.Dot(delta.normalized,tile.lrot*Vector3.forward))>0.15f) continue;
                int span;
                if (!BoxFeedPort.TryBeltSpan(planet,building.lpos,tile.lpos,socket,out span)) continue;
                var rot=Quaternion.LookRotation(input?-outward:outward,tile.lpos.normalized);
                return new BuildPreview {item=sorter,desc=sorter.prefabDesc,lpos=input?tile.lpos:socket,lpos2=input?socket:tile.lpos,
                    lrot=rot,lrot2=rot,input=input?tile:building,output=input?building:tile,inputFromSlot=input?-1:i,
                    outputToSlot=input?i:-1,inputToSlot=1,filterId=item,parameters=new[]{span},paramCount=1};
            }
            return null;
        }
    }
}
