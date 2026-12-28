using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DspLayoutPlanner
{
    internal static class FactoryStock
    {
        private sealed class PlanetStock
        {
            internal readonly Dictionary<int,Equipment> Owned = new Dictionary<int,Equipment>();
            internal long Serial;
            internal readonly Dictionary<int,MallStock.Box> Lots=new Dictionary<int,MallStock.Box>();
            internal readonly HashSet<int> Removed=new HashSet<int>();
            internal readonly HashSet<int> RemoteParts=new HashSet<int>();
            internal HashSet<int> Fresh;
            internal object FreshWorld;
            internal WeakReference Rows;
            internal readonly Dictionary<long,RefillCheck> Burn=new Dictionary<long,RefillCheck>();
            internal readonly BootstrapPolicy.KitDemand Kit = new BootstrapPolicy.KitDemand();
            internal readonly List<SurfaceOutlet> Outlets = new List<SurfaceOutlet>();
            internal readonly List<SurfaceStockRelay> Relays = new List<SurfaceStockRelay>();
            internal readonly Dictionary<int, SurfaceOutlet> Stalled = new Dictionary<int, SurfaceOutlet>();
            internal readonly Dictionary<int, KeyValuePair<SurfaceOutlet, long>> WaitingForBatch = new Dictionary<int, KeyValuePair<SurfaceOutlet, long>>();
            internal Dictionary<int, double> BoxRates, BoxInletRates;
            internal Dictionary<Tuple<int,int>, double> Fuel;
            internal Dictionary<int, double> RefillRates = new Dictionary<int, double>();
            internal readonly ConditionalWeakTable<StorageComponent, MallStock.Receipts> Receipts =
                new ConditionalWeakTable<StorageComponent, MallStock.Receipts>();
            internal Dictionary<Tuple<int, int>, double> ResearchRates;
            internal Dictionary<int, double> LauncherRates;
            internal MallStock.Box[] Boxes;
            internal bool GraphiteDepot;
            internal int GraphiteSpare;
            internal ILookup<int,MallStock.Box> Reserves;
            internal FreightNetwork Freight;
            internal HashSet<int> FuelBelts;
            internal List<FactorySurvey.OilBank> Oil=new List<FactorySurvey.OilBank>();
            internal bool TwoRed;
            internal SurfaceOutlet[] SurveyOutlets = new SurfaceOutlet[0];
            internal SurfaceOutlet[] ObservedOutlets = new SurfaceOutlet[0];
            internal long NextScan, NextSurvey;
            internal int StorageCursor;
            internal SurveyJob Pending;
            internal long Advanced=-1, ChangedTick=-1, Published, Pause;
            internal bool Again;
            internal string Urgent;
            internal Dictionary<string,long> Logged;
            internal StationComponent ReturnHub;
            internal int ReturnTail;
            internal long ReturnGeneration, ReviewReturn;
        }

        private static readonly ConditionalWeakTable<PlanetFactory, PlanetStock> Known =
            new ConditionalWeakTable<PlanetFactory, PlanetStock>();

        private sealed class Equipment
        {
            internal EntityData Entity;
            internal StationComponent Station;
            internal StationStore[] Stores;
            internal SlotData[] Sockets;
            internal int Recipe, Filter, From, To;
            internal bool MissingInput,MissingOutput;
            internal bool MatrixProduction, RodPower, IgnitionOnly, ProcessFeed, CollectorCell;
            internal long Generation;
            internal int[] Ports;
        }

        internal static void RecordOwned(PlanetFactory f, SavedWork work, bool matrixProduction=false)
        {
            RecordStanding(f,work,matrixProduction,false);
        }
        internal static long PaidThrough(PlanetFactory f)
        {
            PlanetStock stock;
            return f!=null && Known.TryGetValue(f,out stock) ? stock.Serial : 0;
        }

        internal static int OwnedCount(PlanetFactory f)
        {
            PlanetStock stock;
            return f!=null && Known.TryGetValue(f,out stock) ? stock.Owned.Count : 0;
        }
        internal static void RecordStanding(PlanetFactory f,SavedWork work,bool matrixProduction,bool salvage)
        {
            if (f==null || f.planet==null || work==null || !work.ByCompanion || work.PaidOnly || work.Retiring && !salvage || work.Planet!=f.planet.id ||
                work.Issued==null || work.Owners==null || work.Parts==null ||
                work.Issued.Length!=work.Parts.Length || work.Owners.Length!=work.Parts.Length) return;
            var stock=Known.GetValue(f,k=>new PlanetStock());
            for (int i=0; i<work.Parts.Length; ++i)
            {
                int id=work.Owners[i];
                var p=work.Parts[i];
                if (!work.Issued[i] || id<=0 || salvage && Generation(f,id)>0 || p==null || p.item==null ||
                    !ConstructionRecovery.Matches(f,id,p)) continue;
                var e=f.entityPool[id];
                if (e.modelIndex!=p.item.ModelIndex || e.modelIndex<=0) continue;
                var record=new Equipment { Entity=e, Recipe=p.recipeId, Filter=p.filterId, Generation=++stock.Serial,
                    MatrixProduction=matrixProduction };
                if (e.stationId>0)
                {
                    var hub=f.transport.GetStationComponent(e.stationId);
                    if (hub==null || hub.entityId!=id || hub.id!=e.stationId) continue;
                    record.Station=hub;
                    record.Stores=hub.storage;
                    record.Sockets=hub.slots;
                }
                if (e.inserterId>0)
                {
                    var a=f.factorySystem.inserterPool[e.inserterId];
                    record.From=a.pickTarget; record.To=a.insertTarget;
                    record.MissingInput=record.From==0; record.MissingOutput=record.To==0;
                    record.Ports=new int[2];
                    for (int port=0; port<2; ++port) record.Ports[port]=f.entityConnPool[id*16+port];
                }
                stock.Removed.Remove(id);
                stock.Owned[id]=record;
                if(e.storageId>0) stock.Lots.Remove(id);
                if(e.storageId>0 && f.entityCursor>12000) stock.Urgent="RecordStanding";
                if(stock.Fresh!=null) stock.Fresh.Remove(id);
            }
            Changed(f);
        }

        // Mark just the signed parts of a recurring process. These are
        // eligible for its metered export, never for matrix stock pickups.
        internal static void RecordProcess(PlanetFactory f,SavedWork work)
        {
            PlanetStock stock;
            if (work==null || !work.ByCompanion || work.Owners==null || !Known.TryGetValue(f,out stock)) return;
            foreach (int id in work.Owners)
                if (Generation(f,id)>0) stock.Owned[id].ProcessFeed=true;
        }

        internal static bool ReservedCell(PlanetFactory f,int id)
        {
            PlanetStock stock;
            Equipment part;
            return f!=null && Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part) &&
                part.CollectorCell && Generation(f,id)==part.Generation;
        }

        internal static void HoldCell(PlanetFactory f,int id,long serial,bool hold)
        {
            PlanetStock stock;
            Equipment part;
            if(f!=null && Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part) &&
                part.Generation==serial && part.Entity.powerAccId>0) part.CollectorCell=hold;
        }

        internal static bool MeteredPart(PlanetFactory f,int id)
        {
            PlanetStock stock;
            Equipment part;
            return Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part) &&
                (part.MatrixProduction || part.ProcessFeed || part.CollectorCell) && Generation(f,id)==part.Generation;
        }

        internal static bool MatrixPart(PlanetFactory f,int id)
        {
            PlanetStock stock; Equipment part;
            return Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part) &&
                part.MatrixProduction && Generation(f,id)==part.Generation;
        }

        // The destination is the paid r41 construction, not a global property of
        // item 1802. Keep its machines, belt, arms and box out of every other bill.
        internal static void PowerPath(PlanetFactory f,SavedWork work)
        {
            PlanetStock stock;
            if (work==null || !work.ByCompanion || work.Owners==null || !Known.TryGetValue(f,out stock)) return;
            foreach (int id in work.Owners)
            {
                if (Generation(f,id)==0) continue;
                var e=f.entityPool[id];
                if (e.protoId==2101 || e.beltId>0 || e.inserterId>0 ||
                    e.assemblerId>0 && f.factorySystem.assemblerPool[e.assemblerId].recipeId==41)
                    stock.Owned[id].RodPower=true;
            }
        }
        internal static bool PowerRods(PlanetFactory f,int id)
        {
            PlanetStock stock;
            Equipment part;
            return f!=null && Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part) &&
                part.RodPower && Generation(f,id)>0;
        }
        internal static bool RodDestination(bool generation,bool owned,bool power)
        {
            return owned && generation==power;
        }
        internal static bool RodSource(PlanetFactory f,int id,bool generation)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !owner.Scaling || owner.GreenReceipt<=0 || !owner.Campaign.Local(f)) return true;
            return RodDestination(generation,Generation(f,id)>0,PowerRods(f,id));
        }
        private sealed class RefillCheck
        {
            internal int Units, Cycles, Grid;
            internal long Tick;
        }
        internal static void NoteIgnition(PlanetFactory f,SavedWork work)
        {
            PlanetStock state;
            if (work==null || !work.ByCompanion || work.Owners==null || !Known.TryGetValue(f,out state)) return;
            foreach (int id in work.Owners)
                if (Generation(f,id)>0 && f.entityPool[id].protoId==2211) state.Owned[id].IgnitionOnly=true;
        }

        internal static bool PowerSupplyReady(PlanetFactory f)
        {
            return MallStock.In(f).Any(b=>b.Item==1802 && PowerRods(f,b.Entity) &&
                b.Find(f)!=null && RefillRate(f,b.Entity)>0);
        }

        internal static bool FusionReady(PlanetFactory f)
        {
            return RecurringRowsReady(f,false);
        }

        internal static bool RecurringRowsReady(PlanetFactory f,bool independent)
        {
            int proven;
            return MeasureFusion(f,independent,out proven);
        }

        internal static bool ProvenBurn(int cycles,long elapsed,long supplied,long rating)
        {
            return cycles>=2 && elapsed>=1800 && rating>0 && supplied>=rating;
        }

        // Capacity stays with the power network. Only a genuine, continuously
        // supplied row can advance the size of the following construction bid.
        internal static bool MeasureFusion(PlanetFactory f,bool independent,out int proven)
        {
            proven=0;
            PlanetStock state;
            if (!Known.TryGetValue(f,out state)) return false;
            var ps=f.powerSystem;
            bool ready=true;
            for (int i=1;i<ps.genCursor;i++)
            {
                var g=ps.genPool[i];
                if (g.id!=i || g.entityId<=0 || g.entityId>=f.entityCursor || f.entityPool[g.entityId].protoId!=2211) continue;
                long key=Generation(f,g.entityId);
                if (key==0) continue;
                // The independent offer has its own paid recurring inlet.
                // A finite pilot contributes no capacity or refill history
                // to that offer and cannot block the first renewable row.
                if (independent && state.Owned[g.entityId].IgnitionOnly) continue;
                RefillCheck check;
                long now=GameMain.gameTick;
                if (!state.Burn.TryGetValue(key,out check) || check.Grid!=g.networkId || now<check.Tick)
                    state.Burn[key]=check=new RefillCheck { Units=g.fuelCount, Grid=g.networkId, Tick=now };
                if (g.networkId<=0 || g.fuelCount==0 && g.fuelEnergy<=0 || g.fuelCount>0 && g.fuelId!=1802)
                { check.Cycles=0; check.Tick=now; }
                else if (g.fuelCount>check.Units) check.Cycles++;
                check.Units=g.fuelCount;
                if (f.entityPool[g.entityId].powerGenId!=i || check.Cycles<2 || now-check.Tick<1800 ||
                    !ProvenBurn(check.Cycles,now-check.Tick,SurfacePower.FirmCapacity(f,i),g.genEnergyPerTick))
                    ready=false;
                else if (!state.Owned[g.entityId].IgnitionOnly) ++proven;
            }
            return ready;
        }

        internal static int FusionCount(PlanetFactory f)
        {
            int count=0;
            var ps=f.powerSystem;
            for (int i=1;i<ps.genCursor;i++)
            {
                var g=ps.genPool[i];
                if (g.id==i && g.entityId>0 && g.entityId<f.entityCursor && f.entityPool[g.entityId].powerGenId==i &&
                    f.entityPool[g.entityId].protoId==2211 && Generation(f,g.entityId)>0) count++;
            }
            return count;
        }

        internal static bool Upgrade(int prior,int current)
        {
            if(prior<=0 || current<=0) return false;
            var a=LDB.items.Select(prior);
            var b=LDB.items.Select(current);
            if(a==null || b==null || b.Grade<=a.Grade || a.Upgrades==null || !a.Upgrades.Contains(current)) return false;
            var d=a.prefabDesc;
            return d!=null && (d.isBelt || d.isAssembler || d.isInserter || d.veinMiner || d.oilMiner);
        }
        private static bool SameEnd(PlanetFactory f,PlanetStock stock,int expected,int target,int port,int connection,ref bool missing)
        {
            if(target==expected && port==connection) return true;
            // A destroyed neighbour leaves a ruin, later a ghost, and the game ties the arm to it.
            int ghost=connection<0 ? -connection&0xFFFFFF : 0;
            if(target!=0 || connection!=0 && (ghost==0 || !GroundNews.Live(f,-ghost)) ||
                !missing && (expected<=0 || !stock.Removed.Contains(expected))) return false;
            missing=true;
            return true;
        }
        // The links still stand here. The number of the lost part can go to another building at once.
        private static void Loosen(PlanetFactory f,PlanetStock stock,int id)
        {
            for(int slot=0;slot<16;slot++)
            {
                bool sends; int other,socket; Equipment arm;
                f.ReadObjectConn(id,slot,out sends,out other,out socket);
                if(other<=0 || !stock.Owned.TryGetValue(other,out arm) || arm.Entity.inserterId<=0) continue;
                if(arm.From==id) arm.MissingInput=true;
                if(arm.To==id) arm.MissingOutput=true;
            }
        }
        // The lost part stands again. The arms that waited at its ruin keep their receipts.
        internal static void Rejoined(PlanetFactory f,int id)
        {
            PlanetStock stock;
            if(f==null || id<=0 || !Known.TryGetValue(f,out stock) || f.entityConnPool==null || Generation(f,id)<=0) return;
            for(int slot=0;slot<16;slot++)
            {
                bool sends; int other,socket; Equipment p;
                f.ReadObjectConn(id,slot,out sends,out other,out socket);
                if(other<=0 || !stock.Owned.TryGetValue(other,out p) || p.Entity.inserterId<=0 ||
                    f.entityPool[other].inserterId!=p.Entity.inserterId) continue;
                var arm=f.factorySystem.inserterPool[p.Entity.inserterId];
                if(arm.entityId!=other || arm.filter!=p.Filter) continue;
                if(arm.pickTarget==id && p.MissingInput) { p.From=id; p.Ports[1]=f.entityConnPool[other*16+1]; p.MissingInput=false; }
                if(arm.insertTarget==id && p.MissingOutput) { p.To=id; p.Ports[0]=f.entityConnPool[other*16]; p.MissingOutput=false; }
            }
        }
        internal static void RefreshArm(PlanetFactory f,int id)
        {
            PlanetStock stock; Equipment p;
            if(!Known.TryGetValue(f,out stock) || !stock.Owned.TryGetValue(id,out p) || p.Entity.inserterId<=0) return;
            var arm=f.factorySystem.inserterPool[p.Entity.inserterId];
            if(arm.entityId!=id || arm.filter!=p.Filter) return;
            p.MissingInput=p.MissingOutput=false;
            p.From=arm.pickTarget; p.To=arm.insertTarget;
            p.Ports[0]=f.entityConnPool[id*16]; p.Ports[1]=f.entityConnPool[id*16+1];
        }
        internal static long Generation(PlanetFactory f,int id)
        {
            PlanetStock stock; Equipment saved;
            if (f==null || f.entityPool==null || id<=0 || id>=f.entityCursor || id>=f.entityPool.Length ||
                !Known.TryGetValue(f,out stock) || !stock.Owned.TryGetValue(id,out saved)) return 0;
            var e=f.entityPool[id]; var p=saved.Entity;
            var sys=f.factorySystem;
            bool upgraded=e.id==id && e.protoId!=p.protoId && Upgrade(p.protoId,e.protoId);
            bool valid=e.id==id && (upgraded || e.protoId==p.protoId && e.modelIndex==p.modelIndex) &&
                e.pos.Equals(p.pos) && (p.beltId>0 || e.rot.Equals(p.rot)) &&
                e.assemblerId==p.assemblerId && e.labId==p.labId && e.inserterId==p.inserterId && e.beltId==p.beltId &&
                e.storageId==p.storageId && e.powerConId==p.powerConId && e.powerGenId==p.powerGenId && e.powerNodeId==p.powerNodeId;
            if (valid && (p.stationId!=0 || e.stationId!=0))
                valid=e.stationId==p.stationId && saved.Station!=null && f.transport!=null &&
                    e.stationId>0 && e.stationId<f.transport.stationCursor &&
                    f.transport.GetStationComponent(e.stationId)==saved.Station &&
                    saved.Station.id==e.stationId && saved.Station.entityId==id &&
                    saved.Station.storage==saved.Stores && saved.Station.slots==saved.Sockets;
            if (valid && e.assemblerId>0)
                valid=sys!=null && e.assemblerId<sys.assemblerCursor && sys.assemblerPool[e.assemblerId].id==e.assemblerId &&
                    sys.assemblerPool[e.assemblerId].entityId==id && sys.assemblerPool[e.assemblerId].recipeId==saved.Recipe;
            if (valid && e.labId>0)
                valid=sys!=null && e.labId<sys.labCursor && sys.labPool[e.labId].id==e.labId && sys.labPool[e.labId].entityId==id &&
                    (saved.Recipe==0 ? sys.labPool[e.labId].researchMode : !sys.labPool[e.labId].researchMode &&
                        sys.labPool[e.labId].recipeId==saved.Recipe);
            if (valid && e.inserterId>0 && (sys==null || e.inserterId>=sys.inserterCursor)) valid=false;
            if (valid && e.inserterId>0)
            {
                var arm=sys.inserterPool[e.inserterId];
                // OnBeltBuilt can reconnect a hanging arm before the builder closes the job.
                // A replacement can arrive before the first check of the open end.
                if((arm.pickTarget>0 && (saved.MissingInput || arm.pickTarget!=saved.From &&
                        (saved.From==0 || stock.Removed.Contains(saved.From))) ||
                    arm.insertTarget>0 && (saved.MissingOutput || arm.insertTarget!=saved.To &&
                        (saved.To==0 || stock.Removed.Contains(saved.To)))) &&
                    stock.Rows!=null && arm.id==e.inserterId && arm.entityId==id && arm.filter==saved.Filter)
                {
                    var rows=stock.Rows.Target as PlanetaryFreight.BlockWorks;
                    if(rows!=null && rows.RejoinedArm(id,arm.pickTarget,arm.insertTarget)) RefreshArm(f,id);
                }
                valid=arm.id==e.inserterId && arm.entityId==id && arm.filter==saved.Filter &&
                    SameEnd(f,stock,saved.From,arm.pickTarget,saved.Ports[1],f.entityConnPool[16*id+1],ref saved.MissingInput) &&
                    SameEnd(f,stock,saved.To,arm.insertTarget,saved.Ports[0],f.entityConnPool[16*id],ref saved.MissingOutput);
            }
            if(valid && upgraded) saved.Entity=e;
            if (valid) return saved.Generation;
            stock.Owned.Remove(id);
            // WithLots can be verifying this same id. Its stamp already
            // prevents reuse until removal or the next signed replacement.
            return 0;
        }
        // Parts that a running job of the companion has paid for and set up.
        // They enter the books when the job ends. Until then Generation is 0,
        // but they are nobody else's.
        private static HashSet<int> Fresh(PlanetFactory f)
        {
            var stock=Known.GetValue(f,k=>new PlanetStock());
            object world=ConstructionRecovery.JobsOf(f.gameData);
            if(stock.Fresh==null || stock.FreshWorld!=world)
            {
                if(stock.Fresh==null) stock.Fresh=new HashSet<int>();
                stock.FreshWorld=world;
                ConstructionRecovery.CollectBuilt(f,stock.Fresh);
            }
            return stock.Fresh;
        }
        internal static void NoteBuilt(PlanetFactory f,int id)
        {
            if(f!=null && f.gameData!=null && id>0) Fresh(f).Add(id);
        }
        // Direct remote placements have no job to repopulate Fresh on load.
        internal static void RemoteReceipt(PlanetFactory f,int id)
        {
            NoteBuilt(f,id);
            var stock=Known.GetOrCreateValue(f);
            stock.RemoteParts.Add(id);
            var e=f.entityPool[id];
            if(e.powerNodeId<=0 || Generation(f,id)>0) return;
            var item=LDB.items.Select(e.protoId);
            if(item==null || item.prefabDesc==null) return;
            var p=new BuildPreview {item=item,desc=item.prefabDesc,lpos=e.pos,lpos2=e.pos,lrot=e.rot,lrot2=e.rot};
            var book=AutoBuilder.BlockPlan(f,new[]{p},p.lpos,"mine");
            book.Owners=new[]{id}; book.Issued=new[]{true};
            RecordOwned(f,book);
        }
        internal static void SaveRemoteParts(PlanetFactory f,BlockRecord claim)
        {
            PlanetStock stock;
            if(f==null || !Known.TryGetValue(f,out stock) || stock.RemoteParts.Count==0) return;
            var r=claim.Add("outpostParts",f.planet.id);
            foreach(int id in stock.RemoteParts.ToArray())
            try
            {
                if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id || Foreign(f,id)) continue;
                var part=r.Add(f.entityPool[id].powerNodeId>0 ? "power" : "paidPart",id);
                part.Bytes=Proof(f,part.I);
            }
            catch(Exception ex) { BlockRecord.Drop("outpost part "+ex.Message); }
        }
        internal static void LoadRemoteParts(PlanetFactory f,BlockRecord r)
        {
            if(f==null || r==null || r.I.Length!=1 || r.I[0]!=f.planet.id) return;
            foreach(var part in r.Children)
            try
            {
                if(part.I.Length==1 && ValidProof(f,part)) RemoteReceipt(f,part.I[0]);
            }
            catch(Exception ex) { BlockRecord.Drop("outpost receipt "+ex.Message); }
        }
        // Somebody else set this up.
        internal static bool Foreign(PlanetFactory f,int id)
        {
            if(id<0 && id!=int.MinValue && CompanionConstruction.MendClaim(f,-id)) return false;
            return Generation(f,id)<=0 && (f==null || f.gameData==null || !Fresh(f).Contains(id));
        }
        // The owner changes what a machine makes. A recipe that somebody
        // else picked still ends the claim on it, see Generation.
        internal static void Retool(PlanetFactory f,int id,int recipe)
        {
            PlanetStock stock; Equipment part;
            if(f!=null && Known.TryGetValue(f,out stock) && stock.Owned.TryGetValue(id,out part)) part.Recipe=recipe;
        }
        internal static void HandOver(PlanetFactory f,int[] ids)
        {
            PlanetStock stock;
            if(f==null || !Known.TryGetValue(f,out stock)) return;
            foreach(int id in ids) if(id>0) { stock.Owned.Remove(id); stock.Lots.Remove(id);
                if(stock.RemoteParts.Remove(id) && stock.Fresh!=null) stock.Fresh.Remove(id); }
            Changed(f);
        }
        internal static void ForgetOwned(PlanetFactory f,int id)
        {
            AutoBuilder.LogisticsBench.CancelErrandAt(f,id);
            PlanetStock stock;
            if(id<=0 || f==null || !Known.TryGetValue(f,out stock)) return;
            stock.Removed.Add(id);
            stock.RemoteParts.Remove(id);
            stock.Owned.Remove(id);
            stock.Lots.Remove(id);
            if(stock.Fresh!=null) stock.Fresh.Remove(id);
            var b=stock.Rows==null ? null : stock.Rows.Target as PlanetaryFreight.BlockWorks;
            if(b!=null) b.PartGone(f,id);
        }
        internal static void EnemyLoss(PlanetFactory f,int id)
        {
            PlanetStock stock;
            if(!Known.TryGetValue(f,out stock) || stock.RemoteParts.Contains(id)) return;
            Loosen(f,stock,id);
            var rows=stock.Rows==null ? null : stock.Rows.Target as PlanetaryFreight.BlockWorks;
            if(rows!=null && rows.RowPart(f,id)) { rows.EnemyLoss(f,id); return; }
            Equipment part;
            MallStock.Box lot;
            int use=stock.Owned.TryGetValue(id,out part) ? (part.MatrixProduction ? 1 : 0) |
                (part.ProcessFeed ? 2 : 0) | (part.RodPower ? 4 : 0) | (part.IgnitionOnly ? 8 : 0) : 0;
            FogMending.For(f.gameData).Lost(f,id,use,stock.Lots.TryGetValue(id,out lot) ? lot.Item : 0);
        }
        internal static void PlayerRemoval(PlanetFactory f,int id)
        {
            SurfaceSupply.MineRemoved(f,id);
            PlanetStock stock;
            if(id<=0 || f==null || !Known.TryGetValue(f,out stock)) return;
            var b=stock.Rows==null ? null : stock.Rows.Target as PlanetaryFreight.BlockWorks;
            if(b!=null) b.PlayerRemoval(f,id);
            // Finished station rows already have their own removal choices.
            if(f.entityPool!=null && id<f.entityCursor && id<f.entityPool.Length && f.entityPool[id].beltId>0 &&
                Generation(f,id)>0 && (b==null || !b.RowPart(f,id)))
                LandingGround.ClearedBelt(f,f.entityPool[id].pos);
        }
        internal static void NearbyRemoval(PlanetFactory f,int id)
        {
            PlanetStock stock;
            if(!Known.TryGetValue(f,out stock) || stock.Rows==null || !GroundNews.Live(f,id)) return;
            var b=stock.Rows.Target as PlanetaryFreight.BlockWorks;
            if(b!=null) b.NearbyRemoval(f,id>0 ? f.entityPool[id].pos : f.prebuildPool[-id].pos);
        }
        internal static void TowerGhost(PlanetFactory f,int ghost,int old)
        {
            PlanetStock stock;
            if(f==null || old<=0 || !Known.TryGetValue(f,out stock) || stock.Rows==null) return;
            var rows=stock.Rows.Target as PlanetaryFreight.BlockWorks;
            if(rows!=null) rows.BindTowerGhost(old,ghost);
        }
        internal static void WatchRows(PlanetFactory f,PlanetaryFreight.BlockWorks rows)
        {
            Known.GetValue(f,k=>new PlanetStock()).Rows=new WeakReference(rows);
        }
        // Generations are local to Known. Persist a digest over exact identity
        // and configuration, excluding moving cargo, charge and open orders.
        internal static byte[] Proof(PlanetFactory f,IEnumerable<int> ids)
        {
            return Proof(f,ids,false);
        }
        private static byte[] Proof(PlanetFactory f,IEnumerable<int> ids,bool legacy)
        {
            using(var m=new System.IO.MemoryStream())
            using(var w=new System.IO.BinaryWriter(m))
            {
                w.Write(f.planet.id);
                foreach(int id in ids)
                {
                    if(id<=0 || id>=f.entityCursor || f.entityPool[id].id!=id) return new byte[0];
                    var e=f.entityPool[id];
                    w.Write(id); w.Write(e.protoId); w.Write(e.modelIndex);
                    w.Write(e.pos.x); w.Write(e.pos.y); w.Write(e.pos.z);
                    // AlterBeltRenderer owns the belt rotation and path joins change its ports.
                    if(legacy || e.beltId==0) { w.Write(e.rot.x); w.Write(e.rot.y); w.Write(e.rot.z); w.Write(e.rot.w); }
                    w.Write(e.stationId); w.Write(e.storageId); w.Write(e.minerId); w.Write(e.beltId);
                    w.Write(e.assemblerId); w.Write(e.labId); w.Write(e.inserterId); w.Write(e.tankId);
                    w.Write(e.powerConId); w.Write(e.powerGenId); w.Write(e.powerNodeId);
                    w.Write(e.siloId); w.Write(e.ejectorId);
                    if(legacy || e.beltId==0) for(int k=0;k<16;k++) w.Write(f.entityConnPool[16*id+k]);
                    var sys=f.factorySystem;
                    if(e.beltId>0)
                    {
                        var belt=f.cargoTraffic.beltPool[e.beltId];
                        if(belt.id!=e.beltId || belt.entityId!=id) return new byte[0];
                    }
                    if(e.minerId>0)
                    {
                        var mine=sys.minerPool[e.minerId];
                        if(mine.id!=e.minerId || mine.entityId!=id) return new byte[0];
                        w.Write(mine.insertTarget); w.Write(mine.veinCount);
                        for(int j=0;j<mine.veinCount;j++) w.Write(mine.veins[j]);
                    }
                    if(e.assemblerId>0) w.Write(sys.assemblerPool[e.assemblerId].recipeId);
                    if(e.labId>0)
                    {
                        var lab=sys.labPool[e.labId];
                        w.Write(lab.researchMode); w.Write(lab.recipeId);
                    }
                    if(e.inserterId>0)
                    {
                        var arm=sys.inserterPool[e.inserterId];
                        w.Write(arm.filter); w.Write(arm.pickTarget); w.Write(arm.insertTarget);
                    }
                    if(e.storageId>0)
                    {
                        var box=f.factoryStorage.storagePool[e.storageId];
                        if(box==null || box.id!=e.storageId || box.entityId!=id) return new byte[0];
                        w.Write(box.size); w.Write(box.bans);
                        foreach(var grid in box.grids) w.Write(grid.filter);
                    }
                    if(e.protoId==2313)
                    {
                        var traffic=f.cargoTraffic;
                        if(e.spraycoaterId<=0 || e.spraycoaterId>=traffic.spraycoaterCursor) return new byte[0];
                        var head=traffic.spraycoaterPool[e.spraycoaterId];
                        if(head.id!=e.spraycoaterId || head.entityId!=id) return new byte[0];
                        w.Write(head.id); w.Write(head.pcId); w.Write(head.cargoBeltId); w.Write(head.incBeltId);
                        var item=LDB.items.Select(2313);
                        var preview=new BuildPreview {item=item,desc=item.prefabDesc,lpos=e.pos,lrot=e.rot};
                        for(int slot=0;slot<2;slot++)
                        {
                            bool sends; int other,remote;
                            f.ReadObjectConn(id,slot,out sends,out other,out remote);
                            if(!sends || !ConstructionClearance.SprayLink(f,preview,id,slot,other,remote)) return new byte[0];
                        }
                    }
                    if(e.stationId<=0) continue;
                    var h=f.transport.GetStationComponent(e.stationId);
                    if(h==null || h.entityId!=id || h.id!=e.stationId || h.storage==null || h.slots==null && !h.isCollector ||
                        h.gid>0 && (h.gid>=f.gameData.galacticTransport.stationCursor ||
                        f.gameData.galacticTransport.stationPool[h.gid]!=h)) return new byte[0];
                    w.Write(h.gid); w.Write(h.planetId); w.Write(h.isStellar); w.Write(h.isCollector);
                    w.Write(h.idleShipCount+h.workShipCount); w.Write(h.idleDroneCount+h.workDroneCount);
                    w.Write(h.droneAutoReplenish); w.Write(h.shipAutoReplenish);
                    w.Write(h.deliveryShips); w.Write(h.deliveryDrones);
                    w.Write(h.storage.Length);
                    foreach(var slot in h.storage)
                    {
                        w.Write(slot.itemId); w.Write(slot.max); w.Write((int)slot.localLogic);
                        w.Write((int)slot.remoteLogic); w.Write(slot.keepMode);
                    }
                    if(h.slots==null) { w.Write(-1); continue; }
                    w.Write(h.slots.Length);
                    foreach(var port in h.slots)
                    {
                        w.Write(port.beltId); w.Write((int)port.dir); w.Write(port.storageIdx);
                    }
                }
                return BlockRecord.Digest(m.ToArray());
            }
        }
        internal static bool ValidProof(PlanetFactory f,BlockRecord r)
        {
            return r!=null && ValidProof(f,r.I,r.Bytes);
        }
        internal static bool ValidProof(PlanetFactory f,int[] ids,byte[] bytes)
        {
            try { return bytes!=null && bytes.Length==32 && (Proof(f,ids).SequenceEqual(bytes) || Proof(f,ids,true).SequenceEqual(bytes)); }
            catch(Exception) { return false; }
        }
        // The batch proof includes neighbours and moving station settings.
        // Keep a compact independent identity for each part in the same order.
        private static void PartKeys(PlanetFactory f,PlanetStock stock,BlockRecord batch)
        {
            var a=batch.Add("identity",new int[5*batch.I.Length]);
            a.D=new double[3*batch.I.Length];
            if(batch.I.Any(id=>stock.Owned[id].Entity.beltId>0))
                a.Add("beltIds",batch.I.Select(id=>stock.Owned[id].Entity.beltId).ToArray());
            for(int i=0;i<batch.I.Length;i++)
            {
                var p=stock.Owned[batch.I[i]];
                var e=p.Entity;
                a.I[i*5]=e.protoId; a.I[i*5+1]=p.Recipe; a.I[i*5+2]=p.Filter;
                a.I[i*5+3]=e.stationId; a.I[i*5+4]=p.Station==null ? 0 : p.Station.gid;
                a.D[i*3]=e.pos.x; a.D[i*3+1]=e.pos.y; a.D[i*3+2]=e.pos.z;
            }
        }
        private static bool SamePart(PlanetFactory f,int id,BlockRecord a,int i)
        {
            if(a==null || a.I.Length<5*i+5 || a.D.Length<3*i+3 || !GroundNews.Live(f,id)) return false;
            var e=f.entityPool[id];
            var belts=a.Get("beltIds");
            if(belts!=null && (i>=belts.I.Length || e.beltId!=belts.I[i])) return false;
            if(e.protoId!=a.I[i*5] && !Upgrade(a.I[i*5],e.protoId) || e.stationId!=a.I[i*5+3] ||
                e.pos.x!=a.D[i*3] || e.pos.y!=a.D[i*3+1] || e.pos.z!=a.D[i*3+2]) return false;
            if(e.stationId>0)
            {
                var h=f.transport.GetStationComponent(e.stationId);
                if(h==null || h.entityId!=id || h.gid!=a.I[i*5+4] || h.storage==null || h.slots==null) return false;
            }
            var sys=f.factorySystem;
            if(e.assemblerId>0 && sys.assemblerPool[e.assemblerId].recipeId!=a.I[i*5+1]) return false;
            if(e.labId>0)
            {
                var lab=sys.labPool[e.labId];
                if(lab.researchMode!=(a.I[i*5+1]==0) || !lab.researchMode && lab.recipeId!=a.I[i*5+1]) return false;
            }
            if(e.inserterId>0 && sys.inserterPool[e.inserterId].filter!=a.I[i*5+2]) return false;
            return true;
        }
        internal static void SavePaid(PlanetFactory f,BlockRecord record)
        {
            SurfaceSupply.MineRecords(f,record,false);
            PlanetStock stock;
            if(f==null || record==null || !Known.TryGetValue(f,out stock)) return;
            // Separate small batches by use so a missing piece cannot authorize
            // an unrelated replacement. Stations always have their own receipt.
            foreach(var group in stock.Owned.Keys.ToArray().Where(id=>Generation(f,id)>0).GroupBy(id=>{
                var p=stock.Owned[id];
                return (p.MatrixProduction ? 1 : 0)|(p.ProcessFeed ? 2 : 0)|(p.RodPower ? 4 : 0)|(p.IgnitionOnly ? 8 : 0);
            }))
            {
                var ids=group.OrderBy(x=>x).ToArray();
                for(int first=0;first<ids.Length;)
                {
                    int end=first+1;
                    if(f.entityPool[ids[first]].stationId==0 && f.entityPool[ids[first]].storageId==0)
                        while(end<ids.Length && end-first<64 && f.entityPool[ids[end]].stationId==0 &&
                            f.entityPool[ids[end]].storageId==0) end++;
                    var r=record.Add("paid",new int[end-first]);
                    Array.Copy(ids,first,r.I,0,r.I.Length);
                    r.T=new long[]{group.Key};
                    PartKeys(f,stock,r);
                    try { r.Bytes=Proof(f,r.I); }
                    catch(Exception ex) { BlockRecord.Drop("batch "+ex.Message); }
                    int storage=f.entityPool[ids[first]].storageId;
                    MallStock.Box lot;
                    if(storage>0 && stock.Lots.TryGetValue(ids[first],out lot)) r.T=new long[]{group.Key,lot.Item};
                    MallStock.Receipts samples;
                    if(storage>0 && r.Bytes.Length==32 && f.factoryStorage!=null && f.factoryStorage.storagePool!=null &&
                        storage<f.factoryStorage.storagePool.Length && f.factoryStorage.storagePool[storage]!=null &&
                        stock.Receipts.TryGetValue(f.factoryStorage.storagePool[storage],out samples))
                        samples.SaveSamples(r.Add("samples"));
                    first=end;
                }
            }
        }
        internal static void MergePaid(PlanetFactory f,BlockRecord root,bool pending)
        {
            SurfaceSupply.MineRecords(f,root,false);
            var fresh=new BlockRecord();
            SavePaid(f,fresh);
            var ids=new HashSet<int>(fresh.All("paid").SelectMany(r=>r.I));
            // Until Restore the only proof for some batches is the pending copy.
            // Give the latest proof priority when an id has been reused.
            root.Children.RemoveAll(c=>c.Key=="paid" && (!pending || c.I.All(ids.Contains)));
            root.Children.InsertRange(0,fresh.Children.Where(c=>c.Key!="sharedMiner"));
            var removed=new HashSet<int>(root.All("removedPart").SelectMany(c=>c.I).Where(id=>id>0));
            PlanetStock stock;
            if(pending && Known.TryGetValue(f,out stock))
                foreach(var batch in root.All("paid"))
                    foreach(int id in batch.I) if(stock.Removed.Contains(id)) removed.Add(id);
            var reused=removed.Where(ids.Contains).ToArray();
            if(reused.Length>0)
            {
                removed.ExceptWith(reused);
                // The new equipment is ours, but the old row cannot claim it.
                root.Add("formerPart",reused);
                UnityEngine.Debug.Log("DSP Layout Planner site search: paid ids reused="+reused.Length);
            }
            root.Children.RemoveAll(c=>c.Key=="removedPart");
            if(removed.Count>0) root.Add("removedPart",removed.ToArray());
        }
        internal static void LoadPaid(PlanetFactory f,BlockRecord record)
        {
            SurfaceSupply.MineRecords(f,record,true);
            if(f==null || record==null) return;
            var stock=Known.GetValue(f,k=>new PlanetStock());
            foreach(var lost in record.All("removedPart"))
                foreach(int id in lost.I) if(id>0 && Generation(f,id)==0) stock.Removed.Add(id);
            foreach(var r in record.All("paid"))
            {
                // Empty proofs occur in unpaid previews, never in an ownership batch.
                if(r.I.Length==0 || r.T.Length==0) continue;
                bool intact=ValidProof(f,r);
                var keys=r.Get("identity");
                if(!intact && keys==null) continue;
                var samples=r.Get("samples");
                if(intact && samples!=null && r.I.Length==1 && !stock.Removed.Contains(r.I[0]) && f.entityPool[r.I[0]].storageId>0 &&
                    f.factoryStorage!=null && f.factoryStorage.storagePool!=null && f.entityPool[r.I[0]].storageId<f.factoryStorage.storagePool.Length)
                {
                    var store=f.factoryStorage.storagePool[f.entityPool[r.I[0]].storageId];
                    if(store!=null) try { stock.Receipts.GetValue(store,k=>new MallStock.Receipts()).LoadSamples(samples); }
                    catch(Exception ex) { BlockRecord.Drop("samples "+ex.Message); }
                }
                for(int i=0;i<r.I.Length;i++)
                try
                {
                    int id=r.I[i];
                    if(id<=0 || stock.Removed.Contains(id) || Generation(f,id)>0 || !intact && !SamePart(f,id,keys,i)) continue;
                    var e=f.entityPool[id];
                    var p=new Equipment { Entity=e,Generation=++stock.Serial,MatrixProduction=(r.T[0]&1)!=0,
                        ProcessFeed=(r.T[0]&2)!=0,RodPower=(r.T[0]&4)!=0,IgnitionOnly=(r.T[0]&8)!=0 };
                    if(e.stationId>0)
                    {
                        p.Station=f.transport.GetStationComponent(e.stationId);
                        p.Stores=p.Station.storage; p.Sockets=p.Station.slots;
                    }
                    if(e.assemblerId>0) p.Recipe=f.factorySystem.assemblerPool[e.assemblerId].recipeId;
                    if(e.labId>0) p.Recipe=f.factorySystem.labPool[e.labId].recipeId;
                    if(e.inserterId>0)
                    {
                        var a=f.factorySystem.inserterPool[e.inserterId];
                        p.From=a.pickTarget; p.To=a.insertTarget; p.Filter=a.filter;
                        p.MissingInput=p.From==0; p.MissingOutput=p.To==0;
                        p.Ports=new[]{f.entityConnPool[id*16],f.entityConnPool[id*16+1]};
                    }
                    stock.Owned.Add(id,p);
                    if(e.storageId>0 && r.I.Length==1 && r.T.Length>1 && r.T[1]>0 && r.T[1]<=int.MaxValue)
                        RememberLot(f,id,(int)r.T[1]);
                }
                catch(Exception ex) { BlockRecord.Drop("paid part "+ex.Message); }
            }
            Changed(f);
        }
        internal static void ResetOwned(PlanetFactory f)
        {
            PlanetStock stock;
            if (f!=null && Known.TryGetValue(f,out stock)) { stock.Owned.Clear(); stock.Lots.Clear(); }
        }

        internal static BootstrapPolicy.KitDemand InstallationNeeds(PlanetFactory factory)
        {
            return Known.GetValue(factory, key => new PlanetStock()).Kit;
        }

        // A batch label is historical. Prefer the physically proven residual
        // flow of this same belt over its old shipment estimate. ReadPorts
        // credits only powered input paths, never a chest's inventory.
        internal static SurfaceOutlet Preferred(IGrouping<int,SurfaceOutlet> group)
        {
            var original=group.First();
            if (original.Station!=null || original.SelfFed && original.PerMinute>0) return original;
            return group.FirstOrDefault(o=>o.SelfFed && o.PerMinute>0 && o.ItemId==original.ItemId &&
                o.BeltItem==original.BeltItem && (o.Position-original.Position).sqrMagnitude<.05f) ?? original;
        }

        // Import belts can move to a new tail when the next stage is paid.
        // Rebind by live entity and item, and take the current survey rate.
        // Never resurrect an abandoned tail from an earlier inventory quote.
        internal static IEnumerable<SurfaceOutlet> RecurringSources(PlanetFactory factory,SurfaceOutlet[] quoted)
        {
            var live=In(factory);
            var ore=new HashSet<int>(live.Where(o=>o.ItemId==1003 || o.ItemId==1004).Select(o=>o.EntityId));
            return live.Where(o=>ore.Contains(o.EntityId)).Concat(quoted.Where(o=>
                o.ItemId!=1003 && o.ItemId!=1004 && !ore.Contains(o.EntityId))).Concat(live.Where(o=>!ore.Contains(o.EntityId)));
        }

        internal static IEnumerable<SurfaceOutlet> GravitySources(PlanetFactory factory,SurfaceOutlet[] known)
        {
            var sources=RecurringSources(factory,known).ToArray();
            var freight=Freight(factory);
            var survey=new FactorySurvey(factory) { RecurringMining=true, BufferedScience=true };
            var surplus=survey.ReadPorts(GameMain.history.miningSpeedScale,freight.ImportRate,freight.PortRate)
                .Where(x=>(x.Item==1303 || x.Item==1118 || x.Item==1112) && MatrixPart(factory,x.Entity))
                .Select(x=>new SurfaceOutlet(x.Entity,x.Item,factory.entityPool[x.Entity].protoId,
                    factory.entityPool[x.Entity].pos,x.Rate,x.Tanks))
                .Where(x=>x.HasCargo(factory) && Available(factory,x));
            return surplus.Concat(sources);
        }

        internal static SurfaceOutlet[] In(PlanetFactory factory)
        {
            if (factory == null || factory.entityPool == null || factory.factorySystem == null ||
                factory.cargoTraffic == null || factory.cargoTraffic.beltPool == null || factory.powerSystem == null || GameMain.history == null)
                return new SurfaceOutlet[0];
            PlanetStock stock = Known.GetValue(factory, key => new PlanetStock());
            stock.Outlets.RemoveAll(outlet => !IsOpen(factory, outlet));
            long tick = GameMain.gameTick;
            Survey(factory, stock, tick);
            if (tick >= stock.NextScan)
            {
                stock.NextScan = tick + 120;
                Player player = AutomationActor.Current;
                stock.ObservedOutlets = player != null && player.factory == factory ? ObserveCargo(factory, player.position).ToArray() : new SurfaceOutlet[0];
            }
            return stock.Outlets.Concat(stock.SurveyOutlets).Concat(stock.ObservedOutlets).Where(outlet => Available(factory, outlet))
                .GroupBy(outlet => outlet.EntityId).Select(Preferred).ToArray();
        }

        internal static void ConversionReceipt(PlanetFactory f,StationComponent hub,int tail)
        {
            var stock=Known.GetValue(f,key=>new PlanetStock());
            stock.ReturnHub=hub;
            stock.ReturnTail=tail;
            stock.ReturnGeneration=Generation(f,tail);
            stock.ReviewReturn=0;
            if(stock.Pending!=null && stock.Pending.Work!=null) stock.Pending.Invalid=true;
        }

        private sealed class SurveyJob
        {
            internal long Start, Total, Max;
            internal int Steps, Restarts;
            internal bool Invalid;
            internal IEnumerator<int> Work;
            internal readonly Dictionary<StorageComponent,MallStock.Receipts> Samples =
                new Dictionary<StorageComponent,MallStock.Receipts>();
            internal readonly List<Func<bool>> Checks=new List<Func<bool>>();

            internal void Watch(PlanetFactory f)
            {
                int rev=GroundNews.Revision(f), entities=f.entityCount, ghosts=f.prebuildCount;
                int cursor=f.entityCursor, prebuild=f.prebuildCursor;
                var system=f.factorySystem;
                var traffic=f.cargoTraffic;
                var storage=f.factoryStorage;
                int belts=traffic.beltCursor, arms=system.inserterCursor, makers=system.assemblerCursor;
                int miners=system.minerCursor, labs=system.labCursor;
                int boxes=storage==null ? 0 : storage.storageCursor, tanks=storage==null ? 0 : storage.tankCursor;
                var pool=traffic.beltPool;
                Checks.Add(()=>GroundNews.Revision(f)==rev && f.factorySystem==system && f.cargoTraffic==traffic &&
                    f.factoryStorage==storage && traffic.beltPool==pool && f.entityPool!=null &&
                    (rev!=0 || f.entityCount==entities && f.prebuildCount==ghosts && f.entityCursor==cursor &&
                    f.prebuildCursor==prebuild && traffic.beltCursor==belts && system.inserterCursor==arms &&
                    system.assemblerCursor==makers && system.minerCursor==miners && system.labCursor==labs &&
                    (storage==null || storage.storageCursor==boxes && storage.tankCursor==tanks)));
            }

            internal bool Valid()
            {
                if(Invalid) return false;
                foreach(var check in Checks) if(!check()) return false;
                return true;
            }
        }

        private static string Milliseconds(long elapsed)
        {
            return (elapsed*1000.0/Stopwatch.Frequency).ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool LogDue(PlanetStock stock,string cause,long tick,int interval)
        {
            if(stock.Logged==null) stock.Logged=new Dictionary<string,long>();
            long last;
            if(stock.Logged.TryGetValue(cause,out last) && tick>=last && tick-last<interval) return false;
            stock.Logged[cause]=tick;
            return true;
        }

        private static void AtOnce(PlanetFactory f,PlanetStock stock,long tick,string cause)
        {
            stock.Pending=null;
            long start=Stopwatch.GetTimestamp();
            foreach(int step in SurveySteps(f,stock,tick,new SurveyJob())) { }
            if(LogDue(stock,cause,tick,600))
                Debug.Log("DSP Layout Planner site search: survey at once cause="+cause+" ms="+
                    Milliseconds(Stopwatch.GetTimestamp()-start)+" tick="+tick);
        }

        internal static void AdvanceSurvey(PlanetFactory f)
        {
            PlanetStock stock;
            if(f==null || !Known.TryGetValue(f,out stock)) return;
            long tick=GameMain.gameTick;
            if(stock.Advanced==tick) return;
            var job=stock.Pending;
            if(job==null && (f.entityCursor<=12000 || stock.Boxes==null || stock.Urgent!=null ||
                tick<stock.Pause || tick-stock.Published<300)) return;
            try
            {
                long begin=Stopwatch.GetTimestamp();
                if(f.planet==null || f.factorySystem==null || f.entityPool==null || f.factoryStorage==null ||
                    f.factoryStorage.storagePool==null || f.cargoTraffic==null || f.cargoTraffic.beltPool==null ||
                    f.powerSystem==null || GameMain.history==null || GameMain.data==null || GameMain.data.galacticTransport==null)
                { stock.Pending=null; return; }
                // TickWork calls here even during long walks with no stock requests.
                if(job==null)
                {
                    if(!PlayerStock.SliceHome(f) || stock.Pending!=null || stock.Urgent!=null ||
                        tick-stock.Published<300) return;
                    stock.Pending=job=new SurveyJob { Start=tick };
                    if(LogDue(stock,"early",tick,3600))
                        Debug.Log("DSP Layout Planner site search: survey early age="+(tick-stock.Published));
                }
                stock.Advanced=tick;
                bool expired=tick<job.Start || tick-job.Start>120;
                if(expired || job.Work!=null && !job.Valid())
                {
                    if(expired || job.Restarts>=3)
                    {
                        if(tick-stock.Published>=900)
                        {
                            AtOnce(f,stock,tick,expired ? "timeout" : "busy");
                            return;
                        }
                        stock.Pending=null; stock.Pause=tick+120;
                        if(LogDue(stock,"yield",tick,3600))
                            Debug.Log("DSP Layout Planner site search: survey yields ticks="+(tick-job.Start)+
                                " ms="+Milliseconds(job.Total)+" max="+Milliseconds(job.Max)+" age="+(tick-stock.Published));
                        return;
                    }
                    job.Restarts++;
                    job.Work=null;
                    job.Checks.Clear();
                    job.Samples.Clear();
                    job.Invalid=false;
                }
                if(job.Work==null)
                {
                    job.Watch(f);
                    job.Work=SurveySteps(f,stock,tick,job).GetEnumerator();
                }
                bool more;
                do
                {
                    job.Steps++;
                    more=job.Work.MoveNext();
                } while(more && !job.Invalid && Stopwatch.GetTimestamp()-begin<Stopwatch.Frequency*Math.Min(3,1+job.Restarts)/500);
                long elapsed=Stopwatch.GetTimestamp()-begin;
                job.Total+=elapsed;
                job.Max=Math.Max(job.Max,elapsed);
                if(more) return;
                stock.Pending=null;
                if(LogDue(stock,"sliced",tick,3600))
                    Debug.Log("DSP Layout Planner site search: survey sliced ticks="+(tick-job.Start)+
                        " steps="+job.Steps+" ms="+Milliseconds(job.Total)+" max="+Milliseconds(job.Max)+
                        " restarts="+job.Restarts);
            }
            catch(Exception ex)
            {
                stock.Pending=null;
                stock.Urgent="failed";
                if(LogDue(stock,"failed",tick,600))
                    Debug.Log("DSP Layout Planner site search: survey dropped "+ex.Message);
            }
        }

        private static void Survey(PlanetFactory factory, PlanetStock stock, long tick)
        {
            RequestSurvey(factory,stock,tick,null);
        }

        private static void RequestSurvey(PlanetFactory factory,PlanetStock stock,long tick,string immediate)
        {
            int stores = factory.factoryStorage == null ? 0 : factory.factoryStorage.storageCursor;
            if (tick < stock.NextSurvey && stock.StorageCursor == stores) return;
            if(factory.entityCursor>12000 && PlayerStock.SliceHome(factory))
            {
                // A same-tick invalidation before a box or route check is also
                // used to validate a purchase or placement after the walk.
                bool quote=immediate=="plan.mall";
                string cause=stock.Urgent ?? (stock.ChangedTick==tick && !quote ? immediate : null);
                if(stock.Boxes==null) cause="initial";
                if(cause==null && stock.Pending!=null &&
                    (tick<stock.Pending.Start || tick-Math.Max(stock.Pending.Start,stock.Advanced)>120))
                    cause="timeout";
                // After a trip, a pause or 15 seconds of building without a gap.
                bool refreshing=quote && stock.Pending!=null && stock.Advanced==tick &&
                    tick-stock.Pending.Start<=120 && tick-stock.Published<=1020;
                if(cause==null && (tick<stock.Published || tick-stock.Published>900 && !refreshing)) cause="old";
                if(cause==null && quote && (stock.ChangedTick==tick || tick-stock.Published>900) &&
                    LogDue(stock,"quote",tick,3600))
                    Debug.Log("DSP Layout Planner site search: survey quote plan.mall age="+(tick-stock.Published));
                if(cause!=null) AtOnce(factory,stock,tick,cause);
                else if(stock.Pending==null && tick>=stock.Pause) stock.Pending=new SurveyJob { Start=tick };
                return;
            }
            stock.Pending=null;
            foreach(int step in SurveySteps(factory,stock,tick,null)) { }
        }

        private static IEnumerable<int> SurveySteps(PlanetFactory factory,PlanetStock stock,long tick,SurveyJob job)
        {
            int stores = factory.factoryStorage == null ? 0 : factory.factoryStorage.storageCursor;
            var industryOwner=RemoteIndustry.Current;
            var survey = new FactorySurvey(factory) { RecurringMining=industryOwner!=null &&
                industryOwner.Scaling && GameMain.history.TechUnlocked(1605) && industryOwner.HasDock(factory.planet) };
            var transport = GameMain.data.galacticTransport;
            var freight = new FreightNetwork(factory, GameMain.history, transport.stationPool, transport.stationCursor, StationFeed.HasActive);
            freight.IsProcessor=RemoteSmelter.StationFed;
            freight.AssemblyProduct=hub=>RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.AssemblyAt(hub)!=null ? hub.storage[RemoteAssembly.Output].itemId : 0;
            freight.SharedExporter = (hub,ore,port) => {
                var industry=RemoteIndustry.Current;
                if(ore==PhotonSupply.Item)
                    return industry!=null && industry.Owns(factory.planet,hub) &&
                        industry.OwnsColony(factory.planet.galaxy.PlanetById(port.planetId),port);
                int primary=RemoteAssembly.Primary(ore);
                int part=primary==0?ore:primary;
                int raw=RemoteSmelter.Ore(part);
                if (industry==null || raw==0 && !CompanionOre.Supported(ore) || !industry.Owns(factory.planet,hub)) return false;
                return industry.FindStation(part,port)!=null && industry.Exporters(factory.planet,ore,true).Contains(port);
            };
            bool sliced=job!=null && job.Work!=null;
            if(sliced)
            {
                var pool=transport.stationPool;
                int cursor=transport.stationCursor;
                job.Checks.Add(()=>transport.stationPool==pool && transport.stationCursor==cursor &&
                    RemoteIndustry.Current==industryOwner);
                freight.Watch=job.Watch;
            }
            foreach(int step in freight.AllocateSteps(RemoteIndustry.Current)) yield return step;
            foreach(int step in survey.PortSteps(GameMain.history.miningSpeedScale,freight.ImportRate,freight.PortRate,sliced ? freight : null))
                yield return step;
            FactorySurvey.Output[] review=null;
            double returnFlow=0;
            long reviewTick=tick;
            // Meter the physical return once, using the import-only graph.
            // Rebuild the graph with that share on this receiver only. It
            // cannot feed its own quote or increase the ship ledger.
            var returnHub=stock.ReturnHub;
            var rates=freight.PortRate;
            if (returnHub!=null && rates!=null && industryOwner!=null && industryOwner.ScalingSupply &&
                industryOwner.Owns(factory.planet,returnHub) && returnHub.gid>0 && returnHub.gid<transport.stationCursor &&
                transport.stationPool[returnHub.gid]==returnHub && stock.ReturnGeneration>0 &&
                stock.ReturnGeneration==Generation(factory,stock.ReturnTail))
            {
                if(sliced) reviewTick=GameMain.gameTick;
                double local=survey.ConversionFlow(returnHub,stock.ReturnTail);
                if (local>0)
                {
                    var remote=rates;
                    rates=(dock,item,port,head)=>remote(dock,item,port,head)+
                        (dock==returnHub && item==1121 ? FactorySurvey.ReturnShare(returnHub,port,head,local) : 0);
                    survey=new FactorySurvey(factory) { RecurringMining=survey.RecurringMining };
                    foreach(int step in survey.PortSteps(GameMain.history.miningSpeedScale,freight.ImportRate,rates,sliced ? freight : null))
                        yield return step;
                }
                review=survey.Outputs;
                returnFlow=local;
            }
            if (industryOwner!=null && industryOwner.LocalRoutes.HasClaims)
            {
                var combined=industryOwner.LocalRoutes.Allocate(factory,survey,rates);
                if (combined!=null)
                {
                    survey=new FactorySurvey(factory) { RecurringMining=survey.RecurringMining };
                    foreach(int step in survey.PortSteps(GameMain.history.miningSpeedScale,freight.ImportRate,combined,sliced ? freight : null))
                        yield return step;
                }
            }
            var outputs=survey.Outputs;
            var outlets=new SurfaceOutlet[outputs.Length];
            for(int i=0;i<outputs.Length;i++)
            {
                if((i & 63)==0) yield return 0;
                var line=outputs[i];
                outlets[i]=new SurfaceOutlet(line.Entity, line.Item, factory.entityPool[line.Entity].protoId,
                    factory.entityPool[line.Entity].pos, line.Rate, line.Tanks) { SharedMine=line.SharedMine };
            }
            var boxes = CompanionLocker.WithStock(factory,survey.Boxes);
            if (RemoteIndustry.Current!=null) boxes=RemoteIndustry.Current.BenchStock(factory,boxes);
            boxes=WithLots(factory,stock,boxes);
            var refill=new Dictionary<int,double>();
            bool graphite=false;
            int graphiteSpare=0;
            int checkedBoxes=0;
            foreach (var box in boxes)
            {
                if ((++checkedBoxes & 15)==0 || box.Exports!=0) yield return 0;
                if(sliced) tick=GameMain.gameTick;
                if(box.Locker!=null) continue;
                var store = box.Find(factory);
                if (store == null) continue;
                MallStock.Receipts receipts;
                if(job==null) receipts=stock.Receipts.GetValue(store,key=>new MallStock.Receipts());
                else
                {
                    receipts=new MallStock.Receipts();
                    MallStock.Receipts prior;
                    if(stock.Receipts.TryGetValue(store,out prior)) receipts.CopyFrom(prior);
                    job.Samples.Add(store,receipts);
                }
                var item = LDB.items.Select(box.Item);
                int held = 0, capacity = 0;
                double rate;
                KeyValuePair<int, double> export;
                if (survey.BoxRates.TryGetValue(box.Entity, out rate) && rate > 0 && survey.BoxExports.TryGetValue(box.Entity, out export))
                    box.Protected = receipts.ProtectedStock(box.Item, export.Key, tick, store.GetItemCount(box.Item), export.Value);
                else receipts.ProtectedStock(box.Item, 0, tick, 0, 0);
                bool hasCapacity = item != null && box.ProductCapacity(store, item.StackSize, out held, out capacity);
                // A saturated matrix depot can lose its calculated inlet rate
                // when the last ingredient backs up. Its paid cubes still exist.
                // Require a stable full box and revalidate both owners on pickup.
                int release=hasCapacity && held==capacity && box.Exports==1 && !box.UnfilteredExport &&
                    box.Item>=6004 && box.Item<=6005 && industryOwner!=null && industryOwner.Scaling &&
                    GameMain.history.TechUnlocked(1704) && GameMain.history.techQueueLength==1 &&
                    Generation(factory,box.Entity)>0 && OwnsMatrixExport(factory,box)
                    ? MatrixSurplus(box.Item,held,capacity,box.ReservedExport) : 0;
                if (box.Exports > 0 && hasCapacity &&
                    (release>0 || survey.BoxRates.TryGetValue(box.Entity, out rate) && rate > 0 ||
                     held == capacity && BackedByImport(factory, freight, box, item.StackSize)))
                    box.Protected = Math.Min(box.Protected, receipts.PackedReserve(box.Item, tick, held, capacity,
                        release>0 ? release : item.StackSize, box.ReservedExport));
                else receipts.PackedReserve(box.Item, tick, 0, 0, 0, 0);
                if(graphiteSpare<600 && box.Item==1109 && PlayerStock.Allowed(factory,box.Entity,1109) &&
                    !AutoBuilder.LogisticsBench.Reserved(factory,box.Entity) && box.FuelCount(factory)>0)
                { graphite=true; graphiteSpare=Math.Max(graphiteSpare,box.FuelCount(factory)); }
                if (receipts.Item != box.Item) { receipts.Reset(); receipts.Item = box.Item; receipts.LastWithdrawal=-1; }
                if (!hasCapacity || box.Exports != 0 || held >= capacity ||
                    !survey.BoxRates.TryGetValue(box.Entity, out rate) || rate <= 0)
                {
                    receipts.Reset();
                    continue;
                }
                refill[box.Entity] = Math.Min(rate, receipts.Rate(tick, held, rate));
            }
            // A changed graph is discarded even if it became stale in the final slice.
            if(sliced && !job.Valid()) { job.Invalid=true; yield return 0; yield break; }
            // No yields or live callbacks during publication.
            if(sliced) tick=GameMain.gameTick;
            bool report=review!=null && reviewTick>=stock.ReviewReturn;
            string message=report ? "DSP Layout Planner site search: local return tick="+reviewTick+" gid="+returnHub.gid+
                " flow="+returnFlow+" free="+string.Join("/",review.Where(o=>o.Item==1121)
                .Select(o=>o.Entity+"@"+o.Rate).ToArray()) : null;
            if (stock.Outlets.Any(o => o.SurveyedProduction))
            {
                var live = outputs.ToDictionary(o => o.Entity);
                foreach (var registered in stock.Outlets.Where(o => o.SurveyedProduction))
                {
                    FactorySurvey.Output outlet;
                    registered.RefreshProduction(live.TryGetValue(registered.EntityId, out outlet) && outlet.Item == registered.ItemId ? outlet.Rate : 0);
                    registered.SharedMine=outlet!=null && outlet.Item==registered.ItemId && outlet.SharedMine;
                }
            }
            foreach (var bank in survey.OilBanks)
            {
                var prior=stock.Oil.FirstOrDefault(b=>b.Tank==bank.Tank);
                bank.Measure(prior,tick);
                if (bank.Plants.Count>0 && (prior==null || prior.Plants.Count!=bank.Plants.Count ||
                    tick/36000!=prior.Sample/36000))
                    Debug.Log("DSP Layout Planner site search: oil live tick="+tick+" bank="+bank.Tank+" grid="+bank.Grid+
                        " stock="+bank.Stock+" plants="+bank.Plants.Count+" running="+bank.Running+" tail="+bank.End.EntityId+
                        " outputPerMin="+bank.Draw.ToString("0.0")+" loadEstimate="+(bank.Plants.Count*bank.Load*bank.Burn).ToString("0.0")+
                        " rise="+bank.Rise.ToString("0.0")+" incoming="+bank.Incoming.ToString("0.0"));
            }
            stock.Oil=survey.OilBanks;
            stock.TwoRed=survey.RedRows.Count>=2;
            stock.Fuel = survey.GeneratorFeeds;
            stock.FuelBelts = survey.FuelBelts;
            stock.BoxRates = survey.BoxRates;
            stock.BoxInletRates = survey.BoxInletRates;
            stock.ResearchRates = survey.ResearchRates;
            stock.LauncherRates = survey.LauncherRates;
            if(job!=null)
                foreach(var pair in job.Samples)
                {
                    MallStock.Receipts prior;
                    if(stock.Receipts.TryGetValue(pair.Key,out prior)) prior.CopyFrom(pair.Value);
                    else stock.Receipts.Add(pair.Key,pair.Value);
                }
            freight.Watch=null;
            stock.Freight=freight;
            stock.Boxes=boxes;
            stock.GraphiteDepot=graphite;
            stock.GraphiteSpare=graphiteSpare;
            stock.Reserves=null;
            stock.SurveyOutlets=outlets;
            stock.RefillRates=refill;
            stock.ChangedTick=-1;
            stock.Urgent=null;
            stock.StorageCursor = stores;
            stock.NextSurvey = stock.Again ? 0 : tick + 300;
            stock.Again=false; stock.Published=tick;
            if(report)
            {
                stock.ReviewReturn=reviewTick+36000;
                Debug.Log(message);
            }
        }

        // A shared ship can have no guaranteed spare rate even though an
        // entire replacement stack is already here. Only quote the full
        // chest's existing surplus. Never credit throughput or take from
        // the terminal, its output belt or the loaded sorter.
        internal static int MatrixSurplus(int item,int held,int capacity,double draw)
        {
            if (item<6004 || item>6005 || capacity<3 || held!=capacity || !(draw>0) || draw>=capacity) return 0;
            // Preserve two thirds and at least two minutes of full-speed output.
            return (int)Math.Max(0,Math.Min(capacity/3,capacity-Math.Ceiling(2*draw)));
        }

        private static bool OwnsMatrixExport(PlanetFactory factory,MallStock.Box box)
        {
            var system=factory.factorySystem;
            for(int i=1;i<system.inserterCursor;i++)
            {
                var a=system.inserterPool[i];
                if(a.id!=i || a.pickTarget!=box.Entity) continue;
                return !a.bidirectional && a.filter==box.Item && Generation(factory,a.entityId)>0 &&
                    Generation(factory,a.insertTarget)>0 && factory.entityPool[a.insertTarget].beltId>0;
            }
            return false;
        }

        private static bool BackedByImport(PlanetFactory factory, FreightNetwork freight, MallStock.Box box, int stack)
        {
            if (box.LoadedInlet <= 0 || stack <= 0 || box.Exports != 1) return false;
            var industry = RemoteIndustry.Current;
            if (industry == null) return false;
            var hub = freight.ReceiverForBelt(box.LoadedInlet, box.Item);
            if (!industry.Owns(factory.planet, hub) || StationFeed.HasActive(hub, box.Item)) return false;
            int slot = Array.FindIndex(hub.storage, s => s.itemId == box.Item);
            if (slot < 0 || Array.FindLastIndex(hub.storage, s => s.itemId == box.Item) != slot ||
                hub.slots.Count(p => p.beltId > 0 && p.dir == IODir.Output && p.storageIdx == slot + 1) != 1) return false;
            var store = hub.storage[slot];
            return store.localLogic == ELogisticStorage.None && store.remoteLogic == ELogisticStorage.Demand &&
                store.keepMode == 0 && RemoteOreStation.Unreserved(store) >= stack;
        }

        internal static FreightNetwork Freight(PlanetFactory factory)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            RequestSurvey(factory,stock,GameMain.gameTick,"Freight");
            return stock.Freight;
        }

        internal static FactorySurvey.OilBank[] OilOrders(PlanetFactory f,int[] grids)
        {
            PlanetStock stock;
            if (!AutomationActor.IsCompanion || !Known.TryGetValue(f,out stock) || !stock.TwoRed ||
                !GameMain.history.ItemUnlocked(2204)) return new FactorySurvey.OilBank[0];
            // A pair that adds less than a seventh of its full appetite is not worth its ground.
            foreach (var b in stock.Oil)
            {
                int plants=stock.Oil.Where(x=>x.Grid==b.Grid).Sum(x=>x.Plants.Count);
                b.Pairs=grids!=null || b.Gain(plants,1)>=b.Burn*.15 ? 2 : b.Gain(plants,0)>=b.Burn*.15 ? 1 : 0;
            }
            return stock.Oil.Where(b=>b.Due(grids!=null) && b.Pairs>0 && (grids==null || grids.Contains(b.Grid)) &&
                !stock.Oil.Any(x=>x.Grid==b.Grid && x.Plants.Count>0 && !x.Ready && x.Stock>0 && x.Running) &&
                PickupLoad(f,b.End.EntityId)==0 && Available(f,b.End)).OrderByDescending(b=>b.Blocked)
                .ThenByDescending(b=>(double)b.Stock/b.Capacity).ToArray();
        }

        internal static bool OilServed(PlanetFactory f,int tail)
        {
            PlanetStock stock;
            return Known.TryGetValue(f,out stock) && stock.Oil.Any(b=>b.End.EntityId==tail && b.Plants.Count>0);
        }

        internal static long OilPower(PlanetFactory f,PowerGeneratorComponent g)
        {
            var stock=Known.GetValue(f,key=>new PlanetStock());
            Survey(f,stock,GameMain.gameTick);
            var bank=stock.Oil.FirstOrDefault(b=>b.Grid==g.networkId && b.Plants.Contains(g.id));
            if (bank==null || bank.Burn<=0) return -1;
            double full=bank.Plants.Count*bank.Burn;
            if (bank.Stock>=30*full) return g.genEnergyPerTick;
            return (long)(g.genEnergyPerTick*Math.Min(1,bank.Incoming/full));
        }

        internal static double FuelRate(PlanetFactory factory, int generator, int item)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.Fuel.TryGetValue(Tuple.Create(generator, item), out rate) ? rate : 0;
        }

        internal static double ResearchRate(PlanetFactory factory, int lab, int item)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.ResearchRates.TryGetValue(Tuple.Create(lab, item), out rate) ? rate : 0;
        }

        internal static bool HasGraphiteDepot(PlanetFactory f)
        {
            PlanetStock stock;
            return f!=null && Known.TryGetValue(f,out stock) && stock.GraphiteDepot;
        }

        // What the best stocked chest can spare, counted up to 600.
        internal static int SpareGraphite(PlanetFactory f)
        {
            PlanetStock stock;
            return f!=null && Known.TryGetValue(f,out stock) ? stock.GraphiteSpare : 0;
        }

        // A compact conversion has no output belt. Publish the paid chest
        // alongside ordinary depots, without inventing a recurring supply.
        internal static void RememberLot(PlanetFactory f,int id,int item)
        {
            long stamp=Generation(f,id);
            PlanetStock stock;
            if(stamp<=0 || item<=0 || f.entityPool[id].storageId<=0 || !Known.TryGetValue(f,out stock)) return;
            MallStock.Box existing;
            if(stock.Lots.TryGetValue(id,out existing) && existing.Item==item && existing.Storage==f.entityPool[id].storageId) return;
            var box=new MallStock.Box { Entity=id,Storage=f.entityPool[id].storageId,Item=item };
            box.Locker=(world,s)=>world==f && s.grids!=null && world.entityConnPool!=null &&
                world.factorySystem!=null && world.factorySystem.inserterPool!=null && Generation(world,id)==stamp &&
                !RemoteIndustry.BenchMachine(world,id) && !MatrixBuffers.Reserved(world,id) && !box.FeedsAnotherLine(world);
            stock.Lots[id]=box;
        }

        // Old paid records predate the output tag. Only a signed, filtered
        // machine-to-chest link proves the compact workshop's product.
        internal static void CheckCompact(PlanetFactory f,InserterComponent arm)
        {
            PlanetStock stock;
            int id=arm.insertTarget,source=arm.pickTarget;
            if(arm.filter<=0 || arm.bidirectional || !Known.TryGetValue(f,out stock) || stock.Lots.ContainsKey(id) ||
                Generation(f,id)<=0 || Generation(f,source)<=0 || Generation(f,arm.entityId)<=0 ||
                RemoteIndustry.BenchMachine(f,id) || MatrixBuffers.Reserved(f,id)) return;
            var machine=stock.Owned[source];
            if(machine.MatrixProduction || machine.ProcessFeed || machine.Recipe<=0) return;
            var recipe=LDB.recipes.Select(machine.Recipe);
            if(recipe!=null && recipe.Results.Length==1 && recipe.Results[0]==arm.filter)
                RememberLot(f,id,arm.filter);
        }

        internal static bool FiniteOutput(PlanetFactory f,int id,int item)
        {
            PlanetStock stock;
            MallStock.Box lot;
            double rate;
            return f!=null && Known.TryGetValue(f,out stock) && stock.Lots.TryGetValue(id,out lot) &&
                lot.Item==item && (stock.BoxRates==null || !stock.BoxRates.TryGetValue(id,out rate) || rate<=0) &&
                lot.Find(f)!=null;
        }

        private static MallStock.Box[] WithLots(PlanetFactory f,PlanetStock stock,MallStock.Box[] boxes)
        {
            if(stock.Lots.Count==0) return boxes;
            var seen=new HashSet<int>(boxes.Select(b=>b.Entity));
            List<MallStock.Box> result=null;
            foreach(var lot in stock.Lots.Values)
            {
                if(seen.Contains(lot.Entity) || lot.Find(f)==null) continue;
                if(result==null) result=new List<MallStock.Box>(boxes);
                result.Add(lot);
            }
            return result==null ? boxes : result.ToArray();
        }

        internal static MallStock.Box[] Boxes(PlanetFactory factory)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            RequestSurvey(factory,stock,GameMain.gameTick,"Boxes");
            return stock.Boxes;
        }

        // Estimates for planning may use the last complete survey, pickups may not.
        internal static MallStock.Box[] PlanBoxes(PlanetFactory f)
        {
            if(f==null || f.factoryStorage==null || f.entityCursor<=12000 || PlayerStock.FromPlayer==PlayerStock.Policy.None)
                return MallStock.In(f);
            var stock=Known.GetValue(f,key=>new PlanetStock());
            RequestSurvey(f,stock,GameMain.gameTick,"plan.mall");
            return stock.Boxes;
        }

        internal static IEnumerable<MallStock.Box> CountBoxes(PlanetFactory f,int item,bool planning)
        {
            if(f==null || f.factoryStorage==null || f.entityCursor<=12000 || PlayerStock.FromPlayer==PlayerStock.Policy.None)
                return MallStock.Reserves(f).Where(b=>b.Item==item);
            var stock=Known.GetValue(f,key=>new PlanetStock());
            long tick=GameMain.gameTick;
            // Rebuilding player shelves classifies strict depots. Keep its normal
            // check ahead of the count so both halves use the same publication.
            if(planning && stock.Boxes!=null && stock.Urgent==null &&
                (stock.ChangedTick==tick || tick-stock.Published>900) && PlayerStock.SliceHome(f))
                PlayerStock.Shelves(f);
            RequestSurvey(f,stock,tick,planning ? "plan.mall" : "Boxes");
            if(stock.Reserves==null) stock.Reserves=stock.Boxes.Where(b=>b.Exports==0).ToLookup(b=>b.Item);
            return stock.Reserves[item];
        }

        internal static double LauncherRate(PlanetFactory factory, int entity)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.LauncherRates.TryGetValue(entity, out rate) ? rate : 0;
        }

        internal static double BoxRate(PlanetFactory factory, int entity)
        {
            var stock = Known.GetValue(factory, k => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.BoxRates.TryGetValue(entity, out rate) ? rate : 0;
        }

        internal static double BoxInletRate(PlanetFactory factory, int arm)
        {
            var stock = Known.GetValue(factory, k => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.BoxInletRates.TryGetValue(arm, out rate) ? rate : 0;
        }

        // A paid study pickup can drain a new depot while its builder is suspended.
        // Only a transfer from this exact storage object and item is a receipt.
        internal static bool ReceivedSince(PlanetFactory factory,StorageComponent store,int item,long since)
        {
            PlanetStock stock;
            MallStock.Receipts receipts;
            return store!=null && item>0 && (store.GetItemCount(item)>0 ||
                Known.TryGetValue(factory,out stock) && stock.Receipts.TryGetValue(store,out receipts) &&
                receipts.Item==item && receipts.LastWithdrawal>=0 && receipts.LastWithdrawal>=since &&
                receipts.LastWithdrawal<=GameMain.gameTick);
        }

        internal static void Collected(PlanetFactory factory, StorageComponent store, int item, int units)
        {
            PlanetStock stock;
            MallStock.Receipts receipts;
            if (units<=0 || factory==null || store==null || !Known.TryGetValue(factory,out stock)) return;
            if(RemoteProject.BuyingKit!=null && stock.Lots.ContainsKey(store.entityId) &&
                LogDue(stock,"lot "+item,GameMain.gameTick,600))
                Debug.Log("DSP Layout Planner site search: kit lot pickup tick="+GameMain.gameTick+
                    " item="+item+" box="+store.entityId+" moved="+units+" left="+store.GetItemCount(item));
            // A new box can have its first sample and withdrawal in the same pending survey.
            if(stock.Pending!=null && stock.Pending.Samples.TryGetValue(store,out receipts)) receipts.Collected(item,units);
            if(!stock.Receipts.TryGetValue(store,out receipts) || receipts.Item!=item) return;
            receipts.Collected(item, units);
            double rate;
            if (stock.RefillRates.TryGetValue(store.entityId, out rate) && rate == 0)
            { stock.NextSurvey = 0; stock.Again=stock.Pending!=null; }
        }

        internal static double RefillRate(PlanetFactory factory, int entity)
        {
            var stock = Known.GetValue(factory, k => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            double rate;
            return stock.RefillRates.TryGetValue(entity, out rate) || stock.BoxRates.TryGetValue(entity, out rate) ? rate : 0;
        }

        internal static void Changed(PlanetFactory factory)
        {
            SurfaceGround.Invalidate(factory);
            PlanetStock stock;
            if (factory==null || !Known.TryGetValue(factory, out stock)) return;
            stock.NextSurvey=0;
            if(factory.entityCursor>12000) stock.ChangedTick=GameMain.gameTick;
            if(stock.Pending!=null && stock.Pending.Work!=null) stock.Pending.Invalid=true;
        }

        internal static void BeforePickup(PlanetFactory f,string cause)
        {
            Changed(f);
            PlanetStock stock;
            if(f!=null && f.entityCursor>12000 && Known.TryGetValue(f,out stock)) stock.Urgent=cause;
        }

        internal static SurfaceOutlet[] CoalLines(PlanetFactory factory)
        {
            return SpareOutputs(factory, ThermalFuelBudget.Coal);
        }

        internal static SurfaceOutlet[] SpareOutputs(PlanetFactory factory, int item)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            Survey(factory, stock, GameMain.gameTick);
            return stock.SurveyOutlets.Where(o => o.ItemId == item && PickupLoad(factory, o.EntityId) == 0 &&
                Available(factory, o)).ToArray();
        }

        private static IEnumerable<SurfaceOutlet> ObserveCargo(PlanetFactory factory, Vector3 origin)
        {
            CargoTraffic traffic = factory.cargoTraffic;
            for (int id = 1; id < traffic.beltCursor; id++)
            {
                BeltComponent belt = traffic.beltPool[id];
                if (belt.id != id || belt.outputId != 0 || belt.mainInputId <= 0 || belt.entityId <= 0 || belt.entityId >= factory.entityCursor)
                    continue;
                EntityData entity = factory.entityPool[belt.entityId];
                if (entity.id != belt.entityId || entity.beltId != id || (entity.pos - origin).sqrMagnitude > 95 * 95)
                    continue;
                CargoPath path = traffic.GetCargoPath(belt.segPathId);
                int item = path == null ? 0 : path.GetItemIdAtRear();
                if (item <= 0)
                    continue;
                // Native cargo proves stock at this moment. It does not establish the line's sustainable rate.
                var outlet = new SurfaceOutlet(entity.id, item, entity.protoId, entity.pos, 0, new int[0]);
                if (IsOpen(factory, outlet))
                    yield return outlet;
            }
        }

        internal static void Add(PlanetFactory factory, IEnumerable<SurfaceOutlet> outlets)
        {
            PlanetStock stock = Known.GetValue(factory, key => new PlanetStock());
            foreach (SurfaceOutlet outlet in outlets)
                if (IsOpen(factory, outlet) && !stock.Outlets.Any(existing => existing.EntityId == outlet.EntityId))
                {
                    stock.Outlets.Add(outlet);
                    if(outlet.SurveyedProduction && factory.entityCursor>12000 && PlayerStock.SliceHome(factory))
                    {
                        stock.NextSurvey=0;
                        stock.Urgent="Add";
                        if(stock.Pending!=null && stock.Pending.Work!=null) stock.Pending.Invalid=true;
                    }
                }
        }

        internal static void Register(PlanetFactory factory, IEnumerable<SurfaceStockRelay> relays)
        {
            PlanetStock stock = Known.GetValue(factory, key => new PlanetStock());
            foreach (SurfaceStockRelay relay in relays)
                if (!stock.Relays.Any(existing => existing.EntityId == relay.EntityId))
                    stock.Relays.Add(relay);
        }

        internal static double PickupLoad(PlanetFactory factory, int source)
        {
            return LoadBeside(factory,source,0);
        }

        // What couriers take from this outlet, except for those that serve one given chest.
        internal static double LoadBeside(PlanetFactory factory, int source, int inlet)
        {
            PlanetStock stock;
            if (!Known.TryGetValue(factory, out stock))
                return 0;
            stock.Relays.RemoveAll(relay =>
            {
                int count;
                return relay.Remaining == 0 || !relay.TryCount(factory, out count);
            });
            if (stock.Relays.Count==0) return 0;
            int path=factory.cargoTraffic==null ? 0 : StudySurplus.PathId(factory,source);
            return stock.Relays.Where(relay => relay.Upstream!=null && (inlet<=0 || relay.EntityId!=inlet) &&
                (relay.Upstream.EntityId==source ||
                path>0 && StudySurplus.PathId(factory,relay.Upstream.EntityId)==path)).Sum(relay=>relay.PerMinute);
        }

        internal static void MarkStalled(PlanetFactory factory, SurfaceOutlet outlet)
        {
            if (IsOpen(factory, outlet) && !outlet.HasCargo(factory))
                Known.GetValue(factory, key => new PlanetStock()).Stalled[outlet.EntityId] = outlet;
        }

        internal static bool CanWaitForPickup(Player player, PlanetFactory factory, SurfaceOutlet outlet, long tick)
        {
            var stock = Known.GetValue(factory, key => new PlanetStock());
            int id = outlet.EntityId;
            if (outlet.HasCargo(factory) || outlet.Stored(factory) > 0)
            {
                stock.WaitingForBatch.Remove(id);
                return true;
            }
            // A rated output can run dry too. Once seen empty on site, its clock
            // belongs to the belt across study turns, flights and builder changes.
            // Only a physical receipt, a different outlet or a refill restarts it.
            KeyValuePair<SurfaceOutlet, long> watch;
            if (!stock.WaitingForBatch.TryGetValue(id, out watch) || watch.Key.ItemId != outlet.ItemId ||
                watch.Key.BeltItem != outlet.BeltItem || (watch.Key.Position - outlet.Position).sqrMagnitude >= 0.05f || tick < watch.Value)
            {
                bool rated=outlet.SelfFed || outlet.Station!=null || outlet.Relays.Length!=0 ||
                    stock.SurveyOutlets.Any(flow=>flow.EntityId==id && flow.ItemId==outlet.ItemId && flow.PerMinute>0);
                if (rated && (!AutomationActor.IsCompanion || (outlet.Position-player.position).sqrMagnitude>64f))
                {
                    stock.WaitingForBatch.Remove(id);
                    return true;
                }
                stock.WaitingForBatch[id] = new KeyValuePair<SurfaceOutlet, long>(outlet, tick);
                return true;
            }
            if (tick - watch.Value < CargoProgress.StallTicks) return true;
            int capacity;
            long transit;
            if ((outlet.Position - player.position).sqrMagnitude <= 64f && outlet.Buffered(player, factory, out capacity, out transit) > 0)
                return true;
            stock.WaitingForBatch.Remove(id);
            MarkStalled(factory, outlet);
            if(AutomationActor.IsCompanion && stock.Stalled.ContainsKey(id))
                UnityEngine.Debug.Log("DSP Layout Planner site search: dry pickup item="+outlet.ItemId+
                    " belt="+id+" elapsed="+(tick-watch.Value)+" tick="+tick);
            return false;
        }

        internal static void Collected(PlanetFactory factory, int entity)
        {
            PlanetStock stock;
            if (Known.TryGetValue(factory, out stock)) stock.WaitingForBatch.Remove(entity);
        }

        // Extending a belt leaves a registered courier's pickup at the same
        // physical tile. Do not advertise that tile as another open socket.
        internal static bool RelayTap(PlanetFactory factory,SurfaceOutlet outlet)
        {
            PlanetStock stock;
            if (!outlet.SelfFed || !Known.TryGetValue(factory,out stock) ||
                !stock.Relays.Any(r=>r.Upstream==outlet && r.Remaining!=0)) return false;
            int path=StudySurplus.PathId(factory,outlet.EntityId);
            if (path<=0 || path>=factory.cargoTraffic.pathCursor) return false;
            var e=factory.entityPool[outlet.EntityId];
            var cargo=factory.cargoTraffic.GetCargoPath(path);
            return e.protoId==outlet.BeltItem && (e.pos-outlet.Position).sqrMagnitude<.05f &&
                cargo!=null && !cargo.closed && cargo.outputPath==null &&
                factory.cargoTraffic.beltPool[e.beltId].outputId>0;
        }

        internal static bool Available(PlanetFactory factory, SurfaceOutlet outlet)
        {
            if (!IsOpen(factory, outlet) || outlet.PerMinute <= 0 && !outlet.HasCargo(factory))
                return false;
            PlanetStock stock;
            if (!Known.TryGetValue(factory, out stock)) return true;
            if (stock.FuelBelts != null && stock.FuelBelts.Contains(outlet.EntityId)) return false;
            if (outlet.ItemId==1802 && PowerRods(factory,outlet.EntityId)) return false;
            SurfaceOutlet failed;
            if (!stock.Stalled.TryGetValue(outlet.EntityId, out failed))
                return true;
            if (failed.ItemId == outlet.ItemId && failed.BeltItem == outlet.BeltItem &&
                (failed.Position - outlet.Position).sqrMagnitude < 0.05f && !outlet.HasCargo(factory))
                return false;
            stock.Stalled.Remove(outlet.EntityId);
            return true;
        }

        private static bool IsOpen(PlanetFactory factory, SurfaceOutlet outlet)
        {
            Vector3 forward;
            return outlet.TryGetOpenDirection(factory, out forward);
        }
    }
}
