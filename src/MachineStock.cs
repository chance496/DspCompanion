using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // A requested look only holds on to possible stalls. Never persist pool indices.
    internal sealed class FactoryInspection
    {
        internal struct Sample
        {
            internal int Id,Proto,Component,Recipe,Grid,Item,Time,Cycles,Extra,Stock;
            internal long Energy;
            internal Vector3 At;
            internal string Cause;
            internal int[] Products;
            internal object Buffer;
            internal bool Own,Working;

            internal bool Missing { get { return Cause=="input" || Cause=="lab"; } }
            internal bool Same(Sample b)
            {
                return Id==b.Id && Proto==b.Proto && Component==b.Component && At==b.At && Recipe==b.Recipe &&
                    Grid==b.Grid && Own==b.Own && Buffer==b.Buffer && Item==b.Item && Cause==b.Cause &&
                    Time==b.Time && Cycles==b.Cycles && Extra==b.Extra && Stock==b.Stock && Energy==b.Energy && Working==b.Working;
            }
            private void Production(RecipeExecuteData d,int[] served,int[] produced,ERecipeType type,int labLimit)
            {
                if(Recipe==0) { Cause="recipe"; return; }
                if(d==null) return;
                Products=d.products;
                if(Working) return;
                if(Time>=d.timeSpend)
                {
                    if(Products==null || produced==null || d.productCounts==null) return;
                    for(int i=0;i<Products.Length && i<produced.Length && i<d.productCounts.Length;i++)
                    {
                        int n=d.productCounts[i];
                        if(labLimit>0 ? produced[i]+n>labLimit : type==ERecipeType.Smelt ? produced[i]+n>100 :
                            produced[i]>n*(type==ERecipeType.Assemble ? 9 : 19))
                        { Cause="full"; Item=Products[i]; Stock=produced[i]; return; }
                    }
                }
                else if(Cause==null && d.requires!=null && d.requireCounts!=null && served!=null)
                    for(int i=0;i<d.requires.Length && i<d.requireCounts.Length && i<served.Length;i++)
                        if(served[i]<d.requireCounts[i])
                        { Cause="input"; Item=d.requires[i]; Stock=served[i]; return; }
            }
            private static bool HasVein(PlanetFactory f,MinerComponent m)
            {
                if(m.type==EMinerType.Water) return true;
                if(m.veins==null || f.veinPool==null) return false;
                for(int i=0;i<m.veinCount && i<m.veins.Length;i++)
                {
                    int v=m.veins[i];
                    if(v>0 && v<f.veinPool.Length && f.veinPool[v].id==v && f.veinPool[v].amount>0) return true;
                }
                return false;
            }
            // Only diagnose a missing carrier on a matched route with a dispatchable load.
            // A large or changing pair table is inconclusive. Do not offer a speculative delivery.
            private bool NeedsCarrier(PlanetFactory f,StationComponent hub,int slot,bool remote)
            {
                var game=f.gameData;
                if(game==null || game.history==null || remote && game.galacticTransport==null) return false;
                var pairs=remote ? hub.remotePairs : hub.localPairs;
                var pool=remote ? game.galacticTransport.stationPool : f.transport.stationPool;
                if(remote && (hub.remotePairOffsets==null || hub.remotePairOffsets.Length<2)) return false;
                int count=remote ? hub.remotePairTotalCount : hub.localPairCount;
                if(pool==null || pairs==null || count>pairs.Length || count>24) return false;
                var history=game.history;
                int threshold=remote ? (history.logisticShipCarries-1)*hub.deliveryShips/100 :
                    (history.logisticDroneCarries-1)*hub.deliveryDrones/100;
                bool ready=false;
                for(int i=0;i<count;i++)
                {
                    var p=pairs[i];
                    if(p.demandId!=(remote ? hub.gid : hub.id) || p.demandIndex!=slot ||
                        p.supplyId<=0 || p.supplyId>=pool.Length) continue;
                    var source=pool[p.supplyId];
                    if(source==null || (remote ? source.gid : source.id)!=p.supplyId || source.storage==null ||
                        p.supplyIndex<0 || p.supplyIndex>=source.storage.Length) continue;
                    var s=source.storage[p.supplyIndex];
                    if(s.itemId!=hub.storage[slot].itemId || (remote ? s.remoteLogic : s.localLogic)!=ELogisticStorage.Supply) continue;
                    if((remote ? source.idleShipCount+source.workShipCount : source.idleDroneCount+source.workDroneCount)>0) return false;
                    int min=Math.Max(0,Math.Min(threshold,s.max-1));
                    if(s.count<=min || s.totalSupplyCount<=min || (remote ? s.remoteSupplyCount : s.localSupplyCount)<=min) continue;
                    if(!remote)
                    {
                        double a=hub.droneDock.magnitude,b=source.droneDock.magnitude;
                        if(a<=0 || b<=0) continue;
                        double dot=Math.Max(-1,Math.Min(1,Vector3.Dot(hub.droneDock,source.droneDock)/(a*b)));
                        if(dot>=hub.tripRangeDrones && hub.energy>800000+(a+b)*20000*Math.Acos(dot)) ready=true;
                    }
                    else
                    {
                        var bodies=game.galaxy==null ? null : game.galaxy.astrosData;
                        if(bodies==null || hub.planetId<=0 || source.planetId<=0 || hub.planetId>=bodies.Length ||
                            source.planetId>=bodies.Length || source.isCollector && !hub.includeOrbitCollector) continue;
                        var a=bodies[hub.planetId]; var b=bodies[source.planetId];
                        double distance=(a.uPos-b.uPos).magnitude+a.uRadius+b.uRadius;
                        float speed=history.logisticShipSailSpeedModified;
                        bool warp=history.logisticShipWarpDrive && history.logisticShipWarpSpeedModified>speed+1;
                        if(distance<hub.tripRangeShips && (!hub.warperNecessary || distance<hub.warpEnableDist ||
                            warp && hub.warperCount>=2) && hub.energy>=hub.CalcTripEnergyCost(distance,speed,warp)) ready=true;
                    }
                }
                return ready;
            }
            private void Tower(StationComponent hub)
            {
                var planet=GameMain.localPlanet;
                var site=planet==null ? null : planet.factory;
                Buffer=hub.storage;
                // Towers dispatch from stored energy even when disconnected.
                Cause=null;
                if(site==null || site.transport==null) return;
                for(int i=0;i<hub.storage.Length;i++)
                {
                    var s=hub.storage[i];
                    if(s.itemId>0 && Grid==0 && hub.energy<=0)
                    { Cause="uncharged"; return; }
                    if(s.itemId<=0 || s.totalDemandCount<=0 || s.localOrder>0 || s.remoteOrder>0) continue;
                    bool local=s.localLogic==ELogisticStorage.Demand && s.localDemandCount>0;
                    bool remote=hub.isStellar && s.remoteLogic==ELogisticStorage.Demand && s.remoteDemandCount>0;
                    if(!local && !remote) continue;
                    bool noDrone=local && hub.idleDroneCount+hub.workDroneCount==0;
                    bool noShip=remote && hub.idleShipCount+hub.workShipCount==0;
                    if(hub.energy>0 && !noDrone && !noShip) continue;
                    string reason=hub.energy<=0 ? "energy" : local && remote ? "waiting" :
                        noDrone && NeedsCarrier(site,hub,i,false) ? "drones" :
                        noShip && NeedsCarrier(site,hub,i,true) ? "ships" : "waiting";
                    Cause=reason; Item=s.itemId; Recipe=i; Stock=s.count; Time=s.localOrder; Cycles=s.remoteOrder;
                    if(reason=="energy") Energy=hub.energy;
                    return;
                }
                Working=hub.workDroneCount+hub.workShipCount>0;
                Cause=null;
            }
            internal bool Read(PlanetFactory f,int id)
            {
                this=default(Sample);
                if(f==null || f.entityPool==null || id<=0 || id>=f.entityCursor || id>=f.entityPool.Length) return false;
                var e=f.entityPool[id];
                var sys=f.factorySystem;
                var ps=f.powerSystem;
                if(e.id!=id || sys==null || ps==null || e.assemblerId<=0 && e.labId<=0 && e.minerId<=0 &&
                    e.ejectorId<=0 && e.siloId<=0 && e.powerGenId<=0 && e.stationId<=0) return false;
                Id=id; At=e.pos; Proto=e.protoId;
                int c=e.powerConId;
                if(e.powerGenId>0)
                {
                    Component=e.powerGenId;
                    if(ps.genPool==null || Component>=ps.genCursor || Component>=ps.genPool.Length) return false;
                    var g=ps.genPool[Component];
                    if(g.id!=Component || g.entityId!=id || g.fuelMask<=0) return false;
                    Grid=g.networkId; Energy=g.fuelEnergy; Stock=g.fuelCount; Working=g.generateCurrentTick>0;
                    if(Proto==2204 && Grid>0 && Working && g.curFuelId==1120 && g.capacityCurrentTick>0 &&
                        g.genEnergyPerTick>0 && g.useFuelPerTick>0)
                    { Cause="hydrogen"; Item=1120; }
                    else if(Grid==0) Cause="grid";
                    else if(Grid>0 && Grid<ps.netCursor && ps.netPool!=null && Grid<ps.netPool.Length &&
                        ps.netPool[Grid]!=null && ps.netPool[Grid].id==Grid && ps.netPool[Grid].consumerRatio<.9 &&
                        Energy<=0 && Stock==0) Cause="fuel";
                }
                else
                {
                    if(c<=0 || ps.consumerPool==null || c>=ps.consumerCursor || c>=ps.consumerPool.Length ||
                        ps.consumerPool[c].id!=c || ps.consumerPool[c].entityId!=id) return false;
                    Grid=ps.consumerPool[c].networkId;
                    if(Grid==0) Cause="grid";
                    else if(Grid<0 || Grid>=ps.netCursor || ps.netPool==null || Grid>=ps.netPool.Length ||
                        ps.netPool[Grid]==null || ps.netPool[Grid].id!=Grid) return false;
                    else if((ps.networkServes!=null && Grid<ps.networkServes.Length ?
                        ps.networkServes[Grid] : (float)ps.netPool[Grid].consumerRatio)<.1f) Cause="power";
                    if(e.assemblerId>0)
                    {
                        Component=e.assemblerId;
                        if(sys.assemblerPool==null || Component>=sys.assemblerCursor || Component>=sys.assemblerPool.Length) return false;
                        var a=sys.assemblerPool[Component];
                        if(a.id!=Component || a.entityId!=id) return false;
                        Recipe=a.recipeId; Time=a.time; Cycles=a.cycleCount; Extra=a.extraCycleCount; Buffer=a.served;
                        Working=a.replicating;
                        Production(a.recipeExecuteData,a.served,a.produced,a.recipeType,0);
                    }
                    else if(e.labId>0)
                    {
                        Component=e.labId;
                        if(sys.labPool==null || Component>=sys.labCursor || Component>=sys.labPool.Length) return false;
                        var l=sys.labPool[Component];
                        if(l.id!=Component || l.entityId!=id) return false;
                        Working=l.replicating;
                        if(l.researchMode)
                        {
                            Recipe=-l.techId; Time=l.hashBytes; Extra=l.extraHashBytes; Buffer=l.matrixServed;
                            var points=LabComponent.matrixPoints;
                            var ids=LabComponent.matrixIds;
                            if(l.techId<=0 || points==null || ids==null || l.matrixServed==null) return false;
                            for(int i=0;i<points.Length && i<ids.Length && i<l.matrixServed.Length;i++)
                            {
                                if(points[i]<=0) continue;
                                Stock+=l.matrixServed[i];
                                if(Cause==null && !Working && points[i]>l.matrixServed[i]) { Cause="lab"; Item=ids[i]; }
                            }
                        }
                        else
                        {
                            Recipe=l.recipeId; Time=l.time; Cycles=l.cycleCount; Extra=l.extraCycleCount; Buffer=l.served;
                            Production(l.recipeExecuteData,l.served,l.produced,default(ERecipeType),10*((l.speedOverride+9999)/10000));
                        }
                    }
                    else if(e.minerId>0)
                    {
                        Component=e.minerId;
                        if(sys.minerPool==null || Component>=sys.minerCursor || Component>=sys.minerPool.Length) return false;
                        var m=sys.minerPool[Component];
                        if(m.id!=Component || m.entityId!=id || m.type==EMinerType.None) return false;
                        Time=m.time; Stock=m.productCount; Buffer=m.veins;
                        Working=m.workstate==EWorkState.Running;
                        if(!HasVein(f,m)) Cause="vein";
                        else if(m.productId>0 && m.productCount>=50)
                        { Cause="full"; Item=m.productId; }
                    }
                    else if(e.ejectorId>0)
                    {
                        Component=e.ejectorId;
                        if(sys.ejectorPool==null || Component>=sys.ejectorCursor || Component>=sys.ejectorPool.Length) return false;
                        var x=sys.ejectorPool[Component];
                        if(x.id!=Component || x.entityId!=id) return false;
                        Time=x.time; Stock=x.bulletCount; Recipe=x.bulletId; Buffer=x.needs;
                        Working=x.direction!=0;
                        if(Cause==null && Stock==0 && Recipe>0 && x.runtimeOrbitId>0 &&
                            x.targetState==EjectorComponent.ETargetState.OK) { Cause="input"; Item=Recipe; }
                    }
                    else if(e.siloId>0)
                    {
                        Component=e.siloId;
                        if(sys.siloPool==null || Component>=sys.siloCursor || Component>=sys.siloPool.Length) return false;
                        var x=sys.siloPool[Component];
                        if(x.id!=Component || x.entityId!=id) return false;
                        Time=x.time; Stock=x.bulletCount; Recipe=x.bulletId; Buffer=x.needs;
                        Working=x.direction!=0;
                        if(Cause==null && Stock==0 && Recipe>0 && x.hasNode && f.dysonSphere!=null &&
                            f.dysonSphere.GetAutoNodeCount()>0) { Cause="input"; Item=Recipe; }
                    }
                    else
                    {
                        Component=e.stationId;
                        var transport=f.transport;
                        if(transport==null || transport.stationPool==null || Component<=0 ||
                            Component>=transport.stationCursor || Component>=transport.stationPool.Length) return false;
                        var hub=transport.stationPool[Component];
                        if(hub==null || hub.id!=Component || hub.entityId!=id || hub.storage==null ||
                            hub.isCollector || hub.isVeinCollector) return false;
                        Tower(hub);
                    }
                }
                if(Cause=="grid" || Cause=="power") Working=false;
                if(FactoryStock.Foreign(f,id)) return true;
                Own=FactoryStock.Generation(f,id)>0;
                return Own;
            }
        }

        internal sealed class Row
        {
            internal bool RecoveryQueued;
            internal PlanetFactory Site;
            internal Sample First;
            internal readonly LinkedList<Sample> Members=new LinkedList<Sample>();
            internal bool Reported,Retire,Offer;
            internal long Capacity;
            internal double Burn;
            internal string Rate { get { return Burn<.1 ? "0.1개 미만" : "약 "+Burn.ToString("0.#")+"개"; } }
            internal bool SparePower()
            {
                var ps=Site.powerSystem;
                int id=First.Grid;
                if(ps==null || ps.netPool==null || id<=0 || id>=ps.netCursor || id>=ps.netPool.Length) return false;
                var grid=ps.netPool[id];
                return grid!=null && grid.id==id && Capacity>0 && Burn>0 &&
                    grid.energyCapacity-Capacity>=1.2*(grid.energyRequired+grid.energyExport+grid.energyCharge);
            }
            internal int Behind;
            internal Row Root;
            internal int Weight { get { return Members.Count+Behind; } }
            internal int Remaining,Rank;
            internal CompanionVoice.Question Question;
            internal List<Sample> Choices=new List<Sample>(10);
            internal bool Current()
            {
                Sample live=new Sample();
                return live.Read(Site,First.Id) && !live.Own && First.Proto==live.Proto && First.At==live.At &&
                    First.Component==live.Component && First.Cause==live.Cause && First.Item==live.Item &&
                    (First.Cause!="hydrogen" || First.Grid==live.Grid);
            }
            internal bool Target(PlanetFactory f,int id)
            {
                Sample live=new Sample();
                if(!live.Read(f,id) || live.Own || live.Proto!=First.Proto || live.Cause!=First.Cause || live.Item!=First.Item) return false;
                foreach(var part in Choices)
                    if(part.Id==id && Eligible(part,live,f)) return true;
                return false;
            }
            private static bool Eligible(Sample part,Sample live,PlanetFactory f)
            {
                if(live.Own || part.At!=live.At || part.Proto!=live.Proto || part.Component!=live.Component ||
                    part.Buffer!=live.Buffer || part.Recipe!=live.Recipe) return false;
                if(part.Cause=="fuel") return live.Stock==0 && live.Energy<=0;
                if(part.Grid!=live.Grid) return false;
                if(live.Cause!=part.Cause || live.Item!=part.Item) return false;
                if(part.Cause=="grid") return f.entityPool[part.Id].powerConId>0;
                if(part.Cause!="drones") return true;
                var hub=f.transport.stationPool[part.Component];
                return hub.workDroneDatas!=null && hub.workDroneDatas.Length>0 &&
                    hub.workDroneOrders!=null && hub.workDroneOrders.Length>0;
            }
            internal void Bind(CompanionVoice.Question q)
            {
                var snapshot=Choices;
                var site=Site;
                q.Targets=snapshot.ConvertAll(p=>p.Id).ToArray();
                q.ValidTarget=id=>{
                    Sample live=new Sample();
                    if(!live.Read(site,id)) return false;
                    foreach(var part in snapshot) if(part.Id==id) return Eligible(part,live,site);
                    return false;
                };
                q.Grid=First.Grid; q.Factory=Site; q.Finding=this;
                Question=q;
            }
            internal string Favour
            {
                get { return First.Cause=="grid" ? "link" : First.Cause=="fuel" || First.Cause=="drones" ? First.Cause : null; }
            }
        }

        internal Func<bool> HydrogenWait;
        internal readonly PlanetFactory Site;
        internal readonly List<Row> Rows=new List<Row>(3);
        internal int Progress,Machines,Still,Own,Rest,Slices,SlowGrid;
        internal int OtherGroups;
        internal double Milliseconds;
        private IEnumerator<int> steps;
        private long lastTick=-1,resumeTick;
        private float resume;
        internal FactoryInspection(PlanetFactory site)
        {
            Site=site;
            steps=Survey().GetEnumerator();
        }
        internal bool Advance()
        {
            long tick=GameMain.gameTick;
            if(steps==null) return true;
            if(lastTick==tick || tick<resumeTick || Time.unscaledTime<resume) return false;
            lastTick=tick;
            long begin=System.Diagnostics.Stopwatch.GetTimestamp();
            Slices++;
            for(int i=0;i<256;i++)
            {
                if(!steps.MoveNext()) { steps=null; break; }
                if(steps.Current==10)
                {
                    resumeTick=tick+600;
                    resume=Time.unscaledTime+10;
                    break;
                }
                if(System.Diagnostics.Stopwatch.GetTimestamp()-begin>=System.Diagnostics.Stopwatch.Frequency/2500) break;
            }
            Milliseconds+=(System.Diagnostics.Stopwatch.GetTimestamp()-begin)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            return steps==null;
        }

        private static void OtherMaker(HashSet<int> other,Sample s)
        {
            if(s.Products!=null) foreach(int item in s.Products) other.Add(item);
        }
        // PowerSystem assigns the actual output after apportioning the load.
        // Mirror GenEnergyByFuel, including its integer truncation and proliferator divisor.
        private static double HydrogenRate(PowerGeneratorComponent g)
        {
            var fuel=LDB.items.Select(1120);
            if(fuel==null || fuel.HeatValue<=0) return 0;
            long heat=g.generateCurrentTick*g.useFuelPerTick;
            if(g.productive)
            {
                var table=Cargo.incFastDivisionNumerator;
                if(table==null || g.fuelIncLevel>=table.Length || table[g.fuelIncLevel]<=0) return 0;
                heat=heat*40/(g.genEnergyPerTick*table[g.fuelIncLevel]);
            }
            else heat/=g.genEnergyPerTick;
            return 3600d*heat/fuel.HeatValue;
        }
        private IEnumerable<int> Survey()
        {
            var possible=new LinkedList<Sample>();
            var thermal=new LinkedList<Sample>();
            var other=new HashSet<int>();
            int end=Math.Min(Site.entityCursor,Site.entityPool.Length);
            Sample s=new Sample();
            for(int i=1;i<end;i++)
            {
                yield return 0;
                Progress=i*33/end;
                if(!s.Read(Site,i)) continue;
                Machines++;
                if(SlowGrid==0 && !s.Own && s.Grid>0)
                {
                    var ps=Site.powerSystem;
                    if(ps.netPool!=null && s.Grid<ps.netPool.Length && ps.netPool[s.Grid]!=null &&
                        ps.netPool[s.Grid].consumerRatio>=.1 && ps.netPool[s.Grid].consumerRatio<.9) SlowGrid=s.Grid;
                }
                if(s.Proto==2204 && !s.Own) thermal.AddLast(s);
                if(s.Cause=="hydrogen") continue;
                if(s.Cause!=null) possible.AddLast(s);
                else OtherMaker(other,s);
            }
            var demand=new HashSet<int>();
            for(int pass=1;pass<=2;pass++)
            {
                Progress=pass*33;
                yield return 10;
                var confirmed=new LinkedList<Sample>();
                int n=0;
                foreach(var prior in possible)
                {
                    yield return 0;
                    Progress=pass*33+30*(++n)/possible.Count;
                    if(!s.Read(Site,prior.Id) || !prior.Same(s))
                    { OtherMaker(other,prior); continue; }
                    confirmed.AddLast(s);
                    if(pass==2 && s.Missing && !s.Own) demand.Add(s.Item);
                }
                possible=confirmed;
            }

            var groups=new Dictionary<long,List<Row>>();
            var all=new List<Row>();
            var producers=new Dictionary<int,Row>();
            foreach(var part in possible)
            {
                yield return 0;
                Still++;
                if(part.Cause=="full" && (part.Products==null ||
                    !Array.Exists(part.Products,p=>p!=part.Item && demand.Contains(p))))
                { if(!part.Own) Rest++; OtherMaker(other,part); continue; }
                if(part.Own) { Own++; OtherMaker(other,part); continue; }
                long key=((long)part.Proto<<32)+(uint)part.Item;
                List<Row> nearby;
                if(!groups.TryGetValue(key,out nearby)) groups[key]=nearby=new List<Row>();
                Row row=null;
                foreach(var r in nearby)
                    if(r.First.Cause==part.Cause && r.First.Grid==part.Grid && (r.First.At-part.At).sqrMagnitude<=3600)
                    { row=r; break; }
                if(row==null)
                {
                    row=new Row { Site=Site,First=part };
                    nearby.Add(row); all.Add(row);
                }
                row.Members.AddLast(part);
                row.Remaining++;
                if(row.Choices.Count<10) row.Choices.Add(part);
                if(part.Products==null) continue;
                if(!part.Missing && part.Cause!="full" && part.Cause!="grid" && part.Cause!="power")
                { OtherMaker(other,part); continue; }
                foreach(int product in part.Products)
                {
                    if(part.Cause=="full" && product==part.Item) { other.Add(product); continue; }
                    Row old;
                    if(!producers.TryGetValue(product,out old) || old.Members.Count<row.Members.Count)
                        producers[product]=row;
                }
            }
            // Fuel energy changes on every tick. Resample after the stall checks,
            // pooling all plants on a network before testing the reserve.
            if(thermal.Count>0 && HydrogenWait!=null && HydrogenWait())
            {
                var grids=new Dictionary<int,Row>();
                foreach(var prior in thermal)
                {
                    yield return 0;
                    if(!s.Read(Site,prior.Id) || s.Own || s.Cause!="hydrogen" || prior.At!=s.At ||
                        prior.Component!=s.Component) continue;
                    Row row;
                    if(!grids.TryGetValue(s.Grid,out row)) grids[s.Grid]=row=new Row { Site=Site,First=s };
                    var g=Site.powerSystem.genPool[s.Component];
                    row.Capacity+=g.capacityCurrentTick;
                    row.Burn+=HydrogenRate(g);
                    row.Members.AddLast(s);
                    row.Remaining++;
                }
                foreach(var row in grids.Values)
                {
                    yield return 0;
                    if(row.SparePower()) all.Add(row);
                }
            }
            // Attribute each group once. A loop in a recycling recipe has no deeper cause.
            foreach(var group in all)
            {
                yield return 0;
                var root=group;
                int left=producers.Count;
                Row upstream;
                while(root.First.Missing && !other.Contains(root.First.Item) && producers.TryGetValue(root.First.Item,out upstream))
                {
                    if(left--<=0 || upstream==group) { root=group; break; }
                    root=upstream;
                    yield return 0;
                }
                group.Root=root;
                if(root!=group) root.Behind+=group.Members.Count;
            }
            foreach(var row in all)
            {
                yield return 0;
                if(row.Root!=row) continue;
                if(Rows.Count==3) OtherGroups++;
                int rank=0;
                while(rank<Rows.Count && Rows[rank].Weight>=row.Weight) rank++;
                // Keep one slot for a confirmed hydrogen draw even on a busy planet.
                if(row.First.Cause=="hydrogen" && rank>=3 && !Rows.Exists(r=>r.First.Cause=="hydrogen")) rank=2;
                if(rank>=3) continue;
                if(Rows.Count==3) Rows.RemoveAt(2);
                Rows.Insert(rank,row);
            }
            // Ranking can span many ticks on a large planet.
            foreach(int step in Review()) yield return step;
            for(int i=0;i<Rows.Count;i++) Rows[i].Rank=i;
            Progress=100;
        }

        internal readonly Queue<Row> Recovered=new Queue<Row>();
        internal void Recheck()
        {
            steps=Review().GetEnumerator();
        }
        private IEnumerable<int> Review()
        {
            Sample live=new Sample();
            foreach(var row in Rows)
            {
                bool hydrogen=row.First.Cause=="hydrogen";
                long capacity=0;
                double burn=0;
                int working=0,pending=0;
                Sample ordered=new Sample();
                var choices=new List<Sample>(10);
                int remaining=0;
                foreach(var old in row.Members)
                {
                    yield return 0;
                    if(!live.Read(Site,old.Id) || live.Proto!=old.Proto || live.At!=old.At || live.Own ||
                        live.Component!=old.Component) continue;
                    if(hydrogen)
                    {
                        if(live.Cause!="hydrogen" || live.Grid!=row.First.Grid) continue;
                        var g=Site.powerSystem.genPool[live.Component];
                        capacity+=g.capacityCurrentTick;
                        burn+=HydrogenRate(g);
                    }
                    var slots=live.Buffer as StationStore[];
                    if(slots!=null && old.Item>0 && old.Recipe>=0 && old.Recipe<slots.Length &&
                        slots[old.Recipe].itemId==old.Item)
                    {
                        var slot=slots[old.Recipe];
                        if(slot.count>old.Stock) { working++; continue; }
                        if(row.Reported && (slot.localOrder>0 || slot.remoteOrder>0))
                        { ordered=old; pending++; continue; }
                    }
                    if(slots==null && live.Cause==null && live.Working) { working++; continue; }
                    if(live.Cause!=old.Cause || live.Item!=old.Item) continue;
                    remaining++;
                    if(choices.Count<10) choices.Add(live);
                }
                if(hydrogen)
                {
                    row.Capacity=capacity; row.Burn=burn;
                    if(!row.SparePower() || HydrogenWait==null || !HydrogenWait()) remaining=0;
                }
                if(working*2>=row.Members.Count && row.Reported && !row.RecoveryQueued)
                {
                    row.RecoveryQueued=true;
                    Recovered.Enqueue(row);
                }
                if(remaining>0 || pending>0)
                {
                    bool changed=remaining!=row.Remaining;
                    if(changed) Debug.Log("DSP Layout Planner site search: inspect review cause="+row.First.Cause+
                        " remaining="+remaining+" pending="+pending+" working="+working);
                    row.Remaining=remaining;
                    row.First=remaining>0 ? choices[0] : ordered;
                    if(changed || row.Question!=null && row.Question.Requote || row.Choices.Count!=choices.Count ||
                        !row.Choices.TrueForAll(p=>choices.Exists(x=>
                        x.Id==p.Id && x.Grid==p.Grid && x.Buffer==p.Buffer && x.Recipe==p.Recipe)))
                    {
                        row.Choices=choices; row.Offer=false;
                        if(row.Question!=null) row.Bind(new CompanionVoice.Question { Cue=row.Question.Cue,Item=row.First.Proto });
                    }
                    continue;
                }
                Debug.Log("DSP Layout Planner site search: inspect retire cause="+row.First.Cause+
                    " remaining="+remaining+" working="+working+" total="+row.Members.Count);
                row.Retire=true;
            }
            Rows.RemoveAll(r=>r.Retire);
        }
    }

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
