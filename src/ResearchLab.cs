using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class ResearchLab
    {
        internal readonly int StorageEntity;
        private readonly PlanetFactory factory;
        private readonly int labId, sorterId;
        private readonly Vector3 labPosition;
        internal readonly Vector3 StoragePosition;
        private int paidBeltTech;
        private long nextPaidBeltSurvey, paidBeltHashes;
        private int mixedTech;
        private long nextMixedSurvey;
        private long[] mixedProtected, mixedAvailable;
        private Vector3[] mixedSources;
        private long nextMixedTripSurvey, mixedTripTicks;
        private int lastMixedTech;
        private long lastMixedTick=-1, lastMixedRemaining;
        private Dictionary<int,int> lastMixedCargo;
        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<Vector3,long>> rejectedSites =
            new ConditionalWeakTable<PlanetFactory,Dictionary<Vector3,long>>();

        internal static void RejectSite(PlanetFactory factory, BuildPreview unit)
        {
            if (unit == null) return;
            var sites = rejectedSites.GetOrCreateValue(factory);
            foreach (var pos in sites.Where(k => k.Value <= GameMain.gameTick).Select(k => k.Key).ToArray()) sites.Remove(pos);
            sites[unit.lpos] = GameMain.gameTick + 36000;
        }

        internal static bool SiteAvailable(PlanetData planet, Vector3 position)
        {
            Dictionary<Vector3,long> sites;
            long until;
            return !rejectedSites.TryGetValue(planet.factory,out sites) || !sites.TryGetValue(position,out until) || until <= GameMain.gameTick;
        }

        private ResearchLab(PlanetFactory factory, int lab, InserterComponent sorter)
        {
            this.factory = factory;
            labId = lab;
            sorterId = sorter.id;
            StorageEntity = sorter.pickTarget;
            labPosition = factory.entityPool[factory.factorySystem.labPool[lab].entityId].pos;
            StoragePosition = StorageEntity > 0 ? factory.entityPool[StorageEntity].pos : labPosition;
        }

        internal bool Working()
        {
            FactorySystem system = factory.factorySystem;
            LabComponent lab = system.labPool[labId];
            if (lab.id != labId || !lab.researchMode || (factory.entityPool[lab.entityId].pos - labPosition).sqrMagnitude > 0.05f ||
                !Powered(factory.powerSystem, lab.pcId)) return false;
            if (sorterId == 0) return true;
            InserterComponent sorter = system.inserterPool[sorterId];
            if (sorter.id != sorterId || sorter.filter != 0 ||
                sorter.bidirectional ||
                sorter.insertTarget != lab.entityId || sorter.pickTarget != StorageEntity ||
                factory.entityPool[StorageEntity].storageId <= 0 ||
                (factory.entityPool[StorageEntity].pos - StoragePosition).sqrMagnitude > 0.05f)
                return false;
            StorageComponent storage = factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
            if (storage == null || storage.entityId != StorageEntity || storage.nextStorage != null || storage.previousStorage != null)
                return false;
            return Powered(factory.powerSystem, sorter.pcId);
        }

        private static bool Powered(PowerSystem power, int consumer)
        {
            if (consumer <= 0 || consumer >= power.consumerCursor || power.consumerPool[consumer].id != consumer)
                return false;
            int network = power.consumerPool[consumer].networkId;
            return network > 0 && network < power.networkServes.Length && power.networkServes[network] >= 0.1f;
        }

        internal int Entity { get { return factory.factorySystem.labPool[labId].entityId; } }

        internal bool ServesDirectly(ResearchLab target,TechProto tech)
        {
            if (StorageEntity<=0 || target==null || target.factory!=factory ||
                !ReadyFor(tech.ID) || !target.ReadyFor(tech.ID)) return false;
            int shortColors=0;
            for (int k=0;k<tech.Items.Length;k++)
                if (target.Points(tech.Items[k])<tech.ItemPoints[k]) shortColors++;
            if (shortColors!=1) return false;
            var system=factory.factorySystem;
            for (int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if (arm.id==i && arm.pickTarget==StorageEntity && arm.insertTarget==target.Entity &&
                    arm.filter==0 && !arm.bidirectional && Powered(factory.powerSystem,arm.pcId)) return true;
            }
            return false;
        }

        internal bool ReadyFor(int tech)
        {
            return Working() && factory.factorySystem.labPool[labId].techId == tech;
        }

        internal bool Researching(int tech)
        {
            return ReadyFor(tech) && factory.factorySystem.labPool[labId].replicating;
        }

        internal double FeedRate(int matrix)
        {
            if (factory.cargoTraffic==null || factory.cargoTraffic.beltCursor<=1 || factory.cargoTraffic.pathPool==null) return 0;
            return FactoryStock.ResearchRate(factory, Entity, matrix);
        }

        internal long PaidBeltHashes(TechProto tech)
        {
            if (tech == null || StorageEntity != 0 || tech.Items == null || tech.Items.Length != 1 || tech.ItemPoints[0] <= 0) return 0;
            if (paidBeltTech == tech.ID && GameMain.gameTick < nextPaidBeltSurvey) return paidBeltHashes;
            paidBeltTech = tech.ID;
            nextPaidBeltSurvey = GameMain.gameTick + 60;
            paidBeltHashes = 0;
            int color = tech.Items[0];
            foreach (var box in MallStock.In(factory).Where(b => b.Exports > 0 && b.Item == color))
            {
                var storage = box.Find(factory);
                if (storage == null || storage.GetItemCount(color) == 0) continue;
                int users = ResearchReaders(factory,box.Entity,color,0,labId);
                if (users > 0) paidBeltHashes += storage.GetItemCount(color) * 3600L / (users * (long)tech.ItemPoints[0]);
            }
            return paidBeltHashes;
        }

        // Return only the colors that a courier must add to a partially supplied lab.
        // Stock reserved for this lab's physical belt can cover the matching color.
        private int singleColorTopic,singleColorItem;

        internal static int FinishingColor(int[] colors,int[] costs,Func<int,long> points)
        {
            if (colors==null || costs==null || colors.Length<2 || colors.Length!=costs.Length) return 0;
            int missing=0;
            for (int i=0;i<colors.Length;i++)
            {
                if (colors[i]<6001 || colors[i]>6006 || costs[i]<=0) return 0;
                if (points(colors[i])>=costs[i]) continue;
                if (missing!=0) return 0;
                missing=colors[i];
            }
            return missing;
        }

        // Reservations belong to individual readers. If two idle labs
        // hold complementary colors, finish a set in one powered base
        // lab using a real pickup. No installed points move between labs.
        internal static ResearchLab FinishSet(Player player,TechProto tech,long remaining)
        {
            var f=player.factory;
            var sys=f.factorySystem;
            ResearchLab best=null;
            long backed=0;
            for(int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                if(unit.id!=i || !unit.researchMode || unit.techId!=tech.ID || unit.matrixServed==null ||
                    unit.replicating || FactoryStock.Generation(f,unit.entityId)<=0 || !Powered(f.powerSystem,unit.pcId))
                    continue;
                int missing=FinishingColor(tech.Items,tech.ItemPoints,id=>{
                    int k=Array.IndexOf(LabComponent.matrixIds,id);
                    return k<0 || k>=unit.matrixServed.Length ? 0 : unit.matrixServed[k];
                });
                if (missing==0 || player.package.GetItemCount(missing)<=0 && !MallStock.StudySources(f,missing).Any()) continue;
                var reader=Find(player,unit.entityId);
                if (reader==null || reader.Entity!=unit.entityId || !reader.ReadyFor(tech.ID) ||
                    FinishingColor(tech.Items,tech.ItemPoints,reader.Points)!=missing) continue;
                reader.singleColorTopic=tech.ID;
                reader.singleColorItem=missing;
                var cargo=reader.MixedDelivery(player,tech,remaining);
                if (cargo==null || cargo.Count!=1 || !cargo.ContainsKey(missing)) continue;
                long funded=ResearchSupply.FundedHashes(tech.ItemPoints,k=>reader.Points(tech.Items[k])+
                    (tech.Items[k]==missing ? 3600L*cargo[missing] : 0));
                if (funded<=backed) continue;
                best=reader;
                backed=funded;
            }
            return best;
        }

        internal Dictionary<int,int> MixedDelivery(Player player, TechProto tech, long remaining)
        {
            if (StorageEntity != 0 && !AutomationActor.IsCompanion || tech == null || !tech.IsLabTech || tech.Items.Length < 2)
                return null;
            long tick = GameMain.gameTick;
            if (!DirectStudy(tech.ID) && tick==lastMixedTick && tech.ID==lastMixedTech && remaining==lastMixedRemaining) return lastMixedCargo;
            lastMixedTick=tick;lastMixedTech=tech.ID;lastMixedRemaining=remaining;
            lastMixedCargo=QuoteMixedCargo(player,tech,remaining,tick);
            // A missing peer can null the bill after the last slot has been taken.
            if(lastMixedCargo==null && AutomationActor.IsCompanion && remaining>0 && StudyCargo.FreeSlots(player.package)==0 &&
                GameMain.history.currentTech==tech.ID && (AssignedReader(tech.ID) || ReadyFor(tech.ID) && SharedDepot()))
            {
                var held=new Dictionary<int,int>();
                var store=StorageEntity==0 ? null : factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
                for(int i=0;i<tech.Items.Length;i++)
                {
                    int id=tech.Items[i];
                    int n=(int)Math.Min(RemoteIndustry.Spendable(player,id),ResearchSupply.ItemsNeeded(remaining,tech.ItemPoints[i],Points(id)));
                    if(n>0 && store!=null) n=Math.Min(n,ReactorFuel.Room(store,LDB.items.Select(id)));
                    if(n>0) held[id]=n;
                }
                if(held.Count>0) lastMixedCargo=held;
            }
            return lastMixedCargo;
        }

        private Dictionary<int,int> QuoteMixedCargo(Player player, TechProto tech, long remaining, long tick)
        {
            if (!Working() || factory.factorySystem.labPool[labId].techId != tech.ID) return null;
            if (Buffered) return BufferQuote(player,tech,remaining);
            int[] colors = tech.Items, costs = tech.ItemPoints;
            var inside = colors.Select(Points).ToArray();
            long funded = ResearchSupply.FundedHashes(costs,i=>inside[i]);
            if (DirectStudy(tech.ID))
            {
                if (funded>0 || remaining<=0 || !AssignedReader(tech.ID)) return null;
                if (marginalColor!=0 && GameMain.history.TechState(tech.ID).curLevel!=quoteLevel) return null;
                return DirectBill(colors,costs,InletCoverage(tech,remaining,inside),remaining,id=>!matched && marginalColor!=0 && id!=marginalColor && id!=secondColor ? 0 :
                    player.package.GetItemCount(id)+
                    Math.Min(MallStock.CollectableCount(factory,id),ReactorFuel.Room(player.package,LDB.items.Select(id))));
            }
            // A small opening tower can own the same unfiltered chest before
            // there are enough workers to qualify for the bulk reader.
            if (funded==0 && colors.Length>1 && AutomationActor.IsCompanion &&
                GameMain.history.currentTech==tech.ID && SharedDepot())
                return SharedBill(player,tech,remaining);
            if (!inside.Any(p => p > 0) || funded >= remaining) return null;
            if (tech.ID != mixedTech || tick >= nextMixedSurvey)
            {
                if (mixedTech != tech.ID) nextMixedTripSurvey = 0;
                mixedTech = tech.ID;
                mixedProtected = new long[colors.Length]; mixedAvailable = new long[colors.Length];
                mixedSources = new Vector3[colors.Length];
                foreach (var box in MallStock.In(factory))
                {
                    int index = Array.IndexOf(colors,box.Item);
                    if (index < 0 || box.Entity == StorageEntity) continue;
                    int available = box.PickupCount(factory);
                    if (box.Exports != 0 && available < 12) available = 0;
                    mixedAvailable[index] += available;
                    if (available > 0 && (mixedSources[index] == Vector3.zero ||
                        (factory.entityPool[box.Entity].pos-player.position).sqrMagnitude < (mixedSources[index]-player.position).sqrMagnitude))
                        mixedSources[index] = factory.entityPool[box.Entity].pos;
                    if (box.Exports == 0) continue;
                    var storage = box.Find(factory);
                    int held = storage == null ? 0 : storage.GetItemCount(box.Item);
                    if (held <= available) continue;
                    int readers = ResearchReaders(factory,box.Entity,box.Item,0,labId);
                    if (readers > 0) mixedProtected[index] += 3600L * (held-available) / readers;
                }
                nextMixedSurvey = tick + (mixedAvailable.Any(n=>n>0) ? 60 : 300);
            }
            // A lab with its own delivery chest may also receive a color
            // directly from a filtered warehouse. Only count that reserve
            // after its belt has actually delivered to this lab. Otherwise
            // let the regular balanced delivery handle the whole chest.
            if (StorageEntity != 0)
            {
                var lab = factory.factorySystem.labPool[labId];
                bool connected = false;
                for (int i = 0; i < colors.Length; i++)
                {
                    if (mixedProtected[i] <= 0) continue;
                    int index = Array.IndexOf(LabComponent.matrixIds, colors[i]);
                    if (index < 0 || lab.matrixServed == null || lab.matrixServed[index] < costs[i]) return null;
                    connected = true;
                }
                if (!connected && !(singleColorTopic==tech.ID && singleColorItem>0 && funded==0 &&
                    FinishingColor(colors,costs,Points)==singleColorItem)) return null;
            }
            if (ResearchSupply.FundedHashes(costs,i=>inside[i]+mixedProtected[i]) >= remaining) return null;
            // Cap a trip at the current study's unpaid part and a physical inventory
            // stack. Completing that bill in one visit avoids returning for the same box.
            long other = player.mecha.coreEnergy > 0 && GameMain.history.autoManageLabItems ?
                ResearchSupply.FundedHashes(costs,i=>player.mecha.lab.itemPoints.GetCount(colors[i])) : 0;
            var system = factory.factorySystem;
            for (int j=1;j<system.labCursor && other<remaining;j++)
            {
                var unit = system.labPool[j];
                if (j==labId || unit.id!=j || !unit.researchMode || unit.techId!=tech.ID || unit.matrixServed==null ||
                    !Powered(factory.powerSystem,unit.pcId)) continue;
                other+=ResearchSupply.FundedHashes(costs,i=>unit.matrixServed[Array.IndexOf(LabComponent.matrixIds,colors[i])]);
            }
            long budget = Math.Max(0,remaining-other);
            long longestBacked = 0;
            for (int i=0;i<colors.Length;i++)
            {
                var proto = LDB.items.Select(colors[i]);
                long held = player.package.GetItemCount(colors[i]);
                long available = held + Math.Min(mixedAvailable[i],ReactorFuel.Room(player.package,proto));
                available = Math.Min(available,Math.Max(proto.StackSize,held));
                longestBacked = Math.Max(longestBacked,(inside[i]+mixedProtected[i])/costs[i]);
                budget = Math.Min(budget,(inside[i]+mixedProtected[i]+3600L*available)/costs[i]);
            }
            budget = Math.Min(budget,longestBacked);
            if (budget <= ResearchSupply.FundedHashes(costs,i=>inside[i])) return null;
            var cargo = new Dictionary<int,int>();
            for (int i=0;i<colors.Length;i++)
            {
                int needed = (int)ResearchSupply.ItemsNeeded(budget,costs[i],inside[i]+mixedProtected[i]);
                if (StorageEntity != 0 && needed > 0)
                {
                    var depot = factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
                    needed = Math.Min(needed, ReactorFuel.Room(depot, LDB.items.Select(colors[i])) / colors.Length);
                    if (needed == 0) return null;
                }
                if (needed > 0) cargo.Add(colors[i],needed);
            }
            if (cargo.Count == 0 || cargo.Count == colors.Length) return null;
            // With the complete outstanding bill already in stock, a color with no
            // automatic inlet needs this same trip later. Use the first free work window.
            bool finalTrip = budget >= remaining-other && cargo.Keys.All(color=>FeedRate(color)<=0);
            if (!finalTrip && funded > 0 && !cargo.Any(n=>player.package.GetItemCount(n.Key)>0))
            {
                // While the lab is computing, price the remaining walk against its paid
                // runway. Keep the five-second survey interval in the departure window.
                if (tick >= nextMixedTripSurvey)
                {
                    nextMixedTripSurvey=tick+300;
                    mixedTripTicks=0;
                    foreach (var entry in cargo)
                    {
                        var source=mixedSources[Array.IndexOf(colors,entry.Key)];
                        if (source==Vector3.zero) continue;
                        Vector3 pickStand,labStand; float first,second;
                        if (!SurfaceGround.TryApproach(factory.planet,player.position,source,6,out pickStand,out first) ||
                            !SurfaceGround.TryApproach(factory.planet,pickStand,StoragePosition,6,out labStand,out second)) continue;
                        mixedTripTicks+=(long)Math.Ceiling(60*(first+second)/Math.Max(0.1,player.mecha.walkSpeed));
                    }
                }
                double service = FactorySurvey.NetworkFraction(factory.powerSystem,system.labPool[labId].pcId,Entity);
                if (funded > (mixedTripTicks+300)*Math.Max(1,GameMain.history.techSpeed)*service) return null;
            }
            return cargo;
        }

        // These warehouse units are unavailable to a general courier because they
        // already have an export. They are still paid science inventory when every
        // withdrawal serves research of this color. Count only the protected portion.
        internal static long ReservedMatrixStock(PlanetFactory factory, int color, int excluded)
        {
            long total = 0;
            foreach (var box in MallStock.In(factory).Where(b => b.Entity != excluded && b.Item == color && b.Exports > 0))
            {
                var storage = box.Find(factory);
                if (storage == null || ResearchConsumers(factory,box.Entity,color) == 0) continue;
                int pickup = box.PickupCount(factory);
                total += Math.Max(0, storage.GetItemCount(color) - (pickup >= 12 ? pickup : 0));
            }
            return total;
        }

        internal static double StoredStudySaving(PlanetFactory factory, MallStock.Box box)
        {
            var history = GameMain.history;
            var tech = history.currentTech > 0 ? LDB.techs.Select(history.currentTech) : null;
            if (tech == null || !tech.IsLabTech || tech.Items.Length != 1 || tech.Items[0] != box.Item ||
                tech.ItemPoints[0] <= 0 || box.Exports == 0 || ResearchConsumers(factory,box.Entity,box.Item) == 0) return 0;
            var storage = box.Find(factory);
            if (storage == null) return 0;
            long funded = Math.Min(DysonForecast.HashesRemaining(tech,history.TechState(tech.ID)),
                storage.GetItemCount(box.Item) * 3600L / tech.ItemPoints[0]);
            var system = factory.factorySystem;
            if (system == null || system.labPool == null) return 0;
            int readers = system.labPool.Take(system.labCursor).Count(u => u.id > 0 && u.researchMode && u.techId == tech.ID && u.replicating);
            if (history.autoManageLabItems && AutoBuilder.MechaCanStudy(AutomationActor.Current,tech,1)) readers++;
            readers = Math.Max(1,readers);
            return funded / (3600.0 * Math.Max(1,history.techSpeed) * readers * (readers + 1));
        }

        // A live automatic inlet covers its color for pricing only. Never
        // mix this credit with points that can actually pay for research.
        internal long[] InletCoverage(TechProto tech,long remaining,long[] physical)
        {
            var quote=(long[])physical.Clone();
            for (int i=0;i<tech.Items.Length;i++)
                if (LiveStudyInlet(tech.Items[i]))
                    quote[i]=remaining*tech.ItemPoints[i];
            return quote;
        }

        internal bool SharedDepot()
        {
            return StorageEntity>0 && Working() && FactoryStock.Generation(factory,StorageEntity)>0 &&
                FactoryStock.Generation(factory,factory.factorySystem.inserterPool[sorterId].entityId)>0 && SharedWorkers()>0;
        }

        internal bool LiveStudyInlet(int item)
        {
            return DepotInlet(item) || MatrixBuffers.FedLab(factory,Entity,item);
        }

        internal bool DepotInlet(int item)
        {
            return SharedDepot() && MatrixBuffers.FedBox(factory,StorageEntity,item);
        }

        internal bool FreeInlet(int entity, int slot)
        {
            if (!Working() || entity!=Entity && (entity!=StorageEntity || !SharedDepot())) return false;
            bool output; int other, otherSlot;
            factory.ReadObjectConn(entity, slot, out output, out other, out otherSlot);
            return other == 0;
        }

        internal long Points(int matrix)
        {
            LabComponent lab = factory.factorySystem.labPool[labId];
            InserterComponent sorter = factory.factorySystem.inserterPool[sorterId];
            int index = Array.IndexOf(LabComponent.matrixIds, matrix);
            if (index < 0 || lab.matrixServed == null)
                return 0;
            if (StorageEntity == 0) return lab.matrixServed[index];
            StorageComponent storage = factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
            return lab.matrixServed[index] + 3600L * (storage.GetItemCount(matrix) +
                (sorter.itemId == matrix ? sorter.itemCount : 0));
        }

        internal static ResearchLab Find(Player player, int onlyLabEntity = 0)
        {
            PlanetFactory factory = player.factory;
            FactorySystem system = factory.factorySystem;
            if (system == null || system.labPool == null || factory.entityPool == null ||
                system.inserterCursor > 1 && system.inserterPool == null) return null;
            var upperLabs = new HashSet<int>(system.labPool.Take(system.labCursor)
                .Where(unit => unit.id > 0 && unit.nextLabId > 0).Select(unit => unit.nextLabId));
            if (onlyLabEntity > 0 && upperLabs.Contains(factory.entityPool[onlyLabEntity].labId))
            {
                onlyLabEntity = LabStack.BaseEntity(factory, onlyLabEntity);
                if (onlyLabEntity == 0) return null;
            }
            var candidates = new List<ResearchLab>();
            var consumers = new Dictionary<int, int>();
            for (int i = 1; i < system.inserterCursor; i++)
            {
                InserterComponent sorter = system.inserterPool[i];
                if (sorter.id != i || sorter.pickTarget <= 0)
                    continue;
                int count;
                consumers.TryGetValue(sorter.pickTarget, out count);
                consumers[sorter.pickTarget] = count + 1;
                if (sorter.filter != 0 || sorter.insertTarget <= 0)
                    continue;
                EntityData target = factory.entityPool[sorter.insertTarget];
                EntityData input = factory.entityPool[sorter.pickTarget];
                if (target.id != sorter.insertTarget || target.labId <= 0 || input.id != sorter.pickTarget || input.storageId <= 0 ||
                    !system.labPool[target.labId].researchMode)
                    continue;
                var candidate = new ResearchLab(factory, target.labId, sorter);
                if (candidate.Working())
                    candidates.Add(candidate);
            }
            var dedicated = new HashSet<int>(candidates.GroupBy(lab => lab.StorageEntity)
                .Where(group => group.Count() == consumers[group.Key]).Select(group => group.Key));
            candidates.RemoveAll(lab => !dedicated.Contains(lab.StorageEntity) ||
                onlyLabEntity > 0 && onlyLabEntity != lab.Entity);
            var found = new HashSet<int>(candidates.Select(lab => lab.labId));
            for (int i = 1; i < system.labCursor; i++)
            {
                var lab = system.labPool[i];
                if (lab.id != i || !lab.researchMode || found.Contains(i) || upperLabs.Contains(i) ||
                    onlyLabEntity > 0 && onlyLabEntity != lab.entityId || !Powered(factory.powerSystem, lab.pcId)) continue;
                candidates.Add(new ResearchLab(factory, i, default(InserterComponent)));
            }
            foreach (ResearchLab candidate in candidates.OrderByDescending(lab => system.labPool[lab.labId].replicating)
                .ThenByDescending(lab => lab.StorageEntity > 0)
                .ThenBy(lab => (lab.StoragePosition - player.position).sqrMagnitude))
            {
                Vector3 stand;
                float walked;
                if ((candidate.StoragePosition - player.position).sqrMagnitude <= 64 ||
                    SurfaceGround.TryApproach(factory.planet, player.position, candidate.StoragePosition, 6, out stand, out walked))
                    return candidate;
            }
            return null;
        }

        internal static AutoBuilder Plan(Player player, TechProto tech, SurfaceOutlet[] sources, out BuildPreview lab, double? saving = null)
        {
            return Choose(player, tech, sources, out lab, saving, null);
        }

        internal AutoBuilder PlanAdditional(Player player, TechProto tech, SurfaceOutlet[] sources, double saving, out BuildPreview planned)
        {
            return PlanUpperFloor(player, tech, sources, saving, false, out planned) ??
                Plan(player, tech, sources, out planned, saving);
        }

        internal int TowerGate { get; private set; }
        // The next floor has no room: something stands or passes above the tower.
        internal bool Walled { get; private set; }
        private void NoteWall(BuildPreview unit, int floor)
        {
            Debug.Log("DSP Layout Planner site search: study tower blocked tick=" + GameMain.gameTick + " lab=" + Entity +
                " floor=" + floor + " at=" + unit.lpos);
        }

        internal AutoBuilder PlanUpperFloor(Player player, TechProto tech, SurfaceOutlet[] sources, double saving,
            bool stocked, out BuildPreview planned)
        {
            planned = null;
            var item = LDB.items.Select(factory.entityPool[Entity].protoId);
            var history = GameMain.history;
            int limit = LabStack.HeightLimit(item.prefabDesc, history);
            TowerGate=1;
            if (limit <= 1 || !history.ItemUnlocked(item.ID)) return null;
            TowerGate=2;
            var tower = LabStack.Members(factory.factorySystem, labId).ToArray();
            int levels = tower.Length + 1;
            if (levels > limit || tower.Any(u => !u.researchMode || u.techId != tech.ID ||
                !Powered(factory.powerSystem, u.pcId) || factory.entityPool[u.entityId].protoId != item.ID)) return null;
            var top = factory.entityPool[tower[tower.Length - 1].entityId];
            var position = top.pos + top.rot * item.prefabDesc.lapJoint;
            TowerGate=3;
            var unit = Preview(item, position, top.rot, new[] { 2, 0 });
            unit.inputObjId = top.id;
            unit.inputFromSlot = LabStack.TopSlot;
            unit.inputToSlot = LabStack.BottomSlot;
            if (!SiteAvailable(factory.planet, position)) { Walled = true; return null; }
            if (!LabStack.SupportAvailable(factory, unit) || SurfaceGround.LabAt(factory, position, true)) return null;
            if (!ConstructionClearance.Fits(factory, new[] { unit }))
            {
                Walled = true;
                NoteWall(unit, levels);
                RejectSite(factory, unit);
                return null;
            }
            TowerGate=4;

            double hashes = levels * Math.Max(1, history.techSpeed) * item.prefabDesc.labResearchSpeed;
            double missing = tech.Items.Select((id, i) => Math.Max(0, hashes * tech.ItemPoints[i] - FeedRate(id))).Sum();
            if (missing > 0.0001)
            {
                if (!stocked || sorterId == 0) return null;
                TowerGate=5;
                var arm = factory.factorySystem.inserterPool[sorterId];
                double service = FactorySurvey.NetworkFraction(factory.powerSystem, arm.pcId, arm.entityId);
                if (arm.stt <= 0 || 18000000.0 * service / arm.stt + 0.0001 < missing) return null;
            }
            TowerGate=6;
            float reach = player.mecha.buildArea - 2;
            Vector3 stand; float distance;
            if (!SurfaceGround.Survey(factory.planet, player.position).TryApproach(labPosition, 8, out stand, out distance,
                point => (point - position).sqrMagnitude <= reach * reach)) return null;
            var power = new SurfacePower(factory.planet, history, stockedStudy: stocked);
            TowerGate=7;
            long work; int cost;
            var grid = power.Plan(new[] { unit }, labPosition, stand, reach, out work, out cost);
            if (grid == null) return null;
            TowerGate=8;
            var parts = grid.Concat(new[] { unit }).ToArray();
            var budget = new ConstructionBudget(player, new SurfaceSupply(factory.planet, history, sources));
            bool covered;
            double setup = budget.Estimate(parts.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count()), out covered) +
                (distance / Math.Max(0.1f, player.mecha.walkSpeed) + ConstructionWorksite.BatchSeconds(player, parts)) / 60;
            if (stocked && !covered || setup >= saving) return null;
            TowerGate=9;
            planned = unit;
            return new AutoBuilder(parts, stand, string.Format("기존 연구실 {0}층 증설", levels), sources, 1) { StockedStudyPower = stocked };
        }

        private static AutoBuilder Choose(Player player, TechProto tech, SurfaceOutlet[] sources, out BuildPreview lab,
            double? saving, Func<Vector3,double> finiteSaving)
        {
            lab = null;
            ItemProto[] available = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                GameMain.history.ItemUnlocked(item.ID)).OrderBy(item => item.Grade).ThenBy(item => item.ID).ToArray();
            ItemProto machine = available.FirstOrDefault(item => item.prefabDesc.isLab && item.prefabDesc.slotPoses != null && item.prefabDesc.slotPoses.Length > 0);
            ItemProto box = available.FirstOrDefault(SurfaceSupply.IsStockStorage);
            ItemProto[] sorters = available.Where(item => item.prefabDesc.isInserter && item.prefabDesc.inserterSTT > 0).ToArray();
            if (machine == null || box == null || sorters.Length == 0)
                return null;
            PlanetData planet = player.planetData;
            Vector3 origin = player.position;
            float reach = player.mecha.buildArea - 2;
            var walk = SurfaceGround.Survey(planet, origin);
            var power = new SurfacePower(planet, GameMain.history, stockedStudy: finiteSaving != null);
            var supply = saving.HasValue || finiteSaving != null ? new SurfaceSupply(planet, GameMain.history, sources) : null;
            // The first lab can already work in parallel with mecha research.
            // A throughput upgrade is not a prerequisite for opening a stocked
            // lab. Keep full-capacity quotes for additional labs and towers.
            if (AutomationActor.IsCompanion && supply == null && tech.Items.Length > 1 &&
                player.package.GetItemCount(machine.ID) > 0 && player.package.GetItemCount(box.ID) > 0)
            {
                var ready = sorters.Where(s => player.package.GetItemCount(s.ID) > 0).ToArray();
                if (ready.Length > 0) sorters = ready;
            }
            if (saving.HasValue && tech.Items.Where((id, i) => !supply.InstalledFeeds(id).Any(f =>
                f.PerMinute + 0.0001 >= ResearchSupply.ExtraMatrixRate(tech.ItemPoints[i], GameMain.history.techSpeed, 1, 0))).Any()) return null;
            var budget = supply == null ? null : new ConstructionBudget(player, supply);
            var feeds = sources.Where(o => tech.Items.Contains(o.ItemId) && o.SelfFed && o.PerMinute > 0)
                .Select(o => new { Item = o.ItemId, Position = o.Position })
                .Concat(MallStock.Supplied(player.factory).Where(b => tech.Items.Contains(b.Item) && b.Exports == 0)
                    .Select(b => new { b.Item, Position = player.factory.entityPool[b.Entity].pos }))
                .GroupBy(p => p.Item).ToArray();
            var anchors = feeds.Select(g => g.OrderBy(p => (p.Position - origin).sqrMagnitude).First().Position).ToList();
            if (anchors.Count > 1) anchors.Add(anchors.Aggregate(Vector3.zero, (sum, p) => sum + p).normalized * planet.realRadius);
            anchors.Add(origin);
            var seen = new HashSet<Vector3>();
            var candidates = new List<Tuple<BuildPreview[], Vector3, double>>();
            foreach (Vector3 anchor in anchors.Distinct())
            foreach (float radius in new[] { 12f, 23f, 37f, 52f })
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * Mathf.PI * 0.25f;
                    Vector3 center = planet.aux.Snap(anchor + Maths.SphericalRotation(anchor, 0) * new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * radius, true);
                    if (!seen.Add(center) || !SiteAvailable(planet,center)) continue;
                    Quaternion rotation = Maths.SphericalRotation(center, 0);
                    if (!SurfaceGround.FacilityFits(planet, machine.prefabDesc, center, rotation))
                        continue;
                    BuildPreview[] layout = LinkedPair(planet, center, rotation, machine, box, sorters, tech);
                    if (layout == null)
                        continue;
                    Vector3 stand;
                    float walked;
                    if (!walk.TryApproach(center, 8f, out stand, out walked, point =>
                        (point - layout[1].lpos).sqrMagnitude > 16 && layout.All(part =>
                        (point - part.lpos).sqrMagnitude <= reach * reach && (point - part.lpos2).sqrMagnitude <= reach * reach)))
                        continue;
                    double collection = feeds.Sum(group => group.Min(p => SurfaceGround.ArcLength(planet, p.Position, center)));
                    candidates.Add(Tuple.Create(layout, stand, walked + collection));
                }
            BuildPreview[] best = null;
            double bestScore = double.MaxValue;
            Vector3 approach = Vector3.zero;
            foreach (var site in candidates.OrderBy(candidate => candidate.Item3))
            {
                if (supply == null && site.Item3 >= bestScore)
                    break;
                var target = site.Item1[0];
                var parts = new List<BuildPreview>(site.Item1);
                if (saving.HasValue)
                {
                    bool complete = true;
                    for (int color = 0; color < tech.Items.Length; color++)
                    {
                        int id = tech.Items[color];
                        double rate = ResearchSupply.ExtraMatrixRate(tech.ItemPoints[color], GameMain.history.techSpeed, 1, 0);
                        Vector3 feederStand;
                        SurfaceOutlet outlet;
                        var link = supply.ResearchBelt(target, 0, slot => !parts.Any(p => p.output == target && p.outputToSlot == slot),
                            id, rate, parts.Where(p => p != target).ToList(), true, out feederStand, out outlet);
                        if (link == null) { complete = false; break; }
                        parts.AddRange(link);
                    }
                    if (!complete) continue;
                }
                long demand;
                int additions;
                BuildPreview[] infrastructure = power.Plan(parts.ToArray(), target.lpos, site.Item2, reach, out demand, out additions);
                if (infrastructure == null)
                    continue;
                var layout = infrastructure.Concat(parts).ToArray();
                double score = site.Item3 + infrastructure.Length * 8;
                if (budget != null)
                {
                    var path = walk.Find(site.Item2);
                    if (path == null) continue;
                    bool covered;
                    score = budget.Estimate(layout.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count()), out covered) +
                        (path.Length / Math.Max(0.1f, player.mecha.walkSpeed) + ConstructionWorksite.BatchSeconds(player, layout)) / 60;
                    if (finiteSaving != null && !covered || score >= (finiteSaving != null ? finiteSaving(site.Item2) : saving.Value)) continue;
                }
                if (score >= bestScore)
                    continue;
                bestScore = score;
                lab = site.Item1[0];
                best = layout;
                approach = site.Item2;
                if (supply != null) break;
            }
            return best == null ? null : new AutoBuilder(best, approach, finiteSaving != null ?
                string.Format("비축 매트릭스용 병렬 연구소·투입 창고 건설 · 설치 예상 {0:N1}분", bestScore) : supply == null ? "연구소·매트릭스 공급 창고 건설" :
                string.Format("병렬 연구소·매트릭스 투입 벨트 건설 · 설치 예상 {0:N1}분", bestScore), sources, 1)
            {
                StockedStudyPower = finiteSaving != null,
                OpeningResearchLab = supply == null && tech.Items.Length == 1 && tech.Items[0] == 6001
            };
        }

        private static BuildPreview[] LinkedPair(PlanetData planet, Vector3 center, Quaternion rotation, ItemProto lab,
            ItemProto box, ItemProto[] sorters, TechProto tech)
        {
            double demand = tech.ItemPoints.Sum(points => (double)points * GameMain.history.techSpeed);
            Pose[] inputs = lab.prefabDesc.slotPoses, outputs = box.prefabDesc.slotPoses;
            for (int inlet = 0; inlet < inputs.Length; inlet++)
            {
                for (int outlet = 0; outlet < outputs.Length; outlet++)
                {
                    foreach (float gap in ResearchPort.FacilityGaps(planet,center,rotation * inputs[inlet].forward))
                    {
                        ResearchPort port;
                        if (!ResearchPort.TryConnect(planet, center, rotation, inputs[inlet], outputs[outlet], gap, out port) ||
                            !SurfaceGround.FacilityFits(planet, box.prefabDesc, port.Storage, port.Facing))
                            continue;
                        int span = port.Span;
                        ItemProto sorter = sorters.FirstOrDefault(item => LayoutPlanner.SorterPerMinute(item, span) >= demand) ??
                            sorters.OrderByDescending(item => LayoutPlanner.SorterPerMinute(item, span)).First();
                    if(AutomationActor.IsCompanion && tech.Items.Length>1 &&
                        LabStack.HeightLimit(lab.prefabDesc,GameMain.history)>1 &&
                        AutomationActor.Current.package.GetItemCount(lab.ID)>=2)
                    {
                        var bag=AutomationActor.Current.package;
                        double stacked=demand*2*Math.Max(1f,lab.prefabDesc.labResearchSpeed);
                        sorter=sorters.FirstOrDefault(p=>LayoutPlanner.SorterPerMinute(p,span)>=stacked &&
                            bag.GetItemCount(p.ID)>0) ?? sorter;
                    }
                        BuildPreview target = Preview(lab, center, rotation, new[] { 2, 0 });
                        BuildPreview source = Preview(box, port.Storage, port.Facing, new int[0]);
                        BuildPreview link = Preview(sorter, port.Start, Quaternion.LookRotation(port.Direction, center.normalized), new[] { span });
                        link.lpos2 = port.End;
                        link.input = source;
                        link.output = target;
                        link.inputFromSlot = outlet;
                        link.inputToSlot = 1;
                        link.outputToSlot = inlet;
                        return new[] { target, source, link };
                    }
                }
            }
            return null;
        }

        private static BuildPreview Preview(ItemProto item, Vector3 point, Quaternion rotation, int[] parameters)
        {
            return new BuildPreview { item = item, desc = item.prefabDesc, lpos = point, lpos2 = point, lrot = rotation,
                lrot2 = rotation, condition = EBuildCondition.Ok, parameters = parameters, paramCount = parameters.Length };
        }

        internal AutoBuilder PlanAdditional(Player player,TechProto tech,SurfaceOutlet[] sources,
            double saving,double[] verified,double totalSpeed,out BuildPreview planned)
        {
            planned=null;
            if(!(saving>0) || double.IsInfinity(saving) || !CanExpandResearch(tech) ||
                !ResearchSupply.CanFeedFloor(tech.ItemPoints,verified,totalSpeed)) return null;
            return PlanAdditional(player,tech,sources,saving,out planned);
        }
    }
}
