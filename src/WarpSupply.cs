using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The decision belongs to a running layer, not to the galaxy's first sphere.
    internal sealed class WarpPlan
    {
        private PlanetData home;
        private long structure,cells,next;
        private int mask,last=-1;
        private double cost;
        internal bool Urgent { get { return mask>0; } }
        internal bool Shortcuts { get; private set; }
        internal static bool Rare(int ore) { return ore==1015 || ore==1116 || ore==1117; }
        internal bool Prepare { get; private set; }
        internal bool Needs(int ore) { return (mask & (ore==1003 ? 1 : ore==1004 ? 2 : 0))!=0; }

        internal void Target(PlanetData p,long sp,long cp)
        {
            if(home!=p || sp>structure || cp>cells) next=0;
            if(home!=p) { mask=0; last=-1; Prepare=Shortcuts=false; scanned.Clear(); }
            home=p; structure=sp; cells=cp;
        }

        // Reserve veins tapped by the human before budgeting our own shell.
        private static bool Taken(PlanetFactory f,int id)
        {
            return id>0 && id<f.entityCursor && f.entityPool[id].id==id && FactoryStock.Foreign(f,id);
        }
        internal static int Deficit(long silicon,long titanium,double fraction,double rate)
        {
            double scale=fraction*Math.Min(1,rate/(.94*.94));
            return (silicon<1570000*scale ? 1 : 0) | (titanium<1220000*scale ? 2 : 0);
        }
        private readonly Dictionary<PlanetData,long[]> scanned=new Dictionary<PlanetData,long[]>();
        private System.Threading.Tasks.Task<long[]> pending;
        private PlanetData surveying;
        private static long[] ReadOre(PlanetData p)
        {
            var totals=new long[5];
            lock(p.veinGroupsLock)
            {
                var groups=p.runtimeVeinGroups;
                if(groups!=null) foreach(var g in groups)
                {
                    if(g.type==EVeinType.Silicium) totals[0]+=g.amount;
                    if(g.type==EVeinType.Titanium) totals[1]+=g.amount;
                    if(g.type==EVeinType.Fireice) totals[2]+=g.amount;
                    if(g.type==EVeinType.Bamboo) totals[3]+=g.amount;
                    if(g.type==EVeinType.Crysrub) totals[4]+=g.amount;
                }
            }
            return totals;
        }
        private IEnumerable<PlanetData> Neighbours()
        {
            return GameMain.data.galaxy.stars.Where(s=>s!=null && s!=home.star && s.planets!=null &&
                (home.uPosition-s.uPosition).magnitude<14400000).OrderBy(s=>(home.uPosition-s.uPosition).magnitude)
                .Take(4).SelectMany(s=>s.planets).Where(p=>p!=null && p.type!=EPlanetType.Gas &&
                    (p.windStrength>0 || p.luminosity>0));
        }
        private void Survey(PlanetData missing)
        {
            if(pending!=null)
            {
                if(!pending.IsCompleted) return;
                var task=pending;
                pending=null;
                long[] found=task.IsFaulted ? new long[5] : task.Result;
                if(surveying.galaxy!=home.galaxy) return;
                scanned[surveying]=found;
                Debug.Log("DSP Layout Planner site search: warp survey planet="+surveying.id+
                    " Si/Ti/ice/spin/org="+string.Join("/",found)+" sea="+surveying.waterItemId+" wind="+surveying.windStrength+
                    (task.IsFaulted ? " error="+task.Exception.GetBaseException().Message : ""));
            }
            var p=missing ?? Neighbours().FirstOrDefault(x=>!scanned.ContainsKey(x) && RemoteTerrain.Available(x) &&
                (x.factory==null || x.runtimeVeinGroupsScanned));
            if(p==null || scanned.ContainsKey(p)) return;
            if(p.runtimeVeinGroupsScanned) { scanned[p]=ReadOre(p); next=GameMain.gameTick+600; return; }
            if(p.factory!=null) return;
            // One detached copy at a time, as in RemoteTerrain. No mutation of live scan flags.
            surveying=p;
            var copy=PlanetData.GetUnloadedCopy(p);
            pending=System.Threading.Tasks.Task.Factory.StartNew(()=>{
                try { copy.RegenerateRawDataImmediately(); return ReadOre(copy); }
                finally { PlanetData.ReleaseCopy(copy); }
            },System.Threading.CancellationToken.None,System.Threading.Tasks.TaskCreationOptions.None,
                System.Threading.Tasks.TaskScheduler.Default);
        }
        internal PlanetData SourceFor(int ore,Func<PlanetData,bool> allowed)
        {
            if(ore==1116)
                return GameMain.data.galaxy.stars.Where(s=>s!=null && s!=home.star && s.planets!=null &&
                    (home.uPosition-s.uPosition).magnitude<14400000).SelectMany(s=>s.planets)
                    .Where(p=>p!=null && p.waterItemId==1116 && ImportOrder.PoweredWorld(p) &&
                        RemoteTerrain.Available(p) && allowed(p)).OrderBy(p=>(home.uPosition-p.uPosition).magnitude).FirstOrDefault();
            int index=ore==1003 ? 0 : ore==1004 ? 1 : ore==1015 ? 3 : ore==1117 ? 4 : 2;
            return Neighbours().Where(p=>scanned.ContainsKey(p) && ImportOrder.PoweredWorld(p) &&
                RemoteTerrain.Available(p) && allowed(p) &&
                (p.factory==null ? scanned[p] : ReadOre(p))[index]>=60000)
                .OrderBy(p=>(home.uPosition-p.uPosition).magnitude/2400000d+Math.Max(0,1-p.windStrength))
                .FirstOrDefault();
        }
        internal void Poll(RemoteIndustry owner,Player body)
        {
            long now=GameMain.gameTick;
            if(now<next) return;
            next=now+3600;
            var h=GameMain.history;
            if(home==null || home.factory==null || body==null || body.factory!=home.factory || home.star==null ||
                h==null || !h.TechUnlocked(1605) || GameMain.data==null || GameMain.data.galaxy==null) return;
            try
            {
                long sp=structure,cp=cells;
                var launch=owner.Launch;
                if(launch!=null && launch.Home==home && launch.Layer!=null && !launch.Parked)
                    DysonForecast.RemainingForLayer(launch.Layer,out sp,out cp);
                long si=0,ti=0,privateSi=0,privateTi=0;
                foreach(var p in home.star.planets)
                {
                    if(p==null || p.type==EPlanetType.Gas || p.windStrength<=0 && p.luminosity<=0) continue;
                    if(p.scanning || p.loading || p.factoryLoading) return;
                    var f=p.factory;
                    if(f==null)
                    {
                        long[] ore;
                        if(p.runtimeVeinGroupsScanned) ore=ReadOre(p);
                        else if(!scanned.TryGetValue(p,out ore)) { Survey(p); return; }
                        si+=ore[0]; ti+=ore[1];
                        continue;
                    }
                    if(f.veinPool==null || f.entityPool==null) return;
                    for(int i=1;i<f.veinCursor;i++)
                    {
                        var v=f.veinPool[i];
                        if(v.id!=i || v.amount<=0 || v.productId!=1003 && v.productId!=1004) continue;
                        if(v.productId==1003) si+=v.amount; else ti+=v.amount;
                        if(v.minerCount==0) continue;
                        if(Taken(f,v.minerId0) || Taken(f,v.minerId1) || Taken(f,v.minerId2) || Taken(f,v.minerId3))
                        { if(v.productId==1003) privateSi+=v.amount; else privateTi+=v.amount; }
                    }
                }
                double left=.42*sp/7560d+.13*cp/82604d+.25*(1-new[]{1104,1131,1606,1705,1416}.Count(h.TechUnlocked)/5d)
                    +.20*Math.Max(0,1-home.factory.entityCount/20000d);
                bool possible=GameMain.data.galaxy.starCount>1 && (sp>0 || cp>0) &&
                    (launch==null || !launch.Parked) && Neighbours().Any();
                mask=possible && !GameMain.data.gameDesc.isInfiniteResource ?
                    Deficit(si-privateSi,ti-privateTi,left,h.miningCostRate) : 0;
                Shortcuts=possible && sp>1500;
                Prepare=Shortcuts && !Urgent && (!h.logisticShipWarpDrive || h.universeObserveLevel<3) &&
                    !owner.Balance.FireVein && !home.star.planets.Any(p=>p!=null && p.gasItems!=null && p.gasItems.Contains(1011));
                int decision=Prepare ? -2 : mask;
                if(last!=decision || cost!=h.miningCostRate)
                {
                    cost=h.miningCostRate; last=decision;
                    double scale=left*Math.Min(1,cost/(.94*.94));
                    Debug.Log("DSP Layout Planner site search: warp plan="+(Urgent ? "now" : Prepare ? "launch" : "none")+
                        " mask="+mask+" sp="+sp+" cp="+cp+" cost="+cost+" Si="+si+"-"+privateSi+"/"+Math.Ceiling(1570000*scale)+
                        " Ti="+ti+"-"+privateTi+"/"+Math.Ceiling(1220000*scale)+" stars="+GameMain.data.galaxy.starCount);
                }
                next=now+36000;
                if((Urgent || Prepare || h.logisticShipWarpDrive && Shortcuts) && h.universeObserveLevel>=3)
                {
                    Survey(null);
                    if(pending!=null) next=now+600;
                }
            }
            catch(Exception e) { next=now+36000; Debug.LogWarning("DSP Layout Planner site search: warp reserve deferred "+e.Message); }
        }
    }

    internal sealed partial class RemoteIndustry
    {
        private long nextWarpOffer;

        internal const int WarpDriveTech=3404;

        // Compare the additional research with the remaining lots on a real lane.
        // Count shared prerequisites once and skip work the shell already needs.
        internal bool PaysForWarp(PlanetData home,Dictionary<int,long> demand,HashSet<int> required)
        {
            var h=game.history;
            if(Current!=this || home==null || worker.factory!=home.factory || h.logisticShipWarpDrive ||
                !h.RecipeUnlocked(79) || h.TechUnlocked(WarpDriveTech) || hubs.Count==0) return false;
            var drive=LDB.techs.Select(WarpDriveTech);
            if(drive==null || drive.UnlockFunctions==null || !drive.UnlockFunctions.Contains(17)) return false;
            var pending=new Stack<TechProto>();
            var seen=new HashSet<int>();
            pending.Push(drive);
            double hashes=0;
            float scale=h.logisticShipSpeedScale;
            while(pending.Count>0)
            {
                var tech=pending.Pop();
                if(tech==null || !tech.Published || tech.IsObsolete) return false;
                if(!seen.Add(tech.ID) || h.TechUnlocked(tech.ID)) continue;
                if(!required.Contains(tech.ID)) hashes+=DysonForecast.HashesRemaining(tech,h.TechState(tech.ID));
                for(int n=0;tech.UnlockFunctions!=null && n<tech.UnlockFunctions.Length;n++)
                    if(tech.UnlockFunctions[n]==16) scale+=(float)tech.UnlockValues[n];
                foreach(int id in (tech.PreTechs??Array.Empty<int>()).Concat(tech.PreTechsImplicit??Array.Empty<int>()))
                    pending.Push(LDB.techs.Select(id));
            }
            double setup=hashes/Math.Max(1,h.techSpeed);
            double make=LDB.recipes.Select(79).TimeSpend/Math.Max(0.1f,worker.mecha.replicateSpeed);
            var network=game.galacticTransport;
            foreach(int id in hubs.Keys)
            {
                if(id<=0 || id>=network.stationCursor) continue;
                var hub=network.stationPool[id];
                if(!Owns(home,hub)) continue;
                var lane=WarpSupply.Quote(home,hub,demand,h.logisticShipSailSpeed*scale,h.logisticShipWarpSpeed*scale);
                if(lane.Gain*lane.Trips>setup+Math.Ceiling(lane.Trips/4.0)*make) return true;
            }
            return false;
        }

        // Consume a pair per round trip. Do not block ordinary ships if the
        // companion is occupied or the next batch of fuel is not affordable.
        internal IAutomaticConstruction NextWarp(PlanetData home,Dictionary<int,long> demand)
        {
            if(Current!=this || demand==null || home==null || worker.factory!=home.factory ||
                !game.history.logisticShipWarpDrive || GameMain.gameTick<nextWarpOffer ||
                !AutoBuilder.CanStartSurfaceOrder(worker)) return null;
            nextWarpOffer=GameMain.gameTick+600;
            var ports=game.galacticTransport;
            WarpSupply best=null;
            foreach(int id in hubs.Keys)
            {
                if(id<=0 || id>=ports.stationCursor) continue;
                var hub=ports.stationPool[id];
                if(!Owns(home,hub)) continue;
                var plan=WarpSupply.Offer(worker,home,hub,demand);
                if(plan!=null && (best==null || plan.Saved>best.Saved)) best=plan;
            }
            return best;
        }
    }

    internal sealed class WarpSupply : IAutomaticConstruction
    {
        private const int Warper=1210,Green=6005,Lens=1209;
        private readonly Player actor;
        private readonly RemoteIndustry owner;
        private readonly PlanetData home;
        private readonly StationComponent hub;
        private readonly int material,count,recipe;
        private readonly double threshold;
        private MallStock.Box depot;
        private SurfaceWalk walk;
        private ForgeTask craft;
        private bool disposed;
        public bool Complete {get;private set;}
        public string Status {get;private set;}
        internal double Saved {get; private set;}

        private WarpSupply(Player worker,PlanetData world,StationComponent station,int input,int quantity,int make,
            MallStock.Box source,double saved,double distance)
        {
            owner=RemoteIndustry.Current;
            actor=worker;
            home=world;
            hub=station;
            material=input;
            count=quantity;
            recipe=make;
            depot=source;
            Saved=saved;
            threshold=distance;
            Status="장거리 물류선 워퍼 준비 · 충전·제작·운반 포함 약 "+(int)(Saved/60)+"초 절감";
        }

        private static long Promised(Player actor,int material)
        {
            var h=GameMain.history;
            if(h.currentTech<=0) return 0;
            var tech=LDB.techs.Select(h.currentTech);
            if(tech==null || tech.Items==null) return 0;
            int slot=Array.IndexOf(tech.Items,material);
            if(slot>=0)
                return ResearchSupply.ItemsNeeded(DysonForecast.HashesRemaining(tech,h.TechState(tech.ID)),
                    tech.ItemPoints[slot],actor.mecha.lab.itemPoints.GetCount(material));
            if(material==Lens && tech.Items.Contains(Green)) return long.MaxValue;
            return 0;
        }

        internal struct Lane
        {
            internal double Gain,Threshold;
            internal long Trips;
        }

        internal static Lane Quote(PlanetData home,StationComponent hub,Dictionary<int,long> demand,float sail,float warp)
        {
            var best=new Lane();
            var history=GameMain.history;
            var network=GameMain.data.galacticTransport;
            int fleet=hub.idleShipCount+hub.workShipCount;
            if(hub.storage==null || hub.warperNecessary || fleet<=0 || hub.energyPerTick<=0 ||
                history.logisticShipCarries<=0 || warp<=sail+1 || sail<=0) return best;
            double charge=hub.energyPerTick*FactorySurvey.NetworkFraction(home.factory.powerSystem,hub.pcId,hub.entityId,0);
            foreach(var stock in hub.storage)
            {
                long units;
                if(stock.itemId<=0 || stock.remoteLogic!=ELogisticStorage.Demand ||
                    !demand.TryGetValue(stock.itemId,out units) && !demand.TryGetValue(RemoteSmelter.Ore(stock.itemId),out units) ||
                    units<=stock.count+Math.Max(0,stock.remoteOrder)) continue;
                for(int id=1;id<network.stationCursor;id++)
                {
                    var other=network.stationPool[id];
                    if(other==null || other.gid!=id || other.planetId==home.id || other.planetId/100!=home.id/100 ||
                        other.storage==null || !other.storage.Any(s=>s.itemId==stock.itemId && s.remoteLogic==ELogisticStorage.Supply)) continue;
                    var world=home.galaxy.PlanetById(other.planetId);
                    if(world==null || other.isCollector && !hub.includeOrbitCollector) continue;
                    double distance=(home.uPosition-world.uPosition).magnitude;
                    if(distance<20000 || distance>hub.tripRangeShips) continue;
                    long energy=hub.CalcTripEnergyCost(distance+home.realRadius+world.realRadius,sail,false);
                    if(energy+LogisticsSimulation.WarpSurcharge>hub.energyMax) continue;
                    double saving=LogisticsSimulation.WarpGain(FreightNetwork.Travel(home,hub,other,sail,0),FreightNetwork.Travel(home,hub,other,sail,warp),
                        fleet,energy,charge);
                    long trips=1+(units-stock.count-Math.Max(0,stock.remoteOrder)-1)/history.logisticShipCarries;
                    if(saving*trips<=best.Gain*best.Trips) continue;
                    best.Gain=saving;
                    best.Threshold=ImportStationPower.WarpThreshold(distance/2);
                    best.Trips=trips;
                }
            }
            return best;
        }

        internal static WarpSupply Offer(Player actor,PlanetData home,StationComponent hub,Dictionary<int,long> demand)
        {
            WarpSupply order;
            Bid(actor,home,hub,demand,true,out order);
            return order;
        }

        internal static double Bid(Player actor,PlanetData home,StationComponent hub,Dictionary<int,long> demand,
            bool commit,out WarpSupply order)
        {
            order=null;
            var history=GameMain.history;
            if(!history.logisticShipWarpDrive || hub.warperCount>=2 || hub.warperMaxCount<2) return 0;
            var lane=Quote(home,hub,demand,history.logisticShipSailSpeedModified,history.logisticShipWarpSpeedModified);
            double gain=lane.Gain,threshold=lane.Threshold;
            int pairs=(int)Math.Min(8,lane.Trips);
            if(gain<=0 || pairs==0) return 0;
            int requested=Math.Min(2*pairs-hub.warperCount,hub.warperMaxCount-hub.warperCount);
            var f=home.factory;
            var end=f.entityPool[hub.entityId].pos;
            foreach(int item in new[]{Warper,Green,Lens})
            {
                int recipe=item==Warper ? 0 : item==Green ? 79 : 78;
                var spec=recipe==0 ? null : LDB.recipes.Select(recipe);
                if(recipe!=0 && (spec==null || !spec.Handcraft || !history.RecipeUnlocked(recipe) || actor.mecha.forge.tasks.Count!=0)) continue;
                int yield=item==Green ? 8 : 1;
                var boxes=MallStock.Reserves(f).Where(b=>b.Item==item && !b.FeedsAnotherLine(f) &&
                    !SurfaceWalk.UnreachableDepot(f,b.Entity) && b.PickupCount(f)>0).ToArray();
                int held=actor.package.GetItemCount(item);
                long free=held+boxes.Sum(b=>(long)b.PickupCount(f))-Promised(actor,item);
                if(free<=0) continue;
                int goal=(int)Math.Min(free,(requested+yield-1)/yield);
                if(goal<=0) continue;
                var depot=held>=goal ? null : boxes.OrderBy(b=>(f.entityPool[b.Entity].pos-actor.position).sqrMagnitude).FirstOrDefault();
                int units=Math.Min(goal,held+(depot==null ? 0 : Math.Min(depot.PickupCount(f),RemoteProcurement.CargoRoom(actor,item))));
                if(units*yield+hub.warperCount<2 || recipe!=0 && RemoteProcurement.CargoRoom(actor,Warper)<units*yield) continue;
                var first=depot==null ? actor.position : f.entityPool[depot.Entity].pos;
                double travel=(SurfaceGround.ArcLength(home,actor.position,first)+SurfaceGround.ArcLength(home,first,end))*
                    60/Math.Max(0.1f,actor.mecha.walkSpeed);
                double cost=recipe==0 ? 0 : units*LDB.recipes.Select(recipe).TimeSpend/Math.Max(0.1f,actor.mecha.replicateSpeed);
                double net=gain*Math.Min(pairs,(units*yield+hub.warperCount)/2)-cost-travel;
                if (net>0)
                {
                    if (commit) order=new WarpSupply(actor,home,hub,item,units,recipe,depot,net,threshold);
                    return net;
                }
            }
            return 0;
        }

        private bool Approach(Vector3 target)
        {
            if((actor.position-target).sqrMagnitude<=64) return true;
            walk=SurfaceWalk.BeginApproach(actor,target,5,8);
            return false;
        }

        public void Tick()
        {
            if(disposed || Complete || GameMain.isPaused) return;
            if(owner==null || RemoteIndustry.Current!=owner || actor!=AutomationActor.Current || actor.factory!=home.factory ||
                !owner.Owns(home,hub) || hub.warperNecessary) { Complete=true; return; }
            try
            {
                if(SurfaceWalk.Pending(ref walk,GameMain.gameTick)) return;
                var bag=actor.package;
                var forge=actor.mecha.forge;
                if(depot!=null)
                {
                    Status="워퍼 자재 수거 · "+LayoutPlanner.ItemName(material);
                    if(depot.Find(actor.factory)==null || depot.FeedsAnotherLine(actor.factory))
                    { Complete=true; return; }
                    if(!Approach(actor.factory.entityPool[depot.Entity].pos)) return;
                    MallStock.Take(actor,depot,Math.Max(0,count-bag.GetItemCount(material)));
                    depot=null;
                }
                if(recipe!=0 && craft==null)
                {
                    if(bag.GetItemCount(material)<count || !GameMain.history.RecipeUnlocked(recipe) ||
                        bag.GetItemCount(material)+MallStock.Count(actor.factory,material)-count<Promised(actor,material) ||
                        forge.tasks.Count!=0 || forge.PredictTaskCount(recipe,count)<count)
                    { Complete=true; return; }
                    craft=forge.AddTask(recipe,count);
                    if(craft==null) { Complete=true; return; }
                    Status="물류선 왕복 워퍼 제작 · "+LayoutPlanner.ItemName(material)+" "+count+"개 사용";
                }
                if(!Approach(actor.factory.entityPool[hub.entityId].pos)) return;
                if(craft!=null && forge.tasks.Contains(craft)) return;
                int amount=Math.Min(Math.Min(hub.warperMaxCount-hub.warperCount,count*(material==Green?8:1)),
                    bag.GetItemCount(Warper));
                if(amount>0 && hub.warperCount+amount>=2 && GameMain.history.logisticShipWarpDrive)
                {
                    int inc;
                    int paid=bag.TakeItem(Warper,amount,out inc);
                    hub.warperCount+=paid;
                    if(hub.warperCount>=2) hub.warpEnableDist=threshold;
                    FactoryStock.Changed(actor.factory);
                    Status="물류선 워퍼 "+paid+"개 보급 · 장거리 항로 워프 운항";
                }
                Complete=true;
            }
            catch(ProductionSiteUnavailable) { Complete=true; Status="워퍼 보급 경로 재검토 · 기존 물류 운항 유지"; }
        }

        public void Dispose()
        {
            if(walk!=null) walk.Dispose();
            walk=null;
            disposed=true;
        }
    }
}
