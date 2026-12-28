using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed partial class FactoryExpansion
    {
        private sealed class Sink
        {
            internal int Held, Refills;
            internal long Generation, Tick, Received;
            internal double Rate;
        }
        private readonly Dictionary<int,Sink> sinks=new Dictionary<int,Sink>();
        private double Delivered(Player player,int id,out int anchor)
        {
            var f=player.factory;
            anchor=0;
            double rate=0;
            foreach (var box in MallStock.OwnedReserves(f,id))
            {
                var store=box.Find(f);
                long generation=FactoryStock.Generation(f,box.Entity);
                int held=store.GetItemCount(id);
                long tick=GameMain.gameTick;
                Sink sink;
                if (!sinks.TryGetValue(box.Entity,out sink) || sink.Generation!=generation || tick<sink.Tick)
                {
                    sinks[box.Entity]=new Sink { Held=held, Tick=tick, Generation=generation };
                    continue;
                }
                if (held>sink.Held && FactoryStock.ReceivedSince(f,store,id,sink.Tick))
                {
                    ++sink.Refills;
                    sink.Received+=held-sink.Held;
                    sink.Rate=sink.Received*3600.0/Math.Max(1,tick-sink.Tick);
                }
                sink.Held=held;
                double current=Math.Min(FactoryStock.BoxRate(f,box.Entity),FactoryStock.RefillRate(f,box.Entity));
                if (sink.Refills<1 || current<=0) continue;
                anchor=box.Entity;
                if (sink.Refills>=2) rate+=Math.Min(current,sink.Rate);
            }
            return rate;
        }
        private bool TryStarterUpgrade(Player player,SurfaceOutlet[] known)
        {
            if (!Scoped || Job!=null || !GameMain.history.TechUnlocked(1002)) return false;
            int belt,sorter;
            double belts=Delivered(player,2001,out belt), sorters=Delivered(player,2011,out sorter);
            if (belt==0 || belts<=0 || sorter!=0 && sorters<=0) return false;
            var f=player.factory;
            foreach (int id in new[]{2001,2011})
            {
                long retry;
                if (deferred.Contains(id) || supplierRetry.TryGetValue(id,out retry) && GameMain.gameTick<retry) continue;
                double residual=id==2001 ? 60-belts : 24-sorters;
                if (residual<=.01) continue;
                var kit=FactoryStock.InstallationNeeds(f);
                long held=player.package.GetItemCount(id)+MallStock.OwnedReserves(f,id).Sum(b=>(long)MallStock.LivePickupCount(f,b));
                long units=kit.Order(id,held,0,0,MallStock.Target(id));
                if (units<=0) continue;
                var make=LDB.items.Select(id).maincraft;
                if (make==null || !GameMain.history.RecipeUnlocked(make.ID) || !GameMain.history.ItemUnlocked(id) ||
                    !LayoutPlanner.Supports(LDB.items.Select(2303),make)) continue;
                try
                {
                    // The continuous solver prices r50 and its feeds if there is no spare circuit outlet.
                    var line=new ProductionChain(Phase,make,id,residual,known,units,new HashSet<int>{id},
                        unlockedOnly:true,continuous:true,stockFinalProduct:true)
                    {
                        ResizeCampaignLine=true,LocalStockSearch=true,OptionalStock=kit.Due(id)==0,
                        PreferredCenters=AutoBuilder.StarterCenters(f.planet,f.entityPool[belt].pos)
                    };
                    item=id; rate=residual; Chain=line;
                    queuedSupplier=sizedItem=id;
                    researchGoal=0; forecastProject=researchWork=researchComponent=false;
                    return true;
                }
                catch (ProductionSiteUnavailable error) { Phase.Capture(error,id); DelaySupplier(id); }
            }
            return false;
        }

        // A home project has a separate, finite construction bill. It
        // cannot use an expedition's research runway or claim future cargo.
        private bool bandOrder;
        private long retryBand;
        private readonly Dictionary<int,long> retryAmmo=new Dictionary<int,long>();
        internal bool BandOrder { get { return bandOrder; } }
        internal bool SiloKitReady, EjectorKitReady;
        private int lastAmmunition,packedAmmunition;
        internal bool FinishPilot
        {
            get { return packedAmmunition!=0 && heldRows[1]==null; }
        }

        // Finish a paid workshop bill before accepting the other product.
        // Once both pads exist, an affordable rocket order must not
        // repeatedly displace direct r70 production (or vice versa).
        internal static int FirstAmmunition(int silos,int guns,int siloKit,int gunKit,int packed,int last)
        {
            if (packed==1501 || packed==1503) return packed;
            if (silos==0 && siloKit==0) return 1503;
            if (guns==0 && gunKit==0) return 1501;
            return silos>0 && guns>0 && last==1503 ? 1501 : 1503;
        }

        // A live silo order and an r102 rescue share the worker's package.
        // Reprice the claim on each trip. Completion or cancellation clears
        // it with the order, so no inventory stays locked to an abandoned kit.
        internal static int FreeForMatrix(int planned,int held,int reserved)
        {
            if (planned<=0 || held<0 || reserved<0) return 0;
            return Math.Min(planned,Math.Max(0,held-reserved));
        }

        internal int BandClaim(int part)
        {
            bool held=heldRows!=null && heldRows[1]!=null && heldRows[1].Kit!=null && heldRows[1].Product==2312;
            if ((!bandOrder || Box==null || item!=2312) && !held || part!=1209 && part!=1305) return 0;
            var recipe=LDB.items.Select(2312).maincraft;
            int slot=recipe==null ? -1 : Array.IndexOf(recipe.Items,part);
            return slot<0 ? 0 : recipe.ItemCounts[slot];
        }

        internal static double SailBudget(double rockets,double shots)
        {
            // r83 uses two components. Each r81 consumes three sails.
            return Math.Max(0,shots)+6*Math.Max(0,rockets);
        }

        internal static int LaunchBatches(int product,long pending,int yield,bool installed)
        {
            if (pending<=0 || yield<=0) return 0;
            int cap=product==1503 ? (installed ? 6 : 1) : product==1501 ? (installed ? 30 : 5) : 0;
            return (int)Math.Min(cap,pending/yield);
        }

        internal static bool AmmoDue(Dictionary<int,long> retries,int product,long tick)
        {
            long until;
            if (!retries.TryGetValue(product,out until)) return true;
            if (tick<until) return false;
            retries.Remove(product);
            return true;
        }

        internal static double[] LaunchBids(int product,double goal,double delivered)
        {
            if (!(goal>delivered) || delivered<0 || double.IsInfinity(goal)) return new double[0];
            double[] steps=product==1503 ? new[]{5d,2d,1d,.5} :
                product==1501 ? new[]{22.5,10,5} : new double[0];
            return steps.Where(q=>q<=goal-delivered+.0001).ToArray();
        }

        internal static double[] ContinuousBids(int product,double goal,double delivered)
        {
            var small=LaunchBids(product,goal,delivered);
            if (small.Length==0) return small;
            var full=product==1503 ? new[]{15d,12d,10d} : new[]{180d,90d,45d};
            return full.Where(q=>q<=goal-delivered+.0001).Concat(small).ToArray();
        }

        internal static double[] BlockBids(int product,double goal,double delivered)
        {
            if (!(goal>delivered) || !(delivered>=0) || double.IsInfinity(goal)) return new double[0];
            double[] sizes=product==1501 ? new[]{45d,60d} : product==1503 ? new[]{3d,4d,5d} : new double[0];
            return sizes.Where(v=>v<=goal-delivered+.0001 && (goal-delivered-v<.0001 ||
                goal-delivered-v>=sizes[0]-.0001)).ToArray();
        }

        // Only the direct r70 branch goes to guns. Component sails and
        // launch rods are recursively charged to each r83 branch.
        internal static double[] WorkshopBids(int product,double goal,double delivered,bool commissioned)
        {
            var blocks=BlockBids(product,goal,delivered);
            if (!commissioned || !(goal>delivered) || delivered<0 || double.IsInfinity(goal)) return blocks;
            var minimum=product==1503 ? 1d : 10d;
            return blocks.Concat(LaunchBids(product,goal,delivered).Where(q=>q>=minimum))
                .Distinct().ToArray();
        }
        private long nextRocketLot,nextSailLot;
        private readonly Dictionary<int,long> workshopAfter=new Dictionary<int,long>();
        internal static int SuppliedPads(int product,double delivered,int limit)
        {
            if (limit<1 || !(delivered>0) || double.IsInfinity(delivered)) return 0;
            double perPad=product==1501 ? 10 : product==1503 ? 4 : 0;
            return perPad==0 ? 0 : (int)Math.Min(limit,Math.Ceiling(delivered/perPad));
        }

        private readonly Dictionary<int,int> blockedRoutes=new Dictionary<int,int>();
        private bool BeginBandOrder(int product,double bid,long count,AutoBuilder kit,ProductionChain line)
        {
            Box=kit; Chain=line;
            if (line!=null) { line.Phase=Phase; line.LaunchWorkshop=true; }
            item=sizedItem=product; rate=bid;
            researchGoal=0;
            researchWork=researchComponent=forecastProject=false;
            lastBoundary[1]=0;
            bandOrder=true;
            UnityEngine.Debug.Log("DSP Layout Planner site search: launch "+(kit==null ? "line" : "kit")+
                " tick="+GameMain.gameTick+" product="+product+" bid="+bid+" units="+count);
            return true;
        }

        internal bool NextBandProject(LaunchContext order,SurfaceOutlet[] known,bool staging)
        {
            if (order==null || !order.Scale || !order.Overlap || !Scoped || Job!=null || heldRows[1]!=null ||
                order.Parked || !AutomationActor.IsCompanion || GameMain.gameTick<retryBand) return false;
            var worker=AutomationActor.Current;
            var f=worker.factory;
            if (f!=order.Home.factory || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            long now=GameMain.gameTick;
            var need=order.ReadLaunchDemand();
            bool firstEjector=FirstAmmunition(order.Installed(2312),order.Installed(2311),
                worker.package.GetItemCount(2312),worker.package.GetItemCount(2311),packedAmmunition,lastAmmunition)==1501;
            foreach (int product in firstEjector ? new[]{1501,1503} : new[]{1503,1501})
            {
                int type=product==1503 ? 2312 : 2311;
                bool closed=type==2311 && order.Installed(type)>0 && need.OpenCP<=0;
                long pending=product==1503 ? need.PlanSP-need.LoadedR : need.PlanCP-need.Free-need.LoadedE;
                if (pending<=0 || product==1501 && !staging && !need.Trusted ||
                    !GameMain.history.ItemUnlocked(type) || !GameMain.history.ItemUnlocked(product)) continue;
                var make=LDB.items.Select(product).maincraft;
                if (make==null || !GameMain.history.RecipeUnlocked(make.ID)) continue;
                int lastRoute;
                if (blockedRoutes.TryGetValue(product,out lastRoute) && lastRoute!=f.entityCount)
                    retryAmmo.Remove(product);
                if (!AmmoDue(retryAmmo,product,now)) continue;
                int live=order.Installed(type);
                var sources=MallStock.In(f).Where(b=>b.Item==product && FactoryStock.Generation(f,b.Entity)>0 &&
                    b.Find(f)!=null).GroupBy(b=>b.Entity).Select(g=>g.First()).ToArray();
                long inventory=sources.Where(b=>b.Exports==0).Sum(b=>(long)b.Find(f).GetItemCount(product));
                double delivered=Math.Max(sources.Sum(b=>FactoryStock.RefillRate(f,b.Entity)),
                    Available(product,known.Where(o=>o.ItemId==product && !o.Finite && o.SelfFed &&
                        FactoryStock.Available(f,o)).GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray(),f));
                bool ready=inventory>0 || delivered>0;
                bool kitDue=live+ConstructionRecovery.PendingLaunchers(f,type)+worker.package.GetItemCount(type)+
                    MallStock.CollectableCount(f,type)<order.Target(type) &&
                    worker.package.GetItemCount(type)==0 && MallStock.CollectableCount(f,type)==0;
                if (live>0 && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                    live+ConstructionRecovery.PendingLaunchers(f,type)>=SuppliedPads(product,delivered,order.Target(type)))
                    kitDue=false;
                if (ready && kitDue && (live==0 || delivered>0 && !closed))
                {
                    var kit=LDB.items.Select(type).maincraft;
                    if (kit!=null && GameMain.history.RecipeUnlocked(kit.ID))
                        return BeginBandOrder(type,0,1,new AutoBuilder(new Dictionary<int,int>{{type,1}},
                            LayoutPlanner.ItemName(type),known) { Phase=Phase, ExpeditionEquipment=true,
                            CommissioningPower=true, LaunchMaterials=true },null);
                }
                // Only direct shots are r70 roots. Each r83 recursion pays
                // its own six component sails. A kit never supplies a rate.
                double target=order.Rate(type);
                if (ready && live==0 && worker.package.GetItemCount(type)>0) continue;
                bool modular=RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply;
                // Price a real r83 block at the first pre-registration
                // procurement turn too. CommissionBand still needs a layer.
                long reprice;
                bool continuousDue=!modular || !workshopAfter.TryGetValue(product,out reprice) || now>=reprice;
                if (continuousDue && packedAmmunition!=product && (live>0 || !staging && (ready || modular) ||
                    modular && !ready && (product==1503 || product==1501 && RemoteIndustry.Current.LocalRoutes.CanExtend)))
                {
                    foreach (double bid in modular ? WorkshopBids(product,target,delivered,live>0) : ContinuousBids(product,target,delivered))
                    {
                        long units=Math.Min(pending,(long)Math.Ceiling(bid*PlanningMinutes));
                        try
                        {
                            var line=new ProductionChain(Phase,make,product,bid,known,units,ProductionChain.Purpose.Launch);
                            return BeginBandOrder(product,bid,units,null,line);
                        }
                        catch (ProductionSiteUnavailable error)
                        {
                            var missing=error as MissingFactoryFeed;
                            if (missing!=null) MissingFuelInputs.Add(missing.Material);
                            if (error.UnroutedInputs!=null) MissingFuelInputs.UnionWith(error.UnroutedInputs);
                            UnityEngine.Debug.Log("DSP Layout Planner site search: launch bid tick="+now+
                                " product="+product+" rate="+bid+" reason="+error.Message);
                        }
                    }
                }
                if (ready || closed || live>0 && packedAmmunition!=product && modular &&
                    (now<(product==1503 ? nextRocketLot : nextSailLot) || product==1503 && need.OpenSP<=0 ||
                    product==1501 && need.OpenCP<=0))
                {
                    if (packedAmmunition==product) packedAmmunition=0;
                    continue;
                }

                // Commission a real assembler even when no continuous
                // feed can be reserved. Every input must arrive in the bag
                // before a finite order can be released to the workshop.
                int batches=LaunchBatches(product,pending,make.ResultCounts[0],order.Installed(type)>0);
                if (live>0 && product==1503) batches=Math.Min(live,batches);
                if (batches<=0) continue;
                var bill=new Dictionary<int,int>();
                for (int i=0;i<make.Items.Length;i++) bill.Add(make.Items[i],batches*make.ItemCounts[i]);
                int size=batches*make.ResultCounts[0];
                if (bill.Any(p=>RemoteIndustry.Spendable(worker,p.Key)<p.Value))
                {
                    return BeginBandOrder(product,0,size,new AutoBuilder(bill,LayoutPlanner.ItemName(product),known)
                        { Phase=Phase,ExpeditionEquipment=true,CommissioningPower=true,LaunchMaterials=true },null);
                }
                try
                {
                    var lot=ProductionChain.CarriedStudyLot(make,product,1,known,size);
                    if (live>0 && modular)
                    {
                        if (product==1503) nextRocketLot=now+54000;
                        else nextSailLot=now+54000;
                    }
                    return BeginBandOrder(product,1,size,null,lot);
                }
                catch (ProductionSiteUnavailable error)
                {
                    blockedRoutes[product]=f.entityCount;
                    retryAmmo[product]=now+7200;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: launch lot tick="+now+
                        " product="+product+" reason="+error.Message);
                }
            }
            return false;
        }

        // Finite sphere equipment is deliberately outside the recurring mall.
        // Replace the missing quantity on every quote. Paid ghosts and installed
        // rows leave this queue before another line can be commissioned.
        internal readonly Dictionary<int,long> LauncherOrders=new Dictionary<int,long>();
        internal bool NextLaunchKit(LaunchContext order,SurfaceOutlet[] known,double window)
        {
            if (order==null || !order.Scale || !Scoped || !SupplierDue() || KitDue()) return false;
            var worker=AutomationActor.Current;
            var factory=worker.factory;
            var d=order.ReadLaunchDemand();
            long now=GameMain.gameTick;
            foreach (int id in new[]{2312,2311})
            {
                int installed=order.Installed(id);
                long held=worker.package.GetItemCount(id)+MallStock.OwnedReserves(factory,id)
                    .Sum(b=>(long)MallStock.LivePickupCount(factory,b));
                long units=LauncherOrders[id]=PhaseCPolicy.Kits(order.Target(id),installed,held,
                    ConstructionRecovery.PendingLaunchers(factory,id));
                long until;
                if (units==0 || (id==2312 ? d.PlanSP : d.PlanCP)==0 || !GameMain.history.ItemUnlocked(id) ||
                    supplierRetry.TryGetValue(id,out until) && now<until) continue;
                var make=LDB.items.Select(id).maincraft;
                if (make==null || !GameMain.history.RecipeUnlocked(make.ID) || !LayoutPlanner.HasMaterialStreams(make)) continue;
                double requested=CapRow(make,id,Math.Max(1,units/PlanningMinutes),double.MaxValue);
                double setup=EstimateSetup(make,id,requested);
                if (requested<=0 || !(setup<window) || DeliveredKit(factory,id,known)) continue;
                try
                {
                    var line=new ProductionChain(Phase,make,id,requested,known,units,new HashSet<int>{id},
                        unlockedOnly:true,continuous:false,stockFinalProduct:true)
                        { LocalStockSearch=true,OptionalStock=false };
                    Chain=line; item=queuedSupplier=sizedItem=id; rate=requested;
                    researchGoal=0; researchWork=researchComponent=forecastProject=false;
                    nextSupplierReview=now+600;
                    return true;
                }
                catch (ProductionSiteUnavailable error) { Phase.Capture(error,id); DelaySupplier(id); }
            }
            return false;
        }
        private static bool DeliveredKit(PlanetFactory factory,int id,SurfaceOutlet[] known)
        {
            return known.Any(o=>o.ItemId==id && o.SelfFed && !o.Finite && o.PerMinute>0 &&
                FactoryStock.Available(factory,o)) || MallStock.OwnedReserves(factory,id).Any(b=>
                    FactoryStock.RefillRate(factory,b.Entity)>0);
        }

        private int queuedSupplier, lastSupplierCursor, lastQueueVersion;
        private long nextSupplierReview;
        private readonly SphereSchedule.SupplierTurn supplierTurn=new SphereSchedule.SupplierTurn();
        private readonly Dictionary<int,long> supplierRetry=new Dictionary<int,long>();
        private readonly Dictionary<int,int> supplierFailures=new Dictionary<int,int>();

        internal bool SupplierDue()
        {
            if(!AutomationActor.IsCompanion || Job!=null) return false;
            var worker=AutomationActor.Current;
            var factory=worker.factory;
            if(factory==null || !AutoBuilder.CanStartSurfaceOrder(worker)) return false;
            var history=GameMain.history;
            int topic=history.currentTech;
            if(Scoped && BootstrapPolicy.OpeningBlue(history)) return false;
            if(!supplierTurn.Due(GameMain.gameTick,topic,topic==0?0:history.TechState(topic).hashUploaded)) return false;
            if(!history.ItemUnlocked(2101) || !history.ItemUnlocked(2011) || !history.ItemUnlocked(2001) ||
                !history.ItemUnlocked(2302) || !history.ItemUnlocked(2303)) return false;
            return GameMain.gameTick>=nextSupplierReview || lastSupplierCursor!=GroundNews.Removals(factory) ||
                lastQueueVersion!=FactoryStock.InstallationNeeds(factory).Version;
        }

        private void EndSupplierTurn()
        {
            var history=GameMain.history;
            int topic=history.currentTech;
            supplierTurn.ReturnToStudy(GameMain.gameTick,topic,topic==0?0:history.TechState(topic).hashUploaded);
            queuedSupplier=0;
        }

        private void DelaySupplier(int product)
        {
            int count;
            supplierFailures.TryGetValue(product,out count);
            supplierFailures[product]=Math.Min(5,count+1);
            supplierRetry[product]=GameMain.gameTick+(1800L<<Math.Min(5,count));
        }

        // A denied input remains in the queue. Only a real producing line or a
        // reusable, paid batch workshop counts as the completion of a request.
        internal bool KitDue()
        {
            if (!Scoped) return false;
            var kit=FactoryStock.InstallationNeeds(AutomationActor.Current.factory);
            return kit.AfterBelts().Concat(BootstrapPolicy.WorkshopForPhaseA()).Any(id=>kit.Due(id)>0);
        }

        // Stock for later buildings can wait until the first station stands. Its parts need the same hands.
        private long nextStationNote;
        private bool StationFirst(long tick)
        {
            var industry=RemoteIndustry.Current;
            if(industry==null || !industry.Scaling || industry.Campaign.Controller==null ||
                !industry.Campaign.Controller.StationFirst()) return false;
            if(tick>=nextStationNote)
            {
                nextStationNote=tick+36000;
                UnityEngine.Debug.Log("DSP Layout Planner site search: supplier waits for station tick="+tick);
            }
            return true;
        }

        internal bool NextSupplier(SurfaceOutlet[] known)
        {
            if(!SupplierDue()) return false;
            var player=AutomationActor.Current;
            var factory=player.factory;
            var history=GameMain.history;
            var kit=FactoryStock.InstallationNeeds(factory);
            long tick=GameMain.gameTick;
            lastSupplierCursor=GroundNews.Removals(factory);
            nextSupplierReview=tick+600;
            lastQueueVersion=kit.Version;
            var load=new FactoryLoad(factory);
            // The opening belt and magnet share one build order. Starting nested
            // machines before their material path is usable can consume that kit.
            if(load.Production(2001)<=0) return false;
            if(TryDistrict(player,known)) return true;
            if(StationFirst(tick)) return false;
            if(!history.ItemUnlocked(ThermalFuelBudget.Plant) && history.TechUnlocked(BootstrapPolicy.BasicAssembling) &&
               unlockOrder!=null && unlockOrder.Any(t=>t.ID==1412) && (history.currentTech==0 || history.currentTech==1412))
            {
                var power=factory.powerSystem;
                long capacity=LDB.items.Select(BootstrapPolicy.WindTurbine).prefabDesc.genEnergyPerTick;
                if(power==null || power.genPool==null) return false;
                long installed=power.genPool.Take(power.genCursor).Where(g=>g.id>0 && g.wind).Sum(g=>g.genEnergyPerTick);
                if(BootstrapPolicy.GridStudy(load.Production(1202),load.Production(1301),load.Production(6001),installed,capacity))
                    return false;
            }
            if (TryStarterUpgrade(player,known)) return true;
            var stores=MallStock.In(factory).ToLookup(b=>b.Item);
            var queue=new List<SphereSchedule.Line>();
            var catalog=Scoped ? BootstrapPolicy.WorkshopForPhaseA() : BootstrapPolicy.Workshop;
            var balances=Scoped ? new Dictionary<int,int>() : null;
            var eligible=kit.AfterBelts().Concat(catalog.Where(id=>load.Demand(id)>load.Production(id)+0.01 ||
                Scoped && kit.Due(id)>0))
                .Distinct().ToArray();
            foreach(int id in eligible)
            {
                long retry;
                if(!history.ItemUnlocked(id) || supplierRetry.TryGetValue(id,out retry) && tick<retry) continue;
                var product=LDB.items.Select(id);
                RecipeProto recipe=product==null ? null : product.maincraft;
                if(recipe==null || !history.RecipeUnlocked(recipe.ID) || !LayoutPlanner.HasMaterialStreams(recipe)) continue;
                int output=Array.IndexOf(recipe.Results,id);
                if(output<0 || product.IsFluid || product.StackSize<1) continue;
                if(PlayerStock.Stands(factory,id,0,kit.Due(id)))
                {
                    kit.Supplied(id);
                    supplierFailures.Remove(id);
                    continue;
                }
                bool supplied=stores[id].Any(b=>b.Supplied) ||
                    known.Any(o=>o.ItemId==id && o.SelfFed && !o.Finite && o.PerMinute>0);
                double current=load.Production(id);
                if (Scoped && PhaseADecisions.KitItem(id))
                {
                    int anchor;
                    current=Math.Min(current,Delivered(player,id,out anchor));
                    if (anchor==0) supplied=false;
                }
                if((!Scoped || kit.Due(id)==0) && current>0 && current+0.01>=load.Demand(id) &&
                    (supplied || AutoBuilder.HasReusableWorkshop(player,id) || kit.Units(id)==0))
                {
                    kit.Supplied(id);
                    supplierFailures.Remove(id);
                    continue;
                }
                var machine=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null &&
                    p.prefabDesc.isAssembler && history.ItemUnlocked(p.ID) && LayoutPlanner.Supports(p,recipe))
                    .OrderBy(p=>p.Grade).ThenBy(p=>p.ID).FirstOrDefault();
                if(machine==null) continue;
                double one=LayoutPlanner.CyclesPerMinute(machine,recipe)*recipe.ResultCounts[output];
                long held=player.package.GetItemCount(id)+MallStock.CollectableCount(factory,id);
                int reserve=BootstrapPolicy.BasicSupply(id)?2*product.StackSize:Math.Max(1,Math.Min(product.StackSize,kit.Units(id)));
                long order=0;
                if (Scoped)
                {
                    held=player.package.GetItemCount(id)+MallStock.OwnedReserves(factory,id).Sum(b=>(long)MallStock.LivePickupCount(factory,b));
                    order=kit.Order(id,held,id==2001 ? kit.BeltDemand(kit.Units(id),1) : kit.Units(id),0,MallStock.Target(id));
                    if (order<=0 && current>=load.Demand(id)) continue;
                    reserve=(int)Math.Min(int.MaxValue,held+order);
                }
                if(supplied && RestockPlan.CoversSupplierWindow(current,load.Demand(id),held,reserve,kit.Units(id))) continue;
                double missing=load.Shortfall(id,held,reserve);
                if(missing<=0.01 && kit.Units(id)<=0) continue;
                // At most one row per decision. Do not duplicate a line whose
                // output needs transporting rather than expanding.
                double increase=Math.Max(1,Math.Min(one*3,Math.Max(one,missing)));
                long net;
                demand.TryGetValue(id,out net);
                long amount=Scoped ? Math.Max(order,Math.Max(0,reserve-held)) : Math.Max(net,Math.Max(kit.Units(id),reserve-held));
                int machines=Math.Max(1,(int)Math.Ceiling(increase/Math.Max(1,one)));
                int lanes=recipe.Items.Length+recipe.Results.Length;
                int belts=lanes*(LayoutPlanner.MinimumPitch(machine)*machines+2);
                var job=new SphereSchedule.Line(id,amount,current,increase,
                    ConstructionBudget.PlacementMinutes(belts+machines*(lanes+1)+2),held);
                ChargeKit(job,player,balances,machine.ID,machines);
                ChargeKit(job,player,balances,2001,belts);
                ChargeKit(job,player,balances,2011,machines*lanes+1);
                ChargeKit(job,player,balances,2101,1);
                queue.Add(job);
            }
            lastQueueVersion=kit.Version;
            if(queue.Count==0) return false;
            var ordered=new SphereSchedule(queue);
            var sequence=ordered.Order();
            if (Scoped && (ordered.Trials==0 || double.IsInfinity(ordered.Finish) || double.IsNaN(ordered.Finish))) return false;
            foreach(int id in sequence)
            {
                var job=queue.First(q=>q.Item==id);
                var recipe=LDB.items.Select(id).maincraft;
                try
                {
                    researchWork=researchComponent=forecastProject=false;
                    researchGoal=0;
                    item=id;
                    rate=job.Addition;
                    if(stores.Contains(id) && TryImproveStorage(player,id,recipe,stores[id],known,rate) && Job!=null)
                        return StartSupplier(id,job,ordered);
                    if(job.Existing>0 && job.Existing+0.01>=load.Demand(id))
                    {
                        Box=PlanStorage(player,id,known);
                        if(Box!=null) return StartSupplier(id,job,ordered);
                        DelaySupplier(id);
                        continue;
                    }
                    double retryRate;
                    if(limits.TryGetValue(id,out retryRate)) rate=Math.Min(retryRate,rate);
                    long units=(long)Math.Max(1,Math.Min(Math.Max(MallStock.Target(id),job.Remaining),rate*PlanningMinutes));
                    if (Scoped) units=(long)Math.Max(1,Math.Min(units,job.Remaining));
                    Chain=new ProductionChain(Phase,recipe,id,rate,known,units,new HashSet<int>{id},true,true,
                        stockFinalProduct:true) { ResizeCampaignLine=true,LocalStockSearch=true,OptionalStock=Scoped && kit.Due(id)==0 };
                    return StartSupplier(id,job,ordered);
                }
                catch(ProductionSiteUnavailable) { DelaySupplier(id); }
            }
            return false;
        }

        // The hub kit takes a thousand coils at once. They have no recurring
        // demand that the queue above could see.
        internal bool CoilLine(SurfaceOutlet[] known,int units)
        {
            const int coil=1202;
            long retry;
            var recipe=LDB.items.Select(coil).maincraft;
            if(Job!=null || recipe==null || !GameMain.history.RecipeUnlocked(recipe.ID) ||
                supplierRetry.TryGetValue(coil,out retry) && GameMain.gameTick<retry) return false;
            try
            {
                researchWork=researchComponent=forecastProject=false;
                researchGoal=0;
                item=coil;
                rate=90;
                Chain=new ProductionChain(Phase,recipe,coil,rate,known,units,new HashSet<int>{coil},true,true,
                    stockFinalProduct:true) { ResizeCampaignLine=true,LocalStockSearch=true };
                queuedSupplier=sizedItem=coil;
                sizingNote=" · 물류 작업대 코일 공급";
                UnityEngine.Debug.Log("DSP Layout Planner site search: supplier coils tick="+GameMain.gameTick+" missing="+units);
                return true;
            }
            catch(ProductionSiteUnavailable) { DelaySupplier(coil); return false; }
        }

        private static void ChargeKit(SphereSchedule.Line line,Player player,Dictionary<int,int> balances,int id,int required)
        {
            var recipe=LDB.items.Select(id).maincraft;
            int held=player.package.GetItemCount(id);
            if (balances!=null)
            {
                if (!balances.TryGetValue(id,out held))
                    held=(int)Math.Max(0,player.package.GetItemCount(id)-FactoryStock.InstallationNeeds(player.factory).Due(id));
                balances[id]=Math.Max(0,held-required);
            }
            line.Cost(id,Math.Min(held,required));
            if(held>=required || recipe==null) return;
            int cycles=1+(required-held-1)/Math.Max(1,recipe.ResultCounts[0]);
            for(int i=0;i<recipe.Items.Length;i++) line.Cost(recipe.Items[i],cycles*recipe.ItemCounts[i]);
        }

        private bool StartSupplier(int id,SphereSchedule.Line line,SphereSchedule schedule)
        {
            queuedSupplier=id;
            sizedItem=id;
            sizingNote=" · 스피어 완공용 공급 대기열";
            UnityEngine.Debug.Log("DSP Layout Planner site search: supplier item="+id+" existing="+line.Existing+
                " addition="+rate+" net="+line.Remaining+" alternatives="+schedule.Trials+
                " windowMinutes="+schedule.Finish.ToString("0.#"));
            return true;
        }
    }
}
