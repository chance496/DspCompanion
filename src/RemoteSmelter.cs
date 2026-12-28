using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Cell=DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // A tap on the operating ore belt, one furnace, and a second inlet to
    // the same ILS. No output loop through an importing station is assumed.
    internal sealed partial class RemoteSmelter
    {
        // Basic one-ore smelters only. ReadyRecipe also checks the live
        // catalog and the worker's technology before committing the line.
        internal static int Ore(int product)
        {
            switch(product)
            {
                case 1101: case 1102: return 1001;
                case 1104: return 1002;
                case 1105: return 1003;
                case 1106: return 1004;
                case 1108: case 1110: return 1005;
                case 1109: return 1006;
                default: return 0;
            }
        }
        internal static bool BasicOre(int item) { return item>=1001 && item<=1006 || item==1011; }
        internal static bool Dedicated(int product)
        {
            return product!=1105 && product!=1106 && Ore(product)>0;
        }
        // Si and Ti share a pre-existing ore terminal. Iron and magnets,
        // for example, must never overwrite each other's processing slot.
        internal static int SiteKey(int item)
        {
            return item==1105 || item==1106 ? Ore(item) : item;
        }

        private readonly PlanetFactory f;
        private readonly RemoteIndustry.Claim site;
        private readonly int product,ore;
        private readonly StationComponent hub;
        private readonly BuildPreview terminal;
        private readonly RecipeProto recipe;
        private readonly ItemProto belt=LDB.items.Select(2001), furnace=LDB.items.Select(2302);
        private ItemProto arm=LDB.items.Select(2011);
        private IEnumerator<int> search;
        private int inlet,sourceSlot=-1;
        private BuildPreview[] spur;
        private BuildPreview[] layout;
        private int candidates, routes, belted, clearances, powered, paired, wired;
        private readonly RemoteMineSite.PowerSites powerSites=new RemoteMineSite.PowerSites();
        private readonly int priorMills;
        private readonly double availableOre;
        private RemoteIndustry.Mill commissioned;
        private int progress;
        internal bool Additional { get { return !assembling && priorMills>0; } }
        internal bool Found {get {return layout!=null;}}
        internal string Summary { get { return (assembling?"조립기 배치 ":"제련소 배치 ")+candidates+" · 경로 "+routes+
            " · 연결 "+belted+" · 간격 "+clearances+(assembling ? " · 구리 "+paired+" · 송전 "+wired : "")+
            (assembling ? " · 충전 "+chargeAttempts+"회 "+largestGrid+"기" : "")+" · 전력 "+powered; } }
        internal Dictionary<int,int> Bill
        {
            get
            {
                var bill=layout.Where(p=>p.objId<=0).GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
                if(assembling && hub.idleShipCount+hub.workShipCount==0) bill[StationSupply.ShipItem]=1;
                return bill;
            }
        }

        internal RemoteSmelter(PlanetFactory factory,RemoteIndustry.Claim site,int product)
        {
            f=factory;
            this.site=site;
            this.product=product;
            assembling=RemoteAssembly.Primary(product)>0;
            ore=assembling ? RemoteAssembly.Primary(product) : Ore(product);
            if(assembling) furnace=LDB.items.Select(2303);
            priorMills=site.Mills.Count;
            recipe=LDB.items.Select(product).maincraft;
            hub=RemoteOreStation.Lookup(f,site.Station);
            if(hub==null || hub.storage.Length<2 || (assembling ? !CanAssemble() :
                Additional ? !CanExpand(f,site,product,false) : hub.storage[1].itemId!=0) || !site.Matches(f,true) ||
                !site.Matches(f,false) || !ReadyRecipe()) throw new ProductionSiteUnavailable("기존 광산의 수출 설정과 제련 기술을 확인합니다.");
            availableOre=Additional?SpareOre(f,site,product):double.PositiveInfinity;
            var e=f.entityPool[site.Station];
            terminal=CompactWorkshop.Part(LDB.items.Select(e.protoId),e.pos,e.rot);
            search=Search().GetEnumerator();
        }

        internal static bool CanExpand(PlanetFactory f,RemoteIndustry.Claim site,int product,bool checkBuffer=true)
        {
            var hub=RemoteOreStation.Lookup(f,site.Station);
            int ore=Ore(product);
            if(ore==0 || hub==null || hub.storage.Length<2 || hub.storage[1].itemId!=product ||
                hub.storage[1].remoteLogic!=ELogisticStorage.Supply ||
                checkBuffer && hub.storage[1].remoteSupplyCount>=LogisticsSimulation.RecurringBuffer(
                    hub.storage[1].max,GameMain.history.logisticShipCarries,1) ||
                !site.Matches(f,false) || !site.Matches(f,true) || !RemoteOreStation.Connected(f,ore,site.Miner,site.Station) ||
                !hub.slots.Any(s=>s.beltId==0) || site.Mills.Count==0 || site.Mills.Count>=15) return false;
            foreach(var line in site.Mills) if(!ConnectedLine(f,site,hub,product,line)) return false;
            return SpareOre(f,site,product)>LayoutPlanner.SorterPerMinute(LDB.items.Select(2011),3)+0.001;
        }

        private static double SpareOre(PlanetFactory f,RemoteIndustry.Claim site,int product)
        {
            var m=f.factorySystem.minerPool[f.entityPool[site.Miner].minerId];
            if(m.period<=0) return 0;
            double oreRate=3600*Math.Floor(GameMain.history.miningSpeedScale*m.speed*m.speedDamper*m.veinCount)/m.period;
            oreRate=Math.Min(oreRate,LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)));
            // Protect the actual share already promised by this exact ore
            // exporter. Other mines serving the same item retain their own bill.
            if (RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
            {
                var terminal=RemoteOreStation.Lookup(f,site.Station);
                if (terminal==null) return 0;
                oreRate-=FactoryStock.Freight(AutomationActor.Current.factory).ReservedSource(terminal.gid,Ore(product));
            }
            var spec=LDB.items.Select(product).maincraft;
            double perMill=LayoutPlanner.CyclesPerMinute(LDB.items.Select(2302),spec)*spec.ItemCounts[0];
            var sys=f.factorySystem;
            foreach(var line in site.Mills)
            {
                double feed=0;
                for(int i=1;i<sys.inserterCursor;i++)
                {
                    var a=sys.inserterPool[i];
                    if(a.id==i && a.insertTarget==line.Entity && a.stt>0)
                        feed+=18000000.0/a.stt*Math.Max(1,Math.Max((int)a.stackInput,(int)a.stackOutput));
                }
                oreRate-=Math.Min(perMill,feed);
            }
            return oreRate;
        }

        internal bool Produced()
        {
            if(commissioned==null || !ConnectedLine(f,site,hub,product,commissioned)) return false;
            var machine=f.factorySystem.assemblerPool[f.entityPool[commissioned.Entity].assemblerId];
            bool finished=machine.time<progress || machine.produced!=null && machine.produced[0]>0;
            progress=machine.time;
            return finished;
        }

        private bool ReadyRecipe()
        {
            return ore>0 && recipe!=null && (assembling ? recipe.Items.Length==2 && recipe.Items.Contains(ore) &&
                recipe.Items.Contains(RemoteAssembly.Copper) : recipe.Items.Length==1 && recipe.Items[0]==ore) &&
                recipe.Results.Length==1 && recipe.Results[0]==product && LayoutPlanner.Supports(furnace,recipe) &&
                GameMain.history.RecipeUnlocked(recipe.ID) && GameMain.history.ItemUnlocked(furnace.ID) &&
                GameMain.history.ItemUnlocked(arm.ID) && GameMain.history.ItemUnlocked(belt.ID);
        }

        internal bool Survey()
        {
            if(search==null) return true;
            long allowance=SearchBudget.Ticks(1.25);
            if(allowance<=0) return false;
            long deadline=Stopwatch.GetTimestamp()+ allowance;
            do
            {
                if(search.MoveNext()) continue;
                search.Dispose(); search=null;
                return true;
            } while(Stopwatch.GetTimestamp()<deadline);
            return false;
        }

        private int[] RawLane(BuildPreview paidTail=null)
        {
            if(sourceSlot<0)
                return paidTail==null ? RemoteOreStation.InputLane(f,ore,site.Miner,site.Station) :
                    RemoteOreStation.InputLane(f,ore,site.Miner,site.Station,hub,inlet,paidTail);
            if(sourceSlot>=hub.slots.Length || hub.slots[sourceSlot].dir!=IODir.Output || hub.slots[sourceSlot].storageIdx!=1)
                return new int[0];
            int b=hub.slots[sourceSlot].beltId;
            var traffic=f.cargoTraffic;
            var lane=new List<int>();
            while(b>0 && b<traffic.beltCursor && traffic.beltPool[b].id==b && lane.Count<48)
            {
                var part=traffic.beltPool[b];
                if(part.entityId<=0 || part.entityId>=f.entityCursor || f.entityPool[part.entityId].beltId!=b ||
                    lane.Contains(part.entityId)) break;
                lane.Add(part.entityId);
                b=part.outputId;
            }
            return lane.ToArray();
        }

        // One standard three-furnace Diamond row. Both freights use ships
        // based at home. Keep the passive terminal off the furnace circuit.
        internal sealed class DiamondRow
        {
            internal BuildPreview[] Parts;
            internal int Next,Failures;
            internal bool Removing;
            internal string Refusal="shape";
            internal Dictionary<int,int> Remaining()
            {
                return Removing ? new Dictionary<int,int>() :
                    Parts.Skip(Next).GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
            }
            internal IEnumerable<int> Search(PlanetFactory f,Dictionary<int,int> kit)
            {
                var world=f.planet;
                var sites=new RemoteMineSite.PowerSites{PackedGeneration=true};
                for(int n=0;n<160;n++)
                {
                    yield return 0;
                    float angle=137.5f*n*Mathf.Deg2Rad;
                    var pos=world.aux.Snap(new Vector3(Mathf.Cos(angle),((n*13)%31-15)/32f,
                        Mathf.Sin(angle)).normalized*world.realRadius,true);
                    if(EnemyGround.Active && EnemyGround.Near(f,pos,48)) { Refusal="fog"; continue; }
                    Refusal="shape";
                    var row=new LayoutPlanner.StationRow(world,pos,2104,0);
                    if(!row.Generate(60,3,0,0,false,true) || row.Filters.Count!=1 ||
                        !row.Inputs.ContainsKey(1109) || !row.Products.ContainsKey(1112)) continue;
                    var plan=row.Layout;
                    Refusal="terrain or clearance";
                    if(plan.Any(p=>!p.desc.isInserter && !RemoteMineSite.Dry(f,p)) ||
                        !LandingGround.Fits(f,plan.ToArray())) continue;
                    var machines=plan.Where(p=>p.item.ID==2302).ToArray();
                    if(machines.Length!=3 || plan.Any(p=>p.item.ID!=2104 && p.item.ID!=2302 &&
                        p.item.ID!=2001 && p.item.ID!=2011)) continue;
                    var layout=plan.Skip(1).ToList();
                    Refusal="power coverage";
                    bool ok=false;
                    foreach(bool done in RemoteMineSite.ExtendGridSteps(f,machines[1].lpos,layout,
                        3*RemoteProject.FurnaceLoad(),new List<Vector3>(),row.Tower,true,sites))
                    {
                        if(done) ok=true;
                        else yield return 0;
                    }
                    if(!ok) continue;
                    layout.Insert(0,row.Tower);
                    var over=layout.GroupBy(p=>p.item.ID).FirstOrDefault(g=>!kit.ContainsKey(g.Key) || g.Count()>kit[g.Key]);
                    if(over!=null) { Refusal="kit "+over.Key+"x"+over.Count(); continue; }
                    Refusal="grid or clearance";
                    if(layout.Any(p=>!RemoteProject.ClearMinePower(f,p)) || !LandingGround.Fits(f,layout.ToArray())) continue;
                    Parts=layout.OrderBy(p=>p.desc.isInserter ? 2 : p.desc.isBelt ? 1 : 0).ToArray();
                    yield break;
                }
            }
            internal bool Intact(PlanetFactory f)
            {
                if(f==null || f.entityPool==null || f.factorySystem==null || Parts==null || Next>Parts.Length) return false;
                for(int i=0;i<Next;i++)
                {
                    var p=Parts[i];
                    int id=p.objId;
                    if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id || f.entityPool[id].protoId!=p.item.ID ||
                        (f.entityPool[id].pos-p.lpos).sqrMagnitude>.01f || FactoryStock.Foreign(f,id)) return false;
                    if(p.item.ID==2302)
                    {
                        int a=f.entityPool[id].assemblerId;
                        if(a<=0 || a>=f.factorySystem.assemblerCursor || f.factorySystem.assemblerPool[a].recipeId!=60) return false;
                    }
                }
                return true;
            }
            // Only an unfinished, idle and untouched plan may be recovered.
            // A player connection or a configured terminal ends our authority.
            internal bool Recoverable(PlanetFactory f)
            {
                if(Next<=0 || !Intact(f)) return false;
                var h=RemoteOreStation.Lookup(f,Parts[0].objId);
                if(h==null || h.storage==null || h.storage.Any(s=>s.itemId!=0 || s.count!=0) ||
                    h.idleShipCount+h.workShipCount+h.idleDroneCount+h.workDroneCount!=0 ||
                    f.entityConnPool==null) return false;
                var ids=new HashSet<int>(Parts.Take(Next).Select(p=>p.objId));
                foreach(int id in ids)
                {
                    if(id>=f.entityConnPool.Length/16) return false;
                    for(int slot=0;slot<16;slot++)
                    {
                        bool sends; int peer,other;
                        f.ReadObjectConn(id,slot,out sends,out peer,out other);
                        if(peer!=0 && !ids.Contains(peer)) return false;
                    }
                }
                return true;
            }
            internal void Install(PlanetFactory f,Player worker)
            {
                var p=Parts[Next];
                if(!Intact(f) || Next==0 && !LandingGround.Fits(f,Parts) || !RemoteProject.ClearMinePower(f,p) ||
                    RemoteIndustry.Spendable(worker,p.item.ID)<1 || !p.desc.isInserter && !RemoteMineSite.Dry(f,p))
                    throw new ProductionSiteUnavailable("remote Diamond plot changed");
                if(EnemyGround.Active) EnemyGround.Require(f,new[]{p});
                if(p.desc.isInserter) p.objId=PlaceFuelArm(f,worker,p);
                else
                {
                    int take=p.input!=null ? p.input.objId :
                        p.desc.isBelt && Next>0 && Parts[Next-1].output==p ? Parts[Next-1].objId : 0;
                    int send=p.output==Parts[0] ? Parts[0].objId : 0;
                    if(take>0 && p.input==null) p.input=Parts[Next-1];
                    p.inputObjId=take; p.outputObjId=send;
                    ConstructionClearance.Require(f,new[]{p});
                    UnloadedConstruction.FreeSlot(f,take,p.inputFromSlot,false);
                    UnloadedConstruction.FreeSlot(f,send,p.outputToSlot,false);
                    p.objId=RemoteMineSite.Place(f,worker,UnloadedConstruction.Request(f,p),ghost=>{
                        if(take>0) f.WriteObjectConn(ghost,p.inputToSlot,false,take,p.inputFromSlot);
                        if(send>0) f.WriteObjectConn(ghost,p.outputFromSlot,true,send,p.outputToSlot);
                    });
                }
                if(p.objId<=0) throw new ProductionSiteUnavailable("remote Diamond placement");
                Next++;
            }
            internal StationComponent Commission(PlanetFactory f,Player worker,StationComponent buyer)
            {
                var station=RemoteOreStation.Lookup(f,Parts[0].objId);
                var outlet=Parts.Single(p=>p.input==Parts[0]);
                var inlet=Parts.Single(p=>p.output==Parts[0]);
                inlet.outputObjId=Parts[0].objId;
                if(station==null || station.storage==null || station.storage.Length<2 ||
                    station.storage.Any(s=>s.itemId!=0) || !Intact(f) ||
                    !RemoteOreStation.PaidExport(f,station,inlet.outputToSlot,inlet) ||
                    !StationFeed.OutputPort(f,station,outlet.inputFromSlot,f.entityPool[outlet.objId].beltId,0))
                    throw new ProductionSiteUnavailable("remote Diamond berth changed");
                PlanetaryFreight.BlockWorks.Configure(station,buyer);
                f.transport.SetStationStorage(station.id,0,1109,2000,ELogisticStorage.None,ELogisticStorage.Demand,worker);
                f.transport.SetStationStorage(station.id,1,1112,3000,ELogisticStorage.None,ELogisticStorage.Supply,worker);
                lock(station.storage) station.slots[outlet.inputFromSlot].storageIdx=1;
                FactoryStock.Changed(f);
                return station;
            }
            internal void Save(PlanetFactory f,BlockRecord record)
            {
                if(Parts==null || f==null) return;
                record.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,Parts,Parts[0].lpos,"Diamond")});
                record.I=Parts.Take(Next).Select(p=>p.objId).ToArray();
                record.Add("stage",Failures,Removing ? 1 : 0);
            }
            internal static DiamondRow Read(BlockRecord r)
            {
                var row=new DiamondRow {Parts=ConstructionLedger.Read(r.Bytes).Single().Parts,Next=r.I.Length};
                if(row.Parts.Length<10 || row.Parts.Length>120 || row.Next>row.Parts.Length ||
                    row.Parts[0].item.ID!=2104) throw new System.IO.InvalidDataException("remote Diamond record");
                var stage=r.Get("stage");
                if(stage!=null && stage.I.Length==2) { row.Failures=stage.I[0]; row.Removing=stage.I[1]!=0; }
                for(int i=0;i<row.Next;i++) row.Parts[i].objId=r.I[i];
                return row;
            }
        }

        internal bool MineTrip;
        internal bool PrivateGrid()
        {
            return layout.All(p=>RemoteProject.ClearMinePower(f,p));
        }

        private IEnumerable<int> Search()
        {
            var industry=RemoteIndustry.Current;
            if (!MineTrip && !assembling && industry!=null && industry.Scaling)
            {
                var actor=AutomationActor.Current;
                var stock=FactoryStock.InstallationNeeds(actor.factory);
                // Search an entire reciprocal layout per tier. A faster arm
                // must pay for both ends and fit the remaining raw feed.
                foreach (int id in new[]{2013,2012})
                {
                    var candidate=LDB.items.Select(id);
                    if (candidate==null || candidate.prefabDesc==null || !candidate.prefabDesc.isInserter ||
                        !GameMain.history.ItemUnlocked(id) ||
                        actor.package.GetItemCount(id)+MallStock.CollectableCount(actor.factory,id)-stock.Due(id)<2) continue;
                    arm=candidate;
                    foreach (int step in SearchLayout()) yield return step;
                    if (layout!=null) yield break;
                }
                arm=LDB.items.Select(2011);
            }
            foreach (int step in SearchLayout()) yield return step;
        }

        private IEnumerable<int> SearchLayout()
        {
            if(assembling)
            {
                foreach(var step in ReserveCharge()) yield return step;
                if(chargePole==null) yield break;
            }
            if(!assembling)
            foreach(int source in site.Mills.Select(m=>m.SourcePort).Where(p=>p>=0).Distinct().Concat(new[]{-1}))
            {
                sourceSlot=source;
                var lane=RawLane();
                foreach(int id in lane.OrderBy(n=>Math.Abs(lane.Length/2-Array.IndexOf(lane,n))))
                {
                    var raw=f.entityPool[id];
                    foreach(int step in FromBelt(id,raw.pos,raw.rot)) yield return step;
                    if(layout!=null) yield break;
                }
            }
            // The space between a mine and its station may all be occupied
            // by deposits. A spare ILS port can re-issue the same paid ore
            // toward another free sector without touching its input lane.
            var grid=new BeltSurfaceGrid(f.planet,terminal.lpos,Vector3.zero,true);
            var ports=terminal.desc.portPoses;
            for(int port=0;port<Math.Min(ports.Length,hub.slots.Length);port++)
            {
                if(hub.slots[port].beltId!=0) continue;
                var pos=terminal.lpos+terminal.lrot*ports[port].position;
                Cell start; int heading;
                if(!grid.TryPort(pos,terminal.lrot*ports[port].forward,out start,out heading)) continue;
                var cells=new List<Cell>();
                for(var cell=start;cells.Count<12 && grid.Contains(cell);cell=BeltSurfaceGrid.Step(cell,heading))
                {
                    var point=grid.World(cell);
                    if(!LandingGround.BeltFits(f,point+point.normalized*0.4f,site.Station) ||
                        !RemoteMineSite.Dry(f,new BuildPreview{lpos=point,desc=belt.prefabDesc})) break;
                    cells.Add(cell);
                    if(cells.Count<3 || cells.Count%3!=0 || !SurfaceSupply.OutsideFacility(point,terminal,0.6f)) continue;
                    spur=SurfaceSupply.MakeBelt(belt,null,cells.ToArray(),grid);
                    spur[0].inputObjId=site.Station;
                    spur[0].inputFromSlot=port;
                    var tail=spur.Last();
                    var forward=Vector3.ProjectOnPlane(point-spur[spur.Length-2].lpos,point.normalized);
                    tail.lrot=tail.lrot2=Quaternion.LookRotation(forward,point.normalized);
                    if(!LandingGround.Fits(f,spur) || assembling && !RoomForCharge(spur)) continue;
                    foreach(int step in FromBelt(0,point,tail.lrot)) yield return step;
                    if(layout!=null) yield break;
                }
            }
            spur=null;
        }

        private IEnumerable<int> FromBelt(int id,Vector3 position,Quaternion rotation)
        {
            var sockets=furnace.prefabDesc.slotPoses;
            var tried=new HashSet<Tuple<Vector3,int>>();
                foreach(float sign in new[]{1f,-1f})
                foreach(float gap in new[]{1.5f,2.4f,3.5f,4.5f})
                for(int quarter=0;quarter<4;quarter++)
                for(int i=0;i<sockets.Length;i++)
                {
                    LaunchFeedPort port;
                    if(!LaunchFeedPort.TryPlaceOnGrid(f.planet,position,rotation*Vector3.right*sign,
                    sockets[i],quarter*90,gap,out port) || !tried.Add(Tuple.Create(port.Center,i))) continue;
                // A slower legal sorter leaves raw exports available on a small deposit.
                if(Additional && Math.Min(LayoutPlanner.SorterPerMinute(arm,port.Span),
                    LayoutPlanner.CyclesPerMinute(furnace,recipe)*recipe.ItemCounts[0])>=availableOre-0.001) continue;
                    candidates++;
                    yield return 0;
                    var machine=CompactWorkshop.Part(furnace,port.Center,port.Rotation);
                    machine.recipeId=recipe.ID;
                    if(!RemoteMineSite.Dry(f,machine) || !LandingGround.Fits(f,new[]{machine})) continue;
                    var tap=CompactWorkshop.Part(arm,position,Quaternion.LookRotation(port.Direction,position.normalized));
                    tap.inputObjId=id; tap.inputFromSlot=-1; tap.inputToSlot=1;
                    if(spur!=null) tap.input=spur.Last();
                    tap.lpos2=port.End; tap.output=machine; tap.outputToSlot=i;
                    tap.filterId=ore; tap.parameters=new[]{port.Span}; tap.paramCount=1;
                    var obstacle=new[]{machine,tap};
                var assembly=spur==null?obstacle:spur.Concat(obstacle).ToArray();
                if(assembling ? !RoomForCharge(assembly) : !LandingGround.Fits(f,assembly)) continue;
                    foreach(int step in Connect(machine,tap,sockets))
                    {
                        if(layout!=null) yield break;
                        yield return 0;
                    }
                    if(layout!=null) yield break;
                }
        }

        private IEnumerable<int> Connect(BuildPreview machine,BuildPreview tap,Pose[] sockets)
        {
            var grid=new BeltSurfaceGrid(f.planet,machine.lpos,Vector3.zero,true);
            var ports=terminal.desc.portPoses;
            var clear=new Dictionary<Cell,bool>();
            Func<Cell,bool> free=cell=>{
                if(!grid.Contains(cell)) return false;
                bool ok;
                if(clear.TryGetValue(cell,out ok)) return ok;
                var p=grid.World(cell);
                return clear[cell]=SurfaceSupply.OutsideFacility(p,machine,0.45f) &&
                    (spur==null || !spur.Any(tile=>(tile.lpos-p).sqrMagnitude<0.85f)) &&
                    LandingGround.BeltFits(f,p+p.normalized*0.4f,site.Station) &&
                    RemoteMineSite.Dry(f,new BuildPreview{lpos=p,desc=belt.prefabDesc});
            };
            var outputs=Enumerable.Range(0,sockets.Length).Where(k=>k!=tap.outputToSlot)
                .OrderBy(k=>(machine.lpos+machine.lrot*sockets[k].position-terminal.lpos).sqrMagnitude).ToArray();
            int probes=0;
            foreach(int slot in Enumerable.Range(0,Math.Min(ports.Length,hub.slots.Length))
                .Where(k=>hub.slots[k].beltId==0 && (spur==null || k!=spur[0].inputFromSlot))
                .OrderBy(k=>(terminal.lpos+terminal.lrot*ports[k].position-machine.lpos).sqrMagnitude))
            {
                var pos=terminal.lpos+terminal.lrot*ports[slot].position;
                Cell goal; int direction;
                if(!grid.TryPort(pos,terminal.lrot*ports[slot].forward,out goal,out direction) || !free(goal)) continue;
                var entry=new HashSet<Cell>();
                for(var c=goal;grid.Contains(c) && !SurfaceSupply.OutsideFacility(grid.World(c),terminal,0.5f);
                    c=BeltSurfaceGrid.Step(c,direction)) entry.Add(c);
                foreach(int socket in outputs)
                {
                    var start=machine.lpos+machine.lrot*sockets[socket].position;
                    var forward=machine.lrot*sockets[socket].forward;
                    foreach(var port in BoxFeedPort.Candidates(grid,start,forward,f.planet,machine.lpos)
                        .Where(p=>free(p.Tile)).OrderBy(p=>(grid.World(p.Tile)-pos).sqrMagnitude+2*p.Span).Take(4))
                    {
                        if(++probes>120) yield break;
                        yield return 0;
                        routes++;
                        var path=BeltRouting.Find(port.Tile,port.Heading,goal,direction^2,c=>
                            free(c) && (entry.Contains(c) || SurfaceSupply.OutsideFacility(grid.World(c),terminal,0.5f)),480,grid.Neighbors);
                        if(path==null || path.Length<2 || path.Length>48 || path.Distinct().Count()!=path.Length) continue;
                        belted++;
                        var run=SurfaceSupply.MakeBelt(belt,null,path,grid);
                        var tail=run[run.Length-1];
                        tail.outputObjId=site.Station; tail.outputToSlot=slot;
                        tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(pos-tail.lpos,tail.lpos.normalized),tail.lpos.normalized);
                        if (!assembling && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
                        {
                            double nominal=LayoutPlanner.CyclesPerMinute(furnace,recipe)*recipe.ResultCounts[0];
                            double orePerUnit=(double)recipe.ItemCounts[0]/recipe.ResultCounts[0];
                            double feasible=LogisticsSimulation.MillRate(availableOre,0,
                                LayoutPlanner.SorterPerMinute(arm,tap.parameters[0]),LayoutPlanner.SorterPerMinute(arm,port.Span),
                                nominal,orePerUnit);
                            if (!(feasible>0)) continue;
                        }
                        var export=BoxFeedPort.Export(0,socket,start,port.Span,arm,product,run[0]);
                        export.input=machine;
                        var parts=new List<BuildPreview>{machine};
                        if(spur!=null) parts.AddRange(spur);
                        parts.AddRange(run);
                        parts.Add(tap);
                        parts.Add(export);
                        if(!LandingGround.Fits(f,parts.ToArray())) continue;
                        clearances++;
                    if(assembling)
                    {
                        foreach(int step in CopperLane(machine,tap,export,parts,slot,grid,free))
                            yield return step;
                        if(layout!=null) yield break;
                        continue;
                    }
                        long work=machine.desc.workEnergyPerTick+2*arm.prefabDesc.workEnergyPerTick;
                        int lengths=parts.Count;
                        if(MineTrip)
                        {
                            powerSites.PackedGeneration=true;
                            bool ready=false;
                            for(int pass=0;pass<2 && !ready;pass++)
                            {
                                if(parts.Count>lengths) parts.RemoveRange(lengths,parts.Count-lengths);
                                foreach(bool done in RemoteMineSite.ExtendGridSteps(f,machine.lpos,parts,work,
                                    new List<Vector3>(),terminal,pass!=0,powerSites))
                                {
                                    if(done) { ready=true; break; }
                                    yield return 0;
                                }
                            }
                            if(!ready || parts.Any(p=>!RemoteProject.ClearMinePower(f,p))) continue;
                        }
                        else if(!RemoteMineSite.ExtendGrid(f,machine.lpos,parts,work,new List<Vector3>(),terminal))
                        {
                            if(f.planet.windStrength<=0 || !GameMain.history.ItemUnlocked(2201)) continue;
                            if(parts.Count>lengths) parts.RemoveRange(lengths,parts.Count-lengths);
                            if(!RemoteMineSite.ExtendGrid(f,machine.lpos,parts,work,new List<Vector3>(),terminal,true)) continue;
                        }
                        powered++;
                        inlet=slot;
                        layout=parts.ToArray();
                        yield break;
                    }
                }
            }
        }

        private bool installationStarted;

        private static void CheckArm(PlanetFactory factory,BuildPreview part,int take,int send,bool stage)
        {
            SorterPlacement.RequireItem(factory,part);
            if (!SorterPlacement.Fresh(part) || !SorterPlacement.Bound(factory,take,part.input) ||
                !SorterPlacement.Bound(factory,send,part.output) ||
                (part.inputObjId!=take && (!stage || part.inputObjId!=0)) ||
                (part.outputObjId!=send && (!stage || part.outputObjId!=0)))
                throw new RejectedSorterSite(part,"원격 제련소의 분류기 연결 대상이 변경됐습니다.");
            part.inputObjId=take;
            part.outputObjId=send;
            // This allocation-only route cannot perform a removed-arm takeover.
            UnloadedConstruction.FreeSlot(factory,take,part.inputFromSlot,true);
            UnloadedConstruction.FreeSlot(factory,send,part.outputToSlot,true);
            if (!SorterPlacement.Free(factory,part,new HashSet<int>()))
                throw new RejectedSorterSite(part,"원격 제련소의 분류기 연결 슬롯이 부족합니다.");
            if (stage) SorterPlacement.Plan(factory,part);
            if (SorterPlacement.MayBeBuried(factory,part) ||
                !RemoteTerrain.CanPlace(factory.planet,part.lpos,part.item.ID) ||
                !RemoteTerrain.CanPlace(factory.planet,part.lpos2,part.item.ID))
                throw new RejectedSorterSite(part,"원격 분류기의 설치 지형이 변경됐습니다.");
        }

        internal static int PlaceFuelArm(PlanetFactory f,Player worker,BuildPreview arm)
        {
            StageArms(f,new[]{arm});
            int take=arm.input.objId,send=arm.output.objId;
            CheckArm(f,arm,take,send,false);
            return RemoteMineSite.Place(f,worker,UnloadedConstruction.Request(f,arm),ghost=>{
                arm.objId=ghost;
                f.WriteObjectConn(ghost,arm.inputToSlot,false,take,arm.inputFromSlot);
                f.WriteObjectConn(ghost,arm.outputFromSlot,true,send,arm.outputToSlot);
            },arm);
        }

        private static void StageArms(PlanetFactory factory,BuildPreview[] suffix)
        {
            foreach (var p in suffix)
                if (p.desc.isInserter)
                    CheckArm(factory,p,p.input==null?p.inputObjId:p.input.objId,
                        p.output==null?p.outputObjId:p.output.objId,true);
            ConstructionClearance.RequireCandidate(factory,suffix);
        }

        // The caller has already travelled and spent construction time for every
        // piece. Recheck the entire work order before its first payment. Build
        // bottom-up so a belt or sorter never points to a future entity id.
        internal bool Build(Player worker)
        {
            if (installationStarted || layout.Any(p=>p.objId!=0))
                throw new InvalidOperationException("원격 제련소의 부분 설치 내역을 확인한 뒤 재개하세요.");
            int[] raw=null;
            if(!ReadyRecipe() || !site.Matches(f,true) || !site.Matches(f,false) ||
                RemoteOreStation.Lookup(f,site.Station)!=hub || site.Mills.Count!=priorMills ||
                (assembling ? !CanAssemble() || hub.slots[copperSlot].beltId!=0 : hub.storage[1].itemId!=(Additional?product:0)) ||
                hub.slots[inlet].beltId!=0 || (spur==null ? !(raw=RawLane())
                    .Contains(layout.First(p=>p.desc.isInserter).inputObjId) :
                !RemoteOreStation.Connected(f,assembling?Ore(ore):ore,site.Miner,site.Station) || hub.slots[spur[0].inputFromSlot].beltId!=0))
                throw new ProductionSiteUnavailable("제련소의 기존 원료 벨트나 수출 포트가 변경됐습니다.");
            if (Additional && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling)
            {
                var input=layout.First(p=>p.desc.isInserter);
                if (Math.Min(LayoutPlanner.SorterPerMinute(arm,input.parameters[0]),
                    LayoutPlanner.CyclesPerMinute(furnace,recipe)*recipe.ItemCounts[0])>=SpareOre(f,site,product)-.001)
                    throw new ProductionSiteUnavailable("Insufficient spare ore for this sorter");
            }
            if(layout.Any(p=>!RemoteTerrain.CanPlace(f.planet,p.lpos,p.item.ID) ||
                p.desc.isInserter && !RemoteTerrain.CanPlace(f.planet,p.lpos2,p.item.ID))) return false;
            if(Bill.Any(e=>worker.package.GetItemCount(e.Key)<e.Value))return false;
            if(layout.Any(p=>!p.desc.isInserter && !RemoteMineSite.Dry(f,p)))
                throw new ProductionSiteUnavailable("원격 제련소의 설치 지형이 변경됐습니다.");
            LandingGround.RequireUnpaid(f,layout);
            var tail=layout.Last(p=>p.desc.isBelt);
            // Walk checks the reciprocal graph. Also pin the original miner
            // lane's terminal socket, which can change without changing tile IDs.
            int last=raw!=null && sourceSlot<0 ? raw[raw.Length-1]*16 : 0;
            int terminalLink=last==0 ? 0 : f.entityConnPool[last];
            Func<bool> sameLane=()=>raw==null || (last==0 || f.entityConnPool[last]==terminalLink) &&
                raw.SequenceEqual(RawLane(tail));
            int prior=0;
            bool staged=false;
            for (int index=0;index<layout.Length;index++)
            {
                var part=layout[index];
                if (!staged && part.desc.isInserter)
                {
                    StageArms(f,layout.Skip(index).ToArray());
                    staged=true;
                }
                int take=part.input==null?part.inputObjId:part.input.objId;
                int send=part.output==null?part.outputObjId:part.output.objId;
                if(part.desc.isBelt && take==0) take=prior;
                if (part.desc.isInserter)
                {
                    if (!sameLane() || part.input==null && (raw==null || !raw.Contains(take)))
                        throw new RejectedSorterSite(part,"원격 제련소의 원료 벨트가 변경됐습니다.");
                    CheckArm(f,part,take,send,false);
                    ConstructionClearance.RequireCandidate(f,new[]{part});
                }
                else
                {
                    UnloadedConstruction.FreeSlot(f,take,part.inputFromSlot,false);
                    UnloadedConstruction.FreeSlot(f,send,part.outputToSlot,false);
                }
                installationStarted=true;
                int id=RemoteMineSite.Place(f,worker,UnloadedConstruction.Request(f,part),ghost=>{
                    part.objId=ghost;
                    if(take>0) f.WriteObjectConn(ghost,part.inputToSlot,false,take,part.inputFromSlot);
                    if(send>0) f.WriteObjectConn(ghost,part.outputFromSlot,true,send,part.outputToSlot);
                },part.desc.isInserter ? part : null);
                if(id<=0) throw new ProductionSiteUnavailable("원격 제련소의 설치 내역을 확인합니다.");
                part.objId=id;
                if(part.desc.isBelt) prior=part.output==null?0:id;
            }
            commissioned=new RemoteIndustry.Mill{Entity=layout[0].objId,Position=layout[0].lpos,Inlet=inlet,
                SourcePort=spur==null?sourceSlot:spur[0].inputFromSlot};
            if (!RemoteOreStation.PaidExport(f,hub,inlet,tail) || !sameLane())
                throw new ProductionSiteUnavailable("제련품 수출 연결을 확인합니다.");
            if(assembling) CommissionAssembly(worker);
            if(spur!=null)
            {
                int slot=spur[0].inputFromSlot;
                if(hub.slots[slot].dir!=IODir.Output || hub.slots[slot].beltId!=f.entityPool[spur[0].objId].beltId)
                    throw new ProductionSiteUnavailable("제련소에 연결된 광석 출구를 확인합니다.");
                lock(hub.storage) hub.slots[slot].storageIdx=assembling?2:1;
            }
            if(!ConnectedLine(f,site,hub,product,commissioned,raw))
                throw new ProductionSiteUnavailable("제련품 수출 연결을 확인합니다.");
            if(!assembling) site.Mills.Add(commissioned);
            if(!Additional && !assembling) f.transport.SetStationStorage(hub.id,1,product,terminal.desc.stationMaxItemCount,
                ELogisticStorage.None,ELogisticStorage.Supply,worker);
            FactoryStock.Changed(f); FactoryStock.Changed(worker.factory);
            return true;
        }

        internal static bool StationFed(PlanetFactory factory,StationComponent station,int item)
        {
            var industry=RemoteIndustry.Current;
            if(industry==null || station.storage==null || station.storage.Length<2) return false;
            int ore=station.storage[0].itemId,bar=station.storage[1].itemId;
            bool assembly=industry.AssemblyAt(station)!=null;
            if(ore==0 || Ore(bar)!=ore || item!=ore && item!=bar && (!assembly || item!=station.storage[3].itemId) ||
                industry.MillPorts(station,ore)==0 || !assembly && !FreightNetwork.HasOutlet(station,ore)) return false;
            var site=industry.FindStation(bar,station);
            if (site==null) return false;
            return RemoteOreStation.Connected(factory,ore,site.Miner,site.Station) && Connected(factory,site,station,bar) &&
                (item==ore || item==bar || Connected(factory,site,station,item));
        }

        private static bool Supplies(PlanetFactory factory,RemoteIndustry.Claim site,StationComponent hub,int ore,int pick,int slot,int source=1)
        {
            int belt=factory.entityPool[pick].beltId;
            if(belt<=0) return false;
            if(slot<0)
                return RemoteOreStation.InputLane(factory,ore,site.Miner,site.Station).Contains(pick);
            var traffic=factory.cargoTraffic;
            if(slot<hub.slots.Length && hub.slots[slot].dir==IODir.Output && hub.slots[slot].storageIdx==source)
            {
                int id=hub.slots[slot].beltId;
                for(int n=0;n<48 && id>0 && id<traffic.beltCursor && traffic.beltPool[id].id==id;n++)
                {
                    var part=traffic.beltPool[id];
                    if(part.entityId<=0 || part.entityId>=factory.entityCursor ||
                        factory.entityPool[part.entityId].beltId!=id) break;
                    if(id==belt && part.entityId==pick) return true;
                    id=part.outputId;
                }
            }
            return false;
        }

        internal static bool Connected(PlanetFactory f,RemoteIndustry.Claim site,StationComponent hub,int product)
        {
            if(RemoteAssembly.Primary(product)>0)
                return site.Assembly!=null && ConnectedLine(f,site,hub,product,site.Assembly);
            foreach(var line in site.Mills) if(ConnectedLine(f,site,hub,product,line)) return true;
            return false;
        }

        private static bool ConnectedLine(PlanetFactory f,RemoteIndustry.Claim site,StationComponent hub,int product,
            RemoteIndustry.Mill line,int[] installingLane=null)
        {
            if(!line.Processes(f,product) || hub==null || line.Inlet>=hub.slots.Length ||
                hub.slots[line.Inlet].dir!=IODir.Input) return false;
            int tail=hub.slots[line.Inlet].beltId;
            int bar=RemoteAssembly.Primary(product);
            bool input=false,output=false,copper=bar==0;
            var sys=f.factorySystem;
            var traffic=f.cargoTraffic;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if(a.id!=i || a.pickTarget<=0 || a.insertTarget<=0 ||
                    a.pickTarget>=f.entityCursor || a.insertTarget>=f.entityCursor) continue;
                if(a.insertTarget==line.Entity && bar!=0 && a.filter==bar &&
                    Supplies(f,site,hub,bar,a.pickTarget,line.SourcePort,2)) input=true;
                if(a.insertTarget==line.Entity && bar!=0 && a.filter==RemoteAssembly.Copper &&
                    Supplies(f,site,hub,RemoteAssembly.Copper,a.pickTarget,line.CopperPort,3)) copper=true;
                if(a.insertTarget==line.Entity && bar==0 && a.filter==Ore(product) &&
                   (installingLane!=null ? installingLane.Contains(a.pickTarget) :
                    Supplies(f,site,hub,Ore(product),a.pickTarget,line.SourcePort))) input=true;
                if(a.pickTarget!=line.Entity || a.filter!=product) continue;
                int b=f.entityPool[a.insertTarget].beltId;
                for(int depth=0;depth<48 && b>0 && b<traffic.beltCursor && traffic.beltPool[b].id==b;depth++)
                {
                    if(b==tail) {output=true; break;}
                    b=traffic.beltPool[b].outputId;
                }
            }
            return input && output && copper;
        }
    }
}
