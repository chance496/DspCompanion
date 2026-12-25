using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class LayoutPlanner
    {
        internal sealed partial class StationRow
        {
            internal bool FireIce(int count)
            {
                // Same chemical plant and socket layout as graphite graphene.
                // Rows already routes a second product on its own filtered belt.
                single=true;
                var r=LDB.recipes.Select(32);
                var q=Spec(31,count,0);
                if(q==null || r==null || !h.RecipeUnlocked(32) || !Supports(q.M,r) ||
                    r.Items.Length!=1 || r.Items[0]!=1011 || r.Results.Length!=2) return false;
                q.R=r; q.In=r.Items; q.Cycles=CyclesPerMinute(q.M,r);
                Rows(q,1,null,null);
                return !invalid && SingleBand();
            }
        }
    }

    // Planetary dispatch has no vessel capacity and never borrows a vessel slot.
    // Only newly built, empty stations on a continuously isolated home qualify.
    internal sealed partial class PlanetaryFreight
    {
        internal const int Drone=5001, Planetary=2103, Stellar=2104;
        internal enum Use { Study, Fuel, Launch, Rocket, Sail, Materials, Green, Purple, Yellow, Red, Blue, Smelting, Rings, Alloy, Conversion }
        internal static int[] Manifest(Use use)
        {
            switch (use)
            {
                case Use.Study: return new[]{6001,6002,6003,6004,6005};
                case Use.Smelting: return new[]{1003,1004};
                case Use.Conversion: return new[]{1120};
                case Use.Rings: return new[]{1204,1102,1109};
                case Use.Alloy: return new[]{1106,1103,1116};
                case Use.Fuel: return new[]{1107,1121,1205};
                case Use.Launch: return new[]{1503,1501};
                case Use.Rocket: return new[]{1502,1802,1305};
                case Use.Sail: return new[]{1123,1404};
                case Use.Green: return new[]{1209,1305};
                case Use.Purple: return new[]{1303,1402};
                case Use.Yellow: return new[]{1112,1118};
                case Use.Red: return new[]{1109,1120};
                case Use.Blue: return new[]{1202,1301};
                default: return new[]{1006,1101,1104,1115};
            }
        }

        internal static bool Enabled(GameHistoryData history)
        {
            if (history==null || history.logisticDroneCarries<=0) return false;
            float v=history.logisticDroneSpeed*history.logisticDroneSpeedScale;
            return v>0 && !float.IsInfinity(v);
        }

        // Save identity for exclusion only. Component and payment identities
        // cannot be established by deserializing a pose or a recycled local ID.
        private sealed class Exclusion
        {
            internal int Planet, Station, Entity, Gid;
            internal int[] Items;
        }
        private readonly List<Exclusion> receipts=new List<Exclusion>();
        internal bool HasClaims { get { return receipts.Count!=0; } }
        // A PLS is registered in PlanetTransport only. Its component can
        // have both planetId and gid zero. Bind it to the actual factory pool
        // and paid entity, and keep the exclusion planet on the receipt.
        private static bool OnPlanet(StationComponent s,int planet)
        {
            return s.planetId==planet || !s.isStellar && s.gid==0 && s.planetId==0;
        }
        internal bool Reserved(StationComponent station)
        {
            if(Blocks!=null && Blocks.Reserved(station)) return true;
            return station!=null && HasClaims && receipts.Any(r=>OnPlanet(station,r.Planet) &&
                (r.Station==station.id || r.Entity==station.entityId || r.Gid>0 && r.Gid==station.gid));
        }
        internal bool Committed(int item)
        {
            return HasClaims && receipts.Any(r=>Array.IndexOf(r.Items,item)>=0);
        }
        internal void Write(System.IO.BinaryWriter writer)
        {
            writer.Write(receipts.Count);
            foreach (var p in receipts)
            {
                writer.Write(p.Planet); writer.Write(p.Station); writer.Write(p.Entity); writer.Write(p.Gid);
                writer.Write(p.Items.Length);
                foreach (int item in p.Items) writer.Write(item);
            }
        }
        internal void Read(System.IO.BinaryReader reader)
        {
            int n=reader.ReadInt32();
            if (n<1 || n>64 || HasClaims) throw new System.IO.InvalidDataException("Invalid local station count");
            for (int i=0;i<n;i++)
            {
                var p=new Exclusion { Planet=reader.ReadInt32(),Station=reader.ReadInt32(),
                    Entity=reader.ReadInt32(),Gid=reader.ReadInt32() };
                int size=reader.ReadInt32();
                if (size<1 || size>(p.Gid==0 ? 4 : 5) || p.Planet<=0 || p.Station<=0 || p.Entity<=0 || p.Gid<0 ||
                    receipts.Any(q=>q.Planet!=p.Planet || q.Station==p.Station || q.Entity==p.Entity ||
                        p.Gid>0 && p.Gid==q.Gid)) throw new System.IO.InvalidDataException("Invalid local station identity");
                p.Items=new int[size];
                for (int j=0;j<size;j++)
                {
                    int item=reader.ReadInt32();
                    if (item<=0 || p.Items.Contains(item)) throw new System.IO.InvalidDataException("Invalid local item");
                    p.Items[j]=item;
                }
                receipts.Add(p);
            }
            revoked=true;
        }

        // Only the buying end owns drones. Keep the ship fleet, filters and
        // belts of an established import intact. Recheck the paid generation
        // and exact storage settings independently of one-off Supply slots.
        private sealed class ImportPin
        {
            internal StationComponent Hub;
            internal int Item,Index,Maximum,Ships;
            internal long Generation;
            internal SlotData[] Ports;
        }
        private readonly Dictionary<int,ImportPin> imports=new Dictionary<int,ImportPin>();
        private ImportPin enabling;
        internal static bool LocalCandidate(StationStore slot,int item,int ships,int cargo)
        {
            return (item==1003 || item==1004 || item==1120 || item==1121) && ships>0 && cargo>0 &&
                slot.itemId==item && slot.keepMode==0 && slot.remoteLogic==ELogisticStorage.Demand &&
                slot.localLogic==ELogisticStorage.None && slot.remoteOrder==0 && slot.localOrder==0 &&
                slot.max>=cargo && slot.count>=Math.Max(cargo,slot.max*3/4);
        }
        private bool MatchesImport(ImportPin p)
        {
            var h=p.Hub;
            if (p.Generation<=0 || h==null || factory==null || factory.planet==null ||
                !owner.Owns(factory.planet,h) || FactoryStock.Generation(factory,h.entityId)!=p.Generation ||
                h.storage==null || p.Index<0 || p.Index>=h.storage.Length || h.slots==null ||
                h.slots.Length!=p.Ports.Length || h.idleShipCount+h.workShipCount!=p.Ships ||
                h.workDroneCount+h.idleDroneCount!=0 || h.droneAutoReplenish ||
                StationFeed.HasActive(h,p.Item)) return false;
            var s=h.storage[p.Index];
            if (s.itemId!=p.Item || s.max!=p.Maximum || s.keepMode!=0 ||
                s.remoteLogic!=ELogisticStorage.Demand) return false;
            for (int i=0;i<p.Ports.Length;i++)
            {
                var a=p.Ports[i]; var b=h.slots[i];
                if (a.beltId!=b.beltId || a.dir!=b.dir || a.storageIdx!=b.storageIdx) return false;
            }
            return true;
        }
        internal bool LocalImport(StationComponent hub,int item)
        {
            ImportPin p;
            return !revoked && imports.TryGetValue(item,out p) && p.Hub==hub && MatchesImport(p) &&
                hub.storage[p.Index].localLogic==ELogisticStorage.Supply;
        }
        // One additional consumer shares the already solved ship allocation
        // with every existing belt. All shares together equal the old total.
        internal static double BeltShare(double flow,int belts)
        {
            return belts>0 && flow>0 && !double.IsInfinity(flow) ? flow*belts/(belts+1d) : 0;
        }
        internal static int Outputs(StationComponent h,int item)
        {
            return h.slots.Count(p=>p.beltId>0 && p.dir==IODir.Output && p.storageIdx>0 &&
                p.storageIdx<=h.storage.Length && h.storage[p.storageIdx-1].itemId==item);
        }
        private double Imported(ImportPin p,Func<StationComponent,int,int,int,double> physical)
        {
            var h=p.Hub;
            if (!LocalImport(h,p.Item) || !Serviced(factory,h)) return 0;
            int n=0;
            double credited=0;
            for (int i=0;i<h.slots.Length;i++)
            {
                var slot=h.slots[i];
                if (slot.dir!=IODir.Output || slot.beltId<=0 || slot.storageIdx!=p.Index+1) continue;
                credited+=physical(h,p.Item,i,slot.beltId);
                n++;
            }
            return n>0 ? credited/n : 0;
        }
        private bool ImportSlots(StationComponent h)
        {
            foreach (var s in h.storage)
                if ((s.localLogic!=ELogisticStorage.None || s.localOrder!=0) && !LocalImport(h,s.itemId)) return false;
            return true;
        }
        private ImportPin FindImport(int item)
        {
            if (imports.ContainsKey(item) || pads.Any(q=>q.Supply && q.Lines.ContainsKey(item))) return null;
            foreach (var h in owner.Standing(factory.planet,item).OrderByDescending(s=>s.gid))
            {
                int ships=h.idleShipCount+h.workShipCount;
                int k=Array.FindIndex(h.storage,s=>LocalCandidate(s,item,ships,GameMain.history.logisticDroneCarries));
                if (k<0 || !Serviced(factory,h) || h.storage.Any(s=>s.itemId>0 && StationFeed.HasActive(h,s.itemId))) continue;
                var candidate=new ImportPin { Hub=h,Index=k,Item=item,Maximum=h.storage[k].max,Ships=ships,
                    Generation=FactoryStock.Generation(factory,h.entityId),Ports=(SlotData[])h.slots.Clone() };
                if (MatchesImport(candidate)) return candidate;
            }
            return null;
        }
        private bool OpenImport(int item)
        {
            if (imports.ContainsKey(item) || receipts.Count>=64) return false;
            enabling=FindImport(item);
            return enabling!=null;
        }
        private void CommissionImport()
        {
            var p=enabling; var h=p.Hub;
            if (!MatchesImport(p) || !LocalCandidate(h.storage[p.Index],p.Item,p.Ships,GameMain.history.logisticDroneCarries))
            { Finish(); return; }
            var e=factory.entityPool[h.entityId];
            if (!Within(e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),
                Math.Min(22,worker.mecha.buildArea-2))) return;
            if (!Isolated() || !owner.ScalingSupply || !Serviced(factory,h)) { Finish(); return; }
            var before=h.storage[p.Index];
            factory.transport.SetStationStorage(h.id,p.Index,p.Item,p.Maximum,ELogisticStorage.Supply,
                ELogisticStorage.Demand,worker);
            var guard=receipts.FirstOrDefault(r=>r.Gid==h.gid);
            if (guard==null)
            {
                guard=new Exclusion { Planet=h.planetId,Station=h.id,Entity=h.entityId,Gid=h.gid,Items=new int[0] };
                receipts.Add(guard);
            }
            guard.Items=guard.Items.Concat(new[]{p.Item}).ToArray();
            imports.Add(p.Item,p);
            FactoryStock.Changed(factory);
            var after=h.storage[p.Index];
            if (before.count!=after.count || before.inc!=after.inc || !LocalImport(h,p.Item) || !Isolated())
            { Revoke(); Finish(); return; }
            Note("import gid="+h.gid+" item="+p.Item+" held="+after.count+" ships="+p.Ships+" station="+h.id);
            Finish();
        }
        private sealed class Pad
        {
            internal StationComponent Hub;
            internal Exclusion Pin;
            internal long Paid, Charge;
            internal int Consumer, Fleet, Configured;
            internal Array Drones, Orders;
            internal int[] Limits;
            internal SlotData[] Sockets;
            internal bool Supply;
            internal Use Role;
            internal int Reader;
            internal long ReaderGeneration;
            internal long NextModule;
            internal readonly Dictionary<int,long> Machines=new Dictionary<int,long>();
            internal readonly Dictionary<int,Line> Lines=new Dictionary<int,Line>();
        }

        private sealed class Line
        {
            internal int Item,Index,Port=-1,Head,Entity;
            internal long Generation;
            internal int LastStock,Loaded,Returning;
            internal long Received,Consumed,Trips,Since,Last,PreviousTick;
            internal int Starts,Returns;
            internal long StartUnits,StartDraw;
            internal double Rate;
            internal bool Tried;
            internal readonly List<Line> Branches=new List<Line>();
            internal long Retry;
        }

        private readonly List<Pad> pads=new List<Pad>();
        private PlanetFactory factory;
        private Player worker;
        private bool revoked,checkedStart;
        private RemoteIndustry owner;
        private static void Note(string message)
        {
            Debug.Log("DSP Layout Planner site search: planetary tick="+GameMain.gameTick+" "+message);
        }
        internal static bool Vacant(PlanetFactory home)
        {
            // An unallocated pool can have a zero cursor. Check live records
            // directly, including ghosts before the first construction receipt.
            if (home==null || home.entityPool==null || home.entityCursor>home.entityPool.Length ||
                home.prebuildCursor>1 && (home.prebuildPool==null || home.prebuildCursor>home.prebuildPool.Length))
                return false;
            for (int i=1;i<home.entityCursor;i++) if (home.entityPool[i].id==i) return false;
            return !PendingSite(home);
        }
        internal BlockRecord PendingRecord;
        // The rows and the workshop, while the tower that fed them is gone.
        private BlockRecord parked;
        internal BlockRecord Snapshot(RemoteIndustry industry,int planet)
        {
            if(PendingRecord!=null) return PendingRecord;
            if(!checkedStart || factory==null || factory.planet==null || factory.planet.id!=planet || owner!=industry) return null;
            var controller=industry.Campaign==null ? null : industry.Campaign.Controller;
            var r=new BlockRecord { Key="blocks2",I=new[]{planet,checkedStart ? 1 : 0,revoked ? 1 : 0},
                D=new[]{industry.GreenReceipt} };
            if(controller!=null) r.Section("bench",controller.SaveBench);
            if(Blocks!=null) Blocks.SaveBlocks(r.Add("blocks"));
            else if(parked!=null)
                foreach(var key in new[]{"blocks","bench","study"})
                    if(r.Get(key)==null && parked.Get(key)!=null) r.Children.Add(parked.Get(key));
            r.Section("claims",industry.SaveClaims);
            r.Section("marks",a=>FactoryStock.SavePaid(factory,a));
            r.Section("depot",a=>SurfaceSupply.SharedDepot.SaveBanks(factory,a));
            r.Section("wind",a=>industry.Wind.SaveWind(factory,a));
            if(Blocks!=null || r.Get("bench")!=null) r.Section("flights",a=>ConstructionRecovery.SaveFlights(factory.gameData,a));
            return r;
        }
        internal static void PendingBooks(PlanetFactory f,BlockRecord root,System.Diagnostics.Stopwatch elapsed)
        {
            if(f==null || f.planet==null) return;
            var b=root.Get("blocks");
            var rows=b==null ? new BlockRecord[0] : b.All("line").ToArray();
            var layouts=rows.Select(l=>l.Get("layout")).Where(a=>a!=null).ToArray();
            int slots=b==null ? 0 : b.All("station").Concat(new[]{b}).Sum(s=>s.Get("private")==null ? 0 : s.Get("private").I.Length);
            Note("books load rows="+rows.Length+" parts="+layouts.Sum(a=>a.I.Count(id=>id!=-1))+
                " owned="+FactoryStock.OwnedCount(f)+" gaps="+layouts.Sum(a=>a.I.Count(id=>id==0 || id<-1))+
                ConstructionRecovery.BookJobs(f.gameData,f.planet.id)+" slotsPrivate="+slots+" ms="+elapsed.ElapsedMilliseconds);
        }
        internal void Restore(Player actor,PlanetFactory home,RemoteIndustry industry,DysonResearch controller)
        {
            var r=PendingRecord;
            if(r==null) return;
            PendingRecord=null;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if(home==null || home.planet==null || actor==null || r.I[0]!=home.planet.id || actor.factory!=home) return;
                try { FactoryStock.LoadPaid(home,r); }
                catch(Exception ex) { BlockRecord.Drop("marks "+ex.Message); }
                if(r.I[1]==0)
                {
                    PendingBooks(home,r,elapsed);
                    return;
                }
                factory=home; owner=industry; worker=actor; parked=null;
                checkedStart=true; revoked=r.I[2]!=0 || HasClaims;
                if(r.D.Length!=0) owner.GreenReceipt=r.D[0];
                try { SurfaceSupply.SharedDepot.LoadBanks(home,r); }
                catch(Exception ex) { BlockRecord.Drop("depot "+ex.Message); }
                try { industry.Wind.LoadWind(home,r.Get("windSite")); }
                catch(Exception ex) { BlockRecord.Drop("wind "+ex.Message); }
                try { industry.LoadClaims(r); }
                catch(Exception ex) { BlockRecord.Drop("claims "+ex.Message); }
                try { ConstructionRecovery.LoadFlights(home.gameData,r.Get("flights")); }
                catch(Exception ex) { BlockRecord.Drop("flights "+ex.Message); }
                if(r.Get("blocks")!=null) try
                {
                    var blocks=r.Get("blocks");
                    foreach(var lost in r.Children.Where(c=>c.Key=="formerPart" || c.Key=="removedPart"))
                        blocks.Add("formerPart",lost.I);
                    Blocks=BlockWorks.RestoreBlocks(this,blocks);
                    if(Blocks==null) { parked=r; Note("rows wait for an import tower"); }
                }
                catch(Exception ex) { Blocks=null; BlockRecord.Drop("rows "+ex.Message); }
                try { controller.LoadBench(r,Blocks); }
                catch(Exception ex) { BlockRecord.Drop("bench state "+ex.Message); }
                Note("restored blocks="+(Blocks!=null)+" lanes closed="+revoked);
                if(Blocks!=null) Blocks.LoadReport(elapsed);
                else PendingBooks(home,r,elapsed);
            }
            catch(Exception ex) { BlockRecord.Drop("bind "+ex); }
        }
        internal bool DeferredWork
        {
            get
            {
                if(PendingRecord==null) return false;
                return PendingRecord.Children.Any(c=>(c.Key=="blocks" && c.Get("work")!=null &&
                    (c.Get("work").Get("job")!=null || c.Get("imports")!=null && c.Get("imports").Get("orbit")!=null &&
                    c.Get("imports").Get("orbit").Get("charge")!=null)) || c.Key=="bench" && c.Get("job")!=null);
            }
        }
        internal void ObserveHome(Player actor,PlanetFactory home,RemoteIndustry industry)
        {
            if (!AutomationActor.IsCompanion || actor!=AutomationActor.Current || home==null) return;
            if (!checkedStart || actor!=worker || factory!=home || owner!=industry)
            {
                // The player lives here too. Only the older drone lanes need
                // a planet without other towers. The rows share theirs.
                if(!checkedStart) revoked|=!Vacant(home) || HasClaims;
                checkedStart=true;
                if(factory!=home || owner!=industry) { Blocks=null; parked=null; }
                factory=home; worker=actor; owner=industry;
            }
            ObserveMines(home,GameMain.gameTick);
            if(Blocks!=null)
            {
                if(Blocks.Safe()) { hubLost=0; Blocks.Sample(); return; }
                if(!Blocks.Orphaned) return;
                if(hubLost==0) hubLost=GameMain.gameTick;
                if(GameMain.gameTick-hubLost<600) return;
                // The player took the import tower down. Restart the order
                // from its record, with another tower as soon as one stands.
                hubLost=0;
                Note("import tower gone");
                throw new ProductionSiteUnavailable("광석 수입 기지가 없어져서 다시 준비합니다.");
            }
            if(parked!=null && Usable() && ImportTower()!=null)
                throw new ProductionSiteUnavailable("새 광석 수입 기지에 공장을 다시 연결합니다.");
            if(GameMain.gameTick%30==0) OpenBlocks();
            if (!HasClaims || !Enabled(GameMain.history) || !AutomationActor.Away) return;
            if (!Isolated())
            {
                // A separate remote order registers its new ILS on completion.
                // Issue no work, observe no cargo and grant no rate in between.
                // An edited claim or any foreign order revokes the network.
                if (Busy || !BlankTransition()) { Revoke(); if(Busy) Finish(); }
                return;
            }
            long now=GameMain.gameTick;
            WatchMills(now);
            foreach (var pad in pads)
            {
                if (pad.Supply || pad.Fleet==0) continue;
                foreach (var flow in pad.Lines.Values) Observe(pad,flow,now);
            }
        }
        private long hubLost;
        internal BlockWorks Blocks;
        internal sealed partial class BlockWorks
        {
            private readonly PlanetaryFreight parent;
            private readonly PlanetFactory f;
            private readonly Player actor;
            private readonly StationComponent hub;
            private readonly List<StationComponent> owned=new List<StationComponent>();
            private sealed class TowerMark
            {
                internal int Id,Entity,Gid,Proto;
                internal bool WasLanding;
                internal HashSet<int> Private=new HashSet<int>();
                internal long Serial;
                internal Vector3 Position;
            }
            private readonly Dictionary<StationComponent,TowerMark> towers=new Dictionary<StationComponent,TowerMark>();
            private readonly Dictionary<int,StationComponent> byStation=new Dictionary<int,StationComponent>();
            private readonly Dictionary<int,StationComponent> byEntity=new Dictionary<int,StationComponent>();
            private readonly HashSet<StationComponent> lost=new HashSet<StationComponent>();
            private long checkTowers;
            private static bool ChangedSlot(StationComponent h,int[] prior,int offset,int step)
            {
                if(prior==null || h.storage==null) return false;
                for(int i=0;i<h.storage.Length && offset+i*step<prior.Length;i++)
                    if(prior[offset+i*step]!=h.storage[i].itemId) return true;
                return false;
            }
            private readonly HashSet<int> privateHubSlots=new HashSet<int>();
            private bool PrivateSlot(StationComponent h,int i)
            {
                TowerMark m;
                int[] prior;
                return i>=0 && h!=null && h.storage!=null && i<h.storage.Length && towers.TryGetValue(h,out m) &&
                    (m.Private.Contains(i) || settings.TryGetValue(h,out prior) && 7+i*5<prior.Length &&
                    prior[7+i*5]!=h.storage[i].itemId);
            }
            internal bool PrivateItem(StationComponent h,int item)
            {
                if(h==null || h.storage==null) return false;
                for(int i=0;i<h.storage.Length;i++)
                    if(h.storage[i].itemId==item && PrivateSlot(h,i)) return true;
                return false;
            }
            private void YieldSlot(StationComponent h,int[] prior,int offset,int step)
            {
                TowerMark m;
                if(!towers.TryGetValue(h,out m)) return;
                bool takeover=false,sharedSlot=false;
                for(int i=0;i<h.storage.Length && offset+i*step<prior.Length;i++)
                {
                    int old=prior[offset+i*step];
                    if(h.storage[i].itemId==old) continue;
                    if(h.isStellar && !m.Private.Contains(i) && (step==2 || offset+i*step+3<prior.Length &&
                        prior[offset+i*step+3]==(int)ELogisticStorage.Demand)) imports.Replaced(old);
                    if(old!=0 && !m.Private.Contains(i)) takeover=true;
                    if(old==0 && h.storage[i].itemId>0) sharedSlot=true;
                    m.Private.Add(i);
                    Log("player slot id="+m.Id+" slot="+i+" prior="+old+" item="+h.storage[i].itemId+" takeover="+takeover);
                }
                if(!takeover && sharedSlot) CompanionNews.Tell("slot.shared",place:m.Proto);
                if(!takeover) { RememberSettings(h); return; }
                if(h!=hub) DropTower(h,m);
                else
                {
                    if(dock==h && Running) End("slot changed");
                    RememberTowerLoss(m);
                    ForgetProduction(h,m.Id);
                    RememberSettings(h);
                }
                CompanionNews.Tell("slot.taken",place:m.Proto);
            }
            private bool Standing(StationComponent h)
            {
                TowerMark m;
                return h!=null && towers.TryGetValue(h,out m) && !lost.Contains(h) && h.storage!=null && h.slots!=null &&
                    h.id==m.Id && h.entityId==m.Entity && h.gid==m.Gid && m.Serial>0 &&
                    FactoryStock.Generation(f,m.Entity)==m.Serial && f.entityPool[m.Entity].pos.Equals(m.Position);
            }
            private long towerLook=-1;
            private void CheckTowers(bool saving)
            {
                // A lost tower gives up its storage at once, sometimes without any
                // signal. Drop it before the rest of this tick reads from it.
                if(towerLook!=GameMain.gameTick)
                {
                    towerLook=GameMain.gameTick;
                    foreach(var p in towers)
                        if(p.Key.id!=p.Value.Id || p.Key.storage==null || p.Key.slots==null) lost.Add(p.Key);
                }
                if(saving || GameMain.gameTick>=checkTowers)
                {
                    checkTowers=GameMain.gameTick+60;
                    foreach(var h in towers.Keys.ToArray())
                    {
                        if(!Standing(h)) lost.Add(h);
                        else if(ChangedSlot(h,settings[h],7,5)) YieldSlot(h,settings[h],7,5);
                    }
                }
                if(lost.Count==0) return;
                foreach(var h in lost.ToArray())
                {
                    lost.Remove(h);
                    TowerMark m;
                    if(towers.TryGetValue(h,out m)) DropTower(h,m);
                }
            }
            private void RememberTowerLoss(TowerMark m)
            {
                foreach(var group in lines.Where(x=>x.I[0]==m.Id).GroupBy(x=>x.S[0]))
                    RememberLoss(group.First(),m.Position,m.Proto);
            }
            private void RememberLandingLoss(Vector3 point,int proto)
            {
                var line=new BlockRecord { S=new[]{"Landing"} };
                line.Add("feeds");
                RememberLoss(line,point,proto);
                var loss=losses[losses.Count-1];
                loss.Add("radius").D=new double[]{900};
                Log("landing cleared radius=30 at="+point);
            }
            private void DropTower(StationComponent h,TowerMark m,bool removed=true)
            {
                if(removed)
                {
                    RememberTowerLoss(m);
                    if(h!=hub && m.Gid>0 && PlayerStock.Grown(f) && (m.WasLanding || imports.IsLanding(h)))
                        RememberLandingLoss(m.Position,m.Proto);
                    if(lostTowerIds.Remove(m.Entity))
                    foreach(var line in lines.Where(l=>l.I[0]==m.Id))
                    {
                        var a=line.Get("layout");
                        if(a==null || m.Private.Count>0) continue;
                        int total=a.I.Count(id=>id!=-1),taken=a.All("taken").Count(t=>GameMain.gameTick-t.T[0]<=7200);
                        if(taken*3>=total)
                        {
                            Log("repair yield mass row="+line.S[0]+" missing="+taken+" of="+total);
                            if(total>taken) CompanionNews.Tell("ground.given",count:total-taken);
                        }
                        QueueRemoval(line.S[0],a.I,GameMain.gameTick+(taken*3>total*2 ? 0 : 36000),0,total,taken);
                    }
                }
                if(Running && (h==hub || h==dock || name=="ImportShips" || orePlan!=null || coatPlan!=null ||
                    windPlan!=null || phase=="limit" && (h==heater || h==valve || h==lean) ||
                    conversion!=null && (conversion.Feed==h || conversion.Buyer==h) ||
                    job!=null && job.UsesTower(h) || m.Gid>0 && (phase=="fleet" || phase=="gas inlet")))
                    End("tower removed");
                towers.Remove(h); byEntity.Remove(m.Entity); byStation.Remove(m.Id);
                owned.Remove(h); crews.Remove(h); valveLocks.Remove(h); crewStops.RemoveAll(x=>x==h);
                settings.Remove(h); heldBuyers.Remove(h); minerRetry.Remove(h);
                if(m.Gid>0) imports.ForgetLanding(m.Gid);
                foreach(var k in retryPads.Where(p=>p.Value==h).Select(p=>p.Key).ToArray()) retryPads.Remove(k);
                foreach(var pair in launchInlets) if(pair.Key==h) inletLocks.Remove(pair);
                launchInlets.RemoveAll(p=>p.Key==h);
                fusionRows.Remove(h); oreLanes.RemoveAll(l=>l.Pad==h);
                List<int> ids;
                if(hardware.TryGetValue(m.Id,out ids))
                {
                    foreach(int id in ids) { laneIds.Remove(id); marks.Remove(id); partLines.Remove(id); }
                    paidMiners.RemoveAll(p=>ids.Contains(p.Entity));
                    hardware.Remove(m.Id);
                }
                if(h==kits) kits=null;
                if(h==depot) depot=null;
                if(h==importBank) importBank=null;
                if(h==colliderBank) colliderBank=null;
                if(h==tubeBank) tubeBank=null;
                if(h==heater) { heater=null; trimmed=false; }
                if(h==valve) valve=null;
                if(h==yellow) yellow=null;
                if(h==processors) processors=null;
                if(h==lean) lean=null;
                if(h==measuredPad) measuredPad=null;
                if(h==hub) hubReady=false;
                foreach(var receipt in lines.Where(x=>x.I[0]==m.Id && x.Get("tail")!=null))
                {
                    if(receipt.Get("tail").I.Length>0) tapped.Remove(receipt.Get("tail").I[0]);
                    PlayerStock.Release(f,receipt,removed);
                }
                ForgetProduction(h,m.Id);
                Log((removed ? "tower removed id=" : "tower released id=")+m.Id);
            }
            private void ForgetProduction(StationComponent h,int station)
            {
                foreach(var t in sprayRows.Where(x=>x.Buyer==h || x.Feed==h).ToArray())
                {
                    if(t.Started) used.Accumulate(1143,-SprayLoad(t));
                    int item=t.Recipe.Results[0];
                    made.Accumulate(item,-t.Bonus); extraOutput.Accumulate(item,-t.Bonus);
                    Flow buyer;
                    if(flows.TryGetValue(t.Buyer,out buyer)) buyer.Rated.Accumulate(item,-t.Bonus);
                    sprayRows.Remove(t);
                }
                flows.Remove(h);
                foreach(var line in lines.Where(l=>l.I[0]==station).ToArray())
                {
                    lines.Remove(line);
                    if(!suspended.Remove(line)) AdjustLine(line,-1);
                }
                halted.Clear(); blockedRates.Clear(); blockedSource.Clear(); hungry.Clear();
            }
            private void AdjustLine(BlockRecord line,int sign)
            {
                var totals=new[]{made,used,tappedRate};
                int n=0;
                foreach(string key in new[]{"made","used","tap"})
                {
                    var delta=line.Get(key);
                    for(int i=0;i<delta.I.Length;i++) totals[n].Accumulate(delta.I[i],sign*delta.D[i]);
                    n++;
                }
                string kind=line.S[0];
                if(line.D.Length==2) { recycled+=sign*line.D[0]; mixedOil+=sign*line.D[1]; }
                if(kind=="Ore1005") stoneMines=Math.Max(0,stoneMines+sign);
                if(line.I[2]!=0)
                {
                    if(sign>0) installed.Add(kind);
                    else if(!lines.Any(l=>!suspended.ContainsKey(l) && l.S[0]==kind && l.I[2]!=0)) { installed.Remove(kind); quantumPaid.Remove(kind); }
                }
                foreach(int item in line.Get("feeds").I.Concat(kind=="Kits" ? new[]{Planetary} : new int[0]))
                    if(sign>0) AddFeed(item);
                    else if(!lines.Any(l=>!suspended.ContainsKey(l) && l.Get("feeds").I.Contains(item))) { feeds.Remove(item); addedAt.Remove(item); }
                HasReader=installed.Contains("Study"); carbon=installed.Contains("Carbon");
                refined=installed.Contains("Refine") || installed.Contains("Reform"); secondOil=installed.Contains("RefineMore");
            }
            private AutoBuilder job;
            private SurfaceWalk route;
            private BuildPreview[] parts;
            private Vector3 stand;
            private StationComponent dock;
            private int[] items;
            private int link;
            private string name,phase;
            private long clockStart,jobStamp,next;
            // Assigning start begins a job. A pause changes only its elapsed time.
            private long start
            {
                get { return clockStart; }
                set { clockStart=jobStamp=value; }
            }
            private int failures;
            private readonly HashSet<int> feeds=new HashSet<int>();
            private readonly List<Vector3> bad=new List<Vector3>();
            internal bool Running { get { return name!=null; } }
            // Taking down a part also needs the body until its own walk ends.
            internal bool Walking { get { return retireWalk!=null || removalWalk!=null || stowCause!=null || returnManifest; } }
            internal bool Repairing { get { return phase=="repair"; } }
            internal int RowRetries;
            internal string Status
            {
                get
                {
                    if(stowing!=null) return "가방 정리 중 · "+LayoutPlanner.ItemName(stowItem)+" 보관";
                    if(suspended.Count==0 && (!Running || name=="Need") && imports.ImportStatus!=null) return imports.ImportStatus;
                    if((!Running || name=="Need") && idleReason!=null && idleSince>0 &&
                        GameMain.gameTick-idleSince>18000 && PlayerStock.Grown(f)) return idleReason+RetryText();
                    if(name=="Need") return project!=null ? "발전소 자재 확인 중" : "연구 재료 확인 중";
                    if(exportPlan!=null) return "공급 벨트 경로 탐색 중";
                    if(Repairing) return "빠진 설비 복구 중";
                    if(!Running && suspended.Count>0) return "빠진 설비 복구 대기 중";
                    BlockRecord hold=null;
                    for(int i=losses.Count-1;i>=0;i--)
                        if(losses[i].I[0]>=2 && GameMain.gameTick-losses[i].T[0]<216000) { hold=losses[i]; break; }
                    if(hold!=null) return (hold.I[1]>0 ? LayoutPlanner.ItemName(hold.I[1]) : "설비")+
                        " 부족 · 생산 라인 건설까지 "+((216000+hold.T[0]-GameMain.gameTick+3599)/3600)+"분";
                    if(name=="공동 자재") return (items!=null && items.Length>0 ? LayoutPlanner.ItemName(items[0]) : "자재")+" "+phase+" 중";
                    return "Blocks "+name+" "+phase+" "+(job==null ? "" : job.Status);
                }
            }
            internal static void Log(string message)
            {
                Debug.Log("DSP Layout Planner site search: blocks tick="+GameMain.gameTick+" "+message);
            }
            internal BlockWorks(PlanetaryFreight p,StationComponent h)
            {
                parent=p; f=p.factory; actor=p.worker; hub=h;
                PublishGuns();
                imports=new ImportScale(this);
                for(int i=1;i<f.entityCursor;i++)
                {
                    var e=f.entityPool[i];
                    if(e.id!=i || e.storageId==0 && e.assemblerId==0) continue;
                    long generation=FactoryStock.Generation(f,i);
                    if(generation>0) early[i]=generation;
                }
                FactoryStock.WatchRows(f,this);
                RememberSettings(hub);
                Log("begin hub="+h.id+" slots="+string.Join(",",h.storage.Select(s=>s.itemId+"/"+s.count+"/"+s.max))+
                    " ports="+string.Join(",",h.slots.Select(s=>s.storageIdx+"/"+s.beltId)));
                lowRed=MallStock.In(f).Where(x=>x.Item==6002 && x.Find(f)!=null)
                    .Sum(x=>FactoryStock.Generation(f,x.Entity)>0 ? (long)x.Find(f).GetItemCount(6002) : x.PickupCount(f))<5000;
                CheckTable();
            }
            // Kept in the record for older saves.
            private long unknownSince=-1;
            private Vector3 unknownPosition;
            internal bool Revoked
            {
                get { return f.planet.factory!=f || RemoteIndustry.Current!=parent.owner ||
                    f.transport==null || f.transport.stationPool==null || !Standing(hub) || !parent.owner.Owns(f.planet,hub); }
            }
            // Nothing but the import tower is missing.
            internal bool Orphaned
            {
                get { return f.planet.factory==f && RemoteIndustry.Current==parent.owner && f.transport!=null &&
                    f.transport.stationPool!=null && (actor!=parent.worker || !Standing(hub) || !parent.owner.Owns(f.planet,hub)); }
            }

            // Called only before the first tick of a fresh kit buyer.
            internal bool WaitForMall(int item,int goal)
            {
                if(phase!="kit" || row==null || Available(item)+RemovalBanks(item)>=goal) return false;
                cooldown[name]=GameMain.gameTick+4200;
                End("waiting for mall "+item);
                return true;
            }

            // The player's towers share the planet and its drones. They are
            // not ours to change, and no reason to stop.
            internal bool Safe()
            {
                if(f==null || f.planet==null || actor==null || f.transport==null || f.transport.stationPool==null) return false;
                CheckTowers(false);
                return !Revoked && actor==AutomationActor.Current && AutomationActor.IsCompanion && actor.factory==f;
            }
            internal StationComponent RefillSource(int id,int units)
            {
                if(!HasReader || !feeds.Contains(6005) || !Safe() || units<=0 || DryInput(id)) return null;
                double reserve=Math.Max(3*units,units+2*studyNeed.At(id));
                return owned.Where(h=>h!=importBank && h!=colliderBank && !heldBuyers.Contains(h) &&
                    h.storage!=null && f.transport.GetStationComponent(h.id)==h && !PrivateItem(h,id) &&
                    h.storage.Any(s=>s.itemId==id && s.localLogic==ELogisticStorage.Supply &&
                        RemoteOreStation.Unreserved(s)>=reserve))
                    .OrderBy(h=>(actor.position-f.entityPool[h.entityId].pos).sqrMagnitude).FirstOrDefault();
            }

            internal bool BuyingKit
            {
                get { return HasReader && (phase=="kit" || phase=="lifeline kit" || phase=="manifest" || phase=="orbit" || phase=="fleet"); }
            }

            // Only the authorised buyer can use a demand bank. Incoming
            // shipments never count, even when choosing between two stops.
            private int ForKit(StationComponent h,int slot)
            {
                bool row;
                return KitPrice(h,slot,out row);
            }
            private int KitPrice(StationComponent h,int slot,out bool row)
            {
                row=false;
                var s=h.storage[slot];
                BlockRecord pending;
                if(removalStores.TryGetValue(h.entityId,out pending))
                    return s.itemId>0 && RemovalTower(h,pending) ? RemoteOreStation.Unreserved(s) : 0;
                if(s.itemId<=0 || PrivateSlot(h,slot) || s.itemId==1303 && heldBuyers.Contains(h)) return 0;
                if(s.localLogic==ELogisticStorage.Demand && h!=depot &&
                    !(ImportAccess && h==importBank || ColliderAccess && h==colliderBank ||
                      name=="GasFleet" && s.itemId==1206 && h==imports.Containers ||
                      (name=="GasFleet" || name=="Fusion") && s.itemId==1107 && h==imports.AlloyBank ||
                      name=="Fusion" && s.itemId==1124 && h==tubeBank))
                {
                    row=true;
                    return RowBank(h,slot);
                }
                return RemoteOreStation.Unreserved(s);
            }
            // In a grown home the rows take every processor and alloy the moment
            // it is made. Ships, mines and their smelters, and an order that has
            // already waited once, may use what our own rows hold, down to a quarter.
            private bool RowBanks(int item)
            {
                return HasReader && (item==1303 || item==1107) && PlayerStock.Grown(f) && name!="GasFleet" && name!="Fusion" &&
                    (imports.QuotingOre || name!=null && (name=="MineFleet" || name=="ImportShips" || name=="Landing" ||
                    name=="Import2" || name=="Import3" || name.StartsWith("Smelt",StringComparison.Ordinal) || postponed.ContainsKey(name)));
            }
            private int RowBank(StationComponent h,int slot)
            {
                var s=h.storage[slot];
                return !RowBanks(s.itemId) || s.localLogic!=ELogisticStorage.Demand || s.max<=0 || !owned.Contains(h) ||
                    h==hub || h==depot || h==importBank || h==colliderBank || h==tubeBank || h==imports.AlloyBank || PrivateSlot(h,slot) ||
                    removalStores.ContainsKey(h.entityId) || f.transport.GetStationComponent(h.id)!=h ? 0 :
                    Math.Max(0,RemoteOreStation.Unreserved(s)-s.max/4);
            }

            // A builder may ask once per shelf and per recipe input. Index only
            // the candidates, in the old tie order. Always price live slots.
            private bool indexStops;
            private Dictionary<int,List<StationComponent>> stops;
            private static readonly List<StationComponent> NoStops=new List<StationComponent>();
            private List<StationComponent> Stops(int item)
            {
                bool pending=removalStores.Count!=0;
                if(!pending && (!indexStops || owned.Count<16)) return owned;
                if(stops==null || pending && stopsAt!=GameMain.gameTick)
                {
                    stopsAt=GameMain.gameTick;
                    stops=new Dictionary<int,List<StationComponent>>();
                    foreach(var h in pending ? owned.Concat(ReleasedTowers()) : owned)
                    {
                        if(h==null || h.storage==null) continue;
                        foreach(var s in h.storage)
                        {
                            List<StationComponent> group;
                            if(!stops.TryGetValue(s.itemId,out group)) stops[s.itemId]=group=new List<StationComponent>();
                            if(group.Count==0 || group[group.Count-1]!=h) group.Add(h);
                        }
                    }
                }
                List<StationComponent> found;
                return stops.TryGetValue(item,out found) ? found : NoStops;
            }
            internal StationComponent KitStop(int item,int due,Vector3 from)
            {
                if(!BuyingKit || !Safe()) return null;
                var containers=name=="GasFleet" && item==1206 ? imports.Containers : null;
                if(containers!=null && !removalStores.ContainsKey(containers.entityId) && !PrivateItem(containers,item)) return containers;
                StationComponent best=null,shelf=null;
                int fill=0,held=0;
                float distance=float.MaxValue,way=float.MaxValue;
                var candidates=Stops(item);
                for(int i=0;i<=candidates.Count;i++)
                {
                    var h=i==candidates.Count ? hub : candidates[i];
                    if(h==null || h.storage==null || h.id<=0 || h.id>=f.transport.stationCursor ||
                        h.id>=f.transport.stationPool.Length || f.transport.GetStationComponent(h.id)!=h ||
                        h.entityId<=0 || h.entityId>=f.entityCursor || h.entityId>=f.entityPool.Length ||
                        ParkedStore(h.entityId)) continue;
                    for(int j=0;j<h.storage.Length;j++)
                    {
                        if(h.storage[j].itemId!=item) continue;
                        bool row;
                        int available=Math.Min(due,KitPrice(h,j,out row));
                        if(available<=0) continue;
                        float d=(f.entityPool[h.entityId].pos-from).sqrMagnitude;
                        if(row)
                        {
                            if(available<held || available==held && d>=way) continue;
                            shelf=h; held=available; way=d;
                            continue;
                        }
                        if(available<fill || available==fill && d>=distance) continue;
                        best=h; fill=available; distance=d;
                    }
                }
                // A supplier with a useful lot goes first. The few pieces that every supplier
                // holds between two drones must not send the worker there twenty times.
                return shelf==null || fill>=Math.Min(due,20) || fill>=held ? best : shelf;
            }

            private readonly Queue<KeyValuePair<long,Dictionary<int,int>>> kitHistory=
                new Queue<KeyValuePair<long,Dictionary<int,int>>>();
            private readonly Dictionary<int,int> recent=new Dictionary<int,int>();
            private AutoBuilder quoted;

            // Count accepted bills once, including the raw inputs of crafts.
            // A rejected site survey or a repeat quote is not another order.
            internal void RememberKit(AutoBuilder buyer,Dictionary<int,int> bill,FabricationPlan.Work[] work)
            {
                if(!BuyingKit || buyer!=job || quoted==buyer) return;
                quoted=buyer;
                long now=GameMain.gameTick;
                while(kitHistory.Count>0 && now-kitHistory.Peek().Key>=216000)
                    foreach(var p in kitHistory.Dequeue().Value) recent[p.Key]-=p.Value;
                var demand=new Dictionary<int,int>(bill);
                foreach(var w in work)
                    if(w.Recipe!=null && w.Recipe.Handcraft)
                        for(int i=0;i<w.Recipe.Inputs.Length;i++)
                        {
                            int n,id=w.Recipe.Inputs[i];
                            demand.TryGetValue(id,out n);
                            demand[id]=n+w.Batches*w.Recipe.Counts[i];
                        }
                kitHistory.Enqueue(new KeyValuePair<long,Dictionary<int,int>>(now,demand));
                foreach(var p in demand)
                {
                    int n; recent.TryGetValue(p.Key,out n);
                    recent[p.Key]=n+p.Value;
                }
            }

            internal int Target(int id)
            {
                int count;
                if(!HasReader || !recent.TryGetValue(id,out count) || count<=0) return 0;
                int cap;
                switch(id)
                {
                    case 2001: cap=900; break;
                    case 2011: cap=200; break;
                    case 2012: cap=40; break;
                    case 2103: cap=5; break;
                    case 5001: cap=120; break;
                    case 2201: cap=60; break;
                    case 2301: case 2302: case 2303: cap=24; break;
                    case 2304: case 2308: case 2309: case 2901: cap=12; break;
                    case 1101: cap=300; break;
                    case 1301: case 1202: case 1201: cap=200; break;
                    case 1104: case 1103: case 1106: case 1108: case 1110: case 1123: cap=120; break;
                    case 1303: cap=ProcessorPriority ? 0 : 120; break;
                    case 1206: cap=60; break;
                    default: return 0;
                }
                return Math.Min(count,cap);
            }

            internal int SpareRoom(int id)
            {
                var item=LDB.items.Select(id);
                return Math.Max(0,StudyCargo.ParcelRoom(actor,item)-10*item.StackSize);
            }

            private int Extra(StationComponent h,int slot,int due,int free)
            {
                int id=h.storage[slot].itemId;
                if(id<=0 || free<=due || h==importBank || h==colliderBank || heldBuyers.Contains(h) ||
                    h.storage[slot].localLogic==ELogisticStorage.Demand && h!=depot) return 0;
                int want=Target(id)-RemoteIndustry.Spendable(actor,id)-due;
                if(want<=0) return 0;
                if(id!=Drone && id!=Planetary)
                {
                    if(!feeds.Contains(6005) || DryInput(id) ||
                        free-due<Math.Max(40,2*studyNeed.At(id))) return 0;
                }
                return Math.Min(want,Math.Min((free-due)/3,SpareRoom(id)-due));
            }

            internal int ForgeLot(StationComponent h,int item,int due)
            {
                if(!BuyingKit || !feeds.Contains(6005) || h==null || h.storage==null) return due;
                int slot=Array.FindIndex(h.storage,s=>s.itemId==item);
                if(slot<0) return due;
                return due+Math.Max(0,Extra(h,slot,due,ForKit(h,slot)));
            }

            internal bool LoadKit(StationComponent h,Dictionary<int,int> shopping,bool topUp)
            {
                if(!BuyingKit || !Safe() || h==null || h.storage==null ||
                    h.id<=0 || h.id>=f.transport.stationCursor || h.id>=f.transport.stationPool.Length ||
                    f.transport.GetStationComponent(h.id)!=h || h.entityId<=0 || !GroundNews.Live(f,h.entityId) ||
                    h!=hub && !owned.Contains(h) && !removalStores.ContainsKey(h.entityId)) return false;
                float reach=Math.Min(22,actor.mecha.buildArea-2);
                if(reach<=0 || (actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) return false;
                bool loaded=false;
                // Mandatory items first. Only then may a spare slot be used.
                for(int pass=0;pass<2;pass++)
                {
                    if(pass==1 && (!topUp || !loaded)) break;
                    for(int j=0;j<h.storage.Length;j++)
                    {
                        int id=h.storage[j].itemId;
                        int free=ForKit(h,j),due;
                        if(free<=0) continue;
                        shopping.TryGetValue(id,out due);
                        int take=pass==0 ? Math.Min(due,StudyCargo.ParcelRoom(actor,LDB.items.Select(id))) :
                            Extra(h,j,0,free);
                        if(take<=0) continue;
                        int n=TakeKit(h,id,Math.Min(free,take),j);
                        if(n<=0) continue;
                        loaded=true;
                        Log("pickup "+id+"x"+n+" kit="+name+" extra="+pass);
                    }
                }
                return loaded;
            }

            internal int TakeKit(StationComponent h,int item,int count,int slot)
            {
                if(h==null || h.storage==null || slot<0 || slot>=h.storage.Length || h.storage[slot].itemId!=item) return 0;
                bool row=false;
                if(BuyingKit)
                {
                    count=Math.Min(count,KitPrice(h,slot,out row));
                    if(count<=0) return 0;
                }
                BlockRecord pending;
                if(!removalStores.TryGetValue(h.entityId,out pending))
                {
                    int taken=RemoteOreStation.TakeAvailable(h,actor,item,count,slot);
                    if(row && taken>0) Log("kit row item="+item+" n="+taken+" entity="+h.entityId);
                    return taken;
                }
                if(!BuyingKit || !RemovalTower(h,pending)) return 0;
                float reach=Math.Min(22,actor.mecha.buildArea-2);
                if(reach<=0 || (actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) return 0;
                int n=RemoteOreStation.TakeAvailable(h,actor,item,count,slot);
                if(n>0 && !loggedRemoval)
                {
                    loggedRemoval=true;
                    Log("kit from removed row="+pending.S[0]+" item="+item+" n="+n+" entity="+h.entityId);
                }
                return n;
            }

            // A few left over units in the nearest tower must not hide a full one.
            internal StationComponent BenchStock(int item,int units)
            {
                return BuyingKit && (removalStores.Count>0 || RowBanks(item)) ? KitStop(item,Math.Max(1,units),actor.position) : Stock(item);
            }
            internal StationComponent Stock(int item)
            {
                if(BuyingKit) return KitStop(item,1,actor.position);
                if(!Safe()) return null;
                if(name=="GasFleet" && item==1206 && imports.Containers!=null && !PrivateItem(imports.Containers,item)) return imports.Containers;
                if((name=="GasFleet" || name=="Fusion") && item==1107 && imports.AlloyBank!=null && !PrivateItem(imports.AlloyBank,item))
                    return imports.AlloyBank;
                if(name=="Fusion" && item==1124 && TubeStock()>0 && !PrivateItem(tubeBank,item)) return tubeBank;
                if(item==1303 && ProcessorPriority && name==null) return null;
                if(ColliderAccess && HasStock(colliderBank,item)) return colliderBank;
                if(ImportAccess && HasStock(importBank,item)) return importBank;
                if(HasStock(depot,item)) return depot;
                var candidates=Stops(item);
                for(int i=0;i<=candidates.Count;i++)
                {
                    var h=i==candidates.Count ? hub : candidates[i];
                    if(h==null || h.storage==null || h.id<=0 || h.id>=f.transport.stationCursor || f.transport.GetStationComponent(h.id)!=h ||
                        item==1303 && heldBuyers.Contains(h)) continue;
                    if(removalStores.ContainsKey(h.entityId) || PrivateItem(h,item)) continue;
                    foreach(var s in h.storage)
                        if(s.itemId==item && s.localLogic!=ELogisticStorage.Demand && RemoteOreStation.Unreserved(s)>0) return h;
                }
                return null;
            }
            private bool HasStock(StationComponent h,int item)
            {
                if(h==null || h.storage==null || f.transport.GetStationComponent(h.id)!=h || PrivateItem(h,item)) return false;
                foreach(var s in h.storage)
                    if(s.itemId==item && RemoteOreStation.Unreserved(s)>0) return true;
                return false;
            }
            private bool Near(StationComponent h)
            {
                var e=f.entityPool[h.entityId];
                float reach=Math.Min(22,actor.mecha.buildArea-2);
                if((actor.position-e.pos).sqrMagnitude<=reach*reach) return true;
                route=SurfaceWalk.BeginApproach(actor,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),reach);
                return false;
            }
            internal void FirstPlace(AutoBuilder a)
            {
                if(job==a) Log(name+" first "+phase+" elapsed="+(GameMain.gameTick-start));
            }
            private void Start(AutoBuilder a,string state)
            {
                job=a; phase=state;
                loggedRemoval=false;
                a.Phase=parent.owner.Campaign; a.CommissioningPower=true; a.ExpeditionEquipment=true;
                a.BlockKit=this;
                if(state=="manifest" && TripRods>0) a.FuelTrip=imports.FuelTrip;
                Log(name+" "+state+" elapsed="+(GameMain.gameTick-start));
            }
            internal void Close()
            {
                if(retireWalk!=null) { retireWalk.Dispose(); retireWalk=null; }
                if(removalWalk!=null) { removalWalk.Dispose(); removalWalk=null; }
                StopStow();
                if(Running) End("controller closed");
            }
            internal bool Reserved(StationComponent tower)
            {
                return Standing(tower);
            }
            private void ClearJob()
            {
                if(job!=null) job.Dispose();
                job=null;
            }
            private readonly Dictionary<string,long> plannerHold=new Dictionary<string,long>();
            private readonly Dictionary<string,Queue<long>> smallJobs=new Dictionary<string,Queue<long>>();
            private readonly Queue<string> lastPlans=new Queue<string>();
            private long freezeUntil;
            private bool watchOrder;
            private long lastPaid=-1;
            private bool PausedJob(string key)
            {
                long until;
                return feeds.Contains(6005) && plannerHold.TryGetValue(key,out until) && GameMain.gameTick<until;
            }
            private bool SwitchAllowed(string key)
            {
                return !feeds.Contains(6005) || GameMain.gameTick>=freezeUntil && !PausedJob(key);
            }
            private static bool SurveyReplan(string reason)
            {
                return reason!=null && (reason.StartsWith("need ",StringComparison.Ordinal) ||
                    reason.StartsWith("kit survey",StringComparison.Ordinal));
            }
            private void End(string reason)
            {
                if(reason=="done" && name!=null) refusedKit.Remove(name);
                if(fuelItem>0 && name==fuelRow && (reason=="waiting for parts" || reason=="titanium reserve" ||
                    reason!=null && (reason.StartsWith("failed ",StringComparison.Ordinal) ||
                    reason.StartsWith("setup suspended ",StringComparison.Ordinal))))
                    linkFailures[fuelItem]=Math.Min(2,LinkCount(linkFailures,fuelItem)+1);
                if(project!=null) EndPowerStep(reason);
                else if(name!=null && feeds.Contains(6005) && reason!="power hold" && !SurveyReplan(reason))
                {
                    long now=GameMain.gameTick;
                    bool change=phase=="inlet" || phase=="limit" || phase=="gas inlet" ||
                        phase=="processors visit" || name=="GasFleet" && reason=="opened";
                    if(change) next=now+1;
                    if(lastPaid>=jobStamp || job!=null && job.PaidBlockParts>0 || reason=="returned" || reason=="repair.done")
                        smallJobs.Clear();
                    else if(reason!="controller closed" && reason!="tower removed" && reason!="slot changed" && reason!="bag" &&
                        !((name=="SiloStock" || name=="GunStock") && PlayerStock.Grown(f))) // Paused per item instead.
                    {
                        string key=name=="GasFleet" && change ? "GasInlet" :
                            name.StartsWith("Tap",StringComparison.Ordinal) ? "Tap" : name;
                        Queue<long> times;
                        if(!smallJobs.TryGetValue(key,out times)) smallJobs[key]=times=new Queue<long>();
                        while(times.Count>0 && now-times.Peek()>=216000) times.Dequeue();
                        times.Enqueue(now);
                        if(times.Count>10)
                        {
                            plannerHold[key]=now+216000;
                            Log("planner held by="+key+" count="+times.Count+" until="+plannerHold[key]);
                            times.Clear();
                        }
                    }
                }
                if(reason=="controller closed") imports.CalledHome();
                if((name=="MineFleet" || name=="GasFleet") && reason!="returned" && reason!="opened" &&
                    (reason!="waiting for parts" && reason!="waiting for collector stock" || actor!=null && actor.package!=null &&
                    actor.package.grids!=null && StudyCargo.FreeSlots(actor.package)<8))
                    returnManifest=true;
                imports.Release();
                ClearBlockWork(reason);
            }
            private void ClearBlockWork(string reason)
            {
                planning=null; validPlan=null;
                linkingEnd=null; endPlans=null; provenEnds.Clear();
                signedLayout=null; repairing=null; repairIndices=null; RowRetries=0;
                if(exportPlan!=null) { exportPlan.Dispose(); exportPlan=null; }
                if(orePlan!=null) { orePlan.Dispose(); orePlan=null; }
                if(windPlan!=null) { windPlan.Dispose(); windPlan=null; }
                windQuote=null;
                unpoweredBoxes.Clear();
                recovered=null;
                if(coatPlan!=null) { coatPlan.Dispose(); coatPlan=null; }
                growing=false; surveyedLink=-1; oreReceipts.Clear();
                clearing=null; salvage=null;
                configured=0; supplied=false; resumeSetup=0; setupGeneration=0;
                filtered=false; setupRetries=0; waitUntil=0; waitExpired=buyMissing=false;
                Log(name+" "+reason+" elapsed="+(GameMain.gameTick-start));
                ClearJob();
                if(route!=null) route.Dispose();
                if(conversion!=null && !conversion.Started) SurfacePower.BookSpray(f,conversion.Machines,false);
                sprayMachines=null;
                conversion=null; row=null; route=null; name=phase=null; parts=null; dock=null; link=0; tapping=0; taps=null;
            }
            private sealed class RouteMiss
            {
                internal int Rounds,Boxes;
                internal long CountedAt=-1;
                internal string Pad;
                internal long Retry;
            }
            private readonly Dictionary<int,RouteMiss> noRoute=new Dictionary<int,RouteMiss>();
            private int RouteBoxes(int item)
            {
                return MallStock.In(f).Count(b=>b.Item==item && b.Locker==null && b.Find(f)!=null &&
                    (FactoryStock.Foreign(f,b.Entity) ? PlayerStock.Allowed(f,b.Entity,item) :
                        FactoryStock.Generation(f,b.Entity)>0 && PlayerStock.CanConnect(f,b.Entity,item)));
            }
            private static bool MetalItem(int item)
            {
                return item==1104 || item==1101 || item==1301 || item==1201 || item==1202;
            }
            private void MissedRoute(int item,bool searched)
            {
                RecordMiss(item,searched,true);
            }
            private void RecordMiss(int item,bool searched,bool count)
            {
                if(feeds.Contains(item) || Raw || name==null || !(name.StartsWith("Pad",StringComparison.Ordinal) ||
                    name=="GraphitePad") || PlayerStock.Grown(f)) return;
                // A mixed survey can still find a route at export. Remember a
                // missing box now, but charge only the final failure per item.
                int boxes=RouteBoxes(item);
                if(!count && boxes!=0) return;
                RouteMiss miss;
                if(!noRoute.TryGetValue(item,out miss)) noRoute[item]=miss=new RouteMiss();
                miss.Boxes=boxes;
                if(!count || miss.CountedAt==start) return;
                miss.CountedAt=start;
                Log("no route count item="+item+" n="+(++miss.Rounds)+" cause="+(searched ? "route" : "source")+" boxes="+boxes);
            }
            private long PadRetry(long retry)
            {
                if(items==null || noRoute.Count==0 || PlayerStock.Grown(f)) return retry;
                foreach(int item in items)
                {
                    RouteMiss miss;
                    if(!noRoute.TryGetValue(item,out miss) || miss.CountedAt!=start || miss.Rounds<6 || feeds.Contains(item)) continue;
                    miss.Pad=name;
                    miss.Retry=retry=GameMain.gameTick+216000;
                }
                return retry;
            }
            private void WakePad(int item,RouteMiss miss)
            {
                long until;
                if(miss.Pad!=null && cooldown.TryGetValue(miss.Pad,out until) && until==miss.Retry)
                {
                    cooldown.Remove(miss.Pad);
                    Log("pad retry cleared "+miss.Pad+" item="+item+" fed="+feeds.Contains(item));
                }
                miss.Pad=null;
            }
            private void AddFeed(int item)
            {
                feeds.Add(item);
                RouteMiss miss;
                if(!noRoute.TryGetValue(item,out miss)) return;
                noRoute.Remove(item);
                WakePad(item,miss);
            }
            internal bool CanLend(int item)
            {
                RouteMiss miss;
                return noRoute.TryGetValue(item,out miss) && miss.Rounds>=(MetalItem(item) ? 1 : 3) &&
                    !feeds.Contains(item) && !PlayerStock.Grown(f);
            }
            private static bool MayLend(PlanetFactory f,MallStock.Box b)
            {
                var owner=RemoteIndustry.Current;
                var blocks=owner==null ? null : owner.LocalRoutes.Blocks;
                return b.Exports==1 && blocks!=null && blocks.f==f && blocks.CanLend(b.Item);
            }
            internal static bool Share(PlanetFactory f,MallStock.Box b)
            {
                if(b==null || b.Locker!=null || b.Find(f)==null || !PlayerStock.CanConnect(f,b.Entity,b.Item)) return false;
                if(b.Exports>1) return Overflows(f,b);
                int count=b.Find(f).GetItemCount(b.Item);
                if(b.Item>=6001 && b.Item<=6005 && b.Exports==0) return true;
                if(b.Item==1114 && !b.UnfilteredExport && count>=Math.Max(150,b.Protected+100L) &&
                    FactoryStock.BoxRate(f,b.Entity)>0) return true;
                if(b.Exports==0 && !MatrixBuffers.Reserved(f,b.Entity))
                    return FactoryStock.BoxRate(f,b.Entity)>0 || count>=50;
                // A box that stays full refills faster than its consumer
                // empties it. Cubes keep their stock when a last ingredient
                // backs up and the calculated rate drops to zero.
                if(b.UnfilteredExport) return false;
                bool cube=b.Item>=6001 && b.Item<=6005;
                bool loan=!cube && FactoryStock.BoxRate(f,b.Entity)<=0;
                if(loan && !MayLend(f,b)) return false;
                int held,capacity;
                if(b.ProductCapacity(b.Find(f),LDB.items.Select(b.Item).StackSize,out held,out capacity) &&
                    held>=400 && held*10L>=capacity*9L) return true;
                // A bounded inlet from a stocked, refilling box. Keep
                // the original consumer's low water mark plus one load.
                return !loan && count>=(cube ? 400 : Math.Max(400,b.Protected+250L));
            }
            // Several arms already draw from this part box. One that stands
            // full beside them refills faster than all of them empty it,
            // whatever share the survey books for its inlet.
            private static bool Overflows(PlanetFactory f,MallStock.Box b)
            {
                if(b.Item!=1201 && b.Item!=1202 && b.Item!=1301 || b.UnfilteredExport) return false;
                int held,capacity;
                return b.ProductCapacity(b.Find(f),LDB.items.Select(b.Item).StackSize,out held,out capacity) &&
                    held>=400 && held*10L>=capacity*9L;
            }
            private IEnumerable<MallStock.Box> Boxes(int id)
            {
                return MallStock.In(f).Where(b=>b.Item==id && OpenTap(b.Entity) && Share(f,b))
                    .OrderByDescending(b=>b.Find(f).GetItemCount(id));
            }
            internal bool HasReader { get; private set; }
            private int TowerItem { get { return TowerFor(name); } }
            internal static bool ImportRow(string key) { return ImportScale.IsRow(key); }
            private static int TowerFor(string key)
            {
                return key=="Study" || key=="Landing" || ImportScale.IsRow(key) ? Stellar : Planetary;
            }
            private int Drones
            {
                get
                {
                    if(name=="Landing") return 0;
                    int full=FullCrew;
                    // During the first alloy batch a drone consumes two
                    // processors. Keep a buyer crew, defer pad top-ups.
                    if(feeds.Contains(Drone) && Fleet<2 && !ImportScale.IsRow(name))
                        return row==null ? 0 : Math.Min(full,10);
                    if(full>0 && LaunchCrew(name)) return OpeningCrew(full);
                    if(full==0 || feeds.Contains(Drone) || Available(Drone)>=full) return full;
                    // The first drones are forged by hand, two processors
                    // each. The buyer's drones fetch every load, so a pad
                    // works without any, and a new row runs far below its
                    // rating. A crew trip fills them up later.
                    return row==null ? 0 : Math.Min(full,12);
                }
            }
            private int FullCrew
            {
                get
                {
                    if(onHub || name=="Wind") return 0;
                    if(name=="Fusion") return 3;
                    if(row==null && conversion==null && items!=null && PlayerStock.Grown(f)) return 0;
                    if(conversion!=null) return 2;
                    double flow=row==null ? 0 : row.Inputs.Values.Sum();
                    return Math.Min(LDB.items.Select(TowerItem).prefabDesc.stationMaxDroneCount,
                        Math.Min(50,Math.Max(10,(int)Math.Ceiling(flow/25))));
                }
            }
            private readonly Dictionary<StationComponent,int> crews=new Dictionary<StationComponent,int>();
            private readonly List<StationComponent> crewStops=new List<StationComponent>();
            private int Uncrewed(StationComponent h)
            {
                int full;
                return f.transport.GetStationComponent(h.id)==h && crews.TryGetValue(h,out full) &&
                    (h.storage.Any(s=>s.localLogic==ELogisticStorage.Demand) || imports.GasDock(h)) ?
                    Math.Max(0,full-h.idleDroneCount-h.workDroneCount) : 0;
            }
            private bool CrewDue()
            {
                long until;
                if(Fleet<2 || !feeds.Contains(Drone) || cooldown.TryGetValue("Crew",out until) && GameMain.gameTick<until) return false;
                // The kit of the next row waits for its drones too.
                int missing=crews.Keys.Sum(h=>Uncrewed(h)),
                    ready=(int)Math.Max(0,Math.Min(100,Available(Drone)-(feeds.Contains(6005) ? 20 : 0)));
                if(missing==0 || ready<Math.Min(missing,30)) return false;
                name="Crew"; start=GameMain.gameTick; failures=0;
                crewStops.Clear();
                crewStops.AddRange(crews.Keys.Where(h=>Uncrewed(h)>0)
                    .OrderBy(h=>(f.entityPool[h.entityId].pos-actor.position).sqrMagnitude));
                Start(new AutoBuilder(new Dictionary<int,int>{{Drone,Math.Min(missing,ready)}},name,FactoryStock.In(f)),"crew");
                return true;
            }
            private void Crew()
            {
                while(crewStops.Count>0 && RemoteIndustry.Spendable(actor,Drone)>0)
                {
                    var h=crewStops[0];
                    if(Uncrewed(h)>0)
                    {
                        if(!Near(h)) return;
                        int loaded=Load(actor,h,LDB.items.Select(f.entityPool[h.entityId].protoId).prefabDesc.stationMaxDroneCount,crews[h]);
                        RememberSettings(h);
                        Log("crew station="+h.id+" drones="+loaded);
                    }
                    crewStops.RemoveAt(0);
                }
                FactoryStock.Changed(f);
                End("crewed");
            }
            private IEnumerable<SurfaceOutlet> Surplus(int id)
            {
                return FactoryStock.In(f).Where(o=>IsSurplus(id,o));
            }
            private bool IsSurplus(int id,SurfaceOutlet o)
            {
                return o.ItemId==id && !o.Finite && o.SelfFed && o.PerMinute>0 &&
                    PlayerStock.CanConnect(f,o.EntityId,id) && FactoryStock.PickupLoad(f,o.EntityId)==0 &&
                    FactoryStock.Available(f,o);
            }
            private long measuredJob=-1;
            private bool measuredCoat;
            private bool MeasuredRow { get { return Running && (measuredJob==jobStamp || conversion!=null && measuredCoat); } }
            internal SurfacePower QuotedGrid()
            {
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                var power=SurfacePower.Starter(f.planet,GameMain.history);
                if(indexStops) TraceStep(phase=="place" ? "place.grid" : "kit.grid",began);
                power.AccountStations(owned);
                if(!PlayerStock.Grown(f) && feeds.Contains(6005) && (installed.Contains("Heat") || installed.Contains("Heat2")))
                    foreach(var line in lines)
                        if(line.I[2]!=0 && (line.S[0]=="Heat" || line.S[0]=="Heat2"))
                        {
                            var h=Station(line.I[0]);
                            List<int> ids;
                            if(h!=null && hardware.TryGetValue(h.id,out ids) && h.storage.Any(s=>
                                s.itemId==1120 && s.localLogic==ELogisticStorage.Demand && s.max>0 && s.count>=Math.Min(100,s.max/2)))
                                foreach(int id in ids.Distinct()) if(Marked(id)) power.AccountHeat(id);
                        }
                power.StockedWind=kits!=null && Available(2203)>=80;
                power.PowerProject=Supporting && !ColdFusion() || ColdSupply() || fuelRow!=null && name==fuelRow && ColdStart(name,power.BlockGrid());
                power.PlannedWindOnly=PlayerStock.Grown(f);
                bool window=power.PlannedWindOnly && GameMain.gameTick<measuredUntil;
                // SpraySurvey stamps the selected conversion again after its last quote.
                if(phase=="coat") measuredCoat=window;
                else if(Running && window) measuredJob=jobStamp;
                if(power.PlannedWindOnly && (Supporting || project=="wind" || window || MeasuredRow))
                    power.MeasureOrder(ref measuredOrder);
                return power;
            }
            private bool hubReady,onHub,refined,trimmed,secondOil,carbon;
            private StationComponent depot,heater,kits,processors,yellow,lean;
            private bool lowRed;
            private readonly HashSet<string> installed=new HashSet<string>();
            private int yellowCount,lastYellow;
            private readonly Queue<int> yellowWindow=new Queue<int>();
            private bool steady;
            private long yellowStarted;
            private int priorProcessors,receivedProcessors;
            private long lastProcessorSample;
            internal bool Purple { get { return Fed(6004); } }
            private readonly Dictionary<string,StationComponent> retryPads=new Dictionary<string,StationComponent>();
            private LayoutPlanner.StationRow row;
            private List<Vector3> plots;
            // Regenerate the same survey lattice even when the worker has
            // walked to a different hemisphere since the first survey.
            private Vector3? plotOrigin;
            private readonly Dictionary<int,int> laneIds=new Dictionary<int,int>();
            private readonly HashSet<Vector3> bandPlots=new HashSet<Vector3>();
            private void SurveyBands(PlanetData world)
            {
                int seg=world.aux.activeGrid.segment;
                float step=BlueprintUtils.GetLatitudeRadPerGrid(seg);
                for(int y=0;(y+6)*step<Mathf.PI*.5f;y+=13)
                foreach(int sign in new[]{1,-1})
                {
                    if(y==0 && sign<0) continue;
                    float lat=y*sign*step;
                    float arc=BlueprintUtils.GetLongitudeRadPerGrid(BlueprintUtils.GetDir(0,lat),seg);
                    int pitch=Mathf.CeilToInt(27f/(world.realRadius*Mathf.Cos(lat)*arc));
                    int count=Mathf.FloorToInt(2*Mathf.PI/(arc*pitch));
                    for(int i=0;i<count;i++)
                    {
                        var pos=world.aux.Snap(BlueprintUtils.GetDir(i*pitch*arc,lat)*world.realRadius,true);
                        var grid=new BeltSurfaceGrid(world,pos);
                        if(!grid.Contains(new BeltRouting.Cell(0,-5)) || !grid.Contains(new BeltRouting.Cell(0,5))) continue;
                        Vector3 dry;
                        bool ok=true;
                        for(int x=-9;x<=9 && ok;x+=3)
                        for(int dy=-5;dy<=5;dy+=5)
                            if(!SurfaceGround.TryDry(world,grid.World(new BeltRouting.Cell(x,dy)),out dry)) { ok=false; break; }
                        if(ok) bandPlots.Add(pos);
                    }
                }
                Log("supplemental band plots="+bandPlots.Count);
            }
            private IEnumerable<Vector3> BandSteps(PlanetData world)
            {
                int seg=world.aux.activeGrid.segment;
                float step=BlueprintUtils.GetLatitudeRadPerGrid(seg);
                for(int y=0;(y+6)*step<Mathf.PI*.5f;y+=13)
                foreach(int sign in new[]{1,-1})
                {
                    if(y==0 && sign<0) continue;
                    float lat=y*sign*step;
                    float arc=BlueprintUtils.GetLongitudeRadPerGrid(BlueprintUtils.GetDir(0,lat),seg);
                    int pitch=Mathf.CeilToInt(27f/(world.realRadius*Mathf.Cos(lat)*arc));
                    int count=Mathf.FloorToInt(2*Mathf.PI/(arc*pitch));
                    for(int i=0;i<count;i++)
                    {
                        if(i%8==0) yield return Vector3.zero;
                        var pos=world.aux.Snap(BlueprintUtils.GetDir(i*pitch*arc,lat)*world.realRadius,true);
                        var grid=new BeltSurfaceGrid(world,pos);
                        if(!grid.Contains(new BeltRouting.Cell(0,-5)) || !grid.Contains(new BeltRouting.Cell(0,5))) continue;
                        Vector3 dry;
                        bool ok=true;
                        for(int x=-9;x<=9 && ok;x+=3)
                        for(int dy=-5;dy<=5;dy+=5)
                            if(!SurfaceGround.TryDry(world,grid.World(new BeltRouting.Cell(x,dy)),out dry)) { ok=false; break; }
                        if(ok) yield return pos;
                    }
                }
            }
            private Dictionary<long,List<Vector3>> playerGround=new Dictionary<long,List<Vector3>>();
            private long groundAt=-1;
            private bool NearPlayerRow(Vector3 p)
            {
                if(playerGround.Count==0) return false;
                var rot=Maths.SphericalRotation(p,0);
                var room=new RowRoom { At=p,East=rot*Vector3.right,North=rot*Vector3.forward };
                return Near(playerGround,p,28f,x=>(x-p).sqrMagnitude<28*28 && room.Holds(x,8));
            }
            // Preserve reserved launch plots, survey yields and the original
            // fallback. Let a similarly ranked clear neighbour go first.
            private IEnumerable<Vector3> SpacedRows(string key)
            {
                long tick=GameMain.gameTick;
                if(groundAt<0 || tick<groundAt || tick-groundAt>=300)
                {
                    var scanned=new Dictionary<long,List<Vector3>>();
                    int end=f.entityCursor;
                    for(int i=1;i<end;i++)
                    {
                        if(i%128==0) yield return Vector3.zero;
                        var e=f.entityPool[i];
                        if(e.id==i && FactoryStock.Foreign(f,i))
                            Put(scanned,RoomCell(e.pos,28f,0,0,0),e.pos);
                    }
                    playerGround=scanned;
                    groundAt=tick;
                }
                Vector3 held=Vector3.zero;
                var center=f.entityPool[hub.entityId].pos;
                LaunchPlot reserved;
                launchLand.TryGetValue(key,out reserved);
                foreach(var p in RowSites(key))
                {
                    if(p==Vector3.zero || playerGround.Count==0 || reserved!=null && p==reserved.Center)
                    { yield return p; continue; }
                    bool close=NearPlayerRow(p);
                    if(held!=Vector3.zero)
                    {
                        if(!close && Math.Abs((p-center).magnitude-(held-center).magnitude)<=5)
                        { yield return p; yield return held; held=Vector3.zero; continue; }
                        yield return held;
                        held=Vector3.zero;
                    }
                    if(close) held=p;
                    else yield return p;
                }
                if(held!=Vector3.zero) yield return held;
            }

            private IEnumerable<Vector3> Sites()
            {
                var world=f.planet;
                bool sliced=landSurvey!=null || windPlan is PlacementCursor;
                if(name=="Silos" || name=="Silos2")
                {
                    foreach(var silo in SiloSites()) yield return silo;
                    yield break;
                }
                if(plots==null)
                {
                    var found=new List<Vector3>();
                    if(!plotOrigin.HasValue) plotOrigin=actor.position;
                    var rot=Maths.SphericalRotation(plotOrigin.Value,0);
                    int count=(int)(4*Math.PI*world.realRadius*world.realRadius/55);
                    for(int i=0;i<count;i++)
                    {
                        if(sliced && i%8==0) yield return Vector3.zero;
                        var pos=world.aux.Snap(SurfaceGround.DistantPad(rot,world.realRadius,i,count),true);
                        var grid=new BeltSurfaceGrid(world,pos);
                        Vector3 dry;
                        if(!grid.Contains(new BeltRouting.Cell(0,-5)) || !grid.Contains(new BeltRouting.Cell(0,5)) ||
                            !SurfaceGround.TryDry(world,pos,out dry)) continue;
                        bool ok=true;
                        for(int x=-9;x<=9 && ok;x+=3)
                        for(int y=-5;y<=5;y+=5)
                            if(!SurfaceGround.TryDry(world,grid.World(new BeltRouting.Cell(x,y)),out dry)) { ok=false; break; }
                        if(ok) found.Add(pos);
                    }
                    plots=found;
                    Log("survey plots="+plots.Count);
                }
                var centers=owned.Concat(new[]{hub}).Select(s=>f.entityPool[s.entityId].pos).ToArray();
                // Shift the sampling lattice after a failed survey. Tight
                // dry bands can fit a single row between two used sites.
                IEnumerable<Vector3> candidates=plots;
                if(failures>0)
                {
                    float angle=failures*2.399963f;
                    float step=2+failures%5;
                    var shift=new Vector3(Mathf.Cos(angle)*step,0,Mathf.Sin(angle)*step);
                    candidates=plots.Select(p=>world.aux.Snap(p+Maths.SphericalRotation(p,0)*shift,true));
                }
                candidates=candidates.Where(p=>bad.All(x=>(x-p).sqrMagnitude>64));
                bool sky=LaunchSchedule.Any(b=>b.Key==name && b.East==2311);
                bool depot=!sky && name=="Depot" && kits!=null;
                bool bands=!sky && !depot && failures>0 && HasReader;
                if(bands)
                {
                    if(bandPlots.Count==0)
                    {
                        if(!sliced) SurveyBands(world);
                        else
                        {
                            var found=new List<Vector3>();
                            foreach(var point in BandSteps(world))
                            {
                                if(point!=Vector3.zero) found.Add(point);
                                yield return Vector3.zero;
                            }
                            bandPlots.UnionWith(found);
                            Log("supplemental band plots="+bandPlots.Count);
                        }
                    }
                    candidates=candidates.Concat(bandPlots.Where(p=>bad.All(x=>(x-p).sqrMagnitude>64))).Distinct();
                }
                // Preserve OrderBy's stable tie order while inserting a few
                // scores at a time. Never publish an unfinished plot list.
                var ordered=new SortedDictionary<float,List<Vector3>>();
                int n=0;
                foreach(var p in candidates)
                {
                    if(sliced && n++%32==0) yield return Vector3.zero;
                    float score=sky ? centers.Min(x=>(p-x).sqrMagnitude) :
                        depot ? (p-f.entityPool[kits.entityId].pos).sqrMagnitude :
                        centers.Sum(x=>(x-p).magnitude)-(bands && bandPlots.Contains(p) ? 12*centers.Length : 0);
                    if(NearPlayerRow(p)) score+=sky || depot ? 8*Mathf.Sqrt(score)+16 : 4*centers.Length;
                    List<Vector3> tied;
                    if(!ordered.TryGetValue(score,out tied)) ordered.Add(score,tied=new List<Vector3>());
                    tied.Add(p);
                }
                var sorted=ordered.Values.SelectMany(list=>list);
                foreach(var p in sky ? SkySites(sorted) : sorted) yield return p;
            }
            private bool Generate(LayoutPlanner.StationRow r,string key,int a,int ca,int b,int cb,bool chain,bool single)
            {
                if(key=="Landing") return true;
                if(key=="Import" && onHub && hub!=null && hub.storage!=null &&
                    privateHubSlots.Count>0 && hub.storage.Where((s,i)=>s.itemId==0 && !PrivateSlot(hub,i)).Count()<2) return false;
                if(PadRecipe(a)) return r.LaunchPad(a,ca,single);
                if(key=="Study") return r.Study();
                if(key=="Kits") return r.StationKits();
                if(key=="RefineryKits" && LDB.recipes.Select(a).Items.Length==4) return r.EquipmentBin(a,2308);
                if(key=="Depot") return r.Depot();
                if(key=="ColliderBank")
                {
                    r.Inputs[1205]=60; r.Inputs[1123]=60; r.Inputs[1125]=25; r.Inputs[1107]=15;
                    return true;
                }
                if(key=="ImportReserve")
                {
                    r.Inputs[1206]=10; r.Inputs[1107]=30; r.Inputs[1303]=35; r.Inputs[1204]=25;
                    return true;
                }
                if(key=="Fusion") return r.Fusion(ca,single);
                if(key=="Graphene" && a==32) return r.FireIce(ca);
                // Refined oil makes Yellow, acid and plastic. The lane that burnt
                // it took up to 120 a minute for as long as the tower stood.
                if(key=="Heat" || key=="Heat2")
                {
                    if(project!="thermal" || heatFuel!=1114) return r.Burn(ca,false);
                    // Burn's oil switch changes only one lane. Match the other lane and its sorters.
                    if(!r.Burn(ca,true)) return false;
                    r.Inputs.Remove(1120); r.Inputs[1114]=37*ca;
                    foreach(var belt in r.Belts.Keys.ToArray()) r.Belts[belt]=1114;
                    foreach(var port in r.Filters.Keys.ToArray()) r.Filters[port]=1114;
                    var sorter=r.Layout.FirstOrDefault(p=>p.filterId==1114 && p.desc.isInserter);
                    if(sorter==null) return false;
                    foreach(var arm in r.Layout.Where(p=>p.filterId==1120 && p.desc.isInserter))
                    { arm.item=sorter.item; arm.desc=sorter.desc; arm.filterId=1114; }
                    return true;
                }
                if(a==81 && b==81) return r.Generate(a,ca+cb,0,0,false,true);
                if(a==b && ChemicalCoat(a)) return r.Generate(a,ca+cb,0,0,false,single);
                return r.Generate(a,ca,b,cb,chain,single);
            }
            // Disposable previews only. No inventory, placements, world
            // edits or changes to the game's research history.
            private void CheckTable()
            {
                var world=f.planet;
                var pos=world.aux.Snap(Vector3.forward*world.realRadius,true);
                foreach(var b in Schedule.Concat(LaunchSchedule.Concat(LaunchCopies).Where(x=>!PadRecipe(x.East))).Concat(new[]{new Block("Fusion",0,8)}).Where(x=>x.Supply==null))
                {
                    var r=new LayoutPlanner.StationRow(world,pos,TowerFor(b.Key),0,true);
                    int a=b.East;
                    if(a<0)
                    {
                        var recipe=LDB.recipes.dataArray.FirstOrDefault(p=>p!=null && p.Results!=null &&
                            p.Results.Length==1 && p.Results[0]==-a);
                        if(recipe==null) { Log("preview missing "+b.Key); continue; }
                        a=recipe.ID;
                    }
                    bool ok=Generate(r,b.Key,a,b.Count,b.West,b.More,b.Cascade,b.Key=="Drones" || b.Key=="Yellow");
                    if(!ok) Log("invalid "+b.Key+" "+r.Diagnostic);
                    Log("preview "+b.Key+" valid="+ok+" recipe="+a+" parts="+r.Layout.Count+
                        " inputs="+string.Join(",",r.Inputs.Keys)+" products="+string.Join(",",r.Products.Keys));
                }
            }
            // The smelters for both ores fit around the first tower.
            internal static Func<Vector3,BuildPreview[]> HubRoom(PlanetData world,float reach)
            {
                int asked=0,free=0,apart=0,main=0;
                SurfacePower power=null;
                return pos => {
                    var r=new LayoutPlanner.StationRow(world,pos,Stellar,0);
                    bool fits=r.Generate(59,7,65,5,false,false);
                    var layout=r.Layout.ToArray();
                    fits=fits && layout.All(p=>p.desc.isBelt || p.desc.isInserter || SurfaceGround.FacilityFits(world,p.desc,p.lpos,p.lrot)) &&
                        ConstructionClearance.Fits(world.factory,layout);
                    var kept=fits ? layout.Where(p=>p!=r.Tower).ToArray() : null;
                    if(fits)
                    {
                        // The smelters draw from the main grid. Out of its reach
                        // they need a tower, drones and a wind field of their own.
                        // The builder will stand nine metres beside the first tower.
                        if(power==null) { power=new SurfacePower(world,GameMain.history); main=power.BlockGrid(); }
                        if(main>0 && !power.CanLink(main,kept,pos,reach-10)) { apart++; fits=false; }
                    }
                    if(fits) free++;
                    if(++asked==1 || fits) Log("hub room asked="+asked+" free="+free+" apart="+apart+" parts="+layout.Length);
                    return fits ? kept : null;
                };
            }
            internal Func<BuildPreview,bool> FirstRowGround()
            {
                if(installed.Contains("Import") || hub==null || f.entityPool[hub.entityId].stationId!=hub.id) return null;
                var pos=f.entityPool[hub.entityId].pos;
                var r=new LayoutPlanner.StationRow(f.planet,pos,Stellar,hub.entityId);
                if(!r.Generate(59,7,65,5,false,false)) return null;
                var ground=r.Layout.Where(p=>!p.desc.isInserter).ToArray();
                return new LaunchPlot {Center=pos,Parts=ground,
                    Extent=ground.Max(p=>(p.lpos-pos).magnitude+LaunchPlot.Radius(p))}.Blocks;
            }
            private void Clash(List<BuildPreview> group,BuildPreview hit)
            {
                foreach(int step in ClashSteps(group,hit)) { }
            }
            private IEnumerable<int> ClashSteps(List<BuildPreview> group,BuildPreview hit)
            {
                if(hit!=null) { Log(name+" facility clash scene="+hit.item.ID+" at="+hit.lpos); yield break; }
                int lo=1,hi=group.Count;
                while(lo+1<hi)
                {
                    int n=(lo+hi)/2;
                    yield return 1;
                    if(ConstructionClearance.Fits(f,group.Take(n).ToArray())) lo=n; else hi=n;
                }
                var part=group[hi-1];
                BuildPreview prior=null;
                foreach(var p in group.Take(hi-1).OrderBy(p=>(p.lpos-part.lpos).sqrMagnitude))
                {
                    yield return 1;
                    if(!ConstructionClearance.Fits(f,new[]{p,part})) { prior=p; break; }
                }
                Log(name+" facility clash "+part.item.ID+" at="+part.lpos+" with="+
                    (prior==null ? "layout" : prior.item.ID+" at="+prior.lpos));
            }
            // Reuse the existing unpaid wind survey slot. Turn advances it
            // once, ClearBlockWork owns cancellation and reload drops it.
            private sealed class PlacementCursor : IEnumerator<int>
            {
                private readonly BlockWorks owner;
                private IEnumerator<int> steps;
                private readonly Action finish;
                private readonly long began=GameMain.gameTick;
                private int work;
                private readonly Func<bool> validNeed;
                internal Func<bool> ValidKit;
                internal int? PriorAdvances;
                private int walkLimit=24;
                private readonly PlanetData padWorld;
                private bool Abort(string reason)
                {
                    if(PriorAdvances.HasValue)
                    {
                        owner.advances=PriorAdvances.Value;
                        Log("need restore advances="+owner.advances);
                    }
                    owner.next=GameMain.gameTick+60;
                    owner.End(reason);
                    return true;
                }
                internal List<PlayerStock.End> Selected;
                internal PlacementCursor(BlockWorks owner,IEnumerable<int> choices,Action finish)
                {
                    this.owner=owner; this.finish=finish;
                    steps=choices.GetEnumerator();
                    if(owner.name=="Need") validNeed=owner.NeedGuard();
                    else if(LaunchSchedule.Any(b=>b.East==2311 && b.Key==owner.name)) padWorld=owner.f.planet;
                }
                public int Current { get { return 0; } }
                object System.Collections.IEnumerator.Current { get { return Current; } }
                public void Reset() { throw new NotSupportedException(); }
                public void Dispose()
                {
                    var current=steps; steps=null;
                    if(current!=null) current.Dispose();
                }
                public bool MoveNext()
                {
                    if(steps==null) return false;
                    if(padWorld!=null && !owner.PadLive(padWorld)) return Abort("pad world changed");
                    bool need=validNeed!=null;
                    var valid=validNeed ?? ValidKit;
                    if(valid!=null && (!valid() || GameMain.gameTick-began>=18000))
                        return Abort(need ? "need expired or changed" : "kit survey expired or changed");
                    bool grown=need && PlayerStock.SliceHome(owner.f);
                    bool timedSearch=valid==null || need && !grown && SearchBudget.HasFrames;
                    long allowance=timedSearch ? SearchBudget.Ticks(2) : 0;
                    if(timedSearch && allowance<=0) return true;
                    long start=System.Diagnostics.Stopwatch.GetTimestamp();
                    try
                    {
                        int limit=grown ? walkLimit : owner.phase=="recover" && padWorld==null ? 2 : 48;
                        if(need) { owner.pricing=new StockQuote(); owner.choosing=grown; }
                        for(int n=0;n<limit;n++)
                        {
                            long partAt=System.Diagnostics.Stopwatch.GetTimestamp();
                            bool more=steps.MoveNext();
                            owner.TraceDetail(need ? "plan.walk.next" : ValidKit!=null ? "kit.workshop.next" :
                                padWorld!=null ? "search.gunPad.next" : "search.next",partAt);
                            if(!more)
                            {
                                if(need)
                                {
                                    owner.pricing=null; owner.choosing=false;
                                    owner.TraceStep("plan.walk",start);
                                    if(Selected!=null && Selected.Any(e=>!e.Same(owner.f)))
                                        return Abort("need end changed");
                                    start=System.Diagnostics.Stopwatch.GetTimestamp();
                                }
                                Dispose();
                                if(owner.windPlan==this)
                                {
                                    owner.windPlan=null;
                                    if(owner.phase=="wind" && owner.exportPlan==null) owner.phase=null;
                                }
                                if(owner.exportPlan==this)
                                {
                                    owner.exportPlan=null;
                                    if(owner.phase=="wind") owner.phase=null;
                                }
                                bool timed=owner.name=="Need" || owner.endPlans!=null;
                                if(owner.name!="Need") Log(owner.name+" placement ticks="+(GameMain.gameTick-began)+" steps="+work);
                                partAt=System.Diagnostics.Stopwatch.GetTimestamp();
                                if(finish!=null) finish();
                                owner.TraceDetail("search.finish",partAt);
                                partAt=System.Diagnostics.Stopwatch.GetTimestamp();
                                if(owner.phase==null && owner.Running) owner.Build();
                                owner.TraceDetail("search.build",partAt);
                                if(timed) owner.TraceStep("search finish",start);
                                // The callback has taken over from AdvanceWind.
                                return true;
                            }
                            work++;
                            if(steps.Current==0 || timedSearch && System.Diagnostics.Stopwatch.GetTimestamp()-start>=allowance ||
                                grown && System.Diagnostics.Stopwatch.GetTimestamp()-start>=System.Diagnostics.Stopwatch.Frequency/250) break;
                        }
                        if(grown && SearchBudget.HasFrames)
                        {
                            long elapsed=(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000;
                            long second=System.Diagnostics.Stopwatch.Frequency;
                            if(elapsed>4*second)
                            {
                                if(walkLimit==24) Log("need slice over 4ms steps="+limit+" next=12");
                                walkLimit=Math.Max(1,walkLimit/2);
                            }
                            else if(elapsed<2*second) walkLimit=Math.Min(24,walkLimit*2);
                        }
                        if(need) owner.TraceStep("plan.walk",start);
                        else if(ValidKit!=null) owner.TraceStep("kit.workshop",start);
                        else if(owner.endPlans!=null) owner.TraceStep("search",start);
                        return true;
                    }
                    catch
                    {
                        if(owner.windPlan==this) owner.windPlan=null;
                        if(owner.exportPlan==this) owner.exportPlan=null;
                        Dispose();
                        throw;
                    }
                    finally
                    {
                        if(padWorld!=null) owner.TraceStep("search.gunPad",start);
                        if(need) { owner.pricing=null; owner.choosing=false; }
                    }
                }
            }
            private Func<bool> NeedGuard()
            {
                var world=ConstructionRecovery.JobsOf(f.gameData);
                int rows=lines.Count,held=suspended.Count,active=flows.Count,stations=owned.Count;
                int removals=GroundNews.Removals(f);
                var policy=PlayerStock.FromPlayer;
                return ()=>parent.Blocks==this && parent.factory==f && f.entityPool!=null && f.factorySystem!=null &&
                    f.factoryStorage!=null && f.factoryStorage.storagePool!=null && GameMain.history!=null &&
                    f.cargoTraffic!=null && f.cargoTraffic.beltPool!=null && f.gameData==GameMain.data &&
                    ConstructionRecovery.JobsOf(f.gameData)==world && Standing(hub) &&
                    lines.Count==rows && suspended.Count==held && flows.Count==active && owned.Count==stations &&
                    (GroundNews.Removals(f)==removals || owned.All(Standing)) && PlayerStock.FromPlayer==policy;
            }
            private bool PlaceLater(IEnumerable<int> steps,Action finish=null)
            {
                windPlan=new PlacementCursor(this,steps,finish);
                windStart=GameMain.gameTick;
                phase="wind";
                return true;
            }
            private double CollectorIce()
            {
                var home=f.planet;
                var proto=LDB.items.Select(ItemProto.stationCollectorId);
                if(home==null || home.star==null || home.star.planets==null || proto==null || proto.prefabDesc==null) return 0;
                var d=proto.prefabDesc;
                double rate=0;
                foreach(var p in home.star.planets)
                {
                    if(p==null || p.type!=EPlanetType.Gas || p.gasItems==null || p.gasSpeeds==null) continue;
                    int slot=Array.IndexOf(p.gasItems,1011);
                    var at=p.factory;
                    if(slot<0 || slot>=p.gasSpeeds.Length || at==null || at.entityPool==null ||
                        at.transport==null || at.transport.stationPool==null) continue;
                    var t=at.transport;
                    int count=0;
                    for(int i=1;i<t.stationCursor && i<t.stationPool.Length;i++)
                    {
                        var h=t.stationPool[i];
                        if(h==null || h.id!=i || !h.isCollector || h.planetId!=p.id || h.storage==null ||
                            h.entityId<=0 || h.entityId>=at.entityCursor || h.entityId>=at.entityPool.Length ||
                            at.entityPool[h.entityId].id!=h.entityId || at.entityPool[h.entityId].stationId!=i) continue;
                        if(h.storage.Any(s=>s.itemId==1011 && s.remoteLogic==ELogisticStorage.Supply)) count++;
                    }
                    rate+=count*LogisticsSimulation.CollectorPerMinute(p.gasSpeeds[slot],d.stationCollectSpeed,
                        p.gasTotalHeat,d.workEnergyPerTick,GameMain.history.miningSpeedScale);
                }
                return rate;
            }
            private int IceQuote(out bool full,out double supply,bool extra=false)
            {
                full=false;
                supply=feeds.Contains(1011) ? imports.IceRate : 0;
                if(GameMain.history==null || !GameMain.history.RecipeUnlocked(32) || !GameMain.history.RecipeUnlocked(31) ||
                    f==null || f.transport==null || f.transport.stationPool==null || f.entityPool==null ||
                    flows.Values.Any(l=>l.Key=="Graphene" && l.In.Contains(1011) &&
                        (l.Missing==1011 || l.Full!=0 || l.Idle.At(1120)>=.4))) return 0;
                bool shared=PlayerStock.Offered(f,1011) && PlayerStock.LocalSupply(f,1011)>0;
                if(!shared && !feeds.Contains(1011)) return 0;
                if(shared) supply+=Delivery(1011);
                bool rated=false;
                var t=f.transport;
                for(int i=1;i<t.stationCursor && i<t.stationPool.Length;i++)
                {
                    var h=t.stationPool[i];
                    if(h==null || h.id!=i || h.storage==null || h.entityId<=0 || h.entityId>=f.entityCursor ||
                        h.entityId>=f.entityPool.Length || f.entityPool[h.entityId].id!=h.entityId || f.entityPool[h.entityId].stationId!=i) continue;
                    if(extra && h.storage.Any(s=>s.itemId==1123 && s.localLogic==ELogisticStorage.Supply &&
                        s.max>0 && s.count>=s.max) && (Standing(h) || FactoryStock.Foreign(f,h.entityId))) return 0;
                    if(rated) continue;
                    int slot=Array.FindIndex(h.storage,s=>s.itemId==1011 && s.localLogic==ELogisticStorage.Supply &&
                        s.max>0 && RemoteOreStation.Unreserved(s)*10L>=s.max*9L);
                    if(slot<0 || !(shared && FactoryStock.Foreign(f,h.entityId) && PlayerStock.Allowed(f,h.entityId,1011) ||
                        Standing(h) && !PrivateSlot(h,slot))) continue;
                    full=true;
                    if(!h.includeOrbitCollector || h.idleShipCount+h.workShipCount==0 ||
                        h.storage[slot].remoteLogic!=ELogisticStorage.Demand) continue;
                    // The two landing routes may draw on the very same collectors.
                    supply=Math.Max(supply,CollectorIce()*.5);
                    rated=true;
                    if(!extra) break;
                }
                var r=LDB.recipes.Select(32);
                double rate=LayoutPlanner.CyclesPerMinute(LDB.items.Select(2309),r)*r.ItemCounts[0];
                return rate<=0 || supply<=used.At(1011) ? 0 : (int)Math.Min(6,(supply-used.At(1011))/rate);
            }
            private bool IceHydrogen()
            {
                long since;
                if(!DryFor(1120,36000) || !OrderAllowed("Graphene") ||
                    addedAt.TryGetValue(1123,out since) && GameMain.gameTick-since<10800 ||
                    flows.Values.Count(l=>l.Key=="Graphene" && l.In.Contains(1011))>=2) return false;
                bool full;
                double supply;
                int plants=IceQuote(out full,out supply,true);
                if(!full || plants==0) return false;
                Log("fire ice dry hydrogen icePM="+Math.Round(supply)+" committed="+used.At(1011));
                return PowerRow("Graphene",32,plants);
            }
            private int IcePlants()
            {
                if(PlayerStock.Grown(f))
                {
                    bool full;
                    double supply;
                    return IceQuote(out full,out supply);
                }
                if(imports.IceRate<=used.At(1011) || !GameMain.history.RecipeUnlocked(32) || !feeds.Contains(1011)) return 0;
                var r=LDB.recipes.Select(32);
                double rate=LayoutPlanner.CyclesPerMinute(LDB.items.Select(2309),r)*r.ItemCounts[0];
                return rate<=0 ? 0 : (int)Math.Min(6,(imports.IceRate-used.At(1011))/rate);
            }
            private bool Row(string key,int a,int ca,int b=0,int cb=0,bool chain=false)
            {
                if(HeldRow(key) || key=="Rod" && RodStocked())
                { name=null; return false; }
                if(key=="Crack" && PlayerStock.Grown(f))
                {
                    ca=Math.Min(ca,CrackSize());
                    if(ca==0) { name=null; return false; }
                    double rate;
                    Log("dry cracking plants="+ca+" fullOil="+StoppedOil(out rate)+" stoppedPM="+rate+
                        " oil="+Available(1114)+" H="+Available(1120)+" awaitingGas="+imports.AwaitingGas);
                }
                if(key=="Graphene")
                {
                    int plants;
                    if(PlayerStock.Grown(f))
                    {
                        bool full;
                        double supply;
                        plants=IceQuote(out full,out supply);
                        if(a==32 && plants==0) { name=null; return false; }
                        if(plants>0 || used.At(1011)>0) Log("graphene recipe="+(plants>0 ? 32 : 31)+" fullIce="+full+
                            " icePM="+Math.Round(supply)+" committed="+used.At(1011)+" plants="+(plants>0 ? Math.Min(ca,plants) : ca));
                    }
                    else plants=IcePlants();
                    a=plants>0 ? 32 : 31;
                    if(plants>0) ca=Math.Min(ca,plants);
                }
                // The ingots of the player come out of a heap that ends. A row for landed ore keeps its size.
                bool landed=(a==59 || a==65) && PlayerStock.Grown(f) && key.StartsWith("Smelt",StringComparison.Ordinal);
                if(PlayerStock.Active(f) && a>0 && !landed && !PadRecipe(a) && (b==0 || chain || a==b))
                {
                    var recipe=LDB.recipes.Select(chain ? b : a);
                    if(recipe!=null && recipe.Results!=null && recipe.Results.Length==1)
                    {
                        int product=recipe.Results[0];
                        double shared=PlayerStock.Delivered(f,product);
                        if(shared>0)
                        {
                            double fraction=Math.Max(0,1-shared/SharedTarget(product));
                            if(PlayerStock.Grown(f) && ca+cb>=2 && (!chain || ca>0 && cb>0))
                            {
                                if(chain)
                                {
                                    int divisor=Math.Min(ca,cb);
                                    while(divisor>1 && (ca%divisor!=0 || cb%divisor!=0)) divisor--;
                                    int copies=Math.Max(1,(int)Math.Ceiling(divisor*fraction));
                                    ca=ca/divisor*copies; cb=cb/divisor*copies;
                                }
                                else
                                {
                                    ca=Math.Max(cb>0 ? 1 : 2,(int)Math.Ceiling(ca*fraction));
                                    if(cb>0) cb=Math.Max(1,(int)Math.Ceiling(cb*fraction));
                                }
                            }
                            else
                            {
                                ca=Math.Max(1,(int)Math.Ceiling(ca*fraction));
                                if(cb>0) cb=Math.Max(1,(int)Math.Ceiling(cb*fraction));
                            }
                        }
                    }
                }
                if(a>0 && !PadRecipe(a) && Balancing && !ColdStart(key,powerMain) && !RowReady(new Block(key,a,ca,b,cb,chain)))
                {
                    if(BalanceNote("refused/"+key,"inputs")) Log("row refused key="+key+" cause=inputs");
                    name=null; return false;
                }
                name=key; start=GameMain.gameTick;
                return PlaceLater(RowSteps(key,a,ca,b,cb,chain));
            }
            // Reusing the same size keeps the original one-hour deadline.
            private sealed class Land
            {
                internal int Misses,Requested,Size,East,West,Left,Product;
                internal bool Single;
                internal long Until,Retry,Failed;
            }
            private readonly Dictionary<string,Land> land=new Dictionary<string,Land>();
            private long fullNews,idleAfter,idleSince;
            private int landRemoved,landTerrain;
            private void SaveLand(BlockRecord root)
            {
                if(land.Count==0 && idleSince==0 && fullNews==0 && idleAfter==0) return;
                // Keep the old first slot unused. The idle clock is appended.
                var r=root.Add("land");
                r.T=new[]{0L,fullNews,idleAfter,idleSince};
                foreach(var pair in land)
                {
                    var v=pair.Value;
                    var p=r.Add("kind",v.Misses,v.Requested,v.Size,v.East,v.West,v.Single ? 1 : 0,v.Left,v.Product);
                    p.S=new[]{pair.Key}; p.T=new[]{v.Until,v.Retry,v.Failed};
                }
            }
            private void LoadLand(BlockRecord r)
            {
                if(r==null || r.T.Length<3) return;
                fullNews=r.T[1]; idleAfter=r.T[2];
                if(r.T.Length>=4) idleSince=r.T[3];
                if(f!=null) { landRemoved=GroundNews.Removals(f); landTerrain=GroundNews.Terrain(f); }
                foreach(var p in r.All("kind"))
                    if(p.S.Length>0 && !string.IsNullOrEmpty(p.S[0]) && p.I.Length>=7 && p.T.Length>=2)
                        land[p.S[0]]=new Land { Misses=Math.Max(0,Math.Min(4,p.I[0])),Requested=p.I[1],Size=p.I[2],East=p.I[3],
                            West=p.I[4],Single=p.I[5]!=0,Left=p.I[6],Until=p.T[0],Retry=p.I[0]>0 ? p.T[1] : 0,
                            Product=p.I.Length>=8 ? p.I[7] : 0,Failed=p.T.Length>=3 ? p.T[2] : 0 };
            }
            private sealed class RowShape
            {
                internal int Left,Right;
                internal bool Single;
                internal string Label { get { return Left+"+"+Right+(Single ? "s" : "d"); } }
            }
            private List<RowShape> Shapes(string key,int a,int ca,int b,int cb,bool chain,Land memory)
            {
                bool single=failures%3==1 || key=="Drones" || key=="Yellow";
                var result=new List<RowShape>();
                int total=ca+cb;
                int minimum=key=="Fusion" || key=="Heat" || key=="Heat2" ? 4 : 2;
                if(memory==null || total<minimum || PadRecipe(a) ||
                    a!=0 && LDB.recipes.Select(a)==null || b>0 && LDB.recipes.Select(b)==null)
                {
                    result.Add(new RowShape { Left=ca,Right=cb,Single=single });
                    return result;
                }
                bool saved=memory!=null && memory.Until>GameMain.gameTick && memory.East==a && memory.West==b;
                bool generator=a==0;
                bool fixedSide=generator || a==32 || a==104 || a==81 || key=="Drones" || key=="Yellow" ||
                    LDB.recipes.Select(a).Items.Length==3 || b>0 && LDB.recipes.Select(b).Items.Length==3;
                for(int n=total;n>=minimum;n--)
                {
                    if(n<total && (generator ? n%2!=0 : !chain && n>4 && n!=(total+1)/2)) continue;
                    if(chain && ca*n%total!=0) continue;
                    int left=cb==0 ? n : Math.Max(1,Math.Min(n-1,(ca*n+total/2)/total));
                    bool side=fixedSide && !generator;
                    // Uneven faces of a cut cascade leave one lane without a buyer.
                    if(chain && !side && n<total && (left%2!=0 || (n-left)%2!=0))
                    { result.Add(new RowShape { Left=left,Right=n-left,Single=true }); continue; }
                    result.Add(new RowShape { Left=left,Right=n-left,Single=side });
                    if(!fixedSide || key=="Fusion")
                        result.Add(new RowShape { Left=left,Right=n-left,Single=!side });
                    if(a==b && b>0 && !chain && n<=ca && !ChemicalCoat(a) && a!=81)
                        result.Add(new RowShape { Left=n,Single=side });
                }
                if(saved)
                {
                    int first=result.FindIndex(x=>x.Left+x.Right==memory.Size && x.Left==memory.Left && x.Single==memory.Single);
                    if(first>0)
                    {
                        var preferred=result[first];
                        result.RemoveAt(first);
                        result.Insert(0,preferred);
                    }
                    if(result.Any(x=>x.Left+x.Right<=memory.Size))
                        result.RemoveAll(x=>x.Left+x.Right>memory.Size);
                }
                return result;
            }
            private void LandFit(string key,Land memory,int a,int b,RowShape shape,Vector3 at)
            {
                if(memory==null) return;
                memory.Misses=0; memory.Retry=0;
                int size=shape.Left+shape.Right;
                if(memory.Until<=GameMain.gameTick || memory.East!=a || memory.West!=b || size!=memory.Size)
                    memory.Until=size<memory.Requested || shape.Single ? GameMain.gameTick+216000 : 0;
                memory.Size=size; memory.Left=shape.Left; memory.Single=shape.Single; memory.East=a; memory.West=b;
                Log("land fit key="+key+" size="+shape.Left+"+"+shape.Right+" single="+shape.Single+
                    " at="+at+" until="+memory.Until);
            }
            // Independent denser spiral. A tower has to fit, but a short or
            // asymmetric line need not cover all 21 samples of the old rectangle.
            private IEnumerable<Vector3> Infill(PlanetData world)
            {
                int count=(int)(4*Math.PI*world.realRadius*world.realRadius/28);
                Vector3 held=Vector3.zero;
                var frame=Maths.SphericalRotation(plotOrigin ?? actor.position,failures*137.5f+67f);
                for(int i=0;i<count;i++)
                {
                    if(i%8==0) yield return Vector3.zero;
                    var p=world.aux.Snap(SurfaceGround.DistantPad(frame,world.realRadius,i,count),true);
                    Vector3 dry;
                    if(!SurfaceGround.TryDry(world,p,out dry) || bad.Any(x=>(x-p).sqrMagnitude<=64)) continue;
                    if(!NearPlayerRow(p)) yield return p;
                    else
                    {
                        if(held!=Vector3.zero) yield return held;
                        held=p;
                    }
                }
                if(held!=Vector3.zero) yield return held;
            }
            private bool PadLive(PlanetData world)
            {
                return f!=null && world!=null && f.planet==world && world.factory==f && world.aux!=null && world.aux.activeGrid!=null &&
                    actor!=null && actor==parent.worker && actor.factory==f && actor.mecha!=null && GameMain.history!=null &&
                    f.entityPool!=null && f.transport!=null && f.transport.stationPool!=null && f.powerSystem!=null &&
                    f.powerSystem.netPool!=null && ConstructionClearance.PoolsValid(f) && KitValid();
            }
            private IEnumerable<int> RowSteps(string key,int a,int ca,int b,int cb,bool chain)
            {
                var world=f.planet;
                long gridAt=System.Diagnostics.Stopwatch.GetTimestamp();
                var power=QuotedGrid();
                int main=power.BlockGrid();
                TraceDetail("search.grid",gridAt);
                int generated=0,fit=0,dry=0,clear=0;
                int water=0,occupied=0,plants=0,beltHits=0,siteHits=0,ownHits=0,muzzle=0;
                var clearance=MuzzleClearance.For(f);
                var original=f.entityPool[hub.entityId].pos;
                bool basic=launchLand.ContainsKey(key) || LaunchBasic(key,ca+cb);
                // Four simple assemblers do the work of three better ones and
                // cost no graphene. The row does not wait an hour for it.
                bool thrifty=!basic && HasReader && ScarceAssemblers(ca+cb);
                Land memory=null;
                if(!PadRecipe(a) && ca+cb>0 && PlayerStock.Grown(f))
                {
                    if(land.Count==0) { landRemoved=GroundNews.Removals(f); landTerrain=GroundNews.Terrain(f); }
                    if(!land.TryGetValue(key,out memory)) land[key]=memory=new Land();
                    memory.Requested=ca+cb;
                    var recipe=a>0 ? LDB.recipes.Select(chain ? b : a) : null;
                    memory.Product=recipe!=null && recipe.Results!=null ? recipe.Results.FirstOrDefault() : 0;
                }
                var shapes=Shapes(key,a,ca,b,cb,chain,memory);
                var open=new List<Vector3>();
                var places=(key=="Import" && hub.storage.Any(s=>s.itemId==1003) && hub.storage.Any(s=>s.itemId==1004) ? new[]{original} : new Vector3[0]).Concat(SpacedRows(key));
                if(a==2311)
                {
                    var ranked=new List<Vector3>();
                    foreach(var point in places)
                    {
                        yield return 1;
                        if(point==Vector3.zero) continue;
                        ranked.Add(point);
                        if(ranked.Count==(key=="Import" ? 2501 : 2500)) break;
                    }
                    places=ranked;
                }
                int bestFit=0;
                // First survey, optional infill, then reuse only tower sites.
                for(int pass=0;pass<shapes.Count+(memory==null ? 0 : 1);pass++)
                {
                bool infill=memory!=null && pass==1;
                var shape=shapes[memory==null || pass==0 ? pass : pass-1];
                if(infill) places=Infill(world);
                else if(pass>0) places=open;
                int other=shape.Right==0 ? 0 : b;
                if(memory!=null || shapes.Count>1) Log("land try key="+key+" size="+shape.Label+
                    " infill="+infill+" sites="+open.Count);
                // Try the full pad first, then as many as fit.
                foreach(int least in a==2311 ? new[]{0,6,3} : new[]{0})
                {
                clear=fit=0;
                int remaining=infill ? 12000 : key=="Import" ? 2501 : 2500;
                foreach(var pos in places)
                {
                    yield return 1;
                    if(pos==Vector3.zero || losses.Count>0 && losses.Any(x=>(x.Get("at").Point()-pos).sqrMagnitude<=
                        (x.S[0]==key && x.Get("radius")!=null && x.Get("radius").D.Length>0 ? x.Get("radius").D[0] :
                            key=="Landing" && x.S[0]==key && power.PlannedWindOnly ? 900 : 64))) continue;
                    if(remaining--==0) break;
                    int beforeMuzzle=clearance.Refusals;
                    try
                    {
                    onHub=pos==original;
                    var r=new LayoutPlanner.StationRow(world,pos,onHub ? Stellar : TowerItem,onHub ? hub.entityId : 0) {
                        Basic=basic || thrifty || !feeds.Contains(1303) || !feeds.Contains(1123) };
                    if(!onHub && !StationPlacement.Fits(world,r.Tower.desc,pos,r.Tower.lrot)) continue;
                    if(++clear>(infill ? 420 : pass==0 ? 1050 : open.Count) || fit>=25) break;
                    if((pass==0 || infill) && shapes.Count>1) open.Add(pos);
                    bool oneSide=shape.Single;
                    if(a==2311)
                    {
                        yield return 1;
                        foreach(int step in r.GunPadSteps(least>0 ? ca : shape.Left,least>0 ? least : shape.Left,
                            least==0 && oneSide,null)) yield return step;
                    }
                    if(!(a==2311 ? r.PadReady : Generate(r,key,a,shape.Left,other,shape.Right,chain,oneSide)))
                    {
                        string why=r.Diagnostic;
                        if(thrifty && feeds.Contains(1303) && feeds.Contains(1123))
                        {
                            r=new LayoutPlanner.StationRow(world,pos,onHub ? Stellar : TowerItem,onHub ? hub.entityId : 0);
                            if(a==2311)
                                foreach(int step in r.GunPadSteps(shape.Left,shape.Left,oneSide,null)) yield return step;
                            if(a==2311 ? r.PadReady : Generate(r,key,a,shape.Left,other,shape.Right,chain,oneSide)) why=null;
                        }
                        if(why!=null) { if(clear<=2) Log("geometry "+why); continue; }
                    }
                    generated++;
                    if(a==2311) yield return 1;
                    beforeMuzzle=clearance.Refusals;
                    var layout=r.Layout.ToArray();
                    if(!MuzzleClearance.Layout(f,layout) || HitsPlot(key,layout) || !onHub && HitsWell(layout)) continue;
                    BuildPreview blocked=null;
                    foreach(var p in layout)
                    {
                        if(p.desc.isBelt || p.desc.isInserter || LabStack.IsUpper(p)) continue;
                        if(a==2311) yield return 1;
                        if(!SurfaceGround.FacilityFits(world,p.desc,p.lpos,p.lrot)) { blocked=p; break; }
                    }
                    if(blocked!=null)
                    {
                        if(!SurfaceGround.SupportsFacility(world,blocked.desc,blocked.lpos,blocked.lrot)) water++;
                        else if(!ConstructionClearance.FacilityFits(f,blocked.desc,blocked.lpos,blocked.lrot)) occupied++;
                        else plants++;
                        continue;
                    }
                    dry++;
                    if(a==2311) yield return 1;
                    if(!ConstructionClearance.Fits(f,layout))
                    {
                        BuildPreview hit=null;
                        foreach(var p in layout)
                        {
                            if(p.desc.isInserter) continue;
                            if(a==2311) yield return 1;
                            if(!ConstructionClearance.Fits(f,new[]{p})) { hit=p; break; }
                        }
                        if(hit==null) ownHits++; else if(hit.desc.isBelt) beltHits++; else siteHits++;
                        if(dry==1)
                        {
                            var baseParts=layout.Where(p=>!p.desc.isInserter).ToList();
                            if(a==2311) yield return 1;
                            if(!ConstructionClearance.Fits(f,baseParts.ToArray()))
                            {
                                if(a!=2311) Clash(baseParts,hit);
                                else foreach(int step in ClashSteps(baseParts,hit)) yield return step;
                            }
                            else foreach(var arm in layout.Where(p=>p.desc.isInserter))
                            {
                                if(a==2311) yield return 1;
                                baseParts.Add(arm);
                                if(ConstructionClearance.Fits(f,baseParts.ToArray())) continue;
                                int span;
                                Log(name+" arm clash item="+arm.filterId+" at="+arm.inputFromSlot+"/"+arm.outputToSlot+
                                    " span="+arm.parameters[0]+" geometry="+SorterPlacement.Geometry(f,arm,out span));
                                break;
                            }
                        }
                        continue;
                    }
                    if(a==2311) yield return 1;
                    if(!StationPlacement.TryApproach(world,actor.position,pos,r.Tower.desc,out stand)) continue;
                    if(a==2311) yield return 1;
                    if(a==2311)
                    {
                        long reachAt=System.Diagnostics.Stopwatch.GetTimestamp();
                        bool reachable=PadReach(layout,stand);
                        TraceDetail("search.gunPad.reach",reachAt);
                        if(!reachable) continue;
                    }
                    if(key=="RefineMore")
                    {
                        if(!r.HydrogenTanks()) continue;
                        layout=r.Layout.ToArray();
                        if(!ConstructionClearance.Fits(f,layout)) continue;
                    }
                    fit++;
                    bestFit=Math.Max(bestFit,layout.Count(p=>p.recipeId>0 || p.desc.isPowerGen));
                    long work;
                    long required=PadReserve(key)+(onHub ? 0L : ImportStationPower.MinimumCharge(r.Tower.desc))+layout.Where(p=>p.desc.isPowerConsumer && !p.desc.isStation).Sum(p=>(long)p.desc.workEnergyPerTick);
                    long spare=power.BlockReserve(main);
                    if(fit==1) Log("grid="+main+" marginMW="+spare*.00006+" needMW="+required*.00006);
                    bool generator=GeneratorRow(key) || ColdStart(key,main) || FuelChain(main);
                    long reserve=PowerReserve(key);
                    if(fit==1 && (generator || reserve==0))
                        Log("power priority row="+key+" margin="+spare+" work="+required+" reserve="+reserve+" wind="+windFailed);
                    if(!generator && !ColdSupply() && spare+FuelSlack(main)<required+reserve)
                    {
                        onHub=false;
                        windCost=required+(!PlayerStock.Grown(f) && (key=="Rod" || key=="Deuterium") ? 0 : reserve);
                        QueryWind(power,main,layout,pos,"wind sites",false);
                        yield break;
                    }
                    if(a==2311) yield return 1;
                    long polesAt=System.Diagnostics.Stopwatch.GetTimestamp();
                    var poles=power.BlockPoles(layout,pos,stand,actor.mecha.buildArea-2,main,out work);
                    TraceDetail("search.poles",polesAt);
                    if(generator && poles==null && spare<work)
                        poles=power.Link(main,layout,pos,stand,actor.mecha.buildArea-2);
                    if(poles==null) continue;
                    if(a==2311) yield return 1;
                    beforeMuzzle=clearance.Refusals;
                    if(HitsPlot(key,poles)) continue;
                    var complete=poles.Concat(layout).ToArray();
                    if(!MuzzleClearance.Layout(f,complete) || !ConstructionClearance.Fits(f,complete)) continue;
                    if(a==2311) Log(r.PadShape());
                    row=r; parts=complete;
                    items=onHub ? r.Products.Keys.ToArray() : r.Inputs.Keys.Union(r.Products.Keys).ToArray();
                    LandFit(key,memory,a,b,shape,pos);
                    Log(key+" candidate="+clear+"/"+generated+"/"+dry+"/"+fit+" count="+layout.Length+" power="+work+
                        " lost water="+water+" occupied="+occupied+" plants="+plants+" belts="+beltHits+" parts="+siteHits+" own="+ownHits+" muzzle="+muzzle);
                    yield break;
                    }
                    finally { if(clearance.Refusals!=beforeMuzzle) muzzle++; }
                }
                }
                }
                // Two thousand turbines and their poles cover the land when
                // the last rows look for room. Seed 20261212 found none for
                // fusion, tubes and graphene from hour 27 on.
                string lost="row sites="+clear+"/"+generated+"/"+dry+"/"+fit+
                    " lost water="+water+" occupied="+occupied+" plants="+plants+" belts="+beltHits+" parts="+siteHits+" own="+ownHits+" muzzle="+muzzle;
                lost+=" shapes="+string.Join(",",shapes.Select(s=>s.Label))+" bestFit="+bestFit;
                if(memory!=null && bestFit>0) { memory.Misses=0; memory.Retry=0; lost="row link "+lost; }
                if(main>0 && (a==2311 || feeds.Contains(6005) && !PadRecipe(a) || key=="Recycle" || ImportScale.IsRow(key) || key=="Crack" ||
                    key=="RefineMore" || key=="Plastic" || key=="Plastic2" || key=="Circuit" || key=="Steel"))
                {
                    onHub=false; recovered=null;
                    // Use the same cursor as RowSites so RoomSteps also slices its world scan.
                    windPlan=new PlacementCursor(this,RecoverySurvey(main,key,a,ca,b,cb,chain,basic || thrifty),()=>{
                        phase=null;
                        if(!TakeRecovery()) throw new ProductionSiteUnavailable(windReason);
                        if(a==2311) Log(key+" "+lost);
                    });
                    windReason=lost; windStart=GameMain.gameTick;
                    phase="recover";
                    yield break;
                }
                throw new ProductionSiteUnavailable(lost);
            }
            private string LandRow(string key,Land v)
            {
                string kind=key=="Reform" || key=="Refine" || key=="RefineMore" ? "정유" :
                    key=="Fusion" ? "핵융합 발전" : key=="Heat" || key=="Heat2" ? "화력 발전" :
                    CompanionActivity.ItemName(v.Product) ?? "생산 설비";
                return kind+" "+v.Requested+"대 줄";
            }
            private long LandFailure(string key,long retry)
            {
                Land v;
                if(!land.TryGetValue(key,out v) || !PlayerStock.Grown(f)) return retry;
                long now=GameMain.gameTick;
                v.Misses=Math.Min(4,v.Misses+1);
                v.Retry=Math.Max(retry,now+Math.Min(216000L,36000L<<(v.Misses-1)));
                v.Failed=now;
                Log("land miss key="+key+" size="+v.Requested+" failures="+v.Misses+" retry="+v.Retry);
                if(now>=fullNews)
                {
                    fullNews=now+216000;
                    string what=LandRow(key,v);
                    CompanionNews.Report("land.full",v.Product,0,0,what);
                    Log("land.full key="+key+" what="+what);
                }
                if(idleSince==0) idleSince=now;
                if(now-idleSince>18000) IdleWalk(new Need { Rank=3,Plot=key,Retry=v.Retry });
                return v.Retry;
            }
            // Only a removal or landscaping can open ground. Building something
            // elsewhere must not keep restarting the same unsuccessful survey.
            private void CheckLand(long now)
            {
                if(land.Count==0 || f==null) return;
                int removed=GroundNews.Removals(f),terrain=GroundNews.Terrain(f);
                if(removed==landRemoved && terrain==landTerrain) return;
                landRemoved=removed; landTerrain=terrain;
                foreach(var pair in land)
                {
                    var v=pair.Value;
                    // Every belt on raw ground counts as landscaping. Ten minutes
                    // stay between two surveys, also while somebody is building.
                    long due=Math.Max(now,v.Failed+36000);
                    if(v.Retry<=due) continue;
                    long until;
                    bool held=cooldown.TryGetValue(pair.Key,out until) && until==v.Retry;
                    if(held && due<=now) cooldown.Remove(pair.Key);
                    else if(held) cooldown[pair.Key]=due;
                    if(idleRetry==v.Retry) idleRetry=due;
                    v.Retry=due;
                    if(pair.Key=="Fusion") retryStation.Remove("fusion");
                    if(pair.Key=="Heat" || pair.Key=="Heat2") retryStation.Remove("thermal");
                    if(due<=now)
                    {
                        if(idleReason!=null && idleReason.StartsWith("자리 부족",StringComparison.Ordinal)) idleReason=null;
                        next=now;
                    }
                    Log("land reopen key="+pair.Key+" removed="+removed+" terrain="+terrain+" retry="+due);
                }
            }
            // Some five hundred layouts over old poles and turbines took two
            // seconds in one tick. The order stays, two layouts go per tick
            // and a removal quote has a tick of its own.
            private void AdvanceRecovery()
            {
                if(!(windPlan is PlacementCursor)) { End("recovery survey dropped"); return; }
                windPlan.MoveNext();
            }
            private sealed class RowChoice
            {
                internal LayoutPlanner.StationRow Row;
                internal BuildPreview[] Parts;
                internal Vector3 Stand;
                internal SiteRecovery View;
                internal int[] Ids;
            }
            private RowChoice recovered;
            private bool TakeRecovery()
            {
                var found=recovered;
                recovered=null;
                if(found==null) return false;
                row=found.Row; parts=found.Parts; stand=found.Stand; clearing=found.View; salvage=found.Ids;
                items=row.Inputs.Keys.Union(row.Products.Keys).ToArray();
                return true;
            }
            // ExternalConnection rejects a single retired machine or box
            // touched by any other inserter. Reject those in one pass. The
            // survivors still go through Retired, including at actual refund.
            private IEnumerable<int> RecoveryView(int main,Action<SiteRecovery> ready)
            {
                var candidates=new Dictionary<int,long>(early);
                var sys=f.factorySystem;
                int end=sys.inserterCursor;
                for(int i=1;i<end && candidates.Count!=0;i++)
                {
                    if(i%256==0) yield return 1;
                    var arm=sys.inserterPool[i];
                    if(arm.id!=i) continue;
                    if(arm.pickTarget>0 && arm.pickTarget!=arm.entityId) candidates.Remove(arm.pickTarget);
                    if(arm.insertTarget>0 && arm.insertTarget!=arm.entityId) candidates.Remove(arm.insertTarget);
                }
                yield return 0;
                if(main<=0 || main>=f.powerSystem.netCursor || f.powerSystem.netPool[main]==null ||
                    f.powerSystem.netPool[main].id!=main) throw new ProductionSiteUnavailable("grid changed");
                ready(new SiteRecovery(f,main,candidates,Retired));
            }

            private IEnumerable<int> RecoverySurvey(int main,string key,int a,int ca,int b,int cb,bool chain,bool basic)
            {
                var world=f.planet;
                SiteRecovery view=null;
                foreach(int step in RecoveryView(main,v=>view=v)) yield return step;
                var sites=new List<Vector3>();
                foreach(var point in SpacedRows(key))
                {
                    if(point==Vector3.zero) { yield return 1; continue; }
                    sites.Add(point);
                    if(sites.Count==3000) break;
                    if(sites.Count%32==0) yield return 1;
                }
                // Reuse one sliced survey, starting with the original order even
                // when the ordinary search remembered a smaller footprint.
                Land memory=null;
                if(PlayerStock.Grown(f) && ca+cb>0 && !PadRecipe(a)) land.TryGetValue(key,out memory);
                var choices=memory!=null ? Shapes(key,a,ca,b,cb,chain,new Land()) :
                    new List<RowShape> { key=="Recycle" && failures>0 ? new RowShape { Left=Math.Min(2,ca) } :
                        new RowShape { Left=ca,Right=cb,Single=failures%3==1 || key=="Drones" || key=="Yellow" } };
                var open=new List<Vector3>();
                int best=0;
                foreach(var shape in choices)
                {
                int tested=0,clear=0,checkedSites=0;
                foreach(var pos in shape==choices[0] ? sites : open)
                {
                    if(a==2311 || ++checkedSites%8==0) yield return 1;
                    var r=new LayoutPlanner.StationRow(world,pos,TowerItem,0) {
                        Basic=basic || !feeds.Contains(1303) || !feeds.Contains(1123) };
                    if(!StationPlacement.Spaced(world,r.Tower.desc,pos,r.Tower.lrot) ||
                        !view.Facility(r.Tower.desc,pos,r.Tower.lrot)) continue;
                    if(++tested>550) break;
                    if(shape==choices[0] && choices.Count>1) open.Add(pos);
                    yield return 1;
                    if(a==2311)
                    {
                        foreach(int step in r.GunPadSteps(ca,3,failures%3==1,view)) yield return step;
                        if(!r.PadReady) continue;
                        yield return 1;
                    }
                    else if(!Generate(r,key,a,shape.Left,shape.Right==0 ? 0 : b,shape.Right,chain,shape.Single)) continue;
                    if(key=="RefineMore" && !r.HydrogenTanks()) continue;
                    var layout=r.Layout.ToArray();
                    if(HitsPlot(key,layout) || HitsWell(layout) || !view.Fits(layout)) continue;
                    bool blocked=false;
                    int facilities=0;
                    foreach(var p in layout)
                    {
                        if(p.desc.isBelt || p.desc.isInserter || LabStack.IsUpper(p)) continue;
                        if(a==2311 || ++facilities%4==0) yield return 1;
                        if(!view.Facility(p.desc,p.lpos,p.lrot)) { blocked=true; break; }
                    }
                    if(blocked) continue;
                    if(a==2311) yield return 1;
                    Vector3 approach;
                    if(!StationPlacement.TryApproach(world,actor.position,pos,r.Tower.desc,out approach)) continue;
                    if(a==2311) yield return 1;
                    if(a==2311 && !PadReach(layout,approach)) continue;
                    clear++;
                    best=Math.Max(best,layout.Count(p=>p.recipeId>0 || p.desc.isPowerGen));
                    yield return 0;
                    int[] ids=null;
                    BuildPreview[] plan=null;
                    if(a==2311)
                    {
                        if(!view.CurrentPad(main,null,null)) continue;
                        foreach(int step in view.QuoteSteps(layout,approach,actor.mecha.buildArea-2,
                            (quoted,remove)=>{ plan=quoted; ids=remove; }))
                        {
                            yield return step;
                            if(!view.CurrentPad(main,null,null)) break;
                        }
                        if(plan==null || !view.CurrentPad(main,plan,ids)) continue;
                    }
                    else plan=view.Quote(layout,approach,actor.mecha.buildArea-2,out ids);
                    if(plan==null || HitsPlot(key,plan) || recovered!=null && ids.Length>=recovered.Ids.Length ||
                        !MuzzleClearance.Layout(f,plan,new HashSet<int>(ids))) continue;
                    recovered=new RowChoice {Row=r,Parts=plan,Stand=approach,View=view,Ids=ids};
                    if(ids.Length==1 || clear>=6) break;
                }
                if(a==2311 && recovered!=null)
                {
                    yield return 1;
                    if(!view.CurrentPad(main,recovered.Parts,recovered.Ids) ||
                        !MuzzleClearance.Layout(f,recovered.Parts,new HashSet<int>(recovered.Ids))) recovered=null;
                    else Log(recovered.Row.PadShape());
                }
                Log(name+" reclaim rows="+tested+"/"+clear+" removals="+(recovered==null ? 0 : recovered.Ids.Length)+
                    " shape="+shape.Label);
                if(recovered!=null)
                {
                    LandFit(key,memory,a,b,shape,recovered.Row.Tower.lpos);
                    yield break;
                }
                }
                windReason+=" recoverShapes="+string.Join(",",choices.Select(s=>s.Label))+" recoverBestFit="+best;
            }

            // Keep each copy's marginal production, including the actual
            // cascade bottleneck and metered tap at commissioning, never totals.
            private readonly List<BlockRecord> lines=new List<BlockRecord>();
            private readonly Dictionary<int,List<int>> hardware=new Dictionary<int,List<int>>();
            private readonly Dictionary<int,long> marks=new Dictionary<int,long>();
            internal bool RowPart(PlanetFactory at,int id)
            {
                return at==f && (byEntity.ContainsKey(id) || Marked(id));
            }
            private bool Marked(int id)
            {
                long mark;
                return id>0 && marks.TryGetValue(id,out mark) && mark>0 && FactoryStock.Generation(f,id)==mark;
            }
            private BlockRecord before;
            // What the companion last set. A player may change it: the tower
            // stays in the record either way, and its rows keep their place.
            private readonly Dictionary<StationComponent,int[]> settings=new Dictionary<StationComponent,int[]>();
            private static int[] Settings(StationComponent h)
            {
                return new[]{h.id,h.entityId,h.gid,h.idleDroneCount+h.workDroneCount,h.idleShipCount+h.workShipCount,
                    h.droneAutoReplenish ? 1 : 0,h.shipAutoReplenish ? 1 : 0}
                    .Concat(h.storage.SelectMany(s=>new[]{s.itemId,s.max,(int)s.localLogic,(int)s.remoteLogic,s.keepMode})).ToArray();
            }
            private void RememberSettings(StationComponent h)
            {
                if(h==null || h.storage==null || h.slots==null || h.entityId<=0 || h.entityId>=f.entityCursor) return;
                if(!towers.ContainsKey(h))
                {
                    var e=f.entityPool[h.entityId];
                    towers.Add(h,new TowerMark {Id=h.id,Entity=h.entityId,Gid=h.gid,Proto=e.protoId,
                        Serial=FactoryStock.Generation(f,h.entityId),Position=e.pos});
                    if(h==hub) towers[h].Private=privateHubSlots;
                    byEntity[h.entityId]=h; byStation[h.id]=h;
                }
                int[] prior;
                if(h.isStellar && settings.TryGetValue(h,out prior))
                    for(int i=0;i<h.storage.Length;i++)
                    {
                        var slot=h.storage[i];
                        int at=7+5*i;
                        if(slot.itemId>0 && slot.localLogic==ELogisticStorage.Supply && slot.remoteLogic==ELogisticStorage.Demand &&
                            (at+3>=prior.Length || prior[at]!=slot.itemId || prior[at+2]!=(int)slot.localLogic ||
                            prior[at+3]!=(int)slot.remoteLogic)) linkedAt[slot.itemId]=GameMain.gameTick;
                    }
                settings[h]=Settings(h);
            }
            private BlockRecord signedLayout;
            private void SignParts()
            {
                var work=job.ConstructionWork;
                var plan=AutoBuilder.BlockPlan(f,work.Parts,stand,name);
                signedLayout=new BlockRecord {Key="layout",I=work.Owners.ToArray(),T=new long[3]};
                try { signedLayout.Bytes=ConstructionLedger.Write(new[]{plan}); }
                catch(Exception ex) { BlockRecord.Drop("row layout "+ex.Message); }
                signedLayout.Add("types",work.Parts.Select(p=>p.item.ID).ToArray());
                signedLayout.Add("belts",work.Owners.Select(id=>laneIds.ContainsKey(id) ? laneIds[id] : 0).ToArray());
                List<int> ids;
                if(!hardware.TryGetValue(dock.id,out ids)) hardware.Add(dock.id,ids=new List<int>());
                foreach(int id in job.ConstructionWork.Owners)
                {
                    if(id<=0) continue;
                    marks[id]=FactoryStock.Generation(f,id);
                    ids.Add(id);
                }
            }
            // The proof of a tower names the parts built with it. A part that
            // was taken away must leave every list at once: its id may serve
            // the next building, and one gap voids the whole proof on a load.
            private readonly Dictionary<int,BlockRecord> partLines=new Dictionary<int,BlockRecord>();
            private void IndexLine(BlockRecord line)
            {
                var a=line.Get("layout");
                if(a!=null) foreach(int id in a.I) if(id>0 && marks.ContainsKey(id)) partLines[id]=line;
            }
            private void ForgetParts(IEnumerable<int> taken)
            {
                foreach(int id in taken.Where(i=>f.entityPool[i].id!=i).ToArray())
                {
                    laneIds.Remove(id);
                    BlockRecord line;
                    if(partLines.TryGetValue(id,out line))
                    {
                        var plan=line.Get("layout");
                        if(plan==null) continue;
                        int i=Array.IndexOf(plan.I,-id-1);
                        if(i<0) i=Array.IndexOf(plan.I,id);
                        if(i>=0) plan.I[i]=-1; // deliberately salvaged
                        List<int> ids;
                        if(hardware.TryGetValue(line.I[0],out ids)) ids.RemoveAll(x=>x==id);
                    }
                }
            }
            private BlockRecord removedBatch,removedOwner;
            private int removedCount;
            internal void PartGone(PlanetFactory at,int id)
            {
                if(at!=f || id<=0) return;
                foreach(var r in removals)
                {
                    int k=Array.IndexOf(r.I,id,1);
                    if(k>0) r.I[k]=0;
                }
                if(removalStores.Remove(id)) ResetRemovalStock();
                farParts.Remove(id); passedParts.Remove(id);
                StationComponent tower;
                if(byEntity.TryGetValue(id,out tower)) lost.Add(tower);
                if(parent.PendingRecord!=null && parent.PendingRecord.I.Length>0 && f.planet!=null &&
                    parent.PendingRecord.I[0]==f.planet.id && (tower!=null || marks.ContainsKey(id)))
                {
                    if(removedBatch==null || removedCount==64 || removedOwner!=parent.PendingRecord)
                    {
                        removedOwner=parent.PendingRecord;
                        removedBatch=removedOwner.Add("removedPart",new int[64]);
                        removedCount=0;
                    }
                    removedBatch.I[removedCount++]=id;
                }
                laneIds.Remove(id);
                if(!marks.Remove(id)) return;
                // Mark before a same-tick allocation can reuse this id.
                BlockRecord line;
                if(partLines.TryGetValue(id,out line))
                {
                    var plan=line.Get("layout");
                    int i=Array.IndexOf(plan.I,id);
                    if(i>=0) plan.I[i]=-id-1;
                    List<int> ids;
                    if(hardware.TryGetValue(line.I[0],out ids)) ids.RemoveAll(x=>x==id);
                    urgent.Add(line);
                }
                else if(signedLayout!=null && dock!=null)
                {
                    int i=Array.IndexOf(signedLayout.I,id);
                    if(i>=0) signedLayout.I[i]=-id-1;
                    List<int> ids;
                    if(hardware.TryGetValue(dock.id,out ids)) ids.RemoveAll(x=>x==id);
                }
            }
            // The player may have taken a pole as well. Name only what still
            // stands. The tower itself comes first and always stays named.
            private int[] LiveParts(StationComponent h)
            {
                List<int> ids;
                if(!hardware.TryGetValue(h.id,out ids)) return new[]{h.entityId};
                return new[]{h.entityId}.Concat(ids.Where(Marked)).Distinct().ToArray();
            }
            private void BeginReceipt()
            {
                before=new BlockRecord { D=new[]{recycled,mixedOil} };
                before.Rates("made",made); before.Rates("used",used);
                before.Rates("tap",tappedRate);
            }
            private void FinishReceipt(IEnumerable<int> products,bool export=false)
            {
                var r=new BlockRecord { Key="line",S=new[]{name},I=new[]{dock.id,1+lines.Count(x=>x.S[0]==name),
                    export && name!="GraphitePad" ? 0 : 1} };
                r.Add("feeds",products.ToArray());
                var totals=new Dictionary<int,double>[] {made,used,tappedRate};
                for(int i=0;i<totals.Length;i++)
                {
                    var prior=before.Children[i];
                    var delta=new Dictionary<int,double>(totals[i]);
                    for(int j=0;j<prior.I.Length;j++) delta[prior.I[j]]-=prior.D[j];
                    r.Rates(prior.Key,delta.Where(x=>x.Value!=0).ToDictionary(x=>x.Key,x=>x.Value));
                }
                r.D=new[]{recycled-before.D[0],mixedOil-before.D[1]};
                if(signedLayout!=null)
                {
                    if(conversion!=null && conversion.Entities!=null && signedLayout.Bytes.Length>0)
                    {
                        var plan=ConstructionLedger.Read(signedLayout.Bytes).Single();
                        plan.Parts=plan.Parts.Concat(conversion.Addons).ToArray();
                        signedLayout.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,plan.Parts,stand,name)});
                        signedLayout.I=signedLayout.I.Concat(conversion.Entities).ToArray();
                        signedLayout.Get("types").I=plan.Parts.Select(p=>p.item.ID).ToArray();
                        Array.Resize(ref signedLayout.Get("belts").I,plan.Parts.Length);
                        foreach(int id in conversion.Entities)
                        { marks[id]=FactoryStock.Generation(f,id); hardware[dock.id].Add(id); }
                    }
                    r.Children.Add(signedLayout); signedLayout=null;
                }
                if(export && linkingEnd!=null)
                {
                    PlayerStock.Track(f,r,dock,linkingEnd);
                    linkingEnd=null;
                }
                lines.Add(r); IndexLine(r); before=null;
                if(fuelItem>0 && name==fuelRow && r.Get("feeds").I.Contains(fuelItem))
                {
                    if(ColdFusion()) coldStarts[fuelItem]=LinkCount(coldStarts,fuelItem)+1;
                    linkFailures.Remove(fuelItem); fuelRow=null; fuelItem=0;
                }
                if(export || row==null)
                    foreach(int id in r.Get("feeds").I)
                    {
                        linkedAt[id]=GameMain.gameTick;
                        OpenSource(id,export ? "tap" : "pad");
                    }
                if(name!=null && refusedKit.Remove(name)) Log("bag kit cleared row="+name);
                smallJobs.Clear(); lastPaid=GameMain.gameTick;
                if(!export) { lastRow=GameMain.gameTick; marginAt=0; powerWait.Remove(name); powerNeed.Remove(name); }
                if(!export && idleSince!=0) { idleSince=lastRow; idleReason=null; }
            }
            private static int Id(StationComponent h) { return h==null ? 0 : h.id; }
            private bool unboundHub;
            private StationComponent Station(int id)
            {
                StationComponent h;
                return id>0 && byStation.TryGetValue(id,out h) && !(unboundHub && h==hub) && Standing(h) ? h : null;
            }
            internal AutoBuilder Buyer { get { return job; } }
            private void SaveM54(BlockRecord r)
            {
                r.I=new[]{inletItem,widenItem,cubeShut ? 1 : 0,plantsFirst ? 1 : 0,spareD ? 1 : 0};
                r.T=new[]{cubeAt,widenAt,preferAt,nextGoalNote,rocketsAt,rocketsLeft,sailsLeft,openLeft};
                r.D=new[]{sprayGoal}; r.S=latched.ToArray();
                var q=r.Add("quantum");
                q.S=quantumPaid.ToArray();
                q.T=new[]{gasSampleAt,gasSampleCount};
                q.D=new[]{spareGas};
                if(quantumJob!=null) q.Add("order").S=new[]{quantumJob};
                if(sprayMachines!=null) r.Add("machines",sprayMachines);
                foreach(var t in sprayRows)
                {
                    var a=r.Add("spray",Id(t.Buyer),Id(t.Feed),t.Recipe.ID,t.Receipts,t.Shared ? 1 : 0,
                        t.Started ? 1 : 0,conversion==t ? 1 : 0);
                    a.T=new[]{t.Retry}; a.D=new[]{t.Base,t.Bonus};
                    a.Add("units",t.Machines);
                    if(t.PaidRail!=null)
                    {
                        var outlet=t.PaidRail.Filters.Single();
                        var rail=a.Add("rail",outlet.Key.inputFromSlot,outlet.Value);
                        rail.D=new[]{t.PaidRail.Inputs[1143]};
                        rail.Point("stand",t.Approach);
                    }
                    if(t.Addons!=null && (t.PaidRail!=null || conversion==t))
                    {
                        var heads=a.Add("heads");
                        heads.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,t.Addons,t.Approach,"coaters")});
                        ConstructionLedger.Read(heads.Bytes);
                    }
                    if(t.Entities!=null)
                    {
                        var proof=a.Add("installed",t.Entities);
                        proof.Bytes=FactoryStock.Proof(f,t.Entities);
                    }
                }
            }

            private LayoutPlanner.StationRow LiveRow(StationComponent h)
            {
                var e=f.entityPool[h.entityId];
                return new LayoutPlanner.StationRow(f.planet,e.pos,e.protoId,h.entityId);
            }
            private bool LoadSpray(BlockRecord a)
            {
                var buyer=Station(a.I[0]); var feed=Station(a.I[1]);
                var rail=a.Get("rail");
                if(buyer==null || a.I[1]>0 && feed==null) return false;
                var t=new SprayRow {Buyer=buyer,Feed=feed,Recipe=LDB.recipes.Select(a.I[2]),Receipts=a.I[3],
                    Shared=a.I[4]!=0,Started=a.I[5]!=0,Retry=a.T[0],Base=a.D[0],Bonus=a.D[1],
                    Machines=a.Get("units").I,Source=LiveRow(buyer)};
                var ids=hardware[buyer.id];
                foreach(int id in t.Machines)
                {
                    if(!ids.Contains(id) || FactoryStock.Generation(f,id)<=0) return false;
                    var e=f.entityPool[id]; var item=LDB.items.Select(e.protoId);
                    t.Source.Layout.Add(new BuildPreview {item=item,desc=item.prefabDesc,lpos=e.pos,recipeId=t.Recipe.ID});
                }
                // A spray quote uses just the machines and the positions and
                // products of the original input belts. Only accept signed IDs.
                foreach(int id in ids)
                {
                    int material;
                    if(laneIds.TryGetValue(id,out material) && f.entityPool[id].beltId>0)
                        t.Source.Belts.Add(new BuildPreview {lpos=f.entityPool[id].pos},material);
                }
                if(a.Get("heads")!=null) t.Addons=ConstructionLedger.Read(a.Get("heads").Bytes).Single().Parts;
                if(rail!=null)
                {
                    if(feed==null || t.Addons==null || rail.I[0]<0 || rail.I[0]>=feed.slots.Length ||
                        feed.slots[rail.I[0]].beltId<=0 || rail.I[1]!=1143) return false;
                    t.Generation=FactoryStock.Generation(f,feed.entityId);
                    if(t.Generation<=0) return false;
                    t.PaidRail=LiveRow(feed);
                    t.PaidRail.Filters.Add(new BuildPreview {inputFromSlot=rail.I[0]},1143);
                    t.PaidRail.Inputs[1143]=rail.D[0];
                    t.Approach=rail.Get("stand").Point();
                }
                var proof=a.Get("installed");
                if(proof!=null && (!FactoryStock.ValidProof(f,proof) || t.Addons==null ||
                    MissingHeads(t).Length!=0 || !t.Entities.SequenceEqual(proof.I))) return false;
                if(t.Started && (proof==null || rail==null || !feed.storage.Any(s=>s.itemId==1143))) return false;
                if((t.Started || a.I[6]!=0) && !SurfacePower.BookSpray(f,t.Machines,true)) return false;
                if(t.Started)
                {
                    int item=t.Recipe.Results[0];
                    used.Accumulate(1143,SprayLoad(t));
                    made.Accumulate(item,t.Bonus); extraOutput.Accumulate(item,t.Bonus);
                }
                if(a.I[6]!=0) conversion=t;
                sprayRows.Add(t);
                return true;
            }
            private void LoadM54(BlockRecord r)
            {
                if(r==null) return;
                inletItem=r.I[0]; widenItem=r.I[1]; cubeShut=r.I[2]!=0; plantsFirst=r.I[3]!=0; spareD=r.I[4]!=0;
                cubeAt=r.T[0]; widenAt=r.T[1]; preferAt=r.T[2]; nextGoalNote=r.T[3];
                rocketsAt=r.T[4]; rocketsLeft=r.T[5]; sailsLeft=r.T[6]; openLeft=r.T[7];
                sprayGoal=r.D[0]; latched.UnionWith(r.S);
                var q=r.Get("quantum");
                if(q!=null)
                {
                    quantumPaid.UnionWith(q.S);
                    if(q.Get("order")!=null) quantumJob=q.Get("order").S[0];
                    gasSampleAt=q.T[0]; gasSampleCount=q.T[1]; spareGas=q.D[0];
                }
                if(r.Get("machines")!=null) sprayMachines=r.Get("machines").I;
                foreach(var a in r.All("spray"))
                    if(!LoadSpray(a)) BlockRecord.Drop("spray buyer "+a.I[0]);
            }
            internal bool PowerAnchor(int grid,out int entity,out Vector3 at)
            {
                entity=0; at=Vector3.zero;
                var ps=f==null ? null : f.powerSystem;
                if(ps==null || ps.netPool==null || ps.nodePool==null || f.entityPool==null ||
                    grid<=0 || grid>=ps.netPool.Length) return false;
                var net=ps.netPool[grid];
                if(net==null || net.id!=grid || net.nodes==null || net.nodes.Count==0 || net.nodes[0]==null) return false;
                int node=net.nodes[0].id;
                if(node<=0 || node>=ps.nodePool.Length || ps.nodePool[node].networkId!=grid) return false;
                entity=ps.nodePool[node].entityId;
                if(entity<=0 || entity>=f.entityPool.Length || f.entityPool[entity].id!=entity ||
                    f.entityPool[entity].powerNodeId!=node) return false;
                at=f.entityPool[entity].pos;
                return true;
            }
            private int resumedAnchor;
            private Vector3 resumedAt;
            private long resumedTicket;
            private int AnchorGrid(int entity,Vector3 at)
            {
                var ps=f==null ? null : f.powerSystem;
                if(ps==null || ps.nodePool==null || ps.netPool==null || f.entityPool==null || entity<=0 ||
                    entity>=f.entityPool.Length || f.entityPool[entity].id!=entity || f.entityPool[entity].pos!=at) return 0;
                int node=f.entityPool[entity].powerNodeId;
                if(node<=0 || node>=ps.nodePool.Length || ps.nodePool[node].id!=node || ps.nodePool[node].entityId!=entity) return 0;
                int grid=ps.nodePool[node].networkId;
                return grid>0 && grid<ps.netPool.Length && ps.netPool[grid]!=null && ps.netPool[grid].id==grid ? grid : 0;
            }
            internal bool ResumePower(int plant,int entity,Vector3 at)
            {
                if(PowerTicket<=0) return false;
                int grid=AnchorGrid(entity,at);
                // AskPower starts a fresh eight-row allowance. Keep the restored counters and deadline.
                resumedAnchor=entity; resumedAt=at;
                resumedTicket=grid>0 ? PowerTicket : 0;
                askedHeat=plant==2204; askedPower=true; PowerResult=0; marginAt=0; next=GameMain.gameTick;
                Log("power request restored grid="+grid+" anchor="+entity+" rows="+orderRows+" until="+orderUntil);
                return true;
            }
            private void SaveEconomy(BlockRecord r)
            {
                r.I=new[]{setupRetries,surveyedLink,shoreCursor,measuredItem,previousStock,delivered,stoneMines,chokeTurn};
                r.T=new[]{reviewProcessors,gasKnown,lastCoal,valveAt,crackAt,reformAt,measuredAt,lastReading,measureUntil,lastOreSample,waitUntil,lastPostponed,nextLaunchLot,nextInletCheck,lastFusion};
                r.D=new[]{gasSupply,recycled,mixedOil};
                r.Add("B",filtered?1:0,valveShut?1:0,oilShut?1:0,gasShut?1:0,growing?1:0,waitExpired?1:0);
                r.Add("H",Id(measuredPad),Id(valve),Id(tubeBank));
                r.Times("added",addedAt);
                if(linkedAt.Count>0) r.Times("linkedAt",linkedAt);
                if(emptyUntil.Count>0) r.Times("emptyUntil",emptyUntil);
                r.Add("held",heldBuyers.Select(Id).ToArray());
                r.Add("early",early.Where(p=>p.Value>0 && FactoryStock.Generation(f,p.Key)==p.Value).Select(p=>p.Key).ToArray());
                r.Add("surveys").S=failedSurveys.ToArray();
                var power=r.Add("launchPower");
                power.T=new[]{WindSpent ? windFailed : 0L,lastRow,lastTrap,holdUntil,holdAgain,freezeUntil};
                power.S=powerWait.ToArray();
                var fuel=power.Add("fuelLinks",fuelItem);
                fuel.S=new[]{fuelRow ?? ""};
                fuel.T=new[]{rodQuiet,rodCycles,noLink};
                fuel.Counts("starts",coldStarts);
                fuel.Counts("failures",linkFailures);
                if(MeasuredRow) power.Add("measuredJob").T=new[]{jobStamp};
                SurfacePower.SaveYoung(f,power);
                if(askedPower) power.Add("stationRequest").T=new[]{PowerTicket};
                if(orderCause!=null || windHistory.Count!=0 || retryStation.Count!=0 || warming!=null || restPower>0)
                {
                    var orders=power.Add("orders",orderRows,heatFuel,measuredOrder ? 1 : 0);
                    orders.S=new[]{orderCause ?? "",warming ?? "",stationKind ?? ""};
                    orders.T=new[]{orderUntil,restPower,warmUntil,rodUntil};
                    orders.Add("wind").T=windHistory.ToArray();
                    if(warmingIds!=null) orders.Add("warming",warmingIds);
                    foreach(var pair in retryStation)
                    {
                        int n;
                        failedStation.TryGetValue(pair.Key,out n);
                        var entry=orders.Add("backoff",n);
                        string key;
                        entry.S=heldStation.TryGetValue(pair.Key,out key) ? new[]{pair.Key,key} : new[]{pair.Key};
                        entry.T=new[]{pair.Value};
                    }
                }
                power.I=new[]{windNodes,watchOrder ? 1 : 0};
                foreach(var p in powerNeed) { var e=power.Add("need"); e.S=new[]{p.Key}; e.T=new[]{p.Value}; }
                foreach(var p in plannerHold) { var e=power.Add("pause"); e.S=new[]{p.Key}; e.T=new[]{p.Value}; }
                foreach(var p in valveLocks) if(p.Value>GameMain.gameTick) power.Add("lock",Id(p.Key)).T=new[]{p.Value};
                power.Add("plans").S=lastPlans.ToArray();
                foreach(var p in smallJobs)
                    if(p.Value.Count>0) { var e=power.Add("jobs"); e.S=new[]{p.Key}; e.T=p.Value.ToArray(); }
                foreach(var p in launchInlets)
                {
                    var inlet=r.Add("inlet",Id(p.Key),p.Value,InletSetting(p));
                    long locked;
                    if(inletLocks.TryGetValue(p,out locked)) inlet.T=new[]{locked};
                }
                foreach(var h in fusionRows) r.Add("fusion",Id(h));
                if(fusionEntities!=null) r.Add("plants",fusionEntities);
                foreach(var p in postponed) { var a=r.Add("delay"); a.S=new[]{p.Key}; a.T=new[]{p.Value}; }
                foreach(var p in kitNeeds) { r.Counts("kit",p.Value); r.Children.Last().S=new[]{p.Key}; }
                foreach(var p in kitHistory) { r.Counts("history",p.Value); r.Children.Last().T=new[]{p.Key}; }
                if(job!=null && quoted==job) r.Add("quoted");
                foreach(var p in flows.Concat(suspended.Where(x=>x.Value!=null)
                    .Select(x=>new KeyValuePair<StationComponent,Flow>(Station(x.Key.I[0]),x.Value)).Where(x=>x.Key!=null)))
                {
                    var v=p.Value;
                    var a=r.Add("flow",Id(p.Key),v.Missing,v.Full);
                    a.S=new[]{v.Key}; a.T=new[]{v.Since,v.Seen,v.Online}; a.D=new[]{v.RefineryHydrogen};
                    if(v.Empty.Count>0) a.Times("empty",v.Empty);
                    a.Add("in",v.In); a.Add("out",v.Out);
                    a.Rates("rated",v.Rated); a.Rates("hunger",v.Hunger); a.Rates("idle",v.Idle);
                    a.Add("halt",halted.Where(x=>x.Value==v).Select(x=>x.Key).ToArray());
                }
                foreach(var p in minerRetry) r.Add("retry",Id(p.Key)).T=new[]{p.Value};
                foreach(var m in paidMiners)
                    if(m.Generation>0 && FactoryStock.Generation(f,m.Entity)==m.Generation)
                        r.Add("miner",m.Entity,m.Item).D=new[]{m.Rate};
                foreach(var l in oreLanes)
                {
                    var a=r.Add("lane",Id(l.Pad),l.Port,l.Item);
                    a.Point("stand",l.Stand);
                    a.Add("pieces",l.Ids.Select((id,i)=>FactoryStock.Generation(f,id)==l.Serial[i] ? id : 0).ToArray());
                }
                if(clearing!=null && salvage!=null)
                {
                    var a=r.Add("clear",salvage); a.T=new long[]{clearing.Main};
                    a.Bytes=FactoryStock.Proof(f,salvage);
                }
            }
            private void LoadEconomy(BlockRecord r)
            {
                early.Clear();
                if(r==null) return;
                setupRetries=r.I[0];
                surveyedLink=r.I[1];
                shoreCursor=r.I[2];
                measuredItem=r.I[3];
                previousStock=r.I[4];
                delivered=r.I[5];
                stoneMines=r.I[6];
                chokeTurn=r.I[7];
                reviewProcessors=r.T[0];
                gasKnown=r.T[1];
                lastCoal=r.T[2];
                valveAt=r.T[3];
                crackAt=r.T[4];
                reformAt=r.T[5];
                measuredAt=r.T[6];
                lastReading=r.T[7];
                measureUntil=r.T[8];
                lastOreSample=r.T[9];
                waitUntil=r.T[10];
                lastPostponed=r.T[11];
                nextLaunchLot=r.T[12];
                nextInletCheck=r.T[13];
                lastFusion=r.T[14];
                var power=r.Get("launchPower");
                if(power!=null && power.T.Length>=5)
                {
                    windFailed=power.T[0]; windRemoved=f==null ? 0 : GroundNews.Removals(f);
                    lastRow=power.T[1]; lastTrap=power.T[2]; holdUntil=power.T[3]; holdAgain=power.T[4];
                    powerWait.UnionWith(power.S.Where(k=>!string.IsNullOrEmpty(k)));
                    var measured=power.Get("measuredJob");
                    if(measured!=null && measured.T.Length==1 && measured.T[0]<=GameMain.gameTick) measuredJob=measured.T[0];
                    SurfacePower.LoadYoung(f,power);
                    var request=power.Get("stationRequest");
                    if(request!=null && request.T.Length>0) PowerTicket=request.T[0];
                    var orders=power.Get("orders");
                    if(orders!=null && orders.I.Length>=2 && orders.S.Length>=2 && orders.T.Length>=3)
                    {
                        orderRows=Math.Max(0,Math.Min(8,orders.I[0])); heatFuel=orders.I[1];
                        measuredOrder=orders.I.Length>2 && orders.I[2]!=0;
                        orderCause=string.IsNullOrEmpty(orders.S[0]) ? null : orders.S[0];
                        orderUntil=orders.T[0]; restPower=orders.T[1]; warmUntil=orders.T[2];
                        if(orders.T.Length>3) rodUntil=orders.T[3];
                        if(orders.S.Length>2 && (orders.S[2]=="fusion" || orders.S[2]=="thermal")) stationKind=orders.S[2];
                        var hot=orders.Get("warming");
                        if(hot!=null && hot.I.Length>=2 && hot.I.Length<=8 && !string.IsNullOrEmpty(orders.S[1]))
                        {
                            warmingIds=hot.I; warming=orders.S[1];
                            Log("power order warming resumed key="+warming+" until="+warmUntil);
                        }
                        var history=orders.Get("wind");
                        if(history!=null) foreach(long t in history.T.Take(60)) windHistory.Enqueue(t);
                        foreach(var entry in orders.All("backoff"))
                            if(entry.I.Length>0 && entry.T.Length>0 && entry.S.Length>0 && !string.IsNullOrEmpty(entry.S[0]))
                            {
                                retryStation[entry.S[0]]=entry.T[0];
                                if(entry.S.Length>1 && !string.IsNullOrEmpty(entry.S[1])) heldStation[entry.S[0]]=entry.S[1];
                                failedStation[entry.S[0]]=Math.Max(0,Math.Min(2,entry.I[0]));
                            }
                    }
                    windNodes=power.I.Length>0 ? power.I[0] : f==null || f.powerSystem==null ? 0 : f.powerSystem.nodeCursor;
                    watchOrder=power.I.Length>1 && power.I[1]!=0;
                    var fuel=power.Get("fuelLinks");
                    if(fuel!=null)
                    {
                        if(fuel.T.Length>=2) { rodQuiet=fuel.T[0]; rodCycles=fuel.T[1]; }
                        if(fuel.T.Length>2) noLink=fuel.T[2];
                        if(fuel.I.Length>0 && fuel.I[0]>0 && fuel.S.Length>0 && !string.IsNullOrEmpty(fuel.S[0]))
                        { fuelItem=fuel.I[0]; fuelRow=fuel.S[0]; }
                        if(fuel.Get("starts")!=null) fuel.Get("starts").Restore(coldStarts);
                        if(fuel.Get("failures")!=null) fuel.Get("failures").Restore(linkFailures);
                    }
                    if(power.T.Length>5) freezeUntil=power.T[5];
                    foreach(var e in power.Children)
                    {
                        if(e.Key=="plans")
                            foreach(string value in e.S.Take(10)) lastPlans.Enqueue(value);
                        if(e.T.Length==0) continue;
                        if(e.Key=="lock" && e.I.Length>0)
                        {
                            var station=Station(e.I[0]);
                            if(station!=null) valveLocks[station]=e.T[0];
                        }
                        else if(e.S.Length>0 && !string.IsNullOrEmpty(e.S[0]))
                        {
                            if(e.Key=="need") powerNeed[e.S[0]]=e.T[0];
                            if(e.Key=="pause") plannerHold[e.S[0]]=e.T[0];
                            if(e.Key=="jobs") smallJobs[e.S[0]]=new Queue<long>(e.T.Take(10));
                        }
                    }
                }
                gasSupply=r.D[0];
                recycled=r.D[1];
                mixedOil=r.D[2];
                filtered=r.Get("B").I[0]!=0;
                valveShut=r.Get("B").I[1]!=0;
                oilShut=r.Get("B").I[2]!=0;
                gasShut=r.Get("B").I[3]!=0;
                growing=r.Get("B").I[4]!=0;
                waitExpired=r.Get("B").I[5]!=0;
                measuredPad=Station(r.Get("H").I[0]);
                valve=Station(r.Get("H").I[1]);
                tubeBank=Station(r.Get("H").I[2]);
                r.Get("added").Restore(addedAt);
                if(r.Get("linkedAt")!=null) r.Get("linkedAt").Restore(linkedAt);
                if(r.Get("emptyUntil")!=null) { r.Get("emptyUntil").Restore(emptyUntil); WatchSources(); }
                heldBuyers.UnionWith(r.Get("held").I.Select(Station).Where(h=>h!=null));
                foreach(int id in r.Get("early").I)
                {
                    long stamp=FactoryStock.Generation(f,id);
                    if(stamp>0) early[id]=stamp;
                }
                failedSurveys.UnionWith(r.Get("surveys").S);
                foreach(var a in r.All("delay")) postponed[a.S[0]]=a.T[0];
                foreach(var a in r.All("kit")) a.Restore(kitNeeds[a.S[0]]=new Dictionary<int,int>());
                foreach(var a in r.All("history"))
                {
                    var bill=new Dictionary<int,int>(); a.Restore(bill);
                    kitHistory.Enqueue(new KeyValuePair<long,Dictionary<int,int>>(a.T[0],bill));
                    foreach(var p in bill) { int n; recent.TryGetValue(p.Key,out n); recent[p.Key]=n+p.Value; }
                }
                foreach(var a in r.All("inlet"))
                {
                    var h=Station(a.I[0]);
                    var pair=new KeyValuePair<StationComponent,int>(h,a.I[1]);
                    if(h!=null && h.storage!=null && h.storage.Any(s=>s.itemId==a.I[1]) && !launchInlets.Contains(pair))
                    {
                        launchInlets.Add(pair);
                        inletModes[pair]=a.I.Length>2 ? a.I[2] : InletSetting(pair);
                        if(a.T.Length>0) inletLocks[pair]=a.T[0];
                    }
                }
                foreach(var a in r.All("flow"))
                {
                    var h=Station(a.I[0]);
                    if(h==null) continue;
                    var v=flows[h]=new Flow { Key=a.S[0],Missing=a.I[1],Full=a.I[2],Since=a.T[0],Seen=a.T[1],
                        RefineryHydrogen=a.D[0],In=a.Get("in").I,Out=a.Get("out").I };
                    a.Get("rated").Accumulate(v.Rated); a.Get("hunger").Accumulate(v.Hunger); a.Get("idle").Accumulate(v.Idle);
                    v.Online=a.T.Length>2 ? a.T[2] : v.Since;
                    if(a.Get("empty")!=null) a.Get("empty").Restore(v.Empty);
                    else if(v.Missing>0) v.Empty[v.Missing]=v.Since;
                    foreach(int id in a.Get("halt").I) halted[id]=v;
                }
                foreach(var a in r.All("fusion"))
                {
                    var h=Station(a.I[0]);
                    if(h==null) continue;
                    var plants=hardware[h.id].Where(i=>f.entityPool[i].protoId==2211 && FactoryStock.Generation(f,i)>0).ToArray();
                    if(plants.Length<4 || plants.Length>8) { BlockRecord.Drop("fusion "+h.id); continue; }
                    SurfacePower.BindFusion(f,h,plants); fusionRows.Add(h);
                }
                if(r.Get("plants")!=null) fusionEntities=r.Get("plants").I;
                foreach(var a in r.All("retry")) if(Station(a.I[0])!=null) minerRetry[Station(a.I[0])]=a.T[0];
                var accepted=new HashSet<int>(hardware.Values.SelectMany(x=>x));
                foreach(var a in r.All("miner"))
                {
                    int id=a.I[0]; long stamp=FactoryStock.Generation(f,id);
                    if(accepted.Contains(id) && stamp>0) paidMiners.Add(new PaidMiner { Entity=id,Item=a.I[1],Generation=stamp,Rate=a.D[0] });
                }
                foreach(var g in paidMiners.GroupBy(m=>m.Item))
                    if(!lines.Any(l=>l.Get("made").I.Contains(g.Key) && l.Get("layout")!=null &&
                        (l.Get("layout").T[0]>0 || l.Get("layout").I.Any(id=>id<-1 || id>0 && !accepted.Contains(id) && !byEntity.ContainsKey(id)))))
                        made[g.Key]=g.Sum(m=>m.Rate);
                foreach(var a in r.All("lane"))
                {
                    var h=Station(a.I[0]); var ids=a.Get("pieces").I;
                    if(h==null || ids.Any(i=>!accepted.Contains(i) || FactoryStock.Generation(f,i)<=0)) continue;
                    oreLanes.Add(new OreLane { Pad=h,Port=a.I[1],Item=a.I[2],Ids=ids,Stand=a.Get("stand").Point(),
                        Serial=ids.Select(i=>FactoryStock.Generation(f,i)).ToArray(),Tower=FactoryStock.Generation(f,h.entityId) });
                }
            }
            private void ResumeEconomy(BlockRecord r)
            {
                if(r==null) return;
                if(r.Get("quoted")!=null) quoted=job;
                if(growing && dock!=null) setupGeneration=FactoryStock.Generation(f,dock.entityId);
                if(phase=="survey")
                {
                    var budget=QuotedGrid();
                    orePlan=(Raw ? PlanSolid(budget,budget.BlockGrid()) : MixedInlet(items[link])).GetEnumerator();
                }
                var a=r.Get("clear");
                if(phase!="clear" && !(phase=="kit" && a!=null)) return;
                if(a==null || !FactoryStock.ValidProof(f,a)) throw new System.IO.InvalidDataException("changed recovery");
                salvage=a.I; clearing=new SiteRecovery(f,(int)a.T[0],early,Retired);
                if(phase!="clear") return;
                float reach=actor.mecha.buildArea-2;
                if(salvage.Any(i=>(actor.position-f.entityPool[i].pos).magnitude>reach))
                    route=SurfaceWalk.Begin(actor,stand,p=>salvage.All(i=>(p-f.entityPool[i].pos).magnitude<=reach));
            }
            internal void SaveBlocks(BlockRecord r)
            {
                try { CheckTowers(true); }
                catch(Exception ex) { CampaignSave.Warn("tower changes",ex); }
                r.I=new[]{Standing(hub) ? hub.id : 0,Id(lean),lowRed ? 1 : 0,hubReady ? 1 : 0,trimmed ? 1 : 0,
                    yellowCount,lastYellow,steady ? 1 : 0,priorProcessors,receivedProcessors,advances,tapOrders,
                    siloItem,siloBatch,Id(yellow)};
                r.T=new[]{next,yellowStarted,lastProcessorSample,nextSiloLot,nextPadStock,unknownSince};
                r.Add("earlyShips",EarlyShipsMade,EarlyShipsWaiting).T=new[]{EarlyShipAt,EarlyShipUntil};
                foreach(var p in noRoute)
                {
                    var miss=p.Value;
                    var entry=r.Add("noRoute",p.Key,miss.Rounds,miss.Boxes);
                    if(miss.Pad!=null) { entry.S=new[]{miss.Pad}; entry.T=new[]{miss.Retry}; }
                    if(Running && miss.CountedAt==start) entry.Add("round").T=new[]{start};
                }
                if(stowAfter>GameMain.gameTick || stowNews>GameMain.gameTick)
                    r.Add("bag").T=new[]{stowAfter,stowNews};
                if(returnManifest || stowCause=="manifest") r.Add("returnManifest");
                r.Point("unknown",unknownPosition);
                if(plotOrigin.HasValue) r.Point("origin",plotOrigin.Value);
                foreach(var h in new[]{hub}.Concat(owned).Where(Standing).ToArray())
                {
                    int crew;
                    crews.TryGetValue(h,out crew);
                    var station=r.Add("station",h.id,h.entityId,h.gid,crew);
                    if(h!=hub && towers[h].Private.Count>0) station.Add("private",towers[h].Private.ToArray());
                    var proof=station.Add("proof",LiveParts(h));
                    if(h.id>0 && f.transport!=null && f.transport.stationPool!=null && h.id<f.transport.stationCursor &&
                        h.id<f.transport.stationPool.Length && f.transport.stationPool[h.id]==h && h.storage!=null)
                        try { proof.Bytes=FactoryStock.Proof(f,proof.I); }
                        catch(Exception ex) { BlockRecord.Drop("tower proof "+ex.Message); }
                    if(h.storage==null || h.entityId<=0 || h.entityId>=f.entityCursor) continue;
                    station.S=retryPads.Where(x=>x.Value==h).Select(x=>x.Key).ToArray();
                    station.Add("slots",h.storage.SelectMany(s=>new[]{s.itemId,s.max}).ToArray());
                    station.Point("position",f.entityPool[h.entityId].pos);
                }
                r.Children.AddRange(lines);
                r.Children.AddRange(losses);
                r.Children.AddRange(removals);
                if(privateHubSlots.Count>0) r.Add("private",privateHubSlots.ToArray());
                foreach(var p in bad) r.Point("bad",p);
                foreach(var p in cooldown) { var v=r.Add("cool"); v.S=new[]{p.Key}; v.T=new[]{p.Value}; }
                foreach(var p in attempts) r.Add("try",p.Value).S=new[]{p.Key};
                r.Add("window",yellowWindow.ToArray());
                // Consecutive belt IDs compress well separately from item IDs.
                // Preserve enumeration order because sampling deduplicates paths.
                r.Add("beltIds",laneIds.Keys.ToArray()).Add("items",laneIds.Values.ToArray());
                PlayerStock.SaveEnds(f,r);
                r.Section("land",SaveLand);
                r.Times("low",lowSince); r.Times("tapped",tapped); r.Times("wait",waiting);
                r.Section("economy",x=>SaveEconomy(x.Add("economy")));
                r.Section("production",x=>SaveM54(x.Add("production")));
                r.Section("imports",x=>imports.SaveImports(x.Add("imports")));
                if(Running && name!="Need" && name!="LandingSlot" && !(phase=="wind" && endPlans!=null && dock==null && job==null))
                    r.Section("work",SaveWork);
            }
            private void SaveWork(BlockRecord r)
            {
                var w=r.Add("work",Id(dock),link,failures,onHub ? 1 : 0,fleetTarget,tapping,configured,supplied ? 1 : 0);
                if(RowRetries>0) w.Add("rowRetries",RowRetries);
                if(unpoweredBoxes.Count>0) w.Add("unpoweredBoxes",unpoweredBoxes.ToArray());
                if(signedLayout!=null) w.Children.Add(signedLayout);
                if(repairing!=null) w.Add("repair",repairing.I[0],repairing.I[1]).Add("indices",repairIndices);
                if(project!=null && phase!="wind") w.Add("powerProject").S=new[]{project};
                w.S=new[]{name,phase}; w.T=new[]{start,resumeSetup,GameMain.gameTick,jobStamp,lastPaid}; w.Point("stand",stand);
                w.Add("items",items ?? new int[0]); w.Add("crew",crewStops.Select(Id).ToArray());
                if(taps!=null) foreach(var p in taps) w.Add("tap",p.Key,p.Value);
                if(linkingEnd!=null) linkingEnd.Save(w.Add("endLink"));
                if(endPlans!=null) foreach(var end in endPlans) end.Save(w.Add("endPlan"));
                foreach(var pair in provenEnds)
                {
                    try
                    {
                        var bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,pair.Value,stand,name)});
                        w.Add("endPath",pair.Key).Bytes=bytes;
                    }
                    catch(Exception ex) { CampaignSave.Warn("end path",ex); }
                }
                var layout=job==null ? null : job.SaveBlockJob(w.Add("job"));
                if(job!=null && loggedRemoval) w.Add("kitRemovalLogged");
                if(conversion!=null && conversion.PaidRail!=null) return;
                if(parts==null || parts.Length==0 || phase=="export" || phase=="visit" ||
                    phase=="wind" || phase=="coat" || phase=="recover") return;
                if(Repairing)
                {
                    if(layout!=null) w.Add("patch",parts.Select(p=>Array.IndexOf(layout,p)).ToArray());
                    return;
                }
                if(layout==null)
                {
                    layout=parts;
                    w.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,parts,stand,name)});
                    ConstructionLedger.Read(w.Bytes);
                }
                w.Add("parts",parts.Select(p=>Array.IndexOf(layout,p)).ToArray());
                foreach(var p in oreReceipts) if(Array.IndexOf(layout,p.Key)>=0) w.Add("ore",Array.IndexOf(layout,p.Key),p.Value);
                if(row==null) return;
                var a=w.Add("row",row.Layout.Select(p=>Array.IndexOf(layout,p)).ToArray());
                a.Rates("in",row.Inputs); a.Rates("out",row.Products);
                foreach(var p in row.Filters) a.Add("filter",Array.IndexOf(layout,p.Key),p.Value);
                foreach(var p in row.Belts) a.Add("belt",Array.IndexOf(layout,p.Key),p.Value);
                foreach(var p in row.LaunchTaps) a.Add("launch",Array.IndexOf(layout,p.Key),Array.IndexOf(layout,p.Value));
            }

            internal static BlockWorks RestoreBlocks(PlanetaryFreight p,BlockRecord r)
            {
                var f=p.factory;
                if(f==null || f.planet==null || f.entityPool==null || f.transport==null || f.transport.stationPool==null) return null;
                var former=new HashSet<int>(r.All("formerPart").SelectMany(c=>c.I));
                var valid=new Dictionary<int,StationComponent>();
                var accepted=new List<BlockRecord>();
                foreach(var s in r.All("station"))
                {
                    if(s.I.Length<4 || s.Get("proof")==null || s.Get("proof").I.Length==0 || s.Get("proof").I[0]!=s.I[1])
                    { BlockRecord.Drop("station proof"); continue; }
                    int id=s.I[0];
                    var h=id>0 && id<f.transport.stationCursor && id<f.transport.stationPool.Length ? f.transport.stationPool[id] : null;
                    if(h==null || h.id!=id || h.entityId!=s.I[1] || former.Contains(h.entityId) || h.gid!=s.I[2] || h.storage==null || h.slots==null ||
                        FactoryStock.Generation(f,h.entityId)<=0)
                    { BlockRecord.Drop("station "+id); continue; }
                    if(valid.ContainsKey(id)) continue;
                    if(!FactoryStock.ValidProof(f,s.Get("proof")))
                    {
                        // Something changed while nobody watched. The tower
                        // itself is still the same one in the same place.
                        var spot=s.Get("position");
                        if(spot==null || h.entityId>=f.entityCursor || f.entityPool[h.entityId].stationId!=id ||
                            (f.entityPool[h.entityId].pos-spot.Point()).sqrMagnitude>.01f)
                        { BlockRecord.Drop("station "+id); continue; }
                        Note("tower "+id+" changed while away");
                    }
                    valid.Add(id,h); accepted.Add(s);
                }
                StationComponent first;
                bool moved=!valid.TryGetValue(r.I[0],out first) || !p.owner.Owns(f.planet,first);
                if(moved && (first=p.ImportTower())==null) return null;
                var b=new BlockWorks(p,first);
                var earlyShips=r.Get("earlyShips");
                if(!moved && earlyShips!=null && earlyShips.I.Length>=2 && earlyShips.T.Length>=2)
                {
                    b.EarlyShipsMade=earlyShips.I[0]; b.EarlyShipsWaiting=earlyShips.I[1];
                    b.EarlyShipAt=earlyShips.T[0]; b.EarlyShipUntil=earlyShips.T[1];
                }
                // Do not replay the old tower's work on a replacement with the same local id.
                if(moved && !valid.ContainsKey(first.id)) b.unboundHub=true;
                foreach(var s in accepted)
                {
                    StationComponent h;
                    if(!valid.TryGetValue(s.I[0],out h)) continue;
                    if(h!=first) b.owned.Add(h);
                    b.RememberSettings(h);
                    if(s.Get("private")!=null) b.towers[h].Private.UnionWith(s.Get("private").I);
                    if(s.I[3]>0) b.crews.Add(h,s.I[3]);
                    b.hardware[h.id]=s.Get("proof").I.Skip(1).Where(i=>!former.Contains(i) && FactoryStock.Generation(f,i)>0).ToList();
                    foreach(int id in b.hardware[h.id]) b.marks[id]=FactoryStock.Generation(f,id);
                    foreach(var key in s.S) if(!b.retryPads.ContainsKey(key)) b.retryPads.Add(key,h);
                }
                if(!moved && r.Get("private")!=null) b.privateHubSlots.UnionWith(r.Get("private").I);
                b.LoadBlocks(r);
                foreach(var s in accepted)
                {
                    var slots=s.Get("slots");
                    var h=valid[s.I[0]];
                    if(slots!=null && ChangedSlot(h,slots.I,0,2)) b.YieldSlot(h,slots.I,0,2);
                }
                b.unboundHub=false;
                if(moved) { b.hubReady=false; Log("import tower "+r.I[0]+" replaced by "+first.id); }
                return b;
            }
            // Older saves list signed entities per tower, without the original
            // order. Recover geometry only from the parts we can still prove.
            private void LegacyLayout(BlockRecord line,StationComponent h,int[] signed)
            {
                int[] ids=signed.Skip(1).ToArray();
                if(ids.Length==0) return;
                var a=line.Add("layout",ids);
                a.T=new long[3];
                a.Add("types",ids.Select(id=>Marked(id) ? (int)f.entityPool[id].protoId : 0).ToArray());
                a.Add("belts",ids.Select(id=>laneIds.ContainsKey(id) ? laneIds[id] : 0).ToArray());
                if(ids.Any(id=>!Marked(id)))
                {
                    for(int i=0;i<ids.Length;i++) if(!Marked(ids[i])) ids[i]=-1;
                    Log("legacy gaps noted "+line.S[0]+" count="+ids.Count(id=>id==-1));
                    return;
                }
                var parts=new BuildPreview[ids.Length];
                var sys=f.factorySystem;
                for(int i=0;i<ids.Length;i++)
                {
                    var e=f.entityPool[ids[i]];
                    var item=LDB.items.Select(e.protoId);
                    var p=parts[i]=new BuildPreview {item=item,desc=item.prefabDesc,lpos=e.pos,lpos2=e.pos,
                        lrot=e.rot,lrot2=e.rot,parameters=new int[0],inputToSlot=1};
                    if(e.assemblerId>0) p.recipeId=sys.assemblerPool[e.assemblerId].recipeId;
                    if(e.labId>0) p.recipeId=sys.labPool[e.labId].recipeId;
                    if(e.minerId>0)
                    {
                        var mine=sys.minerPool[e.minerId];
                        if(mine.veinCount>0) p.parameters=mine.veins.Take(mine.veinCount).ToArray();
                    }
                    if(e.inserterId>0)
                    {
                        var arm=sys.inserterPool[e.inserterId];
                        var pose=sys.inserterPosePool[e.inserterId];
                        p.lpos2=pose.pos2; p.lrot2=pose.rot2; p.filterId=arm.filter;
                        p.inputOffset=arm.pickOffset; p.outputOffset=arm.insertOffset;
                        p.parameters=new[]{Math.Max(1,arm.stt/p.desc.inserterSTT)};
                    }
                    p.paramCount=p.parameters.Length;
                }
                for(int i=0;i<ids.Length;i++)
                {
                    var p=parts[i];
                    if(!p.desc.isBelt && !p.desc.isInserter) continue;
                    for(int slot=0;slot<2;slot++)
                    {
                        int other,remote; bool output;
                        f.ReadObjectConn(ids[i],slot,out output,out other,out remote);
                        if(other<=0 || FactoryStock.Generation(f,other)<=0) continue;
                        int k=Array.IndexOf(ids,other);
                        if(output)
                        {
                            if(k<0) p.outputObjId=other; else p.output=parts[k];
                            p.outputFromSlot=slot; p.outputToSlot=remote;
                        }
                        else
                        {
                            if(k<0) p.inputObjId=other; else p.input=parts[k];
                            p.inputToSlot=slot; p.inputFromSlot=remote;
                        }
                    }
                }
                a.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(f,parts,f.entityPool[h.entityId].pos,line.S[0])});
            }
            internal void LoadReport(System.Diagnostics.Stopwatch elapsed)
            {
                var layouts=lines.Select(l=>l.Get("layout")).Where(a=>a!=null).ToArray();
                Log("books load rows="+lines.Count+" parts="+layouts.Sum(a=>a.I.Count(id=>id!=-1))+
                    " owned="+FactoryStock.OwnedCount(f)+" gaps="+layouts.Sum(a=>a.I.Count(id=>id==0 || id<-1))+
                    ConstructionRecovery.BookJobs(f.gameData,f.planet.id)+" slotsPrivate="+towers.Values.Sum(m=>m.Private.Count)+
                    " ms="+elapsed.ElapsedMilliseconds);
            }
            private void LoadBlocks(BlockRecord r)
            {
                lean=Station(r.I[1]); lowRed=r.I[2]!=0; hubReady=r.I[3]!=0; trimmed=r.I[4]!=0;
                yellowCount=r.I[5]; lastYellow=r.I[6]; steady=r.I[7]!=0; priorProcessors=r.I[8];
                receivedProcessors=r.I[9]; advances=r.I[10]; tapOrders=r.I[11]; siloItem=r.I[12]; siloBatch=r.I[13];
                yellow=Station(r.I[14]); next=r.T[0]; yellowStarted=r.T[1]; lastProcessorSample=r.T[2];
                nextSiloLot=r.T[3]; nextPadStock=r.T[4]; unknownSince=r.T[5]; unknownPosition=r.Get("unknown").Point();
                var bag=r.Get("bag");
                returnManifest=r.Get("returnManifest")!=null;
                if(bag!=null && bag.T.Length>=2)
                {
                    stowAfter=Math.Min(bag.T[0],GameMain.gameTick+18000);
                    stowNews=Math.Min(bag.T[1],GameMain.gameTick+108000);
                }
                if(r.Get("origin")!=null) plotOrigin=r.Get("origin").Point();
                foreach(var line in r.All("line"))
                {
                    var h=Station(line.I[0]);
                    if(h==null) continue;
                    lines.Add(line);
                    var a=line.Get("layout");
                    if(a!=null) a.Children.RemoveAll(c=>c.Key=="original");
                    var zip=a==null ? null : a.Get("geometry");
                    if(zip!=null && a.Bytes.Length==0) try
                    {
                        a.Bytes=BlockRecord.InflateInner(zip.Bytes);
                        a.Children.Remove(zip);
                    }
                    catch(Exception ex) { BlockRecord.Drop("repair geometry "+ex.Message); }
                    string key=line.S[0];
                    if(line.I[2]!=0) installed.Add(key);
                    if(key=="Heat") heater=h;
                    if(key=="Kits") { kits=h; feeds.Add(Planetary); }
                    if(key=="Depot") depot=h;
                    if(key=="ColliderBank") colliderBank=h;
                    if(key=="ImportReserve") importBank=h;
                    if(key=="Chips") processors=h;
                    feeds.UnionWith(line.Get("feeds").I);
                    line.Get("made").Accumulate(made); line.Get("used").Accumulate(used);
                    line.Get("tap").Accumulate(tappedRate);
                }
                HasReader=installed.Contains("Study"); carbon=installed.Contains("Carbon");
                refined=installed.Contains("Refine") || installed.Contains("Reform"); secondOil=installed.Contains("RefineMore");
                bad.AddRange(r.All("bad").Select(v=>v.Point()));
                var former=new HashSet<int>(r.All("formerPart").SelectMany(c=>c.I));
                foreach(var pending in r.All("retireRow").Where(x=>x.S.Length==1 && x.I.Length>1 && x.T.Length==4))
                {
                    if(former.Contains(pending.I[0]) && pending.I[0]>0) continue;
                    for(int i=1;i<pending.I.Length;i++) if(former.Contains(pending.I[i])) pending.I[i]=0;
                    if(pending.Get("land")!=null) continue; // Never resume an obsolete land eviction.
                    TrackRemoval(pending);
                }
                losses.AddRange(r.All("loss").Where(x=>x.S.Length>0 && x.I.Length>=2 && x.T.Length>0 &&
                    x.Get("at")!=null && x.Get("at").D.Length==3).Take(64));
                foreach(var s in r.All("station"))
                {
                    if(s.I.Length<4 || Station(s.I[0])!=null || s.Get("position")==null) continue;
                    var line=r.All("line").FirstOrDefault(l=>l.I[0]==s.I[0]);
                    if(line!=null) RememberLoss(line,s.Get("position").Point(),s.I[2]>0 ? Stellar : Planetary);
                    else if(s.I[0]!=r.I[0] && s.I[2]>0 && s.Get("position").D.Length==3 &&
                        r.Get("imports")!=null && r.Get("imports").Get("land")!=null &&
                        r.Get("imports").Get("land").I.Contains(s.I[0]) && PlayerStock.Grown(f))
                        RememberLandingLoss(s.Get("position").Point(),Stellar);
                }
                foreach(var a in r.All("cool")) if(!cooldown.ContainsKey(a.S[0])) cooldown.Add(a.S[0],a.T[0]);
                foreach(var a in r.All("noRoute"))
                {
                    if(a.I.Length<3 || feeds.Contains(a.I[0])) continue;
                    var miss=new RouteMiss { Rounds=a.I[1],Boxes=a.I[2] };
                    if(a.S.Length>0 && a.T.Length>0) { miss.Pad=a.S[0]; miss.Retry=a.T[0]; }
                    var round=a.Get("round");
                    if(round!=null && round.T.Length>0) miss.CountedAt=round.T[0];
                    noRoute[a.I[0]]=miss;
                }
                foreach(var a in r.All("try")) if(!attempts.ContainsKey(a.S[0])) attempts.Add(a.S[0],a.I[0]);
                LoadLand(r.Get("land"));
                foreach(int value in r.Get("window").I) yellowWindow.Enqueue(value);
                var lanes=new Dictionary<int,int>();
                var belts=r.Get("beltIds");
                if(belts==null) r.Get("lanes").Restore(lanes);
                else
                {
                    var cargo=belts.Get("items").I;
                    for(int i=0;i<Math.Min(belts.I.Length,cargo.Length);i++)
                        if(!lanes.ContainsKey(belts.I[i])) lanes.Add(belts.I[i],cargo[i]);
                }
                var accepted=new HashSet<int>(hardware.Values.SelectMany(x=>x));
                foreach(var pair in lanes) if(accepted.Contains(pair.Key)) laneIds.Add(pair.Key,pair.Value);
                foreach(var line in lines.Where(l=>l.Get("layout")==null))
                {
                    var station=r.All("station").FirstOrDefault(s=>s.I.Length>0 && s.I[0]==line.I[0]);
                    if(station==null || station.Get("proof")==null) continue;
                    try { LegacyLayout(line,Station(line.I[0]),station.Get("proof").I); }
                    catch(Exception ex) { BlockRecord.Drop("legacy row "+ex.Message); }
                }
                foreach(var line in lines) IndexLine(line);
                PlayerStock.LoadEnds(f,r);
                foreach(var receipt in lines) if(receipt.Get("tail")!=null) PlayerStock.Track(f,receipt,Station(receipt.I[0]),null);
                r.Get("low").Restore(lowSince); r.Get("tapped").Restore(tapped); r.Get("wait").Restore(waiting);
                foreach(var missing in r.All("line").Where(l=>l.Get("tail")!=null && l.Get("tail").I.Length>=5 && Station(l.I[0])==null))
                {
                    tapped.Remove(missing.Get("tail").I[0]);
                    PlayerStock.Release(f,missing,true);
                }
                try { LoadEconomy(r.Get("economy")); }
                catch(Exception ex) { BlockRecord.Drop("economy "+ex.Message); }
                try { LoadM54(r.Get("production")); }
                catch(Exception ex) { BlockRecord.Drop("production "+ex.Message); }
                try { imports.LoadImports(r.Get("imports")); }
                catch(Exception ex) { BlockRecord.Drop("imports "+ex.Message); }
                try
                {
                    var w=r.Get("work");
                    if(w!=null)
                    {
                        LoadWork(w);
                        var saved=w.Get("powerProject");
                        if(saved!=null && saved.S.Length>0 &&
                            (saved.S[0]=="fusion" || saved.S[0]=="thermal" || saved.S[0]=="wind")) project=saved.S[0];
                    }
                }
                catch(Exception ex)
                {
                    BlockRecord.Drop("work "+ex.Message);
                    // Never count an interrupted bind as a return flight.
                    if(name=="MineFleet" || name=="GasFleet") returnManifest=true;
                    imports.DropFlight();
                    ClearBlockWork("interrupted");
                }
                try { ResumeEconomy(r.Get("economy")); }
                catch(Exception ex) { BlockRecord.Drop("resume "+ex.Message); }
            }
            private void LoadWork(BlockRecord w)
            {
                name=w.S[0]; phase=w.S[1]; start=w.T[0]; resumeSetup=w.T[1];
                if(w.T.Length>3) jobStamp=w.T[3];
                if(w.T.Length>4) lastPaid=w.T[4];
                if(w.T.Length>2) HoldClock(GameMain.gameTick-w.T[2]);
                if(w.Get("rowRetries")!=null) RowRetries=w.Get("rowRetries").I[0];
                if(w.Get("unpoweredBoxes")!=null) unpoweredBoxes.UnionWith(w.Get("unpoweredBoxes").I);
                signedLayout=w.Get("layout");
                if(Repairing)
                {
                    var repair=w.Get("repair");
                    repairing=lines.Single(l=>l.I[0]==repair.I[0] && l.I[1]==repair.I[1] && l.S[0]==name);
                    repairIndices=repair.Get("indices").I;
                    urgent.Add(repairing);
                    if(repairing.I[0]!=w.I[0]) throw new System.IO.InvalidDataException("repair dock");
                }
                if((phase=="manifest" || phase=="flight") && !imports.HasTrip)
                    throw new System.IO.InvalidDataException("missing trip");
                dock=Station(w.I[0]); link=w.I[1]; failures=w.I[2]; onHub=w.I[3]!=0;
                fleetTarget=w.I[4]; tapping=w.I[5]; configured=w.I[6]; supplied=w.I[7]!=0;
                if(w.I[0]!=0 && dock==null || phase=="limit" && (name=="Drone stock" ? lean : name=="Heat reserve" ? heater : valve)==null)
                    throw new System.IO.InvalidDataException("missing dock");
                if(phase=="setup") setupGeneration=FactoryStock.Generation(f,dock.entityId);
                stand=w.Get("stand").Point(); items=w.Get("items").I;
                crewStops.AddRange(w.Get("crew").I.Select(Station).Where(h=>h!=null));
                if(w.All("tap").Any()) taps=w.All("tap").Select(t=>new KeyValuePair<int,int>(t.I[0],t.I[1])).ToList();
                BuildPreview[] layout=null;
                if(!Repairing && name.StartsWith("Coat",StringComparison.Ordinal) && conversion==null)
                    throw new System.IO.InvalidDataException("missing coater buyer");
                if(conversion!=null && conversion.PaidRail!=null)
                {
                    if(dock!=conversion.Feed) throw new System.IO.InvalidDataException("spray feed");
                    row=conversion.PaidRail; setupGeneration=conversion.Generation;
                    if(dock.storage.Any(s=>s.itemId==1143)) configured=1;
                }
                if(w.All("endPlan").Any())
                {
                    endPlans=w.All("endPlan").Select(PlayerStock.End.Read).Where(e=>e!=null).ToArray();
                    if(endPlans.Length==0) endPlans=null;
                    foreach(var path in w.All("endPath")) try
                    { provenEnds[path.I[0]]=ConstructionLedger.Read(path.Bytes).Single().Parts; }
                    catch(Exception ex) { BlockRecord.Drop("end path "+ex.Message); }
                }
                if(w.Get("job")!=null) Start(AutoBuilder.LoadBlockJob(f,w.Get("job"),out layout),phase);
                loggedRemoval=w.Get("kitRemovalLogged")!=null;
                if(w.Get("endLink")!=null)
                {
                    linkingEnd=PlayerStock.End.Read(w.Get("endLink"));
                    if(job==null || linkingEnd==null || !linkingEnd.Same(f))
                        throw new System.IO.InvalidDataException("changed belt end");
                    job.ResumeEnd(linkingEnd);
                    if(!Repairing) GuardExport(job,linkingEnd,dock);
                }
                if(Repairing)
                {
                    parts=w.Get("patch").I.Select(i=>layout[i]).ToArray();
                    if(job==null || parts==null || repairIndices.Length!=parts.Length)
                        throw new System.IO.InvalidDataException("repair plan");
                    if(linkingEnd!=null) BindEndRepair();
                    return;
                }
                if(job!=null && w.Get("job").Get("destination")!=null) job.ResumeCircuit(Station(w.Get("job").Get("destination").I[0]),w.Get("job").Get("destination"));
                if(w.Bytes.Length!=0) layout=ConstructionLedger.Read(w.Bytes).Single().Parts;
                if(w.Get("parts")!=null) parts=w.Get("parts").I.Select(i=>layout[i]).ToArray();
                foreach(var v in w.All("ore")) if(FactoryStock.Generation(f,v.I[1])>0) oreReceipts[layout[v.I[0]]]=v.I[1];
                var a=w.Get("row");
                if(a==null) return;
                if(onHub) row=LiveRow(conversion==null ? hub : conversion.Feed);
                else row=new LayoutPlanner.StationRow(f.planet,parts.First(x=>x.desc.isStation).lpos,TowerItem,0);
                row.Layout.Clear(); row.Layout.AddRange(a.I.Select(i=>layout[i]));
                a.Get("in").Accumulate(row.Inputs); a.Get("out").Accumulate(row.Products);
                foreach(var v in a.All("filter")) row.Filters.Add(layout[v.I[0]],v.I[1]);
                foreach(var v in a.All("belt")) row.Belts.Add(layout[v.I[0]],v.I[1]);
                foreach(var v in a.All("launch")) row.LaunchTaps.Add(layout[v.I[0]],layout[v.I[1]]);
            }

            private void Filter()
            {
                foreach(var pair in row.Filters)
                {
                    int port=pair.Key.inputFromSlot;
                    int slot=Array.FindIndex(dock.storage,s=>s.itemId==pair.Value);
                    int belt=dock.slots[port].beltId;
                    if(slot<0 || PrivateSlot(dock,slot) || belt<=0 || !(StationFeed.OutputPort(f,dock,port,belt,0) ||
                        StationFeed.OutputPort(f,dock,port,belt,slot+1)))
                        throw new ProductionSiteUnavailable("missing outlet "+port);
                    lock(dock.storage) dock.slots[port].storageIdx=slot+1;
                }
                int drones=onHub ? 0 : Load(actor,dock,row.Tower.desc.stationMaxDroneCount,Drones);
                RememberSettings(dock);
                if(!onHub) crews[dock]=FullCrew;
                BeginReceipt();

                if(name=="Study") HasReader=true;
                if(name=="Refine" || name=="Reform") refined=true;
                if(name=="RefineMore") secondOil=true;
                if(name=="Carbon") carbon=true;
                if(name=="Heat") heater=dock;
                // Station kits leave through a bin.
                if(name=="Kits") { kits=dock; feeds.Add(Planetary); }
                if(name=="Depot") depot=dock;
                if(name=="ColliderBank") colliderBank=dock;
                if(name=="ImportReserve") importBank=dock;
                if(name=="Chips") processors=dock;
                installed.Add(name);
                if(name==quantumJob) quantumPaid.Add(name);
                RegisterProducer();
                if(name=="Fusion") CommissionFusion();
                if((feeds.Contains(6005) || project=="thermal") && (name=="Heat" || name=="Heat2"))
                {
                    if(name=="Heat") { trimmed=true; cooldown["Heat2"]=GameMain.gameTick+7200; }
                    if(project=="thermal" && row.Inputs.ContainsKey(heatFuel)) used.Accumulate(heatFuel,row.Inputs[heatFuel]);
                    RetryPower();
                }
                NoteSprayRow();
                FinishReceipt(row.Products.Keys);
                if(name=="Yellow" && yellow==null) { yellow=dock; yellowStarted=GameMain.gameTick; }
                foreach(var id in row.Products.Keys) AddFeed(id);
                Log(name+" active "+string.Join(",",row.Products.Select(p=>p.Key+"@"+p.Value))+" drones="+drones);
            }
            private long forecastDue=-1;
            internal void Sample()
            {
                imports.Sample();
                if(GameMain.gameTick%36000==0 && feeds.Contains(1802)) ReportFusion();
                if(GameMain.gameTick%600==0 && fusionRows.Count>0) SampleRods(GameMain.gameTick);
                if(measuredPad!=null) SampleInlet();
                InspectParts();
                if(GameMain.gameTick%600==0 && paidMiners.Count>0) RefreshOre();
                if(processors!=null && lastProcessorSample!=GameMain.gameTick &&
                    f.transport.GetStationComponent(processors.id)==processors)
                {
                    lastProcessorSample=GameMain.gameTick;
                    for(int i=0;i<processors.storage.Length;i++)
                    {
                        var slot=processors.storage[i];
                        if(slot.itemId!=1303) continue;
                        receivedProcessors+=Math.Max(0,slot.count-priorProcessors);
                        priorProcessors=slot.count;
                    }
                }
                if(yellow!=null && f.transport.GetStationComponent(yellow.id)==yellow)
                {
                    for(int i=0;i<yellow.storage.Length;i++)
                    {
                        var slot=yellow.storage[i];
                        if(slot.itemId!=6003) continue;
                        yellowCount+=Math.Max(0,slot.count-lastYellow);
                        lastYellow=slot.count;
                    }
                }
                if(forecastDue>=0 && GameMain.gameTick>forecastDue)
                {
                    long observed=forecastDue;
                    forecastDue=-1;
                    if(GameMain.gameTick-observed<3600) FinishDemand(observed);
                }
                if(GameMain.gameTick%3600!=0) return;
                ObserveDemand();
                if(yellow!=null)
                {
                    yellowWindow.Enqueue(yellowCount);
                    if(yellowWindow.Count>10)
                    {
                        int flow=yellowCount-yellowWindow.Dequeue();
                        // A full bin can cap output before a research change.
                        if(!steady && (flow>=295 || lastYellow>=295))
                        {
                            steady=true;
                            Log("Yellow qualified tenMinutes="+flow+" held="+lastYellow);
                        }
                    }
                }
                int foreign=0,total=0;
                var paths=new HashSet<int>();
                foreach(var pair in laneIds)
                {
                    int belt=f.entityPool[pair.Key].beltId;
                    if(belt<=0 || !paths.Add(f.cargoTraffic.beltPool[belt].segPathId)) continue;
                    var path=f.cargoTraffic.GetCargoPath(f.cargoTraffic.beltPool[belt].segPathId);
                    if(path==null) continue;
                    for(int i=0;i<path.pathLength;i++)
                    {
                        Cargo c; int index,offset;
                        if(!path.GetCargoAtIndex(i,out c,out index,out offset) || offset!=CargoPath.kCargoLeftMargin) continue;
                        total+=c.stack;
                        if(c.item!=pair.Value) foreign+=c.stack;
                    }
                }
                if(HasReader && GameMain.gameTick%36000==0)
                {
                    var study=owned.FirstOrDefault(h=>h.storage.Count(s=>s.itemId>=6001 && s.itemId<=6005)==5);
                    if(study!=null) Log("study topic="+GameMain.history.currentTech+" low="+
                        string.Join(",",study.storage.Where(s=>s.count<30).Select(s=>s.itemId+"x"+s.count))+
                        " collider="+GameMain.history.ItemUnlocked(2310)+" frame="+installed.Contains("Frame")+
                        " ring="+installed.Contains("Ring")+" greenTech="+GameMain.history.TechUnlocked(1705)+" job="+name);
                }
                Log("cargo="+total+" processors="+receivedProcessors+" foreign="+foreign+" yellow="+yellowCount+" ships="+(hub.idleShipCount+hub.workShipCount)+" "+
                    string.Join(" ",owned.Concat(new[]{hub}).Select(h=>h.id+"="+string.Join(",",h.storage.Where(s=>s.itemId>0).Select(s=>s.itemId+"x"+s.count)))));
            }
            private sealed class Block
            {
                internal string Key;
                internal int East,Count,West,More;
                internal bool Cascade;
                internal int[] Supply;
                internal Block(string key,int east,int count,int west=0,int more=0,bool combine=false)
                {
                    Key=key; East=east; Count=count; West=west; More=more; Cascade=combine;
                }
                internal Block(params int[] pad) { Supply=pad; Key="Pad"+pad[0]; }
            }
            private static readonly Block[] Schedule={
                // Station kits are the longest job. First the processors, turbines
                // and containers that every kit needs, then the tower and drone
                // workshops, and only then the rows for research.
                new Block("Import",59,7,65,5),new Block(1104,1301,1101),
                new Block("Chips",53,4,51,4,true),
                new Block(1201,1202),new Block("Turbine",97,4,98,2,true),
                new Block(1005,1000,1109,1114),
                new Block("Acid",24,3),new Block("Graphene",31,6),
                new Block("Container",99,2),new Block("Steel",63,6),
                new Block("Kits",93,1),new Block("Alloy",66,3),new Block("Thrusters",-1405,2),new Block("Drones",94,2),
                new Block("WindKits",-2203,2),new Block("Depot",0,0),
                new Block(1007),new Block(1006),new Block("Carbon",-1109,5),
                new Block("Red",-6002,3),new Block("Reform",16,3,121,3),
                new Block("Refine",16,6),new Block("Heat",0,8),
                new Block("Plastic",23,4),new Block("Organic",25,3),
                new Block(1112),new Block("Diamond",60,3),
                new Block("Yellow",26,2,27,4,true),new Block(6001,6002),new Block("Study",0,0),
                new Block("ImportReserve",0,0),new Block("Blue",-6001,3),
                // Yellow decides the hour of the collectors and of Green.
                new Block("Plastic2",23,4),new Block("Organic2",25,3),new Block("Yellow2",26,2,27,4,true),
                new Block("Glass",57,4),new Block("Prisms",-1111,2),new Block("Exciters",-1401,2),
                new Block("Bricks",-1108,2),new Block("RefineryKits",-2308,1),new Block("Boosters",-1406,2),
                new Block("GraphitePad",0,0){Supply=new[]{1109}},
                new Block("RefineMore",16,4),new Block("Well",0,0){Supply=new[]{1007}},new Block(1102),
                new Block("Nanotube",33,2),new Block("Broadband",37,2,36,5,true),new Block("Purple",55,6),
                new Block("TiGlass",57,2,30,3,true),new Block("TiCrystal",26,2),new Block("Casimir",28,2),
                new Block("Ring",103,2),new Block("Frame",80,2),new Block("QChip",38,7,52,2,true),
                new Block("Heat2",0,8),new Block("Deuterium",40,2),new Block("Strange",104,3),
                new Block("Green",101,2,102,8,true),
                new Block("SprayBase",106,1,107,1,true),new Block("Spray",108,1),
                new Block("Iron",1,8),new Block("Copper",3,6),new Block("Magnet",2,6),
                new Block("Coil",-1202,4),new Block("Gear",-1201,3),
                new Block("Circuit",-1301,4),new Block("Crack",58,4),new Block("Recycle",121,4,121,4)
            };
            internal bool Pending { get { return !feeds.Contains(6005) || LaunchPending || !GameMain.history.TechUnlocked(1523) &&
                GameMain.history.TechState(1523).curLevel<=1; } }
            private readonly Dictionary<string,long> cooldown=new Dictionary<string,long>();
            private readonly Dictionary<string,int> attempts=new Dictionary<string,int>();
            private double SharedTarget(int item)
            {
                double target=PlayerStock.Grown(f) && !needLaunchDuty ?
                    Math.Max(asking.At(item),Required(studyNeed,item)) : Required(totalNeed,item);
                return target>0 ? target : Math.Max(30,used.At(item));
            }
            private bool Covered(int item)
            {
                double rate=Delivery(item);
                return rate>0 && rate+.01>=SharedTarget(item);
            }
            private bool Fed(int item) { return feeds.Contains(item) || Covered(item); }
            // Silicon and titanium ingots from the person's own smelters. No
            // ore has to land for them, and no row has to melt it.
            private bool IngotsCovered { get { return PlayerStock.Active(f) && Covered(1105) && Covered(1106); } }
            private bool ImportStands { get { return installed.Contains("Import") || IngotsCovered; } }
            internal bool LandsOre { get { return ImportStands; } }
            private bool ingotsTold;
            private bool Produced(string key)
            {
                return installed.Contains(key) || PlayerStock.Active(f) && Schedule.Any(b=>b.Key==key && SharedProduct(b));
            }
            private readonly HashSet<string> skipped=new HashSet<string>();
            private bool Skip(string key,string cause)
            {
                if(skipped.Add(key)) Log("row not needed "+key+" cause="+cause);
                return true;
            }
            private bool WorkshopCovered(string key)
            {
                if(!PlayerStock.Active(f)) return false;
                if(PlayerStock.Grown(f))
                {
                    if(key=="Kits" && (Available(Planetary)>=6 || PlayerStock.Makes(f,Planetary))) return Skip(key,"towers");
                    if((key=="Drones" || key=="Depot" || key=="Thrusters") &&
                        (Available(Drone)>=20 || PlayerStock.Makes(f,Drone))) return Skip(key,"drones");
                }
                if(key=="WindKits")
                {
                    if(PlayerStock.Makes(f,2203) || Available(2203)>=40) return Skip(key,"turbines");
                    var grid=QuotedGrid();
                    if(grid.BlockReserve(grid.BlockGrid())>=2000000) return Skip(key,"grid");
                }
                if(key=="Depot" || key=="Drones" || key=="Thrusters")
                {
                    if(Covered(Drone) || Available(Drone)>=30 || PlayerStock.Makes(f,Drone) && Available(Drone)>=10)
                        return Skip(key,"drones");
                    if(key=="Thrusters" && installed.Contains("Drones") && !Wanted(1405) && Available(1405)>=30)
                        return Skip(key,"kit stock");
                }
                // A steel shelf can pay for buildings. StationKits itself
                // needs steel by drone until it has a real supplier.
                if(key=="Steel" && !Wanted(1103) && kits!=null && Available(1103)>=120) return Skip(key,"kit stock");
                if(key=="RefineryKits" && Available(2308)>=6) return Skip(key,"refineries");
                return false;
            }
            private bool OutsideOnly(Block b)
            {
                if(!PlayerStock.Active(f)) return false;
                if(WorkshopCovered(b.Key)) return true;
                if(b.Key=="Pad1005" && Covered(1114) && Covered(1109) && Covered(1116) &&
                    Covered(1117) && !Wanted(1005) && !Wanted(1000)) return Skip(b.Key,"finished chemicals");
                if(b.Key=="Refine" || b.Key=="RefineMore" || b.Key=="Reform" || b.Key=="Well" ||
                    b.Key=="Pad1007" || b.Key=="Ore1007")
                {
                    if(Covered(1114) && (Covered(1120) || Covered(6002) && !Wanted(1120)) && !Wanted(1007))
                        return Skip(b.Key,"oil supplied");
                }
                if(b.Supply!=null && b.Supply.Length>0 && (b.Key=="Ore1001" || b.Key=="Ore1005") && !Wanted(b.Supply[0]) &&
                    (b.Key=="Ore1001" ? Covered(1101) && (Covered(1102) || Covered(1202)) :
                        Covered(1116) && (Covered(1110) || !Wanted(1110))))
                    return Skip(b.Key,"finished goods");
                return false;
            }
            private bool SharedProduct(Block b)
            {
                if(OutsideOnly(b)) return true;
                if(!PlayerStock.Active(f) || b.East==0 || PadRecipe(b.East) || b.Key=="Import" || b.Key=="Kits" || b.Key=="RefineryKits") return false;
                if(b.East<0) return Covered(-b.East) && Skip(b.Key,"local supply");
                var recipe=LDB.recipes.Select(b.Cascade ? b.West : b.East);
                return recipe!=null && recipe.Results!=null && recipe.Results.Length>0 && recipe.Results.All(Covered) && Skip(b.Key,"local supply");
            }
            private bool Choose(Block b)
            {
                long until;
                if(HeldRow(b.Key) || cooldown.TryGetValue(b.Key,out until) && GameMain.gameTick<until) return false;
                if((b.Key=="Strange" || b.Key=="Deuterium") && (!GameMain.history.ItemUnlocked(2310) ||
                    !Produced("Frame") || !Produced("Ring"))) return false;
                if(b.Supply!=null && (OutsideOnly(b) || b.Supply.All(Covered))) return false;
                if(b.Key=="Pad1112") return !Fed(1112) && Fed(1115) &&
                    Boxes(1112).Any(x=>x.Find(f).GetItemCount(1112)>=500);
                if((b.Key=="SprayBase" || b.Key=="Spray") && (!Fed(6005) || !DysonResearch.HasCoater())) return false;
                if(b.Key=="Diamond" && !Fed(1115)) return false;
                if(b.Key=="Study") return !HasReader && Fed(6003) &&
                    (Fed(6001) && Fed(6002) || attempts.ContainsKey("Pad6001"));
                if(b.Key=="Well") return refined && !installed.Contains("Well") && DryInput(1007) && DryInput(1114);
                if(b.Key=="GraphitePad") return Fed(1115) && !installed.Contains(b.Key) &&
                    DryInput(1109) && Boxes(1109).Any();
                if(b.Key=="Pad1006" && !((HasReader && DryInput(1109) && !Boxes(1109).Any()) ||
                    !Fed(1109) && attempts.ContainsKey("Pad1005") && !Boxes(1109).Any() ||
                    Fed(1007) && LDB.recipes.Select(121)!=null && GameMain.history.RecipeUnlocked(121))) return false;
                if(b.Key=="Pad1102" && !Produced("Yellow2")) return false;
                if(b.Key=="Pad6001" && !Fed(6003)) return false;
                if(b.Supply!=null)
                {
                    var open=b.Supply.Where(i=>!Fed(i)).ToArray();
                    return open.Length>0 && !(open.Length==1 && open[0]==1000 &&
                        (feeds.Contains(6005) && HeldRow("Ore1000") ||
                         cooldown.TryGetValue("Ore1000",out until) && GameMain.gameTick<until));
                }
                // A full tank before the first buyers stand is no surplus. Burn
                // hydrogen only where its full outlet stops oil that is wanted.
                if(b.Key=="Heat" || b.Key=="Heat2")
                {
                    if(PlayerStock.Grown(f)) return false;
                    Flow line;
                    return refined && HasReader && !installed.Contains(b.Key) && !Fed(1126) && DryInput(1114) &&
                        halted.TryGetValue(1114,out line) && line.Full==1120 &&
                        (b.Key=="Heat" || heater!=null && heater.storage.Any(s=>s.itemId==1120 && s.count*5>s.max*4));
                }
                if(b.Key=="ImportReserve") return importBank==null && HasReader && kits!=null &&
                    Fed(1107) && Fed(1303) && Fed(1204) && Fed(1206);
                if(b.Key=="Kits" && kits!=null) return false;
                if(b.Key=="WindKits" && (kits==null || installed.Contains("WindKits"))) return false;
                if(b.Key=="Glass" || b.Key=="Prisms" || b.Key=="Exciters" || b.Key=="Bricks" || b.Key=="RefineryKits" ||
                    b.Key=="Boosters")
                    if(!HasReader || installed.Contains(b.Key)) return false;
                if(b.Key=="Depot") return depot==null && kits!=null && Fed(5001) && !WorkshopCovered(b.Key);
                if(b.Key=="TiCrystal" && !GameMain.history.RecipeUnlocked(28)) return false;
                if(SharedProduct(b)) return false;
                if(b.Key=="Plastic2" || b.Key=="Organic2" || b.Key=="Yellow2")
                {
                    if(!HasReader || installed.Contains(b.Key)) return false;
                    // Without oil a second line only shares the shortage.
                    if(b.Key=="Plastic2") return (steady || GameMain.gameTick-yellowStarted>72000) &&
                        (Supply(1114)>=used.At(1114) || GameMain.gameTick-yellowStarted>324000);
                    if(b.Key=="Organic2") return Produced("Plastic2");
                    return Produced("Organic2") && (steady || Covered(6003));
                }
                if(!Produced("Yellow2") && (b.Key=="Nanotube" || b.Key=="Broadband" || b.Key=="Purple" ||
                    b.Key=="TiCrystal" || b.Key=="TiGlass" || b.Key=="Ring" || b.Key=="Casimir" ||
                    b.Key=="QChip" || b.Key=="Strange" || b.Key=="Green")) return false;
                if(b.East<0)
                {
                    var recipe=LDB.recipes.dataArray.FirstOrDefault(r=>r!=null && r.Results!=null &&
                        r.Results.Length==1 && r.Results[0]==-b.East && GameMain.history.RecipeUnlocked(r.ID));
                    if(recipe==null) return false;
                    b.East=recipe.ID;
                }
                var e=LDB.recipes.Select(b.East);
                var w=b.West==0 ? null : LDB.recipes.Select(b.West);
                if(e==null || b.West>0 && w==null || !GameMain.history.RecipeUnlocked(e.ID) ||
                    w!=null && !GameMain.history.RecipeUnlocked(w.ID)) return false;
                if(b.Key=="Reform") return !installed.Contains("Reform") && Fed(1006) &&
                    Fed(1007) && !Fed(1126) && (!refined || DryInput(1114));
                if(b.Key=="Refine") return !refined && Fed(1007) && Produced("Red");
                if(b.Key=="Red") return !Produced("Red") && Fed(1007) && Fed(1109);
                if(b.Key=="Blue") return !installed.Contains("Blue") && Fed(1202) && Fed(1301) &&
                    (!Fed(6001) || HasReader && DryInput(6001));
                if(b.Key=="Crack" || b.Key=="Recycle") return false;
                if(b.Key=="Carbon") return !carbon && Fed(1006) && e.Items.Contains(1006) &&
                    (!Fed(1109) || DryInput(1109) && !Boxes(1109).Any());
                if(b.Key=="RefineMore") return HasReader && refined && !secondOil && DryInput(1114) && Produced("Red") &&
                    (!Fed(6005) || made.At(1007)+recycled>made.At(1114)+30);
                if(b.Key=="Steel") return (!Fed(1103) || sharedFeeds.Contains(1103) && !installed.Contains("Steel") &&
                    !Covered(1103)) && Fed(1303) && Fed(1101);
                int output=b.Cascade ? w.Results[0] : e.Results[0];
                if(b.Key=="Import" && w!=null && feeds.Contains(output) && !feeds.Contains(w.Results[0]))
                    output=w.Results[0];
                if(feeds.Contains(output) && !(sharedFeeds.Contains(output) && made.At(output)<=0 &&
                    (!Covered(output) || b.Key=="Import" && !ImportStands))) return false;
                if(b.Key=="Import")
                {
                    if(!IngotsCovered) return true;
                    if(!ingotsTold)
                    {
                        ingotsTold=true;
                        Log("row not needed Import cause=ingots silicon="+PlayerStock.Delivered(f,1105)+" titanium="+PlayerStock.Delivered(f,1106));
                        CompanionNews.Tell("skip.row",1106);
                    }
                    return false;
                }
                return e.Items.All(Fed) && (w==null || w.Items.All(i=>Fed(i) ||
                    b.Cascade && e.Results[0]==i));
            }
            // The old refineries can end in a belt without a free tile around
            // it. No tower beside them brings oil then. Three towers make it
            // from crude, and acid, graphene, containers and every later tower
            // wait for it.
            private Block OilRow(Block next)
            {
                if(HasReader || Fed(1114)) return null;
                int pad=Array.FindIndex(Schedule,b=>b.Supply!=null && b.Supply.Contains(1114));
                int at=next==null ? Schedule.Length : Array.IndexOf(Schedule,next);
                if(at<pad || at==pad && next.Supply.Any(i=>i!=1114 && !feeds.Contains(i)) || !OilClosed()) return null;
                foreach(var key in new[]{"Pad1007","Pad1006","Reform","Red","Refine"})
                {
                    var b=Schedule.First(x=>x.Key==key);
                    if(!Choose(b)) continue;
                    Log("oil from crude next="+key);
                    return b;
                }
                return null;
            }
            private bool OilClosed()
            {
                int tried;
                if(Covered(1114)) return false;
                if(feeds.Contains(1005) && feeds.Contains(1000) && attempts.TryGetValue("Pad1005",out tried) && tried>=3) return true;
                return !Boxes(1114).Any() && !Surplus(1114).Any(o=>
                    SurfaceSupply.ForLink(f.planet,o,false).TailOpen(o));
            }
            private int Fleet { get { return hub.idleShipCount+hub.workShipCount; } }
            internal int StaffedShips { get { return Fleet; } }
            // OpenBlocks binds the paid import hub. A replacement starts its own clock.
            internal long EarlyShipAt=GameMain.gameTick+216000,EarlyShipUntil;
            internal int EarlyShipsMade,EarlyShipsWaiting;
            // Every ship takes twenty alloy, and alloy from the old
            // smelters costs forty acid carried by hand.
            private int FleetGoal { get { return Fed(1303) && Fed(1204) && Fed(1107) ? 10 : 0; } }
            private int fleetTarget;
            // A ship earns its ten processors back within two minutes. Take
            // what the network can fund now, at least two at a time.
            private int FleetLot
            {
                get
                {
                    int need=Math.Min(10,hub.workShipDatas.Length)-Fleet;
                    int ready=(int)Math.Min(need,ImportAvailable(5002));
                    if(need<=0 || FleetGoal==0) return Math.Max(0,ready);
                    long boosters=ImportAvailable(1406);
                    int make=(int)Math.Min(need-ready,Math.Min(ImportAvailable(1303)/10,
                        Math.Min((ImportAvailable(1107)+5*boosters)/20,(ImportAvailable(1204)+5*boosters)/10)));
                    make=(int)Math.Min(make,ImportAvailable(1107)/10);
                    return ready+make>=Math.Min(2,need) ? ready+make : 0;
                }
            }
            private bool FleetDue()
            {
                long until;
                return GameMain.history.ItemUnlocked(5002) &&
                    (!cooldown.TryGetValue("Ships",out until) || GameMain.gameTick>=until) && FleetLot>0 &&
                    (!imports.YoungLanding || imports.SpareLanding(0,0,FleetLot));
            }
            private void Dispatch()
            {
                if(name=="ImportShips") { imports.Staff(fleetTarget); return; }
                if(!Near(hub)) return;
                int before=Fleet;
                StationSupply.SupplyCompanionShips(actor,hub,fleetTarget);
                if(EarlyShipsWaiting>0 && Fleet>before)
                {
                    int staffed=Math.Min(EarlyShipsWaiting,Fleet-before);
                    EarlyShipsWaiting-=staffed;
                    Log("early ships staffed n="+staffed+" fleet="+Fleet);
                }
                RememberSettings(hub);
                if(Fleet<fleetTarget) throw new ProductionSiteUnavailable("incomplete batch");
                FactoryStock.Changed(f);
                End("staffed "+Fleet);
            }
            // A paid link can start moving cargo before AutoBuilder finishes
            // checking the surrounding grid. Recover only actual receipts on
            // powered, supply-only pads with a live inbound belt.
            private readonly HashSet<int> sharedFeeds=new HashSet<int>();
            private void CheckExports()
            {
                if(sharedFeeds.Count!=0 || PlayerStock.Active(f))
                {
                    var local=new HashSet<int>();
                    var tails=new HashSet<int>();
                    foreach(var line in lines)
                    {
                        var t=line.Get("tail");
                        if(t!=null && t.I.Length>=5) sharedFeeds.Add(t.I[4]);
                        if(t==null && suspended.ContainsKey(line)) continue;
                        var products=line.Get("feeds");
                        if(products!=null && products.I!=null) (t==null ? local : tails).UnionWith(products.I);
                    }
                    foreach(int id in sharedFeeds.ToArray())
                    {
                        if(Delivery(id)>0) { AddFeed(id); continue; }
                        if(!local.Contains(id)) feeds.Remove(id);
                        if(!tails.Contains(id)) sharedFeeds.Remove(id);
                    }
                }
                foreach(var h in owned)
                {
                    if(h==null || h.storage==null || h.slots==null || h.id<=0 || h.id>=f.transport.stationCursor ||
                        suspended.Count>0 && suspended.Keys.Any(l=>l.I[0]==h.id) || h.storage.Any(s=>s.localLogic==ELogisticStorage.Demand) ||
                        f.transport.GetStationComponent(h.id)!=h || !Serviced(f,h)) continue;
                    for(int i=0;i<h.storage.Length;i++)
                    {
                        var s=h.storage[i];
                        if(s.itemId==0 || s.count<=0 || PrivateSlot(h,i) || s.localLogic!=ELogisticStorage.Supply ||
                            feeds.Contains(s.itemId) || sharedFeeds.Contains(s.itemId)) continue;
                        for(int k=0;k<h.slots.Length;k++)
                        {
                            var port=h.slots[k];
                            if(port.beltId<=0 || port.dir!=IODir.Input || port.storageIdx!=i+1) continue;
                            bool output; int other,slot;
                            f.ReadObjectConn(h.entityId,k,out output,out other,out slot);
                            if(output || other<=0 || other>=f.entityCursor || f.entityPool[other].id!=other ||
                                f.entityPool[other].beltId!=port.beltId) continue;
                            laneIds[other]=s.itemId;
                            AddFeed(s.itemId);
                            Log("received item="+s.itemId+" count="+s.count+" pad="+h.id+" belt="+other);
                            break;
                        }
                    }
                }
            }
            private int tapping;
            private sealed class Rates : Dictionary<int,double>
            {
                internal double At(int id)
                {
                    double value;
                    return TryGetValue(id,out value) ? value : 0;
                }
                internal void Accumulate(int id,double value) { this[id]=At(id)+value; }
                internal void Floor(int id,double value) { this[id]=Math.Max(At(id),value); }
            }
            // Nameplate flow and expected duty are separate. A research
            // lab is not a continuous 90/minute customer of every colour.
            private readonly Rates made=new Rates(),used=new Rates(),tappedRate=new Rates();
            private readonly Rates studyNeed=new Rates(),totalNeed=new Rates();
            private readonly Dictionary<int,Block> suppliers=new Dictionary<int,Block>();
            private readonly Dictionary<int,RecipeProto> formulas=new Dictionary<int,RecipeProto>();
            private readonly Dictionary<int,long> lowSince=new Dictionary<int,long>();
            private readonly Dictionary<int,long> addedAt=new Dictionary<int,long>();
            private int advances;
            private StationComponent importBank,colliderBank;
            private bool filtered;
            private int setupRetries;
            private void CountRecipe(BuildPreview unit,Rates output,Rates input)
            {
                if(unit.recipeId<=0) return;
                var r=LDB.recipes.Select(unit.recipeId);
                if(r==null) return;
                double cycles=LayoutPlanner.CyclesPerMinute(unit.item,r);
                for(int j=0;j<r.Items.Length;j++) input.Accumulate(r.Items[j],cycles*r.ItemCounts[j]);
                for(int j=0;j<r.Results.Length;j++) output.Accumulate(r.Results[j],cycles*r.ResultCounts[j]);
            }
            private double RawRate(BuildPreview unit)
            {
                var d=unit.desc;
                float speed=GameMain.history.miningSpeedScale;
                if(d.oilMiner && unit.paramCount>0)
                {
                    int vein=unit.parameters[0];
                    if(vein<=0 || vein>=f.veinCursor) return 0;
                    return ProductionSimulation.OilPerMinute(d.minerPeriod,speed,f.veinPool[vein].amount,
                        VeinData.oilSpeedMultiplier,0,0);
                }
                if(d.minerType==EMinerType.Water) return 50*speed;
                return d.veinMiner ? Math.Min(360,30d*speed*unit.paramCount) : 0;
            }
            // Keep the inputs alongside each commissioned product. The
            // station state can explain a shortfall before it costs a row.
            private sealed class Flow
            {
                internal string Key;
                internal int[] In,Out;
                internal int Missing,Full;
                internal double RefineryHydrogen;
                internal long Since,Online;
                internal readonly Dictionary<int,long> Empty=new Dictionary<int,long>();
                internal readonly Rates Rated=new Rates();
                // Running share of the last minutes spent waiting for each
                // input, and with a full output. A single look at the
                // slots misses a row that stands still between two drones.
                internal readonly Rates Hunger=new Rates();
                internal readonly Rates Idle=new Rates();
                internal long Seen;
                internal void Observe(long now,ICollection<int> dry,int full)
                {
                    // The first look stands for the minute before it.
                    double w=1-Math.Exp(-(Seen==0 ? 3600 : now-Seen)/18000d);
                    Seen=now;
                    foreach(int id in In) this.Hunger[id]=Hunger.At(id)+((dry.Contains(id) ? 1 : 0)-Hunger.At(id))*w;
                    foreach(int id in Out) this.Idle[id]=Idle.At(id)+((id==full ? 1 : 0)-Idle.At(id))*w;
                }
            }
            private readonly Dictionary<StationComponent,Flow> flows=new Dictionary<StationComponent,Flow>();
            private readonly Dictionary<int,Flow> halted=new Dictionary<int,Flow>();
            // Nominal rates belong in the ledger. A starved row has no
            // spare capacity for another buyer until its input recovers.
            private readonly Rates blockedRates=new Rates();
            private readonly Dictionary<int,Flow> blockedSource=new Dictionary<int,Flow>();
            private readonly Dictionary<string,Flow> hungry=new Dictionary<string,Flow>();
            private double gasSupply;
            private bool stopped;
            private int SlotCount(StationComponent h,int item)
            {
                int slot=Array.FindIndex(h.storage,s=>s.itemId==item);
                return slot<0 || PrivateSlot(h,slot) ? 0 : h.storage[slot].count;
            }
            private long inspectAt,lastInspection=-1;
            private readonly Queue<BlockRecord> inspection=new Queue<BlockRecord>();
            private readonly HashSet<BlockRecord> urgent=new HashSet<BlockRecord>();
            private readonly List<BlockRecord> losses=new List<BlockRecord>();
            private readonly Dictionary<BlockRecord,Flow> suspended=new Dictionary<BlockRecord,Flow>();
            private BlockRecord repairing;
            private int[] repairIndices;
            // Only the human dismantle event counts. Combat, salvage and id reuse also
            // invalidate receipts but never contribute to the player's decision.
            private readonly HashSet<int> lostTowerIds=new HashSet<int>();
            internal void PlayerRemoval(PlanetFactory at,int id)
            {
                if(at!=f || id<=0) return;
                if(byEntity.ContainsKey(id)) lostTowerIds.Add(id);
                BlockRecord line;
                if(partLines.TryGetValue(id,out line) && lines.Contains(line))
                {
                    var a=line.Get("layout");
                    int index=a==null ? -1 : Array.IndexOf(a.I,id);
                    if(index>=0) a.Add("taken",index).T=new[]{GameMain.gameTick};
                }
                foreach(var r in removals)
                    if(r.T.Length>=4 && GameMain.gameTick-r.T[3]<=7200 && Array.IndexOf(r.I,id,1)>0 &&
                        ++r.T[2]*3>r.T[1]*2) r.T[0]=GameMain.gameTick;
            }
            internal bool RemovalChoice(PlanetFactory site,string cue,long asked,string choice)
            {
                if(f==null || site!=f || choice!=null && choice!="keep" && choice!="restore") return false;
                bool found=false;
                foreach(var line in suspended.Keys)
                {
                    var a=line.Get("layout");
                    if(a==null || a.T.Length<3 || a.Bytes.Length==0 || a.Get("keep")!=null) continue;
                    if(cue=="repair.start")
                    {
                        if(line!=repairing || jobStamp>asked) continue;
                    }
                    else if(cue=="repair.wait")
                    {
                        var wait=a.Get("playerWait");
                        if(wait==null || wait.T.Length==0 || wait.T[0]>asked) continue;
                    }
                    else if((cue!="player.removes.mine" && cue!="player.removes.many") ||
                        !a.All("taken").Any(t=>t.T.Length>0 && t.T[0]<=asked && t.T[0]>=asked-3600)) continue;
                    if(choice==null) return true;
                    if(choice=="keep") a.Add("keep");
                    a.T[0]=GameMain.gameTick;
                    found=true;
                    Log("repair choice "+choice+" row="+line.S[0]+" asked="+asked);
                }
                return found;
            }
            // The limits of a job count working time, not the time the companion
            // spent with the person on a visit, a call or a pause.
            internal void HoldClock(long ticks)
            {
                if(ticks<=1800) return;
                if(start>0) clockStart=Math.Min(GameMain.gameTick,start+ticks);
                Log("job pause key="+name+" stamp="+jobStamp+" ticks="+ticks+" start="+start);
                if(stowStart>0) stowStart=Math.Min(GameMain.gameTick,stowStart+ticks);
            }
            private readonly List<BlockRecord> removals=new List<BlockRecord>();
            // Index only stores on paid receipts. PartGone clears the entry before an id can be reused.
            private readonly Dictionary<int,BlockRecord> removalStores=new Dictionary<int,BlockRecord>();
            private long stopsAt,boxesAt;
            private ILookup<int,MallStock.Box> removalBoxes;
            private bool loggedRemoval;
            private void ResetRemovalStock()
            {
                stops=null; removalBoxes=null;
                if(pricing!=null) pricing.Counts.Clear();
            }
            private void TrackRemoval(BlockRecord r)
            {
                removals.Add(r);
                for(int i=1;i<r.I.Length;i++)
                {
                    int id=r.I[i];
                    if(id<=0 || !GroundNews.Live(f,id)) continue;
                    var e=f.entityPool[id];
                    if(e.stationId>0 || e.storageId>0) removalStores[id]=r;
                }
                ResetRemovalStock();
            }
            private bool RemovalAccess(int id)
            {
                return id>0 && GroundNews.Live(f,id) && f.entityConnPool!=null && id<f.entityConnPool.Length/16 &&
                    !FactoryStock.Foreign(f,id) && FactoryStock.Generation(f,id)>0 && !JoinedByPlayer(id);
            }
            // What the last walk could not reach is not counted either. Otherwise
            // a kit waits for goods that it will not fetch.
            private bool ParkedStore(int id)
            {
                return removalStores.ContainsKey(id) && AutoBuilder.PickupParked(f,actor,id,GameMain.gameTick);
            }
            // Goods in the demand slots of such towers. No drone brings them to a
            // row any more, only the buyer of a kit can fetch them.
            private long RemovalBanks(int item)
            {
                if(removalStores.Count==0) return 0;
                long n=0;
                foreach(var h in Stops(item))
                {
                    BlockRecord pending;
                    if(h==null || h.storage==null || !removalStores.TryGetValue(h.entityId,out pending) ||
                        ParkedStore(h.entityId) || !RemovalTower(h,pending)) continue;
                    foreach(var slot in h.storage)
                        if(slot.itemId==item && slot.localLogic!=ELogisticStorage.Supply) n+=RemoteOreStation.Unreserved(slot);
                }
                return n;
            }
            private bool RemovalTower(StationComponent h,BlockRecord r)
            {
                int id=h.entityId;
                if(!HasReader || h.storage==null || h.slots==null || f.transport==null || f.transport.stationPool==null ||
                    h.id<=0 || h.id>=f.transport.stationCursor || h.id>=f.transport.stationPool.Length ||
                    f.transport.stationPool[h.id]!=h || !RemovalAccess(id) || f.entityPool[id].stationId!=h.id) return false;
                TowerMark mark;
                if(towers.TryGetValue(h,out mark) && mark.Private.Count!=0) return false;
                // An unfinished export pad stays registered and can be configured after queueing.
                int[] prior;
                if(r.I[0]>0)
                {
                    if(r.I[0]!=id || !Standing(h) || !settings.TryGetValue(h,out prior)) return false;
                }
                else
                {
                    var slots=r.Get("slots");
                    if(slots==null || slots.I.Length!=h.storage.Length || ChangedSlot(h,slots.I,0,1)) return false;
                    var stock=r.Get("refundStock");
                    if(stock==null) return false;
                    prior=stock.I; // Draining updates this after closing the slots.
                }
                if(prior.Length!=7+5*h.storage.Length || prior[0]!=h.id || prior[1]!=id || prior[2]!=h.gid) return false;
                for(int k=0;k<h.storage.Length;k++)
                {
                    int p=7+5*k;
                    var s=h.storage[k];
                    if(prior[p]!=s.itemId || prior[p+1]!=s.max || prior[p+2]!=(int)s.localLogic ||
                        prior[p+3]!=(int)s.remoteLogic || prior[p+4]!=s.keepMode) return false;
                }
                return true;
            }
            private IEnumerable<StationComponent> ReleasedTowers()
            {
                if(f.transport==null || f.transport.stationPool==null) yield break;
                foreach(int id in removalStores.Keys)
                {
                    if(byEntity.ContainsKey(id) || !GroundNews.Live(f,id)) continue;
                    int k=f.entityPool[id].stationId;
                    if(k<=0 || k>=f.transport.stationCursor || k>=f.transport.stationPool.Length) continue;
                    var h=f.transport.stationPool[k];
                    if(h!=null && h.entityId==id && h.id==k) yield return h;
                }
            }
            // Replace any ordinary mall entry with one live shelf per item, even for mixed boxes.
            private bool RemovalBox(int id)
            {
                return removalStores.ContainsKey(id) && !FactoryStock.Foreign(f,id);
            }
            private bool RemovalShelf(PlanetFactory at,StorageComponent box)
            {
                return HasReader && at==f && box.grids!=null && box.size<=box.grids.Length && removalStores.ContainsKey(box.entityId) &&
                    RemovalAccess(box.entityId);
            }
            private ILookup<int,MallStock.Box> RemovalBoxes()
            {
                if(removalBoxes!=null && boxesAt==GameMain.gameTick) return removalBoxes;
                boxesAt=GameMain.gameTick;
                var boxes=new List<MallStock.Box>();
                var fs=f.factoryStorage;
                if(fs==null || fs.storagePool==null) return removalBoxes=boxes.ToLookup(b=>b.Item);
                foreach(int id in removalStores.Keys)
                {
                    if(!GroundNews.Live(f,id)) continue;
                    int k=f.entityPool[id].storageId;
                    if(k<=0 || k>=fs.storageCursor || k>=fs.storagePool.Length) continue;
                    var box=fs.storagePool[k];
                    if(box==null || box.id!=k || box.entityId!=id || !RemovalShelf(f,box) || ParkedStore(id) ||
                        SurfaceWalk.UnreachableDepot(f,id)) continue;
                    var kinds=new HashSet<int>();
                    foreach(var g in box.grids)
                        if(g.itemId>0 && g.count>0 && kinds.Add(g.itemId))
                            boxes.Add(new MallStock.Box {Entity=id,Storage=k,Item=g.itemId,Shelf=true,Locker=RemovalShelf});
                }
                return removalBoxes=boxes.ToLookup(b=>b.Item);
            }
            internal IEnumerable<MallStock.Box> KitBoxes(IEnumerable<MallStock.Box> boxes)
            {
                if(removalStores.Count==0) return boxes;
                return boxes.Where(b=>!RemovalBox(b.Entity)).Concat(RemovalBoxes().SelectMany(group=>group));
            }
            private SurfaceWalk removalWalk;
            private BlockRecord walkOwner;
            private int walkIndex;
            private int[] nearParts=new int[1024];
            private void QueueRemoval(string key,IEnumerable<int> ids,long due,int empty=0,int total=0,int missing=0)
            {
                var paid=ids.Where(id=>id>0 && (Marked(id) || byEntity.ContainsKey(id) && FactoryStock.Generation(f,id)>0)).Distinct()
                    .OrderBy(id=>f.entityPool[id].inserterId>0 ? 0 : f.entityPool[id].stationId>0 ? 3 :
                        f.entityPool[id].beltId>0 ? 2 : 1).ThenByDescending(id=>f.entityPool[id].pos.sqrMagnitude).ToArray();
                if(paid.Length==0) return;
                var r=new BlockRecord {Key="retireRow",S=new[]{key},I=new[]{empty}.Concat(paid).ToArray(),
                    T=new[]{due,(long)total,(long)missing,GameMain.gameTick}};
                if(empty==0) foreach(int id in paid)
                {
                    int station=f.entityPool[id].stationId;
                    if(station>0)
                    {
                        var h=f.transport.GetStationComponent(station);
                        if(h!=null && h.storage!=null)
                        {
                            r.Add("slots",h.storage.Select(s=>s.itemId).ToArray());
                            int[] prior;
                            if(settings.TryGetValue(h,out prior) && towers.ContainsKey(h) && towers[h].Private.Count==0)
                                r.Add("refundStock",prior);
                        }
                    }
                    marks.Remove(id); partLines.Remove(id); laneIds.Remove(id);
                }
                TrackRemoval(r);
                Log("repair recycle row="+key+" parts="+paid.Length+" due="+due);
            }
            private void RetireRow(BlockRecord line,int total,int missing,bool mass)
            {
                var h=Station(line.I[0]);
                if(h==null) return;
                var a=line.Get("layout");
                bool shared=h==hub || lines.Any(l=>l!=line && l.I[0]==h.id);
                if(!shared && towers[h].Private.Count!=0)
                {
                    RememberLoss(line,towers[h].Position,towers[h].Proto);
                    GiveWay(line,true); return;
                }
                var ids=a.I.Where(id=>!shared || id!=h.entityId);
                List<int> paid;
                if(!shared && hardware.TryGetValue(h.id,out paid)) ids=ids.Concat(paid);
                QueueRemoval(line.S[0],ids,GameMain.gameTick+(mass && missing*3<=total*2 ? 36000 : 0),
                    0,mass ? total : 0,missing);
                GiveWay(line,false);
            }
            private bool JoinedByPlayer(int id)
            {
                for(int k=0;k<16;k++)
                {
                    bool output; int other,slot;
                    f.ReadObjectConn(id,k,out output,out other,out slot);
                    if(other<0 || other>0 && FactoryStock.Foreign(f,other)) return true;
                }
                var e=f.entityPool[id];
                if(e.beltId<=0) return false;
                var belt=f.cargoTraffic.beltPool[e.beltId];
                foreach(int k in new[]{belt.outputId,belt.backInputId,belt.leftInputId,belt.rightInputId})
                    if(k>0 && FactoryStock.Foreign(f,f.cargoTraffic.beltPool[k].entityId)) return true;
                // Sorter ends on a belt need not occupy any of the belt's sockets.
                int count=f.hashSystemStatic.GetEntitiesInAreaNonAlloc(e.pos,10,ref nearParts,f.entityPool);
                if(count>=nearParts.Length) return true;
                for(int i=0;i<count;i++)
                {
                    int other=nearParts[i];
                    if(other<=0 || !GroundNews.Live(f,other)) continue;
                    int k=f.entityPool[other].inserterId;
                    if(k<=0) continue;
                    var arm=f.factorySystem.inserterPool[k];
                    if((arm.pickTarget==id || arm.insertTarget==id) && FactoryStock.Foreign(f,other)) return true;
                }
                return false;
            }
            // Walk first, then recheck ownership and room before native dismantling.
            private bool TakeDown(int id,out bool walking)
            {
                walking=false; refundFree=-2;
                if(AutomationActor.Away || actor.package==null || actor.mecha==null || f.factorySystem==null ||
                    f.factoryStorage==null || f.cargoTraffic==null || f.powerSystem==null || FactoryStock.Generation(f,id)<=0) return false;
                var e=f.entityPool[id];
                bool far=farParts.Contains(id);
                float reach=Math.Min(far ? 60 : 8,actor.mecha.buildArea-2);
                if(reach<=0 || GameMain.sandboxToolsEnabled && GameMain.preferences.instantDismantle) return false;
                bool fits=RefundRoom(e);
                if(!fits && refundFree==-2) return false;
                bool needsChest=e.stationId>0 && !ChestReady();
                if(!fits || refundFree<4 || needsChest)
                {
                    RequestRoom(fits ? "removal" : "refund",id);
                    if(stowCause!=null || !fits || e.stationId>0 && refundFree<4) return false;
                }
                if((actor.position-e.pos).sqrMagnitude>reach*reach)
                {
                    removalWalk=SurfaceWalk.BeginApproach(actor,e.pos,Math.Min(far ? 30 : 5,reach/2),reach);
                    walking=true; return false;
                }
                var tool=NativeConstruction.RecoveryTool(actor,f);
                bool removed=tool!=null && FactoryStock.Generation(f,id)>0 && tool.DoDismantleObject(id);
                if(removed && needsChest) Log("bag removal without chest entity="+id+" free="+refundFree);
                return removed;
            }
            private BlockRecord checking;
            private int checkedThrough,checkedRevision,removeFrom;
            private BlockRecord preparedRemoval;
            private GroundNews.Bounds removalArea;
            private bool RecycleRow(long now)
            {
                if(AutomationActor.Away || f.hashSystemStatic==null) return false;
                var r=removals.FirstOrDefault(x=>x.T[0]<=now);
                if(r==null) return false;
                if(r.I[0]>0)
                {
                    StationComponent pad;
                    if(!byEntity.TryGetValue(r.I[0],out pad) || !Standing(pad) || towers[pad].Private.Count!=0 ||
                        pad.slots.Any(s=>s.beltId!=0) || lines.Any(l=>l.I[0]==pad.id))
                    { DropRemoval(r); return false; }
                }
                if(checking!=r || checkedRevision!=GroundNews.Revision(f) && removalArea.TouchedSince(f,checkedRevision))
                {
                    if(checking!=r) removeFrom=1;
                    checking=r; checkedThrough=1;
                    removalArea=new GroundNews.Bounds();
                }
                checkedRevision=GroundNews.Revision(f);
                int end=Math.Min(checkedThrough+24,r.I.Length);
                while(checkedThrough<end)
                {
                    int part=r.I[checkedThrough++];
                    if(part<=0 || FactoryStock.Generation(f,part)<=0) continue;
                    removalArea.Include(f.entityPool[part].pos);
                    int station=f.entityPool[part].stationId;
                    var saved=r.Get("slots");
                    var h=station>0 ? f.transport.GetStationComponent(station) : null;
                    if((h==null || saved==null || h.storage!=null && saved.I.SequenceEqual(h.storage.Select(s=>s.itemId))) &&
                        !JoinedByPlayer(part)) continue;
                    Log("player.changes.mine "+r.S[0]+" connected="+part);
                    CompanionNews.Tell("player.changes.mine",place:f.entityPool[part].protoId);
                    LeaveRemoval(r);
                    return true;
                }
                if(checkedThrough<r.I.Length) return true;
                if(preparedRemoval!=r)
                {
                    preparedRemoval=r;
                    var stock=r.Get("refundStock");
                    if(Draining(stock,now)) { preparedRemoval=null; r.T[0]=now+1800; return false; }
                    if(stock!=null && stock.I.Length>=2 && FactoryStock.Generation(f,stock.I[1])>0 &&
                        actor.package!=null && actor.package.grids!=null && f.factoryStorage!=null && f.factorySystem!=null &&
                        f.cargoTraffic!=null && f.powerSystem!=null)
                    {
                        var e=f.entityPool[stock.I[1]];
                        if(e.stationId>0 && (RefundRoom(e) ? refundFree<4 || !ChestReady() : refundFree==-1))
                        {
                            RequestRoom("removal",e.id);
                            if(stowCause!=null) return true;
                        }
                    }
                }
                while(removeFrom<r.I.Length && (FactoryStock.Generation(f,r.I[removeFrom])<=0 || passedParts.Contains(r.I[removeFrom]))) removeFrom++;
                if(removeFrom>=r.I.Length)
                {
                    int left=r.I.Skip(1).Count(i=>FactoryStock.Generation(f,i)>0);
                    if(left>0)
                    {
                        // Eight rounds without a single part take half an hour.
                        int rounds=removalRounds.TryGetValue(r,out rounds) ? rounds+1 : 1;
                        foreach(int i in r.I) { farParts.Remove(i); passedParts.Remove(i); }
                        if(rounds>8 && r.I[0]==0)
                        {
                            int stays=f.entityPool[r.I.Skip(1).First(i=>FactoryStock.Generation(f,i)>0)].protoId;
                            Log("repair recycle given up row="+r.S[0]+" left="+left+" item="+stays);
                            CompanionNews.Report("repair.left",stays,left,0,null);
                            LeaveRemoval(r);
                            return true;
                        }
                        removalRounds[r]=rounds;
                        removeFrom=1; r.T[0]=now+(600L<<Math.Min(6,rounds-1));
                        RemovalWaits(r,0,now);
                        return false;
                    }
                    DropRemoval(r); Log("repair recycled row="+r.S[0]); return true;
                }
                int id=r.I[removeFrom];
                if(f.entityPool[id].stationId>0 && r.Get("slots")!=null)
                {
                    var h=f.transport.GetStationComponent(f.entityPool[id].stationId);
                    var stock=r.Get("refundStock");
                    if(h==null || h.storage==null || h.slots==null ||
                        !r.Get("slots").I.SequenceEqual(h.storage.Select(s=>s.itemId)) ||
                        stock!=null && !stock.I.Skip(7).SequenceEqual(Settings(h).Skip(7)))
                    {
                        Log("player.changes.mine "+r.S[0]+" storage="+id);
                        CompanionNews.Tell("player.changes.mine",place:f.entityPool[id].protoId);
                        LeaveRemoval(r);
                        return true;
                    }
                }
                bool walking;
                try
                {
                    if(TakeDown(id,out walking))
                    {
                        removeFrom++; removalRounds.Remove(r);
                        checkedRevision=GroundNews.Revision(f);
                        if(id==r.I[0]) Log("end empty pad retired entity="+id);
                        return true;
                    }
                    if(walking) { walkOwner=r; return true; }
                    if(stowCause!=null) return true;
                    if(refundFree==-1 || refundFree>=0 && refundFree<4)
                    {
                        passedParts.Add(id); removeFrom++;
                        return true;
                    }
                }
                catch(ProductionSiteUnavailable ex) { RemovalUnreachable(r,ex.Message,now); return false; }
                RemovalWaits(r,id,now);
                r.T[0]=now+600;
                return false;
            }
            private readonly HashSet<int> farParts=new HashSet<int>(),passedParts=new HashSet<int>();
            private readonly Dictionary<BlockRecord,int> removalRounds=new Dictionary<BlockRecord,int>();
            private void DropRemoval(BlockRecord r)
            {
                foreach(int i in r.I) { farParts.Remove(i); passedParts.Remove(i); }
                removalRounds.Remove(r); removals.Remove(r);
                foreach(int id in r.I)
                {
                    BlockRecord owner;
                    if(removalStores.TryGetValue(id,out owner) && owner==r) removalStores.Remove(id);
                }
                ResetRemovalStock();
                if(checking==r) checking=null;
            }
            // The rest stays where it is and belongs to the person from now on.
            private void LeaveRemoval(BlockRecord r)
            {
                var stock=r.Get("refundStock");
                var old=stock==null ? null : stock.Get("before");
                var h=old==null || stock.I.Length<2 || f.transport==null ? null : f.transport.GetStationComponent(stock.I[0]);
                if(h!=null && h.storage!=null && h.entityId==stock.I[1] && FactoryStock.Generation(f,h.entityId)>0)
                    for(int k=0;k<h.storage.Length && 11+5*k<old.I.Length;k++)
                    {
                        int p=7+5*k;
                        var s=h.storage[k];
                        if(s.itemId>0 && s.itemId==old.I[p] && s.max==0 && old.I[p+1]>0)
                            f.transport.SetStationStorage(h.id,k,s.itemId,old.I[p+1],(ELogisticStorage)old.I[p+2],(ELogisticStorage)old.I[p+3],actor);
                    }
                if(r.I[0]==0) FactoryStock.HandOver(f,r.I);
                DropRemoval(r);
            }
            // No way up to this part. The game takes buildings down from anywhere within the building range, so
            // the second try stands further off. If that fails too, the other parts go first.
            private void RemovalUnreachable(BlockRecord r,string reason,long now)
            {
                int id=r==checking && removeFrom<r.I.Length ? r.I[removeFrom] : 0;
                bool again=id!=0 && farParts.Contains(id);
                int rounds;
                if(!removalRounds.TryGetValue(r,out rounds) || rounds<2)
                    Log("repair recycle unreachable row="+r.S[0]+" entity="+id+" far="+again+" reason="+reason);
                r.T[0]=now+(id!=0 ? 60 : 600);
                if(id==0) return;
                if(!again) { farParts.Add(id); return; }
                passedParts.Add(id); removeFrom++;
            }
            private long removalNews;
            private void RemovalWaits(BlockRecord r,int id,long now)
            {
                if(now<removalNews) return;
                removalNews=now+36000;
                int left=r.I.Skip(1).Count(i=>FactoryStock.Generation(f,i)>0);
                if(id==0) id=r.I.Skip(1).FirstOrDefault(i=>FactoryStock.Generation(f,i)>0);
                string text="";
                if(id>0)
                {
                    var e=f.entityPool[id];
                    text=" item="+e.protoId+" entity="+id;
                    if(e.stationId>0)
                    {
                        var h=f.transport.GetStationComponent(e.stationId);
                        if(h!=null && h.storage!=null) text+=" drones="+h.workDroneCount+" ships="+h.workShipCount+" slots="+
                            string.Join(",",h.storage.Where(s=>s.itemId>0).Select(s=>s.itemId+":"+s.count+":"+s.localOrder+":"+s.remoteOrder).ToArray());
                    }
                }
                Log("repair recycle waits row="+r.S[0]+" left="+left+text+" free="+refundFree+
                    " away="+Mathf.Sqrt(id>0 ? (actor.position-f.entityPool[id].pos).sqrMagnitude : 0)+" bag="+StudyCargo.FreeSlots(actor.package));
            }
            // Close the demand of a tower that is to go. For five minutes the
            // drones of the others may fetch what does not fit the bag.
            private bool Draining(BlockRecord stock,long now)
            {
                if(stock==null || stock.I.Length<7 || f.transport==null) return false;
                var h=f.transport.GetStationComponent(stock.I[0]);
                if(h==null || h.storage==null || h.entityId!=stock.I[1] || FactoryStock.Generation(f,h.entityId)<=0 ||
                    !stock.I.Skip(7).SequenceEqual(Settings(h).Skip(7))) return false;
                if(stock.T.Length==0)
                {
                    if(stock.Get("before")==null) stock.Add("before",Settings(h));
                    for(int k=0;k<h.storage.Length;k++)
                    {
                        var s=h.storage[k];
                        if(s.itemId>0) f.transport.SetStationStorage(h.id,k,s.itemId,0,ELogisticStorage.Supply,ELogisticStorage.None,actor);
                    }
                    stock.I=Settings(h);
                    stock.T=new[]{now+18000};
                    Log("bag tower closed entity="+h.entityId+" stock="+h.storage.Sum(s=>(long)s.count));
                }
                return now<stock.T[0] && h.storage.Any(s=>s.count>0) && !(RefundRoom(f.entityPool[h.entityId]) && refundFree>=4);
            }
            private bool RefundRoom(EntityData e)
            {
                refundFree=-2;
                var bag=actor.package;
                if(bag==null || bag.grids==null) return false;
                var room=new StorageComponent(bag.size) {bans=bag.bans};
                try
                {
                    Array.Copy(bag.grids,room.grids,bag.size);
                    Func<int,int,bool> fits=(item,count)=>{
                        int rest;
                        if(count<=0 || item>0 && room.AddItemStacked(item,count,0,out rest)==count) return true;
                        refundFree=-1;
                        return false;
                    };
                    if(!fits(e.protoId,1)) return false;
                    var sys=f.factorySystem;
                    if(e.stationId>0)
                    {
                        var h=f.transport.GetStationComponent(e.stationId);
                        if(h==null || h.entityId!=e.id || h.storage==null || h.workDroneCount+h.workShipCount>0 ||
                            h.storage.Any(s=>s.localOrder!=0 || s.remoteOrder!=0 || !fits(s.itemId,s.count)) ||
                            !fits(5001,h.idleDroneCount) || !fits(5002,h.idleShipCount) || !fits(1210,h.warperCount)) return false;
                    }
                    if(e.inserterId>0)
                    {
                        var arm=sys.inserterPool[e.inserterId];
                        if(!fits(arm.itemId,arm.itemCount)) return false;
                    }
                    if(e.beltId>0)
                    {
                        var b=f.cargoTraffic.beltPool[e.beltId];
                        var path=f.cargoTraffic.GetCargoPath(b.segPathId);
                        if(path==null || path.buffer==null) return false;
                        for(int i=Math.Max(0,b.segIndex-6);i<Math.Min(path.pathLength,b.segIndex+b.segLength+7);i++)
                        {
                            Cargo cargo; int id,off;
                            if(path.buffer[i]==250 && path.GetCargoAtIndex(i,out cargo,out id,out off) &&
                                !fits(cargo.item,cargo.stack)) return false;
                        }
                    }
                    if(e.storageId>0)
                    {
                        var box=f.factoryStorage.storagePool[e.storageId];
                        if(box==null || box.grids==null || box.grids.Any(g=>!fits(g.itemId,g.count))) return false;
                    }
                    if(e.tankId>0 && !fits(f.factoryStorage.tankPool[e.tankId].fluidId,f.factoryStorage.tankPool[e.tankId].fluidCount)) return false;
                    if(e.minerId>0 && !fits(sys.minerPool[e.minerId].productId,sys.minerPool[e.minerId].productCount)) return false;
                    if(e.assemblerId>0 || e.labId>0)
                    {
                        var m=sys.assemblerPool[e.assemblerId];
                        var lab=sys.labPool[e.labId];
                        var data=e.labId>0 ? lab.recipeExecuteData : m.recipeExecuteData;
                        if(data!=null)
                        {
                            for(int i=0;i<data.products.Length;i++)
                                if(!fits(data.products[i],e.labId>0 ? lab.produced[i] : m.produced[i])) return false;
                            for(int i=0;i<data.requires.Length;i++)
                                if(!fits(data.requires[i],(e.labId>0 ? lab.served[i] : m.served[i])+
                                    ((e.labId>0 ? lab.time : m.time)>0 ? data.requireCounts[i] : 0))) return false;
                        }
                        if(e.labId>0 && lab.researchMode && lab.matrixServed!=null)
                            for(int i=0;i<lab.matrixServed.Length;i++)
                                if(!fits(LabComponent.matrixIds[i],lab.matrixServed[i]/3600)) return false;
                    }
                    if(e.spraycoaterId>0)
                    {
                        var head=f.cargoTraffic.spraycoaterPool[e.spraycoaterId];
                        if(head.incItemId>0 && !fits(head.incItemId,head.incCount/LDB.items.Select(head.incItemId).HpMax)) return false;
                    }
                    if(e.fractionatorId>0)
                    {
                        var v=sys.fractionatorPool[e.fractionatorId];
                        if(!fits(v.fluidId,v.fluidInputCount+v.fluidOutputCount) || !fits(v.productId,v.productOutputCount)) return false;
                    }
                    if(e.siloId>0 && !fits(sys.siloPool[e.siloId].bulletId,sys.siloPool[e.siloId].bulletCount)) return false;
                    if(e.ejectorId>0 && !fits(sys.ejectorPool[e.ejectorId].bulletId,sys.ejectorPool[e.ejectorId].bulletCount)) return false;
                    if(e.powerGenId>0)
                    {
                        var g=f.powerSystem.genPool[e.powerGenId];
                        if(!fits(g.fuelId,g.fuelCount) || !fits(g.productId,(int)g.productCount) || !fits(g.catalystId,g.catalystCount)) return false;
                    }
                    refundFree=StudyCargo.FreeSlots(room);
                    return true;
                }
                finally { room.Free(); }
            }
            private bool HeldRow(string key)
            {
                if((key=="Refine" || key=="Reform") && PlayerStock.Grown(f) &&
                    imports.AwaitingGas && !DryInput(1114)) return true;
                Land v;
                return land.TryGetValue(key,out v) && v.Retry>GameMain.gameTick && PlayerStock.Grown(f) ||
                    PausedJob(key) || PowerBlocked(key) || LostRow(key);
            }
            // A row that is being taken down or mended returns its parts and its
            // place soon. One that is stuck must not keep its kind closed.
            private bool LostRow(string key)
            {
                long now=GameMain.gameTick;
                if(removals.Any(r=>r.I[0]==0 && r.T[1]==0 && r.S[0]==key && now-r.T[3]<36000)) return true;
                if(losses.Count==0 && suspended.Count==0) return false;
                return suspended.Keys.Any(l=>l.S[0]==key && !NoRoomFor(l,now)) ||
                    losses.Any(a=>a.S[0]==key && a.I[0]>=2 && now-a.T[0]<216000);
            }
            private static bool NoRoomFor(BlockRecord line,long now)
            {
                var a=line.Get("layout");
                var room=a==null ? null : a.Get("roomWait");
                return room!=null && room.T.Length>0 && now-room.T[0]>=108000;
            }
            private bool ClearedGround(string key,IEnumerable<BuildPreview> layout)
            {
                foreach(var loss in losses)
                {
                    if(loss.S[0]!=key) continue;
                    var radius=loss.Get("radius");
                    if(radius==null || radius.D.Length==0) continue;
                    Vector3 at=loss.Get("at").Point();
                    if(layout.Any(p=>(p.lpos-at).sqrMagnitude<=radius.D[0] ||
                        p.desc.isInserter && (p.lpos2-at).sqrMagnitude<=radius.D[0])) return true;
                }
                return false;
            }
            private void RememberLoss(BlockRecord line,Vector3 point,int proto)
            {
                RecordLoss(line,point,proto,false);
            }
            private void RecordLoss(BlockRecord line,Vector3 point,int proto,bool handed)
            {
                string kind=line.S[0];
                long now=GameMain.gameTick;
                var last=losses.LastOrDefault(record=>record.S[0]==kind);
                int count=handed ? last==null || last.I[0]>=2 ? 0 : last.I[0] :
                    last==null || last.I[0]>=2 && now-last.T[0]>=216000 ? 1 : last.I[0]+1;
                var outputs=line.Get("feeds");
                var loss=new BlockRecord {Key="loss",S=new[]{kind},T=new[]{now},
                    I=new[]{count,outputs==null ? 0 : outputs.I.FirstOrDefault()}};
                loss.Point("at",point);
                if(outputs!=null && outputs.I.Length>1) loss.Add("products",outputs.I.ToArray());
                if(handed)
                {
                    // The person's row goes on delivering. Its goods are missing
                    // only when the tower is gone or offers nothing for long.
                    var kept=Station(line.I[0]);
                    loss.Add("given",kept==null ? 0 : kept.entityId);
                    losses.Add(loss);
                    if(losses.Count>64) losses.RemoveAt(0);
                    return;
                }
                var a=line.Get("layout");
                if(a!=null && a.Get("taken")!=null && a.Bytes.Length!=0)
                {
                    try
                    {
                        var layout=ConstructionLedger.Read(a.Bytes).Single().Parts;
                        float radius=30+layout.Max(p=>(p.lpos-point).magnitude);
                        loss.Add("radius").D=new double[]{radius*radius};
                    }
                    catch(Exception ex) { BlockRecord.Drop("cleared plot "+ex.Message); }
                }
                losses.Add(loss);
                if(losses.Count>64) losses.RemoveAt(0);
                long until;
                cooldown.TryGetValue(kind,out until);
                cooldown[kind]=Math.Max(until,now+(count>=2 ? 216000 : 7200));
                bad.Add(point);
                if(bad.Count>64) bad.RemoveAt(0);
                if(handed || a!=null && a.Get("keep")!=null) return;
                Log("repair.yield "+kind+" count="+count+" place="+proto);
                CompanionNews.Tell("repair.yield",place:proto);
            }
            private void GiveWay(BlockRecord line,bool edited)
            {
                var h=Station(line.I[0]);
                if(h==null) return;
                var layout=line.Get("layout");
                int proto=layout==null ? f.entityPool[h.entityId].protoId : (int)layout.T[2];
                if(edited)
                {
                    // A handed-over row leaves our ledger before its tower disappears.
                    if(line.I.Length>2 && line.I[2]!=0 && line.Get("feeds")!=null && line.Get("feeds").I.Length>0 &&
                        !losses.Any(x=>x.S[0]==line.S[0] && x.T[0]==GameMain.gameTick))
                        RecordLoss(line,f.entityPool[h.entityId].pos,proto,true);
                    Log("player.changes.mine "+line.S[0]+" place="+proto);
                    if(layout==null || layout.Get("keep")==null) CompanionNews.Tell("player.changes.mine",place:proto);
                }
                else RememberLoss(line,f.entityPool[h.entityId].pos,proto);
                if(repairing==line)
                {
                    if(job!=null && job.ConstructionWork!=null && !job.Complete)
                    { job.ConstructionWork.Resume=false; job.ConstructionWork.Retiring=true; }
                    End("repair stopped");
                }
                if(line.Get("tail")!=null)
                {
                    if(line.Get("tail").I.Length>0) tapped.Remove(line.Get("tail").I[0]);
                    PlayerStock.Release(f,line,false);
                }
                if(h!=hub && !lines.Any(l=>l!=line && l.I[0]==h.id)) DropTower(h,towers[h],false);
                else
                {
                    lines.Remove(line);
                    if(!suspended.Remove(line)) AdjustLine(line,-1);
                    Flow flow;
                    if(flows.TryGetValue(h,out flow) && flow.Key==line.S[0]) flows.Remove(h);
                }
            }
            internal void NearbyRemoval(PlanetFactory at,Vector3 point)
            {
                if(at!=f || point==Vector3.zero) return;
                foreach(var line in suspended.Keys)
                {
                    var plan=line.Get("layout");
                    var h=Station(line.I[0]);
                    if(plan!=null && h!=null && ((towers[h].Position-point).sqrMagnitude<1600 ||
                        plan.All("gap").Any(g=>(g.Point()-point).sqrMagnitude<400)))
                        plan.T[0]=GameMain.gameTick+7200;
                }
            }
            private void UpgradePart(BlockRecord line,BlockRecord a,int i,StationComponent h)
            {
                if(a.Bytes.Length==0) return;
                UpgradeParts(line,a,i,h,ConstructionLedger.Read(a.Bytes).Single());
            }
            private void UpgradeParts(BlockRecord line,BlockRecord a,int first,StationComponent h,SavedWork plan)
            {
                int proto=0,count=0;
                bool recipes=false,ore=false;
                var types=a.Get("types").I;
                for(int k=first;k<a.I.Length && k<types.Length;k++)
                {
                    int id=a.I[k];
                    if(id<=0 || !Marked(id)) continue;
                    int next=f.entityPool[id].protoId;
                    if(!FactoryStock.Upgrade(types[k],next)) continue;
                    var part=plan.Parts[k];
                    part.item=LDB.items.Select(next); part.desc=part.item.prefabDesc;
                    proto=next; count++;
                    recipes|=part.recipeId>0 && part.desc.isAssembler;
                    ore|=part.desc.veinMiner || part.desc.oilMiner;
                }
                if(count==0) return;
                a.Bytes=ConstructionLedger.Write(new[]{plan});
                for(int k=first;k<a.I.Length && k<types.Length;k++) types[k]=plan.Parts[k].item.ID;
                if(recipes) RepriceRow(line,a,h,plan);
                if(ore) RefreshOre();
                Log("player.upgrades.mine "+line.S[0]+" place="+proto+" count="+count);
                CompanionNews.Tell("player.upgrades.mine",count:count,place:proto);
            }
            // A cascade has no outside supply or outlet for its intermediate.
            // Either side can run out of machines, including the whole first stage.
            private void SharedRates(BlockRecord line,BlockRecord a,SavedWork plan,Rates output,Rates input)
            {
                var spec=Schedule.Concat(LaunchSchedule).Concat(LaunchCopies).FirstOrDefault(b=>b.Cascade && b.Key==line.S[0]);
                var secondOut=new Rates(); var secondIn=new Rates();
                for(int i=0;i<plan.Parts.Length;i++)
                {
                    if(a.I[i]==-1) continue;
                    var p=plan.Parts[i];
                    if(spec!=null && p.recipeId==spec.West) CountRecipe(p,secondOut,secondIn);
                    else CountRecipe(p,output,input);
                }
                if(spec==null) return;
                int middle=LDB.recipes.Select(spec.East).Results[0];
                double available=output.At(middle),need=secondIn.At(middle);
                double first=available>0 ? Math.Min(1,need/available) : 0;
                double second=need>0 ? Math.Min(1,available/need) : 0;
                foreach(int id in input.Keys.ToArray()) input[id]*=first;
                foreach(int id in output.Keys.ToArray()) output[id]*=first;
                foreach(var p in secondIn) input.Accumulate(p.Key,p.Value*second);
                foreach(var p in secondOut) output.Accumulate(p.Key,p.Value*second);
            }
            private void RepriceRow(BlockRecord line,BlockRecord a,StationComponent h,SavedWork plan)
            {
                    var output=new Rates(); var input=new Rates();
                    bool shared=a.Get("sharedRecipes")!=null;
                    if(shared) SharedRates(line,a,plan,output,input);
                    else for(int k=0;k<plan.Parts.Length;k++) if(a.I[k]!=-1) CountRecipe(plan.Parts[k],output,input);
                    var products=line.Get("feeds").I;
                    double fraction=1;
                    foreach(var p in input)
                        if(output.ContainsKey(p.Key) && !products.Contains(p.Key) && p.Value>0)
                            fraction=Math.Min(fraction,output.At(p.Key)/p.Value);
                    var supply=line.Get("made");
                    Flow flow;
                    if(!flows.TryGetValue(h,out flow)) suspended.TryGetValue(line,out flow);
                    for(int j=0;j<supply.I.Length;j++)
                    {
                        int item=supply.I[j];
                        double rate=fraction*Math.Max(0,output.At(item)-input.At(item));
                        double change=rate-supply.D[j];
                        if(!suspended.ContainsKey(line)) made.Accumulate(item,change);
                        if(flow!=null && flow.Rated.ContainsKey(item)) flow.Rated.Accumulate(item,change);
                        supply.D[j]=rate;
                    }
                    var duty=line.Get("used");
                    for(int j=0;j<duty.I.Length;j++)
                    {
                        int item=duty.I[j];
                        if(!shared && !input.ContainsKey(item)) continue;
                        double rate=Math.Max(0,input.At(item)-output.At(item));
                        if(!suspended.ContainsKey(line)) used.Accumulate(item,rate-duty.D[j]);
                        duty.D[j]=rate;
                    }
                    if(!shared) return;
                    var kept=products.Where(id=>output.At(id)>0).ToArray();
                    line.Get("feeds").I=kept;
                    if(line.S[0]=="Import" && products.Contains(1106) && !kept.Contains(1106))
                        Log("Import lost output=1106 silicon="+kept.Contains(1105));
                    foreach(int id in products.Except(kept))
                        if(!lines.Any(l=>!suspended.ContainsKey(l) && l.Get("feeds").I.Contains(id)))
                        { feeds.Remove(id); addedAt.Remove(id); }
                    if(flow!=null && flow.Key==line.S[0])
                    {
                        // TurnCube indexes the first output of an active flow.
                        if(kept.Length==0)
                        {
                            if(suspended.ContainsKey(line)) suspended[line]=null;
                            else flows.Remove(h);
                        }
                        else flow.Out=kept;
                        flow.In=flow.In.Where(id=>input.At(id)>0).ToArray();
                        if(flow.RefineryHydrogen>0) flow.RefineryHydrogen=Math.Max(0,output.At(1120)-input.At(1120));
                    }
                    if(line.D.Length==2 && (line.S[0]=="Recycle" || line.S[0]=="Reform"))
                    {
                        double extra=line.S[0]=="Recycle" ? 0 : Math.Max(0,output.At(1114)-input.At(1114)-input.At(1007));
                        double total=line.S[0]=="Recycle" ? supply.D.Sum() : extra;
                        if(!suspended.ContainsKey(line)) { recycled+=total-line.D[0]; mixedOil+=extra-line.D[1]; }
                        line.D[0]=total; line.D[1]=extra;
                    }
                    foreach(var spray in sprayRows.Where(t=>t.Buyer==h).ToArray())
                    {
                        int item=spray.Recipe.Results[0];
                        double load=SprayLoad(spray),prior=spray.Base;
                        spray.Base=fraction*Math.Max(0,output.At(item)-input.At(item));
                        if(spray.Started)
                        {
                            used.Accumulate(1143,SprayLoad(spray)-load);
                            double bonus=prior>0 ? spray.Bonus*spray.Base/prior : 0;
                            double change=bonus-spray.Bonus;
                            made.Accumulate(item,change); extraOutput.Accumulate(item,change);
                            if(flow!=null) flow.Rated.Accumulate(item,change);
                            spray.Bonus=bonus;
                        }
                        if(spray.Base==0 && spray!=conversion) sprayRows.Remove(spray);
                    }
            }
            // An unusually large layout can span multiple ticks. Keep the
            // cursor on the receipt itself so unrelated removals cannot shift it.
            private BlockRecord inspecting;
            private readonly List<int> inspectRecipes=new List<int>();
            internal long LastCompletedRow { get { return lastRow; } }

            private bool RecipeEdit(BuildPreview part,int id)
            {
                if(part.recipeId<=0 || !part.desc.isAssembler && !part.desc.isLab || !FactoryStock.Foreign(f,id)) return false;
                var fit=FitsGap(part,id);
                return fit==GapFit.Changed || fit==GapFit.Blank;
            }

            private bool RestoreRecipe(BlockRecord line,BlockRecord a,SavedWork plan,int i,int id,StationComponent h)
            {
                var p=plan.Parts[i];
                if(p.recipeId<=0 || !p.desc.isAssembler && !p.desc.isLab || f.entityPool[id].protoId!=p.item.ID ||
                    !FactoryStock.Foreign(f,id) || FitsGap(p,id)!=GapFit.Ready ||
                    removals.Any(r=>Array.IndexOf(r.I,id,1)>0) || !ConstructionRecovery.Adopt(f,plan,p,id)) return false;
                FillGap(line,a,p,i,id,h);
                Log("recipe restored row="+line.S[0]+" entity="+id+" recipe="+p.recipeId);
                return true;
            }

            // Released arms are never repaired. Watch only their original source
            // and a live destination belt still signed by this row.
            private void RememberOutput(BlockRecord a,BuildPreview p,int id)
            {
                if(!p.desc.isInserter || p.input==null || p.output==null || !p.output.desc.isBelt ||
                    !GroundNews.Live(f,id)) return;
                var sys=f.factorySystem;
                int k=f.entityPool[id].inserterId;
                if(sys==null || sys.inserterPool==null || k<=0 || k>=sys.inserterCursor || k>=sys.inserterPool.Length) return;
                var arm=sys.inserterPool[k];
                if(arm.id!=k || arm.entityId!=id || arm.pickTarget<=0) return;
                var pos=p.input.lpos;
                a.Add("sharedArms",id,arm.pickTarget,p.filterId).D=new double[]{pos.x,pos.y,pos.z};
            }

            private bool MixedOutput(BlockRecord line,BlockRecord a)
            {
                var sys=f.factorySystem;
                if(sys==null || sys.inserterPool==null || f.entityPool==null) return false;
                foreach(var saved in a.All("sharedArms"))
                {
                    if(saved.I.Length<3 || saved.D.Length!=3) continue;
                    int id=saved.I[0],source=saved.I[1];
                    if(id<=0 || source<=0 || id>=f.entityCursor || source>=f.entityCursor ||
                        !GroundNews.Live(f,id) || !GroundNews.Live(f,source)) continue;
                    var machine=f.entityPool[source];
                    int k=f.entityPool[id].inserterId;
                    if(k<=0 || k>=sys.inserterCursor || k>=sys.inserterPool.Length ||
                        (machine.pos-saved.Point()).sqrMagnitude>=.04f) continue;
                    var arm=sys.inserterPool[k];
                    int belt=arm.insertTarget;
                    BlockRecord owner;
                    if(arm.id!=k || arm.entityId!=id || arm.pickTarget!=source || belt<=0 ||
                        !partLines.TryGetValue(belt,out owner) || owner!=line || !Marked(belt) ||
                        f.entityPool[belt].beltId<=0 || !FactoryStock.Foreign(f,source) || !FactoryStock.Foreign(f,id)) continue;
                    int expected;
                    if(!laneIds.TryGetValue(belt,out expected)) expected=saved.I[2];
                    var products=line.Get("feeds").I;
                    int item=arm.filter;
                    if(item==0)
                    {
                        int m=machine.assemblerId,l=machine.labId,recipe=0;
                        if(m>0 && m<sys.assemblerCursor && sys.assemblerPool!=null && m<sys.assemblerPool.Length &&
                            sys.assemblerPool[m].id==m && sys.assemblerPool[m].entityId==source)
                            recipe=sys.assemblerPool[m].recipeId;
                        else if(l>0 && l<sys.labCursor && sys.labPool!=null && l<sys.labPool.Length &&
                            sys.labPool[l].id==l && sys.labPool[l].entityId==source && !sys.labPool[l].researchMode)
                            recipe=sys.labPool[l].recipeId;
                        var spec=recipe>0 ? LDB.recipes.Select(recipe) : null;
                        if(spec!=null && spec.Results!=null)
                            item=spec.Results.FirstOrDefault(x=>x!=expected && !products.Contains(x));
                    }
                    if(arm.itemCount>0 && arm.itemId>0 && arm.itemId!=expected && !products.Contains(arm.itemId)) item=arm.itemId;
                    if(item<=0 || item==expected || products.Contains(item)) continue;
                    a.T[2]=f.entityPool[id].protoId;
                    Log("shared arm mixed row="+line.S[0]+" sorter="+id+" source="+source+" belt="+belt+
                        " expected="+expected+" item="+item+" filter="+arm.filter);
                    return true;
                }
                return false;
            }

            // Decide once per receipt, even when the inspection spans several ticks.
            private bool ShareRecipes(BlockRecord line,BlockRecord a,StationComponent h,SavedWork plan,ref int missing)
            {
                var prior=a.Get("sharedRecipes");
                int shared=prior==null ? 0 : prior.I.Length;
                int total=shared+plan.Parts.Where((p,i)=>a.I[i]!=-1 && p.recipeId>0 &&
                    (p.desc.isAssembler || p.desc.isLab)).Count();
                int count=shared+inspectRecipes.Count;
                if(count*2>=total)
                {
                    Log("recipe takeover "+line.S[0]+" changed="+count+"/"+total);
                    return false;
                }
                var units=new HashSet<BuildPreview>(inspectRecipes.Select(i=>plan.Parts[i]));
                var dedicated=new HashSet<BuildPreview>(units);
                if(prior!=null) foreach(int i in prior.I)
                    if(i>=0 && i<plan.Parts.Length) dedicated.Add(plan.Parts[i]);
                // The bottom lab's sorters may still serve other floors.
                for(int i=0;i<plan.Parts.Length;i++)
                {
                    var lab=plan.Parts[i];
                    if(!lab.desc.isLab || a.I[i]==-1 || units.Contains(lab)) continue;
                    for(int j=0;j<plan.Parts.Length && lab.input!=null && lab.input.desc.isLab;j++)
                    { lab=lab.input; dedicated.Remove(lab); }
                }
                var released=new HashSet<int>();
                int proto=plan.Parts[inspectRecipes[0]].item.ID;
                for(int i=0;i<a.I.Length;i++)
                {
                    var p=plan.Parts[i];
                    // Only the arms dedicated to these machines leave with them.
                    if(!units.Contains(p) && !(p.desc.isInserter && (dedicated.Contains(p.input) || dedicated.Contains(p.output)))) continue;
                    int id=a.I[i];
                    if(id>0)
                    {
                        RememberOutput(a,p,id);
                        released.Add(id);
                        marks.Remove(id); partLines.Remove(id);
                    }
                    if(id==0 && missing>0) missing--;
                    a.I[i]=-1;
                }
                List<int> ids;
                if(hardware.TryGetValue(h.id,out ids)) ids.RemoveAll(released.Contains);
                foreach(var spray in sprayRows.Where(t=>t.Buyer==h && t.Machines!=null))
                {
                    SurfacePower.BookSpray(f,spray.Machines.Where(released.Contains).ToArray(),false);
                    spray.Machines=spray.Machines.Where(id=>!released.Contains(id)).ToArray();
                }
                FactoryStock.HandOver(f,released.ToArray());
                if(prior==null) prior=a.Add("sharedRecipes");
                prior.I=prior.I.Concat(inspectRecipes).ToArray();
                RepriceRow(line,a,h,plan);
                if(MixedOutput(line,a)) return false;
                var rates=line.Get("made");
                Log("player.changes.one "+line.S[0]+" place="+proto+" changed="+count+"/"+total+
                    " parts="+string.Join(",",released)+" rates="+string.Join(",",rates.I.Select((id,j)=>id+"@"+rates.D[j].ToString("0.##"))));
                CompanionNews.Tell("player.changes.one",count:inspectRecipes.Count,place:proto);
                return true;
            }
            private int inspectIndex,inspectMissing,inspectUpgrade;
            private bool reportedSlices,inspectAgain;
            private int sliceCalls;
            private long sliceMax,sliceStart;
            private SavedWork inspectPlan;
            private void InspectParts()
            {
                if(lastInspection==GameMain.gameTick) return;
                long begin=System.Diagnostics.Stopwatch.GetTimestamp();
                try { InspectSlice(); }
                finally
                {
                    if(sliceStart>0 && lastInspection==GameMain.gameTick)
                    {
                        sliceCalls++;
                        sliceMax=Math.Max(sliceMax,System.Diagnostics.Stopwatch.GetTimestamp()-begin);
                        if(inspecting==null && inspection.Count==0 && urgent.Count==0)
                        {
                            Log("inspection round ticks="+(GameMain.gameTick-sliceStart+1)+" calls="+sliceCalls+
                                " maxUs="+(sliceMax*1000000/System.Diagnostics.Stopwatch.Frequency));
                            sliceStart=0;
                        }
                    }
                }
            }
            private void InspectSlice()
            {
                long now=GameMain.gameTick;
                if(lastInspection==now) return;
                if(inspecting==null && inspection.Count==0 && now>=inspectAt)
                {
                    inspectAt=now+180;
                    foreach(var entry in lines) inspection.Enqueue(entry);
                    if(!reportedSlices && marks.Count>1000)
                    {
                        reportedSlices=true; sliceStart=now;
                        Log("inspection sliced rows="+lines.Count+" parts="+marks.Count+" budget=1000");
                    }
                }
                if(inspecting==null && inspection.Count==0 && urgent.Count==0) return;
                lastInspection=now;
                int budget=1000;
                while(budget>0 && (inspecting!=null || urgent.Count!=0 || inspection.Count!=0))
                {
                    bool rush=urgent.Count!=0;
                    var line=inspecting ?? (rush ? urgent.First() : inspection.Peek());
                    var a=line.Get("layout");
                    if(inspecting==null)
                    {
                        if(rush) urgent.Remove(line); else inspection.Dequeue();
                        inspectIndex=inspectMissing=0; inspectUpgrade=-1; inspectPlan=null; inspectAgain=false;
                        inspectRecipes.Clear();
                    }
                    inspecting=null;
                    if(!lines.Contains(line)) continue;
                    var h=Station(line.I[0]);
                    if(h==null || a==null || a.T.Length<3 || a.Get("types")==null) continue;
                    if(inspectIndex==0 && a.Get("sharedArms")!=null && MixedOutput(line,a))
                    { GiveWay(line,true); continue; }
                    var types=a.Get("types").I;
                    var tail=line.Get("tail");
                    if(tail!=null && tail.Get("pick")!=null && tail.I.Length>=10 && tail.I[8]>=0 &&
                        tail.I[8]<a.I.Length && !Marked(a.I[tail.I[8]]))
                    {
                        CompanionNews.Tell("coop.release",tail.I[4]);
                        Log("end lost item="+tail.I[4]+" entity="+tail.I[0]+" cause=sorter removed");
                        GiveWay(line,true);
                        continue;
                    }
                    int missing=inspectMissing,upgrade=inspectUpgrade;
                    if(a.T[1]>0 && now>=a.T[1])
                    {
                        a.T[1]=0;
                        a.Children.RemoveAll(c=>c.Key=="mended");
                        Log("repair history cleared "+line.S[0]);
                    }
                    bool changed=false,again=inspectAgain;
                    SavedWork original=inspectPlan;
                    int end=Math.Min(a.I.Length,types.Length);
                    for(int i=inspectIndex;i<end;i++)
                    {
                        if(budget==0)
                        {
                            inspecting=line; inspectIndex=i; inspectMissing=missing;
                            inspectUpgrade=upgrade; inspectPlan=original; inspectAgain=again;
                            return;
                        }
                        budget--;
                        int id=a.I[i];
                        if(id==-1 || id==h.entityId && (types[i]==Planetary || types[i]==Stellar)) continue;
                        if(id>0 && Marked(id))
                        {
                            if(upgrade<0 && f.entityPool[id].protoId!=types[i]) upgrade=i;
                            continue;
                        }
                        if(a.Bytes.Length==0) { a.I[i]=-1; continue; }
                        if(id!=0)
                        {
                            if(original==null) original=ConstructionLedger.Read(a.Bytes).Single();
                            changed=id>0 && marks.ContainsKey(id) && GroundNews.Live(f,id);
                            if(id>0 && !changed && GroundNews.Live(f,id) && a.Bytes.Length>0)
                            {
                                var p=original.Parts[i];
                                changed=(p.lpos-f.entityPool[id].pos).sqrMagnitude<.04f;
                            }
                            a.T[2]=types[i];
                            if(changed && RecipeEdit(original.Parts[i],id))
                            {
                                inspectRecipes.Add(i);
                                changed=false;
                                continue;
                            }
                            if(changed && RestoreRecipe(line,a,original,i,id,h))
                            {
                                changed=false;
                                continue;
                            }
                            if(changed) break;
                            if(original!=null) a.Point("gap",original.Parts[i].lpos);
                            if(a.Get("missing")==null) a.Add("missing",new int[a.I.Length]);
                            a.Get("missing").I[i]=id>0 ? id : -id-1;
                            a.I[i]=0;
                            again|=a.All("taken").Any(t=>t.I[0]==i) &&
                                a.All("mended").Any(c=>c.I.Length>0 && (c.I.Length>1 ? c.I[1]==i : c.I[0]==types[i]) &&
                                    c.T.Length>0 && now<c.T[0]);
                            a.T[0]=now+7200;
                        }
                        missing++;
                    }
                    if(!changed && inspectRecipes.Count>0) changed=!ShareRecipes(line,a,h,original,ref missing);
                    if(!changed && missing>0 && a.Get("taken")!=null && repairing!=line)
                    {
                        int taken=a.All("taken").Count(t=>now-t.T[0]<=7200);
                        int total=a.I.Count(id=>id!=-1);
                        if(total>0 && taken*3>=total)
                        {
                            Log("repair yield mass row="+line.S[0]+" missing="+taken+" of="+total);
                            if(total>taken) CompanionNews.Tell("ground.given",count:total-taken);
                            RetireRow(line,total,taken,true);
                            continue;
                        }
                    }
                    if(upgrade>=0 && !changed && !again)
                    {
                        if(original==null) UpgradePart(line,a,upgrade,h);
                        else UpgradeParts(line,a,upgrade,h,original);
                    }
                    if(changed) { GiveWay(line,true); continue; }
                    if(again)
                    {
                        // Put back once and taken out again: that place stays empty.
                        // The rest of the row goes on where it can.
                        if(a.Get("keep")==null) a.Add("keep");
                        a.T[0]=now;
                        Log("repair declined row="+line.S[0]+" place="+a.T[2]);
                    }
                    if(missing==0 && a.Get("retry")==null && a.Get("verify")==null || suspended.ContainsKey(line)) continue;
                    Flow flow;
                    if(flows.TryGetValue(h,out flow) && flow.Key==line.S[0]) flows.Remove(h);
                    else flow=null;
                    suspended.Add(line,flow);
                    AdjustLine(line,-1);
                    Log("repair wait "+line.S[0]+" missing="+missing+" until="+a.T[0]);
                }
            }
            private bool PlayerBuilding(BlockRecord line)
            {
                var player=GameMain.mainPlayer;
                var h=Station(line.I[0]);
                return h==null || player!=null && player.factory==f && player.controller!=null &&
                    player.controller.actionBuild!=null && player.controller.actionBuild.active &&
                    ((player.position-towers[h].Position).sqrMagnitude<100 ||
                        line.Get("layout").All("gap").Any(g=>(player.position-g.Point()).sqrMagnitude<100));
            }
            private void DelayRepair(BlockRecord line,string reason)
            {
                var a=line.Get("layout");
                a.T[0]=reason=="refund" ? Math.Max(GameMain.gameTick+60,stowAfter) : GameMain.gameTick+7200;
                if(reason=="player" && Station(line.I[0])!=null)
                {
                    if(a.Get("playerWait")==null) a.Add("playerWait").T=new[]{GameMain.gameTick};
                    if(a.Get("planWait")!=null) a.T[0]=GameMain.gameTick+1800;
                    CompanionNews.Tell("repair.wait");
                }
                if(reason=="stock" && a.Get("stockTried")==null) a.Add("stockTried",1);
                Log("repair postponed "+line.S[0]+" "+reason+" until="+a.T[0]);
                if(repairing!=line) return;
                if(job!=null && job.ConstructionWork!=null && !job.Complete)
                {
                    // Release the buyer but keep the paid wave bound to this gap.
                    var pause=new BlockRecord {Key="pausedRepair",T=new[]{GameMain.gameTick}};
                    try { SaveWork(pause); a.Children.Add(pause); }
                    catch(Exception ex)
                    {
                        CampaignSave.Warn("repair",ex);
                        job.ConstructionWork.Resume=false; job.ConstructionWork.Retiring=true;
                    }
                }
                End(reason=="refund" ? "bag" : "repair paused");
            }
            internal bool RejoinedArm(int id,int from,int to)
            {
                BlockRecord line;
                if(!partLines.TryGetValue(id,out line)) return false;
                var a=line.Get("layout");
                if(a==null || a.Bytes.Length==0 || !suspended.ContainsKey(line) && repairing!=line &&
                    !a.I.Any(k=>k==0 || k<-1)) return false;
                int i=Array.IndexOf(a.I,id);
                if(i<0) return false;
                try
                {
                    var plan=ConstructionLedger.Read(a.Bytes).Single();
                    var arm=plan.Parts[i];
                    return arm.desc.isInserter && ConstructionRecovery.Matches(f,id,arm) &&
                        RestoredEnd(plan,a,arm.input,arm.inputObjId,from) && RestoredEnd(plan,a,arm.output,arm.outputObjId,to);
                }
                catch(Exception ex) { CampaignSave.Warn("repair arm",ex); return false; }
            }
            private bool RestoredEnd(SavedWork plan,BlockRecord a,BuildPreview part,int external,int target)
            {
                if(part==null) return external==target;
                int k=Array.IndexOf(plan.Parts,part);
                if(k<0) return false;
                if(a.I[k]==target) return target==0 || target>0 && GroundNews.Live(f,target) &&
                    f.entityPool[target].inserterId==0 && !FactoryStock.Foreign(f,target);
                if(a.I[k]<-1 && target==0) return true;
                if(a.I[k]!=0 && a.I[k]>=-1 || target<=0 || part.desc.isInserter) return false;
                var fit=FitsGap(part,target);
                if(fit!=GapFit.Ready && fit!=GapFit.Blank) return false;
                Log("repair rejoined row="+plan.Name+" part="+k+" entity="+target+" fit="+fit);
                return true;
            }
            private bool GapRefused(SavedWork plan,BuildPreview p,string cause)
            {
                Log("repair refused row="+plan.Name+" part="+Array.IndexOf(plan.Parts,p)+" item="+
                    (p==null ? 0 : p.item.ID)+" cause="+cause);
                return false;
            }
            // Leave a belt's hanging arm in place for OnBeltBuilt. A machine has
            // no such hook, and the arm's collider blocks its former neighbour.
            private bool RemoveHanging(BlockRecord line,BlockRecord a,SavedWork plan)
            {
                for(int i=0;i<a.I.Length;i++)
                {
                    var p=plan.Parts[i];
                    int id=a.I[i];
                    if(id<=0 || !p.desc.isInserter && !p.desc.isSpraycoster || !Marked(id)) continue;
                    int index=-1;
                    if(p.desc.isInserter)
                    {
                        var arm=f.factorySystem.inserterPool[f.entityPool[id].inserterId];
                        if(arm.pickTarget==0) index=HangingEnd(plan,a,p.input);
                        if(index<0 && arm.insertTarget==0) index=HangingEnd(plan,a,p.output);
                    }
                    else if(p.desc.addonAreaPoses.Length==2 && !JoinedByPlayer(id))
                    {
                        var head=f.cargoTraffic.spraycoaterPool[f.entityPool[id].spraycoaterId];
                        for(int slot=0;slot<2 && index<0;slot++)
                        {
                            if((slot==0 ? head.cargoBeltId : head.incBeltId)!=0) continue;
                            int k=CoaterBelt(plan,p,slot);
                            if(k>=0 && a.I[k]==0) index=k;
                        }
                    }
                    if(index<0 || !ConstructionRecovery.Matches(f,id,p)) continue;
                    if(AutomationActor.Away) { DelayRepair(line,"away"); return true; }
                    bool walking=false;
                    try
                    {
                        if(!TakeDown(id,out walking))
                        {
                            if(!walking) RetryGap(line,refundFree==-1 || stowCause!=null ? "refund" : "dismantle",i);
                            else { walkOwner=line; walkIndex=i; }
                            return true;
                        }
                    }
                    catch(ProductionSiteUnavailable ex) { RetryGap(line,ex.Message,i); return true; }
                    if(a.Get("missing")==null) a.Add("missing",new int[a.I.Length]);
                    a.Get("missing").I[i]=id; a.I[i]=0;
                    Log((p.desc.isInserter ? "repair sorter returned row=" : "repair coater returned row=")+
                        line.S[0]+" part="+i+" neighbour="+index);
                    return true;
                }
                return false;
            }
            private bool PaidCoaterBelt(BuildPreview head,int slot)
            {
                if(f.hashSystemStatic==null) return false;
                var at=head.lpos+head.lrot*head.desc.addonAreaPoses[slot].position;
                int count=f.hashSystemStatic.GetEntitiesInAreaNonAlloc(at,.3f,ref nearParts,f.entityPool);
                for(int n=0;n<count;n++)
                {
                    int id=nearParts[n];
                    if(id>0 && GroundNews.Live(f,id) && f.entityPool[id].beltId>0 && FactoryStock.Generation(f,id)>0)
                        return true;
                }
                return false;
            }
            private static int CoaterBelt(SavedWork plan,BuildPreview head,int slot)
            {
                var at=head.lpos+head.lrot*head.desc.addonAreaPoses[slot].position;
                return Array.FindIndex(plan.Parts,p=>p.desc.isBelt && (p.lpos-at).sqrMagnitude<.09f);
            }
            private static int HangingEnd(SavedWork plan,BlockRecord a,BuildPreview end)
            {
                if(end==null) return -1;
                int k=Array.IndexOf(plan.Parts,end);
                return k<0 || a.I[k]<0 || end.desc.isBelt && a.I[k]==0 ? -1 : k;
            }
            private static int RepairOrder(BuildPreview p)
            {
                return p.desc.isPowerNode ? 0 : p.desc.isBelt ? 2 : p.desc.isInserter ? 3 : p.desc.isSpraycoster ? 4 : 1;
            }
            private void RetryGap(BlockRecord line,string reason,int index)
            {
                var a=line.Get("layout");
                if(reason=="refund")
                {
                    long now=GameMain.gameTick;
                    var room=a.Get("roomWait") ?? a.Add("roomWait");
                    if(room.T.Length==0)
                    {
                        room.T=new[]{now};
                        Log("repair waits for room row="+line.S[0]+" since="+now);
                    }
                    if(room.T.Length>1 && now>=room.T[1]) room.T=new[]{room.T[0],now+18000};
                    if(actor.package!=null && actor.package.grids!=null)
                        room.I=new[]{StudyCargo.FreeSlots(actor.package)};
                    RequestRoom("refund",0);
                    DelayRepair(line,reason);
                    return;
                }
                var retry=a.Get("retry") ?? a.Add("retry",0);
                var plan=ConstructionLedger.Read(a.Bytes).Single();
                a.Children.RemoveAll(c=>c.Key=="visit");
                if(index<0 || index>=a.I.Length) index=Math.Max(0,Array.IndexOf(a.I,0));
                GapRefused(plan,plan.Parts[index],reason);
                if(reason!="stock" && repairing==line && repairIndices.Length>1 && (job==null || job.ConstructionWork==null ||
                    job.ConstructionWork.Issued==null || !job.ConstructionWork.Issued.Any(v=>v)) && a.Get("stage")==null)
                {
                    a.Add("stage",0);
                    End("repair split");
                    return;
                }
                if(retry.I[0]++<5)
                {
                    Log("repair retry row="+line.S[0]+" attempt="+retry.I[0]);
                    DelayRepair(line,reason);
                    return;
                }
                if(repairing==line)
                {
                    if(job!=null && !job.Complete && job.ConstructionWork!=null)
                    { job.ConstructionWork.Resume=false; job.ConstructionWork.Retiring=true; }
                    End("repair stopped");
                }
                if(a.Get("given")!=null) { GiveWay(line,true); return; }
                if(KeepWorking(line,a,plan)) return;
                if(PlayerInGap(a,plan))
                {
                    Log("repair occupied row="+line.S[0]+" action=release");
                    GiveWay(line,true);
                    return;
                }
                RetireRow(line,0,0,false);
            }
            private bool KeepWorking(BlockRecord line,BlockRecord a,SavedWork plan)
            {
                var h=Station(line.I[0]);
                if(h==null || !a.I.Contains(0) || a.I.Any(id=>id<-1)) return false;
                var ids=(int[])a.I.Clone();
                var omitted=new HashSet<BuildPreview>();
                // A failed arm can disable one parallel machine. Never count it
                // toward output, or retire a machine feeding a different stage.
                for(int i=0;i<ids.Length;i++)
                {
                    var arm=plan.Parts[i];
                    if(ids[i]!=0 || !arm.desc.isInserter) continue;
                    var unit=arm.input!=null && arm.input.desc.isAssembler ? arm.input : arm.output;
                    if(unit!=null && unit.desc.isAssembler && unit.recipeId>0) omitted.Add(unit);
                }
                for(int i=0;i<ids.Length;i++)
                {
                    if(ids[i]!=0) continue;
                    var p=plan.Parts[i];
                    ids[i]=-1;
                    if(p.desc.isInserter) continue;
                    if(p.desc.isSpraycoster) continue;
                    if(p.desc.isPowerNode && !p.desc.isPowerGen && ids.Where(id=>id>0).All(id=>{
                        int pc=f.entityPool[id].powerConId;
                        return pc<=0 || f.powerSystem.consumerPool[pc].networkId>0 &&
                            f.powerSystem.consumerPool[pc].networkId==f.powerSystem.consumerPool[h.pcId].networkId;
                    })) continue;
                    if(!p.desc.isAssembler && !p.desc.isLab || p.recipeId<=0) return false;
                    omitted.Add(p);
                }
                foreach(var unit in omitted)
                    if(!plan.Parts.Where((q,k)=>ids[k]>0 && !omitted.Contains(q)).Any(q=>q.recipeId==unit.recipeId &&
                        (q.desc.isAssembler && unit.desc.isAssembler || q.desc.isLab && unit.desc.isLab))) return false;
                var disabled=new List<int>();
                for(int i=0;i<ids.Length;i++)
                {
                    var p=plan.Parts[i];
                    if(a.I[i]==0 && p.desc.isInserter && !omitted.Contains(p.input) && !omitted.Contains(p.output))
                        return false;
                    if(ids[i]<=0 || !omitted.Contains(p) && !omitted.Contains(p.input) && !omitted.Contains(p.output)) continue;
                    if(!p.desc.isInserter && !omitted.Contains(p) || !Marked(ids[i]) || JoinedByPlayer(ids[i])) return false;
                    disabled.Add(ids[i]); ids[i]=-1;
                }
                plan.Owners=ids;
                if(!ConstructionRecovery.Rejoin(f,plan,false)) return false;
                if(disabled.Count!=0) QueueRemoval(line.S[0],disabled,GameMain.gameTick);
                a.I=ids;
                if(omitted.Count>0) RepriceRow(line,a,h,plan);
                Log("repair reduced row="+line.S[0]+" machines="+omitted.Count);
                if(omitted.Count>0 && a.Get("keep")==null) CompanionNews.Tell("repair.refused",omitted.First().item.ID);
                ResumeLine(line,a,h);
                return true;
            }
            private void ApplyKeep(BlockRecord line,BlockRecord a)
            {
                int part=(int)a.T[2];
                if(repairing==line)
                {
                    if(job!=null && !job.Complete && job.ConstructionWork!=null)
                    { job.ConstructionWork.Resume=false; job.ConstructionWork.Retiring=true; }
                    End("repair stopped");
                }
                bool reduced=KeepWorking(line,a,ConstructionLedger.Read(a.Bytes).Single());
                if(!reduced) RetireRow(line,a.I.Count(id=>id!=-1),a.I.Count(id=>id==0 || id<-1),true);
                Log("repair choice keep row="+line.S[0]+" result="+(reduced ? "reduced" : "retired"));
                CompanionNews.Tell(reduced ? "repair.keep.reduced" : "repair.keep.retired",place:part);
            }
            private enum GapFit { None, Ready, Blank, Changed }
            // Match geometry with the live grade and settings, without changing
            // the saved plan. Research mode is a setting even with recipe zero.
            private GapFit FitsGap(BuildPreview p,int id)
            {
                if(id<=0 || id>=f.entityCursor || !GroundNews.Live(f,id)) return GapFit.None;
                var e=f.entityPool[id];
                if(e.protoId!=p.item.ID && !FactoryStock.Upgrade(p.item.ID,e.protoId) &&
                    !FactoryStock.Upgrade(e.protoId,p.item.ID)) return GapFit.None;
                var item=LDB.items.Select(e.protoId);
                var sys=f.factorySystem;
                if(item==null || item.prefabDesc==null || sys==null) return GapFit.None;
                var probe=new BuildPreview {item=item,desc=item.prefabDesc,lpos=p.lpos,lrot=p.lrot,
                    lpos2=p.lpos2,lrot2=p.lrot2,recipeId=p.recipeId,filterId=p.filterId};
                bool blank=false,changed=false;
                if(p.desc.isAssembler)
                {
                    int k=e.assemblerId;
                    if(k<=0 || sys.assemblerPool==null || k>=sys.assemblerPool.Length) return GapFit.None;
                    probe.recipeId=sys.assemblerPool[k].recipeId;
                    changed=probe.recipeId!=p.recipeId;
                    blank=changed && probe.recipeId==0;
                }
                else if(p.desc.isLab)
                {
                    int k=e.labId;
                    if(k<=0 || sys.labPool==null || k>=sys.labPool.Length) return GapFit.None;
                    var lab=sys.labPool[k];
                    probe.recipeId=lab.recipeId;
                    changed=lab.recipeId!=p.recipeId || lab.researchMode!=(p.recipeId==0);
                    blank=lab.recipeId==0 && !lab.researchMode;
                }
                else if(p.desc.isInserter)
                {
                    int k=e.inserterId;
                    if(k<=0 || sys.inserterPool==null || k>=sys.inserterPool.Length) return GapFit.None;
                    probe.filterId=sys.inserterPool[k].filter;
                    changed=probe.filterId!=p.filterId;
                    blank=changed && probe.filterId==0 && p.filterId>0;
                }
                if(!ConstructionRecovery.Matches(f,id,probe)) return GapFit.None;
                return blank ? GapFit.Blank : changed ? GapFit.Changed : GapFit.Ready;
            }
            private IEnumerable<int> AtGap(BuildPreview p)
            {
                int count=f.hashSystemStatic==null ? 0 :
                    f.hashSystemStatic.GetEntitiesInAreaNonAlloc(p.lpos,.3f,ref nearParts,f.entityPool);
                var ids=new int[count];
                Array.Copy(nearParts,ids,Math.Min(count,nearParts.Length));
                foreach(int id in ids.Union(unindexed).ToArray())
                    if(id>0 && GroundNews.Live(f,id) && (f.entityPool[id].pos-p.lpos).sqrMagnitude<.04f) yield return id;
            }
            private int StandingIn(SavedWork plan,BlockRecord a,int i)
            {
                var p=plan.Parts[i];
                foreach(int id in AtGap(p))
                    if(FitsGap(p,id)==GapFit.Ready) return id;
                return 0;
            }
            // A repair that broke off leaves finished parts in the gaps, and the
            // player may put a part back by hand. Take what stands there instead
            // of building against it.
            private void AdoptParts(BlockRecord line,BlockRecord a,SavedWork plan,StationComponent h)
            {
                int count=0,given=0,proto=0;
                bool better=false;
                for(int i=0;i<a.I.Length;i++)
                {
                    if(a.I[i]!=0 || plan.Parts[i].desc.isStation) continue;
                    int planned=plan.Parts[i].item.ID,id=StandingIn(plan,a,i);
                    if(id==0 || marks.ContainsKey(id) || removals.Any(r=>Array.IndexOf(r.I,id,1)>0)) continue;
                    bool theirs=FactoryStock.Foreign(f,id);
                    var part=plan.Parts[i];
                    var old=part.item;
                    int actual=f.entityPool[id].protoId;
                    if(actual!=planned) { part.item=LDB.items.Select(actual); part.desc=part.item.prefabDesc; }
                    if(!ConstructionRecovery.Adopt(f,plan,part,id))
                    { part.item=old; part.desc=old.prefabDesc; continue; }
                    if(actual!=planned)
                    {
                        a.Bytes=ConstructionLedger.Write(new[]{plan});
                        a.Get("types").I[i]=actual;
                        better|=part.recipeId>0;
                        Log("repair grade row="+line.S[0]+" part="+i+" from="+planned+" to="+actual);
                    }
                    FillGap(line,a,part,i,id,h);
                    count++;
                    if(!theirs) continue;
                    given++; proto=plan.Parts[i].item.ID;
                    if(a.Get("given")==null) a.Add("given");
                }
                if(better) RepriceRow(line,a,h,plan);
                if(count==0) return;
                Log("repair adopted row="+line.S[0]+" parts="+count+" player="+given+" left="+a.I.Count(id=>id==0));
                if(given>0) CompanionNews.Tell("repair.given",count:given,place:proto);
            }
            // The physics neighbourhood may not cover a remote gap, and the
            // position index may miss a part. Slice both pools.
            private readonly List<int> unindexed=new List<int>(),gapGhosts=new List<int>();
            private IEnumerator<int> gapScan;
            private BlockRecord scanLayout;
            private SavedWork scanPlan;
            private byte[] scanBytes;
            private IEnumerable<int> ScanGaps(BlockRecord a,SavedWork plan)
            {
                unindexed.Clear(); gapGhosts.Clear();
                var gaps=plan.Parts.Where((p,i)=>a.I[i]==0 || a.I[i]<-1).Select(p=>p.lpos).ToArray();
                if(gaps.Length==0) yield break;
                int budget=4096;
                for(int pass=0;pass<2;pass++)
                {
                    bool ghost=pass==0;
                    if(ghost && (f.prebuildPool==null || f.prebuildCount==0)) continue;
                    int end=ghost ? f.prebuildCursor : f.entityCursor;
                    for(int id=1;id<end;id++)
                    {
                        if((id&1023)==0) yield return 0;
                        if(!GroundNews.Live(f,ghost ? -id : id)) continue;
                        var pos=ghost ? f.prebuildPool[id].pos : f.entityPool[id].pos;
                        foreach(var at in gaps)
                        {
                            if(--budget==0) { budget=4096; yield return 0; }
                            if((pos-at).sqrMagnitude>=.04f) continue;
                            (ghost ? gapGhosts : unindexed).Add(id);
                            break;
                        }
                    }
                }
            }
            private int PlayerPlan(BlockRecord a,SavedWork plan)
            {
                foreach(int g in gapGhosts)
                {
                    if(!GroundNews.Live(f,-g) || f.prebuildPool[g].isDestroyed || CompanionConstruction.Owned(f,g)) continue;
                    for(int i=0;i<a.I.Length;i++)
                        if(a.I[i]==0 && (plan.Parts[i].lpos-f.prebuildPool[g].pos).sqrMagnitude<.04f) return g;
                }
                return 0;
            }
            private bool AwaitPlayerPlan(BlockRecord line,BlockRecord a,SavedWork plan,long now)
            {
                var wait=a.Get("planWait");
                if(wait!=null && wait.T.Length>0 && now>=wait.T[0]) return false;
                int ghost=PlayerPlan(a,plan);
                if(ghost==0) return false;
                if(wait==null || wait.T.Length==0)
                {
                    if(wait==null) wait=a.Add("planWait");
                    wait.T=new[]{now+216000};
                    Log("repair waits for plan row="+line.S[0]+" ghost="+ghost+" until="+wait.T[0]);
                    DelayRepair(line,"player");
                }
                a.T[0]=Math.Min(now+1800,wait.T[0]);
                return true;
            }
            private bool PlayerInGap(BlockRecord a,SavedWork plan)
            {
                for(int i=0;i<a.I.Length;i++)
                    if((a.I[i]==0 || a.I[i]<-1) && AtGap(plan.Parts[i]).Any(id=>FactoryStock.Foreign(f,id))) return true;
                return PlayerPlan(a,plan)>0;
            }
            private bool setupWalk;
            private bool SetupGap(BlockRecord line,BlockRecord a,SavedWork plan)
            {
                var sys=f.factorySystem;
                if(sys==null) return false;
                for(int i=0;i<a.I.Length;i++)
                {
                    var p=plan.Parts[i];
                    if(a.I[i]!=0 || !p.desc.isAssembler && !p.desc.isLab && !p.desc.isInserter) continue;
                    foreach(int id in AtGap(p))
                    {
                        var fit=FitsGap(p,id);
                        if(fit==GapFit.None || fit==GapFit.Ready || marks.ContainsKey(id) ||
                            removals.Any(r=>Array.IndexOf(r.I,id,1)>0) || !FactoryStock.Foreign(f,id)) continue;
                        if(fit==GapFit.Changed || a.All("setupDone").Any(v=>v.I.Length==2 && v.I[0]==i && v.I[1]==id))
                        {
                            Log("repair player setting row="+line.S[0]+" part="+i+" entity="+id);
                            GiveWay(line,true);
                            return true;
                        }
                        if(AutomationActor.Away || GameMain.history==null || f.entitySignPool==null ||
                            id>=f.entitySignPool.Length) continue;
                        var e=f.entityPool[id];
                        if((actor.position-e.pos).sqrMagnitude>900)
                        {
                            if(a.All("setupVisit").Any(v=>v.I.Length==2 && v.I[0]==i && v.I[1]==id)) continue;
                            a.Add("setupVisit",i,id);
                            try
                            {
                                removalWalk=SurfaceWalk.BeginApproach(actor,e.pos,5,25);
                                walkOwner=line; walkIndex=i; setupWalk=true;
                                Log("repair setup walk row="+line.S[0]+" part="+i);
                                return true;
                            }
                            catch(ProductionSiteUnavailable ex) { Log("repair setup walk skipped "+ex.Message); continue; }
                        }
                        int recipe=p.recipeId,filter=p.filterId;
                        if(recipe>0)
                        {
                            var spec=LDB.recipes.Select(recipe);
                            if(spec==null || !GameMain.history.RecipeUnlocked(recipe) ||
                                !LayoutPlanner.Supports(LDB.items.Select(e.protoId),spec)) continue;
                        }
                        if(p.desc.isAssembler) sys.assemblerPool[e.assemblerId].SetRecipe(recipe,f.entitySignPool);
                        else if(p.desc.isLab) sys.labPool[e.labId].SetFunction(recipe==0,recipe,GameMain.history.currentTech,f.entitySignPool);
                        else
                        {
                            sys.inserterPool[e.inserterId].filter=filter;
                            f.entitySignPool[id].iconType=1;
                            f.entitySignPool[id].iconId0=(uint)filter;
                        }
                        if(FitsGap(p,id)!=GapFit.Ready) continue;
                        a.Add("setupDone",i,id);
                        Log("repair setup row="+line.S[0]+" part="+i+" recipe="+recipe+" filter="+filter);
                        CompanionNews.Tell("repair.setup",place:e.protoId);
                        return true;
                    }
                }
                return false;
            }
            // Drones may still owe a part of the wave that broke off. Stay near
            // it for a while instead of counting it as an obstacle.
            private bool AwaitPaidPlan(BlockRecord line,BlockRecord a,SavedWork plan,long now)
            {
                if(AutomationActor.Away || actor.mecha==null) return false;
                int gap=-1;
                foreach(int g in gapGhosts)
                {
                    if(gap>=0) break;
                    if(!CompanionConstruction.Owned(f,g)) continue;
                    for(int i=0;i<a.I.Length && gap<0;i++)
                        if(a.I[i]==0 && ConstructionRecovery.Matches(f,-g,plan.Parts[i])) gap=i;
                }
                if(gap<0) return false;
                var wait=a.Get("drones");
                if(wait==null) { wait=a.Add("drones",0); wait.T=new[]{0L}; }
                if(wait.I[0]>=5) return false;
                var at=plan.Parts[gap].lpos;
                float reach=Math.Min(40,actor.mecha.buildArea-5);
                if(reach>0 && (actor.position-at).sqrMagnitude>reach*reach)
                {
                    try { removalWalk=SurfaceWalk.BeginApproach(actor,at,Math.Min(5,reach/2),reach); }
                    catch(ProductionSiteUnavailable) { wait.I[0]=5; return false; }
                    walkOwner=line; walkIndex=gap;
                    return true;
                }
                if(wait.T[0]==0)
                {
                    wait.T[0]=now+900;
                    Log("repair drones row="+line.S[0]+" part="+gap+" until="+wait.T[0]);
                }
                if(now<wait.T[0]) return true;
                wait.T[0]=0; wait.I[0]++;
                a.T[0]=now+600;
                return true;
            }
            private bool TryRepair(long now)
            {
                if(suspended.Keys.All(l=>now<l.Get("layout").T[0])) return false;
                foreach(var line in suspended.Keys.ToArray())
                {
                    var a=line.Get("layout");
                    // The inspection holds a row for a tick or two. Another row
                    // must not throw away its half finished scan meanwhile.
                    if(gapScan!=null && scanLayout==a && (inspecting==line || urgent.Contains(line))) return true;
                    if(now<a.T[0] || inspecting==line || urgent.Contains(line)) continue;
                    var pause=a.Get("pausedRepair");
                    // Reattach a paid wave before cancelling it through the running repair path.
                    if(a.Get("keep")!=null)
                    {
                        if(pause==null) { ApplyKeep(line,a); return true; }
                    }
                    if(gapScan==null || scanLayout!=a || scanBytes!=a.Bytes)
                    {
                        if(gapScan!=null) gapScan.Dispose();
                        scanLayout=a; scanBytes=a.Bytes;
                        scanPlan=ConstructionLedger.Read(scanBytes).Single();
                        gapScan=ScanGaps(a,scanPlan).GetEnumerator();
                    }
                    if(gapScan.MoveNext()) return true;
                    var plan=scanPlan;
                    gapScan.Dispose(); gapScan=null; scanLayout=null; scanPlan=null; scanBytes=null;
                    if(a.Get("keep")==null)
                    {
                        if(AwaitPlayerPlan(line,a,plan,now)) continue;
                        if(PlayerBuilding(line)) { DelayRepair(line,"player"); continue; }
                    }
                    a.Children.RemoveAll(c=>c.Key=="playerWait");
                    var room=a.Get("roomWait");
                    if(room!=null && room.I.Length>0 && actor.package!=null && actor.package.grids!=null &&
                        StudyCargo.FreeSlots(actor.package)>room.I[0])
                    { a.Children.Remove(room); room=null; }
                    bool fullHour=room!=null && room.T.Length>0 && now-room.T[0]>=216000;
                    // A trade can free space inside a stack without freeing a slot.
                    // Requote periodically even when the slot count is unchanged.
                    if(fullHour && room.T.Length>1 && now>=room.T[1]) fullHour=false;
                    if(fullHour && pause!=null && a.Get("keep")==null)
                    {
                        // Leave paid ghosts attached. Recheck room before resuming the buyer.
                        if(room.T.Length==1) room.T=new[]{room.T[0],now+18000};
                        RequestRoom("refund",0);
                        a.T[0]=Math.Max(now+600,stowAfter);
                        if(stowCause!=null) return true;
                        continue;
                    }
                    if(pause!=null)
                    {
                        a.Children.Remove(pause);
                        try
                        {
                            var work=pause.Get("work");
                            var buyer=work.Get("job");
                            if(pause.T.Length>0 && buyer!=null && buyer.T.Length>0 && buyer.T[0]>0)
                                buyer.T[0]+=Math.Max(0,now-pause.T[0]);
                            LoadWork(work);
                            Log("repair resumed "+name);
                        }
                        catch(Exception ex)
                        {
                            BlockRecord.Drop("repair resume "+ex.Message);
                            ClearBlockWork("repair interrupted");
                            a.T[0]=now+7200;
                        }
                        return true;
                    }
                    var h=Station(line.I[0]);
                    if(h==null) continue;
                    if(SetupGap(line,a,plan)) return true;
                    AdoptParts(line,a,plan,h);
                    if(AwaitPaidPlan(line,a,plan,now)) return true;
                    if(fullHour && a.I.Contains(0))
                    {
                        if(KeepWorking(line,a,plan)) return true;
                        if(room.T.Length==1) room.T=new[]{room.T[0],now+18000};
                        RequestRoom("refund",0);
                        a.T[0]=Math.Max(now+600,stowAfter);
                        if(stowCause!=null) return true;
                        continue;
                    }
                    if(RemoveHanging(line,a,plan)) return true;
                    var gaps=Enumerable.Range(0,a.I.Length).Where(i=>a.I[i]==0).ToArray();
                    var subset=gaps.Select(i=>plan.Parts[i]).ToArray();
                    var cursor=a.Get("stage");
                    if(gaps.Length>0 && (cursor!=null || !PrepareGap(plan,a,subset)))
                    {
                        if(gaps.Length==1) { RetryGap(line,"clearance",gaps[0]); return true; }
                        // PrepareGap resolves outside endpoints in its private copy.
                        // Start fresh for each independent placement, one per tick.
                        plan=ConstructionLedger.Read(a.Bytes).Single();
                        if(cursor==null) cursor=a.Add("stage",0);
                        int k=gaps.OrderBy(i=>RepairOrder(plan.Parts[i])).ElementAt(cursor.I[0]%gaps.Length);
                        subset=new[]{plan.Parts[k]};
                        if(!PrepareGap(plan,a,subset))
                        {
                            if(++cursor.I[0]>=gaps.Length)
                            { a.Children.Remove(cursor); RetryGap(line,"no clear step",k); }
                            return true;
                        }
                        a.Children.Remove(cursor);
                        gaps=new[]{k};
                    }
                    repairing=line; repairIndices=gaps; parts=subset; dock=h;
                    name=line.S[0]; stand=plan.Stand; start=now; phase="repair"; onHub=false;
                    if(gaps.Length==0) { FinishRepair(); return true; }
                    // The first tile is a fresh export from a foreign end.
                    // Quote it as such so VerifySourceBelt checks the stamp
                    // again immediately before the native placement.
                    if(parts.Length==1 && parts[0].desc.isBelt && parts[0].inputObjId>0 && line.Get("tail")!=null)
                        linkingEnd=PlayerStock.RepairEnd(f,a,parts[0].inputObjId);
                    var builder=new AutoBuilder(parts,stand,"설비 복구",FactoryStock.In(f),.02,
                        beltSource:linkingEnd==null ? null : linkingEnd.Outlet());
                    Start(builder,"repair");
                    if(linkingEnd!=null) BindEndRepair();
                    Log("repair.start "+name+" parts="+parts.Length);
                    CompanionNews.Tell("repair.start",place:(int)a.T[2]);
                    return true;
                }
                return false;
            }
            private void BindEndRepair()
            {
                var end=linkingEnd;
                if(parts.Length!=1 || parts[0]==null || !parts[0].desc.isBelt || parts[0].inputObjId!=end.Entity ||
                    parts[0].outputObjId<=0) throw new ProductionSiteUnavailable("changed end patch");
                int target=parts[0].outputObjId;
                // A single ordinary export uses the normal live source check.
                // Keep both the repair clearance and the paid downstream stamp.
                job.BlockKit=null;
                job.LocalPortReady=()=>{
                    if(!Standing(dock) || !Marked(target) || !end.Open(f)) return false;
                    ConstructionClearance.Require(f,parts);
                    return true;
                };
            }
            private bool PrepareGap(SavedWork plan,BlockRecord a,BuildPreview[] subset)
            {
                foreach(var p in subset)
                {
                    if(p.desc.isStation) return GapRefused(plan,p,"tower");
                    if(p.desc.isBelt && p.input==null && p.inputObjId==0)
                    {
                        var prior=plan.Parts.Where((q,i)=>a.I[i]!=-1).FirstOrDefault(q=>q.desc.isBelt && q.output==p);
                        if(prior!=null)
                        {
                            p.input=prior; p.inputFromSlot=prior.outputFromSlot; p.inputToSlot=prior.outputToSlot;
                        }
                    }
                    if(p.input!=null && !subset.Contains(p.input))
                    {
                        int id=a.I[Array.IndexOf(plan.Parts,p.input)];
                        p.inputObjId=id==-1 ? 0 : id; p.input=null;
                    }
                    if(p.output!=null && !subset.Contains(p.output))
                    {
                        int id=a.I[Array.IndexOf(plan.Parts,p.output)];
                        p.outputObjId=id==-1 ? 0 : id; p.output=null;
                    }
                    if(p.desc.isInserter && (p.input==null && p.inputObjId<=0 || p.output==null && p.outputObjId<=0))
                        return GapRefused(plan,p,"missing sorter endpoint");
                    if(p.inputObjId<0 || p.outputObjId<0 ||
                        p.inputObjId>0 && FactoryStock.Generation(f,p.inputObjId)<=0 &&
                        (subset.Length!=1 || !p.desc.isBelt || PlayerStock.RepairEnd(f,a,p.inputObjId)==null) ||
                        p.outputObjId>0 && FactoryStock.Generation(f,p.outputObjId)<=0)
                        return GapRefused(plan,p,"endpoint "+p.inputObjId+"/"+p.outputObjId);
                }
                if(subset.Any(p=>p.desc.isSpraycoster))
                {
                    foreach(var p in subset)
                    {
                        if(!p.desc.isSpraycoster || !ConstructionClearance.SprayFits(f,p,false))
                            return GapRefused(plan,p,"coater clearance");
                        for(int slot=0;slot<2;slot++)
                        {
                            int k=CoaterBelt(plan,p,slot);
                            if(k>=0 ? !Marked(a.I[k]) || !ConstructionRecovery.Matches(f,a.I[k],plan.Parts[k]) :
                                !PaidCoaterBelt(p,slot)) return GapRefused(plan,p,"coater belt");
                        }
                    }
                    return true;
                }
                try { ConstructionClearance.RequireUnpaid(f,subset); }
                catch(RejectedSorterSite ex) { return GapRefused(plan,ex.Arm,ex.Message); }
                catch(RejectedPowerSite ex) { return GapRefused(plan,ex.Node,ex.Message); }
                catch(RejectedMineSite ex) { return GapRefused(plan,ex.Mine,ex.Message); }
                catch(ProductionSiteUnavailable ex)
                {
                    var blocked=subset.FirstOrDefault(p=>ex.Message.StartsWith(LayoutPlanner.ItemName(p.item.ID)+" ·",StringComparison.Ordinal));
                    return GapRefused(plan,blocked ?? subset.FirstOrDefault(),ex.Message);
                }
                return true;
            }
            private void FillGap(BlockRecord line,BlockRecord a,BuildPreview part,int i,int id,StationComponent h)
            {
                var gone=a.Get("missing");
                int prior=gone==null ? 0 : gone.I[i];
                a.I[i]=id;
                marks[id]=FactoryStock.Generation(f,id);
                if(prior!=0) foreach(var t in sprayRows.Where(x=>x.Feed==h || x.Buyer==h))
                {
                    if(t.Entities!=null) for(int k=0;k<t.Entities.Length;k++) if(t.Entities[k]==prior) t.Entities[k]=id;
                    if(t.Machines!=null) for(int k=0;k<t.Machines.Length;k++) if(t.Machines[k]==prior) t.Machines[k]=id;
                }
                if(prior!=0) foreach(var lane in oreLanes.Where(x=>x.Pad==h))
                    for(int k=0;k<lane.Ids.Length;k++)
                        if(lane.Ids[k]==prior) { lane.Ids[k]=id; lane.Serial[k]=marks[id]; }
                if(part.desc.veinMiner || part.desc.oilMiner)
                {
                    var paid=paidMiners.FirstOrDefault(x=>x.Entity==prior && (prior==id || !marks.ContainsKey(prior)));
                    if(paid==null)
                    {
                        paid=new PaidMiner {Item=line.Get("feeds").I.FirstOrDefault(),Rate=RawRate(part)};
                        paidMiners.Add(paid);
                    }
                    paid.Entity=id; paid.Generation=marks[id];
                }
                List<int> ids;
                if(!hardware.TryGetValue(h.id,out ids)) hardware.Add(h.id,ids=new List<int>());
                if(!ids.Contains(id)) ids.Add(id);
                partLines[id]=line;
                var belts=a.Get("belts");
                if(belts!=null && belts.I[i]>0) laneIds[id]=belts.I[i];
            }
            private void FinishRepair()
            {
                var line=repairing;
                var a=line.Get("layout");
                var plan=ConstructionLedger.Read(a.Bytes).Single();
                for(int n=0;n<repairIndices.Length;n++)
                {
                    int i=repairIndices[n],id=job.GetBuiltEntity(parts[n]);
                    if(id<=0 || FactoryStock.Generation(f,id)<=0 || !ConstructionRecovery.Matches(f,id,plan.Parts[i]))
                    { RetryGap(line,"unconfirmed payment",i); return; }
                    FillGap(line,a,parts[n],i,id,dock);
                }
                plan.Owners=a.I;
                bool pending=a.I.Any(id=>id==0 || id<-1);
                if(!pending && !ConstructionRecovery.Rejoin(f,plan,false))
                {
                    if(repairIndices.Length>0)
                    {
                        a.T[0]=GameMain.gameTick+1;
                        a.Add("verify");
                        End("repair check links");
                        return;
                    }
                    var gap=a.Get("gap");
                    if(a.Get("visit")==null && gap!=null && !AutomationActor.Away && (actor.position-gap.Point()).sqrMagnitude>900)
                    {
                        a.Add("visit");
                        a.T[0]=GameMain.gameTick;
                        End("repair visit");
                        try { removalWalk=SurfaceWalk.BeginApproach(actor,gap.Point(),5,25); walkOwner=line; walkIndex=-1; }
                        catch(ProductionSiteUnavailable ex) { Log("repair visit "+ex.Message); }
                        return;
                    }
                    RetryGap(line,"links",-1); return;
                }
                var missing=a.Get("missing");
                foreach(int i in Enumerable.Range(0,a.I.Length).Where(k=>a.I[k]>0 && missing!=null && missing.I[k]!=0))
                {
                    var p=plan.Parts[i];
                    if(!p.desc.isBelt || p.inputObjId!=dock.entityId && (p.input==null || !p.input.desc.isStation)) continue;
                    int material;
                    if(!laneIds.TryGetValue(a.I[i],out material)) continue;
                    int slot=Array.FindIndex(dock.storage,s=>s.itemId==material);
                    int port=p.inputFromSlot,belt=f.entityPool[a.I[i]].beltId;
                    if(slot<0 || PrivateSlot(dock,slot) || port<0 || port>=dock.slots.Length ||
                        !StationFeed.OutputPort(f,dock,port,belt,0) && !StationFeed.OutputPort(f,dock,port,belt,slot+1))
                    { RetryGap(line,"output port",i); return; }
                    lock(dock.storage) dock.slots[port].storageIdx=slot+1;
                }
                if(!pending)
                {
                    foreach(int id in plan.Owners) if(id>0) FactoryStock.RefreshArm(f,id);
                    if(missing!=null && plan.Parts.Where((p,i)=>missing.I[i]>0).Any(p=>p.desc.isBelt))
                        Log("repair belt links verified row="+line.S[0]);
                }
                a.T[1]=GameMain.gameTick+216000;
                a.Children.RemoveAll(c=>c.Key=="mended" && (c.T.Length==0 || c.T[0]<=GameMain.gameTick));
                foreach(int i in repairIndices.Where(i=>a.All("taken").Any(t=>t.I[0]==i)).Distinct())
                    a.Add("mended",a.Get("types").I[i],i).T=new[]{a.T[1]};
                if(pending)
                {
                    urgent.Add(line);
                    End("repair done, another gap pending");
                    return;
                }
                ResumeLine(line,a,dock);
                End("repair.done");
            }
            private void ResumeLine(BlockRecord line,BlockRecord a,StationComponent h)
            {
                Flow flow;
                if(suspended.TryGetValue(line,out flow))
                {
                    if(flow!=null) flows[h]=flow;
                    suspended.Remove(line); AdjustLine(line,1);
                }
                a.T[0]=0;
                bool kept=a.Get("keep")!=null || a.All("taken").Any(t=>t.I.Length>0 && t.I[0]>=0 &&
                    t.I[0]<a.I.Length && a.I[t.I[0]]==-1);
                bool given=a.Get("given")!=null;
                a.Children.RemoveAll(c=>c.Key=="planWait" || c.Key=="setupVisit" || c.Key=="setupDone" || c.Key=="roomWait" ||
                    c.Key=="gap" || c.Key=="missing" || c.Key=="taken" || c.Key=="playerWait" || c.Key=="keep" ||
                    c.Key=="retry" || c.Key=="stage" || c.Key=="verify" || c.Key=="stockTried" || c.Key=="given" || c.Key=="drones" || c.Key=="visit");
                if(!kept && !given) CompanionNews.Tell("repair.done",place:(int)a.T[2]);
            }
            private void SurveyRows()
            {
                InspectParts();
                long now=GameMain.gameTick;
                halted.Clear();
                blockedRates.Clear();
                blockedSource.Clear();
                hungry.Clear();
                var running=new HashSet<int>();
                var dry=new HashSet<int>();
                foreach(var pair in flows)
                {
                    var h=pair.Key; var line=pair.Value;
                    if(h.storage==null || h.id<=0 || h.id>=f.transport.stationCursor || f.transport.GetStationComponent(h.id)!=h) continue;
                    if(line.Key=="Crack" && OilClosed(h) || line.Key=="Recycle" && GasClosed(h))
                    {
                        line.Empty.Clear();
                        foreach(int id in line.Out) blockedRates.Accumulate(id,line.Rated.At(id));
                        continue;
                    }
                    int missing=0,full=0;
                    bool half=false;
                    dry.Clear();
                    foreach(var s in h.storage)
                    {
                        // Residual cargo and the first handful of a new
                        // delivery are not enough to restart at rated speed.
                        if(line.In.Contains(s.itemId) && s.localLogic==ELogisticStorage.Demand &&
                            s.count<Math.Max(1,Math.Min(s.max/10,60)))
                        {
                            dry.Add(s.itemId);
                            if(missing==0 || s.count==0) missing=s.itemId;
                        }
                        if(line.Out.Contains(s.itemId) && s.max>0)
                        {
                            if(s.count>=s.max) full=s.itemId;
                            if(s.count*2>=s.max) half=true;
                        }
                    }
                    bool halves=RowKind(line.Key)=="Import" && PlayerStock.Grown(f);
                    if(halves)
                    {
                        // The two smelter banks have independent ores and outlets.
                        foreach(var s in h.storage)
                            if(line.Out.Contains(s.itemId) && s.max>0 && s.count*2>=s.max) dry.Remove(s.itemId-102);
                        missing=dry.FirstOrDefault();
                    }
                    else
                    {
                        if(full>0 || half) missing=0;
                        if(missing==0) dry.Clear();
                    }
                    line.Observe(now,dry,full);
                    foreach(int id in line.In)
                        if(!dry.Contains(id)) line.Empty.Remove(id);
                        else if(!line.Empty.ContainsKey(id)) line.Empty[id]=now;
                    if(line.Missing!=missing || line.Full!=full)
                    {
                        line.Since=now; line.Missing=missing; line.Full=full;
                    }
                    if(full==0 && missing==0 || now-line.Since<7200)
                    {
                        running.UnionWith(line.Out);
                        continue;
                    }
                    if(missing!=0) hungry[line.Key]=line;
                    foreach(int id in line.Out)
                    {
                        if(halves && id!=full && !dry.Contains(id-102))
                        {
                            running.Add(id);
                            if(BalanceNote("import"+h.id+"/"+id,full+"/"+missing))
                                Log("import independent id="+h.id+" running="+id+" full="+full+" missing="+missing);
                            continue;
                        }
                        // A full slot is still available. Its coproduct
                        // cannot flow, even if other rows keep running.
                        if(id!=full)
                        {
                            blockedRates.Accumulate(id,line.Rated.At(id));
                            if(!blockedSource.ContainsKey(id) || missing!=0) blockedSource[id]=line;
                        }
                        if(!halted.ContainsKey(id) || full==id || full>0 && halted[id].Full==0)
                            halted[id]=line;
                    }
                }
                foreach(int id in running) halted.Remove(id);
                gasSupply=imports.IceGiant ? imports.GasSupply : ImportedHydrogen();
            }
            private double ImportedHydrogen()
            {
                var ports=owned.Concat(new[]{hub}).Concat(parent.owner.Standing(f.planet,1120)).Distinct()
                    .Where(h=>h!=null && h.storage!=null && h.id>0 && h.id<f.transport.stationCursor &&
                        f.transport.GetStationComponent(h.id)==h && h.isStellar &&
                        h.storage.Any(s=>s.itemId==1120 && s.remoteLogic==ELogisticStorage.Demand &&
                            s.localLogic==ELogisticStorage.Supply)).ToArray();
                int ships=ports.Sum(h=>h.workShipCount+h.idleShipCount);
                if(ships<=0) return 0;
                var collector=LDB.items.Select(ItemProto.stationCollectorId);
                if(collector==null) return 0;
                var d=collector.prefabDesc;
                double rate=0;
                foreach(var p in f.planet.star.planets.Where(p=>p.type==EPlanetType.Gas &&
                    p.factory!=null && p.factory.transport!=null && p.gasItems!=null && p.gasSpeeds!=null))
                {
                    int i=Array.IndexOf(p.gasItems,1120);
                    if(i<0 || i>=p.gasSpeeds.Length) continue;
                    int count=p.factory.transport.stationPool.Take(p.factory.transport.stationCursor)
                        .Count(s=>s!=null && s.id>0 && s.isCollector && s.planetId==p.id);
                    rate+=count*LogisticsSimulation.CollectorPerMinute(p.gasSpeeds[i],d.stationCollectSpeed,
                        p.gasTotalHeat,d.workEnergyPerTick,GameMain.history.miningSpeedScale);
                }
                double transport=FactoryStock.Freight(f).TransportRate(1120);
                return Math.Min(rate,transport>0 ? transport : ships*100d);
            }
            private Block Relieve(Rates duty,int item,Flow line,HashSet<int> seen)
            {
                // Do not build another buyer of an empty slot. An input
                // that has stock in transit may simply need time to arrive.
                stopped=true;
                if(line.Full==0 && line.Missing>0)
                {
                    int id=line.Missing;
                    // Raw demand can outgrow a study-only estimate. A
                    // stalled buyer corroborates the excess nominal draw.
                    if(!feeds.Contains(id) || Short(duty,id) || halted.ContainsKey(id) ||
                        id<=1007 && Supply(id)<used.At(id) && DryInput(id))
                        return Upstream(duty,id,seen);
                    return null;
                }
                // For co-products look for a useful consumer of the
                // blocking product, or a missing input of such a consumer.
                if(line.Full==item || line.Full==0) return null;
                if(item==1120 && line.Full==1114 && (DryCrack || !GasIdle && RunningGas<Required(duty,1120)) && !flows.Any(p=>p.Value.Key=="Crack" && OilClosed(p.Key)) &&
                    OrderAllowed("Crack") && !hungry.ContainsKey("Crack") && !CrackChoked() && CrackWorth &&
                    GameMain.history.RecipeUnlocked(58) && Available(1120)>=10)
                    return Schedule.First(b=>b.Key=="Crack");
                foreach(var buyer in flows.Values.Where(b=>b.In.Contains(line.Full) &&
                    b.Missing!=0 && b.Missing!=line.Full && b.Full==0))
                {
                    if(!Short(duty,buyer.Missing) && !halted.ContainsKey(buyer.Missing)) continue;
                    var order=Upstream(duty,buyer.Missing,seen);
                    if(order!=null) return order;
                }
                foreach(var b in Schedule)
                {
                    if(b.East<=0 || installed.Contains(b.Key) || !Choose(b)) continue;
                    var r=LDB.recipes.Select(b.East);
                    if(!r.Items.Contains(line.Full)) continue;
                    int product=(b.Cascade ? LDB.recipes.Select(b.West) : r).Results[0];
                    if(Short(duty,product)) return b;
                }
                return null;
            }
            private bool BaseCapacity()
            {
                foreach(int id in new[]{1102,1202,1204,1206})
                {
                    double goal=Required(studyNeed,id);
                    if(Supply(id)+.01<goal && Available(id)<goal*4) return false;
                }
                return true;
            }
            // Hold discretionary mall restocks while the first Purple
            // and Green chains come online. An empty kit bin still wins.
            internal bool ProcessorPriority
            {
                get { return HasReader && !feeds.Contains(6005) &&
                    (installed.Contains("Plastic2") || feeds.Contains(1402) || Purple); }
            }
            private readonly HashSet<StationComponent> heldBuyers=new HashSet<StationComponent>();
            private long reviewProcessors;
            private bool BuyProcessors(StationComponent h)
            {
                if(!ProcessorPriority) return true;
                bool held=heldBuyers.Contains(h);
                if(h==kits) return KitStock(Planetary)<(held ? 2 : 4);
                if(h==importBank)
                    return SlotCount(hub,1105)<200 || SlotCount(hub,1106)<200 ||
                        SlotCount(h,1303)<(held ? 40 : 80);
                // Only the drone assembly row is considered here.
                return SlotCount(h,Drone)<(held ? 30 : 90);
            }
            private bool ReviewProcessors()
            {
                long now=GameMain.gameTick;
                if(now<reviewProcessors || !ProcessorPriority && heldBuyers.Count==0 ||
                    !OrderAllowed("ProcessorReserve")) return false;
                reviewProcessors=now+1800;
                foreach(var h in owned)
                {
                    if(f.transport.GetStationComponent(h.id)!=h ||
                        h!=kits && h!=importBank && !h.storage.Any(s=>s.itemId==Drone &&
                            s.localLogic==ELogisticStorage.Supply)) continue;
                    bool paused=heldBuyers.Contains(h);
                    if(!h.storage.Any(s=>s.itemId==1303 && s.localLogic==(paused ?
                        ELogisticStorage.None : ELogisticStorage.Demand))) continue;
                    if(BuyProcessors(h)!=paused) continue;
                    dock=h; name="ProcessorReserve"; phase="processors visit"; start=now;
                    return true;
                }
                return false;
            }
            private void ReserveProcessors()
            {
                if(dock==null || f.transport.GetStationComponent(dock.id)!=dock || !owned.Contains(dock))
                { End("gone"); return; }
                if(!Near(dock)) return;
                int i=Array.FindIndex(dock.storage,s=>s.itemId==1303);
                bool buy=BuyProcessors(dock);
                if(i>=0 && heldBuyers.Contains(dock)==buy)
                {
                    var slot=dock.storage[i];
                    if(slot.localLogic==(buy ? ELogisticStorage.None : ELogisticStorage.Demand))
                    {
                        f.transport.SetStationStorage(dock.id,i,1303,slot.max,buy ?
                            ELogisticStorage.Demand : ELogisticStorage.None,slot.remoteLogic,actor);
                        RememberSettings(dock);
                if(buy) heldBuyers.Remove(dock);
                        else heldBuyers.Add(dock);
                        FactoryStock.Changed(f);
                        Log("processor reserve station="+dock.id+" buying="+buy+" held="+slot.count);
                    }
                }
                reviewProcessors=GameMain.gameTick+1800;
                End("checked");
            }
            // All feeds remain live while the independent Mk.III belt is
            // built. Cross each final input before the first sorter, even
            // private intermediate belts that never visit a station.
            private static readonly int[] SprayOrder={83,102,52,81,70,80,55,31,33,25,23};
            private static bool ChemicalCoat(int recipe)
            {
                return recipe==31 || recipe==33 || recipe==25 || recipe==23;
            }
            private int[] sprayMachines;
            private sealed class SprayRow
            {
                internal StationComponent Buyer,Feed;
                internal LayoutPlanner.StationRow Source,PaidRail;
                internal Vector3 Approach;
                internal long Generation;
                internal bool Shared;
                internal int Receipts;
                internal RecipeProto Recipe;
                internal BuildPreview[] Addons;
                internal int[] Entities,Machines;
                internal double Base,Bonus;
                internal long Retry;
                internal bool Started;
            }
            private readonly List<SprayRow> sprayRows=new List<SprayRow>();
            private readonly Rates extraOutput=new Rates();
            private SprayRow conversion;
            private void NoteSprayRow()
            {
                var unit=row.Layout.FirstOrDefault(p=>SprayOrder.Contains(p.recipeId));
                if(unit==null) return;
                var r=LDB.recipes.Select(unit.recipeId);
                Flow flow;
                if(!r.productive || !flows.TryGetValue(dock,out flow) || flow.Rated.At(r.Results[0])<=0) return;
                if(sprayMachines==null || sprayMachines.Length==0 || sprayMachines.Any(i=>i<=0)) return;
                sprayRows.Add(new SprayRow {Buyer=dock,Source=row,Recipe=r,Machines=sprayMachines,
                    Base=flow.Rated.At(r.Results[0])});
            }
            // Reserve the option to cross the three launch lanes with a
            // paid upper belt. A missing pad never blocks the original row.
            private BuildPreview[] SprayPlot(string key,LayoutPlanner.StationRow r,BuildPreview[] layout)
            {
                var grid=new BeltSurfaceGrid(f.planet,r.Tower.lpos);
                if(!DysonResearch.HasCoater()) return null;
                var desc=LDB.items.Select(2313).prefabDesc;
                foreach(int col in new[]{6,5})
                {
                    bool dry=true;
                    for(int y=-1;y<=1;y++)
                    {
                        var p=grid.World(new BeltRouting.Cell(col,y));
                        var east=grid.World(new BeltRouting.Cell(col+1,y))-p;
                        var rot=Quaternion.LookRotation(Vector3.ProjectOnPlane(east,p.normalized),p.normalized);
                        if(!SurfaceGround.FacilityFits(f.planet,desc,p,rot)) { dry=false; break; }
                    }
                    if(!dry) continue;
                    foreach(int sign in new[]{-1,1})
                    for(int dist=12;dist<=17;dist++)
                    foreach(int shift in new[]{0,1,-1})
                    {
                        var at=new BeltRouting.Cell(col-1+shift,sign*dist);
                        if(!grid.Contains(at)) continue;
                        var pos=grid.World(at);
                        var line=new LayoutPlanner.StationRow(f.planet,pos,Planetary,0,true);
                        if(!StationPlacement.Fits(f.planet,line.Tower.desc,pos,line.Tower.lrot) ||
                            !SurfaceGround.FacilityFits(f.planet,line.Tower.desc,pos,line.Tower.lrot) ||
                            !line.SprayLine(-shift,-sign,dist+2) || HitsPlot(key,line.Layout) || HitsWell(line.Layout))
                            continue;
                        var plan=layout.Concat(line.Layout).ToArray();
                        if(ConstructionClearance.Fits(f,plan)) return plan;
                    }
                }
                return null;
            }
            // One Mk.III pass per unsprayed ingredient. The duty is in
            // items per minute at installed speed, before bonus output.
            private double SprayLoad(SprayRow target)
            {
                return target.Base*target.Recipe.ItemCounts.Sum()/target.Recipe.ResultCounts[0]/
                    LDB.items.Select(1143).HpMax;
            }
            private double sprayGoal;
            private Block SpraySupply()
            {
                if(!feeds.Contains(6005) || !DysonResearch.HasCoater()) return null;
                if(!feeds.Contains(1143))
                    return Schedule.FirstOrDefault(b=>(b.Key=="SprayBase" || b.Key=="Spray") && Choose(b));
                // Repeat both paid templates. A faster final assembler alone
                // cannot raise supply above half of the available Mk.II rate.
                string nextPart=2*sprayGoal>made.At(1142)+.001 ? "SprayBase" :
                    sprayGoal>made.At(1143)+.001 ? "Spray" : null;
                if(nextPart==null || !OrderAllowed(nextPart)) return null;
                Log("spray expand "+nextPart+" need="+sprayGoal.ToString("0.##")+
                    " ratedII="+made.At(1142)+" ratedIII="+made.At(1143));
                return Schedule.First(b=>b.Key==nextPart);
            }
            // A paid upper belt is a durable checkpoint for this job.
            // Never order spray for a partial set. Use only paid heads
            // still linked to both belts, even after a late builder fault.
            private BuildPreview[] MissingHeads(SprayRow target)
            {
                var missing=new List<BuildPreview>();
                var found=new int[target.Addons.Length];
                for(int k=0;k<found.Length;k++)
                {
                    var p=target.Addons[k];
                    for(int i=1;i<f.entityCursor;i++)
                    {
                        var e=f.entityPool[i];
                        if(e.id!=i || e.protoId!=2313 || (e.pos-p.lpos).sqrMagnitude>.0001f ||
                            FactoryStock.Generation(f,i)<=0) continue;
                        bool linked=true;
                        for(int slot=0;slot<2;slot++)
                        {
                            bool sends; int other,remote;
                            f.ReadObjectConn(i,slot,out sends,out other,out remote);
                            linked&=sends && ConstructionClearance.SprayLink(f,p,i,slot,other,remote);
                        }
                        if(linked) { found[k]=i; break; }
                    }
                    if(found[k]==0) missing.Add(p);
                }
                target.Entities=missing.Count==0 ? found : null;
                return missing.ToArray();
            }
            private void FitCoaters()
            {
                if(!SameTower()) throw new ProductionSiteUnavailable("paid spray feed gone");
                var missing=MissingHeads(conversion);
                ClearJob();
                if(missing.Length==0) phase="setup";
                else Start(new AutoBuilder(missing,stand,name,FactoryStock.In(f),.02),"coaters");
            }
            private bool PlanSpray()
            {
                if(!feeds.Contains(1143) || !GameMain.history.ItemUnlocked(2313) ||
                    GameMain.history.buildMaxHeight<4f/3 || Available(1143)<10) return false;
                // Its tower takes forty processors. In T95 the builder stood
                // twenty minutes for them with the ejectors still to come.
                // A paid rail needs its heads only.
                bool tower=Available(1303)>=40 || KitStock(Planetary)+RemoteIndustry.Spendable(actor,Planetary)>0;
                if(!sprayRows.Any(t=>SprayDue(t,tower))) return false;
                coatPlan=SpraySurvey(tower).GetEnumerator();
                name="Spray survey"; phase="coat"; start=GameMain.gameTick;
                return true;
            }
            private bool SprayDue(SprayRow target,bool tower)
            {
                return !target.Started && target.Retry<=GameMain.gameTick && (tower || target.PaidRail!=null) &&
                    (!ChemicalCoat(target.Recipe.ID) || installed.Contains("Ejectors2")) &&
                    OrderAllowed("Coat"+target.Recipe.ID) && f.transport.GetStationComponent(target.Buyer.id)==target.Buyer;
            }
            // Eleven buyers without a site took six seconds in one tick.
            // A fixed number of attempts per tick keeps every run the same.
            private IEnumerator<int> coatPlan;
            private bool coatFits;
            private void AdvanceCoat()
            {
                long now=GameMain.gameTick;
                if(coatPlan==null) { End("survey dropped"); return; }
                long allowance=SearchBudget.Ticks(2);
                if(allowance<=0) return;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                for(int n=0;n<4;n++)
                {
                    if(SurveyStep(ref coatPlan))
                    {
                        if(System.Diagnostics.Stopwatch.GetTimestamp()-began>=allowance) return;
                        continue;
                    }
                    coatPlan.Dispose(); coatPlan=null;
                    if(conversion==null) { End("no coater site"); next=now; return; }
                    phase=null;
                    Build();
                    return;
                }
            }
            private IEnumerable<int> SpraySurvey(bool tower)
            {
                foreach(var target in sprayRows.Where(t=>SprayDue(t,tower))
                    .OrderBy(t=>Array.IndexOf(SprayOrder,t.Recipe.ID)).ToArray())
                {
                    string key="Coat"+target.Recipe.ID;
                    if(!SprayDue(target,tower)) continue;
                    target.Retry=GameMain.gameTick+54000;
                    if(target.PaidRail!=null)
                    {
                        if(target.Feed.id<=0 || f.transport.GetStationComponent(target.Feed.id)!=target.Feed ||
                            FactoryStock.Generation(f,target.Feed.entityId)!=target.Generation) continue;
                        var missing=MissingHeads(target);
                        var power=QuotedGrid();
                        int main=power.BlockGrid();
                        if(main<=0 || power.BlockReserve(main)<SprayPower(target)+missing.Sum(p=>p.desc.workEnergyPerTick) ||
                            missing.Any(p=>!ConstructionClearance.SprayFits(f,p,false))) continue;
                        row=target.PaidRail; parts=missing; stand=target.Approach; onHub=target.Shared;
                    }
                    else
                    {
                        coatFits=false;
                        foreach(int step in QuoteSpray(target,key)) yield return step;
                        if(!coatFits) continue;
                    }
                    double need=used.At(1143)+SprayLoad(target);
                    sprayGoal=Math.Max(sprayGoal,need);
                    if(need>Math.Min(made.At(1143),made.At(1142)/2)+.001 ||
                        !SurfacePower.BookSpray(f,target.Machines,true))
                    {
                        row=null; parts=null; onHub=false;
                        target.Retry=GameMain.gameTick+3600;
                        continue;
                    }
                    Log(key+" reserved buyer="+target.Buyer.id+" machines="+target.Machines.Length+
                        " power="+SprayPower(target)+" duty="+need.ToString("0.##"));
                    name=key; conversion=target; start=GameMain.gameTick;
                    attempts.TryGetValue(name,out failures);
                    items=new[]{1143};
                    if(target.PaidRail!=null)
                    {
                        dock=target.Feed; setupGeneration=target.Generation;
                        configured=dock.storage.Any(s=>s.itemId==1143) ? 1 : 0;
                        Log(key+" resuming buyer="+target.Buyer.id+" missing="+parts.Length);
                    }
                    yield break;
                }
            }
            // After the direct and spare-slot quotes, look for a dry
            // pad off the lane axis. Limit the number of routed quotes.
            private IEnumerable<Vector3> SprayPads(Vector3 front,int sign)
            {
                var grid=new BeltSurfaceGrid(f.planet,front,Vector3.zero,true);
                var d=LDB.items.Select(Planetary).prefabDesc;
                foreach(int y in new[]{10,13,16,7,19,4,1,22,25})
                foreach(int x in new[]{0,4,-4,8,-8,12,-12,16,-16,20,-20,24,-24})
                {
                    var cell=new BeltRouting.Cell(x,y*sign);
                    if(!grid.Contains(cell)) continue;
                    var p=grid.World(cell);
                    var q=Maths.SphericalRotation(p,0);
                    if(StationPlacement.Fits(f.planet,d,p,q) && SurfaceGround.FacilityFits(f.planet,d,p,q))
                        yield return p;
                }
            }
            private IEnumerable<int> SpareSpray(SprayRow target,string key,BuildPreview[] tools,Vector3 front,Vector3 back,SurfacePower power,int main,long reserve,int sign)
            {
                var buyers=flows.Keys.Where(s=>s.id>0 && owned.Contains(s) && flows[s].In.Length>0 &&
                    f.transport.GetStationComponent(s.id)==s && f.entityPool[s.entityId].protoId==Planetary &&
                    s.storage.Any(a=>a.itemId==0 && a.count==0) && !s.storage.Any(a=>a.itemId==1143) &&
                    s.idleDroneCount+s.workDroneCount>0 &&
                    (f.entityPool[s.entityId].pos-front).sqrMagnitude<36*36)
                    .OrderBy(s=>(f.entityPool[s.entityId].pos-front).sqrMagnitude).ThenBy(s=>s.id);
                // An existing spray demand can serve a second rail on a
                // different unused port. Never repurpose a supply or ore pad.
                var paired=sprayRows.Where(t=>t.Started && t.Feed!=null && t.Feed.id>0 &&
                    f.transport.GetStationComponent(t.Feed.id)==t.Feed &&
                    FactoryStock.Generation(f,t.Feed.entityId)==t.Generation &&
                    t.Feed.storage.Any(a=>a.itemId==1143 && a.localLogic==ELogisticStorage.Demand) &&
                    t.Feed.idleDroneCount+t.Feed.workDroneCount>0 &&
                    (f.entityPool[t.Feed.entityId].pos-front).sqrMagnitude<42*42)
                    .GroupBy(t=>t.Feed).Where(g=>g.Count()==1).Select(g=>g.Key)
                    .OrderBy(s=>(f.entityPool[s.entityId].pos-front).sqrMagnitude).ThenBy(s=>s.id);
                var options=sign==0 ? buyers.Concat(paired).Select(s=>new {Station=s,Pos=f.entityPool[s.entityId].pos}) :
                    SprayPads(front,sign).Take(8).Select(p=>new {Station=(StationComponent)null,Pos=p});
                foreach(var option in options)
                {
                    var pos=option.Pos;
                    var feed=option.Station;
                    var ports=LDB.items.Select(Planetary).prefabDesc.portPoses;
                    for(int port=0;port<ports.Length;port++)
                    {
                        if(feed!=null && !SurfaceSupply.LocalInputFree(f,feed,port)) continue;
                        yield return 1;
                        var r=new LayoutPlanner.StationRow(f.planet,pos,Planetary,feed==null ? 0 : feed.entityId,false,true);
                        if(!r.SprayBranch(port,front,back,tools)) continue;
                        var layout=r.Layout.ToArray();
                        if(HitsPlot(key,layout) || HitsWell(layout) || !ConstructionClearance.Fits(f,layout) ||
                            !StationPlacement.TryApproach(f.planet,actor.position,pos,r.Tower.desc,out stand)) continue;
                        long work;
                        var poles=power.SprayPoles(layout,tools,pos,stand,actor.mecha.buildArea-2,main,out work);
                        if(poles==null || power.BlockReserve(main)<reserve+work || HitsPlot(key,poles) ||
                            !ConstructionClearance.Fits(f,poles.Concat(layout).ToArray())) continue;
                        target.Addons=tools; target.Feed=feed;
                        row=r; parts=poles.Concat(layout).ToArray(); onHub=feed!=null;
                        Log(key+" planned buyer="+target.Buyer.id+" count="+tools.Length+(onHub ? " shared="+feed.id : " routed")+
                            " poles="+poles.Length+" belts="+r.Belts.Count);
                        coatFits=true;
                        yield break;
                    }
                }
            }
            private static long SprayPower(SprayRow target)
            {
                return target.Source.Layout.Where(p=>p.recipeId==target.Recipe.ID)
                    .Sum(p=>p.desc.workEnergyPerTick*Cargo.powerTable[LDB.items.Select(1143).Ability]/1000L);
            }
            private IEnumerable<int> QuoteSpray(SprayRow target,string key)
            {
                var origin=f.entityPool[target.Buyer.entityId].pos;
                var grid=new BeltSurfaceGrid(f.planet,origin);
                int dir=Math.Sign(grid.Cell(target.Source.Layout.First(p=>p.recipeId==target.Recipe.ID).lpos).X);
                // Never credit both faces of a mirrored block after
                // outfitting just one of its two independent feed paths.
                if(target.Source.Layout.Any(p=>p.recipeId==target.Recipe.ID &&
                    Math.Sign(grid.Cell(p.lpos).X)!=dir)) yield break;
                var machine=LDB.items.Select(2313);
                var power=QuotedGrid();
                int main=power.BlockGrid();
                long reserve=SprayPower(target);
                int lanes=0,clear=0,covered=0,pads=0,paths=0;
                foreach(int col in new[]{6,5,4,7})
                {
                    var belts=target.Source.Belts.Where(p=>target.Recipe.Items.Contains(p.Value) &&
                        grid.Cell(p.Key.lpos).X==dir*col).ToArray();
                    if(belts.Select(p=>p.Value).Distinct().Count()!=target.Recipe.Items.Length) continue;
                    lanes++;
                    foreach(int facing in new[]{dir,-dir})
                    {
                        var tools=belts.Select(p=>{
                            var position=p.Key.lpos;
                            var cell=grid.Cell(position);
                            var next=grid.World(new BeltRouting.Cell(cell.X+facing,cell.Y));
                            var rot=Quaternion.LookRotation(Vector3.ProjectOnPlane(next-position,position.normalized),position.normalized);
                            return new BuildPreview {item=machine,desc=machine.prefabDesc,lpos=position,lpos2=position,
                                lrot=rot,lrot2=rot,condition=EBuildCondition.Ok,parameters=new int[0]};
                        }).ToArray();
                        if(!tools.All(p=>ConstructionClearance.SprayFits(f,p,true))) continue;
                        clear++;
                        if(main<=0) continue;
                        if(power.CoveredGrid(tools)==main) covered++;
                        int x=col*dir-facing;
                        if(Math.Abs(x)<4) continue;
                        foreach(int sign in new[]{-1,1})
                        {
                            int from=belts.Max(p=>grid.Cell(p.Key.lpos).Y*sign);
                            int to=belts.Min(p=>grid.Cell(p.Key.lpos).Y*sign)-1;
                            if(power.BlockReserve(main)<reserve+tools.Length*machine.prefabDesc.workEnergyPerTick) continue;
                            foreach(int step in SpareSpray(target,key,tools,grid.World(new BeltRouting.Cell(x,sign*(from+1))),
                                grid.World(new BeltRouting.Cell(x,sign*to)),power,main,reserve,0)) yield return step;
                            if(coatFits) yield break;
                            for(int dist=Math.Max(12,from+9);dist<=23;dist++)
                            foreach(int shift in new[]{0,1,-1})
                            {
                                var at=new BeltRouting.Cell(x+shift,sign*dist);
                                if(!grid.Contains(at)) continue;
                                var point=grid.World(at);
                                var r=new LayoutPlanner.StationRow(f.planet,point,Planetary,0);
                                if(!StationPlacement.Fits(f.planet,r.Tower.desc,point,r.Tower.lrot)) continue;
                                yield return 1;
                                pads++;
                                if(!r.SprayLine(-shift,-sign,dist-to)) continue;
                                var layout=r.Layout.ToArray();
                                if(!ConstructionClearance.SprayRail(f,layout,tools)) continue;
                                if(HitsPlot(key,layout) || HitsWell(layout) || !ConstructionClearance.Fits(f,layout)) continue;
                                paths++;
                                if(!StationPlacement.TryApproach(f.planet,actor.position,point,r.Tower.desc,out stand)) continue;
                                long work;
                                var poles=power.SprayPoles(layout,tools,point,stand,actor.mecha.buildArea-2,main,out work);
                                if(poles==null || power.BlockReserve(main)<work+reserve ||
                                    HitsPlot(key,poles) || !ConstructionClearance.Fits(f,poles.Concat(layout).ToArray())) continue;
                                row=r; parts=poles.Concat(layout).ToArray();
                                target.Addons=tools; target.Feed=null;
                                Log(key+" planned buyer="+target.Buyer.id+" count="+tools.Length+" x="+x+" distance="+dist+
                                    " poles="+poles.Length+" belts="+r.Belts.Count+" extraPower="+reserve);
                                coatFits=true;
                                yield break;
                            }
                            foreach(int step in SpareSpray(target,key,tools,grid.World(new BeltRouting.Cell(x,sign*(from+1))),
                                grid.World(new BeltRouting.Cell(x,sign*to)),power,main,reserve,sign)) yield return step;
                            if(coatFits) yield break;
                        }
                    }
                }
                Log(key+" unavailable buyer="+target.Buyer.id+" lanes/clear/power/pads/paths="+
                    lanes+"/"+clear+"/"+covered+"/"+pads+"/"+paths);
            }
            private bool Primed(int entity)
            {
                if(entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity) return false;
                int id=f.entityPool[entity].spraycoaterId;
                if(id<=0 || id>=f.cargoTraffic.spraycoaterCursor) return false;
                var s=f.cargoTraffic.spraycoaterPool[id];
                if(s.id!=id || s.entityId!=entity || s.incCount<=0 || s.incItemId!=1143 ||
                    s.incBeltId<=0 || s.cargoBeltId<=0 || s.pcId<=0) return false;
                int network=f.powerSystem.consumerPool[s.pcId].networkId;
                return network>0 && f.powerSystem.netPool[network].consumerRatio>=.99;
            }
            private void ReviewSpray()
            {
                foreach(var target in sprayRows)
                {
                    Flow flow;
                    if(!target.Started || target.Entities==null || !flows.TryGetValue(target.Buyer,out flow)) continue;
                    bool live=f.transport.GetStationComponent(target.Buyer.id)==target.Buyer && target.Entities.All(Primed);
                    double bonus=live ? target.Base*Cargo.incTable[LDB.items.Select(1143).Ability]/1000d : 0;
                    if(bonus==target.Bonus) continue;
                    int item=target.Recipe.Results[0];
                    double change=bonus-target.Bonus;
                    made.Accumulate(item,change);
                    extraOutput.Accumulate(item,change);
                    flow.Rated.Accumulate(item,change);
                    target.Bonus=bonus;
                    Log("spray buyer="+target.Buyer.id+" item="+item+" bonus="+bonus);
                }
            }
            private void RegisterProducer()
            {
                if(row!=null && row.Products.Count>0)
                    flows[dock]=new Flow { Key=name, Out=row.Products.Keys.ToArray(),
                        In=row.Inputs.Keys.Except(row.Products.Keys).ToArray(), Since=GameMain.gameTick, Online=GameMain.gameTick };
                if(row==null)
                {
                    flows[dock]=new Flow { Key=name, In=new int[0], Out=new[]{items[0]}, Since=GameMain.gameTick, Online=GameMain.gameTick };
                    double rate=parts.Sum(p=>RawRate(p));
                    if(items[0]==1005) stoneMines++;
                    made.Accumulate(items[0],rate);
                    addedAt[items[0]]=GameMain.gameTick;
                    Log("source item="+items[0]+" rate="+rate.ToString("0.#")+" total="+made.At(items[0]).ToString("0.#"));
                    return;
                }
                var output=new Rates();
                var input=new Rates();
                foreach(var unit in row.Layout) CountRecipe(unit,output,input);
                if(input.At(1011)>0 && row.Products.ContainsKey(1123))
                {
                    if(!imports.UsedIce) CompanionNews.Tell("fireice.use",1011);
                    imports.UsedIce=true;
                    Log("fire ice r32 graphene="+output.At(1123)+" hydrogen="+output.At(1120));
                }
                if(input.At(1007)>0 && row.Products.ContainsKey(1120))
                    flows[dock].RefineryHydrogen=Math.Max(0,output.At(1120)-input.At(1120));
                // Only external inputs draw from the network. Internal
                // hydrogen and intermediate belts already pay for themselves.
                foreach(var p in input)
                    if(row.Inputs.ContainsKey(p.Key))
                        used.Accumulate(p.Key,Math.Max(0,p.Value-output.At(p.Key)));
                foreach(int id in row.Products.Keys) addedAt[id]=GameMain.gameTick;
                if(name=="Study" || row.Layout.Any(p=>PadRecipe(p.item.ID)))
                    foreach(var p in row.Inputs) used.Accumulate(p.Key,p.Value);
                // A cascade's intermediate never leaves its belt. Subtract
                // internal feedback for cracking and reforming too.
                double fraction=1;
                foreach(var p in input)
                    if(output.ContainsKey(p.Key) && !row.Products.ContainsKey(p.Key))
                        fraction=Math.Min(fraction,output.At(p.Key)/p.Value);
                foreach(var p in output)
                    if(row.Products.ContainsKey(p.Key) || name=="Kits" || name=="RefineryKits")
                    {
                        double rate=fraction*Math.Max(0,p.Value-input.At(p.Key));
                        made.Accumulate(p.Key,rate);
                        if(name=="Recycle") recycled+=rate;
                        // Half of the first mixed row is reforming too.
                        if(name=="Reform" && p.Key==1114)
                        {
                            double extra=Math.Max(0,rate-input.At(1007));
                            recycled+=extra; mixedOil+=extra;
                        }
                        if(row.Products.ContainsKey(p.Key)) flows[dock].Rated.Accumulate(p.Key,rate);
                    }
            }
            private PlayerStock.End linkingEnd;
            private PlayerStock.End[] endPlans;
            private void RegisterTap(int item,int box)
            {
                if(linkingEnd!=null && linkingEnd.Entity==box) return;
                if(box>0 && FactoryStock.Foreign(f,box))
                {
                    PlayerStock.Used(f,box,item,0);
                    if(item!=1802 || !PlayerStock.Grown(f)) return;
                }
                double rate=box>0 ? FactoryStock.BoxRate(f,box) : 0;
                if(box==0)
                {
                    if(item==1000) rate=50*GameMain.history.miningSpeedScale*job.GetFacilities(2306).Length;
                    else foreach(int id in job.GetFacilities(2301))
                    {
                        var e=f.entityPool[id];
                        if(e.minerId<=0) continue;
                        // Booked like the miners of a new pad, so that the
                        // rate ends with the veins.
                        double own=Math.Min(360,30*GameMain.history.miningSpeedScale*f.factorySystem.minerPool[e.minerId].veinCount);
                        paidMiners.Add(new PaidMiner { Entity=id,Item=item,Generation=FactoryStock.Generation(f,id),Rate=own });
                        made.Accumulate(item,own);
                    }
                }
                tappedRate.Accumulate(item,Math.Min(360,Math.Max(0,rate)));
            }
            private void Catalogue()
            {
                if(formulas.Count>0) return;
                foreach(var b in Schedule.Concat(LaunchSchedule))
                {
                    if(b.Supply!=null || b.East==0 || PadRecipe(b.East)) continue;
                    int east=b.East;
                    if(east<0)
                    {
                        var found=LDB.recipes.dataArray.FirstOrDefault(r=>r!=null && r.Results!=null &&
                            r.Results.Length==1 && r.Results[0]==-east);
                        if(found==null) continue;
                        east=found.ID;
                    }
                    foreach(int id in new[]{east,b.West})
                    {
                        if(id<=0) continue;
                        var r=LDB.recipes.Select(id);
                        if(r==null || r.Results==null) continue;
                        foreach(int item in r.Results)
                        {
                            if(!formulas.ContainsKey(item)) formulas.Add(item,r);
                            if(!suppliers.ContainsKey(item) && (!b.Cascade || id==b.West)) suppliers[item]=b;
                        }
                    }
                }
            }
            // Prices live for one synchronous decision or cursor slice only.
            // A workshop survey retains just slot IDs to recheck before pricing.
            private sealed class StockQuote
            {
                internal readonly Rates Delivered=new Rates();
                internal readonly Dictionary<long,long> Counts=new Dictionary<long,long>();
                internal List<int> Workshop;
            }
            private StockQuote pricing;
            private double Delivery(int item)
            {
                if(pricing==null) return PlayerStock.Delivered(f,item);
                double rate;
                if(!pricing.Delivered.TryGetValue(item,out rate))
                    pricing.Delivered[item]=rate=PlayerStock.Delivered(f,item);
                return rate;
            }
            private void Budget(Rates plan,int item,double rate,int depth)
            {
                Budget(plan,item,rate,depth,false);
            }
            private void Budget(Rates plan,int item,double rate,int depth,bool internalBelt)
            {
                if(rate<=0 || depth>=16) return;
                if(!internalBelt)
                {
                    // Spend the same outside capacity only once across sibling recipes.
                    double spare=Delivery(item)-plan.At(item);
                    plan.Accumulate(item,rate);
                    if(spare>0) rate=Math.Max(0,rate-spare);
                    if(rate<=0) return;
                }
                if(item<1100 || item==1114 || item==1120) return;
                if(item==1123 && imports.IceRate>0)
                {
                    // Allocate the hourly supply once across all graphene buyers.
                    double capacity=used.At(1011);
                    int more=IcePlants();
                    if(more>0) capacity+=more*LayoutPlanner.CyclesPerMinute(LDB.items.Select(2309),LDB.recipes.Select(32))*2;
                    double ice=Math.Min(rate,Math.Min(capacity,imports.IceRate)-plan.At(1011));
                    if(ice>0)
                    {
                        Budget(plan,1011,ice,depth+1);
                        rate-=ice;
                        if(rate<=0) return;
                    }
                }
                RecipeProto recipe;
                if(!formulas.TryGetValue(item,out recipe)) return;
                int n=Array.IndexOf(recipe.Results,item);
                if(n<0 || recipe.ResultCounts[n]<=0) return;
                double batches=rate/recipe.ResultCounts[n];
                // Weight by the commissioned capacity of the primed rows.
                double bonus=extraOutput.At(item);
                if(bonus>0 && made.At(item)>bonus)
                {
                    double share=bonus/made.At(item);
                    double gain=Cargo.incTable[LDB.items.Select(1143).Ability]/1000d;
                    Budget(plan,1143,batches*share/gain*recipe.ItemCounts.Sum()/LDB.items.Select(1143).HpMax,depth+1);
                    batches*=1-share;
                }
                Block b;
                int middle=suppliers.TryGetValue(item,out b) && b.Cascade && b.West==recipe.ID ?
                    LDB.recipes.Select(b.East).Results[0] : 0;
                for(int i=0;i<recipe.Items.Length;i++)
                    Budget(plan,recipe.Items[i],batches*recipe.ItemCounts[i],depth+1,recipe.Items[i]==middle);
            }
            private void Forecast(Rates plan,bool launch)
            {
                plan.Clear();
                // Twenty sets a minute finish the five levels hours before
                // the last rocket. More would take the launch chain's inputs.
                // After the last level the labs buy nothing.
                if(GameMain.history.dysonNodeLatitude<FullSpherePlan.RequiredLatitude)
                    for(int cube=6001;cube<=6005;cube++) Budget(plan,cube,feeds.Contains(6005) ? 20 : 30,0);
                // A small steady allowance for replacement towers and ships.
                Budget(plan,1206,10,0);
                Budget(plan,1107,12,0);
                Budget(plan,1303,20,0);
                Budget(plan,1204,10,0);
                if(launch)
                {
                    if(RocketsDue()>0) Budget(plan,1503,7.5,0);
                    Budget(plan,1501,80,0);
                    if(fusionRows.Count>0) Budget(plan,1802,FusionBurn(),0);
                }
                else if((imports.IceGiant || feeds.Contains(6005)) && fusionRows.Count>0) Budget(plan,1802,FusionBurn(),0);
                // The refineries of the mixed row feed their own neighbours.
                plan.Accumulate(1120,recycled-mixedOil);
                plan.Accumulate(1006,recycled);
                double oil=Math.Max(0,plan.At(1114)-Delivery(1114));
                double hydrogen=Math.Max(0,plan.At(1120)-Gas-.5*plan.At(1011)-Delivery(1120));
                double crack=Math.Max(0,(2*hydrogen-oil)/3);
                plan.Accumulate(1114,crack);
                plan.Floor(1007,Math.Max(0,oil+crack-recycled));
                plan[1006]=Math.Max(0,plan.At(1006)-2*crack);
                // Include the ore for ordinary construction and the refinery
                // coproduct balance in the full-duty planning envelope.
                // A blanket raw floor would buy the ore a second time.
                // Keep the recursive residual and the real buyers instead.
                bool sharing=PlayerStock.Active(f);
                if(!sharing || Delivery(1116)+Delivery(1110)==0)
                    plan.Floor(1005,(launch ? 1460 : 330)-plan.At(1011));
                if(!sharing || Delivery(1109)+Delivery(1112)==0)
                    plan.Floor(1006,(launch ? 2560 : 1230)-3*plan.At(1011));
                if(!sharing || Delivery(1116)+Delivery(1117)==0)
                    plan.Floor(1000,launch ? 630 : 225);
                if(!sharing || Delivery(1101)+Delivery(1102)==0)
                    plan.Floor(1001,launch ? 1750 : 750);
                if(!sharing || Delivery(1104)==0) plan.Floor(1002,launch ? 800 : 480);
                if(sharing) foreach(int id in new[]{1000,1001,1002,1005,1006}) plan.Floor(id,used.At(id));
            }
            private double Supply(int item)
            {
                // The refineries cannot outrun the wells.
                if(item==1114) return Math.Min(made.At(1114),made.At(1007)+Delivery(1007)+recycled)+tappedRate.At(1114)+Delivery(item);
                // Ships bring ore to the same slots as the lanes at home.
                return made.At(item)+tappedRate.At(item)+Delivery(item)+(item==1120 ? Gas : item==1011 ? imports.IceRate : item==1001 || item==1002 ? imports.Landed(item) : 0);
            }
            private double Flowing(int item)
            {
                if(item!=1114) return Supply(item)-blockedRates.At(item);
                // Cap the working refineries by crude only after removing idle capacity.
                return Math.Min(Math.Max(0,made.At(item)-blockedRates.At(item)),made.At(1007)+Delivery(1007)+recycled)+
                    tappedRate.At(item)+Delivery(item);
            }
            // Use one read-only snapshot during this decision only. The
            // next call after a transfer must see the actual slot counts.
            private readonly HashSet<int> drySlots=new HashSet<int>();
            private readonly HashSet<int> wantedSlots=new HashSet<int>();
            private bool choosing;
            // A valve may only respond to buyers outside its own loop.
            private bool ExternalBuyer(StationComponent h,int item)
            {
                if(!feeds.Contains(6005) || item!=1114 && item!=1120 && item!=1006) return true;
                Flow line;
                if(item==1120 && launchInlets.Any(p=>p.Key==h && p.Value==1120)) return false;
                return !flows.TryGetValue(h,out line) || line.Key!=(item==1114 ? "Crack" : "Recycle");
            }
            private bool DryInput(int item)
            {
                if(choosing) return drySlots.Contains(item);
                foreach(var h in owned)
                    if(h!=null && h!=heater && h.storage!=null)
                        foreach(var s in h.storage)
                            if(s.itemId==item && s.localLogic==ELogisticStorage.Demand && s.count*5<s.max && ExternalBuyer(h,item)) return true;
                return false;
            }
            // Two rows, a tower's crew and a flight are a heavy answer to a
            // slot that runs dry for a moment.
            private bool Parched(int item)
            {
                long since;
                return DryInput(item) && lowSince.TryGetValue(item,out since) && GameMain.gameTick-since>=216000;
            }
            internal bool DryFor(int item,long ticks)
            {
                long since;
                return DryInput(item) && lowSince.TryGetValue(item,out since) && GameMain.gameTick-since>=ticks;
            }
            internal bool SmeltersDue()
            {
                long since;
                if(!DryFor(1105,7200) && !DryFor(1106,7200)) return false;
                return !addedAt.TryGetValue(1105,out since) || GameMain.gameTick-since>=18000;
            }
            // Follow a standing cube row down to the pump, quarry or coal
            // pad it waits for. Such a pad takes three minutes.
            private int StarvedRaw()
            {
                foreach(int cube in new[]{6003,6004,6005})
                {
                    if(!feeds.Contains(cube)) continue;
                    int need=cube;
                    Flow line;
                    for(int n=0;n<8 && halted.TryGetValue(need,out line) && line.Missing>0 && line.Missing!=need;n++) need=line.Missing;
                    if((need==1000 || need==1005 || need==1006) && DryInput(need) &&
                        Supply(need)<1.1*used.At(need) && OrderAllowed("Ore"+need)) return need;
                }
                return 0;
            }
            // Alloy and graphene stand full for an hour before the purple
            // chain opens and run dry ten minutes after. Whoever walks past
            // the tower opens its slot further, as in the tower window.
            private void Widen()
            {
                if(!HasReader || !AutomationActor.IsCompanion || actor!=AutomationActor.Current || actor.factory!=f) return;
                float reach=Math.Min(22,actor.mecha.buildArea-2);
                foreach(var p in flows)
                {
                    int id=p.Value.Key=="Alloy" ? 1107 : p.Value.Key=="Graphene" ? 1123 : 0;
                    var h=p.Key;
                    if(id==0 || f.transport.GetStationComponent(h.id)!=h || h.entityId<=0 ||
                        (actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) continue;
                    int slot=Array.FindIndex(h.storage,s=>s.itemId==id && s.localLogic==ELogisticStorage.Supply);
                    int cap=id==1107 ? 900 : 4800;
                    if(slot<0 || PrivateSlot(h,slot) || h.storage[slot].max>=cap) continue;
                    f.transport.SetStationStorage(h.id,slot,id,cap,ELogisticStorage.Supply,h.storage[slot].remoteLogic,actor);
                RememberSettings(h);
                    FactoryStock.Changed(f);
                    Log("stock room item="+id+" max="+h.storage[slot].max+" held="+h.storage[slot].count+" id="+h.id);
                    return;
                }
            }
            internal bool ImportReserveReady(int ships,int towers)
            {
                return ImportAvailable(1206)>=Math.Max(40,20*towers) && ImportAvailable(1107)>=Math.Max(120,20*ships+40*towers)
                    && ImportAvailable(1303)>=Math.Max(80,10*ships+40*towers) && ImportAvailable(1204)>=Math.Max(40,10*ships);
            }
            private void ObserveDemand()
            {
                long surveyAt=System.Diagnostics.Stopwatch.GetTimestamp();
                Catalogue();
                ReviewSpray();
                SurveyRows();
                TraceStep("plan.rows",surveyAt);
                if(gasSupply>0 && imports.UnreceivedCollectors) gasSupply=0;
                // The ordinary freight graph omits our privately managed
                // import lanes. Count live miner contacts at their sources.
                foreach(int id in new[]{1003,1004})
                {
                    double rate=0;
                    foreach(var claim in parent.owner.SitesFor(id))
                    {
                        var planet=GameMain.data.galaxy.PlanetById(claim.Planet);
                        if(planet==null || planet.factory==null || !claim.Matches(planet.factory,true) ||
                            !claim.Matches(planet.factory,false)) continue;
                        var station=RemoteOreStation.Lookup(planet.factory,claim.Station);
                        if(station==null || parent.owner.FindStation(id,station)!=claim ||
                            !RemoteIndustry.Supplying(planet.factory,claim,id)) continue;
                        rate+=30d*GameMain.history.miningSpeedScale*
                            ImportLane.ContactsAt(planet.factory,claim,id).Values.Sum();
                    }
                    made[id]=rate+parent.owner.OtherRate(f.planet,id);
                }
                // Keep the half-hour launch report on its exact clock edge.
                if(GameMain.gameTick%108000!=0 && PlayerStock.SliceHome(f)) forecastDue=GameMain.gameTick;
                else FinishDemand(GameMain.gameTick);
            }
            private void FinishDemand(long observed)
            {
                long forecastAt=System.Diagnostics.Stopwatch.GetTimestamp();
                pricing=new StockQuote();
                try
                {
                    Forecast(studyNeed,false);
                    Forecast(totalNeed,LaunchWanted || installed.Contains("Rocket"));
                    LaunchRates();
                }
                finally { pricing=null; }
                TraceStep("plan.forecast",forecastAt);
                var low=new HashSet<int>();
                foreach(var h in owned)
                if(h!=null && h.storage!=null)
                foreach(var s in h.storage)
                    if(h!=heater && s.itemId>0 && s.localLogic==ELogisticStorage.Demand && s.count*5<s.max && ExternalBuyer(h,s.itemId))
                        low.Add(s.itemId);
                foreach(int id in lowSince.Keys.Where(k=>!low.Contains(k)).ToArray()) lowSince.Remove(id);
                foreach(int id in low) if(!lowSince.ContainsKey(id)) lowSince[id]=observed;
                if(observed%36000!=0) { LaunchWatch(GameMain.gameTick); return; }
                StaffHungry();
                Log("ledger top5 item:made/nominalDraw/target="+string.Join(" ",totalNeed.Keys
                    .Where(i=>Required(totalNeed,i)>Supply(i)).OrderByDescending(i=>Required(totalNeed,i)-Supply(i))
                    .Take(5).Select(i=>i+":"+Math.Round(Supply(i))+"/"+Math.Round(used.At(i))+"/"+Math.Round(Required(totalNeed,i))))+
                    " low="+string.Join(",",low.OrderBy(i=>i))+" reserve="+ImportReserveReady(4,1)+
                    " gas="+Math.Round(gasSupply)+" crude="+Math.Round(made.At(1007))+" recycled="+Math.Round(recycled)+" stopped="+string.Join(",",halted.Select(p=>p.Key+"/"+p.Value.Missing+"/"+p.Value.Full))+
                    " blockedRate="+string.Join(",",blockedRates.Where(p=>p.Value>0).Select(p=>p.Key+"/"+Math.Round(p.Value))));
                LaunchWatch(GameMain.gameTick);
            }
            private bool OrderAllowed(string key)
            {
                long until;
                return !HeldRow(key) && (!cooldown.TryGetValue(key,out until) || until<=GameMain.gameTick);
            }
            private double Required(Rates duty,int item)
            {
                // Box output replaces part of the ore load. Do not expand
                // mines for the share the original factory already handles.
                double goal=duty.At(item);
                // Buyers that actually run short can exceed forecast duty.
                // Exclude intermittent construction kits and lab buffers.
                if(item<1500 && lowSince.ContainsKey(item) && goal>0)
                    goal=Math.Max(goal,Math.Min(used.At(item),goal*1.15));
                if(item==1001) goal-=tappedRate.At(1101)+tappedRate.At(1102);
                if(item==1002) goal-=tappedRate.At(1104);
                if(item==1006) goal-=2*tappedRate.At(1109);
                return Math.Max(0,goal)*1.1;
            }
            private bool Short(Rates duty,int item)
            {
                double goal=Required(duty,item);
                if(goal<=0 || item==1120 && GasIdle) return false;
                double shared=PlayerStock.Delivered(f,item,goal);
                if(shared>0 && shared+.01>=goal) return false;
                Flow line;
                if(halted.TryGetValue(item,out line) && line.Full==item) return false;
                // With plates in every buyer's slot more ore would only
                // fill the smelters. Such pads kept the builder from other
                // rows for three hours.
                if((item==1001 || item==1002) && feeds.Contains(6005) && !DryInput(item) &&
                    !DryInput(item==1001 ? 1101 : 1104)) return false;
                if(Supply(item)-blockedRates.At(item)+.01<goal) return true;
                long since;
                if(!lowSince.TryGetValue(item,out since) || GameMain.gameTick-since<10800) return false;
                // A worn-out patch, a slow shared box or a short route
                // can deliver less than its rating. Limit the correction.
                long added;
                if(addedAt.TryGetValue(item,out added) && GameMain.gameTick-added<36000) return false;
                return Supply(item)<goal*1.10 && Available(item)<goal;
            }
            // Reforming pays one hydrogen and one coal for each extra oil.
            // Collectors bring gas for as long as they stand, while every
            // barrel of crude leaves the wells weaker.
            private double recycled,mixedOil;
            // A full landing proves the supply, whatever the nominal
            // duty says. Its buyers wait for drones, not for gas.
            private bool IceDeficit
            {
                get { return imports.IceGiant && Supply(1120)-blockedRates.At(1120)<Math.Max(used.At(1120),Required(totalNeed,1120)); }
            }
            private bool GasIdle { get { return imports.GasSupply>0 && Available(1120)>=2000 && !IceDeficit; } }
            private double RunningGas { get { return Supply(1120)-(feeds.Contains(6005) ? blockedRates.At(1120) : 0); } }
            internal bool GasShort
            {
                get { return feeds.Contains(6005) && imports.LandingStock<2000 &&
                    (used.At(1120)>RunningGas || DryFor(1120,36000)); }
            }
            private bool DryCrack
            {
                get { return feeds.Contains(6005) && DryFor(1120,36000) && imports.LandingStock<500 &&
                    (PlayerStock.Grown(f) ? Available(1114)>=6000 : Available(1114)>6000); }
            }
            // One flight brings the hydrogen of seventeen cracking rows and
            // needs no ground at home.
            private bool CrackWorth { get { return PlayerStock.Grown(f) ? CrackRoom : IceDeficit || imports.GasSupply<=0 ||
                (DryCrack || imports.Collectors>=10 && Available(1114)>=6000) && CrackRoom; } }
            private bool CrackRoom
            {
                get
                {
                    if(!PlayerStock.Grown(f)) return flows.Values.Count(l=>l.Key=="Crack")<4;
                    return CrackSize()>0;
                }
            }
            // Only count refineries whose other output really has been blocked for two minutes.
            private int StoppedOil(out double rate)
            {
                int full=0;
                rate=0;
                if(f==null || f.transport==null || f.transport.stationPool==null || f.entityPool==null) return 0;
                foreach(var p in flows)
                {
                    var line=p.Value;
                    if(line.Full!=1114 || GameMain.gameTick-line.Since<7200 || line.RefineryHydrogen<=0 ||
                        !Standing(p.Key) || PrivateItem(p.Key,1114)) continue;
                    var slots=p.Key.storage;
                    if(!slots.Any(s=>s.itemId==1114 && s.localLogic==ELogisticStorage.Supply && s.max>0 && s.count>=s.max) ||
                        !slots.Any(s=>s.itemId==1007 && s.count>0) || !slots.Any(s=>s.itemId==1120 && s.count<s.max)) continue;
                    full++;
                    rate+=line.Rated.At(1114);
                }
                return full;
            }
            private int CrackSize()
            {
                if(f==null || f.transport==null || f.transport.stationPool==null || f.entityPool==null || GameMain.history==null ||
                    !DryCrack || !GameMain.history.RecipeUnlocked(58) || !OrderAllowed("Crack") ||
                    hungry.ContainsKey("Crack") || Available(1120)<10) return 0;
                double rate;
                int full=StoppedOil(out rate);
                long since;
                if(full==0 || addedAt.TryGetValue(1120,out since) && GameMain.gameTick-since<(full>=3 ? 7200 : 36000) ||
                    CrackChoked()) return 0;
                int left=64;
                var sys=f.factorySystem;
                if(sys==null || sys.assemblerPool==null) return 0;
                foreach(var line in lines)
                {
                    if(line.S[0]!="Crack") continue;
                    var h=Station(line.I[0]);
                    Flow flow;
                    List<int> ids;
                    if(h==null || !flows.TryGetValue(h,out flow) || flow.Full!=0 || flow.Missing!=0 || flow.Hunger.At(1114)>=.4 ||
                        !h.storage.Any(s=>s.itemId==1114 && s.localLogic==ELogisticStorage.Demand && s.count>0) ||
                        h.storage.Any(s=>(s.itemId==1109 || s.itemId==1120) && s.count>=s.max) ||
                        !hardware.TryGetValue(h.id,out ids)) return 0;
                    // Reserve space under the cap for missing machines that repair can restore.
                    var layout=line.Get("layout");
                    var types=layout==null ? null : layout.Get("types");
                    int machines=0;
                    bool running=false;
                    foreach(int id in ids)
                    {
                        if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length || f.entityPool[id].protoId!=2308 || !Marked(id)) continue;
                        machines++;
                        int k=f.entityPool[id].assemblerId;
                        if(k>0 && k<sys.assemblerCursor && k<sys.assemblerPool.Length && sys.assemblerPool[k].id==k && sys.assemblerPool[k].entityId==id &&
                            sys.assemblerPool[k].recipeId==58 && sys.assemblerPool[k].replicating) running=true;
                    }
                    if(!running) return 0;
                    left-=types==null ? machines : Math.Max(machines,types.I.Count(i=>i==2308));
                    if(left<2) return 0;
                }
                return Math.Min(4,left);
            }
            private double Gas { get { return imports.IceGiant ? imports.GasSupply : Math.Max(gasSupply,imports.GasSupply*.85); } }
            // The collectors are known and their flight comes next. Another
            // refinery or cracking row would stand idle soon afterwards.
            private long gasKnown;
            private bool GasComing
            {
                get
                {
                    if(imports.IceGiant || imports.GasSupply>0 || !GameMain.history.TechUnlocked(1606)) return false;
                    if(gasKnown==0) gasKnown=GameMain.gameTick;
                    return GameMain.gameTick-gasKnown<270000;
                }
            }
            private bool RecycleDue()
            {
                Flow waits;
                if((imports.IceGiant ? IceDeficit && Available(1120)<2500 : imports.GasSupply<=0) ||
                    !GameMain.history.RecipeUnlocked(121) || !feeds.Contains(1006) ||
                    !feeds.Contains(1114) || hungry.TryGetValue("Recycle",out waits) && waits.Missing!=1006 ||
                    !OrderAllowed("Recycle") || flows.Values.Count(l=>l.Key=="Recycle")>=12) return false;
                if(OilAhead()) return true;
                if(flows.Any(p=>p.Value.Key=="Recycle" && GasClosed(p.Key))) return false;
                // The wells lose a seventh of their crude every hour. Twenty
                // minutes of the gap is what two rows and their coal take.
                double gap=20*(used.At(1114)-Supply(1114));
                long held=Available(1120),oil=Available(1114);
                if(oil>=Math.Max(5000,gap)) return false;
                // The forecast books the full launch duty from the first day.
                // Gas that piles up while the oil slots run dry is spare.
                return held>=2500 && (DryInput(1114) || feeds.Contains(6005) && oil<gap) ||
                    held>=600 && Supply(1114)<1.3*Required(totalNeed,1114) &&
                    Gas+Math.Min(made.At(1007),400)/2-totalNeed.At(1120)>=120;
            }
            // Four hours from now the wells give little more than half, and
            // from hour twenty-seven on no row finds ground any more. T38 of
            // LabY ended at 560 oil a minute beside 6,900 idle hydrogen and
            // flew a third of the rockets of its sister run. Build the rows of
            // the last hours while there is room, whatever the valves say now.
            private bool OilAhead()
            {
                long since;
                return installed.Contains("Rocket") && imports.Collectors>=10 && Available(1120)>=2500 && RocketsDue()>0 &&
                    !(addedAt.TryGetValue(1114,out since) && GameMain.gameTick-since<54000) &&
                    .55*made.At(1007)+recycled<Required(totalNeed,1114);
            }
            // It burns as much coal as hydrogen.
            private Block Reform(Rates duty,HashSet<int> seen)
            {
                if(!RecycleDue()) return null;
                // A standing row wants coal, not company.
                if(hungry.ContainsKey("Recycle")) return OrderAllowed("Ore1006") ? new Block(1006){Key="Ore1006"} : null;
                var coal=Short(duty,1006) && DryInput(1006) ? Upstream(duty,1006,seen) : null;
                return coal ?? Schedule.First(b=>b.Key=="Recycle");
            }
            private bool choked;
            private Block Upstream(Rates duty,int item,HashSet<int> seen)
            {
                if(Covered(item) || !seen.Add(item) || seen.Count>14 || item==1003 || item==1004 || item==1105 || item==1106 ||
                    item==1120 && GasComing) return null;
                Flow idle;
                if(item==1114)
                {
                    var reform=Reform(duty,seen);
                    if(reform!=null) return reform;
                }
                // If the installed rows already cover this duty, recover
                // the idle capacity even when a sibling still has inputs.
                // A cooling source must never turn into another buyer.
                if(halted.TryGetValue(item,out idle) ||
                    Supply(item)>=Required(duty,item) && blockedSource.TryGetValue(item,out idle))
                    return Relieve(duty,item,idle,seen);
                if(item<=1007)
                {
                    if(item!=1000 && item!=1001 && item!=1002 && item!=1005 && item!=1006 && item!=1007) return null;
                    string key="Ore"+item;
                    if(!OrderAllowed(key)) return null;
                    return new Block(item){Key=key};
                }
                Block block;
                if(!suppliers.TryGetValue(item,out block) || LaunchSchedule.Contains(block)) return null;
                if(item==1123)
                {
                    int plants=IcePlants();
                    if(plants>0) block=new Block("Graphene",32,plants);
                }
                if(item==1114 || item==1120)
                {
                    bool surplus=owned.Any(h=>h.storage.Any(s=>s.itemId==1114 &&
                        s.localLogic==ELogisticStorage.Supply && s.count>Math.Min(900,s.max/2)));
                    string key=item==1120 && surplus && Available(1120)>=10 &&
                        GameMain.history.RecipeUnlocked(58) ? "Crack" : "Refine";
                    if(key=="Refine" && !installed.Contains("Red") && !installed.Contains("Reform")) return null;
                    if(key=="Refine" && Supply(1007)<used.At(1007)*.95) return Upstream(duty,1007,seen);
                    // More of the same row is no help while the graphite of
                    // the present ones has nowhere to go.
                    if(key=="Crack" && (!CrackWorth || CrackChoked() || flows.Any(p=>p.Value.Key=="Crack" && OilClosed(p.Key))))
                    { choked=true; return null; }
                    // Collectors replace the cracking rows. Until they land
                    // only the nominal need is worth another one.
                    if(key=="Crack" && !DryCrack && !IceDeficit && GameMain.history.TechUnlocked(1606) && RunningGas>=Required(duty,1120)) return null;
                    block=Schedule.First(b=>b.Key==key);
                }
                if(!OrderAllowed(block.Key) || block.East<=0 || !GameMain.history.RecipeUnlocked(block.East) ||
                    block.West>0 && !GameMain.history.RecipeUnlocked(block.West)) return null;
                if(hungry.TryGetValue(block.Key,out idle))
                    return Relieve(duty,item,idle,seen);
                var inputs=LDB.recipes.Select(block.East).Items.AsEnumerable();
                if(block.West>0)
                {
                    int middle=LDB.recipes.Select(block.East).Results[0];
                    inputs=inputs.Concat(LDB.recipes.Select(block.West).Items.Where(i=>!block.Cascade || middle!=i));
                }
                // One more buyer of scarce ingots only shares the shortage.
                if(HasReader && (inputs.Contains(1105) && DryFor(1105,7200) || inputs.Contains(1106) && DryFor(1106,7200))) return null;
                foreach(int id in inputs.Distinct().Where(i=>i!=item && i!=1105 && i!=1106)
                    .OrderByDescending(i=>!feeds.Contains(i)).ThenByDescending(i=>lowSince.ContainsKey(i)))
                {
                    // A full source is a reason to order its buyer. Only
                    // an empty source needs a visit farther upstream.
                    Flow sourceState;
                    if(feeds.Contains(id) && (id==1120 && GasIdle || (halted.TryGetValue(id,out sourceState) ?
                        sourceState.Full==id : !Short(duty,id)))) continue;
                    if(id==1011 && block.East==32) continue;
                    if(id==1114 && block.Key=="Crack" && Available(id)>=300 && !DryInput(id)) continue;
                    var source=Upstream(duty,id,seen);
                    if(source!=null) return source;
                    if(stopped || choked || !feeds.Contains(id)) return null;
                }
                if(!feeds.Contains(item) && block.Key!="Iron" && block.Key!="Copper" &&
                    block.Key!="Carbon" && block.Key!="Magnet" && block.Key!="Blue") return null;
                return block;
            }
            private Block OwnMetal(int item,string key,int ore)
            {
                RouteMiss miss;
                if(!noRoute.TryGetValue(item,out miss) || miss.Rounds<5 && (miss.Boxes>0 || RouteBoxes(item)>0) ||
                    Fed(item)) return null;
                // The coil pad normally precedes the magnet pad.
                if(item==1202 && !Fed(1102)) { key="Magnet"; ore=1001; }
                var order=ore!=0 && !Fed(ore) ? new Block(ore){Key="Ore"+ore} : Schedule.First(b=>b.Key==key);
                if(!OrderAllowed(order.Key) || !Choose(order)) return null;
                Log("own metal order="+order.Key+" cause=no route rounds="+miss.Rounds+" item="+item);
                return order;
            }
            private Block MissingMetal()
            {
                if(noRoute.Count==0) return null;
                foreach(var p in noRoute)
                {
                    var miss=p.Value;
                    if(miss.Pad==null || GameMain.gameTick>=miss.Retry || RouteBoxes(p.Key)==miss.Boxes) continue;
                    var pad=Schedule.FirstOrDefault(b=>b.Key==miss.Pad);
                    WakePad(p.Key,miss);
                    if(pad!=null && Choose(pad)) return pad;
                }
                return OwnMetal(1104,"Copper",1002) ?? OwnMetal(1101,"Iron",1001) ??
                    OwnMetal(1301,"Circuit",0) ?? OwnMetal(1201,"Gear",0) ?? OwnMetal(1202,"Coil",0);
            }
            // Towers, drones, turbines and steel all draw on the few boxes
            // of the first smelters. They run dry before the study opens.
            private Block IronFirst()
            {
                if(kits==null && !installed.Contains("Steel") || HasReader || installed.Contains("Iron") || !DryInput(1101) ||
                    !GameMain.history.RecipeUnlocked(1)) return null;
                if(!feeds.Contains(1001)) return OrderAllowed("Ore1001") ? new Block(1001){Key="Ore1001"} : null;
                return OrderAllowed("Iron") ? Schedule.First(b=>b.Key=="Iron") : null;
            }
            // Diamonds, nanotubes, rings, plastic and casimir crystals all
            // open within half an hour of Purple and hang on graphite. The
            // walk to the choke takes over with the first rockets.
            private long lastCoal=-36000;
            private Block GraphiteDue()
            {
                if(!HasReader || !Purple || installed.Contains("Rocket") || !feeds.Contains(1006) || !feeds.Contains(1109)) return null;
                bool waits=hungry.ContainsKey("Carbon");
                if(totalNeed.At(1011)>0 && !Short(totalNeed,1109) && !DryInput(1109)) return null;
                if(Supply(1109)>=used.At(1109) && !(DryInput(1109) && halted.Values.Any(l=>l.Missing==1109))) return null;
                // A new pad needs its first drones before it can show.
                bool thin=Supply(1006)<used.At(1006)+300;
                if((thin || waits && GameMain.gameTick-lastCoal>=10800) && OrderAllowed("Ore1006"))
                {
                    lastCoal=GameMain.gameTick;
                    Log("graphite needs coal="+Math.Round(Supply(1006))+"/"+Math.Round(used.At(1006))+" graphite="+
                        Math.Round(Supply(1109))+"/"+Math.Round(used.At(1109))+" waits="+waits);
                    return new Block(1006){Key="Ore1006"};
                }
                var carbon=Schedule.First(b=>b.Key=="Carbon");
                return !waits && !(thin && DryInput(1006)) &&
                    flows.Values.Count(x=>x.Key=="Carbon")<9 && carbon.East>0 && OrderAllowed("Carbon") &&
                    GameMain.history.RecipeUnlocked(carbon.East) ? carbon : null;
            }
            // One Casimir row can feed Green or rockets, but not both.
            // Quote a second only while the first has feed and the quantum
            // chip customers are draining crystals faster than it makes them.
            private Block CasimirDue()
            {
                if(!installed.Contains("Rocket") || !feeds.Contains(6005) || !LaunchWanted ||
                    !DryFor(1305,7200) || !GasIdle || Available(1120)<3000 || !OrderAllowed("Casimir") ||
                    hungry.ContainsKey("Casimir") || Supply(1126)>=Math.Min(used.At(1126),Required(totalNeed,1126)) ||
                    Buffered(1503,1305)>0 || RocketsDue()<=0) return null;
                var rows=flows.Where(p=>p.Value.Key=="Casimir" && f.transport.GetStationComponent(p.Key.id)==p.Key).ToArray();
                if(rows.Length!=1 || GameMain.gameTick-rows[0].Value.Since<18000 ||
                    rows[0].Value.In.Any(i=>SlotCount(rows[0].Key,i)<GameMain.history.logisticDroneCarries)) return null;
                return Schedule.First(b=>b.Key=="Casimir");
            }

            // Rods, strange matter and the fusion plants share the colliders.
            // Scale counts buyers and put them last: in T88 the rods waited
            // from hour 21 to 25 beside 4,700 idle hydrogen, the plants went
            // cold and eight fields of turbines followed.
            private bool FusionDeuteriumDue()
            {
                long since;
                if(!feeds.Contains(1120) || !GameMain.history.RecipeUnlocked(40) || !GameMain.history.ItemUnlocked(2310) ||
                    !Produced("Frame") || !Produced("Ring") || !OrderAllowed("Deuterium") || hungry.ContainsKey("Deuterium") ||
                    Available(1120)<600 ||
                    addedAt.TryGetValue(1121,out since) && GameMain.gameTick-since<7200) return false;
                double burn=FusionBurn();
                bool expand=fusionRows.Count==0 || margin<900000L && GameMain.gameTick-lastFusion>=10800 &&
                    burn<(GasIdle ? 5 : 3)*RowBurn();
                bool pair=Supply(1802)<RocketRods()+burn+(expand ? RowBurn() : 0) &&
                    (expand && fusionRows.Count>0 || RodRoom());
                double need=Math.Max(used.At(1121)+(pair ? 450 : 0),totalNeed.At(1121));
                double live=Supply(1121)-blockedRates.At(1121);
                if(feeds.Contains(1121) && live+.01>=need) return false;
                Log("fusion deuterium request supply="+live+"/"+need+" gas="+Available(1120)+" rows="+fusionRows.Count+
                    " D="+Available(1121)+" pair="+pair+" burn="+burn+" expand="+expand);
                return true;
            }
            private Block DeuteriumDue()
            {
                long since;
                double need=Required(totalNeed,1121);
                if(imports.IceGiant)
                {
                    need=Math.Max(need,used.At(1121));
                    if(!feeds.Contains(1120) || Available(1120)<120 || !GameMain.history.RecipeUnlocked(40) ||
                        !GameMain.history.ItemUnlocked(2310) || !Produced("Frame") || !Produced("Ring")) return null;
                }
                else if(!feeds.Contains(6005) || !feeds.Contains(1121) || !installed.Contains("Rocket") || !GasIdle ||
                    Available(1120)<3000 || !DryInput(1121)) return null;
                double live=Supply(1121)-(feeds.Contains(6005) ? blockedRates.At(1121) : 0);
                if(Available(1121)>=100 || hungry.ContainsKey("Deuterium") ||
                    live>=need || !OrderAllowed("Deuterium") ||
                    addedAt.TryGetValue(1121,out since) && GameMain.gameTick-since<7200) return null;
                Log("deuterium first supply="+Math.Round(live)+"/"+Math.Round(need)+
                    " gas="+Available(1120)+" fusion="+fusionRows.Count);
                return Schedule.First(b=>b.Key=="Deuterium");
            }
            // Every tower costs forty processors, a collector eighty and a
            // ship ten. In T95 two rows fed Purple alone from hour 19 to 23:
            // five kits of a quarter of an hour each, no quantum chip, no
            // component, and the next row was ordered three hours late.
            private Block ChipsDue()
            {
                long since;
                if(!HasReader || !Purple || !feeds.Contains(1303) || !DryInput(1303) || Available(1303)>=200 ||
                    hungry.ContainsKey("Chips") || !OrderAllowed("Chips") || DryFor(1105,7200) ||
                    addedAt.TryGetValue(1303,out since) && GameMain.gameTick-since<10800) return null;
                double goal=Math.Min(used.At(1303),Required(totalNeed,1303))+40;
                if(Supply(1303)>=goal) return null;
                Log("processors first supply="+Math.Round(Supply(1303))+"/"+Math.Round(goal)+" held="+Available(1303)+
                    " draw="+Math.Round(used.At(1303)));
                return Schedule.First(b=>b.Key=="Chips");
            }
            // The boxes of the first factory give a hundred gears a minute,
            // and each turbine row takes more than that. Without gears rings,
            // containers and rods stop one after the other: in T38 of LabY from
            // hour 20 to 23. The fusion plants went cold, and 519 wind turbines
            // took the ground of the next rows.
            private Block GearDue()
            {
                long since,now=GameMain.gameTick;
                if(!HasReader || !feeds.Contains(1201) || !feeds.Contains(1101) || Available(1201)>=400 ||
                    Supply(1201)>=used.At(1201) || hungry.ContainsKey("Gear") || !OrderAllowed("Gear") ||
                    flows.Values.Count(l=>l.Key=="Gear")>=3 ||
                    addedAt.TryGetValue(1201,out since) && now-since<10800 ||
                    !flows.Any(p=>p.Value.Key=="Turbine" && p.Value.Missing==1201 && now-p.Value.Since>=3600 &&
                        f.transport.GetStationComponent(p.Key.id)==p.Key && SlotCount(p.Key,1101)>=100)) return null;
                var gear=Schedule.First(b=>b.Key=="Gear");
                if(gear.East<=0 || !GameMain.history.RecipeUnlocked(gear.East)) return null;
                Log("gears first supply="+Math.Round(Supply(1201))+"/"+Math.Round(used.At(1201))+" held="+Available(1201)+
                    " turbines="+Available(1204));
                return gear;
            }
            // A tower takes twenty containers, a landing or a collector
            // forty, and each green cube one. With half a row of turbines
            // the cubes of T96 drank every container from hour 19 to 23, and
            // the silos, colliders and collectors waited for their towers.
            private Block TowersDue()
            {
                if(!HasReader || !Purple || !feeds.Contains(1206) || !feeds.Contains(1204) ||
                    Available(1206)>=40 && !DryFor(1204,7200)) return null;
                foreach(int item in new[]{1204,1206})
                {
                    string key=item==1204 ? "Turbine" : "Container";
                    double goal=Required(totalNeed,item)+(item==1204 ? 36 : 18);
                    if(Supply(item)>=goal) continue;
                    long since;
                    if(hungry.ContainsKey(key) || !OrderAllowed(key) ||
                        addedAt.TryGetValue(item,out since) && GameMain.gameTick-since<10800) return null;
                    Log("towers first "+key+" supply="+Math.Round(Supply(item))+"/"+Math.Round(goal)+
                        " held="+Available(1206)+" draw="+Math.Round(used.At(item)));
                    return Schedule.First(b=>b.Key==key);
                }
                return null;
            }
            // The first Yellow chain uses five refined oil per cube. Reserve
            // room for acid as well, and allow deliveries from the last build
            // to arrive before buying another pad for the same shortage.
            private Block StudyOil()
            {
                if(!HasReader || !feeds.Contains(6003) || !feeds.Contains(1007) ||
                    GameMain.history.TechUnlocked(1522) || !DryFor(1007,10800) && !DryFor(1114,10800)) return null;
                long added;
                if(addedAt.TryGetValue(1007,out added) && GameMain.gameTick-added<18000 ||
                    addedAt.TryGetValue(1114,out added) && GameMain.gameTick-added<18000) return null;
                double target=Math.Min(studyNeed.At(1114),Math.Max(500,used.At(1114)));
                double feed=Supply(1007)+recycled;
                if(target<=0 || Supply(1114)>=target) return null;
                if(!Purple && Choose(Schedule.First(b=>b.Key=="Purple")))
                    return Schedule.First(b=>b.Key=="Purple");
                if(feed<.7*target && OrderAllowed("Ore1007"))
                    return new Block(1007){Key="Ore1007"};
                // A full hydrogen outlet stops the oil belt as well. Use
                // the mixed row before a third simple refinery bank.
                if(made.At(1114)>=360 && !installed.Contains("Reform") && !feeds.Contains(1126))
                {
                    var coal=Schedule.First(b=>b.Key=="Pad1006");
                    if(!feeds.Contains(1006) && Choose(coal)) return coal;
                    var mixed=Schedule.First(b=>b.Key=="Reform");
                    if(Choose(mixed)) return mixed;
                }
                if(feed>made.At(1114)+30 && installed.Contains("Red") && OrderAllowed("Refine") &&
                    GameMain.history.RecipeUnlocked(16) && !halted.ContainsKey(1120))
                    return Schedule.First(b=>b.Key=="Refine");
                return DryInput(1114) ? Reform(studyNeed,new HashSet<int>()) : null;
            }

            private Block StudySupply()
            {
                if(!HasReader || kits==null || studyNeed.Count==0) return null;
                if((imports.IceRate>0 || used.At(1011)>0) && OrderAllowed("Graphene") && !Covered(1123))
                {
                    int plants=IcePlants();
                    long since;
                    bool recentRow=addedAt.TryGetValue(1123,out since) && GameMain.gameTick-since<10800;
                    if(!recentRow && plants>0 && totalNeed.At(1123)>used.At(1011) &&
                        (!imports.UsedIce || Short(totalNeed,1123))) return new Block("Graphene",32,plants);
                    // An empty ice tower must not trap the other recipe behind this row's hunger.
                    Flow idle;
                    if(!recentRow && plants==0 && hungry.TryGetValue("Graphene",out idle) && idle.Missing==1011 &&
                        Short(totalNeed,1123) && Fed(1109) && Fed(1116) && GameMain.history.RecipeUnlocked(31))
                        return Schedule.First(b=>b.Key=="Graphene");
                }
                if(feeds.Contains(1116) && stoneMines<2 && OrderAllowed("Ore1005"))
                    return new Block(1005){Key="Ore1005"};
                int raw=StarvedRaw();
                if(raw!=0)
                {
                    Log("standing cube row needs pad "+raw+" supply="+Math.Round(Supply(raw))+" draw="+Math.Round(used.At(raw)));
                    return new Block(raw){Key="Ore"+raw};
                }
                // Every study before Green takes blue cubes, and the first
                // tap gives twenty a minute. T78 opened Green before this
                // row and lost an hour of research.
                if(DryFor(6001,3600))
                {
                    var blue=Schedule.First(b=>b.Key=="Blue");
                    if(Choose(blue)) return blue;
                }
                // A collector takes twenty boosters and a ship two. By hand
                // that is half an hour, for two assemblers ten minutes.
                if(Purple && !installed.Contains("Boosters"))
                {
                    var boosters=Schedule.First(b=>b.Key=="Boosters");
                    if(Choose(boosters)) return boosters;
                }
                if(!installed.Contains("Magnet") && Supply(1202)<Required(studyNeed,1202))
                {
                    if(!feeds.Contains(1001) && OrderAllowed("Ore1001")) return new Block(1001){Key="Ore1001"};
                    if(feeds.Contains(1001) && OrderAllowed("Magnet") && GameMain.history.RecipeUnlocked(2))
                        return Schedule.First(b=>b.Key=="Magnet");
                }
                // Reserve the fast recipe for coils while there are
                // still magnets in the boxes. Blue, wind, turbine and
                // collider kits can all be drawing on a single shared tap.
                if(!installed.Contains("Coil") && (DryInput(1202) || !installed.Contains("Ring")) && feeds.Contains(1102) &&
                    feeds.Contains(1104) && Supply(1202)<Required(studyNeed,1202))
                {
                    var coil=Schedule.First(b=>b.Key=="Coil");
                    if(coil.East<0) Choose(coil);
                    if(coil.East>0 && OrderAllowed(coil.Key) && GameMain.history.RecipeUnlocked(coil.East)) return coil;
                }
                if(feeds.Contains(1116) && stoneMines<2 && OrderAllowed("Ore1005"))
                    return new Block(1005){Key="Ore1005"};
                // Graphene alone empties the first acid row. The alloy for
                // the collectors, ships and silos then waits for hours, and
                // the refineries stand full of the oil that acid takes.
                if(Purple && DryInput(1116) && (totalNeed.At(1011)==0 || Short(totalNeed,1116)) &&
                    flows.Values.Count(x=>x.Key=="Acid")<2 && !hungry.ContainsKey("Acid") &&
                    OrderAllowed("Acid"))
                    return Schedule.First(b=>b.Key=="Acid");
                // Purple consumes sixty processors per minute. Leave
                // fifteen more for the concurrent tower and ship kits.
                // Waiting for a dry slot puts the circuit row a kit late.
                bool second=feeds.Contains(1303) && (installed.Contains("Import2") || IngotsCovered ||
                    SlotCount(hub,1105)>=600) && made.At(1303)<90 &&
                    flows.Values.Count(x=>x.Key=="Chips")<2;
                if(feeds.Contains(1103) && !installed.Contains("Iron") &&
                    (second && (DryInput(1101) || Available(1101)<240) ||
                    owned.Any(h=>h.storage.Any(s=>s.itemId==1103 && s.localLogic==ELogisticStorage.Supply &&
                        s.count<40) && h.storage.Any(s=>s.itemId==1101 && s.count<30))))
                {
                    if(!feeds.Contains(1001) && OrderAllowed("Ore1001")) return new Block(1001){Key="Ore1001"};
                    if(feeds.Contains(1001) && OrderAllowed("Iron") && GameMain.history.RecipeUnlocked(1))
                        return Schedule.First(b=>b.Key=="Iron");
                }
                // The new circuit and coil rows can empty all the old
                // copper boxes while the first chip row still looks full.
                if(second && !installed.Contains("Copper") && !installed.Contains("ImportCu") &&
                    Supply(1104)<Required(studyNeed,1104))
                {
                    if(!feeds.Contains(1002) && OrderAllowed("Ore1002")) return new Block(1002){Key="Ore1002"};
                    if(feeds.Contains(1002) && OrderAllowed("Copper") && GameMain.history.RecipeUnlocked(3))
                        return Schedule.First(b=>b.Key=="Copper");
                }
                if(!installed.Contains("Circuit") && (DryInput(1301) || second) && feeds.Contains(1101) &&
                    feeds.Contains(1104) && OrderAllowed("Circuit"))
                {
                    var circuit=Schedule.First(b=>b.Key=="Circuit");
                    if(circuit.East<0) Choose(circuit);
                    if(circuit.East>0 && GameMain.history.RecipeUnlocked(circuit.East)) return circuit;
                }
                if(second && OrderAllowed("Chips") && feeds.Contains(1105) && feeds.Contains(1104) &&
                    feeds.Contains(1301) && processors!=null && SlotCount(processors,1105)>=80 &&
                    SlotCount(processors,1104)>=40 &&
                    (installed.Contains("Circuit") || Available(1301)>=300) &&
                    GameMain.history.RecipeUnlocked(53) && GameMain.history.RecipeUnlocked(51))
                    return Schedule.First(b=>b.Key=="Chips");
                // Acid shares stone with glass and bricks. Quote one
                // working ore feed before adding more downstream buyers.
                if(feeds.Contains(1116) && DryInput(1005) && Supply(1005)<210 && OrderAllowed("Ore1005"))
                    return new Block(1005){Key="Ore1005"};
                var topic=LDB.techs.Select(GameMain.history.currentTech);
                if(topic==null || topic.Items==null) return null;
                // New hydrogen buyers take hundreds per minute. Give Red
                // a working source before commissioning the colliders.
                if(topic.Items.Contains(6002) && installed.Contains("Red") && feeds.Contains(1007) &&
                    GameMain.history.RecipeUnlocked(16) && OrderAllowed("Refine") &&
                    Supply(1120)<(Purple ? 270 : 120) && !halted.ContainsKey(1120) && (DryInput(6002) || DryInput(1120)))
                {
                    if(Supply(1007)<used.At(1007)+120 && OrderAllowed("Ore1007"))
                        return new Block(1007){Key="Ore1007"};
                    return Schedule.First(b=>b.Key=="Refine");
                }
                if(topic.Items.Contains(6002) && DryInput(6002) && installed.Contains("Red") && !halted.ContainsKey(6002) &&
                    Supply(1120)>=150 && made.At(6002)<33 && OrderAllowed("Red") &&
                    owned.Any(h=>h.storage.Any(s=>s.itemId==6002 && s.localLogic==ELogisticStorage.Supply) &&
                        h.storage.Any(s=>s.itemId==1120 && s.count>=60)))
                    return Schedule.First(b=>b.Key=="Red");
                return null;
            }
            private HashSet<int> StudyShortages()
            {
                var shortItems=new HashSet<int>();
                var topic=LDB.techs.Select(GameMain.history.currentTech);
                if(topic==null || topic.Items==null) return shortItems;
                foreach(int cube in topic.Items)
                {
                    RecipeProto recipe;
                    if(!feeds.Contains(cube) || !DryInput(cube) || !formulas.TryGetValue(cube,out recipe)) continue;
                    shortItems.Add(cube);
                    foreach(int id in recipe.Items) if(DryInput(id)) shortItems.Add(id);
                    // Trace a low cube through a starved cascade even when
                    // the nominal output of its intermediate is sufficient.
                    int need=cube;
                    Flow line;
                    for(int n=0;n<8 && halted.TryGetValue(need,out line) && line.Missing>0;n++)
                    {
                        need=line.Missing;
                        shortItems.Add(need);
                    }
                }
                return shortItems;
            }
            // Launch work is wanted from Purple on, also between two jobs.
            private bool LaunchWanted
            {
                get { return Purple && parent.owner.Launch!=null && !parent.owner.Launch.Parked; }
            }
            private Block Scale(bool urgent,Rates duty)
            {
                if(kits==null || !HasReader || duty.Count==0) return null;
                // Rank by active starvation, number of buyers, and coverage.
                // Walk inputs before the output. Only the chosen key cools
                // down on failure, so another producer can start immediately.
                var immediate=StudyShortages();
                var shortages=KitShortages();
                {
                    var ranked=duty.Keys.Union(shortages).Where(i=>(Short(duty,i) || shortages.Contains(i)) &&
                        (i<=1007 || suppliers.ContainsKey(i)))
                        .Select(i=>new { Item=i, Buyers=owned.Count(h=>h!=heater && h.storage.Any(s=>s.itemId==i &&
                            s.localLogic==ELogisticStorage.Demand)), Hot=lowSince.ContainsKey(i) })
                        .Where(x=>shortages.Contains(x.Item) || x.Buyers>0 || x.Item<=1007 || x.Item>=6001 && x.Item<=6005 && feeds.Contains(x.Item))
                        .OrderByDescending(x=>shortages.Contains(x.Item))
                        .ThenByDescending(x=>immediate.Contains(x.Item))
                        .ThenByDescending(x=>x.Hot).ThenByDescending(x=>x.Buyers)
                        .ThenBy(x=>Supply(x.Item)/Math.Max(1,Required(duty,x.Item)));
                    foreach(var gap in ranked)
                    {
                        if(urgent && !gap.Hot && !shortages.Contains(gap.Item)) continue;
                        if(shortages.Contains(gap.Item) && !Short(duty,gap.Item) && !DryInput(gap.Item) &&
                            Supply(gap.Item)>0 && !lowSince.ContainsKey(gap.Item)) continue;
                        var seen=new HashSet<int>();
                        choked=false;
                        stopped=false;
                        var order=Upstream(duty,gap.Item,seen);
                        if(order==null) continue;
                        Log("ledger order="+order.Key+" item="+gap.Item+" chain="+string.Join(">",seen)+
                            " capacity="+Math.Round(Supply(gap.Item))+" need="+Math.Round(Required(duty,gap.Item)));
                        return order;
                    }
                }
                return null;
            }
            private bool Raw
            {
                get { return name=="Pad1006" || name=="Well" || name=="Pad1007" ||
                    name!=null && name.StartsWith("Ore",StringComparison.Ordinal); }
            }


            // The first factory keeps thousands of plates, coils, circuits
            // and cubes in full boxes while the station network waits for the
            // same items. Boxes that stand close together share one pad.
            private List<KeyValuePair<int,int>> taps;
            private readonly Dictionary<int,long> tapped=new Dictionary<int,long>();
            private readonly Dictionary<int,long> waiting=new Dictionary<int,long>();
            private int tapOrders;
            private static readonly int[] TapItems={1101,1104,1109,1301,1202,1201,1102,1103,1110,1112,6002,6001,1005,1114};
            private const float TapReach=80,TapGroup=48;
            private bool OpenTap(int entity)
            {
                long until;
                return !tapped.TryGetValue(entity,out until) || GameMain.gameTick>=until;
            }
            private MallStock.Box[] Untapped()
            {
                long now=GameMain.gameTick,until;
                return MallStock.In(f).Where(b=>Array.IndexOf(TapItems,b.Item)>=0 &&
                    (!tapped.TryGetValue(b.Entity,out until) || now>=until) && Share(f,b)).ToArray();
            }
            private Vector3 At(MallStock.Box b) { return f.entityPool[b.Entity].pos; }
            private bool Wanted(int item)
            {
                if(choosing) return wantedSlots.Contains(item);
                foreach(var h in owned)
                    if(h!=null && h.storage!=null)
                        foreach(var s in h.storage)
                            if(s.itemId==item && s.localLogic==ELogisticStorage.Demand) return true;
                return false;
            }
            private bool TapBoxes()
            {
                if(owned.Count==0 || PlayerStock.Grown(f) && PowerBlocked("Tap")) return false;
                long now=GameMain.gameTick;
                foreach(int id in TapItems)
                {
                    if(!DryInput(id) || Covered(id)) { waiting.Remove(id); continue; }
                    long since;
                    if(!waiting.TryGetValue(id,out since)) { waiting[id]=now; continue; }
                    if(now-since<7200) continue;
                    waiting[id]=now;
                    if(Tap(new[]{id},true)) return true;
                }
                return false;
            }
            // An existing pad in reach takes one more box. Otherwise a new
            // pad serves the best group of boxes for the wanted items.
            private bool Tap(int[] wanted,bool supply)
            {
                long now=GameMain.gameTick;
                var open=Untapped();
                if(Balancing) open=open.Where(b=>Settling(b.Item)<=now).ToArray();
                var boxes=open.Where(b=>Array.IndexOf(wanted,b.Item)>=0).ToArray();
                Log("taps wanted="+string.Join(",",wanted.Select(i=>i.ToString()).ToArray())+" open="+
                    string.Join(",",boxes.Select(b=>b.Entity+"/"+b.Item+"/"+b.Exports+"/"+FactoryStock.BoxRate(f,b.Entity)).ToArray())+
                    " closed="+string.Join(",",MallStock.In(f).Where(b=>Array.IndexOf(wanted,b.Item)>=0 && !boxes.Contains(b))
                        .Select(b=>b.Entity+"/"+b.Item+"/"+b.Exports+"/"+b.UnfilteredExport+"/"+(tapped.ContainsKey(b.Entity) ? "tapped" : "kept")).ToArray()));
                if(boxes.Length==0) return false;
                string prior=name;
                int tries=failures;
                var pads=owned.Where(h=>h!=null && h.storage!=null && h.storage.All(s=>s.localLogic!=ELogisticStorage.Demand) && Serviced(f,h)).ToArray();
                var near=from h in pads from b in boxes
                    where !PrivateItem(h,b.Item) && h.storage.Any(s=>s.itemId==b.Item || s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0)
                    let d=(f.entityPool[h.entityId].pos-At(b)).sqrMagnitude
                    where d<TapReach*TapReach orderby d select new { h,b };
                if(!probing.Routed.Contains(wanted[0]))
                {
                    var pairs=near.Take(5).Select(p=>new KeyValuePair<StationComponent,MallStock.Box>(p.h,p.b)).ToArray();
                    if(pairs.Length!=0)
                    {
                        probing.Routed.Add(wanted[0]);
                        probing.Pairs=pairs;
                        return true;
                    }
                }
                if(supply && kits==null && !HasReader && Available(Planetary)==0) return false;
                // Count the wanted kinds around each box, then its refill.
                var anchors=boxes.OrderByDescending(a=>boxes.Where(b=>(At(b)-At(a)).sqrMagnitude<TapGroup*TapGroup)
                        .Select(b=>b.Item).Distinct().Count())
                    .ThenByDescending(a=>FactoryStock.BoxRate(f,a.Entity)).Take(3).ToArray();
                foreach(var anchor in anchors)
                {
                    var at=At(anchor);
                    var group=new List<KeyValuePair<int,int>>{new KeyValuePair<int,int>(anchor.Item,anchor.Entity)};
                    foreach(var b in open.Where(b=>b.Entity!=anchor.Entity && (At(b)-at).sqrMagnitude<TapGroup*TapGroup &&
                            (Array.IndexOf(wanted,b.Item)>=0 || Wanted(b.Item) || !feeds.Contains(b.Item)))
                        .OrderBy(b=>Array.IndexOf(wanted,b.Item)>=0 ? 0 : DryInput(b.Item) ? 1 : 2)
                        .ThenBy(b=>(At(b)-at).sqrMagnitude))
                    {
                        if(group.Count>=6) break;
                        if(group.Count(p=>p.Key==b.Item)>=2) continue;
                        if(group.All(p=>p.Key!=b.Item) && group.Select(p=>p.Key).Distinct().Count()>=4) continue;
                        group.Add(new KeyValuePair<int,int>(b.Item,b.Entity));
                    }
                    var sources=group.Select(p=>f.entityPool[p.Value].pos).ToArray();
                    // A sorter at the box needs current. Without it the paid
                    // pad would stand there with nothing to send.
                    SurfacePower power; long work;
                    if(!ProbeBoxPower(at,out power,out work))
                    {
                        tapped[anchor.Entity]=now+216000;
                        // Entity IDs are positive. Keep the item deadline in the same saved clock.
                        if(power.BlockReserve(power.BlockGrid())<work)
                        {
                            tapped[-anchor.Item]=tapped[anchor.Entity];
                            Log("tap box without power="+anchor.Entity+"/"+anchor.Item+" until="+tapped[anchor.Entity]);
                        }
                        else Log("tap box without poles="+anchor.Entity+"/"+anchor.Item);
                        continue;
                    }
                    if(supply) { name="Tap"+(++tapOrders); start=now; failures=0; }
                    if(!PadNear(sources))
                    {
                        tapped[anchor.Entity]=now+36000;
                        continue;
                    }
                    if(phase=="wind") windBox=anchor.Entity;
                    else
                    {
                        items=group.Select(p=>p.Key).Distinct().ToArray();
                        taps=group;
                        Log("tap pad boxes="+string.Join(",",group.Select(p=>p.Value+"/"+p.Key).ToArray()));
                    }
                    return true;
                }
                name=prior; failures=tries; taps=null; parts=null;
                return false;
            }
            private readonly HashSet<int> unpoweredBoxes=new HashSet<int>();
            private bool BoxPowerMissing(int item)
            {
                return unpoweredBoxes.Contains(item) || !OpenTap(-item);
            }
            private bool CanPowerBox(Vector3 at)
            {
                SurfacePower power; long work;
                return ProbeBoxPower(at,out power,out work);
            }
            private bool ProbeBoxPower(Vector3 at,out SurfacePower power,out long work)
            {
                var arm=LDB.items.Select(2011);
                var rot=Maths.SphericalRotation(at,0);
                var probe=new[]{new BuildPreview {item=arm,desc=arm.prefabDesc,lpos=at,lpos2=at,lrot=rot,lrot2=rot,
                    condition=EBuildCondition.Ok,parameters=new int[0]}};
                power=QuotedGrid();
                work=0;
                if(power.PlannedWindOnly && power.BlockReserve(power.BlockGrid())<100000L+
                    ImportStationPower.MinimumCharge(LDB.items.Select(Planetary).prefabDesc)) return true;
                power.OwnLoads=true;
                int cost;
                float reach=actor.mecha.buildArea-2;
                return power.BlockPoles(probe,at,at,reach,power.BlockGrid(),out work)!=null ||
                    power.Plan(probe,at,at,reach,out work,out cost,.15)!=null;
            }
            // This list belongs to one buyer. A nearby outlet is never
            // enough by itself to add a product to an order.
            private readonly Rates asking=new Rates();
            private readonly List<int> requested=new List<int>();
            private readonly HashSet<string> decisions=new HashSet<string>();
            private long stalledAt,endWait;
            private bool AwaitEnds()
            {
                long now=GameMain.gameTick;
                if(!PlayerStock.PendingEnds(f)) { endWait=0; return false; }
                if(endWait<0 && now+endWait<18000) return false;
                if(endWait<=0 || now<endWait) endWait=now;
                if(now-endWait<18000) return true;
                Log("end survey timeout since="+endWait);
                // Let the rest of this sliced walk finish as well.
                endWait=Balancing ? -now : 0;
                return false;
            }
            private bool needLaunchDuty;
            private void Decision(int item,string buyer,string by,string cause)
            {
                string note="need item="+item+" for="+buyer+" by="+by+" cause="+cause;
                if(decisions.Add(note)) Log(note);
            }
            private IEnumerable<int> EndNeeds()
            {
                return requested.ToArray();
            }
            private double EndMinimum(int item)
            {
                if(item==1802 && Supporting) return Math.Max(1,asking.At(item)-RodSupply());
                if(Balancing && emptyUntil.ContainsKey(item)) return 1;
                double amount=asking.At(item);
                return Math.Min(60,Math.Max(1,(amount>0 ? amount : SharedTarget(item))*.5));
            }
            private PlayerStock.End[] EndOrders()
            {
                var list=new List<PlayerStock.End>();
                foreach(int step in SelectEnds(list,false)) { }
                return list.ToArray();
            }
            private IEnumerable<int> SelectEnds(List<PlayerStock.End> list,bool primary)
            {
                var cursor=windPlan as PlacementCursor;
                if(name=="Need" && cursor!=null) cursor.Selected=list;
                using(var steps=EndChoices(list,primary).GetEnumerator())
                {
                    while(true)
                    {
                        long began=System.Diagnostics.Stopwatch.GetTimestamp();
                        bool more=steps.MoveNext();
                        TraceStep("plan.ends",began);
                        if(!more) yield break;
                        yield return steps.Current;
                    }
                }
            }
            private IEnumerable<int> EndChoices(List<PlayerStock.End> list,bool primary)
            {
                bool grown=PlayerStock.Grown(f);
                if(grown && PowerBlocked("Tap")) yield break;
                var makers=new HashSet<int>();
                foreach(int id in EndNeeds())
                {
                    double floor=EndMinimum(id);
                    var pool=new List<PlayerStock.End>();
                    foreach(var candidate in PlayerStock.OptionSteps(f,id))
                    {
                        if(candidate==null && !grown) continue;
                        yield return 1;
                        if(candidate!=null && OpenTap(candidate.Entity) && candidate.Capacity>0) pool.Add(candidate.Stamp());
                    }
                    var choices=pool.OrderByDescending(e=>e.Estimate).ThenByDescending(e=>e.Capacity).ToArray();
                    foreach(var anchor in choices)
                    {
                        yield return 1;
                        if(list.Count>0 && (anchor.Position-list[0].Position).sqrMagnitude>=60*60) continue;
                        var group=new List<PlayerStock.End>();
                        double capacity=0;
                        foreach(var end in choices)
                        {
                            yield return 1;
                            if(end.Makers.Any(makers.Contains) || (end.Position-anchor.Position).sqrMagnitude>=60*60 ||
                                list.Count>0 && (end.Position-list[0].Position).sqrMagnitude>=60*60) continue;
                            group.Add(end);
                            makers.UnionWith(end.Makers);
                            capacity+=end.Capacity;
                            if(capacity>=floor && (id!=1114 || capacity>30 || group.Count>1 || list.Count>0) ||
                                group.Count+list.Count>=4) break;
                        }
                        if(capacity>=floor && (id!=1114 || capacity>30 || group.Count>1 || list.Count>0))
                        {
                            list.AddRange(group);
                            break;
                        }
                        foreach(var end in group) makers.ExceptWith(end.Makers);
                        if(id<6001 && choices[0].Capacity*(4-list.Count)<floor) break;
                    }
                    if(list.Count>=4 || primary && list.Count==0) yield break;
                }
            }
            private sealed class Need
            {
                internal readonly HashSet<int> Seen=new HashSet<int>();
                internal Block Order;
                internal PlayerStock.End[] Ends;
                internal int RodTower;
                internal bool Pending,Cooling;
                internal int Rank,Missing,Blocked;
                internal string Plot;
                internal long Retry;
                internal bool Done { get { return Pending || Order!=null || Ends!=null; } }
            }
            // The other product of these rows is full and stops them. One more
            // of the same kind would fill up as well and stand still beside
            // them: 25 rows of refineries for hydrogen once did.
            private int Jammed(string key,int item)
            {
                int rows=0,still=0,full=0;
                foreach(var line in flows.Values)
                {
                    if(line.Key!=key || !line.Out.Contains(item)) continue;
                    rows++;
                    int other=line.Full!=0 && line.Full!=item && GameMain.gameTick-line.Since>=7200 ? line.Full : 0;
                    foreach(int id in line.Out) if(id!=item && line.Idle.At(id)>=.4) other=id;
                    if(other!=0) { still++; full=other; }
                }
                return still>=3 || still>0 && 2*still>=rows ? full : 0;
            }
            private long jamTold;
            private void TellJam(int item,int full)
            {
                if(GameMain.gameTick<jamTold) return;
                jamTold=GameMain.gameTick+432000;
                Log("row jam item="+item+" full="+full+" rows="+flows.Values.Count(l=>l.Out.Contains(item))+
                    " stock="+Available(full));
                CompanionNews.Report("coop.jam",full,0,0,CompanionActivity.ItemName(item));
            }
            // The receipt records the actual layout, including reduced and repaired rows.
            // Keep the nominal ledger intact for forecasting and the power planner.
            private sealed class Copies
            {
                internal int Count,Id;
                internal Flow Latest;
                internal readonly Dictionary<int,int> Waiting=new Dictionary<int,int>();
                internal readonly Rates Demand=new Rates();
            }
            private readonly Dictionary<string,Copies> copies=new Dictionary<string,Copies>();
            private readonly Rates resting=new Rates();
            private readonly Rates fresh=new Rates();
            private readonly Dictionary<int,string> starved=new Dictionary<int,string>();
            private readonly Dictionary<int,long> linkedAt=new Dictionary<int,long>(),emptyUntil=new Dictionary<int,long>();
            private readonly Dictionary<string,long> balanceNotes=new Dictionary<string,long>();
            private readonly Dictionary<string,string> balanceReasons=new Dictionary<string,string>();
            private bool Balancing { get { return !Supporting && PlayerStock.Grown(f); } }
            private static string RowKind(string key)
            {
                switch(key)
                {
                    case "LaunchFrame": return "Frame";
                    case "LaunchTubes": return "Nanotube";
                    case "RefineMore": return "Refine";
                    case "Import2": case "Import3": case "Import4": return "Import";
                    case "ImportFe": return "Iron";
                    case "ImportCu": return "Copper";
                    case "Yellow2": case "Plastic2": case "Organic2":
                    case "Component2": case "Sail2": case "Rocket2": return key.Substring(0,key.Length-1);
                    default: return key;
                }
            }
            private void CountBuyers()
            {
                copies.Clear(); resting.Clear(); fresh.Clear(); starved.Clear(); plenty.Clear();
                long now=GameMain.gameTick;
                foreach(var line in lines)
                {
                    if(line.I[2]==0 || suspended.ContainsKey(line)) continue;
                    StationComponent h;
                    Flow flow;
                    if(!byStation.TryGetValue(line.I[0],out h) || h==null || h.storage==null ||
                        !flows.TryGetValue(h,out flow) || flow.Key!=line.S[0] || flow.In.Length==0) continue;
                    string key=RowKind(flow.Key);
                    Copies group;
                    if(!copies.TryGetValue(key,out group)) copies[key]=group=new Copies();
                    group.Count++;
                    // Receipts are appended in commissioning order. In old saves
                    // Since is only an upper bound on that row's opening tick.
                    group.Latest=flow; group.Id=h.id;
                    var duty=line.Get("used");
                    if(duty==null) continue;
                    if(now-flow.Online<36000) duty.Accumulate(fresh);
                    if(flow.Full!=0)
                    {
                        if(now-flow.Since>=7200)
                            for(int i=0;i<duty.I.Length;i++)
                                if(key!="Import" || duty.I[i]==flow.Full-102)
                                    resting.Accumulate(duty.I[i],duty.D[i]);
                        continue;
                    }
                    bool idle=false;
                    foreach(var p in flow.Empty)
                        if(now-p.Value>=7200)
                        {
                            idle=true;
                            int count;
                            group.Waiting.TryGetValue(p.Key,out count);
                            group.Waiting[p.Key]=count+1;
                            int index=Array.IndexOf(duty.I,p.Key);
                            if(index>=0) group.Demand[p.Key]=duty.D[index];
                        }
                    // Keep booking each missing input. Independent smelters can still run.
                    if(idle && key!="Import")
                        for(int i=0;i<duty.I.Length;i++)
                            if(!flow.Empty.ContainsKey(duty.I[i])) resting.Accumulate(duty.I[i],duty.D[i]);
                }
                foreach(var pair in copies)
                    foreach(var p in pair.Value.Waiting.ToArray())
                        if(Plenty(p.Key))
                        {
                            pair.Value.Waiting.Remove(p.Key);
                            if(BalanceNote(pair.Key+"/"+p.Key,"stocked"))
                                Log("row stocked key="+pair.Key+" item="+p.Key+" waiting="+p.Value);
                        }
                        else if(p.Value>=3 || 2*p.Value>=pair.Value.Count) starved[p.Key]=pair.Key;
            }
            private double Drawing(int item)
            {
                // Research and launch duty comes from the goal, not the maximum machine speed.
                if(item>=6001 && item<=6006 || item==1501 || item==1503) return 0;
                return Math.Max(0,used.At(item)-resting.At(item));
            }
            private bool Enough(int item,double total)
            {
                return Flowing(item)+.01>=total || FlowStock(item)+.01>=60*total;
            }
            private readonly Dictionary<int,bool> plenty=new Dictionary<int,bool>();
            // A supplier that stands full has capacity to spare, whatever the
            // measured flow says. The next copy still waits for its proof.
            private bool Plenty(int item)
            {
                bool full;
                if(plenty.TryGetValue(item,out full)) return full;
                TowerStock(item,out full);
                plenty[item]=full;
                return full;
            }
            private bool OwnFull(int item)
            {
                if(f==null || f.entityPool==null || f.transport==null || f.transport.stationPool==null) return false;
                var list=Stops(item);
                for(int n=0;n<=list.Count;n++)
                {
                    var h=n==list.Count ? hub : list[n];
                    if(h==null || h.storage==null || h.id<=0 || h.id>=f.transport.stationCursor ||
                        f.transport.GetStationComponent(h.id)!=h || removalStores.ContainsKey(h.entityId) ||
                        FactoryStock.Foreign(f,h.entityId)) continue;
                    for(int i=0;i<h.storage.Length;i++)
                    {
                        var s=h.storage[i];
                        if(s.itemId==item && s.localLogic==ELogisticStorage.Supply && s.max>=60 && 5L*s.count>=4L*s.max &&
                            !PrivateSlot(h,i)) return true;
                    }
                }
                return false;
            }
            private long TowerStock(int item,out bool full)
            {
                full=false;
                if(f==null || f.entityPool==null || f.transport==null || f.transport.stationPool==null) return 0;
                full=PlayerStock.Stocked(f,item) && PlayerStock.Spare(f,item)>=0;
                long count=0;
                var list=Stops(item);
                for(int n=0;n<=list.Count;n++)
                {
                    var h=n==list.Count ? hub : list[n];
                    if(h==null || h.storage==null || h==hub && n<list.Count || h.id<=0 ||
                        h.id>=f.transport.stationCursor || h.id>=f.transport.stationPool.Length ||
                        f.transport.stationPool[h.id]!=h || removalStores.ContainsKey(h.entityId)) continue;
                    for(int i=0;i<h.storage.Length;i++)
                    {
                        var s=h.storage[i];
                        if(s.itemId!=item || s.localLogic!=ELogisticStorage.Supply || s.max<=0 ||
                            PrivateSlot(h,i) || FactoryStock.Foreign(f,h.entityId)) continue;
                        count+=RemoteOreStation.Unreserved(s);
                        // Goods waiting for a drone still block the machines behind them.
                        if(s.max>=60 && 5L*s.count>=4L*s.max) full=true;
                    }
                }
                return count;
            }
            private long FlowStock(int item)
            {
                // The fourth quote per item excludes carried goods and loose shelves.
                long key=(long)item*4+3,count;
                if(pricing!=null && pricing.Counts.TryGetValue(key,out count)) return count;
                bool full;
                count=TowerStock(item,out full);
                plenty[item]=full;
                if(PlayerStock.Offered(f,item) && PlayerStock.Spare(f,item)>=0)
                    count+=PlayerStock.LocalSupply(f,item);
                if(tapped.Count>0 && f!=null)
                    foreach(var b in FactoryStock.PlanBoxes(f))
                    {
                        long until;
                        if(b.Item==item && b.Exports>0 && !b.Shelf && b.Locker==null &&
                            tapped.TryGetValue(b.Entity,out until) && until==long.MaxValue && !RemovalBox(b.Entity))
                            count+=b.PickupCount(f);
                    }
                if(pricing!=null) pricing.Counts[key]=count;
                return count;
            }
            private bool BalanceNote(string key,string reason)
            {
                long until;
                string prior;
                if(balanceReasons.TryGetValue(key,out prior) && prior==reason) return false;
                balanceReasons[key]=reason;
                if(balanceNotes.TryGetValue(key,out until) && GameMain.gameTick<until) return false;
                balanceNotes[key]=GameMain.gameTick+36000;
                return true;
            }
            private long Settling(int item)
            {
                if(!starved.ContainsKey(item)) return 0;
                long added,linked;
                if(!addedAt.TryGetValue(item,out added)) added=-18000;
                if(!linkedAt.TryGetValue(item,out linked)) linked=-18000;
                return Math.Max(added,linked)+18000;
            }
            private void ReportStarved(string key,int id,double need)
            {
                var group=copies[RowKind(key)];
                string waiting=group.Waiting[id]+"/"+group.Count;
                if(BalanceNote(key+"/"+id,"starved "+waiting))
                    Log("row starved key="+key+" item="+id+" supply="+Math.Round(Flowing(id))+
                        " draw="+Math.Round(Drawing(id))+" stock="+FlowStock(id)+" need="+Math.Round(need)+
                        " waiting="+waiting);
            }
            private int StarvedInput(string key,Rates inputs)
            {
                Copies group;
                if(!copies.TryGetValue(RowKind(key),out group)) return 0;
                foreach(var p in group.Waiting)
                {
                    int id=p.Key;
                    if(p.Value<3 && 2*p.Value<group.Count) continue;
                    // Fire ice and graphite are independent routes to graphene,
                    // the two ores of an ingot row feed separate banks.
                    if((key=="Graphene" || RowKind(key)=="Import") && !inputs.ContainsKey(id)) continue;
                    ReportStarved(key,id,inputs.ContainsKey(id) ? inputs[id] : group.Demand.At(id));
                    return id;
                }
                return 0;
            }
            private int CopyWait(string key,Rates inputs)
            {
                Copies group;
                if(!copies.TryGetValue(RowKind(key),out group)) return 0;
                var latest=group.Latest;
                long age=GameMain.gameTick-latest.Online;
                if(age>=7200 && latest.Missing==0) return 0;
                if(latest.Missing!=0 && Plenty(latest.Missing))
                {
                    if(age>=18000) return 0;
                    if(BalanceNote(key+"/"+latest.Missing,"stocked copy "+group.Id))
                        Log("copy waits key="+key+" id="+group.Id+" stocked="+latest.Missing+" until="+(latest.Online+18000));
                    return latest.Missing;
                }
                foreach(var p in inputs)
                    if(!Enough(p.Key,Drawing(p.Key)+p.Value))
                    {
                        if(BalanceNote(key+"/"+p.Key,"copy "+group.Id))
                            Log("copy waits key="+key+" id="+group.Id+" age="+age+" missing="+
                                (latest.Missing!=0 ? latest.Missing : p.Key));
                        return p.Key;
                    }
                return 0;
            }
            private int SettlingOutput(Block b)
            {
                if(starved.Count==0 || b.East<=0 || PadRecipe(b.East)) return 0;
                foreach(int recipe in new[]{b.Cascade ? 0 : b.East,b.West})
                {
                    var r=recipe>0 ? LDB.recipes.Select(recipe) : null;
                    if(r==null || r.Results==null) continue;
                    foreach(int id in r.Results)
                        if(!(id==1120 && b.Key=="Reform") && Settling(id)>GameMain.gameTick) return id;
                }
                return 0;
            }
            private bool RowReady(Block block)
            {
                var inputs=Buyers(block);
                if(starved.Count!=0)
                {
                    if(SettlingOutput(block)!=0) return false;
                    if(StarvedInput(block.Key,inputs)!=0) return false;
                }
                if(CopyWait(block.Key,inputs)!=0) return false;
                foreach(var p in inputs)
                    if(starved.ContainsKey(p.Key) || (SpentSource(p.Key) || Drawing(p.Key)>.01 ||
                        copies.ContainsKey(RowKind(block.Key))) && !Served(p.Key,p.Value)) return false;
                return true;
            }
            // A failed mine search says nothing about belt ends. Confirm it after
            // the sliced end survey, even if the failure came from the old plan.
            private bool SpentSource(int item)
            {
                long until;
                return emptyUntil.TryGetValue(item,out until) && until>GameMain.gameTick;
            }
            private void OpenSource(int item,string cause)
            {
                long until;
                if(!emptyUntil.TryGetValue(item,out until)) return;
                emptyUntil.Remove(item);
                if(until>0 && BalanceNote("open"+item,cause+until)) Log("source open again item="+item+" cause="+cause);
            }
            private static void WatchSources()
            {
                PlanetFactory.onFactoryBuildEntity-=SourceBuilt;
                PlanetFactory.onFactoryBuildEntity+=SourceBuilt;
            }
            private static void SourceBuilt(PlanetFactory site,int entity,int ghost)
            {
                try
                {
                    var owner=RemoteIndustry.Current;
                    var b=owner==null ? null : owner.LocalRoutes.Blocks;
                    if(b==null || site==null || site!=b.f || b.emptyUntil.Count==0 || site.entityPool==null ||
                        entity<=0 || entity>=site.entityPool.Length || site.entityPool[entity].id!=entity) return;
                    int i=site.entityPool[entity].minerId;
                    var sys=site.factorySystem;
                    if(i<=0 || sys==null || sys.minerPool==null || i>=sys.minerPool.Length ||
                        !FactoryStock.Foreign(site,entity)) return;
                    var m=sys.minerPool[i];
                    if(m.id!=i || m.entityId!=entity) return;
                    int vein=m.veinCount>0 && m.veins!=null && m.veins.Length>0 ? m.veins[0] : 0;
                    int id=m.type==EMinerType.Water ? 1000 : vein>0 && site.veinPool!=null &&
                        vein<site.veinPool.Length && site.veinPool[vein].id==vein ? site.veinPool[vein].productId : m.productId;
                    b.OpenSource(id,"miner");
                }
                catch(Exception) { } // The expiry still applies if the miner is not bound yet.
            }
            private bool RecycleInstead()
            {
                return GameMain.history.RecipeUnlocked(121) && OrderAllowed("Recycle") &&
                    !DryInput(1006) && !DryInput(1120) &&
                    (!SpentSource(1006) || Served(1006,Buyers(Schedule.First(b=>b.Key=="Recycle")).At(1006))) &&
                    (Fed(1114) || Available(1114)>=10) && flows.Values.Count(l=>l.Key=="Recycle")<12 &&
                    !flows.Any(p=>p.Value.Key=="Recycle" && p.Key.storage!=null && GasClosed(p.Key));
            }
            private bool RodStocked()
            {
                return !growRods && feeds.Contains(6005) && installed.Contains("Rod") && !RodRoom();
            }
            private bool Served(int item,double amount)
            {
                if(item==1802 && Supporting) return RodSupply()>=amount;
                if(Supporting && item==rodInput)
                    return !plantOrder && (rodUntil==0 || GameMain.gameTick<rodUntil) && LocalSupply(item)>0;
                if(Balancing)
                {
                    if(item==1802 && RodStocked())
                    {
                        if(BalanceNote("rods","stocked")) Log("row supplied item=1802 cause=rod stock");
                        return true;
                    }
                    if(starved.ContainsKey(item)) return false;
                    double draw=Drawing(item);
                    if(Enough(item,draw+amount) || Plenty(item)) return true;
                    double spare=PlayerStock.Spare(f,item);
                    if(spare+.01>=amount+fresh.At(item) && !DryInput(item))
                    {
                        if(BalanceNote("spare"+item,"served"))
                            Log("row spare item="+item+" net="+Math.Round(spare)+" fresh="+Math.Round(fresh.At(item))+" need="+Math.Round(amount));
                        return true;
                    }
                    if(draw>.01) return false;
                }
                bool dry=lowSince.ContainsKey(item) && DryFor(item,7200);
                if(!dry && (feeds.Contains(item) || PlayerStock.Offered(f,item))) return true;
                double have=Supply(item);
                return have>0 && (have+.01>=amount || !dry);
            }
            private void Demand(Rates inputs,RecipeProto r,int count,RecipeProto inline)
            {
                if(r==null || r.TimeSpend<=0) return;
                var machine=new[]{2304,2303,2302,2309,2901,2310,2308}
                    .Where(GameMain.history.ItemUnlocked).Select(i=>LDB.items.Select(i))
                    .FirstOrDefault(i=>i!=null && LayoutPlanner.Supports(i,r));
                if(machine!=null && machine.ID==2303) count=(count*4+2)/3;
                double cycles=machine==null ? 3600d/r.TimeSpend : LayoutPlanner.CyclesPerMinute(machine,r);
                for(int i=0;i<r.Items.Length;i++)
                    if(inline==null || !inline.Results.Contains(r.Items[i]))
                        inputs.Accumulate(r.Items[i],count*cycles*r.ItemCounts[i]);
            }
            private Rates Buyers(Block b)
            {
                var needs=new Rates();
                if(b.East<=0 || PadRecipe(b.East)) return needs;
                var first=LDB.recipes.Select(b.East);
                Demand(needs,first,b.Count,null);
                if(b.West>0) Demand(needs,LDB.recipes.Select(b.West),b.More,b.Cascade ? first : null);
                // These loops consume their own output. Only the primer is paid separately.
                if(Balancing)
                {
                    if(b.Key=="Reform" || b.Key=="Recycle") needs.Remove(1114);
                    if(b.Key=="Reform" || b.Key=="Crack") needs.Remove(1120);
                }
                return needs;
            }
            private double EndTarget(int item)
            {
                double total=SharedTarget(item);
                return Balancing ? Math.Max(0,total-Drawing(item)) : total;
            }
            private void RequestEnds(Rates needs,int first)
            {
                requested.Clear();
                foreach(var p in needs.OrderByDescending(p=>p.Key==first))
                {
                    if(Balancing && Settling(p.Key)>GameMain.gameTick) continue;
                    if((p.Key!=first || !Balancing) && Served(p.Key,p.Value)) continue;
                    asking[p.Key]=p.Value;
                    requested.Add(p.Key);
                }
            }
            private string idleReason;
            private long idleRetry;
            private int brokenQuotes;
            private string RetryText()
            {
                long ticks=(idleRetry>0 ? idleRetry : next)-GameMain.gameTick;
                return ticks<=0 ? "" : " · "+(ticks>=3600 ? (ticks+3599)/3600+"분" : (ticks+59)/60+"초")+" 후 재시도";
            }
            private void WaitFor(Need walk,int rank,int item,int full=0,string plot=null,long retry=0)
            {
                if(walk.Rank!=0 && walk.Rank<=rank) return;
                walk.Rank=rank; walk.Missing=item; walk.Blocked=full; walk.Plot=plot; walk.Retry=retry;
            }
            private void WaitForRow(Need walk,int item,string key)
            {
                long until;
                cooldown.TryGetValue(key,out until);
                Flow stopped;
                Land v;
                int jam=Jammed(key,item);
                if(halted.TryGetValue(item,out stopped) && stopped.Missing>0)
                    WaitFor(walk,1,stopped.Missing);
                else if(stopped!=null && stopped.Full>0 && stopped.Full!=item)
                    WaitFor(walk,2,item,stopped.Full);
                else if(jam>0) WaitFor(walk,2,item,jam);
                else if(land.TryGetValue(key,out v) && v.Retry>GameMain.gameTick)
                    WaitFor(walk,3,item,0,key,v.Retry);
                else if(powerWait.Contains(key)) WaitFor(walk,4,item,0,null,until);
                else if(item<=1007 || item==1105 || item==1106) WaitFor(walk,1,item,0,null,until);
                else WaitFor(walk,6,item,0,null,until);
            }
            private void IdleWalk(Need prior)
            {
                long now=GameMain.gameTick;
                if(idleSince==0 || now-idleSince<=18000 || !PlayerStock.Grown(f)) return;
                if(prior.Rank==0 || prior.Rank>3)
                {
                    foreach(var p in land)
                        if(p.Value.Retry>now && (p.Key=="Fusion" || p.Key=="Heat" || p.Key=="Heat2" ||
                            needLaunchDuty && LaunchSchedule.Any(x=>x.Key==p.Key)))
                        { WaitFor(prior,3,0,0,p.Key,p.Value.Retry); break; }
                    if(powerWait.Count>0 || powerMain>0 && margin<0) WaitFor(prior,4,0);
                }
                string item=CompanionActivity.ItemName(prior.Missing);
                string reason;
                idleRetry=prior.Retry;
                if(prior.Rank==1)
                {
                    reason="재료 부족 · "+item;
                    if(now>=idleAfter)
                    {
                        idleAfter=now+216000;
                        CompanionNews.Tell("land.idle",prior.Missing);
                        Log("land.idle item="+prior.Missing);
                    }
                }
                else if(prior.Rank==2) reason=CompanionActivity.ItemName(prior.Blocked)+" 가득 참 · "+item+" 부족";
                else if(prior.Rank==3) reason="자리 부족 · "+LandRow(prior.Plot,land[prior.Plot]);
                else if(prior.Rank==4) reason="전력 부족";
                else if(prior.Rank==5) reason="연구 해금 대기 · "+item;
                else if(prior.Rank==6) reason="공급 대기 · "+item;
                else reason=prior.Pending ? "공급처 확인 중" : GameMain.history.currentTech>0 ? "연구 진행 중" : "건설 주문 대기";
                if(idleReason!=reason) Log("land idle reason="+reason+" retry="+(idleRetry>now ? idleRetry : next));
                idleReason=reason;
            }
            private IEnumerable<int> NeedItem(Need walk,int item,string buyer,Rates needs,int depth)
            {
                yield return 1;
                double goal=Math.Max(1,needs.At(item));
                // A starved ice row still contributes its nameplate output to Served.
                bool iceEmpty=item==1123 && PlayerStock.Grown(f) && DryFor(1123,7200) &&
                    flows.Values.Any(l=>l.Key=="Graphene" && l.Missing==1011) && Supply(1123)-blockedRates.At(1123)<goal;
                bool balance=Balancing;
                bool total=balance && depth==0 && (buyer=="dry" || buyer=="next" || buyer=="Study");
                if(!iceEmpty && buyer!="source" && Served(item,total ? Math.Max(0,goal-Drawing(item)) : goal))
                {
                    if(Supporting && item==rodInput) walk.RodTower=item;
                    Decision(item,buyer,"tower","fed");
                    yield break;
                }
                if(depth>=14 || !walk.Seen.Add(item))
                {
                    if(balance) WaitFor(walk,6,item,0,null,GameMain.gameTick+300);
                    yield break;
                }
                string starving;
                if(balance && buyer=="dry" && starved.TryGetValue(item,out starving))
                    ReportStarved(starving,item,copies[starving].Demand.At(item));
                if(balance && Settling(item)>GameMain.gameTick)
                {
                    WaitFor(walk,1,item,0,null,Settling(item));
                    Decision(item,buyer,"wait","supplier");
                    yield break;
                }
                RequestEnds(needs,item);
                var links=new List<PlayerStock.End>();
                foreach(int step in SelectEnds(links,true)) yield return step;
                if(balance ? AwaitEnds() : PlayerStock.PendingEnds(f)) { walk.Pending=true; if(!Supporting) IdleWalk(walk); yield break; }
                var ends=links.ToArray();
                if(ends.Length>0)
                {
                    walk.Ends=ends;
                    foreach(var end in ends) Decision(end.Item,buyer,"end",end.Entity.ToString());
                    yield break;
                }
                yield return 1;
                long until;
                if(balance && starved.ContainsKey(item))
                {
                    // Pad1006 and Pad1007 are mine orders. A box needs an ordinary export pad.
                    string pad=(item==1006 || item==1007 ? "PadBox" : "Pad")+item;
                    if(OrderAllowed(pad) && Boxes(item).Any() && (item!=1114 || !OilClosed()))
                    {
                        walk.Order=new Block(item){Key=pad};
                        Decision(item,buyer,"tower","starved box");
                        yield break;
                    }
                }
                if(balance && emptyUntil.TryGetValue(item,out until))
                {
                    if(until<0 && !PowerBlocked("Tap") && !PlayerStock.PendingEnds(f))
                    {
                        emptyUntil[item]=until=GameMain.gameTick+216000;
                        if(BalanceNote("spent"+item,until.ToString())) Log("source used up item="+item+" until="+until);
                    }
                    WaitFor(walk,1,item,0,null,until>0 ? until : GameMain.gameTick+300);
                    Decision(item,buyer,"wait","no sources");
                    yield break;
                }
                if((!feeds.Contains(item) || Supporting && item==rodInput) && Boxes(item).Any() && OrderAllowed("Pad"+item) &&
                    (!balance || item!=1000 || OrderAllowed("Ore1000")))
                {
                    walk.Order=new Block(item);
                    Decision(item,buyer,"tower","box");
                    yield break;
                }
                Block block;
                if(item==1000 || item==1001 || item==1002 || item==1005 || item==1006 || item==1007)
                    block=new Block(item){Key="Ore"+item};
                else if(!suppliers.TryGetValue(item,out block))
                {
                    WaitFor(walk,1,item);
                    Decision(item,buyer,"wait","source");
                    yield break;
                }
                bool alternate=false;
                if(balance && item==1114 && SpentSource(1007) && !Served(1007,Math.Max(1,Buyers(block).At(1007))))
                {
                    if(!RecycleInstead())
                    {
                        WaitFor(walk,1,1007,0,null,emptyUntil[1007]);
                        Decision(item,buyer,"wait","1007");
                        yield break;
                    }
                    block=Schedule.First(b=>b.Key=="Recycle");
                    alternate=true;
                }
                if(item==1120 && PlayerStock.Grown(f) && CrackRoom)
                {
                    block=Schedule.First(b=>b.Key=="Crack");
                    if(!balance || RowReady(block))
                    {
                        walk.Order=block;
                        Decision(item,buyer,"row","Crack full 1114");
                        yield break;
                    }
                }
                else if(balance && item==1120 && block.Key=="Reform" && installed.Contains("Reform"))
                    block=Schedule.First(b=>b.Key=="Refine"); // Mixed reforming consumes its hydrogen.
                if(item==1123 && block.Key=="Graphene" && PlayerStock.Grown(f))
                {
                    int plants=IcePlants();
                    if(plants>0) block=new Block("Graphene",32,plants);
                    Flow idle;
                    alternate=halted.TryGetValue(item,out idle) && idle.Missing!=0 &&
                        (plants>0 || iceEmpty && !flows.Values.Any(l=>l.Key=="Graphene" && !l.In.Contains(1011)));
                    // Nobody takes the hydrogen of the ice rows, and it stops them.
                    // Graphite and acid give graphene without a by-product.
                    if(balance && plants==0 && Jammed(block.Key,item)!=0)
                    {
                        alternate=true;
                        if(BalanceNote("graphene","jam")) Log("graphene without hydrogen full="+Jammed(block.Key,item));
                    }
                }
                if(balance && block.East<0 && formulas.ContainsKey(item))
                    block=new Block(block.Key,formulas[item].ID,block.Count);
                if(balance && block.East>0 && (starved.Count>0 || emptyUntil.Count>0))
                {
                    var buyers=Buyers(block);
                    int shortItem=StarvedInput(block.Key,buyers);
                    if(shortItem!=0)
                    {
                        if(!buyers.ContainsKey(shortItem)) buyers[shortItem]=copies[RowKind(block.Key)].Demand.At(shortItem);
                        foreach(int step in NeedItem(walk,shortItem,block.Key,buyers,depth+1)) yield return step;
                        yield break;
                    }
                    foreach(int id in buyers.Keys)
                        if(SpentSource(id) && !Served(id,buyers[id]))
                        {
                            WaitFor(walk,1,id,0,null,emptyUntil[id]);
                            Decision(item,buyer,"wait","raw "+id);
                            yield break;
                        }
                }
                if(!OrderAllowed(block.Key) || !(Supporting && (item==1802 || item==rodInput)) &&
                    (!alternate && halted.ContainsKey(item) || installed.Contains(block.Key) && !DryFor(item,7200) &&
                    !(balance && (starved.ContainsKey(item) || Drawing(item)>.01 || alternate))))
                {
                    if(Supporting && !HeldRow(block.Key) && !OrderAllowed(block.Key)) walk.Cooling=true;
                    WaitForRow(walk,item,block.Key);
                    Decision(item,buyer,"wait",block.Key);
                    yield break;
                }
                int jam=balance && (RowKind(block.Key)=="Import" || block.Key=="Graphene" && block.East==31) ? 0 : Jammed(block.Key,item);
                if(jam!=0)
                {
                    WaitFor(walk,2,item,jam);
                    Decision(item,buyer,"wait","full "+jam);
                    TellJam(item,jam);
                    yield break;
                }
                if(block.East<0)
                {
                    RecipeProto recipe;
                    if(!formulas.TryGetValue(item,out recipe)) yield break;
                    block=new Block(block.Key,recipe.ID,block.Count);
                }
                if(block.East>0 && (!GameMain.history.RecipeUnlocked(block.East) ||
                    block.West>0 && !GameMain.history.RecipeUnlocked(block.West)))
                {
                    WaitFor(walk,5,item);
                    Decision(item,buyer,"wait","locked");
                    yield break;
                }
                // An external crystal or silicon line replaces the first
                // half of a paired row. Keep the pair if it cannot supply.
                if(block.Cascade && block.West>0)
                {
                    int inner=LDB.recipes.Select(block.East).Results[0];
                    if(Served(inner,1) || PlayerStock.Options(f,inner).Any(e=>OpenTap(e.Entity)))
                    {
                        var single=new Block(block.Key,block.West,block.More);
                        var draw=Buyers(single);
                        asking[inner]=draw.At(inner);
                        if(Served(inner,draw.At(inner)) || PlayerStock.Options(f,inner).Any(e=>OpenTap(e.Entity) &&
                            e.Capacity>=EndMinimum(inner))) block=single;
                    }
                    if(balance ? AwaitEnds() : PlayerStock.PendingEnds(f)) { walk.Pending=true; if(!Supporting) IdleWalk(walk); yield break; }
                }
                var inputs=Buyers(block);
                int proof=balance ? CopyWait(block.Key,inputs) : 0;
                bool missing=false;
                foreach(int id in inputs.Keys.OrderBy(i=>block.Key!="Broadband" ? 0 : i==1124 ? 0 : i==1113 ? 1 : 2))
                {
                    if((!balance || !starved.ContainsKey(id)) && Served(id,inputs.At(id))) { Decision(id,block.Key,"tower","fed"); continue; }
                    if(balance && proof!=id && BalanceNote(block.Key+"/"+id,"short "+Drawing(id)))
                        Log("row short key="+block.Key+" item="+id+" supply="+Math.Round(Flowing(id))+
                            " draw="+Math.Round(Drawing(id))+" stock="+FlowStock(id)+" need="+Math.Round(inputs[id])+
                            " fresh="+Math.Round(fresh.At(id))+" resting="+Math.Round(resting.At(id)));
                    missing=true;
                    foreach(int step in NeedItem(walk,id,block.Key,inputs,depth+1)) yield return step;
                    if(walk.Done) yield break;
                }
                if(proof!=0)
                {
                    var latest=copies[RowKind(block.Key)].Latest;
                    long retry=latest.Online+(latest.Missing==proof && Plenty(proof) ? 18000 : 7200);
                    WaitFor(walk,6,proof,0,null,retry>GameMain.gameTick ? retry : GameMain.gameTick+300);
                    missing=true;
                }
                if(missing) { Decision(item,buyer,"wait","inputs"); yield break; }
                int settling=balance ? SettlingOutput(block) : 0;
                if(settling!=0)
                {
                    WaitFor(walk,1,settling,0,null,Settling(settling));
                    Decision(item,buyer,"wait","supplier");
                    yield break;
                }
                walk.Order=block;
                Decision(item,buyer,"row",block.Key);
            }
            private IEnumerable<int> NeedSteps(Need walk)
            {
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                if(idleSince==0) idleSince=lastRow>0 ? lastRow : GameMain.gameTick;
                Catalogue();
                TraceStep("plan.catalogue",began);
                asking.Clear();
                began=System.Diagnostics.Stopwatch.GetTimestamp();
                needLaunchDuty=Purple && LaunchStock();
                TraceStep("plan.launchStock",began);
                var tech=GameMain.history.currentTech>0 ? LDB.techs.Select(GameMain.history.currentTech) : null;
                var colours=tech==null || tech.Items==null ? new int[0] : tech.Items;
                bool ready=true;
                for(int id=6001;id<=6005;id++)
                {
                    if(id==6004 && ready && !HasReader && OrderAllowed("Study"))
                    {
                        walk.Order=Schedule.First(b=>b.Key=="Study");
                        Decision(0,"research","row","Study");
                        yield break;
                    }
                    if(id>6003 && !HasReader) break;
                    double duty=Required(studyNeed,id);
                    if(duty<=0 && !colours.Contains(id) && id>6003) continue;
                    var wants=new Rates();
                    wants[id]=duty>0 ? duty : 30;
                    foreach(int step in NeedItem(walk,id,colours.Contains(id) ? "Study" : "next",wants,0)) yield return step;
                    if(walk.Done) yield break;
                    if(!Served(id,Balancing ? Math.Max(0,wants[id]-Drawing(id)) : wants[id])) ready=false;
                }
                // LaunchOrders offers a row only when all its inputs have one.
                // Nothing in a grown home asks for frame material, so parts,
                // rockets and silos waited for each other. Walk down from the
                // rocket. These few rows go before another refinery.
                if(needLaunchDuty && parent.owner.Launch!=null && !parent.owner.Launch.Parked && !Fed(1503))
                {
                    var wants=new Rates();
                    wants[1503]=1;
                    foreach(int step in NeedItem(walk,1503,"launch",wants,0)) yield return step;
                    if(walk.Done) yield break;
                }
                foreach(int id in emptyUntil.Keys.ToArray())
                {
                    if(walk.Seen.Contains(id)) continue;
                    var check=new Rates();
                    check[id]=1;
                    foreach(int step in NeedItem(walk,id,"source",check,0)) yield return step;
                    if(walk.Done) yield break;
                }
                var dry=hungry.Values.Select(x=>x.Missing).Concat(drySlots);
                if(Balancing) dry=dry.Concat(starved.Keys).Concat(used.Keys.Where(i=>Drawing(i)>.01));
                foreach(int id in dry.Where(i=>i>0).Distinct().ToArray())
                {
                    var wants=new Rates();
                    wants[id]=Math.Max(1,Math.Max(Balancing ? Drawing(id) : used.At(id),
                        drySlots.Contains(id) || !Balancing ? studyNeed.At(id) : 0));
                    foreach(int step in NeedItem(walk,id,"dry",wants,0)) yield return step;
                    if(walk.Done) yield break;
                }
                if(needLaunchDuty)
                {
                    foreach(var launch in LaunchOrders())
                    {
                        yield return 0;
                        var wants=Buyers(launch);
                        foreach(int id in wants.Keys)
                        {
                            foreach(int step in NeedItem(walk,id,launch.Key,wants,0)) yield return step;
                            if(walk.Done) yield break;
                        }
                        if(Balancing && !RowReady(launch))
                        {
                            int settling=SettlingOutput(launch);
                            if(settling!=0) WaitFor(walk,1,settling,0,null,Settling(settling));
                            int proof=CopyWait(launch.Key,wants);
                            if(proof!=0) WaitFor(walk,6,proof,0,null,GameMain.gameTick+300);
                            continue;
                        }
                        if(wants.All(p=>Served(p.Key,p.Value)) && OrderAllowed(launch.Key))
                        {
                            walk.Order=launch;
                            Decision(0,"launch","row",launch.Key);
                            yield break;
                        }
                    }
                }
                foreach(int id in new[]{2103,5001})
                {
                    if(Available(id)>=(id==2103 ? 6 : 20) || PlayerStock.Makes(f,id)) continue;
                    var wants=new Rates();
                    wants[id]=id==2103 ? 6 : 20;
                    foreach(int step in NeedItem(walk,id,"kits",wants,0)) yield return step;
                    if(walk.Done) yield break;
                }
                IdleWalk(walk);
            }
            private bool WalkNeeds()
            {
                var walk=new Need();
                name="Need"; start=GameMain.gameTick;
                return PlaceLater(PlayerStock.Grown(f) ? imports.FleetNeeds(walk) : NeedSteps(walk),()=>{
                    name=null;
                    imports.ObserveWalk(walk);
                    if(walk.Order!=null && imports.AwaitingGas && !DryInput(1114) &&
                        (walk.Order.Key=="Reform" || walk.Order.Key=="Refine" || walk.Order.Key=="Crack" && !PlayerStock.Grown(f)))
                    {
                        cooldown[walk.Order.Key]=GameMain.gameTick+600;
                        walk.Order=null;
                    }
                    var wanted=walk.Order;
                    if(PlayerStock.Grown(f)) imports.LandedSmelter(walk);
                    else if(walk.Order==null) walk.Order=imports.SmallSmelter(walk);
                    else if(walk.Order.Key=="Import" && (PrivateItem(hub,1003) || PrivateItem(hub,1004) ||
                        !imports.RoomForPair() || attempts.ContainsKey("Import") && attempts["Import"]>=3))
                        walk.Order=imports.SmallSmelter(walk) ?? walk.Order;
                    bool ordered=walk.Ends!=null ? ChooseTap(new TapQuote{Ends=walk.Ends},false) :
                        walk.Order!=null && OrderBlock(walk.Order,null);
                    if(ordered) stalledAt=0;
                    else
                    {
                        if(stalledAt==0) stalledAt=GameMain.gameTick;
                        next=GameMain.gameTick+(walk.Pending ? 60 : 300);
                        if(Balancing) Refused(walk.Order ?? wanted);
                    }
                });
            }
            // Row and StartSpec turn some orders down without a word. A minute
            // of rest lets the next walk reach the needs behind them.
            private void Refused(Block order)
            {
                if(order==null || !OrderAllowed(order.Key)) return;
                cooldown[order.Key]=GameMain.gameTick+3600;
                if(BalanceNote("order/"+order.Key,"refused")) Log("order refused key="+order.Key+" retry="+cooldown[order.Key]);
            }
            // Charge only searches to this end, including reuse, confirmation
            // and the final live route. Gathering and construction are separate.
            private IEnumerable<int> EndSearch(PlayerStock.End end,IEnumerable<int> steps)
            {
                long last=GameMain.gameTick;
                using(var it=steps.GetEnumerator())
                    while(end.SearchTicks<3000)
                    {
                        long now=GameMain.gameTick;
                        end.SearchTicks=Math.Min(3000,end.SearchTicks+Math.Max(0,now-last));
                        last=now;
                        if(end.SearchTicks>=3000 || !it.MoveNext()) yield break;
                        yield return it.Current;
                    }
            }
            private void LostSite(TapQuote q)
            {
                var end=q.Ends[0];
                if(q.Blocked) PlayerStock.Blocked(f,end.Entity);
                else PlayerStock.FailedRoute(f,end);
                End("end lost item="+end.Item+" entity="+end.Entity+" cause="+(q.Blocked ? "socket" : "site")+
                    " sites="+q.Stats.Sites+" ports="+q.Stats.Ports+" routes="+q.Stats.Routes+
                    " fits="+q.Stats.Fits+" ticks="+end.SearchTicks);
            }
            private bool ChooseEnd(TapQuote q)
            {
                q.Ends=q.Ends.Select(e=>e.Stamp()).ToArray();
                var anchor=q.Ends[0];
                if(!anchor.Open(f)) return false;
                anchor.Minimum=EndMinimum(anchor.Item);
                endPlans=q.Ends;
                q.Stats=new SurfaceSupply.LinkStats();
                var near=owned.Where(h=>Standing(h) && h.storage!=null && h.slots!=null && FactoryStock.Generation(f,h.entityId)>0 &&
                    (h.storage.Any(s=>s.itemId==anchor.Item && s.localLogic==ELogisticStorage.Supply) ||
                    h.storage.All(s=>s.itemId!=anchor.Item) &&
                    h.storage.Any(s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0)) &&
                    Serviced(f,h) && (f.entityPool[h.entityId].pos-anchor.Position).sqrMagnitude<TapReach*TapReach &&
                    Enumerable.Range(0,h.slots.Length).Any(i=>SurfaceSupply.LocalInputFree(f,h,i)))
                    .OrderBy(h=>h.slots.Any(s=>s.beltId>0)).ThenBy(h=>(f.entityPool[h.entityId].pos-anchor.Position).sqrMagnitude).ToArray();
                name="Tap"+(++tapOrders); start=GameMain.gameTick; failures=0;
                if(near.Length>0)
                    return PlanLink(EndSearch(anchor,NearEnd(anchor,near)),()=>{ if(job==null) NewEndPad(q); });
                return NewEndPad(q);
            }
            private void GuardExport(AutoBuilder builder,PlayerStock.End end,StationComponent h)
            {
                if(end.Pick>0) builder.TailArm=end;
                builder.LocalPortReady=()=>Standing(h) && end.Same(f) && (end.Pick==0 || end.Unextended(f)) &&
                    h.storage.Any(s=>s.itemId==end.Item && s.localLogic==ELogisticStorage.Supply);
            }
            private IEnumerable<int> NearEnd(PlayerStock.End end,StationComponent[] near)
            {
                foreach(var h in near)
                {
                    if(Standing(h) && h.slots!=null && !h.slots.Any(s=>s.beltId>0))
                        Log("end empty pad first station="+h.id+" item="+end.Item+" entity="+end.Entity);
                    var quote=new SurfaceSupply.LinkQuote();
                    foreach(int step in LinkSteps(h,end.Item,null,end.Outlet(),false,quote)) yield return step;
                    if(quote.Job==null) continue;
                    linkingEnd=end.Stamp();
                    GuardExport(quote.Job,end,h);
                    dock=h;
                    items=new[]{end.Item};
                    taps=endPlans.Where(e=>e.Item==end.Item).Select(e=>new KeyValuePair<int,int>(e.Item,e.Entity)).ToList();
                    Start(quote.Job,"visit");
                    yield break;
                }
            }
            private bool NewEndPad(TapQuote q)
            {
                var anchor=q.Ends[0];
                if(!anchor.Open(f)) { End("end changed before search"); return false; }
                if(anchor.SearchTicks>=3000) { LostSite(q); return false; }
                var group=q.Ends.Where(e=>(e.Position-anchor.Position).sqrMagnitude<60*60).Take(4).ToArray();
                endPlans=group;
                probing=q;
                bool ok;
                try { ok=anchor.Open(f) && PadNear(group.Select(e=>e.Position).ToArray()); }
                finally { probing=null; }
                if(!ok)
                {
                    LostSite(q);
                    return false;
                }
                if(q.Sources==null) { windBox=anchor.Entity; return true; }
                items=group.Select(e=>e.Item).Distinct().ToArray();
                taps=group.Select(e=>new KeyValuePair<int,int>(e.Item,e.Entity)).ToList();
                return PlaceLater(EndSearch(anchor,TapSteps(q)),()=>{
                    if(q.Pad==null || !anchor.Open(f)) { LostSite(q); return; }
                    parts=q.Pad.Parts; stand=q.Pad.Stand;
                });
            }
            private sealed class TapQuote
            {
                internal PlayerStock.End[] Ends;
                internal int[] Wanted;
                internal int Tries,Orders;
                internal bool Blocked;
                internal SurfaceSupply.LinkStats Stats;
                internal string Prior;
                internal int[] Items;
                internal Func<bool> Fallback;
                internal readonly Dictionary<int,long> Refused=new Dictionary<int,long>();
                internal readonly HashSet<int> Routed=new HashSet<int>();
                internal KeyValuePair<StationComponent,MallStock.Box>[] Pairs;
                internal int Retry;
                internal readonly HashSet<Vector3> Tried=new HashSet<Vector3>();
                internal Vector3[] Sources;
                internal SurfacePower Budget;
                internal StationPlacement Pad;
            }
            private TapQuote probing;

            // Tap chooses a group before requesting a pad. Keep its continuation
            // and replay only the cheap grouping when a pad has no solution.
            private bool TryTaps(int[] wanted,Func<bool> fallback)
            {
                var quote=new TapQuote { Wanted=wanted,Tries=failures,Orders=tapOrders,
                    Prior=name,Items=items,Fallback=fallback };
                return ChooseTap(quote,false);
            }
            private bool ChooseTap(TapQuote q,bool resume)
            {
                if(q.Ends!=null) return ChooseEnd(q);
                bool supply=q.Wanted==null;
                int priorItem=resume ? taps[0].Key : q.Retry;
                q.Retry=0;
                if(resume)
                {
                    name=q.Prior; failures=q.Tries; tapOrders=q.Orders;
                    taps=null; items=q.Items;
                    foreach(var id in q.Refused.Keys) tapped.Remove(id);
                }
                q.Sources=null;
                probing=q;
                bool selected;
                try
                {
                    selected=supply ? (priorItem>0 && Tap(new[]{priorItem},true) || TapBoxes()) : Tap(q.Wanted,false);
                }
                finally
                {
                    probing=null;
                    foreach(var p in q.Refused) tapped[p.Key]=p.Value;
                }
                if(!selected) return q.Fallback();
                if(q.Pairs!=null)
                {
                    var pairs=q.Pairs;
                    q.Pairs=null;
                    if(supply) { name="Tap"+(tapOrders+1); start=GameMain.gameTick; }
                    return PlanLink(NearTapSteps(pairs,supply),()=>{
                        if(job!=null) return;
                        name=q.Prior;
                        q.Retry=pairs[0].Value.Item;
                        ChooseTap(q,false);
                    });
                }
                if(q.Sources==null) return true;
                return PlaceLater(TapSteps(q),()=>{
                    if(q.Pad!=null) { parts=q.Pad.Parts; stand=q.Pad.Stand; return; }
                    q.Tried.Add(q.Sources[0]);
                    q.Refused[taps[0].Value]=GameMain.gameTick+36000;
                    ChooseTap(q,true);
                });
            }
            private IEnumerable<int> NearTapSteps(KeyValuePair<StationComponent,MallStock.Box>[] pairs,bool supply)
            {
                foreach(var pair in pairs)
                {
                    var box=pair.Value;
                    var quote=new SurfaceSupply.LinkQuote();
                    foreach(int step in LinkSteps(pair.Key,box.Item,box,null,false,quote)) yield return step;
                    if(!supply && quote.PowerMissing) unpoweredBoxes.Add(box.Item);
                    if(quote.Job==null) continue;
                    if(supply) { name="Tap"+(++tapOrders); start=GameMain.gameTick; failures=0; }
                    dock=pair.Key;
                    items=new[]{box.Item};
                    taps=new List<KeyValuePair<int,int>>{new KeyValuePair<int,int>(box.Item,box.Entity)};
                    Log("tap box="+box.Entity+" item="+box.Item+" pad="+dock.id);
                    Start(quote.Job,"visit");
                    yield break;
                }
            }
            // Reserve proven routes in order. Only the anchor is mandatory.
            private IEnumerable<int> ProvePad(SurfaceSupply.LinkQuote proof)
            {
                var site=proof.Site;
                var anchor=endPlans[0];
                provenEnds.Clear();
                var keep=new List<PlayerStock.End>();
                double minimum=anchor.Minimum>0 ? anchor.Minimum : EndMinimum(anchor.Item);
                double capacity=0;
                foreach(var end in endPlans)
                {
                    if(!end.Open(f))
                    {
                        if(end==anchor) yield break;
                        continue;
                    }
                    var source=end.Outlet();
                    var map=SurfaceSupply.ForLink(f.planet,source,false);
                    var quote=new SurfaceSupply.LinkQuote{Site=site,Area=new GroundNews.Bounds(),Stats=proof.Stats};
                    var search=map.ExportSteps(null,end.Item,null,source,null,quote);
                    // An optional neighbour must not exhaust the anchor's
                    // remaining time for confirmation and the live connection.
                    long stop=anchor.SearchTicks+(3000-anchor.SearchTicks)/2;
                    foreach(int step in end==anchor ? search : EndSearch(end,search))
                    {
                        if(end!=anchor && capacity>=minimum && anchor.SearchTicks>=stop) break;
                        yield return step;
                    }
                    if(!quote.Proven || !end.Open(f))
                    {
                        if(end==anchor) yield break;
                        continue;
                    }
                    keep.Add(end);
                    if(end.Item==anchor.Item) capacity+=end.Capacity;
                    if(end==anchor) { proof.Last=quote.Last; proof.Path=quote.Path; }
                    provenEnds[end.Entity]=quote.Path;
                    site=site.Concat(quote.Path).ToArray();
                    proof.Area.Include(f,quote.Path);
                    yield return 0;
                }
                if(proof.Last==null || capacity<minimum) yield break;
                proof.Proven=true;
                proof.Ends=keep.ToArray();
            }
            private void KeepEnds(SurfaceSupply.LinkQuote proof)
            {
                // The preview tower is outside each export's ledger. Bind the live socket after payment.
                foreach(var path in provenEnds.Values)
                {
                    var last=path.Last();
                    last.output=null; last.outputObjId=0;
                }
                if(proof.Ends.Length==endPlans.Length) return;
                foreach(var end in endPlans)
                    if(!proof.Ends.Contains(end)) Log("end left free item="+end.Item+" entity="+end.Entity);
                endPlans=proof.Ends;
                items=endPlans.Select(e=>e.Item).Distinct().ToArray();
                taps=endPlans.Select(e=>new KeyValuePair<int,int>(e.Item,e.Entity)).ToList();
            }
            private IEnumerable<int> TapSteps(TapQuote q)
            {
                if(q.Ends!=null)
                {
                    var end=q.Ends[0];
                    var outlet=end.Outlet();
                    var socket=new SurfaceSupply.LinkQuote();
                    foreach(int step in SurfaceSupply.ForLink(f.planet,outlet,false).TailSteps(outlet,socket)) yield return step;
                    if(!socket.Proven) { q.Blocked=end.Open(f); yield break; }
                    StationPlacement site=null;
                    foreach(int step in StationPlacement.SourceSites(actor,LDB.items.Select(Planetary),q.Sources,
                        s=>site=s,bad,q.Budget,null,true))
                    {
                        yield return 1;
                        if(site==null) continue;
                        if(!end.Open(f)) yield break;
                        q.Stats.Sites++;
                        var quote=new SurfaceSupply.LinkQuote{Site=site.Parts,Area=new GroundNews.Bounds(),Stats=q.Stats};
                        int revision=GroundNews.Revision(f);
                        foreach(int part in ProvePad(quote)) yield return part;
                        if(quote.Proven && !quote.Area.TouchedSince(f,revision) && end.Open(f))
                        {
                            KeepEnds(quote);
                            Log("end site item="+end.Item+" entity="+end.Entity+" tries="+q.Stats.Sites+
                                " port="+quote.Last.outputToSlot+" length="+quote.Path.Length);
                            q.Pad=site;
                            yield break;
                        }
                        site=null;
                        yield return 0;
                    }
                    yield break;
                }
                foreach(var step in StationPlacement.NearSources(actor,LDB.items.Select(Planetary),q.Sources,
                    s=>q.Pad=s,bad,q.Budget)) yield return 1;
            }
            private bool PadNear(Vector3[] sources)
            {
                if(probing.Tried.Contains(sources[0])) return false;
                bool grown=PlayerStock.Grown(f);
                var budget=grown ? QuotedGrid() : SurfacePower.Starter(f.planet,GameMain.history);
                if(!grown)
                {
                    budget.AccountStations(owned);
                    budget.StockedWind=kits!=null && Available(2203)>=80;
                }
                int main=budget.BlockGrid();
                if(ColdStart(name,main)) budget.PowerProject=true;
                if(!budget.PowerProject && budget.BlockReserve(main)<100000L+ImportStationPower.MinimumCharge(LDB.items.Select(Planetary).prefabDesc))
                {
                    return QueryWind(budget,main,new BuildPreview[0],sources[0],"pad reserve",false);
                }
                probing.Sources=sources;
                probing.Budget=budget;
                return true;
            }
            private void ExportTaps()
            {
                BeginExport(TapExports());
            }
            private readonly Dictionary<int,BuildPreview[]> provenEnds=new Dictionary<int,BuildPreview[]>();
            private AutoBuilder ProvenExport(PlayerStock.End end)
            {
                BuildPreview[] path;
                if(!provenEnds.TryGetValue(end.Entity,out path)) return null;
                provenEnds.Remove(end.Entity);
                if(path.Length==0 || !Standing(dock) || !end.Open(f) || PrivateItem(dock,end.Item)) return null;
                var last=path[path.Length-1];
                var pickup=path.FirstOrDefault(p=>p.desc.isInserter);
                if(!last.desc.isBelt || !SurfaceSupply.LocalInputFree(f,dock,last.outputToSlot) ||
                    (pickup!=null ? !end.CanPick(f,pickup) : !path.Any(p=>p.inputObjId==end.Entity))) return null;
                last.output=null; last.outputObjId=dock.entityId;
                Vector3 at; float walked;
                if(!ConstructionClearance.Fits(f,path) ||
                    !SurfaceGround.TryApproach(f.planet,actor.position,end.Position,5,out at,out walked)) return null;
                Log("end proven path entity="+end.Entity+" port="+last.outputToSlot+" length="+path.Length);
                return new AutoBuilder(path,at,"행성 물류 공급 벨트",FactoryStock.In(f),.5,beltSource:end.Outlet())
                    { CommissioningPower=true, ExpeditionEquipment=true };
            }
            private IEnumerable<int> TapExports()
            {
                while(link<taps.Count)
                {
                    var tap=taps[link];
                    var end=endPlans==null ? PlayerStock.FindEnd(f,tap.Value,tap.Key) :
                        endPlans.FirstOrDefault(e=>e.Entity==tap.Value && e.Item==tap.Key);
                    if(end!=null)
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        quote.Job=ProvenExport(end);
                        if(quote.Job==null)
                            foreach(int step in EndSearch(end,LinkSteps(dock,tap.Key,null,end.Outlet(),false,quote))) yield return step;
                        if(quote.Job!=null)
                        {
                            linkingEnd=end.Stamp();
                            GuardExport(quote.Job,end,dock);
                            Start(quote.Job,"export"); yield break;
                        }
                    }
                    var b=MallStock.In(f).FirstOrDefault(x=>x.Entity==tap.Value && x.Item==tap.Key);
                    if(b!=null && Share(f,b))
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        foreach(int step in LinkSteps(dock,tap.Key,b,null,false,quote)) yield return step;
                        if(quote.Job!=null) { Start(quote.Job,"export"); yield break; }
                    }
                    if(end!=null) PlayerStock.FailedRoute(f,end);
                    tapped[tap.Value]=GameMain.gameTick+(end==null ? 216000 : 36000);
                    if(end!=null) Log("end lost item="+tap.Key+" entity="+tap.Value+" cause=route ticks="+end.SearchTicks);
                    else Log("tap without route item="+tap.Key+" box="+tap.Value);
                    link++;
                }
            }
            private static readonly string[] MatrixOrder={"Green","Strange","Deuterium","QChip",
                "Ring","Frame","Pad1102","TiCrystal","Casimir","TiGlass"};
            private Block NextMatrix()
            {
                if(!Purple)
                {
                    if(!HasReader || !installed.Contains("Yellow2")) return null;
                    return Schedule.FirstOrDefault(b=>(b.Key=="Nanotube" || b.Key=="Broadband" ||
                        b.Key=="Purple") && Choose(b));
                }
                if(feeds.Contains(6005)) return null;
                // Frame and Broadband share nanotubes. Start a second
                // outlet before a frame stockpile can stop Purple.
                if(!installed.Contains("Frame") && installed.Contains("Broadband") &&
                    Supply(1124)<Required(studyNeed,1124) && !halted.ContainsKey(1124) &&
                    !hungry.ContainsKey("Nanotube") && OrderAllowed("Nanotube") &&
                    feeds.Contains(1123) && feeds.Contains(1106))
                    return Schedule.First(b=>b.Key=="Nanotube");
                foreach(string key in MatrixOrder)
                {
                    if(installed.Contains(key)) continue;
                    var b=Schedule.First(x=>x.Key==key);
                    if(Choose(b)) return b;
                }
                return null;
            }
            // Coal and cracking both make graphite. A cracking row full of
            // graphite makes no hydrogen either, so the coal towers hold
            // back until the cracked graphite is used up. It is the plain
            // supply/storage switch of the tower window.
            private const int GraphiteHigh=3000,GraphiteLow=300;
            private StationComponent valve;
            private bool valveShut;
            private long valveAt;
            private static int Held(StationComponent h,int item)
            {
                return h.storage.Where(s=>s.itemId==item).Sum(s=>s.count);
            }
            private StationComponent[] Crackers()
            {
                return owned.Where(h=>h.storage.Any(s=>s.itemId==1109 && s.localLogic==ELogisticStorage.Supply) &&
                    h.storage.Any(s=>s.itemId==1120 && s.localLogic==ELogisticStorage.Supply)).ToArray();
            }
            private bool CrackChoked()
            {
                if(PlayerStock.Grown(f))
                {
                    int count=0,high=0;
                    foreach(var p in flows)
                    {
                        if(p.Value.Key!="Crack") continue;
                        if(!Standing(p.Key) || p.Value.Idle.At(1109)>=.4) return true;
                        count++;
                        if(p.Key.storage.Any(s=>s.itemId==1109 && s.count*10L>=s.max*9L)) high++;
                    }
                    return count>0 && 2*high>=count;
                }
                var rows=Crackers();
                return rows.Length>0 && 2*rows.Count(h=>h.storage.Any(s=>s.itemId==1109 && s.count*10L>=s.max*9L))>=rows.Length;
            }
            // Cracking spends an oil on every new hydrogen. Close its oil
            // lane while the collectors keep the gas slots full. A closed
            // row uses up its own stock and stands still.
            private bool oilShut;
            private long crackAt;
            private static bool OilClosed(StationComponent h)
            {
                return h.storage.Any(s=>s.itemId==1114 && s.localLogic==ELogisticStorage.None);
            }
            private readonly Dictionary<StationComponent,long> valveLocks=new Dictionary<StationComponent,long>();
            private bool CanSwitch(StationComponent h)
            {
                long until;
                return !feeds.Contains(6005) || !valveLocks.TryGetValue(h,out until) || GameMain.gameTick>=until;
            }
            private void HoldValve()
            {
                if(feeds.Contains(6005))
                {
                    valveLocks[valve]=GameMain.gameTick+72000;
                    Log("valve hold "+name+" id="+valve.id+" until="+valveLocks[valve]);
                }
            }
            private bool CrackDue()
            {
                if(GameMain.gameTick<crackAt) return false;
                crackAt=GameMain.gameTick+1800;
                long held=Available(1120);
                bool dry=DryCrack;
                bool shut=!dry && !IceDeficit && imports.GasSupply>0 && held>=2500 && DryInput(1114);
                // With oil in heaps a closed row withholds graphite.
                if(!shut && !dry && !IceDeficit && held>=500 && !(Available(1114)>=6000 && DryInput(1109))) return false;
                valve=flows.Where(p=>p.Value.Key=="Crack" && f.transport.GetStationComponent(p.Key.id)==p.Key &&
                    CanSwitch(p.Key) && p.Key.storage.Any(s=>s.itemId==1114) && OilClosed(p.Key)!=shut).Select(p=>p.Key).FirstOrDefault();
                if(valve==null) return false;
                oilShut=shut; crackAt=0;
                return true;
            }
            private void TurnCrack()
            {
                if(f.transport.GetStationComponent(valve.id)!=valve) return;
                int i=Array.FindIndex(valve.storage,s=>s.itemId==1114);
                if(i<0 || PrivateSlot(valve,i)) return;
                f.transport.SetStationStorage(valve.id,i,1114,valve.storage[i].max,oilShut ? ELogisticStorage.None :
                    ELogisticStorage.Demand,ELogisticStorage.None,actor);
                FactoryStock.Changed(f);
                RememberSettings(valve);
                HoldValve();
                // A diagnostic immediately after Changed must not force a survey.
                Log("cracking oil id="+valve.id+" shut="+oilShut+(f.entityCursor>12000 && PlayerStock.SliceHome(f) ?
                    " inletOil="+valve.storage[i].count : " hydrogen="+Available(1120)));
            }
            // Reforming turns hydrogen and coal into oil. With the oil slots
            // full and the gas buyers dry it only burns both.
            private bool gasShut;
            private long reformAt;
            private static bool GasClosed(StationComponent h)
            {
                return h.storage.Any(s=>s.itemId==1120 && s.localLogic==ELogisticStorage.None);
            }
            private bool ReformDue()
            {
                if(GameMain.gameTick<reformAt) return false;
                reformAt=GameMain.gameTick+3600;
                long oil=Available(1114),gas=Available(1120);
                // In T64 the rows still burned gas and coal at 5,900 oil and
                // opened again with half of it left.
                // A dry coal net is a reason of its own: each row burns 120.
                bool dry=DryFor(1006,7200);
                bool shut=oil>=5000 && (gas<3000 || dry) || IceDeficit && gas<600;
                if(!shut && oil>=2500 && (oil>=6000 || gas<5000 || dry)) return false;
                valve=flows.Where(p=>p.Value.Key=="Recycle" && f.transport.GetStationComponent(p.Key.id)==p.Key &&
                    CanSwitch(p.Key) && p.Key.storage.Any(s=>s.itemId==1120) && GasClosed(p.Key)!=shut).Select(p=>p.Key).FirstOrDefault();
                if(valve==null) return false;
                gasShut=shut; reformAt=0;
                return true;
            }
            private void TurnReform()
            {
                if(f.transport.GetStationComponent(valve.id)!=valve) return;
                int i=Array.FindIndex(valve.storage,s=>s.itemId==1120);
                if(i<0 || PrivateSlot(valve,i)) return;
                f.transport.SetStationStorage(valve.id,i,1120,valve.storage[i].max,gasShut ? ELogisticStorage.None :
                    ELogisticStorage.Demand,ELogisticStorage.None,actor);
                FactoryStock.Changed(f);
                RememberSettings(valve);
                HoldValve();
                Log("reforming gas id="+valve.id+" shut="+gasShut+(f.entityCursor>12000 && PlayerStock.SliceHome(f) ?
                    " inletHydrogen="+valve.storage[i].count : " oil="+Available(1114)+" hydrogen="+Available(1120)));
            }
            // Three hundred drones lie at the depot while towers with all
            // of theirs under way wait for goods that fill the pads.
            private void StaffHungry()
            {
                if(!feeds.Contains(6005)) return;
                long spare=Available(Drone)-40-crews.Keys.Sum(h=>(long)Uncrewed(h));
                if(DryInput(1120) && imports.LandingStock>=1000)
                    foreach(var h in owned.Concat(new[]{hub}).Where(imports.GasDock))
                    {
                        int crew;
                        crews.TryGetValue(h,out crew);
                        if(!Standing(h) || h.idleDroneCount>0 || h.workDroneCount<crew || Held(h,1120)<500) continue;
                        int goal=Math.Min(90,Math.Min(LDB.items.Select(2104).prefabDesc.stationMaxDroneCount,h.workDroneCount+20));
                        if(goal<=crew) continue;
                        spare-=goal-crew; crews[h]=goal;
                        Log("more drones landing="+h.gid+" H="+Held(h,1120)+" busy="+h.workDroneCount+" crew="+goal);
                    }
                foreach(var p in flows)
                {
                    if(spare<10) return;
                    var h=p.Key; var line=p.Value;
                    int crew;
                    if(line.Missing<=0 || GameMain.gameTick-line.Since<7200 || h.idleDroneCount>0 || h.workDroneCount==0 ||
                        f.transport.GetStationComponent(h.id)!=h || !crews.TryGetValue(h,out crew) || crew>=40 ||
                        h.workDroneCount<crew || Available(line.Missing)<500) continue;
                    crews[h]=Math.Min(40,crew+10); spare-=10;
                    Log("more drones id="+h.id+" row="+line.Key+" waits="+line.Missing+" crew="+crews[h]);
                }
            }
            // The opening keeps some inlets at a hundred, so that the first
            // tubes and frames reach the silos. Later such a slot stands
            // empty while a hundred are under way for two minutes. In T64
            // that held the sails at three fifths of their rating.
            private long widenAt;
            private int widenItem;
            private bool WidenDue()
            {
                if(GameMain.gameTick<widenAt || !feeds.Contains(6005) || !installed.Contains("Silos") ||
                    !installed.Contains("Ejectors")) return false;
                widenAt=GameMain.gameTick+3600;
                foreach(var p in flows)
                {
                    if(f.transport.GetStationComponent(p.Key.id)!=p.Key || !LaunchCrew(p.Value.Key)) continue;
                    bool sail=p.Value.Out.Contains(1501);
                    foreach(var s in p.Key.storage)
                    {
                        if(s.itemId<=0 || s.max>200 || s.localLogic!=ELogisticStorage.Demand || !p.Value.In.Contains(s.itemId) ||
                            p.Value.Hunger.At(s.itemId)<.3 || !(sail && s.itemId==1123) && Available(s.itemId)<300) continue;
                        valve=p.Key; widenItem=s.itemId; widenAt=0;
                        return true;
                    }
                }
                return false;
            }
            private void WidenInlet()
            {
                if(f.transport.GetStationComponent(valve.id)!=valve) return;
                int i=Array.FindIndex(valve.storage,s=>s.itemId==widenItem && s.localLogic==ELogisticStorage.Demand);
                if(i<0 || PrivateSlot(valve,i)) return;
                int cap=Math.Max(400,3*valve.storage[i].max);
                f.transport.SetStationStorage(valve.id,i,widenItem,cap,ELogisticStorage.Demand,valve.storage[i].remoteLogic,actor);
                FactoryStock.Changed(f);
                RememberSettings(valve);
                Log("wide inlet id="+valve.id+" item="+widenItem+" max="+valve.storage[i].max+" held="+valve.storage[i].count);
            }
            // The game hands a scarce load to the first tower whose turn
            // comes after enough of it lies ready. Whoever starts at half a
            // drone's load goes before all that wait for a full one. In T69
            // the only diamond row saw no graphite for four hours beside
            // ten idle drones, and in T92 the rods found no alloy when the
            // acid ran short, which cost the plants and with them the grid.
            private const int FirstLoad=50;
            // What a new tower of the game starts with. Beside the towers of a
            // person who never changed it, a higher limit is served last.
            private const int EqualLoad=10;
            private long preferAt;
            private bool PreferDue()
            {
                bool grown=PlayerStock.Grown(f);
                if(GameMain.gameTick<preferAt || !Purple && !grown) return false;
                preferAt=GameMain.gameTick+3600;
                if(grown)
                {
                    foreach(var p in flows)
                    {
                        var h=p.Key;
                        if(h.deliveryDrones<=EqualLoad || f.transport.GetStationComponent(h.id)!=h ||
                            p.Value.Empty.Count==0 && !p.Value.Hunger.Values.Any(x=>x>=.3)) continue;
                        valve=h; preferAt=0;
                        return true;
                    }
                    return false;
                }
                bool five=feeds.Contains(6005),purple=five && Stored(6004)<=Stored(6005);
                foreach(var p in flows)
                {
                    var h=p.Key;
                    if(h.deliveryDrones<=FirstLoad || f.transport.GetStationComponent(h.id)!=h) continue;
                    // Quantum chips take a fifth of the processors and hold
                    // up Green, the rockets and the silos alike. Purple took
                    // every load before them while 5,000 cubes lay idle.
                    bool chips=p.Value.Out.Contains(1305);
                    bool rods=five && fusionRows.Count>0 && GameMain.history.dysonNodeLatitude>=15 &&
                        p.Value.Out.Any(i=>i==1802 || i==1107);
                    if(!chips && !rods && !(five && p.Value.Out.Any(i=>i==1501 || i==1112 || i==1209 || i==6003 || i==6005 ||
                        purple && (i==1402 || i==6004)) && p.Value.Hunger.Values.Any(x=>x>=.3))) continue;
                    valve=h; preferAt=0;
                    return true;
                }
                return false;
            }
            // The levels up to the last latitude take a known number of
            // cubes. With them in the towers a row only burns what the
            // rockets and sails wait for.
            private long CubesLeft(int cube,int steps=99)
            {
                var history=GameMain.history;
                double missing=FullSpherePlan.RequiredLatitude-history.dysonNodeLatitude;
                if(missing<=0) return 0;
                var topic=LDB.techs.Select(DysonForecast.StressTech);
                int n=topic==null || topic.Items==null ? -1 : Array.IndexOf(topic.Items,cube);
                int value=topic==null || topic.UnlockFunctions==null ? -1 : Array.IndexOf(topic.UnlockFunctions,26);
                if(n<0 || value<0 || topic.UnlockValues[value]<=0) return long.MaxValue/2;
                var state=history.TechState(topic.ID);
                int level=Math.Max(topic.Level,state.curLevel),levels=(int)Math.Ceiling(missing/topic.UnlockValues[value]);
                long hashes=DysonForecast.HashesRemaining(topic,state);
                for(int k=1;k<levels && k<steps && level+k<=topic.MaxLevel;k++) hashes+=topic.GetHashNeeded(level+k);
                long cubes=hashes*topic.ItemPoints[n]/3600;
                // Another topic under way takes its share of the same heap.
                var other=steps<99 || history.currentTech==topic.ID ? null : LDB.techs.Select(history.currentTech);
                int j=other==null || other.Items==null ? -1 : Array.IndexOf(other.Items,cube);
                return j<0 ? cubes : cubes+DysonForecast.HashesRemaining(other,history.TechState(other.ID))*other.ItemPoints[j]/3600;
            }
            private long cubeAt;
            private bool cubeShut;
            private bool CubeDue()
            {
                if(GameMain.gameTick<cubeAt || !LaunchWanted) return false;
                cubeAt=GameMain.gameTick+7200;
                foreach(var p in flows.Where(x=>x.Value.Out.Length==1 && x.Value.Out[0]>=6001 && x.Value.Out[0]<=6005)
                    .OrderByDescending(x=>x.Value.Out[0]))
                {
                    if(f.transport.GetStationComponent(p.Key.id)!=p.Key) continue;
                    int cube=p.Value.Out[0];
                    bool closed=p.Key.storage.Any(s=>p.Value.In.Contains(s.itemId) && s.localLogic==ELogisticStorage.None);
                    long left=CubesLeft(cube);
                    bool shut=feeds.Contains(6005) && (left==0 || Stored(cube)>=left+(closed ? 100 : 600));
                    // Green sets the pace of the levels. Another cube far
                    // ahead of it only takes what the launch chain waits for.
                    if(!shut && cube<6005) shut=Stored(cube)>=Stored(6005)+(closed ? 1000 : 2500) &&
                        (closed || p.Value.In.Any(DryInput));
                    if(!shut && cube==6005 && installed.Contains("Rocket") && RocketsDue()>0)
                    {
                        long lead=Stored(6005)-Enumerable.Range(6001,4).Min(i=>Stored(i));
                        shut=lead>(closed ? 750 : 1500);
                        if(shut!=closed) Log("green lead="+lead+" shut="+shut);
                    }
                    if(shut==closed || !CanSwitch(p.Key)) continue;
                    valve=p.Key; cubeShut=shut; cubeAt=0;
                    return true;
                }
                return false;
            }
            private void TurnCube()
            {
                Flow line;
                if(f.transport.GetStationComponent(valve.id)!=valve || !flows.TryGetValue(valve,out line)) return;
                var from=cubeShut ? ELogisticStorage.Demand : ELogisticStorage.None;
                for(int i=0;i<valve.storage.Length;i++)
                {
                    var s=valve.storage[i];
                    if(!line.In.Contains(s.itemId) || s.localLogic!=from || PrivateSlot(valve,i)) continue;
                    f.transport.SetStationStorage(valve.id,i,s.itemId,s.max,cubeShut ? ELogisticStorage.None : ELogisticStorage.Demand,
                        ELogisticStorage.None,actor);
                }
                FactoryStock.Changed(f);
                RememberSettings(valve);
                HoldValve();
                Log("cube row id="+valve.id+" item="+line.Out[0]+" shut="+cubeShut+" held="+Stored(line.Out[0])+" left="+CubesLeft(line.Out[0]));
            }
            // A shut red cube row has a disabled graphite demand slot.
            // It must reopen as demand through TurnCube, never as supply.
            private bool GraphiteBuyer(StationComponent h)
            {
                Flow line;
                return flows.TryGetValue(h,out line) && line.In.Contains(1109);
            }
            private bool ValveDue()
            {
                if(GameMain.gameTick<valveAt) return false;
                var rows=Crackers();
                if(rows.Length==0) return false;
                int mean=rows.Sum(h=>Held(h,1109))/rows.Length;
                valveShut=mean>=GraphiteHigh || CrackChoked();
                if(!valveShut && mean>GraphiteLow) return false;
                valve=owned.FirstOrDefault(h=>h!=hub && CanSwitch(h) && !rows.Contains(h) && f.transport.GetStationComponent(h.id)==h && !GraphiteBuyer(h) &&
                    h.storage.Any(s=>s.itemId==1109 && s.max>0 &&
                        s.localLogic==(valveShut ? ELogisticStorage.Supply : ELogisticStorage.None)));
                if(valve!=null) return true;
                valveAt=GameMain.gameTick+3600;
                return false;
            }
            private void TurnValve()
            {
                valveAt=GameMain.gameTick+(valveShut ? 0 : 3600);
                if(f.transport.GetStationComponent(valve.id)!=valve || GraphiteBuyer(valve)) return;
                for(int i=0;i<valve.storage.Length;i++)
                {
                    var s=valve.storage[i];
                    if(s.itemId!=1109 || s.localLogic==ELogisticStorage.Demand || PrivateSlot(valve,i)) continue;
                    f.transport.SetStationStorage(valve.id,i,1109,s.max,valveShut ? ELogisticStorage.None : ELogisticStorage.Supply,
                        ELogisticStorage.None,actor);
                }
                RememberSettings(valve);
                HoldValve();
                Log("graphite valve id="+valve.id+" shut="+valveShut+" cracked="+Crackers().Sum(h=>Held(h,1109))+
                    " rows="+Crackers().Length);
            }
            private long nextGridTrace;
            private IEnumerator<int> planning;
            private Func<bool> validPlan;
            private bool Plan()
            {
                pricing=new StockQuote();
                try { return QuoteOrder(); }
                finally { pricing=null; }
            }
            private bool QuoteOrder()
            {
                var steps=planning;
                planning=null;
                long guardAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if(steps==null)
                {
                    bool grown=PlayerStock.SliceHome(f);
                    if(grown)
                    {
                        long began=GameMain.gameTick;
                        var check=NeedGuard();
                        // A very large grid takes longer to count.
                        var grid=f.powerSystem;
                        long limit=180+(grid==null ? 0 : grid.genCursor/128+grid.consumerCursor/256);
                        validPlan=()=>GameMain.gameTick>=began && GameMain.gameTick-began<limit &&
                            check() && PlayerStock.Grown(f);
                    }
                    steps=OrderSteps(grown).GetEnumerator();
                }
                try
                {
                    if(validPlan!=null && !validPlan())
                    {
                        next=GameMain.gameTick+60;
                        Log("plan changed, retry="+next);
                        return false;
                    }
                    TraceDetail("plan.guard",guardAt);
                    if(!steps.MoveNext()) return false;
                    if(steps.Current!=0) return true;
                    planning=steps;
                    next=GameMain.gameTick+1;
                    return true;
                }
                finally
                {
                    if(planning==null) { validPlan=null; steps.Dispose(); }
                }
            }
            private IEnumerable<int> OrderSteps(bool sliced)
            {
                onHub=false;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                CheckExports();
                TraceStep("plan.exports",began);
                if(sliced) yield return 0;
                began=System.Diagnostics.Stopwatch.GetTimestamp();
                bool review=!askedPower && warming==null && !watchOrder &&
                    (SwitchAllowed("ProcessorReserve") && ReviewProcessors() || ReviewInlets());
                if(!review && warming!=null && !PlayerStock.Grown(f)) { warming=null; warmingIds=null; }
                bool skip=!review && (ShellCovered() && !askedPower && warming==null || !PlayerStock.Measured(f));
                TraceStep("plan.review",began);
                if(review) { yield return 1; yield break; }
                if(skip) yield break;
                if(sliced)
                {
                    yield return 0;
                    if(GameMain.gameTick>=marginAt || powerMain==0 ||
                        askedPower && resumedTicket>0 && resumedTicket==PowerTicket && AnchorGrid(resumedAnchor,resumedAt)!=powerMain)
                    {
                        bool ready=false;
                        int main=0;
                        long spare=0,generation=0,solar=0,demand=0,fuel=0;
                        int slices=1;
                        foreach(int step in SurfacePower.ReserveSteps(f,(id,value)=>{
                            main=id; spare=value; ready=true;
                        },(stage,at)=>{
                            long cost=System.Diagnostics.Stopwatch.GetTimestamp()-at;
                            if(stage=="plan.grid.consumers") demand+=cost;
                            else if(stage=="plan.grid.solar") solar+=cost;
                            else if(stage=="plan.grid.fuel") fuel+=cost;
                            else generation+=cost;
                            TraceStep(stage,at);
                        })) { slices++; yield return step; }
                        if(!ready && ++brokenQuotes<3)
                        {
                            next=GameMain.gameTick+30;
                            Log("plan grid changed, retry="+next);
                            yield break;
                        }
                        if(!ready)
                        {
                            Log("plan grid at once, broken="+brokenQuotes);
                            marginAt=0;
                            spare=LaunchMargin(GameMain.gameTick); main=powerMain;
                        }
                        brokenQuotes=0;
                        powerMain=main; margin=spare; marginAt=GameMain.gameTick+300;
                        if(GameMain.gameTick>=nextGridTrace)
                        {
                            nextGridTrace=GameMain.gameTick+36000;
                            long hz=System.Diagnostics.Stopwatch.Frequency;
                            Log("grid quote slices="+slices+" generatorsUs="+generation*1000000/hz+
                                " fuelUs="+fuel*1000000/hz+" solarUs="+solar*1000000/hz+
                                " consumersUs="+demand*1000000/hz+" main="+main);
                        }
                    }
                }
                began=System.Diagnostics.Stopwatch.GetTimestamp();
                drySlots.Clear();
                wantedSlots.Clear();
                foreach(var h in owned)
                    if(h!=null && h.storage!=null)
                        foreach(var s in h.storage)
                            if(s.localLogic==ELogisticStorage.Demand)
                            {
                                wantedSlots.Add(s.itemId);
                                if(h!=heater && s.count*5<s.max && ExternalBuyer(h,s.itemId)) drySlots.Add(s.itemId);
                            }
                TraceStep("plan.slots",began);
                began=System.Diagnostics.Stopwatch.GetTimestamp();
                long priorMargin=marginAt;
                choosing=true;
                bool ordered;
                try { ordered=PlanOrder(); }
                finally
                {
                    choosing=false;
                    TraceStep(marginAt>priorMargin ? "plan.order.grid" : "plan.order",began);
                }
                if(ordered) yield return 1;
            }
            // The watchdog follows physical shortages, not the capacity
            // estimate. Never add buyers behind a dry or closed input.
            private Block WaitingInput(int item,HashSet<int> seen,string path)
            {
                if(seen.Count>=24 || !seen.Add(item)) return null;
                var rows=RowsOf(item);
                var missing=rows.Where(r=>r.Full==0 && r.Missing>0).Select(r=>r.Missing)
                    .Concat(flows.Where(p=>p.Value.Full==0 && rows.Contains(p.Value) && Standing(p.Key))
                        .SelectMany(p=>p.Key.storage.Where(s=>p.Value.In.Contains(s.itemId) && s.count*5<s.max &&
                            (s.localLogic==ELogisticStorage.Demand || item==1503 && s.itemId==1802))
                        .Select(s=>s.itemId))).Distinct().ToArray();
                foreach(int id in missing)
                {
                    var child=WaitingInput(id,seen,path+">"+id);
                    if(child!=null) return child;
                }
                if(item==1503 || missing.Length!=0 || rows.Any(r=>r.Full==item) ||
                    item==1003 || item==1004 || item==1105 || item==1106 || item==1802 && !RodRoom()) return null;
                Block order;
                if(item==1120)
                {
                    if(imports.LandingStock>=2000 || !DryCrack || CrackChoked() || Available(1120)<10) return null;
                    order=Schedule.First(x=>x.Key=="Crack");
                }
                else if(item<=1007) order=new Block(item){Key="Ore"+item};
                else if(!suppliers.TryGetValue(item,out order)) return null;
                if(!OrderAllowed(order.Key) || order.Supply==null &&
                    (order.East<=0 || !GameMain.history.RecipeUnlocked(order.East) ||
                     order.West>0 && !GameMain.history.RecipeUnlocked(order.West))) return null;
                if(GameMain.gameTick-lastRow>=108000) CompanionNews.Tell("launch.stuck",item);
                Log("launch rescue path="+path+" order="+order.Key+" held="+Available(item)+" supply="+Supply(item));
                return order;
            }
            // A nameplate does not tell us whether a single rod left an assembler.
            // Sample only the paid machines behind the rod towers.
            private long rodQuiet,rodCycles,noLink;
            private int fuelItem;
            private string fuelRow;
            private readonly Dictionary<int,int> coldStarts=new Dictionary<int,int>(),linkFailures=new Dictionary<int,int>();
            private static int LinkCount(Dictionary<int,int> counts,int item)
            {
                int n;
                return counts.TryGetValue(item,out n) ? n : 0;
            }
            private void SampleRods(long now)
            {
                if(f==null || f.entityPool==null || f.factorySystem==null || f.factorySystem.assemblerPool==null) return;
                long cycles=0;
                bool waiting=false;
                var pool=f.factorySystem.assemblerPool;
                foreach(var p in flows)
                {
                    if(p.Value.Key!="Rod" || !Standing(p.Key)) continue;
                    List<int> ids;
                    if(!hardware.TryGetValue(p.Key.id,out ids)) continue;
                    bool dry=false;
                    foreach(int id in ids)
                    {
                        if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length) continue;
                        int k=f.entityPool[id].assemblerId;
                        if(k<=0 || k>=pool.Length || pool[k].id!=k || pool[k].entityId!=id || pool[k].recipeId!=41 || !Marked(id)) continue;
                        cycles+=(long)pool[k].cycleCount+pool[k].extraCycleCount;
                        if(!pool[k].replicating && pool[k].produced!=null && pool[k].produced.Length>0 &&
                            pool[k].produced[0]==0) dry=true;
                    }
                    if(dry && WaitingFor(p.Key,p.Value,1802).Any()) waiting=true;
                }
                if(!waiting || cycles!=rodCycles || rodQuiet==0 || rodQuiet>now) rodQuiet=waiting ? now : 0;
                if(rodQuiet>0 && now-rodQuiet==36000) Log("rod idle ticks=36000 cycles="+cycles+" waiting for input");
                rodCycles=cycles;
                if(coldStarts.Count>0 && !ColdFusion()) coldStarts.Clear();
                if(linkFailures.Count>0 && rodQuiet==0 && LocalSupply(1802)>0 && !ColdFusion()) linkFailures.Clear();
            }
            // Follow only the actual external ports of a standing row. A full
            // outlet, a private slot and cargo already in flight are not shortages.
            private IEnumerable<int> WaitingFor(StationComponent h,Flow flow,int item)
            {
                if(h.storage==null || h.storage.Any(s=>s.itemId==item && s.max>0 && s.count>=s.max)) yield break;
                RecipeProto recipe;
                formulas.TryGetValue(item,out recipe);
                if(item==1802) recipe=LDB.recipes.Select(41);
                foreach(var s in h.storage)
                {
                    if(s.localLogic!=ELogisticStorage.Demand || !flow.In.Contains(s.itemId) ||
                        s.localOrder>0 || PrivateItem(h,s.itemId)) continue;
                    int i=recipe==null ? -1 : Array.IndexOf(recipe.Items,s.itemId);
                    if(s.count<(i<0 ? 1 : recipe.ItemCounts[i])) yield return s.itemId;
                }
            }
            private static int[] LostProducts(BlockRecord loss)
            {
                var products=loss.Get("products");
                return products==null ? new[]{loss.I[1]} : products.I;
            }
            private bool StillGiven(BlockRecord loss,int item)
            {
                var given=loss.Get("given");
                if(given==null || given.I.Length==0 || !LostProducts(loss).Contains(item)) return false;
                int id=given.I[0];
                if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length || f.entityPool[id].id!=id) return false;
                int s=f.entityPool[id].stationId;
                var h=s<=0 || s>=f.transport.stationCursor || s>=f.transport.stationPool.Length ? null : f.transport.stationPool[s];
                if(h==null || h.id!=s || h.entityId!=id || h.storage==null) return false;
                var offers=h.storage.Where(x=>x.itemId==item && x.localLogic==ELogisticStorage.Supply).ToArray();
                if(offers.Length==0) return false;
                if(offers.Any(x=>x.count>0)) loss.T[0]=GameMain.gameTick;
                return GameMain.gameTick-loss.T[0]<36000;
            }
            private bool SuppliedLink(int item,int buyer=0)
            {
                if(losses.Any(x=>StillGiven(x,item))) return true;
                if(Delivery(item)>0 || tappedRate.At(item)>0 && !DryFor(item,7200)) return true;
                RecipeProto recipe;
                formulas.TryGetValue(buyer,out recipe);
                int i=recipe==null ? -1 : Array.IndexOf(recipe.Items,item);
                return LocalSupply(item)>=(i<0 ? 1 : recipe.ItemCounts[i]);
            }
            private Block LinkSpec(int item,BlockRecord loss)
            {
                Block spec;
                string key=loss==null ? null : loss.S[0];
                if(key!=null && key.StartsWith("Ore",StringComparison.Ordinal)) return new Block(item){Key=key};
                if((item==1105 || item==1106) && (key==null || key.StartsWith("Smelt",StringComparison.Ordinal)))
                {
                    if(key==null) key=imports.FreeSmelter();
                    int recipeId=item==1105 ? 59 : 65;
                    return key==null || !GameMain.history.RecipeUnlocked(recipeId) ? null : new Block(key,recipeId,2);
                }
                if(key!=null) spec=Schedule.Concat(LaunchSchedule).Concat(LaunchCopies).FirstOrDefault(b=>b.Key==key);
                else if(item==1120) spec=Schedule.First(b=>b.Key=="Refine");
                else if(item<=1007 && item!=1003 && item!=1004) return new Block(item){Key="Ore"+item};
                else suppliers.TryGetValue(item,out spec);
                if(spec==null || PadRecipe(spec.East)) return null;
                if(spec.Key=="Graphene" && IcePlants()>0) return new Block("Graphene",32,spec.Count);
                if(spec.Supply!=null) return new Block(item){Key=spec.Key};
                if(spec.East<0)
                {
                    RecipeProto recipe;
                    if(!formulas.TryGetValue(item,out recipe)) return null;
                    spec=new Block(spec.Key,recipe.ID,spec.Count);
                }
                return spec.East>0 && GameMain.history.RecipeUnlocked(spec.East) &&
                    (spec.West==0 || GameMain.history.RecipeUnlocked(spec.West)) ? spec : null;
            }
            // Only fuel may follow an unrecorded gap. For an absent row use
            // the external recipe inputs, never the intermediate of a cascade.
            private Block FindLink(int item,bool fuel,HashSet<int> seen,out int product)
            {
                product=item;
                if(item<=0 || seen.Count>=24 || !seen.Add(item)) return null;
                var rows=flows.Where(p=>p.Value.Out.Contains(item) && Standing(p.Key)).ToArray();
                if(rows.Length>0)
                {
                    if(!fuel) return null;
                    var dry=rows.SelectMany(p=>WaitingFor(p.Key,p.Value,item)).Distinct().ToArray();
                    foreach(int id in dry)
                    {
                        if(SuppliedLink(id,item)) continue;
                        var child=FindLink(id,true,seen,out product);
                        if(child!=null) return child;
                    }
                    // Never add a second buyer behind a dry input.
                    if(item==1802 || dry.Length!=0 || rows.Length>=2 || !DryFor(item,36000) ||
                        GameMain.gameTick-rows[0].Value.Online<36000) return null;
                }
                var loss=losses.LastOrDefault(x=>x.I[1]==item || x.Get("products")!=null && x.Get("products").I.Contains(item));
                if(loss==null && !fuel || seen.Count==1 && SuppliedLink(item) || rows.Length!=0 && loss!=null) return null;
                var spec=LinkSpec(item,loss);
                if(spec==null || !LinkOpen(spec.Key) || rows.Length==0 && installed.Contains(spec.Key) ||
                    spec.Supply!=null && feeds.Contains(item) && !spec.Key.StartsWith("Ore",StringComparison.Ordinal)) return null;
                bool ready=true;
                foreach(int id in Buyers(spec).Keys)
                {
                    if(id==item || Fed(id) || SuppliedLink(id,item) || id==1120 && Gas>0 ||
                        (id==1003 || id==1004) && imports.Landed(id)>0) continue;
                    ready=false;
                    var child=FindLink(id,fuel,seen,out product);
                    if(child!=null) return child;
                }
                product=item;
                return ready ? spec : null;
            }
            private int LinkUsers(int item)
            {
                int users=flows.Count(p=>p.Value.In.Contains(item) && Standing(p.Key) && !PrivateItem(p.Key,item));
                if(users==0) users=owned.Count(h=>Standing(h) && !PrivateItem(h,item) &&
                    h.storage.Any(s=>s.itemId==item && s.localLogic==ELogisticStorage.Demand));
                if(users==0 && item==1802) users=fusionRows.Count(Standing);
                if(users==0 && LaunchWanted && launchDuty.At(item)>0) users=1;
                return users;
            }
            private bool LinkOpen(string key)
            {
                var loss=losses.LastOrDefault(x=>x.S[0]==key);
                return (loss==null || GameMain.gameTick-loss.T[0]>=(loss.I[0]>=2 ? 216000 : 7200)) && !LostRow(key);
            }
            private bool OrderLink(Block spec,int item,bool cold)
            {
                if(!LinkOpen(spec.Key) || !OrderAllowed(spec.Key)) return false;
                var loss=losses.LastOrDefault(x=>x.S[0]==spec.Key && LostProducts(x).Contains(item));
                int users=LinkUsers(item);
                if(!StartSpec(spec,null)) return false;
                Log("lost link item="+item+" row="+spec.Key+" users="+users+" lostAt="+(loss==null ? 0 : loss.T[0]));
                if(cold) Log("cold start row="+spec.Key+" item="+item+" ratio="+GridRatio(powerMain)+" marginMW="+margin*.00006);
                if(loss!=null && loss.Get("given")==null && GameMain.localPlanet!=null && GameMain.localPlanet==f.planet &&
                    !installed.Contains(spec.Key)) CompanionNews.Tell("link.lost",item);
                return true;
            }
            private bool PlanLinks(bool grown)
            {
                fuelItem=0; fuelRow=null;
                bool cold=ColdFusion();
                if(!cold) coldStarts.Clear();
                if(cold) LaunchMargin(GameMain.gameTick);
                bool warning=rodQuiet>0 && GameMain.gameTick-rodQuiet>=36000;
                if(fusionRows.Count>0 && (cold || warning || !grown && losses.Count>0 && LocalSupply(1802)==0))
                {
                    Catalogue();
                    int id;
                    var spec=FindLink(1802,true,new HashSet<int>(),out id);
                    if(spec!=null && (cold || warning || losses.Any(x=>x.S[0]==spec.Key && LostProducts(x).Contains(id))) &&
                        (!cold || ColdFusion(true) && LocalSupply(1802)==0))
                    {
                        fuelRow=spec.Key; fuelItem=id;
                        bool ordered=(!cold || ColdStart(fuelRow,powerMain)) && OrderLink(spec,id,cold);
                        if(ordered && cold && GameMain.gameTick-lastFusion>7200) CompanionNews.Tell("power.cold",id);
                        if(ordered) { noLink=0; return true; }
                    }
                }
                // A link that is named but cannot be started repairs nothing. The clock
                // runs until an order is really placed.
                noLink=!cold || grown ? 0 : noLink==0 ? GameMain.gameTick : noLink;
                if(grown || losses.Count==0 || cold && GridRatio(powerMain)<.2) return false;
                Catalogue();
                foreach(int item in losses.Where(x=>!installed.Contains(x.S[0])).SelectMany(LostProducts).Distinct().ToArray())
                {
                    if(item<=0 || LinkUsers(item)==0) continue;
                    int id;
                    var spec=FindLink(item,false,new HashSet<int>(),out id);
                    if(spec!=null && spec.Key!=fuelRow && OrderLink(spec,id,false)) return true;
                }
                return false;
            }
            private bool PlanOrder()
            {
                long reviewAt=System.Diagnostics.Stopwatch.GetTimestamp();
                bool grown=PlayerStock.Grown(f);
                if(grown)
                {
                    CountBuyers();
                    foreach(int id in emptyUntil.Keys.ToArray())
                        if(emptyUntil[id]>=-GameMain.gameTick && emptyUntil[id]<=GameMain.gameTick) OpenSource(id,"timeout");
                }
                TraceDetail("plan.order.buyers",reviewAt);
                reviewAt=System.Diagnostics.Stopwatch.GetTimestamp();
                bool recovering=imports.Recover();
                TraceDetail("plan.order.recover",reviewAt);
                if(recovering) return true;
                reviewAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if(grown && askedPower && resumedTicket==PowerTicket && resumedTicket>0)
                {
                    LaunchMargin(GameMain.gameTick);
                    // Merging networks can renumber the same anchor. Without it, use the main grid.
                    int grid=AnchorGrid(resumedAnchor,resumedAt);
                    if(grid>0 && grid!=powerMain) { Log("power request grid changed"); askedPower=false; PowerResult=-1; }
                    resumedTicket=0;
                }
                if(PlanLinks(grown)) return true;
                bool powerOrder=grown && PowerOrder();
                TraceDetail("plan.order.power",reviewAt);
                if(powerOrder) return true;
                if(grown && ReliefWind()) return true;
                if(grown && ShellCovered()) return false;
                if(grown && SwitchAllowed("Prefer") && PreferDue())
                {
                    name="Prefer"; start=GameMain.gameTick; phase="limit"; return true;
                }
                reviewAt=System.Diagnostics.Stopwatch.GetTimestamp();
                bool shortage=grown && imports.PlanShortages();
                TraceDetail("plan.order.shortages",reviewAt);
                if(shortage) return true;
                if(returnManifest) return false;
                if(watchOrder && feeds.Contains(6005) && !ColdRelief())
                {
                    watchOrder=false;
                    Catalogue();
                    var rescue=WaitingInput(1503,new HashSet<int>(),"1503");
                    if(rescue!=null) return StartSpec(rescue,null);
                    Log("launch rescue no open input rows="+flows.Count+" hungry="+hungry.Count);
                }
                if(!grown && PlanFusion()) return true;
                if(!grown && ReliefWind()) return true;
                if(!grown && windAgain && !WindSpent && (!ColdFusion() || WindRelief()) && !FuelFirst(powerMain,margin) &&
                    powerNeed.Count>0 && OrderAllowed("Wind"))
                {
                    windAgain=false;
                    name="Wind"; start=GameMain.gameTick; failures=0;
                    var power=QuotedGrid();
                    Log("wind retry nodes="+(f.powerSystem.nodeCursor-windNodes)+" age="+(start-windFailed));
                    return QueryWind(power,power.BlockGrid(),new BuildPreview[0],f.entityPool[hub.entityId].pos,"wind retry",true);
                }
                long since;
                if(grown && CrackRoom && PowerRow("Crack",58,4)) return true;
                if(grown && IceHydrogen()) return true;
                if(!grown && DryCrack && GameMain.history.RecipeUnlocked(58) && Available(1120)>=10 &&
                    OrderAllowed("Crack") && !hungry.ContainsKey("Crack") && !CrackChoked() &&
                    (!addedAt.TryGetValue(1120,out since) || GameMain.gameTick-since>=36000) &&
                    !flows.Any(p=>p.Value.Key=="Crack" && OilClosed(p.Key)) && CrackRoom)
                {
                    Log("dry cracking oil="+Available(1114)+" landing="+imports.LandingStock+" H="+RunningGas+
                        " blocked="+blockedRates.At(1120)+" collectors="+imports.Collectors);
                    return PowerRow("Crack",58,4);
                }
                if(PlayerStock.Grown(f))
                {
                    // The walk below answers every time in a grown home. The parts of
                    // the silos and a complete silo kit therefore come before it.
                    if(PlanSilos() || PlanGuns()) return true;
                    if(stalledAt==0 || GameMain.gameTick-stalledAt<36000) return WalkNeeds();
                    stalledAt=0;
                    Decision(0,"fallback","wait","ten minutes");
                }
                if(!PausedJob("공동 자재") && SharedParcel()) return true;
                if(!PausedJob("Ships") && FleetDue())
                {
                    name="Ships"; start=GameMain.gameTick;
                    attempts.TryGetValue(name,out failures);
                    int lot=FleetLot;
                    fleetTarget=Fleet+lot;
                    imports.PrepareFleet(fleetTarget);
                    return true;
                }
                var metal=grown ? null : MissingMetal();
                if(metal!=null) return StartSpec(metal,null);
                if(lean!=null && Fleet>=10 && !PausedJob("Drone stock"))
                {
                    name="Drone stock"; start=GameMain.gameTick; phase="limit"; return true;
                }
                // Alloy means ships, and ships feed everything after them.
                var alloy=kits!=null && FleetGoal==0 ? Schedule.First(b=>b.Key=="Alloy") : null;
                if(alloy!=null && !Choose(alloy)) alloy=null;
                var windKits=kits==null || installed.Contains("WindKits") ? null :
                    Schedule.FirstOrDefault(b=>b.Key=="WindKits" && Choose(b));
                var bank=colliderBank==null && installed.Contains("Frame") && installed.Contains("Ring") &&
                    OrderAllowed("ColliderBank") ? new Block("ColliderBank",0,0) : null;
                var spray=SpraySupply();
                var oil=StudyOil();
                var graphite=oil==null ? GraphiteDue() : null;
                var chips=GearDue() ?? TowersDue() ?? ChipsDue();
                var priority=windKits ?? bank ?? chips ?? spray;
                quantumJob=null;
                var chain=priority==null ? QuantumOrder() : null;
                priority=priority ?? chain ?? IronFirst() ?? oil ?? graphite ?? StudySupply() ?? DeuteriumDue() ?? NextMatrix();
                if((graphite==null && chips==null || imports.FlightDue) && imports.Plan()) return true;
                if(returnManifest) return false;
                if(priority==null && !PausedJob("Crew") && CrewDue()) return true;
                if(priority==null && alloy==null && !PausedJob("Tap"))
                    return TryTaps(null,()=>PlanAfterTaps(alloy,windKits,priority,chain));
                return PlanAfterTaps(alloy,windKits,priority,chain);
            }
            private bool Possible(Block b)
            {
                if(b==null || !OrderAllowed(b.Key) || b.Key=="Rod" && RodStocked() || SharedProduct(b)) return false;
                if(b.Supply!=null)
                {
                    bool raw=b.Key=="Pad1006" || b.Key=="Well" || b.Key=="Pad1007" || b.Key.StartsWith("Ore",StringComparison.Ordinal);
                    return !b.Supply.Any(id=>Settling(id)>GameMain.gameTick || raw && emptyUntil.ContainsKey(id)) &&
                        b.Supply.Any(id=>!Covered(id) && (raw || b.Key=="GraphitePad" || !feeds.Contains(id)));
                }
                if(b.Key=="Crack" && !CrackRoom) return false;
                if(b.Key=="Graphene")
                {
                    int plants=IcePlants();
                    if(plants>0) b=new Block(b.Key,32,Math.Min(plants,b.Count));
                    else if(b.East==32) return false;
                }
                return b.East<=0 || PadRecipe(b.East) || RowReady(b);
            }
            private bool PlanAfterTaps(Block alloy,Block windKits,Block priority,Block chain)
            {
                var options=Schedule.Where(Choose).ToList();
                // Five colours run: the rockets decide the finish now. Their
                // rows open before the study grows beyond its duty.
                if(Purple && LaunchStock() && feeds.Contains(6005))
                    foreach(var b in LaunchOrders())
                    {
                        if(LaunchCopies.Contains(b))
                        {
                            var product=LDB.recipes.Select(b.Cascade ? b.West : b.East);
                            if(product==null || product.Results.Any(halted.ContainsKey)) continue;
                        }
                        options.Add(b);
                    }
                if(chain!=null)
                {
                    // The first available launch kits keep their place even
                    // inside FirstLaunch's normal two-minute interval.
                    priority=options.FirstOrDefault(b=>!installed.Contains(b.Key) &&
                        (PadRecipe(b.East) || b.Key=="Rod" || b.Key=="Component" || b.Key=="Rocket" ||
                         b.Key=="Sail" || b.Key=="Spray" || b.Key=="SprayBase")) ?? chain;
                }
                if(priority==null && installed.Contains("Rocket") && !PausedJob("Spray survey") && PlanSpray()) return true;
                if(!options.Any(b=>b.East==2312) && !PausedJob("SiloStock") &&
                    !PowerBlocked(installed.Contains("Silos") ? "Silos2" : "Silos") && SiloLot()) return true;
                if(heater!=null && f.transport.GetStationComponent(heater.id)!=heater) heater=null;
                if(heater!=null && !trimmed && (feeds.Contains(1126) || feeds.Contains(1121)) && SwitchAllowed("Heat reserve"))
                {
                    name="Heat reserve"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Valve") && ValveDue())
                {
                    name="Valve"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Crack valve") && CrackDue())
                {
                    name="Crack valve"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Reform valve") && ReformDue())
                {
                    name="Reform valve"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Wide inlet") && WidenDue())
                {
                    name="Wide inlet"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Prefer") && PreferDue())
                {
                    name="Prefer"; start=GameMain.gameTick; phase="limit"; return true;
                }
                if(SwitchAllowed("Cube valve") && CubeDue())
                {
                    name="Cube valve"; start=GameMain.gameTick; phase="limit"; return true;
                }
                // Commission the first chain and the construction supply
                // before repeating a slow row for a downstream shortage.
                int priorAdvances=advances;
                var spec=priority ?? FirstLaunch(options) ?? CasimirDue() ?? LaunchChoke() ?? options.FirstOrDefault(b=>b.Key=="Red" || b.Key=="Reform" || b.Key=="Heat") ??
                    (kits==null ? options.FirstOrDefault(b=>b.Key=="Kits" || b.Key=="Chips" ||
                        b.Key=="Turbine" || b.Key=="Steel" || b.Key=="Acid" || b.Key=="Graphene" ||
                        b.Key=="Container" || b.Key=="Refine" || b.Key=="Pad1007") : null);
                if(!HasReader) spec=windKits ?? alloy ?? priority ?? OilRow(options.FirstOrDefault()) ?? options.FirstOrDefault();
                else if(spec==null)
                {
                    var nextRow=options.FirstOrDefault();
                    // Interleave the opening of new tiers with upstream
                    // capacity. Consecutive shortfalls need no global timer.
                    bool advance=nextRow!=null && !LaunchSchedule.Contains(nextRow) &&
                        !LaunchCopies.Contains(nextRow) && !feeds.Contains(6005);
                    if(advance && (++advances%3)!=0) spec=nextRow;
                    else
                    {
                        // Five colours first, then the launch chain, then
                        // the larger raw supply that rockets and sails need.
                        spec=Scale(advance,studyNeed);
                        if(spec==null && !advance)
                            spec=feeds.Contains(6005) && LaunchWanted ? LaunchScale() : null;
                        spec=spec ?? nextRow;
                    }
                }
                if(Balancing)
                {
                    var prior=pricing; pricing=prior ?? new StockQuote();
                    try
                    {
                        if(spec!=null && !Possible(spec))
                        {
                            string refused=spec.Key;
                            spec=options.FirstOrDefault(Possible);
                            Log("fallback skip="+refused+" next="+(spec==null ? "none" : spec.Key));
                        }
                    }
                    finally { pricing=prior; }
                }
                else if(spec!=null && (SharedProduct(spec) || spec.Supply!=null && spec.Supply.All(Covered) ||
                    feeds.Contains(6005) && !OrderAllowed(spec.Key) || LostRow(spec.Key)))
                    spec=options.FirstOrDefault(b=>!HeldRow(b.Key) && !SharedProduct(b) && (b.Supply==null || !b.Supply.All(Covered)));
                if(spec==null || HeldRow(spec.Key)) return false;
                if(PlayerStock.HasEnds(f))
                {
                    asking.Clear();
                    var needs=new Rates();
                    if(spec.Supply!=null) foreach(int id in spec.Supply) needs[id]=EndTarget(id);
                    else if(spec.East>0 && !PadRecipe(spec.East))
                    {
                        var product=LDB.recipes.Select(spec.Cascade ? spec.West : spec.East);
                        if(product!=null) foreach(int id in product.Results) needs[id]=EndTarget(id);
                        foreach(var p in Buyers(spec)) needs[p.Key]=p.Value;
                    }
                    RequestEnds(needs,0);
                    if(requested.Count>0)
                    {
                        var ends=new List<PlayerStock.End>();
                        name="Need"; start=GameMain.gameTick;
                        PlaceLater(SelectEnds(ends,false),()=>{
                            name=null;
                            if(AwaitEnds()) { next=GameMain.gameTick+60; return; }
                            if(ends.Count==0) { OrderBlock(spec,chain); return; }
                            Decision(ends[0].Item,spec.Key,"end",ends[0].Entity.ToString());
                            ChooseTap(new TapQuote{Ends=ends.ToArray()},false);
                        });
                        if(advances!=priorAdvances) ((PlacementCursor)windPlan).PriorAdvances=priorAdvances;
                        return true;
                    }
                }
                return OrderBlock(spec,chain);
            }
            private bool OrderBlock(Block spec,Block chain)
            {
                return StartSpec(spec,chain);
            }
            private bool StartSpec(Block spec,Block chain)
            {
                name=spec.Key;
                if(spec==chain)
                {
                    quantumJob=name;
                    Log("quantum chain "+name+" Q="+Math.Round(Supply(1305))+" crystal="+Math.Round(Supply(1126))+
                        " glass="+Math.Round(Supply(1119))+" spareH="+Math.Round(spareGas));
                }
                attempts.TryGetValue(name,out failures);
                start=GameMain.gameTick;
                if(spec.Supply!=null && Balancing && spec.Supply.Any(id=>Settling(id)>GameMain.gameTick ||
                    Raw && emptyUntil.ContainsKey(id))) { name=null; return false; }
                if(spec.Supply!=null && spec.Supply.Length==1 && !Raw && Balancing &&
                    name.StartsWith("Pad",StringComparison.Ordinal) && (starved.ContainsKey(spec.Supply[0]) || Covered(spec.Supply[0])) &&
                    Boxes(spec.Supply[0]).Any())
                {
                    // Existing feeds must not discard this order. Keep the box identity so
                    // TapExports closes a failed route for an hour and a paid one permanently.
                    int id=spec.Supply[0];
                    items=new[]{id};
                    return TryTaps(items,()=>{
                        var box=Boxes(id).FirstOrDefault();
                        if(box==null) { End("box unavailable"); return false; }
                        taps=new List<KeyValuePair<int,int>>{new KeyValuePair<int,int>(id,box.Entity)};
                        return SelectSources(new[]{At(box)});
                    });
                }
                if(LaunchSchedule.Contains(spec) || LaunchCopies.Contains(spec)) return Row(name,spec.East,LaunchCount(spec),spec.West,spec.More,spec.Cascade);
                if(spec.Supply==null)
                {
                    int a=spec.Count,b=spec.More;
                    if(PlayerStock.Grown(f)) return Row(name,spec.East,a,spec.West,b,spec.Cascade);
                    // A failed kit says nothing about the room for import
                    // smelters. Try the full pair at other sites first.
                    if(failures>0 && failures%3!=0 && (spec.Key!="Import" || failures>=3) &&
                        spec.Key!="Steel" && spec.Key!="Yellow" &&
                        spec.Key!="Yellow2" && spec.Key!="Organic" && spec.Key!="Organic2" &&
                        spec.Key!="Plastic" && spec.Key!="Plastic2")
                    {
                        a=Math.Min(spec.Key=="Heat" || spec.Key=="Deuterium" ? 4 : 2,a);
                        b=Math.Min(2,b);
                    }
                    // The same chemical recipe on both sides can start on
                    // one side if the complete rectangle was unavailable.
                    if(spec.West>0 && spec.East==spec.West)
                        return Row(name,spec.East,failures>=3 && failures%2==1 ? 2 : spec.Count,
                            failures==0 ? spec.West : 0,failures==0 ? spec.More : 0);
                    if(failures>=3 && failures%2==1 && (name=="Plastic2" || name=="Organic2")) a=2;
                    return Row(name,spec.East,a,spec.West,b,spec.Cascade);
                }
                items=spec.Supply.Where(i=>Supporting && i==rodInput ||
                    (Raw && Balancing && !Served(i,asking.At(i)) || !Covered(i)) &&
                    (Raw || name=="GraphitePad" || !feeds.Contains(i))).ToArray();
                if(items.Length==0) { End("already supplied"); return false; }
                if(!Raw && name!="GraphitePad") return TryTaps(items,PlanSources);
                return PlanSources();
            }
            private bool PlanSources()
            {
                if(!Raw && name!="GraphitePad" && items.Contains(1114) && OilClosed())
                {
                    items=items.Where(i=>i!=1114).ToArray();
                    Log("oil has no free outlet, other items="+string.Join(",",items));
                    if(items.Length==0) throw new ProductionSiteUnavailable("no oil outlet");
                }
                // A pad that never reached the stone box holds up acid and
                // every tower kit behind it. The planet has stone veins too.
                if(!Raw && items.Contains(1005) && failures>=(items.Length==1 ? 1 : 3) && OrderAllowed("Ore1005"))
                {
                    Log("stone from veins after pad failures="+failures);
                    items=new[]{1005};
                    name="Ore1005";
                    attempts.TryGetValue(name,out failures);
                }
                if(!Raw && items.Length==1 && items[0]==1000)
                {
                    // Quote the pump with its pad. A pad between other boxes
                    // rarely has the shore in reach.
                    name="Ore1000";
                    attempts.TryGetValue(name,out failures);
                }
                PlaceLater(CollectSources());
                AdvanceWind();
                return true;
            }
            private IEnumerable<int> CollectSources()
            {
                var found=new List<Vector3>();
                int examined=0;
                SurfaceOutlet[] outlets=null;
                foreach(int item in items)
                {
                    var box=Boxes(item).FirstOrDefault();
                    if(box!=null) { found.Add(At(box)); continue; }
                    if(outlets==null) outlets=FactoryStock.In(f);
                    int before=found.Count;
                    foreach(var o in outlets)
                    {
                        if(++examined%32==0) yield return 1;
                        if(IsSurplus(item,o)) { found.Add(o.Position); break; }
                    }
                    if(found.Count==before && items.Length>1 && MetalItem(item)) RecordMiss(item,false,false);
                }
                var sources=found.ToArray();
                if(name=="GraphitePad") sources=Boxes(1109)
                    .Select(x=>f.entityPool[x.Entity].pos).Take(1).ToArray();
                if(items.Contains(1000) && !Boxes(1000).Any())
                {
                    var taps=MallStock.In(f).Where(t=>t.Item==1000).Select(t=>f.entityPool[t.Entity].pos).Take(1);
                    sources=items.Length==1 && taps.Any() ? taps.ToArray() : sources.Concat(taps).ToArray();
                }
                if(Raw && items[0]==1000)
                {
                    // The original pump can have no room left for a
                    // second tower. Survey shorelines near other blocks.
                    var shores=new List<Vector3>(sources);
                    var world=f.planet;
                    foreach(var h in owned.Concat(new[]{hub}).ToArray())
                    {
                        yield return 1;
                        if(!Standing(h)) continue;
                        var center=f.entityPool[h.entityId].pos;
                        var rot=Maths.SphericalRotation(center,0);
                        for(int j=0;j<12;j++)
                        {
                            var dir=rot*new Vector3(Mathf.Cos(j*Mathf.PI/6),0,Mathf.Sin(j*Mathf.PI/6));
                            for(int d=12;d<=60;d+=12)
                            {
                                var edge=world.aux.Snap(center+dir*d,true);
                                if(!NaturalPower.Water(world,edge)) continue;
                                bool close=false;
                                foreach(var s in shores)
                                    if((s-edge).sqrMagnitude<32*32) { close=true; break; }
                                if(!close) shores.Add(edge);
                                break;
                            }
                        }
                    }
                    sources=shores.ToArray();
                }
                if(Raw && items[0]!=1000)
                {
                    var live=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.productId==items[0] && v.amount>0);
                    if(items[0]==1007)
                        sources=live.Where(v=>v.type==EVeinType.Oil && v.minerCount==0 && !NaturalPower.Water(f.planet,v.pos))
                            .OrderByDescending(v=>v.amount).Select(v=>v.pos).ToArray();
                    else
                    {
                        var shared=new HashSet<short>(live.Where(PlayerVein).Select(v=>v.groupIndex));
                        sources=live.Where(v=>v.minerCount<ProductionSimulation.MinerSockets)
                            .GroupBy(v=>v.groupIndex).OrderBy(g=>shared.Contains(g.Key))
                            .ThenByDescending(g=>g.Count(v=>v.minerCount==0))
                            .ThenByDescending(g=>g.Count()).Select(g=>g.OrderBy(v=>v.minerCount).First().pos).ToArray();
                    }
                }
                SelectSources(sources);
            }
            private bool SelectSources(Vector3[] sources)
            {
                if(Raw) return PlanRaw(sources);
                var spots=sources;
                if(sources.Length>1)
                {
                    var anchor=sources[failures%sources.Length];
                    sources=sources.Where(p=>(p-anchor).magnitude<48).ToArray();
                }
                if(sources.Length==0)
                {
                    foreach(int item in items)
                    {
                        if(!MetalItem(item)) continue;
                        if(BoxPowerMissing(item)) Log("source skipped item="+item+" cause=power");
                        else MissedRoute(item,false);
                    }
                    throw new ProductionSiteUnavailable("no stocked source");
                }
                Log("box sources="+sources.Length+" "+string.Join(",",MallStock.In(f).Where(b=>items.Contains(b.Item)).Select(b=>b.Entity+"/"+b.Item+"/"+b.Exports+"/"+b.PickupCount(f)+"/"+FactoryStock.BoxRate(f,b.Entity))));
                StationComponent retryPad;
                if(retryPads.TryGetValue(name,out retryPad) && retryPad!=null && retryPad.storage!=null &&
                    (failures%3!=0 || (failures==0 || failures%6!=0) && items.Any(CanLend) && Standing(retryPad)) &&
                    sources.Any(p=>(f.entityPool[retryPad.entityId].pos-p).sqrMagnitude<TapReach*TapReach) &&
                    items.All(item=>retryPad.storage.Any(s=>s.itemId==item)))
                {
                    if(failures%3==0) Log("retry pad reuse="+retryPad.id+" row="+name+" failures="+failures);
                    dock=retryPad; phase="export"; return true;
                }
                if(retryPad!=null && failures>0 && failures%6==0)
                    Log("retry pad new search row="+name+" failures="+failures);
                bool grown=PlayerStock.Grown(f);
                var budget=grown ? QuotedGrid() : SurfacePower.Starter(f.planet,GameMain.history);
                if(!grown)
                {
                    budget.AccountStations(owned);
                    budget.StockedWind=kits!=null && Available(2203)>=80;
                }
                int main=budget.BlockGrid();
                if(ColdStart(name,main)) budget.PowerProject=true;
                if(!budget.PowerProject && budget.BlockReserve(main)<100000L+ImportStationPower.MinimumCharge(LDB.items.Select(Planetary).prefabDesc))
                {
                    return QueryWind(budget,main,new BuildPreview[0],sources[0],"pad reserve",false);
                }
                return PlaceLater(SourcePads(sources,spots,budget));
            }
            private IEnumerable<int> SourcePads(Vector3[] sources,Vector3[] spots,SurfacePower budget)
            {
                StationPlacement pad=null;
                foreach(var step in StationPlacement.NearSources(actor,LDB.items.Select(Planetary),sources,s=>pad=s,bad,budget)) yield return 1;
                // No room beside one box says nothing about the next one.
                for(int n=1;n<spots.Length && pad==null;n++)
                {
                    var anchor=spots[(failures+n)%spots.Length];
                    var group=spots.Where(p=>(p-anchor).magnitude<48).ToArray();
                    foreach(var step in StationPlacement.NearSources(actor,LDB.items.Select(Planetary),group,s=>pad=s,bad,budget)) yield return 1;
                    if(pad!=null) Log(name+" pad beside source="+(failures+n)%spots.Length);
                }
                if(pad==null) throw new ProductionSiteUnavailable("no pad");
                parts=pad.Parts; stand=pad.Stand;
            }
            private IEnumerator<int> orePlan;
            private double oreMs,orePeak;

            private static bool SurveyStep(ref IEnumerator<int> cursor)
            {
                try { return cursor.MoveNext(); }
                catch
                {
                    var failed=cursor;
                    cursor=null;
                    if(failed!=null) failed.Dispose();
                    throw;
                }
            }
            private void AdvanceOre()
            {
                if(orePlan==null) { End("ore survey dropped"); return; }
                long allowance=SearchBudget.Ticks(2);
                if(allowance<=0) return;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                // Keep the three-step ceiling. A power or clearance quote
                // can also request a tick of its own.
                long elapsed=0;
                bool more=true;
                for(int n=0;n<3;n++)
                {
                    more=SurveyStep(ref orePlan);
                    elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-began;
                    if(!more || elapsed>=allowance || orePlan.Current==0) break;
                }
                double ms=1000d*elapsed/System.Diagnostics.Stopwatch.Frequency;
                oreMs+=ms; orePeak=Math.Max(orePeak,ms);
                if(more) return;
                orePlan.Dispose(); orePlan=null;
                Log(name+" ore plan ms="+oreMs.ToString("0.0")+" peak="+orePeak.ToString("0.0"));
                if(!Raw) { phase="export"; return; }
                phase=null;
                if(parts==null) throw new ProductionSiteUnavailable("no raw inlet after ore survey");
                Build();
            }

            private int OpeningMiners(long drills,long belts)
            {
                if(HasReader) return 5;
                var recipe=LDB.recipes.dataArray.FirstOrDefault(r=>r!=null && r.Handcraft &&
                    r.Results!=null && r.Results.Length==1 && r.Results[0]==2301 && GameMain.history.RecipeUnlocked(r.ID));
                long ready=drills;
                if(recipe!=null)
                {
                    long batches=(long)(600*Math.Max(.01,actor.mecha.replicateSpeed)/Math.Max(1,recipe.TimeSpend));
                    for(int i=0;i<recipe.Items.Length;i++)
                        batches=Math.Min(batches,Available(recipe.Items[i])/recipe.ItemCounts[i]);
                    ready+=Math.Min(2,batches*recipe.ResultCounts[0]);
                }
                // Hold the early construction bill to one short lane per
                // stocked miner, or one essential machine if stocks are low.
                return (int)Math.Max(1,Math.Min(5,Math.Min(ready,belts/24)));
            }

            // A mixed pad already owns its tower and may still need other
            // box exports. Keep its single-inlet payment and RegisterTap.
            private int surveyedLink=-1;
            // The native vein slots store entity IDs, including miners
            // covering contacts whose last free socket has already gone.
            private bool PlayerVein(VeinData v)
            {
                return v.minerCount>0 && (v.minerId0>0 && FactoryStock.Foreign(f,v.minerId0) ||
                    v.minerId1>0 && FactoryStock.Foreign(f,v.minerId1) ||
                    v.minerId2>0 && FactoryStock.Foreign(f,v.minerId2) ||
                    v.minerId3>0 && FactoryStock.Foreign(f,v.minerId3));
            }
            private IEnumerable<int> MixedInlet(int item)
            {
                var center=f.entityPool[dock.entityId].pos;
                var banks=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0 && v.productId==item)
                    .GroupBy(v=>v.groupIndex).Where(g=>g.Any(v=>v.minerCount<ProductionSimulation.MinerSockets) &&
                        g.Any(v=>(v.pos-center).magnitude<=60))
                    .OrderBy(g=>g.Any(PlayerVein)).ThenBy(g=>g.Min(v=>(v.pos-center).sqrMagnitude)).ToArray();
                bool shared=banks.Any(g=>g.Any(PlayerVein));
                StationPlacement quote=null;
                foreach(var bank in banks)
                {
                    var supply=new SurfaceSupply(f.planet,GameMain.history);
                    quote=new StationPlacement();
                    foreach(int step in supply.OreGroup(bank.ToArray(),QuotedGrid(),bad,1,quote,dock)) yield return step;
                    if(quote.Parts!=null && quote.Parts.Sum(p=>RawRate(p))>=120) break;
                    if(!shared) yield break;
                    quote=null;
                }
                if(quote==null) yield break;
                Log(name+" mixed grow="+dock.id+" item="+item+" taps="+quote.Parts.Single(p=>p.desc.veinMiner).paramCount);
                Start(new AutoBuilder(quote.Parts,quote.Stand,name,FactoryStock.In(f),.02),"export");
            }

            private bool growing;

            private bool CanGrow(StationComponent h,int item)
            {
                return h!=null && h.id>0 && h.entityId>0 && f.transport.GetStationComponent(h.id)==h &&
                    f.entityPool[h.entityId].protoId==Planetary && FactoryStock.Generation(f,h.entityId)>0 && !PrivateItem(h,item) &&
                    h.storage.Any(s=>s.itemId==item && s.localLogic==ELogisticStorage.Supply) &&
                    !h.storage.Any(s=>s.localLogic==ELogisticStorage.Demand) && Serviced(f,h);
            }

            // Compare work in seconds. A new tower needs another pickup
            // circuit, with a much larger penalty if its kit isn't stocked.
            private readonly Dictionary<int,long> early=new Dictionary<int,long>();
            private SiteRecovery clearing;
            private int[] salvage;

            private bool Retired(int id)
            {
                using(var guard=new LegacyCleanup(actor))
                    return guard.Retired(id,item=>made.At(item)>0 && flows.Any(p=>p.Value.Rated.At(item)>0 &&
                        p.Key.id>0 && f.transport.GetStationComponent(p.Key.id)==p.Key &&
                        p.Key.storage.Any(s=>s.itemId==item && s.count>0 && s.localLogic==ELogisticStorage.Supply)));
            }

            // A saturated coast may have many isolated gaps, but no room
            // for a whole connected WindField. Every unit here reaches an
            // already installed main-grid node, independent of build order.
            private int shoreCursor;
            private BuildPreview[] ShorePower(int main,Vector3 avoid,BuildPreview[] reserved,out Vector3 approach)
            {
                var quote=new SurfacePower.WindQuote();
                foreach(int step in ShoreSteps(main,avoid,reserved,quote)) { }
                approach=quote.Stand;
                return quote.Parts;
            }
            private IEnumerable<int> ShoreSteps(int main,Vector3 avoid,BuildPreview[] reserved,SurfacePower.WindQuote quote)
            {
                var approach=Vector3.zero;
                var world=f.planet;
                var d=LDB.items.Select(2203).prefabDesc;
                if(main<=0 || !NaturalPower.MayFloat(world,d) || world.windStrength<=0 ||
                    !GameMain.history.ItemUnlocked(2203) || LegacyCleanup.PendingBuilds(f)) yield break;
                var ps=f.powerSystem;
                if(main>=ps.netCursor || ps.netPool[main]==null || ps.netPool[main].id!=main) yield break;
                var nodes=ps.netPool[main].nodes;
                var bank=new List<BuildPreview>();
                var seen=new HashSet<Vector3>();
                var ore=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0 &&
                    (v.productId==1001 || v.productId==1002 || v.productId==1007)).ToArray();
                var district=MiningDistrict.In(f);
                int cap=Math.Min(16,WindRetirement.Allowance(f,main));
                bool mixed=nodes.Any(n=>FactoryStock.Foreign(f,ps.nodePool[n.id].entityId));
                int steps=mixed ? nodes.Count : Math.Min(nodes.Count,700);
                for(int pass=0;pass<=(mixed ? 1 : 0) && bank.Count==0;pass++)
                for(int n=0;n<steps && bank.Count<cap;n++)
                {
                    if(n%16==0) yield return 1;
                    if(nodes.Count==0 || main>=ps.netCursor || ps.netPool[main]==null || ps.netPool[main].nodes!=nodes) yield break;
                    var node=nodes[shoreCursor++%nodes.Count];
                    int entity=ps.nodePool[node.id].entityId;
                    if(mixed && (!FactoryStock.Foreign(f,entity))!=(pass==0)) continue;
                    var pos=f.entityPool[entity].pos;
                    if(!NaturalPower.Water(world,pos) || bank.Count>0 && (pos-approach).magnitude>actor.mecha.buildArea) continue;
                    var frame=Maths.SphericalRotation(pos,0);
                    for(int i=0;i<36 && bank.Count<cap;i++)
                    {
                        if(i%12==0) yield return 1;
                        float a=i*2.399963f;
                        var p=world.aux.Snap(pos+frame*new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*(11.2f+i%4),true);
                        if(!seen.Add(p) || (p-pos).magnitude>d.powerConnectDistance-.3f || (p-avoid).sqrMagnitude<1024 ||
                            bank.Count>0 && (p-approach).magnitude>actor.mecha.buildArea-3 ||
                            !NaturalPower.Water(world,p) || !ConstructionClearance.FacilityFits(f,d,p,Maths.SphericalRotation(p,0))) continue;
                        var part=NaturalPower.Part(2203,p);
                        if(!SurfaceGround.FacilityFits(world,d,p,part.lrot) || ore.Any(v=>(v.pos-p).sqrMagnitude<(v.productId==1007 ? 576 : 256)) ||
                            district!=null && district.Loss(p,d.buildCollider.ext.magnitude)>0 ||
                            reserved.Any(r=>(r.lpos-p).sqrMagnitude<144) || HitsPlot("Wind",new[]{part}) ||
                            !ConstructionClearance.Fits(f,bank.Concat(new[]{part}).ToArray())) continue;
                        if(bank.Count==0 && !StationPlacement.TryApproach(world,actor.position,p,d,out approach)) continue;
                        if((p-approach).magnitude<=actor.mecha.buildArea-3) bank.Add(part);
                    }
                }
                if(bank.Count==0) yield break;
                Log(name+" offshore replacement="+bank.Count);
                quote.Stand=approach;
                quote.Parts=bank.ToArray();
            }

            private void PlaceKit()
            {
                PlaceCheckedKit(null);
            }
            private void PlaceCheckedKit(Func<bool> routeValid)
            {
                if(conversion!=null && conversion.PaidRail!=null) { FitCoaters(); return; }
                if(conversion!=null && !ConstructionClearance.SprayKit(f,parts,conversion.Addons))
                    throw new ProductionSiteUnavailable("spray site changed before rail");
                if(growing) RequireGrowthPad();
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                var sources=FactoryStock.In(f);
                TraceStep("place.sources",began);
                if(PlayerStock.SliceHome(f))
                {
                    PlaceLater(Enumerable.Empty<int>(),()=>{
                        if(growing) RequireGrowthPad();
                        if(conversion!=null && !ConstructionClearance.SprayKit(f,parts,conversion.Addons))
                            throw new ProductionSiteUnavailable("spray site changed before rail");
                        StartPlace(sources.Where(o=>FactoryStock.Available(f,o)).ToArray());
                    });
                    ((PlacementCursor)windPlan).ValidKit=()=>KitValid() && (routeValid==null || routeValid());
                    return;
                }
                StartPlace(sources);
            }
            private bool ChangedFuelLink(int main)
            {
                int id;
                Catalogue();
                var link=FindLink(1802,true,new HashSet<int>(),out id);
                if(ColdStart(name,main) && link!=null && link.Key==name && id==fuelItem) return false;
                End("cold link changed"); next=GameMain.gameTick+60; return true;
            }
            private bool HoldBeforePlacement()
            {
                if(project=="wind" || GeneratorRow(name) || FuelChain(powerMain)) return false;
                bool fuel=fuelRow!=null && name==fuelRow;
                if(!fuel && (row==null || !PlayerStock.Grown(f))) return false;
                var ps=f.powerSystem;
                if(ps==null || ps.netPool==null || ps.genPool==null || ps.consumerPool==null || f.entityPool==null || f.planet==null)
                    throw new ProductionSiteUnavailable("grid changed before placement");
                if(ColdSupply()) return false;
                if(fuel && ColdFusion()) return ChangedFuelLink(QuotedGrid().BlockGrid());
                long need=PadReserve(name)+PowerReserve(name)+parts.Where(p=>p.desc.isPowerConsumer).Sum(p=>
                    p.desc.isStation ? ImportStationPower.MinimumCharge(p.desc) : (long)p.desc.workEnergyPerTick);
                marginAt=0;
                long spare=RowMargin(GameMain.gameTick);
                if(Supporting || MeasuredRow)
                {
                    spare=SurfacePower.MeasuredReserve(f,powerMain,spare);
                    if(MeasuredRow && GameMain.gameTick>=measuredUntil)
                        Log("power measured placement key="+name+" stamp="+jobStamp+" needMW="+need*.00006+" marginMW="+spare*.00006);
                }
                if(spare+FuelSlack(powerMain)>=need) return false;
                windCost=need;
                if(!PlayerStock.Grown(f)) return WaitForFuel();
                // The grown-home hold exits QueryWind before it needs a wind survey.
                return QueryWind(null,powerMain,parts,stand,"before placement",false);
            }
            private void StartPlace(SurfaceOutlet[] sources)
            {
                if(!MuzzleClearance.Layout(f,parts)) throw new ProductionSiteUnavailable("muzzle changed before placement");
                if(HoldBeforePlacement()) return;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                Start(new AutoBuilder(parts,stand,name,sources,.02,onHub ? (conversion==null ? hub : conversion.Feed) : null),"place");
                TraceStep("place.start",began);
            }

            private bool GeneratorRow(string key)
            {
                return key=="Fusion" || (key=="Heat" || key=="Heat2") && (feeds.Contains(6005) || project=="thermal" || ColdFusion());
            }
            // The plants burn their last rods and the margin is gone on paper. The
            // rows that bring new fuel are the cure. They may be built as long as
            // the grid still carries its load. One order builds eight at most.
            private bool FuelChain(int main)
            {
                return Supporting && PlayerStock.Grown(f) && GridRatio(main)>=.9;
            }
            // The rows that feed a power station may use two percent of a grid
            // that carries its load, never more. They would dim the factory first.
            private long FuelSlack(int main)
            {
                if(!Supporting || main<=0 || f.powerSystem==null || main>=f.powerSystem.netCursor) return 0;
                var net=f.powerSystem.netPool[main];
                return net==null || net.id!=main || net.consumerRatio<.9999 ? 0 : net.energyCapacity/50;
            }
            private long PowerReserve(string key)
            {
                if(Supporting) return 0;
                return (key=="Fusion" || key=="Rod" || key=="Deuterium") && (WindSpent || ColdFusion()) ? 0L : 100000L;
            }
            private void ClearSite()
            {
                var power=QuotedGrid();
                long work=PadReserve(name)+parts.Where(p=>p.desc.isPowerConsumer).Sum(p=>p.desc.isStation ?
                    ImportStationPower.MinimumCharge(p.desc) : (long)Math.Max(p.desc.workEnergyPerTick,p.desc.idleEnergyPerTick));
                bool fuel=fuelRow!=null && name==fuelRow && ColdFusion();
                if(fuel && !ColdSupply() && ChangedFuelLink(power.BlockGrid())) return;
                bool unstable;
                if(!clearing.CheckRowPower(salvage,power,work,PowerReserve(name)-FuelSlack(power.BlockGrid()),
                    GeneratorRow(name) || fuel || ColdSupply() || FuelChain(power.BlockGrid()),out unstable))
                {
                    if(fuel) { End("cold grid changed"); next=GameMain.gameTick+600; return; }
                    if(unstable && PlayerStock.Grown(f))
                    {
                        powerWait.Remove(name); powerNeed.Remove(name); powerReview.Remove(name);
                        cooldown[name]=GameMain.gameTick+36000;
                        End("wind clearing low capacity retry="+cooldown[name]);
                        return;
                    }
                    Log(name+" replacing wind before clearing");
                    windCost=Math.Max(power.BlockReserve(power.BlockGrid())+1,work+
                        (name=="Rod" || name=="Deuterium" ? 0 : 100000L)+
                        salvage.Sum(i=>SurfacePower.FirmCapacity(f,f.entityPool[i].powerGenId)));
                    QueryWind(power,power.BlockGrid(),parts,stand,"replacement wind sites",true);
                    return;
                }
                else
                {
                    float reach=actor.mecha.buildArea-2;
                    if(phase!="clear" && salvage.Any(i=>(actor.position-f.entityPool[i].pos).magnitude>reach))
                    {
                        route=SurfaceWalk.Begin(actor,stand,p=>salvage.All(i=>(p-f.entityPool[i].pos).magnitude<=reach));
                        phase="clear";
                        return;
                    }
                    if(growing) RequireGrowthPad();
                    // The ordinary pad quote asks for dry ground here and
                    // for the native clearance of the whole layout below.
                    // The box test for level sites refused four coal pads
                    // whose turbines had just gone. Ask before they go.
                    foreach(var part in parts.Where(p=>!p.desc.isBelt && !p.desc.isInserter && !LabStack.IsUpper(p)))
                        if(!SurfaceGround.SupportsFacility(f.planet,part.desc,part.lpos,part.lrot))
                            throw new ProductionSiteUnavailable("recovered ground item="+part.item.ID);
                    bool cleared=clearing.Commit(actor,salvage,parts,s=>Log(name+" site "+s));
                    ForgetParts(salvage);
                    if(!cleared) throw new ProductionSiteUnavailable("recovery changed");
                }
                clearing=null; salvage=null; phase=null;
                if(!ConstructionClearance.Fits(f,parts)) throw new ProductionSiteUnavailable("recovered clearance");
                PlaceKit();
            }
            // On a crowded planet the search for turbine ground reads some
            // hundred thousand spots. It advances by a fixed amount of work
            // per tick, or the game would stand still for seconds.
            private IEnumerator<int> windPlan;
            private SurfacePower.WindQuote windQuote;
            private string windReason;
            private Vector3 windCenter;
            private int windMain,windBox;
            private long windStart;
            private bool windShore;
            private long windFailed,lastRow,lastTrap;
            private int windRemoved,windNodes;
            private readonly Dictionary<string,long> powerNeed=new Dictionary<string,long>();
            private long windCost;
            private bool windAgain;
            private double GridRatio(int main)
            {
                var ps=f==null ? null : f.powerSystem;
                if(ps==null || ps.netPool==null || main<=0 || main>=ps.netCursor || main>=ps.netPool.Length) return -1;
                var net=ps.netPool[main];
                return net==null || net.id!=main ? -1 : net.consumerRatio;
            }
            private bool ColdStart(string key,int main)
            {
                return fuelRow!=null && key==fuelRow && fuelItem>0 && LinkCount(coldStarts,fuelItem)<2 &&
                    GridRatio(main)>=.2 && ColdFusion(true) && LocalSupply(1802)==0;
            }
            private bool FuelFirst(int main,long spare)
            {
                return spare<0 && fuelItem>0 && (noLink==0 || GameMain.gameTick-noLink<72000) && GridRatio(main)>=.2 &&
                    LinkCount(linkFailures,fuelItem)<2 && LinkCount(coldStarts,fuelItem)<2 &&
                    LocalSupply(1802)==0;
            }
            // Do not leave an hour's power hold behind a fuel repair. The
            // cursor which found the site must finish before End disposes it.
            private bool WaitForFuel()
            {
                string key=name==null || name.StartsWith("Tap",StringComparison.Ordinal) ? "Tap" : name;
                if(powerWait.Add(key)) Log("wind deferred row="+key+" fuel="+fuelItem);
                powerNeed[key]=Math.Max(1,windCost);
                powerReview[key]=GameMain.gameTick+1800;
                return PlaceLater(Enumerable.Empty<int>(),()=>{ End("power hold"); next=GameMain.gameTick+60; });
            }
            private bool ColdRelief()
            {
                return ColdFusion() && (GridRatio(powerMain)<.2 ||
                    fuelItem>0 && Math.Max(LinkCount(linkFailures,fuelItem),LinkCount(coldStarts,fuelItem))>=2);
            }
            // Nobody could name the missing link for twenty minutes. The
            // fuel rows are still planned, but turbines may close a small gap.
            private bool WindRelief()
            {
                return ColdRelief() || noLink>0 && GameMain.gameTick-noLink>=72000 && ColdFusion();
            }
            // A mature home may always build what feeds its cold plants. Below a
            // tenth of the demand every machine stands, so nothing is added there.
            private bool ColdSupply()
            {
                return Supporting && PlayerStock.Grown(f) && GridRatio(powerMain)>=.1 && ColdFusion();
            }
            private bool FusionHelps()
            {
                return !ColdRelief() || PlayerStock.Grown(f) && GridRatio(powerMain)>=.1;
            }
            private bool ReliefWind()
            {
                if(!WindRelief() || !GameMain.history.ItemUnlocked(2203) || !ReadyChoice("wind") ||
                    !OrderAllowed("Wind")) return false;
                long now=GameMain.gameTick;
                while(windHistory.Count>0 && now-windHistory.Peek()>=648000) windHistory.Dequeue();
                if(windHistory.Count>=60) return false;
                var power=QuotedGrid();
                int main=power.BlockGrid();
                double ratio=GridRatio(main);
                if(ratio<0 || FuelFirst(main,power.BlockReserve(main))) return false;
                var net=f.powerSystem.netPool[main];
                long gap=ratio<.2 ? Math.Max(1,net.energyRequired/4-net.energyCapacity) : 100000-power.BlockReserve(main);
                int count=Turbines(gap);
                if(count<=0 || count==int.MaxValue || count>60-windHistory.Count && !ColdRelief()) return false;
                partialWind=true;
                windCount=Math.Min(count,Math.Min(30,60-windHistory.Count));
                windCost=power.BlockReserve(main)+gap;
                project="wind"; name="Wind"; start=now; failures=0;
                Log("cold relief wind="+windCount+" ratio="+ratio+" fuel="+fuelItem+" failures="+LinkCount(linkFailures,fuelItem));
                return QueryWind(power,main,new BuildPreview[0],f.entityPool[hub.entityId].pos,"cold relief",false);
            }
            private bool ColdFusion()
            {
                return ColdFusion(false);
            }
            private bool ColdFusion(bool empty)
            {
                if(fusionRows.Count==0 || f==null || f.entityPool==null || f.powerSystem==null || f.powerSystem.genPool==null) return false;
                var ps=f.powerSystem;
                foreach(var h in fusionRows)
                {
                    List<int> ids;
                    if(!Standing(h) || !hardware.TryGetValue(h.id,out ids)) continue;
                    if(empty ? SlotCount(h,1802)>0 : !PlayerStock.Grown(f) && SlotCount(h,1802)>=50) continue;
                    foreach(int id in ids)
                    {
                        if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length || f.entityPool[id].protoId!=2211 || !Marked(id)) continue;
                        int gen=f.entityPool[id].powerGenId;
                        if(gen<=0 || gen>=ps.genCursor || gen>=ps.genPool.Length) continue;
                        var g=ps.genPool[gen];
                        if(g.id==gen && g.entityId==id && g.fuelEnergy<=0 && g.fuelCount<=0) return true;
                    }
                }
                return false;
            }
            private readonly Dictionary<string,long> powerReview=new Dictionary<string,long>();
            private bool PowerBlocked(string key)
            {
                long need;
                if(!powerNeed.TryGetValue(key,out need)) return false;
                if(ColdStart(key,powerMain) || GeneratorRow(key) || key=="Wind" && WindRelief())
                {
                    powerNeed.Remove(key); powerReview.Remove(key);
                    if(powerWait.Remove(key)) cooldown.Remove(key);
                    return false;
                }
                if(Supporting && (!ColdFusion() || ColdSupply())) return false;
                bool grown=PlayerStock.Grown(f);
                if(grown && (key=="Fusion" || key=="Heat" || key=="Heat2"))
                {
                    powerWait.Remove(key); powerNeed.Remove(key); powerReview.Remove(key);
                    return false;
                }
                if(!grown && !feeds.Contains(6005) && !ColdFusion()) return false;
                long spare=RowMargin(GameMain.gameTick);
                if(spare<need)
                {
                    if(!grown && !WindSpent && !FuelFirst(powerMain,spare)) windAgain=true;
                    long until;
                    if(!powerReview.TryGetValue(key,out until)) powerReview[key]=until=GameMain.gameTick+216000;
                    if(GameMain.gameTick<until) return true;
                    // Requote the actual row. The placement check still requires power.
                    Log("power hold expired key="+key+" needMW="+need*.00006);
                }
                else
                {
                    Log("power restored key="+key+" needMW="+need*.00006+" marginMW="+spare*.00006);
                }
                powerReview.Remove(key);
                powerNeed.Remove(key); powerWait.Remove(key); cooldown.Remove(key);
                return false;
            }
            private readonly HashSet<string> powerWait=new HashSet<string>();
            private bool WindSpent
            {
                get { return windFailed>0 && f!=null && GroundNews.Removals(f)==windRemoved &&
                    (!feeds.Contains(6005) || GameMain.gameTick-windFailed<432000 &&
                    (f.powerSystem==null || f.powerSystem.nodeCursor-windNodes<32)); }
            }
            private void RetryPower()
            {
                foreach(string key in powerWait) cooldown.Remove(key);
                Log("power retry keys="+string.Join(",",powerWait)+" wind="+windFailed);
                if(PlayerStock.Grown(f)) { powerNeed.Clear(); powerReview.Clear(); marginAt=0; }
                powerWait.Clear();
            }
            private bool QueryWind(SurfacePower power,int main,BuildPreview[] reserved,Vector3 center,string reason,bool shore)
            {
                bool cold=ColdFusion();
                if(reason=="pad reserve" || reason=="mine reserve")
                    windCost=100000L+ImportStationPower.MinimumCharge(LDB.items.Select(Planetary).prefabDesc);
                if(project!="wind" && FuelFirst(main,power==null ? margin : power.BlockReserve(main)))
                {
                    if(probing!=null && reason=="pad reserve" && !PlayerStock.Grown(f)) return false;
                    return WaitForFuel();
                }
                if(PlayerStock.Grown(f) && project!="wind")
                {
                    string key=name!=null && name.StartsWith("Tap",StringComparison.Ordinal) ? "Tap" : name;
                    if(key==null) key="Tap";
                    long now=GameMain.gameTick;
                    if(powerWait.Add(key) || !powerNeed.ContainsKey(key))
                        Log("power hold key="+key+" needMW="+windCost*.00006+" reason="+reason);
                    powerNeed[key]=windCost; powerReview[key]=now+216000;
                    marginAt=0;
                    if(Supporting) noRodRoute=true;
                    // Do not dispose the placement iterator inside its own MoveNext.
                    return PlaceLater(Enumerable.Empty<int>(),()=>{ End("power hold"); next=GameMain.gameTick+1; });
                }
                // Relief covers a small gap. A large one would only use up the sites.
                bool shut=cold && (!WindRelief() || name!="Wind" &&
                    Turbines(windCost-(power==null ? margin : power.BlockReserve(main)))>60);
                if(project!="wind" && (WindSpent || shut))
                {
                    if(probing!=null && reason=="pad reserve") return false;
                    throw new ProductionSiteUnavailable(reason+(shut ? " cold fusion" : " cached"));
                }
                windQuote=new SurfacePower.WindQuote { Target=project=="wind" ? windCount : 0 };
                // KeepLand reads Rooms synchronously. Warm the same cache
                // through the sliced room iterator before asking for ranks.
                if(plots!=null && HasReader && (rooms==null || GameMain.gameTick-roomsAt>=600))
                    windPlan=new PlacementCursor(this,RoomSteps(),()=>{
                        windPlan=WindSteps(power,main,KeepLand(power,reserved),center).GetEnumerator();
                        phase="wind";
                    });
                else windPlan=WindSteps(power,main,KeepLand(power,reserved),center).GetEnumerator();
                windMain=main; windCenter=center; windReason=reason; windShore=shore; windBox=0;
                windStart=GameMain.gameTick;
                phase="wind";
                return true;
            }
            private IEnumerable<int> WindSteps(SurfacePower power,int main,BuildPreview[] reserved,Vector3 center)
            {
                foreach(int step in power.WindSurvey(main,reserved,center,windQuote)) yield return step;
                if(windQuote.Parts==null && windShore && windQuote.Target==0)
                    foreach(int step in ShoreSteps(windMain,windCenter,salvage==null ? new BuildPreview[0] : parts,windQuote))
                        yield return step;
            }
            private void AdvanceWind()
            {
                long now=GameMain.gameTick;
                if(windPlan==null) { End("wind survey dropped"); return; }
                // A placement cursor reserves its own slice and can transfer
                // control to the next phase during MoveNext.
                if(windPlan is PlacementCursor) { windPlan.MoveNext(); return; }
                long allowance=SearchBudget.Ticks(2);
                if(allowance<=0) return;
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                for(int n=0;SurveyStep(ref windPlan);n++)
                    if(System.Diagnostics.Stopwatch.GetTimestamp()-began>=allowance || n>=16 || windPlan.Current==0) return;
                windPlan.Dispose(); windPlan=null;
                var field=windQuote.Parts;
                stand=windQuote.Stand;
                if(project=="wind")
                {
                    var quote=QuotedGrid();
                    if(quote.BlockGrid()!=windMain) { End("grid changed"); return; }
                    if(windReason=="cold relief" && !WindRelief()) { End("grid restored"); return; }
                    int count=Turbines(windCost-quote.BlockReserve(windMain));
                    if(count<=0) { RetryPower(); End("grid restored"); return; }
                    if(partialWind && count>windCount && count!=int.MaxValue && field!=null)
                    {
                        Log("power order wind partial need="+count+" batch="+windCount+" recent="+windHistory.Count);
                        count=windCount;
                    }
                    if(field==null || count>windCount || field.Length<count)
                    { End("wind cannot close gap"); return; }
                    field=field.Take(count).ToArray();
                    // Book the whole bill before construction, including partial failures.
                    for(int i=0;i<count;i++) windHistory.Enqueue(now);
                }
                Log(name+" wind survey ticks="+(now-windStart)+" field="+(field==null ? 0 : field.Length));
                if(field==null)
                {
                    windFailed=now; windRemoved=GroundNews.Removals(f); windNodes=f.powerSystem.nodeCursor; marginAt=0;
                    Log("wind exhausted tick="+now+" removed="+windRemoved+" reason="+windReason);
                    if(windBox>0)
                    {
                        // The next box may still have room. Plan on at once.
                        tapped[windBox]=now+36000;
                        End("no ground for the pad's turbines");
                        next=now;
                        return;
                    }
                    phase=salvage==null ? null : "clear";
                    throw new ProductionSiteUnavailable(windReason);
                }
                var grid=windMain>0 && windMain<f.powerSystem.netCursor ? f.powerSystem.netPool[windMain] : null;
                long budget=project=="wind" ? 0 : SurfacePower.SharedBudget(grid);
                if(budget>0 && field.Length>0)
                {
                    long unit=(long)(f.planet.windStrength*(float)field[0].desc.genEnergyPerTick);
                    if(unit<=0) { End("wind below one turbine"); return; }
                    if(budget<unit) Log("shared row one turbine budget="+budget+" unit="+unit);
                    field=field.Take((int)Math.Min(field.Length,Math.Max(1,budget/unit))).ToArray();
                    SurfacePower.SharedBudget(grid,true);
                }
                name="Wind"; growing=false; row=null; dock=null; parts=field;
                clearing=null; salvage=null; phase=null;
                Build();
            }

            private sealed class OreLane
            {
                internal StationComponent Pad;
                internal int Port,Item;
                internal int[] Ids;
                internal long[] Serial;
                internal Vector3 Stand;
                internal long Tower;
            }
            private readonly List<OreLane> oreLanes=new List<OreLane>();
            private void RecordLanes()
            {
                int prior=oreLanes.Count;
                foreach(var unit in parts.Where(p=>p.desc.veinMiner))
                {
                    var ids=new List<int>{job.GetBuiltEntity(unit)};
                    var p=parts.FirstOrDefault(b=>b.desc.isBelt && b.input==unit);
                    int port=-1;
                    while(p!=null && p.desc.isBelt && ids.Count<=parts.Length)
                    {
                        ids.Add(job.GetBuiltEntity(p));
                        port=p.outputToSlot;
                        p=p.output;
                    }
                    if(ids.Count<2 || ids.Count>parts.Length || ids.Count!=ids.Distinct().Count()) continue;
                    var serial=ids.Select(i=>FactoryStock.Generation(f,i)).ToArray();
                    if(serial.Any(x=>x<=0)) continue;
                    oreLanes.Add(new OreLane { Pad=dock,Port=port,Item=items[0],Stand=stand,
                        Tower=FactoryStock.Generation(f,dock.entityId),Ids=ids.ToArray(),Serial=serial });
                }
                if(parts.Any(p=>p.desc.veinMiner)) Log(name+" tracked lanes="+(oreLanes.Count-prior));
            }
            private int[] DryParts(OreLane lane)
            {
                var pad=lane.Pad;
                if(lane.Tower<=0 || pad.id<=0 || f.transport.GetStationComponent(pad.id)!=pad ||
                    FactoryStock.Generation(f,pad.entityId)!=lane.Tower) return null;
                var live=new List<int>();
                for(int i=0;i<lane.Ids.Length;i++)
                {
                    int id=lane.Ids[i];
                    if(FactoryStock.Generation(f,id)!=lane.Serial[i])
                    {
                        // Only skip a missing prefix. A hole within a lane or
                        // an id reused by a different live owner invalidates it.
                        if(live.Count==0 && f.entityPool[id].id!=id) continue;
                        return null;
                    }
                    live.Add(id);
                }
                using(var guard=new LegacyCleanup(actor))
                    return guard.SpentLane(live.ToArray(),pad,lane.Port) ? live.ToArray() : null;
            }
            private IEnumerable<int> ClearDry(int item)
            {
                StationComponent visit=null;
                foreach(var lane in oreLanes.Where(l=>l.Item==item).ToArray())
                {
                    yield return 1;
                    if(visit!=null && lane.Pad!=visit) continue;
                    var ids=DryParts(lane);
                    if(ids==null) continue;
                    float reach=actor.mecha.buildArea-2;
                    if(ids.Any(i=>(actor.position-f.entityPool[i].pos).magnitude>reach))
                    {
                        route=SurfaceWalk.Begin(actor,lane.Stand,p=>ids.All(i=>(p-f.entityPool[i].pos).magnitude<=reach));
                        yield return 0;
                        ids=DryParts(lane);
                        if(ids==null) continue;
                    }
                    visit=lane.Pad;
                    if(ids.Any(i=>(actor.position-f.entityPool[i].pos).magnitude>reach) ||
                        ids.GroupBy(i=>f.entityPool[i].protoId).Any(g=>ReactorFuel.Room(actor.package,LDB.items.Select(g.Key))<g.Count())) continue;
                    var bag=actor.package;
                    var preview=new StorageComponent(bag.size){bans=bag.bans};
                    try
                    {
                        Array.Copy(bag.grids,preview.grids,bag.size);
                        int left;
                        if(ids.Any(id=>ReactorFuel.Room(preview,LDB.items.Select(f.entityPool[id].protoId))<1 ||
                            preview.AddItemStacked(f.entityPool[id].protoId,1,0,out left)!=1)) continue;
                    }
                    finally { preview.Free(); }
                    var original=visit.slots[lane.Port];
                    if(original.dir!=IODir.Input) continue;
                    Log(name+" dry order="+string.Join(",",ids));
                    foreach(int id in ids)
                    {
                        if(!LegacyCleanup.Refund(actor,id,lane.Serial[Array.IndexOf(lane.Ids,id)],s=>Log(name+" dry "+s))) break;
                    }
                    ForgetParts(ids);
                    int remaining=ids.Count(id=>f.entityPool[id].id==id);
                    if(remaining==0) FinishDry(lane,original.storageIdx);
                    Log(name+" dry pad="+visit.id+" port="+lane.Port+" free="+SurfaceSupply.LocalInputFree(f,visit,lane.Port)+
                        " parts="+ids.Length+" remaining="+remaining);
                    yield return 0;
                }
            }
            private void FinishDry(OreLane lane,int storage)
            {
                    var visit=lane.Pad;
                    // ApplyEntityDisconnection leaves storageIdx behind. Reset
                    // only the former input filter of this fully removed lane.
                    if(f.transport.GetStationComponent(visit.id)==visit &&
                        FactoryStock.Generation(f,visit.entityId)==lane.Tower)
                    lock(visit.storage)
                    {
                        bool output; int peer,other;
                        f.ReadObjectConn(visit.entityId,lane.Port,out output,out peer,out other);
                        var slot=visit.slots[lane.Port];
                        int k=slot.storageIdx-1;
                        if(peer==0 && slot.beltId==0 && (int)slot.dir==0 && slot.storageIdx==storage &&
                            k>=0 && k<visit.storage.Length && visit.storage[k].itemId==lane.Item &&
                            visit.storage[k].localLogic==ELogisticStorage.Supply)
                        {
                            visit.slots[lane.Port].storageIdx=0;
                            Log(name+" cleared input filter pad="+visit.id+" port="+lane.Port);
                        }
                    }
                    oreLanes.Remove(lane);
            }
            private string Around(VeinData[] bank)
            {
                var center=bank[0].pos;
                float radius=16+bank.Max(v=>(v.pos-center).magnitude);
                var counts=new Dictionary<int,int>();
                for(int i=1;i<f.entityCursor;i++)
                {
                    var e=f.entityPool[i];
                    if(e.id!=i || (center-e.pos).sqrMagnitude>radius*radius || !bank.Any(v=>(e.pos-v.pos).sqrMagnitude<256)) continue;
                    int n; counts.TryGetValue(e.protoId,out n); counts[e.protoId]=n+1;
                }
                return string.Join(",",counts.OrderByDescending(x=>x.Value).Select(x=>x.Key+"x"+x.Value));
            }
            private sealed class OreBank
            {
                internal VeinData[] Bank;
                internal int Free;
                internal float Gap=float.MaxValue;
            }
            private IEnumerable<int> PlanSolid(SurfacePower budget,int main)
            {
                int item=items[0];
                foreach(int step in ClearDry(item)) yield return step;
                var missed=new Dictionary<int,StationPlacement>();
                var ok=new HashSet<int>();
                var supply=new SurfaceSupply(f.planet,GameMain.history);
                var system=f.powerSystem;
                var nodes=new List<Vector3>();
                int end=system.nodeCursor;
                for(int i=0;i<end;i++)
                {
                    if(i>0 && i%256==0) yield return 1;
                    var n=system.nodePool[i];
                    if(n.id>0 && n.networkId==main && n.entityId>0) nodes.Add(f.entityPool[n.entityId].pos);
                }
                var ranked=new List<OreBank>();
                int compared=0;
                foreach(var bank in f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.productId==item && v.amount>0)
                    .GroupBy(v=>v.groupIndex).Where(g=>g.Any(v=>v.minerCount<ProductionSimulation.MinerSockets)))
                {
                    var entry=new OreBank { Bank=bank.ToArray(), Free=bank.Count(v=>v.minerCount==0) };
                    var center=entry.Bank[0].pos;
                    foreach(var p in nodes)
                    {
                        if(++compared%256==0) yield return 1;
                        entry.Gap=Math.Min(entry.Gap,(p-center).magnitude);
                    }
                    if(entry.Gap<actor.mecha.buildArea+140) ranked.Add(entry);
                }
                var groups=ranked
                    .OrderByDescending(g=>g.Free+g.Bank.Length*.3-Math.Max(0,g.Gap-20)*.28)
                    .ThenBy(g=>g.Gap).ToArray();
                long drills=Available(2301),belts=Available(2001);
                int limit=OpeningMiners(drills,belts);
                if(PlayerStock.Delivered(f,item)>0)
                    limit=Math.Min(limit,Math.Max(1,(int)Math.Ceiling((SharedTarget(item)-Supply(item))/180)));
                Log(name+" miner limit="+limit+" stock="+drills+" belts="+belts);
                double towerSeconds=Available(Planetary)>0 ? 65 : ReadyTower(Planetary) ? 135 : 240;
                double best=0;
                int chosen=0,contacts=0;
                yield return 0;
                var pads=owned.Where(h=>CanGrow(h,item) &&
                    Enumerable.Range(0,h.slots.Length).Any(i=>SurfaceSupply.LocalInputFree(f,h,i))).ToList();
                // The last pass is a new station. Existing pads pay only for
                // the extension and never get a second fleet or storage setup.
                pads.Add(null);
                for(int index=0;index<pads.Count*2;index++)
                {
                    var h=pads[index%pads.Count];
                    if(index==pads.Count)
                    {
                        if(parts!=null || main<=0) break;
                        foreach(int step in RecoveryView(main,v=>supply.Recovery=v)) yield return step;
                        Log(name+" recovery candidates="+supply.Recovery.Possible.Count);
                        yield return 0;
                    }
                    var pos=h==null ? Vector3.zero : f.entityPool[h.entityId].pos;
                    var banks=h==null ? groups : groups.Where(g=>g.Bank.Any(v=>(v.pos-pos).sqrMagnitude<90*90))
                        .OrderBy(g=>(g.Bank[0].pos-pos).magnitude-g.Free).ToArray();
                    int tried=0;
                    foreach(var g in banks)
                    {
                        var quote=new StationPlacement();
                        foreach(int step in supply.OreGroup(g.Bank,budget,bad,limit,quote,h)) yield return step;
                        tried++;
                        var plan=quote.Parts;
                        int group=g.Bank[0].groupIndex;
                        if(plan==null)
                        {
                            StationPlacement prior;
                            if(!missed.TryGetValue(group,out prior) || quote.Routed>prior.Routed ||
                                quote.Routed==prior.Routed && quote.Spots>prior.Spots) missed[group]=quote;
                            continue;
                        }
                        ok.Add(group);
                        int taps=plan.Where(p=>p.desc.veinMiner).Sum(p=>p.paramCount);
                        int miners=plan.Count(p=>p.desc.veinMiner);
                        double seconds=42+SurfaceGround.ArcLength(f.planet,actor.position,quote.Stand)/
                            Math.Max(1,actor.mecha.walkSpeed)+plan.Length*.25+Math.Max(0,miners-drills)*12+
                            Math.Max(0,plan.Count(p=>p.desc.isBelt)-belts)*.45+(h==null ? towerSeconds : 0);
                        double score=taps*60/seconds;
                        Log(name+" group="+g.Bank[0].groupIndex+" free="+g.Free+" miners="+miners+" veins="+taps+
                            " grow="+(h==null ? 0 : h.id)+" parts="+plan.Length+" taps/min="+score.ToString("0.0"));
                        if(score>best)
                        {
                            parts=plan; stand=quote.Stand; best=score; dock=h;
                            clearing=supply.Recovery; salvage=quote.Remove;
                            chosen=g.Bank[0].groupIndex; contacts=taps;
                        }
                        if(taps>=Math.Min(15,limit*4) || tried>=2 && taps>=9 || tried>=3) break;
                    }
                }
                foreach(var g in groups)
                {
                    int group=g.Bank[0].groupIndex;
                    StationPlacement q;
                    if(ok.Contains(group) || !missed.TryGetValue(group,out q)) continue;
                    Log(name+" blocked group="+group+" free="+g.Free+" reason="+q.Failure+" poses="+q.Poses+
                        " exits="+q.Exits+" spots="+q.Spots+" routed="+q.Routed+" within16="+Around(g.Bank));
                    yield return 0;
                }
                if(parts==null) yield break;
                growing=dock!=null;
                if(growing) setupGeneration=FactoryStock.Generation(f,dock.entityId);
                Log(name+" selected group="+chosen+" grow="+(growing ? dock.id : 0)+" taps="+contacts+
                    " raised="+parts.Count(p=>p.desc.isBelt && p.lpos.magnitude>f.planet.realRadius+.5f)+
                    " salvage="+(salvage==null ? 0 : salvage.Length));
            }

            private void RequireGrowthPad()
            {
                if(!SameTower() || !CanGrow(dock,items[0]))
                    throw new ProductionSiteUnavailable("ore pad changed");
                foreach(var tail in parts.Where(p=>p.outputObjId==dock.entityId))
                    if(!SurfaceSupply.LocalInputFree(f,dock,tail.outputToSlot))
                        throw new ProductionSiteUnavailable("ore port occupied");
            }

            // Measure actual positive changes at the last commissioned
            // inlet. Full stores and pickups can mask deliveries, so report
            // separately from installed capacity and never credit this twice.
            private StationComponent measuredPad;
            private int measuredItem,previousStock,delivered;
            private long measuredAt,lastReading,measureUntil;

            private sealed class PaidMiner
            {
                internal int Entity,Item;
                internal long Generation;
                internal double Rate;
            }
            private readonly List<PaidMiner> paidMiners=new List<PaidMiner>();
            private readonly Dictionary<BuildPreview,int> oreReceipts=new Dictionary<BuildPreview,int>();

            // A seep loses output with every barrel, half of it in five hours.
            private double WellRate(MinerComponent m)
            {
                int vein=m.veinCount>0 && m.veins!=null ? m.veins[0] : 0;
                return vein<=0 || vein>=f.veinCursor ? 0 : ProductionSimulation.OilPerMinute(m.period,
                    GameMain.history.miningSpeedScale,f.veinPool[vein].amount,VeinData.oilSpeedMultiplier,0,0);
            }
            // Only adjust the contribution of miners commissioned by this
            // job. Full buffers do not reduce the rate, depleted contacts do.
            private long lastOreSample=-1;
            private void RefreshOre()
            {
                long tick=GameMain.gameTick;
                if(tick%36000==0 && tick!=lastOreSample)
                {
                    lastOreSample=tick;
                    var left=new Dictionary<int,long>();
                    for(int i=1;i<f.veinCursor;i++)
                    {
                        var v=f.veinPool[i];
                        if(v.id!=i || v.amount<=0) continue;
                        long n; left.TryGetValue(v.productId,out n); left[v.productId]=n+v.amount;
                    }
                    Log("ore reserve cost="+GameMain.history.miningCostRate+" "+string.Join(" ",left.OrderBy(x=>x.Key).Select(x=>x.Key+"="+x.Value)));
                }
                foreach(var paid in paidMiners.ToArray())
                {
                    int id=paid.Entity;
                    double rate=0;
                    if(paid.Generation>0 && FactoryStock.Generation(f,id)==paid.Generation)
                    {
                        int index=f.entityPool[id].minerId;
                        if(index>0 && index<f.factorySystem.minerCursor)
                        {
                            var m=f.factorySystem.minerPool[index];
                            if(m.id==index && m.entityId==id && m.insertTarget>0)
                                rate=paid.Item==1007 ? WellRate(m) : f.entityPool[id].protoId!=2301 && m.period>0 ?
                                    ProductionSimulation.MiningPerMinute(m.period,GameMain.history.miningSpeedScale*m.speed/10000f,m.veinCount) :
                                    Math.Min(360,30d*GameMain.history.miningSpeedScale*m.veinCount);
                        }
                    }
                    if(Math.Abs(rate-paid.Rate)<.0001) continue;
                    BlockRecord line;
                    if(!partLines.TryGetValue(id,out line) || !lines.Contains(line) ||
                        marks.ContainsKey(id) && marks[id]!=paid.Generation)
                    {
                        paidMiners.Remove(paid);
                        Log("ore receipt retired id="+id);
                        continue;
                    }
                    if(suspended.ContainsKey(line) || line.Get("layout").I.Contains(-id-1)) continue;
                    var delta=line.Get("made");
                    int i=Array.IndexOf(delta.I,paid.Item);
                    if(i>=0) delta.D[i]+=rate-paid.Rate;
                    made.Accumulate(paid.Item,rate-paid.Rate);
                    paid.Rate=rate;
                    if(paid.Item!=1007) Log("live ore item="+paid.Item+" total="+made.At(paid.Item).ToString("0.#"));
                }
            }

            private void WatchInlet()
            {
                foreach(var pair in oreReceipts)
                    paidMiners.Add(new PaidMiner { Entity=pair.Value,Item=items[0],
                        Generation=FactoryStock.Generation(f,pair.Value),Rate=RawRate(pair.Key) });
                measuredPad=dock;
                measuredItem=items[0];
                measuredAt=lastReading=GameMain.gameTick;
                measureUntil=measuredAt+7200;
                previousStock=dock.storage.FirstOrDefault(s=>s.itemId==measuredItem).count;
                delivered=0;
            }

            private void SampleInlet()
            {
                long now=GameMain.gameTick;
                if(measuredPad==null || now==lastReading) return;
                if(now>measureUntil || f.transport.GetStationComponent(measuredPad.id)!=measuredPad)
                { measuredPad=null; return; }
                lastReading=now;
                foreach(var s in measuredPad.storage)
                {
                    if(s.itemId!=measuredItem) continue;
                    delivered+=Math.Max(0,s.count-previousStock);
                    previousStock=s.count;
                    if(now-measuredAt>=600)
                    {
                        Log("ore cargo pad="+measuredPad.id+" item="+measuredItem+" received="+delivered+
                            " ticks="+(now-measuredAt)+" stock="+s.count+"/"+s.max);
                        delivered=0; measuredAt=now;
                    }
                    return;
                }
                measuredPad=null;
            }

            private void FinishGrowth()
            {
                if(!SameTower() || !CanGrow(dock,items[0]))
                    throw new ProductionSiteUnavailable("ore pad changed");
                FactoryStock.Changed(f);
                // Only the new machines are in parts. As on a new Ore pad
                // each has a separate 360/min lane. End consumes this job.
                Log(name+" grew pad="+dock.id+" taps="+parts.Where(p=>p.desc.veinMiner).Sum(p=>p.paramCount));
                WatchInlet();
                BeginReceipt(); RegisterProducer(); FinishReceipt(new[]{items[0]});
                End("paid growth "+items[0]);
            }

            // Compare complete powered orders before paying for the PLS.
            // Avoid failed candidates locally, leaving the next vein group
            // eligible in the same turn.
            // An additional paid miner can often fit where a second
            // station cannot. Reuse only working ore slots on our pads.
            private readonly Dictionary<StationComponent,long> minerRetry=new Dictionary<StationComponent,long>();
            private bool ExtendMine(int item)
            {
                return TryExtension(item,null);
            }
            private bool TryExtension(int item,Vector3[] sources)
            {
                if(!HasReader || item==1000 || item==1007 || item==1005 && stoneMines<2) return false;
                long now=GameMain.gameTick;
                var pads=new List<StationComponent>();
                foreach(var h in owned)
                {
                    long until;
                    if(minerRetry.TryGetValue(h,out until) && now<until) continue;
                    if(!Standing(h) || f.transport.GetStationComponent(h.id)!=h || !Serviced(f,h) || PrivateItem(h,item) ||
                        !h.storage.Any(s=>s.itemId==item && s.localLogic==ELogisticStorage.Supply &&
                            s.count<s.max/2) || h.storage.Any(s=>s.localLogic==ELogisticStorage.Demand)) continue;
                    pads.Add(h);
                }
                if(pads.Count==0) return false;
                return PlanLink(ExtensionSteps(item,pads),()=>{
                    if(job==null && sources!=null) NewRaw(sources);
                });
            }
            private IEnumerable<int> ExtensionSteps(int item,List<StationComponent> pads)
            {
                foreach(var h in pads)
                {
                    if(!Standing(h)) continue;
                    minerRetry[h]=GameMain.gameTick+36000;
                    var quote=new SurfaceSupply.LinkQuote();
                    foreach(int step in LinkSteps(h,item,null,null,true,quote)) yield return step;
                    if(quote.Job==null) continue;
                    dock=h;
                    Log(name+" extend pad="+h.id);
                    Start(quote.Job,"export");
                    yield break;
                }
            }
            // The extractor and the first metres of its belt. A row can stand
            // elsewhere, a seep cannot.
            private readonly List<Vector3> openWells=new List<Vector3>();
            private long wellsAt=-1;
            private bool HitsWell(IEnumerable<BuildPreview> list)
            {
                if(wellsAt!=GameMain.gameTick)
                {
                    wellsAt=GameMain.gameTick;
                    openWells.Clear();
                    for(int i=0;i<f.veinCursor;i++)
                    {
                        var v=f.veinPool[i];
                        if(v.id>0 && v.type==EVeinType.Oil && v.minerCount==0 && v.amount>0 &&
                            !NaturalPower.Water(f.planet,v.pos)) openWells.Add(v.pos);
                    }
                }
                if(openWells.Count==0) return false;
                foreach(var p in list)
                    if(!p.desc.isInserter)
                        foreach(var w in openWells)
                            if((w-p.lpos).sqrMagnitude<(p.desc.isBelt ? 49 : p.desc.isEjector ? 191 : 100)) return true;
                return false;
            }
            private IEnumerable<int> PlanWells(SurfacePower budget,int main,Vector3[] sources)
            {
                var supply=new SurfaceSupply(f.planet,GameMain.history);
                SiteRecovery view=null;
                foreach(int step in RecoveryView(main,v=>view=v)) yield return step;
                supply.Recovery=view;
                foreach(var lane in oreLanes)
                {
                    if(!lane.Ids.Any(i=>sources.Any(p=>(p-f.entityPool[i].pos).sqrMagnitude<96*96))) continue;
                    var ids=DryParts(lane);
                    if(ids==null || ids.Length>10) continue;
                    var slot=lane.Pad.slots[lane.Port];
                    if(slot.dir!=IODir.Input) continue;
                    view.OfferLane(ids,()=>{
                        var live=DryParts(lane);
                        return live!=null && ids.SequenceEqual(live) && lane.Pad.slots[lane.Port].dir==IODir.Input &&
                            lane.Pad.slots[lane.Port].storageIdx==slot.storageIdx;
                    },()=>{
                        foreach(int id in ids) laneIds.Remove(id);
                        FinishDry(lane,slot.storageIdx);
                    });
                    yield return 0;
                }
                var pads=owned.Where(h=>CanGrow(h,1007) &&
                    Enumerable.Range(0,h.slots.Length).Any(i=>SurfaceSupply.LocalInputFree(f,h,i))).ToArray();
                double best=0;
                int selected=0;
                bool later=false;
                for(int i=0;i<sources.Length;i++)
                {
                    var well=f.veinPool.Take(f.veinCursor).FirstOrDefault(v=>v.id>0 && v.type==EVeinType.Oil &&
                        v.pos==sources[i] && v.amount>0 && v.minerCount==0);
                    if(well.id<=0) continue;
                    yield return 0;
                    int spots=0,routed=0,exits=0,poses=0;
                    bool found=false;
                    foreach(var pad in pads.Where(h=>(f.entityPool[h.entityId].pos-well.pos).sqrMagnitude<90*90)
                        .OrderBy(h=>(f.entityPool[h.entityId].pos-well.pos).sqrMagnitude).Concat(new StationComponent[]{null}))
                    {
                        var quote=new StationPlacement();
                        foreach(int step in supply.OreGroup(new[]{well},budget,bad,1,quote,pad)) yield return step;
                        spots+=quote.Spots; routed+=quote.Routed; exits=quote.Exits; poses=quote.Poses;
                        if(exits==0) break;
                        if(quote.Parts==null) continue;
                        found=true;
                        double score=quote.Parts.Sum(p=>RawRate(p))/(50+quote.Parts.Length+
                            (pad==null ? 90 : 0)+(quote.Remove==null ? 0 : 4*quote.Remove.Length));
                        if(score>best)
                        {
                            best=score; selected=well.id; parts=quote.Parts; stand=quote.Stand; dock=pad;
                            clearing=view; salvage=quote.Remove;
                        }
                        if(pad!=null && quote.Remove==null) break;
                    }
                    string reason=found ? "ready" : poses==0 ? "footprint" : exits==0 ? "outlet" :
                        spots==0 ? "tower" : routed==0 ? "route" : "power/clearance";
                    if(!found && routed>0) later=true; // Power and clearance change by themselves.
                    Log(name+" seep="+well.id+" group="+i+" "+supply.WellStatus(well)+" result="+reason+
                        " poses="+poses+" exits="+exits+" spots="+spots+" routed="+routed);
                    yield return 0;
                }
                if(parts==null)
                {
                    if(Balancing && !later) NoOilSite();
                    yield break;
                }
                growing=dock!=null;
                if(growing) setupGeneration=FactoryStock.Generation(f,dock.entityId);
                Log(name+" selected seep="+selected+" grow="+(growing ? dock.id : 0)+
                    " belts="+parts.Count(p=>p.desc.isBelt)+" salvage="+(salvage==null ? 0 : salvage.Length));
            }
            private void NoOilSite()
            {
                emptyUntil[1007]=-(GameMain.gameTick+216000);
                WatchSources();
                Log("source no oil site item=1007 check ends until="+(-emptyUntil[1007]));
            }

            private bool PlanRaw(Vector3[] sources)
            {
                if(sources.Length==0 && Balancing)
                {
                    emptyUntil[items[0]]=-(GameMain.gameTick+216000);
                    WatchSources();
                }
                if(sources.Length==0) throw new ProductionSiteUnavailable("no live sources");
                return TryExtension(items[0],sources) || NewRaw(sources);
            }
            private bool NewRaw(Vector3[] sources)
            {
                var budget=QuotedGrid();
                int main=budget.BlockGrid();
                var tower=LDB.items.Select(Planetary);
                if(!budget.PowerProject && budget.BlockReserve(main)<100000L+ImportStationPower.MinimumCharge(tower.prefabDesc))
                {
                    return QueryWind(budget,main,new BuildPreview[0],sources[0],"mine reserve",true);
                }
                int item=items[0];
                if(item!=1000 && item!=1007)
                {
                    phase="survey";
                    orePlan=PlanSolid(budget,main).GetEnumerator();
                    oreMs=orePeak=0;
                    return true;
                }
                return PlaceLater(RawPads(sources,budget,main,tower,item));
            }
            private IEnumerable<int> RawPads(Vector3[] sources,SurfacePower budget,int main,ItemProto tower,int item)
            {
                var avoid=new List<Vector3>(bad);
                int groups=item==1007 ? sources.Length : Math.Min(sources.Length,6),best=0,tried=0;
                for(int pass=0;pass<4 && tried<12;pass++)
                for(int i=0;i<groups && tried<12;i++)
                {
                    int index=((item==1007 ? 12 : 1)*failures+i)%sources.Length;
                    var target=sources[index];
                    StationPlacement pad=null;
                    foreach(var step in StationPlacement.NearSources(actor,tower,new[]{target},s=>pad=s,avoid,budget)) yield return 1;
                    string group=" group="+index;
                    if(pad==null)
                    {
                        if(pass==0) Log(name+group+" no powered pad");
                        continue;
                    }
                    var at=pad.Parts.First(p=>p.desc.isStation).lpos;
                    avoid.Add(at);
                    tried++;
                    var supply=SurfaceSupply.ForLink(f.planet,null,true);
                    yield return 0;
                    var result=new SurfaceSupply.LinkQuote();
                    foreach(int step in supply.RawSteps(pad.Parts,pad.Stand,budget,item,result)) yield return step;
                    var quote=result.Path;
                    if(quote==null)
                    {
                        Log(name+group+" dropped span="+(int)(target-at).magnitude+" "+supply.RawReason);
                        continue;
                    }
                    int miners=quote.Count(p=>p.desc.veinMiner || p.desc.oilMiner || p.desc.minerType==EMinerType.Water);
                    int veins=quote.Where(p=>p.desc.veinMiner).Sum(p=>p.paramCount);
                    int score=miners;
                    Log(name+group+" miners="+miners+" veins="+veins+" "+supply.RawReason);
                    if(score>best || score==best && parts!=null && quote.Length<parts.Length)
                    {
                        best=score;
                        parts=quote; stand=pad.Stand;
                    }
                    // RawPad already quotes a second seep and pays for grid
                    // extensions or local turbines. Try several powered sites.
                    if(best>0 && (item!=1007 || name!="Ore1007" || !HasReader ||
                        GameMain.history.TechUnlocked(1522) || best>=2 || tried>=5)) yield break;
                }
                if(best>0) yield break;
                if(item==1007 && main>0)
                {
                    phase="survey";
                    orePlan=PlanWells(budget,main,sources).GetEnumerator();
                    oreMs=orePeak=0;
                    yield break;
                }
                throw new ProductionSiteUnavailable("no raw inlet groups="+groups+" checked="+tried);
            }
            private bool ReadyTower(int id)
            {
                if(ImportAvailable(id)>0) return true;
                bool pls=id==Planetary;
                if(!pls && (ImportAvailable(1107)<40 || ImportAvailable(1206)<40)) return false;
                return ImportAvailable(1103)>=40 && ImportAvailable(1106)>=40 && ImportAvailable(1303)>=40 && ImportAvailable(1206)>=20;
            }
            private bool ImportAccess
            {
                get { return name=="Ships" || name=="ImportShips" || name=="MineFleet" || name=="Landing" || ImportScale.IsRow(name); }
            }
            // Everything the network holds, demand slots of the labs included.
            internal long Stored(int item)
            {
                return owned.Sum(h=>h.storage.Where((s,i)=>s.itemId==item && !PrivateSlot(h,i)).Sum(s=>(long)s.count));
            }
            private bool ColliderAccess
            {
                get { return name=="Strange" || name=="Deuterium" || name!=null && name.StartsWith("LaunchDeuterium",StringComparison.Ordinal); }
            }
            private long ImportAvailable(int item) { return Available(item,true); }
            private long Available(int item) { return Available(item,ImportAccess); }
            private long Available(int item,bool useReserve)
            {
                if(f==null || actor==null) return 0;
                if(pricing==null) return CountAvailable(item,useReserve);
                long key=(long)item*4+(useReserve ? 1 : ColliderAccess ? 2 : 0);
                long count;
                if(!pricing.Counts.TryGetValue(key,out count))
                    pricing.Counts[key]=count=CountAvailable(item,useReserve);
                return count;
            }
            private long CountAvailable(int item,bool useReserve)
            {
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                bool planning=pricing!=null && !indexStops && job==null;
                long count=RemoteIndustry.Spendable(actor,item);
                long lookupAt=System.Diagnostics.Stopwatch.GetTimestamp();
                var reserves=FactoryStock.CountBoxes(f,item,planning);
                TraceDetail(indexStops ? ".mall.boxes" : "plan.mall.boxes",lookupAt);
                long sumAt=System.Diagnostics.Stopwatch.GetTimestamp();
                count+=removalStores.Count==0 ? MallStock.CountReserves(f,item,null,reserves) :
                    MallStock.CountReserves(f,item,RemovalBox,reserves)+RemovalBoxes()[item].Sum(b=>(long)b.PickupCount(f));
                TraceDetail(indexStops ? ".mall.count" : "plan.mall.count",sumAt);
                if(indexStops && (phase=="orbit" || phase=="fleet")) TraceDetail(".mall",began);
                else TraceStep(indexStops ? (phase=="place" ? "place.mall" : "kit.mall") : "plan.mall",began);
                foreach(var h in Stops(item))
                {
                    if(h==null || h.storage==null) continue;
                    BlockRecord pending;
                    if(removalStores.TryGetValue(h.entityId,out pending))
                    {
                        // The network lives on supply slots. The other slots of such a
                        // tower serve kits only, see RemovalBanks.
                        if(!ParkedStore(h.entityId) && RemovalTower(h,pending))
                            foreach(var slot in h.storage)
                                if(slot.itemId==item && slot.localLogic==ELogisticStorage.Supply) count+=RemoteOreStation.Unreserved(slot);
                        continue;
                    }
                    foreach(var s in h.storage)
                    {
                        if(s.itemId!=item || !(s.localLogic==ELogisticStorage.Supply || useReserve && h==importBank ||
                            ColliderAccess && !useReserve && h==colliderBank)) continue;
                        if(PrivateItem(h,item) || !PlayerStock.Allowed(f,h.entityId,item)) break;
                        count+=RemoteOreStation.Unreserved(s);
                    }
                }
                return count;
            }
            private readonly Dictionary<string,long> postponed=new Dictionary<string,long>();
            private readonly Dictionary<string,Dictionary<int,int>> kitNeeds=new Dictionary<string,Dictionary<int,int>>();
            private long waitUntil,lastPostponed=-600;
            private bool waitExpired,buyMissing;
            private int stoneMines;
            private static readonly int[] WorkshopParts={Planetary,Drone,2203,2201,2301,2302,2303,2304,2308,2309,2901,2012};
            private StorageComponent WorkshopBox(int i)
            {
                var fs=f.factoryStorage;
                if(i>=fs.storageCursor || i>=fs.storagePool.Length) return null;
                var box=fs.storagePool[i];
                return box!=null && box.id==i && box.grids!=null && box.entityId>0 && box.entityId<f.entityCursor &&
                    f.entityPool[box.entityId].storageId==i && AutoBuilder.LogisticsBench.Reserved(f,box.entityId) ? box : null;
            }
            private IEnumerable<int> WorkshopSteps(List<int> boxes)
            {
                int stop=Math.Min(f.factoryStorage.storageCursor,f.factoryStorage.storagePool.Length);
                for(int i=1;i<stop;i++)
                {
                    if(WorkshopBox(i)!=null) boxes.Add(i);
                    if(i%64==0) yield return 0;
                }
            }
            private List<int> WorkshopBoxes()
            {
                var boxes=new List<int>();
                foreach(int step in WorkshopSteps(boxes)) { }
                return boxes;
            }
            private long KitStock(int id)
            {
                if(f==null || f.transport==null) return 0;
                long n=Available(id)+RemovalBanks(id);
                if(name=="Fusion" && id==1124) n+=TubeStock();
                if((name=="GasFleet" || name=="Fusion") && id==1107) n+=imports.AlloyReserve();
                if(RowBanks(id))
                    foreach(var h in owned)
                        for(int i=0;h!=null && h.storage!=null && i<h.storage.Length;i++)
                            if(h.storage[i].itemId==id) n+=RowBank(h,i);
                // The workshop itself hands these finished parts to an
                // accepted order. Its paid output boxes are excluded from
                // ordinary mall pickups, so quote them separately.
                if(Array.IndexOf(WorkshopParts,id)>=0 && f.factoryStorage!=null && f.factoryStorage.storagePool!=null)
                {
                    var benches=pricing==null ? WorkshopBoxes() :
                        pricing.Workshop ?? (pricing.Workshop=WorkshopBoxes());
                    foreach(int i in benches)
                    {
                        var box=WorkshopBox(i);
                        if(box!=null && !RemovalBox(box.entityId) && PlayerStock.Allowed(f,box.entityId,id)) n+=box.GetItemCount(id);
                    }
                }
                for(int i=0;i<2;i++)
                {
                    var h=i==0 ? depot : hub;
                    if(h==null || h.storage==null) continue;
                    if(PrivateItem(h,id) || removalStores.ContainsKey(h.entityId)) continue;
                    bool ours=owned.Contains(h);
                    if(ours ? h!=depot : f.transport.GetStationComponent(h.id)!=h || !PlayerStock.Allowed(f,h.entityId,id)) continue;
                    foreach(var s in h.storage)
                        if(s.itemId==id && (ours ? s.localLogic==ELogisticStorage.Demand : h==depot || s.localLogic==ELogisticStorage.Supply))
                            n+=RemoteOreStation.Unreserved(s);
                }
                return n;
            }
            private bool QuickForge(int item,int units)
            {
                return AutoBuilder.FabricationRecipes(GameMain.history,item,false).Any(r=>r.Handcraft &&
                    r.Output>0 && (long)r.Duration*((units+r.Output-1)/r.Output)<3600);
            }
            // The opening has one ship and no spare parts. Waiting there only
            // idles the builder, so the rule starts with the study row.
            internal bool NetworkPart(int item)
            {
                return HasReader && feeds.Contains(item) && !imports.MakingMetal(item);
            }
            internal bool WaitForStock(int id,int units)
            {
                if(buyMissing || !NetworkPart(id)) return false;
                var layout=Repairing && repairing!=null ? repairing.Get("layout") : null;
                if(layout!=null && layout.Get("stockTried")!=null) return false;
                if(waitUntil==0) waitUntil=GameMain.gameTick+(name=="Wind" ? 72000 : 10800);
                if(GameMain.gameTick>=waitUntil)
                {
                    waitExpired=true;
                    kitNeeds[name]=new Dictionary<int,int>{{id,units}};
                }
                return true;
            }
            private void Postpone()
            {
                long now=GameMain.gameTick;
                if(taps!=null && link<taps.Count && FactoryStock.Foreign(f,taps[link].Value)) tapped[taps[link].Value]=now+7200;
                if(!postponed.ContainsKey(name)) postponed[name]=now;
                // A plan that ignores the cooldown must not repeat its
                // site survey in every tick.
                bool again=now-lastPostponed<600;
                lastPostponed=now;
                cooldown[name]=now+7200;
                Log("kit short "+name+" "+string.Join(",",kitNeeds[name].Select(p=>
                    p.Key+"="+p.Value+"/"+KitStock(p.Key))));
                next=now+(again ? 120 : 1);
                End("waiting for parts");
            }
            private bool KitReady(Dictionary<int,int> kit)
            {
                // No row can be placed before its power, and a postponed
                // field is simply chosen again in the next tick.
                if(!HasReader || name=="Wind") { kitNeeds.Remove(name); return true; }
                long first;
                if(postponed.TryGetValue(name,out first) && GameMain.gameTick-first>=72000)
                {
                    Log("kit timeout "+name);
                    buyMissing=true;
                    kitNeeds.Remove(name);
                    // The builder buys the rest itself. If that fails too,
                    // the next wait must not hold it up again at once.
                    postponed[name]=GameMain.gameTick;
                    return true;
                }
                var stock=new Dictionary<int,int>();
                var recipes=new Dictionary<int,FabricationPlan.Recipe[]>();
                var planner=new FabricationPlan(id=>{
                    if(NetworkPart(id)) return 0;
                    int count;
                    if(!stock.TryGetValue(id,out count)) stock[id]=count=(int)Math.Min(int.MaxValue,KitStock(id));
                    return count;
                },id=>{
                    FabricationPlan.Recipe[] choices;
                    if(!recipes.TryGetValue(id,out choices))
                        recipes[id]=choices=AutoBuilder.FabricationRecipes(GameMain.history,id,true).ToArray();
                    return choices;
                },NetworkPart,true);
                var missing=new Dictionary<int,int>();
                long began=System.Diagnostics.Stopwatch.GetTimestamp();
                var work=planner.Build(kit);
                TraceStep("kit.fabrication",began);
                foreach(var w in work)
                {
                    if(w.Recipe!=null || !NetworkPart(w.Item)) continue;
                    int shortBy=w.Units-(int)Math.Min(w.Units,KitStock(w.Item));
                    if(shortBy>0 && !QuickForge(w.Item,shortBy)) missing[w.Item]=w.Units;
                }
                if(missing.Count>0)
                {
                    kitNeeds[name]=missing;
                    Postpone();
                    return false;
                }
                kitNeeds.Remove(name);
                return true;
            }
            private HashSet<int> KitShortages()
            {
                var result=new HashSet<int>();
                var stock=new Dictionary<int,long>();
                foreach(var request in kitNeeds.Values)
                foreach(var p in request)
                {
                    long held;
                    if(!stock.TryGetValue(p.Key,out held)) stock[p.Key]=held=KitStock(p.Key);
                    if(colliderBank!=null && colliderBank.storage!=null && !ColliderAccess)
                        held+=colliderBank.storage.Where(s=>s.itemId==p.Key).Sum(s=>(long)RemoteOreStation.Unreserved(s));
                    if(held<p.Value) result.Add(p.Key);
                }
                return result;
            }
            private void Build()
            {
                var quote=new StockQuote();
                // Only an unpaid ordinary row can be dropped like a site survey.
                // Recheck clearance and each workshop slot after the last yield.
                if(HasReader && row!=null && name!="Wind" && conversion==null && salvage==null && !growing && !onHub &&
                    endPlans==null && project==null && f.factoryStorage!=null && f.factoryStorage.storagePool!=null &&
                    f.factoryStorage.storageCursor>64 && PlayerStock.SliceHome(f))
                {
                    quote.Workshop=new List<int>();
                    PlaceLater(WorkshopSteps(quote.Workshop),()=>PriceKit(quote));
                    ((PlacementCursor)windPlan).ValidKit=KitValid;
                    return;
                }
                PriceKit(quote);
            }
            private bool KitValid()
            {
                return parent.Blocks==this && parent.factory==f && f.factoryStorage!=null &&
                    f.factoryStorage.storagePool!=null && Standing(hub);
            }
            private void PriceKit(StockQuote quote)
            {
                PriceKit(quote,QuoteKit);
            }
            private void PriceKit(StockQuote quote,Action price)
            {
                var prior=pricing;
                pricing=quote;
                indexStops=true;
                try { price(); }
                finally { pricing=prior; stops=null; indexStops=false; }
            }
            private void QuoteKit()
            {
                if(conversion!=null && conversion.PaidRail!=null)
                {
                    var bill=new Dictionary<int,int>();
                    if(parts.Length>0) bill[2313]=parts.Length;
                    if(Drones>0) bill[Drone]=Drones;
                    if(bill.Count==0) FitCoaters();
                    else if(KitReady(bill)) Start(new AutoBuilder(bill,name,FactoryStock.In(f)),"kit");
                    return;
                }
                long siteAt=System.Diagnostics.Stopwatch.GetTimestamp();
                if(salvage!=null) Log(name+" recovery quote="+string.Join(",",salvage));
                if(name!="Wind" && HitsPlot(name,parts))
                {
                    // A vein cannot move, a planned lot can.
                    if(!Raw) throw new ProductionSiteUnavailable("launch plot");
                    YieldPlots(parts);
                }
                if(!MuzzleClearance.Layout(f,parts,salvage==null ? null : new HashSet<int>(salvage)))
                    throw new ProductionSiteUnavailable("muzzle clearance");
                if(salvage==null ? !ConstructionClearance.Fits(f,parts) :
                    !ConstructionClearance.FitsAfterRecovery(f,parts,new HashSet<int>(salvage),false))
                    throw new ProductionSiteUnavailable("clearance");
                TraceStep("kit.clearance",siteAt);
                if(PlayerStock.SliceHome(f))
                {
                    var quote=new StockQuote {Workshop=pricing.Workshop};
                    int revision=GroundNews.Revision(f),terrain=GroundNews.Terrain(f);
                    var area=new GroundNews.Bounds();
                    area.Include(f,parts);
                    PlaceLater(Enumerable.Empty<int>(),()=>{
                        if((terrain!=GroundNews.Terrain(f) || area.TouchedSince(f,revision)) &&
                            !(salvage==null ? ConstructionClearance.Fits(f,parts) :
                                ConstructionClearance.FitsAfterRecovery(f,parts,new HashSet<int>(salvage),false)))
                            throw new ProductionSiteUnavailable("clearance");
                        PriceKit(quote,QuoteBill);
                    });
                    ((PlacementCursor)windPlan).ValidKit=KitValid;
                    return;
                }
                QuoteBill();
            }
            private void QuoteBill()
            {
                var kit=parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
                if(imports.Protect(kit)) { End("titanium reserve"); return; }
                if(name=="Landing") kit[5002]=imports.LandingShips;
                if(conversion!=null)
                {
                    int count=conversion.Addons.Length;
                    // One trip for launch and the next small set. Keep
                    // the extra paid buildings in the ordinary package.
                    if(conversion.Recipe.ID==83 && sprayRows.Any(t=>!t.Started && t.Recipe.ID==102) &&
                        Available(1103)>=4*(count+4) && Available(1301)>=2*(count+4) &&
                        Available(1302)>=2*(count+4) && Available(1401)>=2*(count+4)) count+=4;
                    kit[2313]=count;
                }
                else if((name=="Rocket" || name=="Component") && feeds.Contains(1143) &&
                    GameMain.history.ItemUnlocked(2313) && Available(2313)>=3)
                    kit[2313]=3;
                // Each cycle returns half as much again, so three cycles per
                // refinery are enough. A hundred meant a walk to six towers.
                if(name=="Crack") kit[1120]=(int)Math.Max(10,Math.Min(24,Available(1120)));
                if(name=="Recycle") kit[1114]=(int)Math.Max(10,Math.Min(48,Available(1114)));
                if(!growing && Drones>0) kit[Drone]=Drones;
                if(ImportScale.IsRow(name)) kit[5002]=imports.RowShips;
                if(name=="Wind" && kit.ContainsKey(2203))
                {
                    // Start with one physical pickup of the field's bill.
                    // The normal builder still prices any shortfall.
                    int due=kit[2203]-RemoteIndustry.Spendable(actor,2203);
                    var bank=due>0 ? Stock(2203) : null;
                    if(bank!=null)
                    {
                        int slot=Array.FindIndex(bank.storage,s=>s.itemId==2203);
                        if(slot>=0 && RemoteOreStation.Unreserved(bank.storage[slot])>=due &&
                            ReactorFuel.Room(actor.package,LDB.items.Select(2203))>=due)
                        {
                            if(!Near(bank)) { phase="turbines"; return; }
                            int n=RemoteOreStation.TakeAvailable(bank,actor,2203,due,slot);
                            Log("pickup 2203x"+n+" due="+due);
                        }
                    }
                    Log("turbine stock="+Available(2203)+" bill="+kit[2203]);
                }
                long quoteAt=System.Diagnostics.Stopwatch.GetTimestamp();
                Log(name+" missing="+string.Join(",",kit.Select(p=>new {p.Key,Need=Math.Max(0,p.Value-Available(p.Key))})
                    .Where(p=>p.Need>0).Select(p=>p.Key+"x"+p.Need))+
                    " stock="+string.Join(",",new[]{1103,1106,1107,1123,1204,1206,1303,2103,5001}.Select(i=>i+"x"+Available(i))));
                Log(name+" fits parts="+parts.Length+" bill="+string.Join(",",kit.Select(p=>p.Key+"x"+p.Value)));
                TraceStep("kit.stock",quoteAt);
                bool ready=KitReady(kit);
                TraceStep("kit quote",quoteAt);
                if(!ready) return;
                long stockAt=System.Diagnostics.Stopwatch.GetTimestamp();
                var sources=FactoryStock.In(f);
                TraceStep("kit.sources",stockAt);
                Start(new AutoBuilder(kit,name,sources),"kit");
                TraceStep("kit sources",stockAt);
                failedSurveys.Clear();
            }
            // A station can have received freight by the time its last
            // belt comes online. Resume at the first unfinished step.
            private int configured;
            private bool supplied;
            private long resumeSetup,setupGeneration;
            private bool SameTower()
            {
                return dock!=null && dock.id>0 && dock.id<f.transport.stationCursor &&
                    f.transport.stationPool[dock.id]==dock && dock.entityId>0 && dock.entityId<f.entityCursor &&
                    f.entityPool[dock.entityId].stationId==dock.id &&
                    FactoryStock.Generation(f,dock.entityId)==setupGeneration;
            }
            private void SupplyHub()
            {
                if(name=="MineInlet")
                {
                    imports.OpenOreSlots();
                    hubReady=true;
                    FactoryStock.Changed(f);
                    return;
                }
                for(int i=0;i<hub.storage.Length;i++)
                {
                    var s=hub.storage[i];
                    if(PrivateSlot(hub,i) || s.itemId!=1003 && s.itemId!=1004 || imports.DisabledOreSlot(hub,i)) continue;
                    f.transport.SetStationStorage(hub.id,i,s.itemId,Math.Max(1200,s.max),
                        ELogisticStorage.Supply,ELogisticStorage.Demand,actor);
                }
                hub.deliveryDrones=100;
                RememberSettings(hub);
                hubReady=true;
            }
            private void Setup()
            {
                if(!SameTower() || !Standing(dock)) throw new ProductionSiteUnavailable("paid station gone");
                if(name=="Import" && !hubReady)
                {
                    if(!Near(hub)) return;
                    SupplyHub();
                }
                if(!Near(dock)) return;
                if(conversion!=null)
                {
                    if(MissingHeads(conversion).Length>0)
                        throw new ProductionSiteUnavailable("spray socket changed");
                    int port=row.Filters.Single().Key.inputFromSlot;
                    int belt=dock.slots[port].beltId;
                    if(configured==0 && (belt<=0 || !StationFeed.OutputPort(f,dock,port,belt,0)))
                        throw new ProductionSiteUnavailable("spray outlet changed");
                }
                if(!onHub && configured==0 && dock.storage.Where((s,k)=>!PrivateSlot(dock,k)).Any(s=>s.itemId!=0 || s.count!=0))
                    throw new ProductionSiteUnavailable("new station no longer empty");
                if(!onHub)
                {
                    var pc=f.powerSystem.consumerPool;
                    pc[dock.pcId].workEnergyPerTick=ImportStationPower.MinimumCharge(LDB.items.Select(TowerItem).prefabDesc);
                    dock.SetPCState(pc);
                    // A full drone load can exceed all spare gas on a
                    // single refinery. Let the two collider rows collect
                    // smaller loads without disturbing other buyers.
                    dock.deliveryDrones=name=="Study" || name=="SprayBase" || name=="Spray" || conversion!=null ? 10 :
                        PlayerStock.Grown(f) ? EqualLoad : name=="Deuterium" || name=="Strange" ? 30 : 100;
                    if(GeneratorRow(name)) dock.deliveryDrones=10;
                }
                if(name=="Landing") { imports.Commission(); End("done"); return; }
                for(int i=configured;i<items.Length;i++)
                {
                    int id=items[i];
                    bool buys=row!=null && row.Inputs.ContainsKey(id) && !row.Products.ContainsKey(id);
                    int cap=row==null ? 200 : (int)Math.Ceiling(buys ? 4*row.Inputs[id]+2*GameMain.history.logisticDroneCarries :
                        10*row.Products[id]);
                    if(taps!=null) cap=600;
                    if(name=="Kits") cap=id==1206 ? 80 : 160;
                    if(name=="ColliderBank") cap=id==1107 ? 60 : id==1125 ? 100 : 250;
                    if(name=="ImportReserve") cap=id==1206 ? 40 : id==1303 ? 140 : id==1107 ? 120 : 100;
                    if(name=="Spray" || name=="SprayBase") cap=id==1143 ? 400 : 100;
                    if(name=="WindKits") cap=buys ? Math.Min(300,cap) : Math.Max(400,cap);
                    if(name=="Alloy" && id==1107) cap=240;
                    // One flight's worth. The rest of the alloy builds the
                    // towers of the same collectors.
                    if(name=="Boosters") cap=buys ? 60 : 100;
                    // A full ten-minute collider buffer binds thousands
                    // of hydrogen while the first Red and Casimir rows wait.
                    if(name=="Deuterium" && (id==1120 || id==1121))
                        cap=Math.Min(cap,id==1120 ? 600 : 480);
                    if(name=="Casimir" && id==1120) cap=Math.Min(cap,400);
                    if(name=="Drones" && id==1303) cap=100;
                    if(name=="Depot" && id==Drone) cap=100;
                    if(name=="RefineryKits" || name=="Exciters" || name=="Bricks" || name=="Prisms")
                        cap=buys ? Math.Min(cap,150) : 100;
                    if(name=="Heat" || name=="Heat2") cap=id==1114 ? 100 : 300;
                    if(name=="Graphene" && id==1109) cap=Math.Min(cap,600);
                    if(name=="Graphene" && id==1120 && !buys) cap=5000;
                    if((name=="Acid" || name=="Plastic" || name=="Plastic2") && id==1114) cap=Math.Min(cap,400);
                    // A short titanium shipment must also reach the
                    // nanotubes and crystals while the last rows warm up.
                    if(id==1106 && buys && (name=="TiGlass" || name=="TiCrystal" || name=="Alloy"))
                        cap=Math.Min(cap,Math.Max(100,2*GameMain.history.logisticDroneCarries));
                    if(name=="Study") cap=300;
                    // A full by-product stops the refinery. It gets all the
                    // room of the tower. Deuterium must not hoard hydrogen.
                    if(!buys && (id==1114 && row!=null && row.Inputs.ContainsKey(1007) || id==1109 && name=="Crack")) cap=5000;
                    if(id==1121 && (!buys || name=="Strange")) cap=Math.Min(cap,buys ? 300 : 600);
                    // Each drone binds two processors. The ships need them first.
                    bool scarce=id==Drone && !buys && Fleet<10;
                    if(scarce) { cap=40; lean=dock; }
                    // Labs that wait for one colour must not stop the rows of
                    // the others. Coils and circuits bind the copper which
                    // the processors need while the rows start up.
                    if(!buys && id>=6001 && id<=6005) cap=5000;
                    if(!buys && (id==1202 || id==1301)) cap=Math.Min(cap,1500);
                    cap=LaunchLimit(id,buys,cap);
                    if(name=="Fusion") cap=100;
                    // At 45 rods/min the old 100 deuterium slot spanned
                    // just 13 seconds including inbound orders. Keep the
                    // study valve and allow one minute of drone traffic.
                    if(name=="Rod" && id==1121 && GameMain.history.TechUnlocked(1416)) cap=450;
                    if(conversion!=null) cap=Math.Max(20,(onHub ? 2 : 1)*GameMain.history.logisticDroneCarries);
                    int slot=onHub ? Array.FindIndex(dock.storage,s=>s.itemId==0) : i;
                    if(PrivateItem(dock,id)) throw new ProductionSiteUnavailable("player slot");
                    if(PrivateSlot(dock,slot) || !onHub && slot<dock.storage.Length && dock.storage[slot].itemId!=0)
                        slot=Enumerable.Range(0,dock.storage.Length).Where(k=>!PrivateSlot(dock,k) &&
                            dock.storage[k].itemId==0).DefaultIfEmpty(-1).First();
                    if(slot<0 || slot>=dock.storage.Length) throw new ProductionSiteUnavailable("no slot");
                    if(buys && ImportScale.IsRow(name)) imports.Demand(slot,id);
                    else f.transport.SetStationStorage(dock.id,slot,id,Math.Min(5000,Math.Max(conversion!=null || name=="Kits" || name=="ImportReserve" || name=="ColliderBank" || scarce ? 1 : 100,cap)),
                        project!=null && buys ? ELogisticStorage.Demand : InletMode(id,buys),ELogisticStorage.None,actor);
                    RememberSettings(dock);
                    configured=i+1;
                }
                FactoryStock.Changed(f);
                if(!supplied && (name=="Crack" || name=="Recycle"))
                {
                    int inc,loop=name=="Crack" ? 1120 : 1114;
                    int n=actor.package.TakeItem(loop,Math.Min(loop==1120 ? 24 : 48,RemoteIndustry.Spendable(actor,loop)),out inc);
                    // Without a primer the row waits for a drone load.
                    int accepted=n>0 ? dock.AddItem(loop,n,inc) : 0;
                    if(accepted<n) actor.package.AddItemStacked(loop,n-accepted,(int)((long)inc*(n-accepted)/n),out inc);
                    Log((loop==1120 ? "cracking" : "reforming")+" primed "+accepted);
                }
                if(!supplied && (name=="Import" || ImportScale.IsRow(name))) imports.Dispatch();
                if(!supplied && name=="Crystal") imports.ReserveContainers(dock);
                if(!supplied && name=="Deuterium") ReserveTubes();
                supplied=true;
                Log(name+" online id="+dock.id+" elapsed="+(GameMain.gameTick-start));
                if(row!=null)
                {
                    if(!filtered) { Filter(); filtered=true; }
                    if(conversion!=null)
                    {
                        conversion.Started=true;
                        used.Accumulate(1143,SprayLoad(conversion));
                        Log(name+" fitted buyer="+conversion.Buyer.id+" entities="+string.Join(",",conversion.Entities)+
                            " receipts="+conversion.Receipts+" elapsed="+(GameMain.gameTick-start));
                        End("done"); return;
                    }
                    RegisterPad(); ReleasePlot(name); failures=0; End("done");
                }
                else
                {
                    int loaded=Load(actor,dock,LDB.items.Select(TowerItem).prefabDesc.stationMaxDroneCount,Drones);
                    RememberSettings(dock);
                    Log(name+" drones="+loaded);
                    if(Raw)
                    {
                        if(parts.Any(p=>p.desc.veinMiner || p.desc.oilMiner)) WatchInlet();
                        BeginReceipt(); installed.Add(name); RegisterProducer(); FinishReceipt(new[]{items[0]}); AddFeed(items[0]); End("paid inlet "+items[0]); return;
                    }
                    retryPads[name]=dock; phase="export";
                }
            }
            private PlacementCursor exportPlan;
            private bool PlanLink(IEnumerable<int> steps,Action finish)
            {
                exportPlan=new PlacementCursor(this,steps,finish);
                phase="wind";
                return true;
            }
            private void BeginExport(IEnumerable<int> steps)
            {
                exportPlan=new PlacementCursor(this,steps,()=>{
                    if(job==null && phase=="export") { failures=0; End("done"); }
                });
                exportPlan.MoveNext();
            }
            // Only a completed quote passes a builder to Start. Keep the
            // candidate order and retry just the disturbed corridor.
            private IEnumerable<int> LinkSteps(StationComponent h,int item,MallStock.Box box,SurfaceOutlet tail,
                bool extend,SurfaceSupply.LinkQuote quote)
            {
                bool pump=box==null && tail==null;
                int source=pump ? 0 : box!=null ? box.Entity : tail.EntityId;
                var foreign=tail==null ? null : tail.SharedEnd;
                long serial=pump ? 0 : FactoryStock.Generation(f,source);
                int restarts=0,work=0;
                long began=GameMain.gameTick;
                while(Standing(h))
                {
                    // Even a candidate with no usable socket has setup cost.
                    yield return 1;
                    if(!Standing(h)) break;
                    if(foreign!=null && !foreign.Open(f)) yield break;
                    if(!pump && foreign==null && (serial<=0 || FactoryStock.Generation(f,source)!=serial ||
                        !PlayerStock.CanConnect(f,source,item))) yield break;
                    int revision=GroundNews.Revision(f);
                    int live=f.entityCount,ghosts=f.prebuildCount;
                    var pos=f.entityPool[h.entityId].pos;
                    quote.Path=null;
                    quote.Area=new GroundNews.Bounds();
                    quote.Area.Include(pos);
                    if(pump)
                    {
                        float radius=actor.mecha.buildArea+6;
                        quote.Area.Include(pos+Vector3.up*radius);
                        quote.Area.Include(pos-Vector3.up*radius);
                    }
                    else quote.Area.Include(f.entityPool[source].pos);
                    var map=SurfaceSupply.ForLink(f.planet,tail,pump);
                    var steps=pump ? map.PumpSteps(h,item,extend,quote) :
                        map.ExportSteps(h,item,box,tail,null,quote);
                    bool retry=false;
                    foreach(int step in steps)
                    {
                        work++;
                        yield return step;
                        if(!Standing(h)) break;
                        if(!pump && (foreign==null ? FactoryStock.Generation(f,source)!=serial : !foreign.Same(f))) yield break;
                        int current=GroundNews.Revision(f);
                        // A headless factory may have no construction hooks.
                        if(current==0 ? f.entityCount!=live || f.prebuildCount!=ghosts :
                            current!=revision && quote.Area.TouchedSince(f,revision))
                        { if(restarts>=3 && (foreign!=null || GameMain.gameTick-began>=18000)) yield break; retry=true; restarts++; break; }
                        revision=current;
                    }
                    if(!retry) break;
                }
                if(quote.Job!=null && box!=null && (item<6001 || item>6005) && MayLend(f,box) &&
                    FactoryStock.BoxRate(f,source)<=0)
                {
                    int held,capacity;
                    if(box.ProductCapacity(box.Find(f),LDB.items.Select(item).StackSize,out held,out capacity))
                        Log("full box lends entity="+source+" item="+item+" held="+held+" capacity="+capacity+" for=pad");
                }
                Log(name+" belt item="+item+" source="+source+" steps="+work+" ticks="+(GameMain.gameTick-began)+
                    " restarts="+restarts+" found="+(quote.Job!=null));
            }
            private void Export()
            {
                if(taps!=null) { ExportTaps(); return; }
                BeginExport(ExportRoutes());
            }
            private IEnumerable<int> ExportRoutes()
            {
                while(link<items.Length)
                {
                    int id=items[link];
                    bool powerMissing=BoxPowerMissing(id);
                    var pos=f.entityPool[dock.entityId].pos;
                    if((id==1006 || id==1005) && surveyedLink!=link)
                    {
                        surveyedLink=link;
                        phase="survey";
                        orePlan=MixedInlet(id).GetEnumerator();
                        oreMs=orePeak=0;
                        yield break;
                    }
                    if(id==1000)
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        foreach(int step in LinkSteps(dock,id,null,null,false,quote)) yield return step;
                        powerMissing|=quote.PowerMissing;
                        if(quote.Job!=null) { Start(quote.Job,"export"); yield break; }
                    }
                    foreach(var b in Boxes(id).Where(b=>id!=1006 && (f.entityPool[b.Entity].pos-pos).sqrMagnitude<160*160)
                        .OrderBy(b=>(f.entityPool[b.Entity].pos-pos).sqrMagnitude))
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        foreach(int step in LinkSteps(dock,id,b,null,false,quote)) yield return step;
                        powerMissing|=quote.PowerMissing;
                        if(quote.Job!=null) { tapping=b.Entity; Start(quote.Job,"export"); yield break; }
                    }
                    var tails=new List<SurfaceOutlet>();
                    int examined=0;
                    foreach(var o in FactoryStock.In(f))
                    {
                        if(++examined%32==0) yield return 1;
                        if(IsSurplus(id,o)) tails.Add(o);
                    }
                    foreach(var tail in tails.OrderBy(o=>(o.Position-pos).sqrMagnitude))
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        foreach(int step in LinkSteps(dock,id,null,tail,false,quote)) yield return step;
                        powerMissing|=quote.PowerMissing;
                        if(quote.Job!=null) { Start(quote.Job,"export"); yield break; }
                    }
                    if(id==1007)
                    {
                        var quote=new SurfaceSupply.LinkQuote();
                        foreach(int step in LinkSteps(dock,id,null,null,false,quote)) yield return step;
                        powerMissing|=quote.PowerMissing;
                        if(quote.Job!=null) { Start(quote.Job,"export"); yield break; }
                    }
                    if(powerMissing) Log("route skipped item="+id+" cause=power");
                    else
                    {
                        Log("no route "+id);
                        MissedRoute(id,true);
                    }
                    link++;
                }
                if(name=="GraphitePad" && !installed.Contains(name) || items.Any(i=>!feeds.Contains(i))) throw new ProductionSiteUnavailable("missing export");
            }
            internal void TraceDetail(string stage,long began)
            {
                if((System.Diagnostics.Stopwatch.GetTimestamp()-began)*1000>=8*System.Diagnostics.Stopwatch.Frequency)
                    TraceStep(stage[0]=='.' ? phase+stage : stage,began);
            }
            private void TraceStep(string stage,long began)
            {
                long ms=(System.Diagnostics.Stopwatch.GetTimestamp()-began)*1000/System.Diagnostics.Stopwatch.Frequency;
                if(ms<4) return;
                if(ms>=12 || name=="Need" || endPlans!=null || stage=="search finish" ||
                    stage=="plan" || stage=="kit" || stage=="place" || stage!=null && stage.IndexOf('.')>=0)
                {
                    string detail=(stage=="kit" || stage=="place") && job!=null ?
                        " detail="+stage+(job.ConstructionWork==null ? ".prepare" : ".construction")+" trip="+job.TripStep : "";
                    Log(name+" slow step="+stage+" ms="+ms+detail);
                }
            }
            private long nextRetire;
            private SurfaceWalk retireWalk;
            private bool RetirePickup(long now)
            {
                if(retireWalk!=null && SurfaceWalk.Pending(ref retireWalk,now)) return true;
                if(now<nextRetire || AutomationActor.Away || !PlayerStock.Active(f)) return false;
                nextRetire=now+180;
                foreach(var line in lines.ToArray())
                {
                    int id=PlayerStock.Retiring(f,line);
                    if(id<=0 || !Marked(id) || f.entityPool[id].inserterId<=0) continue;
                    bool walking;
                    try
                    {
                        if(!TakeDown(id,out walking))
                        {
                            if(walking) { retireWalk=removalWalk; removalWalk=null; nextRetire=now; }
                            return walking || stowCause!=null;
                        }
                    }
                    catch(ProductionSiteUnavailable) { nextRetire=now+3600; return false; }
                    Log("end sorter retired entity="+line.Get("tail").I[0]+" sorter="+id);
                    if(lines.Contains(line)) GiveWay(line,true);
                    return true;
                }
                return false;
            }
            private void RetryWait(bool stop)
            {
                if(!Running) return;
                if(stop) { Fail("no progress"); return; }
                if(exportPlan!=null && job==null) { End("replan stalled link"); return; }
                if(route!=null) { route.Dispose(); route=null; }
                resumeSetup=0; next=GameMain.gameTick;
                if(waitUntil!=0) { waitUntil=0; buyMissing=true; }
            }
            internal bool Turn()
            {
                long now=GameMain.gameTick;
                if(!Safe())
                {
                    if((stowCause!=null || returnManifest) && !(stowBuild!=null && stowBuild.HasCommittedConstruction))
                    {
                        returnManifest=false; manifestRoom=0;
                        stowAfter=now+600;
                        StopStow();
                        Log("bag stow skipped reason=unsafe away="+AutomationActor.Away+" next="+stowAfter);
                    }
                    return false;
                }
                if(GameMain.isPaused) return false;
                if(repairing!=null)
                {
                    var layout=repairing.Get("layout");
                    if(layout!=null && layout.Get("keep")!=null && layout.Bytes.Length>0)
                    {
                        ApplyKeep(repairing,layout);
                        return true;
                    }
                }
                InspectParts();
                if(dock!=null && Standing(dock) && ChangedSlot(dock,settings[dock],7,5))
                { YieldSlot(dock,settings[dock],7,5); return true; }
                if(Running && JobWatch.Sample!=null)
                {
                    int id=items!=null && link>=0 && link<items.Length ? items[link] : 0;
                    var sample=JobWatch.Sample;
                    sample.Note(this,name,phase ?? "plan",id,start,RetryWait);
                    sample.Add(link); sample.Add(configured);
                    if(job==null) sample.Stock(dock,id,false);
                    if(now<resumeSetup) sample.Moving();
                }
                if(now%60==0) Widen();
                if(Running && (name=="MineFleet" || name=="GasFleet") && (phase=="kit" || phase=="manifest")) CompanionTransit.SaveCharge();
                try
                {
                    if(name=="MineFleet" && phase=="manifest" && stowCause!=null && Tidy(now)) return true;
                    if((!Running && !Walking || job!=null && (phase=="kit" || phase=="fleet" || phase=="manifest")) &&
                        parent.owner.Campaign.Controller.ServeMall(this,feeds,job,name)) return true;
                    if(!Running)
                    {
                        if(removalWalk!=null)
                        {
                            try { if(SurfaceWalk.Pending(ref removalWalk,now)) return true; }
                            catch(ProductionSiteUnavailable ex)
                            {
                                if(removalWalk!=null) removalWalk.Dispose();
                                removalWalk=null;
                                if(setupWalk) Log("repair setup walk skipped "+ex.Message);
                                else if(walkOwner!=null && suspended.ContainsKey(walkOwner)) RetryGap(walkOwner,ex.Message,walkIndex);
                                else if(removals.Contains(walkOwner)) RemovalUnreachable(walkOwner,ex.Message,now);
                            }
                            walkOwner=null; setupWalk=false;
                        }
                        if(returnManifest && stowCause==null)
                        {
                            returnManifest=false;
                            RequestRoom("manifest",0);
                        }
                        if(stowCause!=null)
                        {
                            if(retireWalk!=null && RetirePickup(now)) return true;
                            if(Tidy(now)) return true;
                        }
                        if(removals.Count>0 && RecycleRow(now)) return true;
                        if((retireWalk!=null || now>=nextRetire && sharedFeeds.Count>0) && RetirePickup(now)) return true;
                        if(suspended.Count!=0 && TryRepair(now)) return true;
                        // A new import tower feeds a row that already stands.
                        if(!hubReady && installed.Contains("Import"))
                        {
                            if(!SurfaceWalk.Pending(ref route,now) && Near(hub)) SupplyHub();
                            return true;
                        }
                        CheckLand(now);
                        if(now<next) return false;
                        if(forecastDue==now) return true;
                        if(HoldLaunchLand() && now-surveyStart<18000) return true;
                        next=now+(failedSurveys.Count>=5 ? 3600 : 600);
                        long began=System.Diagnostics.Stopwatch.GetTimestamp();
                        bool planned;
                        try { planned=Plan(); }
                        finally
                        {
                            if(planning==null && feeds.Contains(6005))
                            {
                                if(lastPlans.Count>=10) lastPlans.Dequeue();
                                lastPlans.Enqueue(name ?? "idle");
                            }
                        }
                        TraceStep("plan",began);
                        if(planning!=null) return true;
                        if(!planned) return false;
                        if(phase==null) Build();
                        return true;
                    }
                    bool walking=SurfaceWalk.Pending(ref route,now);
                    if((phase=="visit" || phase=="export") && !Standing(dock))
                        throw new ProductionSiteUnavailable("paid station gone");
                    if(exportPlan!=null) { exportPlan.MoveNext(); return true; }
                    if(walking) return true;
                    if(phase=="setup" && now<resumeSetup) return true;
                    if(phase=="survey") { AdvanceOre(); return true; }
                    if(phase=="wind") { AdvanceWind(); return true; }
                    if(phase=="recover") { AdvanceRecovery(); return true; }
                    if(phase=="coat") { AdvanceCoat(); return true; }
                    if(phase=="clear") { ClearSite(); return true; }
                    if(phase=="processors visit") { ReserveProcessors(); return true; }
                    if(phase=="turbines") { Build(); return true; }
                    if(phase=="수거" || phase=="운반") return MoveParcel();
                    if(phase=="inlet") return SetInlet();
                    if(phase=="collect") return CollectSiloLot();
                    if(phase=="visit")
                    {
                        if(!Near(dock)) return true;
                        int item=items[link];
                        if(PrivateItem(dock,item)) throw new ProductionSiteUnavailable("player slot");
                        if(!dock.storage.Any(s=>s.itemId==item))
                        {
                            int slot=Array.FindIndex(dock.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                            if(slot<0) throw new ProductionSiteUnavailable("no free slot");
                            f.transport.SetStationStorage(dock.id,slot,item,200,ELogisticStorage.Supply,ELogisticStorage.None,actor);
                        }
                        RememberSettings(dock);
                        phase="export";
                        Log(name+" reused pad="+dock.id);
                    }
                    if(phase=="orbit")
                    {
                        long began=System.Diagnostics.Stopwatch.GetTimestamp();
                        bool active;
                        indexStops=job!=null && PlayerStock.SliceHome(f);
                        try { active=imports.Orbit(); }
                        finally { stops=null; indexStops=false; }
                        TraceStep("orbit",began);
                        return active;
                    }
                    if(phase=="lifeline kit" && now-start>144000) { End("tower timeout"); return true; }
                    if(phase=="gas inlet") return imports.OpenGasInlet();
                    if(phase=="flight") return imports.Advance();
                    if(phase=="processors") { imports.PrepareFleet(fleetTarget); return true; }
                    if(job!=null && phase!="setup")
                    {
                        if(phase=="kit" && row!=null && now%60==0 && PlayerStock.Active(f) &&
                            !job.HasCommittedConstruction && job.CanPauseForDelivery &&
                            Schedule.Any(b=>b.Key==name && SharedProduct(b)))
                        { End("already supplied"); return true; }
                        if(Repairing && PlayerBuilding(repairing)) { DelayRepair(repairing,"player"); return true; }
                        long began=System.Diagnostics.Stopwatch.GetTimestamp();
                        indexStops=phase=="kit" || phase=="place" || phase=="fleet" && PlayerStock.SliceHome(f);
                        try { job.Tick(); }
                        finally { stops=null; indexStops=false; }
                        TraceStep(phase,began);
                        if(Repairing)
                        {
                            if(job.Complete) FinishRepair();
                            else if(waitExpired) RetryGap(repairing,"stock",repairIndices.FirstOrDefault());
                            return true;
                        }
                        if(waitExpired) { Postpone(); return true; }
                        if(now%3600==0) Log(Status.Replace("\n"," "));
                        if(!job.Complete) return true;
                        if(phase=="manifest" || phase=="fleet" || phase=="crew")
                        {
                            kitNeeds.Remove(name);
                            postponed.Remove(name);
                        }
                        if(phase=="lifeline kit") { End("tower ready"); return true; }
                        if(phase=="manifest") { ClearJob(); phase="flight"; return true; }
                        if(phase=="fleet")
                        {
                            ClearJob();
                            Dispatch();
                            return true;
                        }
                        if(phase=="crew")
                        {
                            ClearJob();
                            Crew();
                            return true;
                        }
                        if(phase=="kit")
                        {
                            postponed.Remove(name);
                            kitNeeds.Remove(name);
                            ClearJob();
                            if(salvage!=null) ClearSite();
                            else if(endPlans!=null)
                            {
                                var proof=new SurfaceSupply.LinkQuote{Site=parts,Area=new GroundNews.Bounds()};
                                var end=endPlans[0];
                                int revision=GroundNews.Revision(f);
                                PlaceLater(EndSearch(end,ProvePad(proof)),()=>{
                                    if(proof.Proven && end.Open(f) && !proof.Area.TouchedSince(f,revision))
                                    {
                                        KeepEnds(proof);
                                        Log("end site confirmed entity="+end.Entity+" port="+proof.Last.outputToSlot);
                                        PlaceCheckedKit(()=>end.Open(f) && !proof.Area.TouchedSince(f,revision));
                                    }
                                    else
                                    {
                                        PlayerStock.FailedRoute(f,end);
                                        End("end lost item="+end.Item+" entity="+end.Entity+" cause=route ticks="+end.SearchTicks);
                                    }
                                });
                            }
                            else PlaceKit();
                            return true;
                        }
                        if(phase=="coaters")
                        {
                            conversion.Receipts+=job.PaidBlockParts;
                            ClearJob(); phase="setup";
                            return true;
                        }
                        if(phase=="place")
                        {
                            Log(name+" native receipts="+job.PaidBlockParts+"/"+parts.Length);
                            if(name=="Wind")
                            {
                                FactoryStock.Changed(f);
                                marginAt=0;
                                imports.WindPaid();
                                End("paid turbines="+parts.Length);
                                return true;
                            }
                            if(onHub) dock=conversion==null ? hub : conversion.Feed;
                            else if(!growing)
                            {
                                int id=job.GetFacility(TowerItem);
                                if(id<=0 || FactoryStock.Generation(f,id)<=0) throw new ProductionSiteUnavailable("missing tower");
                                dock=f.transport.GetStationComponent(f.entityPool[id].stationId);
                                if(dock==null || dock.storage==null || dock.slots==null || dock.entityId!=id)
                                    throw new ProductionSiteUnavailable("missing tower");
                                owned.Add(dock);
                            }
                            if(name=="Kits" || name=="RefineryKits" && parts.Any(p=>p.item.ID==2101))
                            {
                                int box=job.GetFacility(2101);
                                if(box<=0) throw new ProductionSiteUnavailable("missing station bin");
                                var store=f.factoryStorage.storagePool[f.entityPool[box].storageId];
                                store.bans=store.size-1;
                            }
                            if(Raw)
                            {
                                RecordLanes();
                                foreach(int belt in job.GetFacilities(2001)) laneIds[belt]=items[0];
                                foreach(var unit in parts.Where(p=>p.desc.veinMiner || p.desc.oilMiner))
                                    oreReceipts[unit]=job.GetBuiltEntity(unit);
                            }
                            if(row!=null)
                            {
                                foreach(var pair in row.Belts) laneIds[job.GetBuiltEntity(pair.Key)]=pair.Value;
                                sprayMachines=row.Layout.Where(p=>SprayOrder.Contains(p.recipeId))
                                    .Select(job.GetBuiltEntity).ToArray();
                            }
                            SignParts();
                            RememberSettings(dock);
                    if(endPlans!=null && !onHub && !growing && row==null)
                        QueueRemoval(name,signedLayout.I,now+36000,dock.entityId);
                    if(name=="Fusion") fusionEntities=job.GetFacilities(2211).ToArray();
                            if(!growing) setupGeneration=FactoryStock.Generation(f,dock.entityId);
                            phase="setup";
                            Log(name+" built elapsed="+(now-start));
                            if(conversion!=null)
                            {
                                if(onHub && dock.storage.Any(a=>a.itemId==1143 && a.localLogic==ELogisticStorage.Demand))
                                    configured=1;
                                conversion.Feed=dock; conversion.Generation=setupGeneration;
                                conversion.PaidRail=row; conversion.Shared=onHub; conversion.Approach=stand;
                                FitCoaters();
                                return true;
                            }
                        }
                        else if(phase=="export")
                        {
                            int material=taps!=null ? taps[link].Key : items[link];
                            SignParts();
                            BeginReceipt();
                            RegisterTap(material,taps==null ? tapping : taps[link].Value);
                            if(Raw)
                            {
                                addedAt[material]=now;
                                attempts.Remove(name);
                                kitNeeds.Remove(name);
                                Log(name+" extended pad="+dock.id+" mineral="+material+" rate="+Supply(material));
                            }
                            FinishReceipt(new[]{material},true);
                        foreach(var r in removals.Where(r=>r.I[0]==dock.entityId).ToArray()) DropRemoval(r);
                            if(taps!=null) tapped[taps[link].Value]=long.MaxValue;
                            link++;
                            foreach(int belt in job.GetFacilities(2001)) laneIds[belt]=material;
                            if(tapping>0) { tapped[tapping]=long.MaxValue; tapping=0; }
                            if(name=="GraphitePad") installed.Add(name);
                            Log("connected "+material);
                            AddFeed(material);
                        }
                        // Retain paid entity IDs through the walk to the new pad.
                        if(phase!="setup" || row==null || row.LaunchTaps.Count==0) ClearJob();
                    }
                    if(phase=="limit" && name=="Drone stock")
                    {
                        if(f.transport.GetStationComponent(lean.id)==lean)
                        {
                            if(!Near(lean)) return true;
                            int at=Array.FindIndex(lean.storage,s=>s.itemId==Drone);
                            if(at>=0 && !PrivateSlot(lean,at)) f.transport.SetStationStorage(lean.id,at,Drone,300,
                                ELogisticStorage.Supply,ELogisticStorage.None,actor);
                        }
                        RememberSettings(lean);
                        lean=null;
                        End("raised");
                    }
                    else if(phase=="limit" && name=="Crack valve")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve && !Near(valve)) return true;
                        TurnCrack();
                        End(oilShut ? "closed" : "opened");
                    }
                    else if(phase=="limit" && name=="Reform valve")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve && !Near(valve)) return true;
                        TurnReform();
                        End(gasShut ? "closed" : "opened");
                    }
                    else if(phase=="limit" && name=="Wide inlet")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve && !Near(valve)) return true;
                        WidenInlet();
                        End("widened");
                    }
                    else if(phase=="limit" && name=="Prefer")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve)
                        {
                            if(!Near(valve)) return true;
                            valve.deliveryDrones=PlayerStock.Grown(f) ? EqualLoad : FirstLoad;
                            RememberSettings(valve);
                            Log("first served id="+valve.id+" row="+(flows.ContainsKey(valve) ? flows[valve].Key : "")+" load="+valve.deliveryDrones);
                        }
                        End("done");
                    }
                    else if(phase=="limit" && name=="Cube valve")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve && !Near(valve)) return true;
                        TurnCube();
                        End(cubeShut ? "closed" : "opened");
                    }
                    else if(phase=="limit" && name=="Valve")
                    {
                        if(f.transport.GetStationComponent(valve.id)==valve && !Near(valve)) return true;
                        TurnValve();
                        End(valveShut ? "closed" : "opened");
                    }
                    else if(phase=="limit")
                    {
                        if(!Near(heater)) return true;
                        // Hydrogen now makes casimir crystals and fuel rods.
                        // The other lane keeps burning surplus refined oil.
                        for(int i=0;i<heater.storage.Length;i++)
                        {
                            if(PrivateSlot(heater,i)) continue;
                            int fuel=heater.storage[i].itemId;
                            if(fuel==1120) f.transport.SetStationStorage(heater.id,i,fuel,Math.Max(100,heater.storage[i].count),
                                ELogisticStorage.None,ELogisticStorage.None,actor);
                            else if(fuel==1114) f.transport.SetStationStorage(heater.id,i,fuel,1000,
                                ELogisticStorage.Demand,ELogisticStorage.None,actor);
                        }
                        RememberSettings(heater);
                        trimmed=true;
                        End("limited");
                    }
                    else if(phase=="fleet") Dispatch();
                    else if(phase=="crew") Crew();
                    else if(phase=="setup" && growing) FinishGrowth();
                    else if(phase=="setup") Setup();
                    else if(phase=="export") Export();
                }
                catch(ProductionSiteUnavailable e)
                {
                    if(!e.CargoFull) Fail(e.Message);
                    else if(Repairing) RetryGap(repairing,"refund",repairIndices.FirstOrDefault());
                    else
                    {
                        long prior;
                        bool repeat=name!=null && refusedKit.TryGetValue(name,out prior) && now-prior<36000;
                        bool paid=job!=null && job.PaidBlockParts>0;
                        if(name!=null && !repeat) refusedKit[name]=now;
                        if(name=="MineFleet" && phase=="manifest" && job!=null)
                        {
                            if(!repeat) KitBlocked(f,actor);
                            if(stowCause!=null) Log("bag stow before mine manifest");
                            else
                            {
                                long retry=Math.Max(now+36000,stowAfter);
                                Log("bag mine manifest held until="+retry);
                                cooldown[name]=retry;
                                imports.DeferManifest(retry);
                                End("bag");
                                next=now+60;
                            }
                        }
                        else if(repeat || stowAfter>now || paid)
                        {
                            Log("bag kit retry row="+name+" repeat="+repeat+" paused="+(stowAfter>now)+" paid="+paid);
                            Fail(e.Message);
                        }
                        else
                        {
                            if(name!="GasFleet") RequestRoom("kit",0);
                            End("bag");
                            next=now+60;
                        }
                    }
                }
                catch(SupplyShortage e) { imports.MissingPart(e.Item); Fail(e.Message); }
                return true;
            }
            private void Fail(string reason)
            {
                if(Repairing) { RetryGap(repairing,reason,repairIndices.FirstOrDefault()); return; }
                if(job!=null && job.ConstructionWork!=null && ConstructionRecovery.Edits(job.ConstructionWork)!=null)
                {
                    job.ConstructionWork.Resume=false; job.ConstructionWork.Retiring=true;
                }
                if(phase=="setup" && SameTower())
                {
                    if(route!=null) route.Dispose();
                    route=null;
                    RememberSettings(dock);
                    if(++setupRetries>=6)
                    {
                        cooldown[name]=GameMain.gameTick+36000;
                        End("setup suspended "+reason);
                        return;
                    }
                    resumeSetup=GameMain.gameTick+Math.Min(36000,600L<<(setupRetries-1));
                    Log(name+" setup retry="+resumeSetup+" dock="+dock.id+" configured="+configured+" "+reason);
                    return;
                }
                if(phase=="export" && job!=null && job.PaidBlockParts>0)
                    Log("paid export item="+(taps!=null ? taps[link].Key : items[link])+" count="+job.PaidBlockParts);
                if(taps!=null && link<taps.Count && (phase=="export" || FactoryStock.Foreign(f,taps[link].Value)))
                    tapped[taps[link].Value]=GameMain.gameTick+36000;
                if(phase=="place" && parts!=null && job!=null && (job.ConstructionWork==null || !job.ConstructionWork.Retiring))
                {
                    int paid=job.PaidBlockTower(parts.FirstOrDefault(p=>p.desc.isStation));
                    if(paid>0)
                    {
                        var tower=f.transport.GetStationComponent(f.entityPool[paid].stationId);
                        if(tower!=null && tower.entityId==paid && FactoryStock.Generation(f,paid)>0 && !owned.Contains(tower))
                        {
                            owned.Add(tower);
                            RememberSettings(tower);
                            if(endPlans!=null && row==null && !removals.Any(r=>r.I[0]==paid))
                            {
                                marks[paid]=FactoryStock.Generation(f,paid);
                                QueueRemoval(name,new[]{paid},GameMain.gameTick+36000,paid);
                            }
                        }
                    }
                }
                if(phase=="coaters" && job!=null && conversion!=null)
                {
                    FactoryStock.RecordOwned(f,job.ConstructionWork);
                    conversion.Receipts+=job.PaidBlockParts;
                }
                bool powerFailure=!PlayerStock.Grown(f) && name!=null && reason!=null && (WindSpent || reason.EndsWith(" cold fusion",StringComparison.Ordinal)) &&
                    (reason.StartsWith("wind sites",StringComparison.Ordinal) || reason.StartsWith("replacement wind sites",StringComparison.Ordinal) ||
                     reason.StartsWith("mine reserve",StringComparison.Ordinal) || reason.StartsWith("pad reserve",StringComparison.Ordinal));
                if(!powerFailure && parts!=null && !onHub && !growing && name!="Wind" &&
                    (conversion==null || conversion.PaidRail==null))
                {
                    var site=parts.FirstOrDefault(p=>p.desc.isStation);
                    if(site!=null) bad.Add(site.lpos);
                    if(bad.Count>64) bad.RemoveAt(0);
                }
                next=GameMain.gameTick+Math.Min(36000,600L<<Math.Min(6,failures++));
                if(name=="Fusion") ReleaseRods("row failed");
                if(powerFailure)
                {
                    powerWait.Add(name);
                    if(feeds.Contains(6005) && windCost>0)
                    {
                        powerNeed[name]=windCost; powerReview[name]=GameMain.gameTick+216000; marginAt=0;
                        Log("power hold key="+name+" needMW="+windCost*.00006+" reason="+reason);
                    }
                }
                else if(name!=null) { powerWait.Remove(name); attempts[name]=failures; }
                long retry=powerFailure ? GameMain.gameTick+3600 : SiteRetry(reason,next);
                if(name!=null && reason!=null && reason.StartsWith("row sites=",StringComparison.Ordinal))
                    retry=LandFailure(name,retry);
                if(reason!=null && reason.StartsWith("row link ",StringComparison.Ordinal))
                    retry=Math.Max(retry,GameMain.gameTick+36000);
                if(name=="Landing" && failures>=3 && PlayerStock.Grown(f))
                {
                    plannerHold[name]=retry=Math.Max(retry,GameMain.gameTick+216000);
                    Log("landing search held failures="+failures+" until="+retry);
                }
                if(reason=="missing export" || reason=="no stocked source") retry=PadRetry(retry);
                if(name!=null) cooldown[name]=retry;
                if(name=="Wind") { End("wind failed "+reason); return; }
                next=GameMain.gameTick+(failedSurveys.Count>=5 ? 3600 : 120);
                End("failed "+reason+" retry="+retry);
            }
        }
        private bool Usable()
        {
            return checkedStart && !Busy && worker!=null && factory!=null && factory.planet!=null && owner!=null &&
                worker==AutomationActor.Current && worker.factory==factory &&
                owner==RemoteIndustry.Current && factory.planet.factory==factory && factory.transport!=null &&
                factory.transport.stationPool!=null && GameMain.history!=null && GameMain.history.techStates!=null &&
                GameMain.history.TechUnlocked(1604) &&
                (owner.OreDock(factory.planet,1003) || PlayerStock.StartOre(factory,1003)) &&
                (owner.OreDock(factory.planet,1004) || PlayerStock.StartOre(factory,1004));
        }
        private StationComponent ImportTower()
        {
            if(factory==null || factory.transport==null || factory.transport.stationPool==null || owner==null) return null;
            var hubs=factory.transport.stationPool.Where(s=>s!=null && s.storage!=null && s.slots!=null &&
                owner.Owns(factory.planet,s) && FactoryStock.Generation(factory,s.entityId)>0);
            var both=hubs.FirstOrDefault(s=>s.storage.Any(a=>a.itemId==1003) && s.storage.Any(a=>a.itemId==1004));
            return both ?? hubs.FirstOrDefault(s=>s.storage.All(a=>a.itemId==0 || a.itemId==1003 || a.itemId==1004) &&
                (s.storage.Any(a=>a.itemId==1003) || PlayerStock.StartOre(factory,1003)) &&
                (s.storage.Any(a=>a.itemId==1004) || PlayerStock.StartOre(factory,1004)));
        }
        private void OpenBlocks()
        {
            if(Blocks!=null || parked!=null || !Usable()) return;
            var h=ImportTower();
            if(h!=null) Blocks=new BlockWorks(this,h);
        }

        private void Revoke()
        {
            if (!revoked && (HasClaims || Busy))
            {
                Note("quarantine placing="+placing+" home="+(worker.factory==factory)+" claims="+pads.Count);
                if (factory!=null) FactoryStock.Changed(factory);
            }
            revoked=true;
        }

        private bool BlankTransition()
        {
            var tr=factory.transport;
            if (tr==null || tr.stationPool==null || tr.stationCursor>tr.stationPool.Length ||
                pads.Any(p=>!Live(p))) return false;
            for (int i=1;i<tr.stationCursor;i++)
            {
                var h=tr.stationPool[i];
                if (h==null || h.id==0 || pads.Any(p=>p.Hub==h)) continue;
                if (h.id!=i || !h.isStellar || h.planetId!=factory.planet.id || h.storage==null ||
                    h.slots==null || h.idleDroneCount+h.workDroneCount>0 || h.droneAutoReplenish) return false;
                if (owner.Owns(factory.planet,h))
                {
                    if (!ImportSlots(h)) return false;
                    continue;
                }
                if (h.idleShipCount+h.workShipCount!=0 || h.slots.Any(s=>s.beltId!=0) ||
                    h.storage.Any(s=>s.itemId!=0 || s.count!=0 || s.localOrder!=0 || s.remoteOrder!=0)) return false;
            }
            return true;
        }
        private bool ForeignStationGhost()
        {
            if (factory.prebuildCursor>1 && (factory.prebuildPool==null || factory.prebuildCursor>factory.prebuildPool.Length)) return true;
            foreach (int i in LegacyCleanup.PendingStations(factory))
            {
                var ghost=factory.prebuildPool[i];
                if (!placing || placement==null || !placement.Parts.Any(q=>q.item.ID==ghost.protoId &&
                    (q.lpos-ghost.pos).sqrMagnitude<.0001f)) return true;
            }
            return false;
        }

        internal bool CanExtend
        {
            get { return Blocks==null && checkedStart && !Busy && Enabled(GameMain.history) && Isolated(); }
        }

        private bool Isolated()
        {
            if (revoked || factory==null || factory.planet==null || owner==null || worker==null ||
                owner!=RemoteIndustry.Current || worker!=AutomationActor.Current ||
                !AutomationActor.IsCompanion || !AutomationActor.Away ||
                factory.planet.factory!=factory || GameMain.localPlanet==factory.planet || GameMain.mainPlayer==null || GameMain.mainPlayer.factory==factory ||
                GameMain.mainPlayer.planetId==factory.planet.id || factory.transport==null) return false;
            var tr=factory.transport;
            if (tr.stationPool==null || tr.stationCursor>tr.stationPool.Length ||
                ForeignStationGhost()) return false;
            for (int i=1;i<tr.stationCursor;i++)
            {
                var hub=tr.stationPool[i];
                if (hub==null || hub.id==0) continue;
                if (hub.id!=i || !OnPlanet(hub,factory.planet.id) || hub.storage==null || hub.slots==null) return false;
                bool local=false;
                foreach (var p in pads) if (p.Hub==hub) { local=true; break; }
                if (local) continue;
                // During paid placement a bare component precedes the completion receipt.
                if (placing && hub.id>=firstNew && hub.entityId>0 && hub.workDroneCount+hub.idleDroneCount==0 &&
                    hub.storage.All(s=>s.itemId==0)) continue;
                if (!owner.Owns(factory.planet,hub) || hub.workDroneCount+hub.idleDroneCount!=0 ||
                    hub.droneAutoReplenish) return false;
                if (!ImportSlots(hub)) return false;
            }
            foreach (var p in imports.Values) if (!LocalImport(p.Hub,p.Item)) return false;
            foreach (var p in pads) if (!Live(p)) return false;
            return true;
        }

        // DSP writes the 1-based destination into an input slot on its
        // first native pickup. Only a commissioned belt may make this
        // one-way transition, and only for its own nonempty manifest slot.
        internal static bool FirstInput(bool supply,SlotData old,SlotData current,int index,int held)
        {
            return supply && old.dir==IODir.Input && current.dir==IODir.Input && old.beltId>0 &&
                old.beltId==current.beltId && old.storageIdx==0 && index>=0 &&
                current.storageIdx==index+1 && held>0;
        }
        private bool Live(Pad p)
        {
            var h=p.Hub;
            var ps=factory.powerSystem;
            var pin=p.Pin;
            if (h==null || h.storage==null || h.slots==null || pin==null || ps==null ||
                h.id<=0 || h.id>=factory.transport.stationCursor ||
                factory.transport.stationPool[h.id]!=h || h.id!=pin.Station || h.gid!=pin.Gid || h.entityId!=pin.Entity || !OnPlanet(h,pin.Planet) ||
                h.pcId!=p.Consumer || h.pcId<=0 || h.pcId>=ps.consumerCursor || h.isCollector || h.isVeinCollector ||
                h.isStellar!=(pin.Gid>0) || p.Paid<=0 || FactoryStock.Generation(factory,pin.Entity)!=p.Paid ||
                h.workDroneDatas!=p.Drones || h.workDroneOrders!=p.Orders || h.deliveryDrones!=10 ||
                h.tripRangeDrones!=-1 || h.droneAutoReplenish || h.shipAutoReplenish ||
                h.idleDroneCount+h.workDroneCount!=p.Fleet || h.workShipCount+h.idleShipCount!=0 ||
                h.isStellar && !owner.Owns(factory.planet,h)) return false;
            var pc=ps.consumerPool[h.pcId];
            if (pc.id!=h.pcId || pc.entityId!=pin.Entity || pc.workEnergyPerTick!=p.Charge) return false;
            for (int j=0;j<h.storage.Length;j++)
            {
                var slot=h.storage[j];
                if (slot.remoteLogic!=ELogisticStorage.None || slot.keepMode!=0 || slot.remoteOrder!=0) return false;
                if (j>=p.Configured)
                {
                    if (slot.itemId!=0 || slot.count!=0 || slot.localOrder!=0 || slot.localLogic!=ELogisticStorage.None) return false;
                }
                else if (slot.itemId!=pin.Items[j] || slot.max!=p.Limits[j] ||
                    slot.localLogic!=(p.Supply ? ELogisticStorage.Supply : ELogisticStorage.Demand) ||
                    StationFeed.HasActive(h,slot.itemId)) return false;
            }
            for (int i=0;i<h.slots.Length;i++)
            {
                var a=p.Sockets[i]; var b=h.slots[i];
                if (a.dir==b.dir && a.beltId==b.beltId && a.storageIdx==b.storageIdx) continue;
                if (p.Supply && b.storageIdx>0 && b.storageIdx<=p.Configured)
                {
                    int slot=b.storageIdx-1;
                    Line flow;
                    if (FirstInput(true,a,b,slot,h.storage[slot].count) &&
                        p.Lines.TryGetValue(pin.Items[slot],out flow) && flow.Index==slot &&
                        (flow.Port==i && Linked(p,flow) || flow.Branches.Any(belt=>belt.Port==i &&
                         belt.Index==slot && Linked(p,belt))))
                    {
                        p.Sockets[i]=b;
                        Note("native input id="+h.id+" port="+i+" item="+flow.Item+" belt="+flow.Head);
                        continue;
                    }
                }
                if (p!=target || builder==null || connecting==null || !connecting.Contains(i) ||
                    a.beltId!=0 || b.storageIdx!=0 || b.dir!=(p.Supply ? IODir.Input : IODir.Output)) return false;
            }
            return true;
        }

        private Pad target;
        private Line flowJob;
        private AutoBuilder builder;
        private SurfaceWalk walk;
        private SurfaceOutlet[] inventory;
        private HashSet<int> connecting;
        private BuildPreview[] heads;
        private BuildPreview plannedLab;
        private BuildPreview last;
        private IEnumerator<int> survey;
        private StationPlacement placement;
        private bool placing;
        private int firstNew;
        private long nextBid,began;
        private MallStock.Box parcel;
        private long parcelGeneration;
        private int carried;
        private int failures;
        internal bool ConnectedStudy { get { return pads.Any(p=>p.Role==Use.Study && !p.Supply && p.Reader>0); } }
        internal bool Busy { get { return target!=null || renewal!=null || enabling!=null || tieSource>0; } }
        internal string Status { get { return builder!=null ? builder.Status : "행성 물류망 연결 중"; } }

        private static bool ItemReady(GameHistoryData history,int item,int recipe)
        {
            return history.ItemUnlocked(item) && history.RecipeUnlocked(recipe) && LDB.items.Select(item)!=null;
        }
        private CompanionSupport.Request renewal;
        private BuildPreview replacement;
        // An unallocated prebuild pool has cursor zero. DSP computes
        // cursor - recycled - 1 and can report -1 before the first ghost.
        // Check actual records when the counter is not positive.
        internal static bool PendingSite(PlanetFactory f)
        {
            return LegacyCleanup.PendingBuilds(f);
        }

        private long studyConnected;
        private bool StartingDistrict(long now)
        {
            return studyConnected>0 && now-studyConnected<540000 && FactoryStock.FusionCount(factory)==0;
        }
        private long inspectMines,nextTie;
        private int tieSource,tieSink;
        internal bool BridgeGrid(long now,SurfaceOutlet[] known)
        {
            if (now<nextTie || !ConnectedStudy || !CanExtend || !owner.ScalingSupply || worker.factory!=factory ||
                worker.currentOrder!=null || worker.mecha.forge.tasks.Count!=0 || PendingSite(factory)) return false;
            nextTie=now+18000;
            if (FactoryStock.FusionCount(factory)<2) return false;
            var planner=new SurfacePower(factory.planet,GameMain.history) { Phase=owner.Campaign };
            var proposal=planner.TieFusion(worker,known,out tieSource,out tieSink);
            if (proposal==null) return false;
            Note("tie source="+tieSource+" sink="+tieSink);
            Start(proposal);
            return true;
        }
        private readonly Dictionary<long,long> retryMine=new Dictionary<long,long>();

        internal static int SmeltingOre(int[] ingredients,int filter)
        {
            if (ingredients==null || ingredients.Length!=1 || filter!=0 && filter!=ingredients[0]) return 0;
            int item=ingredients[0];
            return item==1001 || item==1002 || item==1005 || item==1006 ? item : 0;
        }

        // Remember the product while the last vein still exists. Native
        // miners clear productId when the last ore and buffer are gone.
        // A vanished path alone never authorizes construction.
        private readonly Dictionary<long,int> oreSeen=new Dictionary<long,int>();
        private readonly Dictionary<long,int> mineOre=new Dictionary<long,int>();
        private readonly HashSet<long> lowMines=new HashSet<long>(),dryMines=new HashSet<long>();
        private long mineNoticeAt;
        // WatchMills only runs for the older drone lanes. Watch owned
        // miners here too while the player is home or block rows are open.
        private void ObserveMines(PlanetFactory f,long tick)
        {
            if(tick<mineNoticeAt && mineNoticeAt-tick<=1800 || f==null || f.entityPool==null || f.factorySystem==null ||
                f.factorySystem.minerPool==null || f.veinPool==null || GameMain.history==null) return;
            mineNoticeAt=tick+1800;
            var sys=f.factorySystem;
            var h=GameMain.history;
            bool infinite=f.gameData!=null && f.gameData.gameDesc!=null && f.gameData.gameDesc.isInfiniteResource;
            for(int k=1;k<sys.minerCursor && k<sys.minerPool.Length;k++)
            {
                var m=sys.minerPool[k];
                if(m.id!=k || m.type!=EMinerType.Vein || m.entityId<=0 || m.entityId>=f.entityCursor) continue;
                long serial=FactoryStock.Generation(f,m.entityId);
                if(serial<=0 || f.entityPool[m.entityId].minerId!=k) continue;
                int ore;
                if(m.veinCount==0)
                {
                    if(mineOre.TryGetValue(serial,out ore) && dryMines.Add(serial)) CompanionNews.Tell("vein.out",ore);
                    continue;
                }
                if(m.veins==null || lowMines.Contains(serial)) continue;
                long left=0;
                for(int j=0;j<m.veinCount && j<m.veins.Length;j++)
                {
                    int v=m.veins[j];
                    if(v<=0 || v>=f.veinCursor || v>=f.veinPool.Length || f.veinPool[v].id!=v) continue;
                    var vein=f.veinPool[v];
                    mineOre[serial]=vein.productId;
                    left+=ProductionSimulation.SharedVeinReserve(vein.amount,vein.minerCount-1);
                }
                double rate=ProductionSimulation.MiningPerMinute(m.period,h.miningSpeedScale*m.speed/10000f,m.veinCount);
                if(!infinite && left>0 && left<20*rate*h.miningCostRate && mineOre.TryGetValue(serial,out ore) &&
                    lowMines.Add(serial)) CompanionNews.Tell("vein.low",ore);
            }
        }
        private readonly Dictionary<long,long> stoppedSince=new Dictionary<long,long>();
        private readonly List<CompanionSupport.Request> stoppedMills=new List<CompanionSupport.Request>();
        // The general mall cannot borrow from an unrated factory. Keep
        // an independent saturation history for one-stack research relief.
        // A change in owner, store, active arm or capacity starts it over.
        private sealed class FullCoils
        {
            internal long Paid;
            internal StorageComponent Store;
            internal readonly MallStock.Receipts Measure=new MallStock.Receipts();
        }
        private readonly Dictionary<int,FullCoils> packedCoils=new Dictionary<int,FullCoils>();
        internal int CoilReserve(PlanetFactory f,MallStock.Box box,long tick)
        {
            if (!copperOut || revoked || f!=factory || !ConnectedStudy || owner==null || !owner.ScalingSupply ||
                box.Item!=1202 || box.Exports!=1 || box.UnfilteredExport || box.Locker!=null)
                return int.MaxValue;
            int count,capacity;
            var store=box.Find(f);
            long paid=FactoryStock.Generation(f,box.Entity);
            int stack=LDB.items.Select(1202).StackSize;
            if (paid<=0 || !box.ProductCapacity(store,stack,out count,out capacity))
            {
                packedCoils.Remove(box.Entity);
                return int.MaxValue;
            }
            FullCoils entry;
            if (!packedCoils.TryGetValue(box.Entity,out entry) || entry.Paid!=paid || entry.Store!=store)
                packedCoils[box.Entity]=entry=new FullCoils { Paid=paid, Store=store };
            return entry.Measure.PackedReserve(box.Item,tick,count,capacity,stack,box.ReservedExport);
        }
        internal void TookCoils(int entity) { packedCoils.Remove(entity); }
        internal bool ShortCopper
        {
            get
            {
                if (!copperOut || !CanExtend || !owner.ScalingSupply) return false;
                return MallStock.In(factory).Any(box=>(box.Item==1104 || box.Item==1202) && box.Exports>=2 &&
                    box.Find(factory)!=null && box.Find(factory).GetItemCount(box.Item)<(box.Item==1202 ? 120 : 60));
            }
        }
        private bool copperOut;
        private long nextMillSample;
        private void WatchMills(long now)
        {
            if (now<nextMillSample || !owner.ScalingSupply || !ConnectedStudy) return;
            nextMillSample=now+1800;
            var sys=factory.factorySystem;
            var depleted=new HashSet<int>();
            for (int k=1;k<sys.minerCursor;k++)
            {
                var m=sys.minerPool[k];
                if (m.id!=k || m.type!=EMinerType.Vein || m.entityId<=0 || m.insertTarget<=0) continue;
                long serial=FactoryStock.Generation(factory,m.entityId);
                if(serial<=0 || factory.entityPool[m.entityId].minerId!=k) continue;
                if (m.veinCount>0 && m.veins!=null && m.veins.Length>0)
                {
                    int v=m.veins[0];
                    if (v>0 && v<factory.veinCursor && factory.veinPool[v].id==v)
                        oreSeen[serial]=factory.veinPool[v].productId;
                }
                int ore;
                if (m.veinCount==0 && oreSeen.TryGetValue(serial,out ore)) depleted.Add(ore);
            }
            stoppedMills.Clear();
            copperOut=depleted.Contains(1002);
            if (!copperOut) packedCoils.Clear();
            else
            {
                var seen=new HashSet<int>();
                foreach (var box in MallStock.In(factory).Where(b=>b.Item==1202 && b.Exports==1))
                {
                    if (!DysonResearch.PaidCoilDepot(factory,box)) continue;
                    seen.Add(box.Entity);
                    CoilReserve(factory,box,now);
                }
                foreach (int k in packedCoils.Keys.Where(k=>!seen.Contains(k)).ToArray()) packedCoils.Remove(k);
            }
            if (depleted.Count==0) { stoppedSince.Clear(); return; }
            var still=new HashSet<long>();
            for (int k=1;k<sys.inserterCursor;k++)
            {
                var a=sys.inserterPool[k];
                if (a.id!=k || !depleted.Contains(a.filter) || a.insertTarget<=0 ||
                    FactoryStock.Generation(factory,a.insertTarget)<=0) continue;
                var e=factory.entityPool[a.insertTarget];
                if (e.assemblerId<=0 || e.assemblerId>=sys.assemblerCursor) continue;
                var m=sys.assemblerPool[e.assemblerId]; var data=m.recipeExecuteData;
                if (data==null || SmeltingOre(data.requires,a.filter)==0) continue;
                var tap=new CompanionSupport.Request {Entity=e.id,Position=e.pos,Recipe=m.recipeId,
                    Generation=FactoryStock.Generation(factory,e.id),Item=a.filter,StoppedArm=a.entityId,
                    ArmGeneration=FactoryStock.Generation(factory,a.entityId),Demand=60};
                if (!tap.Stopped(factory)) continue;
                still.Add(tap.Generation);
                long first;
                if (!stoppedSince.TryGetValue(tap.Generation,out first))
                {
                    stoppedSince[tap.Generation]=now;
                    Note("dry inlet item="+tap.Item+" sink="+tap.Entity+" arm="+a.entityId);
                }
                else if (now-first>=3600) stoppedMills.Add(tap);
            }
            foreach (long stale in stoppedSince.Keys.Where(n=>!still.Contains(n)).ToArray()) stoppedSince.Remove(stale);
        }
        private IEnumerable<CompanionSupport.Request> DryTaps()
        {
            var sys=factory.factorySystem;
            for (int k=1;k<sys.minerCursor;k++)
            {
                var m=sys.minerPool[k];
                if (m.id!=k || m.type!=EMinerType.Vein || m.insertTarget<=0 ||
                    m.veins!=null && m.veins.Take(m.veinCount).Any(v=>v>0 && v<factory.veinCursor &&
                    factory.veinPool[v].id==v && factory.veinPool[v].amount>0)) continue;
                int path=StudySurplus.PathId(factory,m.insertTarget);
                long paid=FactoryStock.Generation(factory,m.entityId);
                if (path==0 || paid==0) continue;
                for (int a=1;a<sys.inserterCursor;a++)
                {
                    var arm=sys.inserterPool[a];
                    if (arm.id!=a || arm.insertTarget<=0 || StudySurplus.PathId(factory,arm.pickTarget)!=path ||
                        FactoryStock.Generation(factory,arm.insertTarget)<=0) continue;
                    var e=factory.entityPool[arm.insertTarget];
                    if (e.assemblerId<=0 || e.assemblerId>=sys.assemblerCursor) continue;
                    var machine=sys.assemblerPool[e.assemblerId];
                    var data=machine.recipeExecuteData;
                    if (data==null) continue;
                    int item=SmeltingOre(data.requires,arm.filter);
                    if (item==0) continue;
                    var tap=new CompanionSupport.Request { Entity=e.id,Position=e.pos,Recipe=machine.recipeId,
                        Generation=FactoryStock.Generation(factory,e.id),Item=item,DryMiner=m.entityId,
                        MineGeneration=paid,Demand=Math.Min(60,3600d*machine.speed*data.requireCounts[0]/data.timeSpend) };
                    if (tap.Exhausted(factory)) yield return tap;
                }
            }
        }

        internal static bool HealthySpur(PlanetFactory f,int entity,int tail,int item)
        {
            if (entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity || item<=0) return false;
            int id=f.entityPool[entity].minerId;
            if (id<=0 || id>=f.factorySystem.minerCursor) return false;
            var m=f.factorySystem.minerPool[id];
            int path=StudySurplus.PathId(f,tail);
            return m.id==id && m.entityId==entity && m.type==EMinerType.Vein && m.veinCount>0 &&
                m.veins!=null && m.veins.Length>=m.veinCount && path>0 && StudySurplus.PathId(f,m.insertTarget)==path &&
                m.veins.Take(m.veinCount).All(v=>v>0 && v<f.veinCursor && f.veinPool[v].id==v &&
                    f.veinPool[v].productId==item && f.veinPool[v].amount>0);
        }
        // A remote extractor has a separate approach and its own electrical
        // quote. Keep it reserved until a second paid job connects its tail.
        // The miner receipt alone gives no credit to the depleted smelter.
        private sealed class SpareMine
        {
            internal SurfaceOutlet Outlet;
            internal int Miner;
            internal long MinerKey,TailKey;
            internal bool Ready(PlanetFactory f,int item)
            {
                if (Outlet==null || Outlet.ItemId!=item || MinerKey<=0 || TailKey<=0 ||
                    FactoryStock.Generation(f,Miner)!=MinerKey ||
                    FactoryStock.Generation(f,Outlet.EntityId)!=TailKey) return false;
                Vector3 forward;
                return HealthySpur(f,Miner,Outlet.EntityId,item) &&
                    FactoryStock.PickupLoad(f,Outlet.EntityId)==0 && Outlet.TryGetOpenDirection(f,out forward) &&
                    Outlet.HasCargo(f);
            }
        }
        private readonly Dictionary<int,SpareMine> spares=new Dictionary<int,SpareMine>();
        private readonly Dictionary<long,long> connectedMills=new Dictionary<long,long>();
        private SurfaceSupply.MinePlan newSpur;
        private SpareMine joining;
        private bool OpenSpur(CompanionSupport.Request tap,SurfaceOutlet[] known,long now)
        {
            if (spares.ContainsKey(tap.Item) || !tap.Exhausted(factory)) return false;
            var map=new SurfaceSupply(factory.planet,GameMain.history,known)
                { NewExtractor=true,ProcessRouting=true };
            var mine=map.PlanRatedMine(tap.Item,21600,worker.position,30);
            if (mine==null || mine.Tail==null)
            {
                map.ProcessRouting=false;
                mine=map.PlanRatedMine(tap.Item,10800,worker.position,15);
            }
            if (mine==null || mine.Tail==null || mine.ExistingMiner>0 ||
                !mine.Parts.Any(p=>p.desc.veinMiner) || !owner.Campaign.CanBuild(mine.Parts) ||
                !ConstructionClearance.Fits(factory,mine.Parts) ||
                !WindRetirement.Fits(factory,mine.Parts,null))
            {
                Note("no spare site ore="+tap.Item+" quote="+(mine!=null)+" reason="+
                    (mine==null ? map.MineFailure : mine.Tail==null ? "no tail" :
                    !owner.Campaign.CanBuild(mine.Parts) ? "unfunded" : "clearance or grid"));
                return false;
            }
            var job=new AutoBuilder(mine.Parts,mine.Stand,"고갈 광맥 대체 채굴기",known,mine.MinimumPower,
                buildingFirstMine:true) { SupportRequest=tap,CommissioningPower=true,FuelConstruction=true };
            newSpur=mine;
            renewal=tap;
            began=now;
            replacement=mine.Parts.First(p=>p.desc.veinMiner);
            Start(job);
            job.ApproachMine(mine);
            Note("spare bid mine="+tap.DryMiner+" sink="+tap.Entity+" ore="+tap.Item+" rate="+mine.PerMinute);
            return true;
        }
        internal bool RenewMines(long now,SurfaceOutlet[] known)
        {
            if (now<inspectMines || !ConnectedStudy || StartingDistrict(now) || !CanExtend || !owner.ScalingSupply || worker.factory!=factory ||
                worker.currentOrder!=null || worker.mecha.forge.tasks.Count!=0 || PendingSite(factory)) return false;
            inspectMines=now+7200;
            foreach (var tap in DryTaps().Concat(stoppedMills.Where(t=>t.Stopped(factory))).OrderByDescending(t=>FactoryStock.MatrixPart(factory,t.Entity))
                .ThenByDescending(t=>t.Item==1002).ThenByDescending(t=>t.Entity))
            {
                long next;
                if (retryMine.TryGetValue(tap.Key,out next) && now<next) continue;
                long repaired;
                if (connectedMills.TryGetValue(tap.Key,out repaired) && repaired==tap.Generation) continue;
                SpareMine spare;
                spares.TryGetValue(tap.Item,out spare);
                retryMine[tap.Key]=now+(spare==null ? 108000 : 18000);
                if (spare!=null && !spare.Ready(factory,tap.Item)) continue;
                var supply=new SurfaceSupply(factory.planet,GameMain.history,spare==null ? null :
                    new[]{spare.Outlet}) {EnduranceOre=true,NewExtractor=spare!=null};
                var power=SurfacePower.Starter(factory.planet,GameMain.history);
                power.Phase=owner.Campaign;
                var e=factory.entityPool[tap.Entity];
                var proto=LDB.items.Select(e.protoId);
                var footprint=new BuildPreview { item=proto,desc=proto.prefabDesc,lpos=e.pos,lpos2=e.pos,
                    lrot=e.rot,lrot2=e.rot,parameters=new int[0] };
                Vector3 stand;
                float reach=worker.mecha.buildArea-2;
                BuildPreview[] plan=null;
                Func<BuildPreview[],Vector3,bool> accept=(parts,pos)=>{
                    long watts; int cost;
                    if (spare==null ? !parts.Any(x=>x.desc.veinMiner) :
                        !parts.Any(x=>x.desc.isBelt && x.inputObjId==spare.Outlet.EntityId)) return false;
                    var poles=power.Plan(parts,e.pos,pos,reach,out watts,out cost);
                    if (poles==null || !power.MeetsMargin(new FactoryPowerSite { Production=parts },poles)) return false;
                    var all=poles.Concat(parts).ToArray();
                    if (!owner.Campaign.CanBuild(all) || !ConstructionClearance.Fits(factory,all)) return false;
                    plan=all;
                    return true;
                };
                stand=Vector3.zero;
                var link=spare==null ? supply.PlanOreInlet(footprint,tap,reach,accept,out stand) : null;
                if (link==null)
                {
                    tap.Demand=Math.Min(15,tap.Demand);
                    link=(spare==null ? supply.PlanOreInlet(footprint,tap,reach,accept,out stand) : null) ??
                        supply.ReplacementInlet(footprint,tap,accept,out stand);
                }
                Note("renewal quote mine="+tap.DryMiner+" item="+tap.Item+" sink="+tap.Entity+
                    " arm="+tap.StoppedArm+" parts="+(link==null ? 0 : plan.Length));
                if (link==null)
                {
                    if (spare==null && OpenSpur(tap,known,now)) return true;
                    continue;
                }
                if (!tap.Exhausted(factory)) continue;
                joining=spare;
                replacement=link.FirstOrDefault(p=>p.desc.veinMiner);
                began=now;
                renewal=tap;
                Start(new AutoBuilder(plan,stand,"고갈 광맥 대체 공급선",known,1,
                    beltSource:spare==null ? null : spare.Outlet,stockItem:tap.Item)
                    { SupportRequest=tap,ExpeditionEquipment=true,CommissioningPower=true,FuelConstruction=true });
                return true;
            }
            return false;
        }
        internal bool Offer(long now,SurfaceOutlet[] sources)
        {
            return Offer(now,sources,false);
        }
        private long nextBulk,bulkStarted;
        internal bool PrimeImports(long now,SurfaceOutlet[] sources)
        {
            if (!ConnectedStudy || now<nextBulk || !CanExtend || FactoryStock.FusionCount(factory)<2 ||
                !owner.ScalingSupply || PendingSite(factory)) return false;
            if (bulkStarted==0) bulkStarted=now;
            // Give the first ore outlets an initial commissioning window.
            // A long site rejection must still leave turns for other work.
            bool smelting=pads.Any(p=>p.Role==Use.Smelting && !p.Supply &&
                p.Lines.Count==2 && p.Lines.Values.All(l=>l.Port>=0 && l.Consumed>0));
            if (smelting && imports.Count==4 || now-bulkStarted>=540000) return false;
            nextBulk=now+3600;
            if (!Offer(now,sources,true)) return false;
            nextBulk=now+600;
            return true;
        }
        private bool Offer(long now,SurfaceOutlet[] sources,bool importsOnly)
        {
            if (Blocks!=null || Busy || now<nextBid || revoked || factory==null || worker.factory!=factory || now<PhaseADecisions.Scheduled(9720000) || !owner.ScalingSupply ||
                !Enabled(GameMain.history) || !GameMain.history.TechUnlocked(1604) ||
                !ItemReady(GameMain.history,Drone,94) || !ItemReady(GameMain.history,Planetary,93) ||
                !ItemReady(GameMain.history,Stellar,95) || worker.currentOrder!=null ||
                worker.mecha.forge.tasks.Count!=0 || !Isolated()) return false;
            nextBid=now+3600;
            if (PendingSite(factory) || worker.package.GetItemCount(Planetary)>0 ||
                worker.package.GetItemCount(Stellar)>0 || worker.package.GetItemCount(5002)>0) return false;
            inventory=sources;
            if (!HasClaims && failures==0)
                Note("study sources="+string.Join(",",Manifest(Use.Study).Select(i=>SourceBox(i)!=null ? i : 0)));
            began=now;
            try
            {
                if (!importsOnly && OfferGroup(Use.Study)) return true;
                // The first paid r41 order must get a chance before an
                // unrelated alloy tower can divert its titanium stock.
                if (StartingDistrict(now)) { inventory=null; return false; }
                    // An ordinary receiver can become a local supplier independently of
                // the other two ingredients for a fuel or matrix workshop. Keep
                // all reservations and native ship settings during commissioning.
                if (ConnectedStudy && (FactoryStock.FusionCount(factory)>=2 || now-studyConnected>=720000))
                {
                    foreach (int raw in new[]{1003,1004,1120,1121})
                        if (OpenImport(raw)) return true;
                }
                if (importsOnly)
                {
                    if (OfferGroup(Use.Smelting)) return true;
                    inventory=null;
                    return false;
                }
                if (OfferGroup(Use.Fuel) || OfferGroup(Use.Launch) ||
                    OfferGroup(Use.Rocket) || OfferGroup(Use.Sail) || RefillStudy() ||
                    OfferGroup(Use.Green) || OfferGroup(Use.Purple) || OfferGroup(Use.Yellow) ||
                    OfferGroup(Use.Smelting) || OfferGroup(Use.Rings) || OfferGroup(Use.Alloy) ||
                    OfferGroup(Use.Red) || FactoryStock.FusionCount(factory)>=2 && OfferGroup(Use.Conversion) ||
                    OfferGroup(Use.Materials) || OfferGroup(Use.Blue)) return true;
                inventory=null;
                return false;
            }
            catch (ProductionSiteUnavailable ex) { Failed(ex.Message); return false; }
        }

        // A source without a safe belt may use another paid parcel only
        // after the lab drains a real delivery. Do not book a continuous
        // input or refill a disconnected station from finite inventory.
        private long nextParcel;
        internal bool ServiceReader(long tick)
        {
            if (!ConnectedStudy || !CanExtend || worker.factory!=factory || !owner.ScalingSupply ||
                tick<PhaseADecisions.Scheduled(9720000) || worker.currentOrder!=null || worker.mecha.forge.tasks.Count!=0 ||
                PendingSite(factory) || tick<nextParcel || tick<nextBid) return false;
            began=tick;
            return RefillStudy();
        }
        private bool RefillStudy()
        {
            if (began<nextParcel || GameMain.history.currentTech!=DysonForecast.StressTech) return false;
            var end=pads.FirstOrDefault(q=>q.Role==Use.Study && !q.Supply && q.Reader>0);
            if (end==null || end.ReaderGeneration<=0 ||
                FactoryStock.Generation(factory,end.Reader)!=end.ReaderGeneration ||
                !Serviced(factory,end.Hub) || end.Lines.Values.Any(line=>!Linked(end,line))) return false;
            var lab=ResearchLab.Find(worker,end.Reader);
            // A starved reader has stopped working. The live research
            // assignment and its measured past draw still identify the job.
            if (lab==null || !lab.ReadyFor(DysonForecast.StressTech)) return false;
            foreach (var sink in end.Lines.Values.OrderBy(line=>end.Hub.storage[line.Index].count))
            {
                var inSlot=end.Hub.storage[sink.Index];
                if (sink.Consumed<=0 || sink.Received==0 || inSlot.localOrder!=0 || inSlot.count>40) continue;
                var senders=pads.Where(q=>q.Supply && q.Role==Use.Study && q.Lines.ContainsKey(sink.Item)).ToArray();
                if (senders.Any(q=>q.Lines[sink.Item].Port>=0)) continue;
                var origin=senders.FirstOrDefault();
                if (origin==null || !Serviced(factory,origin.Hub)) continue;
                var source=origin.Lines[sink.Item];
                var outSlot=origin.Hub.storage[source.Index];
                if (source.Port>=0 || outSlot.count>=GameMain.history.logisticDroneCarries || outSlot.localOrder!=0) continue;
                var box=SourceBox(source.Item);
                if (box==null || box.PickupCount(factory)<100 || box.FeedsAnotherLine(factory)) continue;
                parcel=box; parcelGeneration=FactoryStock.Generation(factory,box.Entity);
                flowJob=source; target=origin; nextParcel=began+3600;
                return true;
            }
            return false;
        }
        private MallStock.Box SourceBox(int item)
        {
            return MallStock.In(factory).Where(b=>b.Item==item && b.Exports==0 && b.Locker==null &&
                b.Find(factory)!=null && PlayerStock.CanConnect(factory,b.Entity,item) &&
                (item>=6001 && item<=6005 || !MatrixBuffers.Reserved(factory,b.Entity)) && (item!=1802 || FactoryStock.RodSource(factory,b.Entity,false)) &&
                (FactoryStock.BoxRate(factory,b.Entity)>0 || item>=6001 && item<=6005 && b.PickupCount(factory)>=50))
                .OrderByDescending(b=>b.PickupCount(factory)).FirstOrDefault();
        }
        private SurfaceOutlet Tail(int item)
        {
            return inventory.FirstOrDefault(o=>o.ItemId==item && o.SelfFed && !o.Finite && o.PerMinute>0 &&
                PlayerStock.CanConnect(factory,o.EntityId,item) && FactoryStock.PickupLoad(factory,o.EntityId)==0 &&
                (item!=1802 || FactoryStock.RodSource(factory,o.EntityId,false)) && o.HasCargo(factory) &&
                FactoryStock.Available(factory,o));
        }

        private readonly HashSet<Use> complete=new HashSet<Use>();
        private readonly List<int> blocked=new List<int>();
        internal void RequestBridge(int item)
        {
            if (revoked || factory==null || !owner.ScalingSupply || !Enabled(GameMain.history) ||
                !(item==1006 || item==1002 || item==1001 || item==1101 || item==1104 || item==1115 || item==1303 ||
                  item==1112 || item==1003 || item==1004 || item==1120 || item==1121 || item==1106) ||
                blocked.Count>=3 || blocked.Contains(item) || Committed(item)) return;
            blocked.Add(item);
            Note("bridge requested item="+item);
        }
        private static int Recipe(Use role)
        {
            switch (role)
            {
                case Use.Fuel: return 41;
                case Use.Rings: return 103;
                case Use.Alloy: return 66;
                case Use.Conversion: return 40;
                case Use.Rocket: return 83;
                case Use.Sail: return 70;
                case Use.Green: return 102;
                case Use.Yellow: return 27;
                case Use.Red: return 18;
                case Use.Blue: return 9;
                case Use.Purple: return 55;
                default: return 0;
            }
        }
        // A five-slot depot rarely fits next to all five production
        // districts. Keep the original empty slot in its paid manifest,
        // but allow a single closer supply stub for a stranded color.
        private long nextSpoke;
        // A second paid mill or lab can send into the same supplier.
        // Preserve the original belt and storage index. The survey sums
        // the actual incoming belts once, before dividing the drone draw.
        private bool ParallelInlet(Use role,Pad buyer)
        {
            if (buyer==null || role!=Use.Study && role!=Use.Launch && role!=Use.Sail &&
                role!=Use.Fuel && role!=Use.Rocket) return false;
            foreach (var draw in buyer.Lines.Values.OrderBy(l=>l.Item==6005 ? 0 : 1).ThenBy(l=>l.Rate))
            {
                if (draw.Port<0 || draw.Consumed<=0 || draw.Received<=0 || !Linked(buyer,draw) ||
                    buyer.Hub.storage[draw.Index].count>=GameMain.history.logisticDroneCarries ||
                    role==Use.Study && draw.Rate>=30) continue;
                var parent=pads.FirstOrDefault(q=>q.Supply && q.Lines.ContainsKey(draw.Item) &&
                    q.Lines[draw.Item].Port>=0);
                if (parent==null) continue;
                var inlet=parent.Lines[draw.Item];
                if (!Linked(parent,inlet) || inlet.Branches.Count>=3 || began<inlet.Retry ||
                    parent.Hub.storage[inlet.Index].count>=GameMain.history.logisticDroneCarries) continue;
                inlet.Retry=began+36000;
                var spare=SourceBox(draw.Item);
                if (spare==null || spare.FeedsAnotherLine(factory) || FactoryStock.BoxRate(factory,spare.Entity)<=0)
                    continue;
                var map=new SurfaceSupply(factory.planet,GameMain.history);
                var work=map.LocalExport(parent.Hub,draw.Item,spare,null,inventory,out last);
                if (work==null) continue;
                target=parent;
                flowJob=new Line {Item=inlet.Item,Index=inlet.Index};
                connecting=new HashSet<int>{last.outputToSlot};
                Start(work);
                Note("parallel feeder item="+draw.Item+" box="+spare.Entity+" station="+parent.Hub.id);
                return true;
            }
            return false;
        }

        internal static int BlockLimit(Use role)
        {
            // Six pairs of r70 assemblers include the component sails.
            // Two four-machine r41 groups can supply 40 full-load plants.
            return role==Use.Sail ? 6 : role==Use.Fuel ? 2 : 1;
        }
        private bool ExtendStudy(Pad[] group)
        {
            if (began<nextSpoke || group.Length>=6) return false;
            nextSpoke=began+54000;
            foreach (int item in new[]{6005,6002,6004,6003,6001})
            {
                var donors=group.Where(p=>p.Supply && p.Lines.ContainsKey(item)).ToArray();
                if (donors.Length!=1) continue;
                var donor=donors[0];
                var line=donor.Lines[item];
                if (!line.Tried || line.Port>=0) continue;
                var slot=donor.Hub.storage[line.Index];
                if (slot.count!=0 || slot.localOrder!=0) continue;
                var box=SourceBox(item);
                if (box==null || box.FeedsAnotherLine(factory) ||
                    (factory.entityPool[box.Entity].pos-factory.entityPool[donor.Pin.Entity].pos).sqrMagnitude<40*40 ||
                    FactoryStock.BoxRate(factory,box.Entity)<=0 && box.PickupCount(factory)<200) continue;
                Note("satellite item="+item+" box="+box.Entity);
                return Begin(Use.Study,true,new[]{item});
            }
            return false;
        }

        internal static int ModuleLimit(Use role)
        {
            // Two paid Mk.I assemblers give a 45/min r70 block or a
            // 15/min r83 block. Each r41 machine needs three more ports.
            return role==Use.Fuel ? 4 : role==Use.Sail || role==Use.Rocket ? 2 : 1;
        }
        internal static double SplitMeasured(double rate,int outlets)
        {
            return outlets>0 && rate>0 && !double.IsInfinity(rate) ? rate/outlets : 0;
        }
        private bool ExtendModule(Pad buyer,int recipe,int[] items)
        {
            if (buyer.Machines.Count==0 || pads.Count(q=>!q.Supply && q.Role==buyer.Role)>=BlockLimit(buyer.Role) &&
                buyer.Machines.Count>=ModuleLimit(buyer.Role) ||
                began<buyer.NextModule || !Serviced(factory,buyer.Hub)) return false;
            buyer.NextModule=began+36000;
            var spec=LDB.recipes.Select(recipe);
            foreach (var entry in buyer.Machines)
            {
                if (entry.Value<=0 || FactoryStock.Generation(factory,entry.Key)!=entry.Value) return false;
                int k=factory.entityPool[entry.Key].assemblerId;
                if (k<=0 || k>=factory.factorySystem.assemblerCursor) return false;
                var m=factory.factorySystem.assemblerPool[k];
                if (m.id!=k || m.entityId!=entry.Key || m.recipeId!=recipe || !m.replicating) return false;
            }
            foreach (var l in buyer.Lines.Values)
                if (!Linked(buyer,l) || l.Branches.Any(b=>!Linked(buyer,b)) || l.Consumed<=0 ||
                    l.Received<=0 || buyer.Hub.storage[l.Index].count<2*spec.ItemCounts[l.Index]) return false;
            var map=new SurfaceSupply(factory.planet,GameMain.history);
            if (buyer.Machines.Count>=ModuleLimit(buyer.Role)) return Begin(buyer.Role,false,items);
            var work=map.ReaderHub(buyer.Hub,items,recipe,inventory,out plannedLab,out heads);
            if (work==null) return false;
            target=buyer;
            connecting=new HashSet<int>(heads.Select(h=>h.inputFromSlot));
            Start(work);
            return true;
        }

        // Put two independent smelting rows behind the buying tower. Keep
        // the original outlets and only replicate when a real draw freed
        // an additional delivery. Each machine has its own paid depot.
        private bool Smelt(Pad end)
        {
            if (began<end.NextModule || end.Machines.Count>=6) return false;
            end.NextModule=began+18000;
            foreach (var line in end.Lines.Values.OrderBy(l=>l.Port<0 ? 0 : 1+l.Branches.Count))
            {
                if (line.Port>=0 && (!Linked(end,line) || line.Consumed<120 ||
                    line.Received<120 || line.Branches.Count>=2 || end.Hub.storage[line.Index].count<80)) continue;
                int recipe=line.Item==1003 ? 59 : 65;
                var map=new SurfaceSupply(factory.planet,GameMain.history);
                var work=map.ReaderHub(end.Hub,new[]{line.Item},recipe,inventory,out plannedLab,out heads);
                if (work==null) continue;
                target=end; flowJob=line;
                connecting=new HashSet<int>(heads.Select(h=>h.inputFromSlot));
                Start(work);
                Note("smelter id="+end.Hub.id+" recipe="+recipe+" ore="+line.Item);
                return true;
            }
            return false;
        }

        private bool SupplierReady(int item)
        {
            return imports.ContainsKey(item) ||
                pads.Any(q=>q.Supply && q.Lines.ContainsKey(item) && Linked(q,q.Lines[item]));
        }
        private static bool Bulk(int item)
        {
            return item==1003 || item==1004 || item==1120 || item==1121;
        }
        private bool Ingredient(int item)
        {
            return SupplierReady(item) || Bulk(item) && FindImport(item)!=null || SourceBox(item)!=null || Tail(item)!=null;
        }
        private bool OfferGroup(Use use)
        {
            if (complete.Contains(use) && use!=Use.Launch && use!=Use.Fuel &&
                use!=Use.Rocket && use!=Use.Sail) return false;
            var group=pads.Where(p=>p.Role==use).ToArray();
            int recipe=Recipe(use);
            if (recipe!=0 && !GameMain.history.RecipeUnlocked(recipe)) return false;
            var items=use!=Use.Materials ? Manifest(use) : group.Length>0 ? group[0].Pin.Items :
                blocked.Where(i=>!Committed(i) && (SourceBox(i)!=null || Tail(i)!=null)).ToArray();
            if (items.Length==0 || recipe!=0 && !LDB.recipes.Select(recipe).Items.SequenceEqual(items)) return false;
            var buyer=group.LastOrDefault(p=>!p.Supply);
            if (ParallelInlet(use,buyer)) return true;
            if (complete.Contains(use)) return false;
            if (group.Length==0)
            {
                if (items.Any(i=>Committed(i) && !SupplierReady(i))) return false;
                if (use==Use.Study)
                {
                    if (items.Count(i=>SourceBox(i)!=null)<3) return false;
                }
                else if (use==Use.Launch)
                {
                    // Either recurring product can commission its own
                    // filtered outlet while the other workshop is built.
                    if (!items.Any(i=>SourceBox(i)!=null || Tail(i)!=null)) return false;
                }
                else if (items.Any(i=>!Ingredient(i))) return false;
                if (use==Use.Smelting && (!GameMain.history.RecipeUnlocked(59) || !GameMain.history.RecipeUnlocked(65)))
                    return false;
                foreach (var item in items.Where(Bulk))
                    if (OpenImport(item)) return true;
                var local=items.Where(i=>!SupplierReady(i)).ToArray();
                if (local.Length==0) return Begin(use,false,items);
                if (use==Use.Smelting) return false;
                return Begin(use,true,local);
            }
            foreach (var supplier in group.Where(p=>p.Supply))
            {
                foreach (var line in supplier.Lines.Values)
                {
                    if (line.Port>=0 || line.Tried && (use==Use.Study || began<line.Retry)) continue;
                    line.Tried=true;
                    line.Retry=began+36000;
                    var box=SourceBox(line.Item);
                    var outlet=box==null ? Tail(line.Item) : null;
                    if (box==null && outlet==null) continue;
                    var map=new SurfaceSupply(factory.planet,GameMain.history,outlet==null ? null : new[]{outlet});
                    var work=map.LocalExport(supplier.Hub,line.Item,box,outlet,inventory,out last);
                    if (box!=null && work==null)
                    {
                        // Do not abandon a color because its fullest box is
                        // across a tropic. Try every uncommitted paid depot.
                        foreach (var other in MallStock.In(factory).Where(b=>b.Item==line.Item &&
                            b.Entity!=box.Entity && b.Locker==null && b.Exports==0 && !b.FeedsAnotherLine(factory) &&
                            b.Find(factory)!=null).OrderBy(b=>(factory.entityPool[b.Entity].pos-
                                factory.entityPool[supplier.Pin.Entity].pos).sqrMagnitude))
                        {
                            work=map.LocalExport(supplier.Hub,line.Item,other,null,inventory,out last);
                            if (work!=null) break;
                        }
                    }
                    if (work!=null)
                    {
                        target=supplier; flowJob=line;
                        connecting=new HashSet<int> { last.outputToSlot };
                        Start(work);
                        Note("feed item="+line.Item+" station="+target.Hub.id+" port="+last.outputToSlot);
                        return true;
                    }
                    if (box!=null && use==Use.Study && box.PickupCount(factory)>=50)
                    {
                        parcel=box; parcelGeneration=FactoryStock.Generation(factory,box.Entity);
                        flowJob=line; target=supplier;
                        Note("finite study transfer item="+line.Item+" box="+box.Entity);
                        return true;
                    }
                    Note("no feeder item="+line.Item);
                }
            }
            if (buyer==null)
            {
                if (use==Use.Study || use==Use.Launch)
                {
                    if (!group.Any(p=>p.Lines.Values.Any(l=>l.Port>=0 || p.Hub.storage[l.Index].count>0)))
                        return false;
                }
                else if (!items.All(SupplierReady)) return false;
                return Begin(use,false,items);
            }
            if (use==Use.Smelting) return Smelt(buyer);
            if (use==Use.Study || recipe!=0)
            {
                if (buyer.Reader==0)
                {
                    var map=new SurfaceSupply(factory.planet,GameMain.history);
                    var work=map.ReaderHub(buyer.Hub,items,recipe,inventory,out plannedLab,out heads);
                    if (work!=null)
                    {
                        target=buyer;
                        connecting=new HashSet<int>(heads.Select(h=>h.inputFromSlot));
                        Start(work);
                        return true;
                    }
                }
                else
                {
                    if (buyer.ReaderGeneration<=0 || FactoryStock.Generation(factory,buyer.Reader)!=buyer.ReaderGeneration) return false;
                    if (use!=Use.Study) return ExtendModule(buyer,recipe,items);
                    if (ExtendStudy(group)) return true;
                    var lab=ResearchLab.Find(worker,buyer.Reader);
                    BuildPreview upper;
                    if (lab!=null && lab.Working() && items.All(i=>lab.FeedRate(i)>=40))
                    {
                        var floor=lab.PlanUpperFloor(worker,LDB.techs.Select(DysonForecast.StressTech),inventory,3600,false,out upper);
                        if (floor!=null)
                        {
                            target=buyer;
                            Start(floor);
                            Note("research floor id="+buyer.Hub.id+" reader="+buyer.Reader);
                            return true;
                        }
                    }
                    return false;
                }
            }
            else
            {
                foreach (var l in buyer.Lines.Values)
                {
                    if (l.Port>=0 || l.Tried && (use!=Use.Launch || began<l.Retry)) continue;
                    l.Tried=true;
                    l.Retry=began+36000;
                    var map=new SurfaceSupply(factory.planet,GameMain.history);
                    var e=factory.entityPool[buyer.Hub.entityId];
                    var plan=map.PlanOutlet(buyer.Hub,LDB.items.Select(2001),worker.position,e.pos,
                        worker.mecha.buildArea-2,true);
                    if (plan==null) continue;
                    target=buyer; flowJob=l;
                    connecting=new HashSet<int> {plan.Port};
                    heads=new[]{plan.Parts[0]};
                    Start(new AutoBuilder(plan.Parts,plan.Stand,"행성 물류 출력 벨트",inventory,1,buyer.Hub));
                    builder.LeaveOverlap(plan.Escape);
                    return true;
                }
            }
            if (use!=Use.Launch || group.All(q=>q.Lines.Values.All(l=>l.Port>=0)))
                complete.Add(use);
            return false;
        }

        internal static int Facility(Use role,bool supplier,int size)
        {
            return size>=4 || !supplier && (role==Use.Fuel || role==Use.Launch) ? Stellar : Planetary;
        }
        internal static int LocalFleet(Use role,int slots)
        {
            // At 8 m/s, a hemisphere crossing and return can take nearly
            // three minutes. Price the whole fleet before placing the pad.
            if (role==Use.Launch || role==Use.Conversion) return 24;
            if (role==Use.Smelting) return 12;
            if (role==Use.Fuel || role==Use.Sail || role==Use.Rocket) return 12;
            return Math.Max(4,slots*2);
        }
        private bool Begin(Use role,bool supplier,int[] items)
        {
            int building=Facility(role,supplier,items.Length);
            if (receipts.Count>=64 || items.Any(i=>!GameMain.history.ItemUnlocked(i))) return false;
            target=new Pad { Supply=supplier, Role=role, Pin=new Exclusion { Items=items } };
            var kit=new Dictionary<int,int> {{building,1}};
            if (!supplier) kit[Drone]=LocalFleet(role,items.Length);
            Note("kit role="+role+" supply="+supplier+" building="+building+" items="+string.Join(",",items));
            Start(new AutoBuilder(kit,"행성 물류 기지 자재",inventory) { ExpeditionEquipment=true,CommissioningPower=true });
            return true;
        }
        private void Start(AutoBuilder work)
        {
            builder=work;
            builder.Phase=owner.Campaign;
            if(target!=null && !target.Supply && plannedLab!=null)
            {
                builder.RodPower=target.Role==Use.Fuel;
                builder.ProcessFeed=target.Role!=Use.Study;
            }
            if (connecting!=null) builder.LocalPortReady=()=>worker.factory==factory && Isolated() && Live(target);
        }
        private bool Within(Vector3 pos,float distance,float range)
        {
            if ((worker.position-pos).sqrMagnitude<=range*range) return true;
            if (worker.currentOrder!=null) throw new ProductionSiteUnavailable("Worker already walking");
            walk=SurfaceWalk.BeginApproach(worker,pos,distance,range);
            return false;
        }

        private void RecheckLink(bool stop)
        {
            if(!Busy) return;
            if(stop) { Failed("no progress"); return; }
            if(walk!=null) { walk.Dispose(); walk=null; }
            nextBid=GameMain.gameTick;
        }
        internal void Tick()
        {
            if(JobWatch.Sample!=null && Busy)
                JobWatch.Sample.Note(this,"PlanetaryFreight",placing ? "place" : "connect",0,carried,RecheckLink);
            try { Advance(); }
            catch (ProductionSiteUnavailable ex) { Failed(ex.Message); }
            catch (SupplyShortage ex)
            {
                if (builder!=null && builder.HasCommittedConstruction) throw;
                Failed(ex.Message);
            }
        }
        private void Advance()
        {
            long now=GameMain.gameTick;
            if (!Enabled(GameMain.history) || worker.factory!=factory || !Isolated()) { Revoke(); Finish(); return; }
            if (SurfaceWalk.Pending(ref walk,now)) return;
            if (tieSource>0)
            {
                builder.Tick();
                if (!builder.Complete) return;
                var nodes=factory.powerSystem.nodePool;
                int a=nodes[factory.entityPool[tieSource].powerNodeId].networkId;
                int b=nodes[factory.entityPool[tieSink].powerNodeId].networkId;
                Note("tie receipt source="+tieSource+" sink="+tieSink+" grid="+a+" joined="+(a>0 && a==b));
                FactoryStock.Changed(factory);
                Finish();
                return;
            }
            if (enabling!=null) { CommissionImport(); return; }
            if (renewal!=null)
            {
                if (now-began>108000 && !builder.HasCommittedConstruction && builder.CanPauseForDelivery &&
                    worker.currentOrder==null && worker.mecha.forge.tasks.Count==0)
                    throw new ProductionSiteUnavailable("Mine repair waiting for materials");
                builder.Tick();
                if (!builder.Complete) return;
                int built=joining==null ? builder.GetBuiltEntity(replacement) : joining.Miner;
                if (FactoryStock.Generation(factory,built)<=0 || factory.entityPool[built].minerId<=0)
                    throw new ProductionSiteUnavailable("Missing replacement miner");
                if (newSpur!=null)
                {
                    var tail=newSpur.Tail;
                    int lastId=builder.GetBuiltEntity(tail);
                    long generation=FactoryStock.Generation(factory,lastId);
                    if (generation<=0) throw new ProductionSiteUnavailable("Missing paid mine outlet");
                    var outlet=new SurfaceOutlet(lastId,renewal.Item,tail.item.ID,tail.lpos,
                        newSpur.PerMinute,new int[0],surveyedProduction:true);
                    spares[renewal.Item]=new SpareMine { Outlet=outlet, Miner=built,
                        MinerKey=FactoryStock.Generation(factory,built),TailKey=generation };
                    retryMine[renewal.Key]=now+600;
                    inspectMines=now+600;
                    Note("spare receipt mine="+built+" ore="+renewal.Item+" tail="+lastId);
                    FactoryStock.Changed(factory);
                    Finish();
                    return;
                }
                if (joining!=null) spares.Remove(renewal.Item);
                connectedMills[renewal.Key]=renewal.Generation;
                Note("renewed mine="+renewal.DryMiner+" replacement="+built+" item="+renewal.Item+" sink="+renewal.Entity);
                FactoryStock.Changed(factory);
                Finish();
                return;
            }
            if (parcel!=null) { StockParcel(); return; }
            if (builder!=null)
            {
                if (now-began>(target.Role==Use.Study ? 540000 : 216000) && !builder.HasCommittedConstruction && builder.CanPauseForDelivery &&
                    worker.currentOrder==null && worker.mecha.forge.tasks.Count==0)
                    throw new ProductionSiteUnavailable("Local kit not funded");
                builder.Tick();
                if (!builder.Complete) return;
                if (placing) AcceptTower();
                else if (connecting!=null) { AcceptLinks(); Finish(); return; }
                else if (target.Hub!=null) { Finish(); return; }
                builder.Dispose(); builder=null;
            }
            if (target.Hub!=null) { Configure(); return; }
            int item=Facility(target.Role,target.Supply,target.Pin.Items.Length);
            if (survey==null)
            {
                var feeds=target.Supply ? target.Pin.Items.Select(i=>{
                    var box=SourceBox(i);
                    var tail=box==null ? Tail(i) : null;
                    return box!=null ? box.Entity : tail!=null ? tail.EntityId : 0;
                }).Where(i=>i>0).Select(i=>factory.entityPool[i].pos).ToArray() : new Vector3[0];
                var tower=LDB.items.Select(item);
                survey=(feeds.Length==0 ? StationPlacement.Survey(worker,tower,p=>placement=p,true) :
                    StationPlacement.NearSources(worker,tower,feeds,p=>placement=p)).GetEnumerator();
            }
            for (int i=0;i<48;i++)
            {
                if (survey.MoveNext()) continue;
                survey.Dispose(); survey=null;
                firstNew=factory.transport.stationCursor;
                placing=true;
                Start(new AutoBuilder(placement.Parts,placement.Stand,"행성 물류 기지 건설",inventory,
                    placement.MinimumPower) { CommissioningPower=true });
                break;
            }
        }

        private void AcceptTower()
        {
            var p=target; var pin=p.Pin;
            int item=Facility(p.Role,p.Supply,pin.Items.Length);
            int id=builder.GetFacility(item);
            long paid=FactoryStock.Generation(factory,id);
            if (paid==0 || factory.entityPool[id].protoId!=item) throw new ProductionSiteUnavailable("Unverified local build");
            var e=factory.entityPool[id];
            var hub=factory.transport.GetStationComponent(e.stationId);
            if (hub==null || hub.entityId!=id || hub.id!=e.stationId || !OnPlanet(hub,factory.planet.id) ||
                hub.isStellar!=(item==Stellar) || hub.isCollector || hub.isVeinCollector || hub.pcId!=e.powerConId ||
                hub.pcId<=0 || hub.storage==null || hub.storage.Length<pin.Items.Length || hub.slots==null ||
                hub.storage.Any(s=>s.itemId!=0 || s.count!=0 || s.localOrder!=0 || s.remoteOrder!=0) ||
                hub.slots.Any(s=>s.beltId!=0) || hub.workDroneDatas==null || hub.workDroneOrders==null ||
                hub.workDroneCount+hub.idleDroneCount+hub.workShipCount+hub.idleShipCount!=0)
                throw new ProductionSiteUnavailable("Unverified station manifest");
            if (hub.isStellar) owner.RegisterHub(factory,hub);
            p.Hub=hub; p.Paid=paid; p.Drones=hub.workDroneDatas; p.Orders=hub.workDroneOrders;
            pin.Station=hub.id; pin.Gid=hub.gid; pin.Entity=id; pin.Planet=factory.planet.id;
            p.Limits=new int[pin.Items.Length]; p.Consumer=hub.pcId;
            p.Charge=factory.powerSystem.consumerPool[hub.pcId].workEnergyPerTick;
            p.Sockets=(SlotData[])hub.slots.Clone();
            pads.Add(p); receipts.Add(pin); placing=false;
            Note("paid role="+p.Role+" id="+hub.id+" gid="+hub.gid+" entity="+id+" generation="+paid);
        }

        private void Configure()
        {
            var p=target; var h=p.Hub;
            var e=factory.entityPool[p.Pin.Entity];
            var desc=LDB.items.Select(e.protoId).prefabDesc;
            if (!Within(e.pos,StationPlacement.ApproachDistance(desc),Math.Min(22,worker.mecha.buildArea-2))) return;
            if (!Live(p)) throw new ProductionSiteUnavailable("Tower changed before setup");
            // Set the legal slider at reach before testing service. At
            // 60 MW a new ILS can otherwise spend half an hour below the
            // ten-percent cutoff while it is already charging on wind.
            var system=factory.powerSystem;
            long minimum=ImportStationPower.MinimumCharge(desc);
            if (p.Charge!=minimum)
            {
                ImportStationPower.Commission(factory,h);
                p.Charge=minimum;
                system.consumerPool[h.pcId].workEnergyPerTick=minimum;
                h.SetPCState(system.consumerPool);
                return;
            }
            if (!Serviced(factory,h))
            {
                if (GameMain.gameTick-began>252000) throw new ProductionSiteUnavailable("Station without charge");
                return;
            }
            while (p.Configured<p.Pin.Items.Length)
            {
                int j=p.Configured, item=p.Pin.Items[j];
                if (!Isolated() || h.storage[j].itemId!=0 || StationFeed.HasActive(h,item))
                    throw new ProductionSiteUnavailable("Reserved local slot");
                int limit=Math.Min(desc.stationMaxItemCount,item>=6001 ? 600 : 1200);
                factory.transport.SetStationStorage(h.id,j,item,limit,p.Supply ? ELogisticStorage.Supply :
                    ELogisticStorage.Demand,ELogisticStorage.None,worker);
                p.Limits[j]=limit; p.Configured++;
                p.Lines.Add(item,new Line { Item=item,Index=j });
            }
            if (!Isolated()) throw new ProductionSiteUnavailable("Station changed during setup");
            if (!p.Supply)
            {
                int need=LocalFleet(p.Role,p.Configured);
                p.Fleet+=Load(worker,h,desc.stationMaxDroneCount,need);
                if (p.Fleet!=need) throw new ProductionSiteUnavailable("Drone kit short");
            }
            FactoryStock.Changed(factory);
            Note("online id="+h.id+" local="+p.Configured+" drones="+p.Fleet+" charge="+p.Charge);
            Finish();
        }

        private void StockParcel()
        {
            int item=flowJob.Item;
            if (carried==0)
            {
                if (FactoryStock.Generation(factory,parcel.Entity)!=parcelGeneration || parcelGeneration<=0 ||
                    item<6001 || item>6005 || parcel.FeedsAnotherLine(factory) || parcel.Find(factory)==null)
                { Finish(); return; }
                if (!Within(factory.entityPool[parcel.Entity].pos,5,8)) return;
                int take=Math.Min(target.Limits[flowJob.Index],MallStock.LivePickupCount(factory,parcel)/2);
                carried=take>0 ? MallStock.Take(worker,parcel,take) : 0;
                if (carried==0) Finish();
                return;
            }
            var e=factory.entityPool[target.Pin.Entity];
            if (!Within(e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),
                Math.Min(22,worker.mecha.buildArea-2))) return;
            var h=target.Hub;
            if (!Isolated() || !Serviced(factory,h) || !target.Supply) { Finish(); return; }
            var slot=h.storage[flowJob.Index];
            int inc;
            int units=Math.Min(carried,Math.Min(slot.max-slot.count,RemoteIndustry.Spendable(worker,item)));
            if (units>0)
            {
                int count=worker.package.TakeItem(item,units,out inc);
                if (h.AddItem(item,count,inc)!=count) throw new InvalidOperationException("Station deposit mismatch");
                Note("finite deposit item="+item+" units="+count+" id="+h.id);
            }
            Finish();
        }
        private void AcceptLinks()
        {
            var h=target.Hub;
            if (!Live(target)) throw new ProductionSiteUnavailable("Connection changed");
            if (target.Supply)
            {
                flowJob.Entity=builder.GetBuiltEntity(last);
                flowJob.Port=last.outputToSlot;
                flowJob.Generation=FactoryStock.Generation(factory,flowJob.Entity);
                flowJob.Head=factory.entityPool[flowJob.Entity].beltId;
                if (!Linked(target,flowJob)) throw new ProductionSiteUnavailable("Missing feeder");
                var inlet=target.Lines[flowJob.Item];
                if (inlet!=flowJob) inlet.Branches.Add(flowJob);
                // Do not carry any measurements from a previous finite
                // parcel into the recurring input window.
                foreach (var end in pads.Where(q=>!q.Supply && q.Lines.ContainsKey(flowJob.Item)))
                {
                    var prior=end.Lines[flowJob.Item];
                    prior.PreviousTick=0; prior.Rate=0;
                }
                Note("linked supply id="+h.id+" item="+flowJob.Item+" belt="+flowJob.Head);
            }
            else
            {
                var outlets=new List<Line>();
                for (int i=0;i<heads.Length;i++)
                {
                    var root=flowJob ?? target.Lines[target.Pin.Items[i]];
                    var line=root.Port<0 ? root : new Line {Item=root.Item,Index=root.Index};
                    outlets.Add(line);
                    line.Entity=builder.GetBuiltEntity(heads[i]);
                    line.Generation=FactoryStock.Generation(factory,line.Entity);
                    line.Head=factory.entityPool[line.Entity].beltId;
                    line.Port=heads[i].inputFromSlot;
                    if (line.Generation<=0 || !StationFeed.OutputPort(factory,h,line.Port,line.Head,0))
                        throw new ProductionSiteUnavailable("Outlet changed");
                }
                foreach (var line in outlets)
                {
                    if (!connecting.Contains(line.Port)) throw new ProductionSiteUnavailable("Unquoted outlet");
                    if (!Isolated()) throw new ProductionSiteUnavailable("Station lost before filtering");
                    lock (h.storage) h.slots[line.Port].storageIdx=line.Index+1;
                    target.Sockets[line.Port]=h.slots[line.Port];
                    if (!Linked(target,line)) throw new ProductionSiteUnavailable("Outlet filter lost");
                    var root=target.Lines[line.Item];
                    if (line!=root)
                    {
                        root.Branches.Add(line);
                        root.PreviousTick=0;
                        root.Rate=0;
                    }
                }
                if (plannedLab!=null)
                {
                    int machine=builder.GetBuiltEntity(plannedLab);
                    long generation=FactoryStock.Generation(factory,machine);
                    if (generation<=0) throw new ProductionSiteUnavailable("Unverified reader");
                    if (target.Reader==0) { target.Reader=machine; target.ReaderGeneration=generation; }
                    target.Machines.Add(machine,generation);
                    if (target.Role==Use.Study && studyConnected==0) studyConnected=GameMain.gameTick;
                    if (target.Role==Use.Fuel) FactoryStock.PowerPath(factory,builder.ConstructionWork);
                    if (target.Role!=Use.Study) FactoryStock.RecordProcess(factory,builder.ConstructionWork);
                    if (target.Role!=Use.Study && target.Role!=Use.Smelting &&
                        target.Machines.Count>=ModuleLimit(target.Role) &&
                        pads.Count(q=>!q.Supply && q.Role==target.Role)>=BlockLimit(target.Role)) complete.Add(target.Role);
                }
                Note("linked demand id="+h.id+" ports="+heads.Length+" reader="+target.Reader);
            }
            target.Sockets=(SlotData[])h.slots.Clone();
            FactoryStock.Changed(factory);
        }
        private void Failed(string message)
        {
            Note("fallback "+message);
            if (target!=null && (target.Hub==null || target.Configured<target.Pin.Items.Length) &&
                (target.Role!=Use.Study || !ConnectedStudy)) complete.Add(target.Role);
            Finish();
            nextBid=GameMain.gameTick+Math.Min(108000,18000*++failures);
        }
        internal void Finish()
        {
            if (walk!=null) walk.Dispose();
            if (builder!=null) builder.Dispose();
            if (survey!=null) survey.Dispose();
            renewal=null; replacement=null; newSpur=null; joining=null; enabling=null; tieSource=tieSink=0;
            walk=null; builder=null; survey=null; target=null; placing=false;
            placement=null; connecting=null; inventory=null; heads=null;
            plannedLab=last=null; flowJob=null; parcel=null; carried=0;
            nextBid=GameMain.gameTick+1;
        }

        private static bool Serviced(PlanetFactory f,StationComponent h)
        {
            return FactorySurvey.NetworkFraction(f.powerSystem,h.pcId,h.entityId)>0 && h.energy>0;
        }
        internal static int DeliverDrones(Player actor,StationComponent hub,int wanted)
        {
            int capacity=LDB.items.Select(actor.factory.entityPool[hub.entityId].protoId).prefabDesc.stationMaxDroneCount;
            return Load(actor,hub,capacity,Math.Min(10,wanted));
        }
        private static int Load(Player actor,StationComponent hub,int capacity,int wanted)
        {
            if (!AutomationActor.IsCompanion || actor!=AutomationActor.Current || actor.package==null ||
                hub==null || hub.workDroneDatas==null || hub.workDroneOrders==null ||
                hub.idleDroneCount<0 || hub.workDroneCount<0 || capacity<=0 || wanted<=0) return 0;
            int limit=Math.Min(capacity,Math.Min(hub.workDroneDatas.Length,hub.workDroneOrders.Length));
            int shortfall=Math.Min(wanted,limit)-hub.workDroneCount-hub.idleDroneCount;
            if (shortfall<=0) return 0;
            int count=Math.Min(shortfall,RemoteIndustry.Spendable(actor,Drone));
            if (count<=0) return 0;
            int prior=actor.package.GetItemCount(Drone),inc;
            int paid=actor.package.TakeItem(Drone,count,out inc);
            hub.idleDroneCount+=paid;
            if (paid!=prior-actor.package.GetItemCount(Drone)) throw new InvalidOperationException("Drone debit mismatch");
            return paid;
        }

        // Only the demander flies. A load on the way back is still cargo,
        // even if its order has already been corrected for a short pickup.
        private void Observe(Pad pad,Line flow,long now)
        {
            var hub=pad.Hub;
            if (flow.PreviousTick==now) return;
            int inbound=0,landing=0,starts=0;
            float step=(float)Math.Sqrt(GameMain.history.logisticDroneSpeed*
                GameMain.history.logisticDroneSpeedScale/8f)*(1f/60f);
            for (int i=0;i<hub.workDroneCount;i++)
            {
                var d=hub.workDroneDatas[i];
                if (d.itemId!=flow.Item) continue;
                if (d.direction>0)
                {
                    if (d.t<=-1.5f+step) starts++;
                    continue;
                }
                inbound+=d.itemCount;
                if (d.t<=0 && d.t-step< -1.5f) { landing+=d.itemCount; }
            }
            var slot=hub.storage[flow.Index];
            bool continuous=flow.PreviousTick==now-1 && flow.PreviousTick!=0;
            if (!continuous)
            {
                flow.Since=now; flow.Rate=0;
                flow.StartUnits=flow.Received; flow.StartDraw=flow.Consumed;
                flow.Returns=0; flow.Starts=0;
            }
            else
            {
                int delivered=flow.Returning;
                int withdrawn=flow.LastStock+delivered-slot.count;
                if (withdrawn>=0 && withdrawn<=Math.Max(4,GameMain.history.stationPilerLevel))
                {
                    if (delivered>0)
                    {
                        flow.Received+=delivered; flow.Last=now; flow.Trips++;
                        flow.Returns++;
                        Note("arrived id="+hub.id+" item="+flow.Item+" units="+delivered+
                            " cumulative="+flow.Received+" trips="+flow.Trips+" energy="+hub.energy);
                    }
                    if (withdrawn>0 && flow.Port>=0) flow.Consumed+=withdrawn;
                }
                else { flow.Since=now; flow.Rate=0; flow.Returns=0; flow.Starts=0; }
            }
            flow.LastStock=slot.count; flow.Returning=landing; flow.Loaded=inbound; flow.PreviousTick=now;
            flow.Starts+=starts;
            if (starts>0 && flow.Trips==0) Note("depart id="+hub.id+" item="+flow.Item+" work="+hub.workDroneCount);
            if (now-flow.Since>=18000)
            {
                flow.Rate=ObservedRate(flow.Starts,flow.Returns,flow.Received-flow.StartUnits,
                    flow.Consumed-flow.StartDraw,now-flow.Since);
                flow.Since=now; flow.StartUnits=flow.Received; flow.StartDraw=flow.Consumed;
                flow.Returns=flow.Starts=0;
                FactoryStock.Changed(factory);
            }
        }
        internal static double ObservedRate(int starts,int returns,long arrivals,long drawn,long ticks)
        {
            return starts<2 || returns<2 || ticks<18000 || arrivals<=0 || drawn<=0 ? 0 :
                3600d*Math.Min(arrivals,drawn)/ticks;
        }

        private bool Linked(Pad p,Line line)
        {
            if (line.Port<0 || line.Generation<=0 || FactoryStock.Generation(factory,line.Entity)!=line.Generation ||
                factory.entityPool[line.Entity].beltId!=line.Head) return false;
            if (!p.Supply) return StationFeed.OutputPort(factory,p.Hub,line.Port,line.Head,line.Index+1);
            bool sends,back; int entity,port,other,reverse;
            factory.ReadObjectConn(line.Entity,0,out sends,out entity,out port);
            factory.ReadObjectConn(p.Hub.entityId,line.Port,out back,out other,out reverse);
            return sends && !back && entity==p.Hub.entityId && port==line.Port && other==line.Entity &&
                reverse==0 && p.Hub.slots[port].beltId==line.Head && p.Hub.slots[port].dir==IODir.Input;
        }

        // Prefer the short paid pad outlet only when normal surveying has
        // already found a live rate and the exact unbranched belt survives.
        internal bool LaunchOutput(PlanetFactory f,SurfaceOutlet output)
        {
            if (f!=factory || output==null || output.Finite || !output.SelfFed || !(output.PerMinute>0) ||
                output.ItemId!=1501 && output.ItemId!=1503 || !HasClaims || !Isolated()) return false;
            var end=pads.FirstOrDefault(p=>!p.Supply && p.Role==Use.Launch);
            Line flow;
            if (end==null || !end.Lines.TryGetValue(output.ItemId,out flow) || flow.Rate<=0 ||
                !Linked(end,flow) || GameMain.gameTick-flow.Last>18000) return false;
            var traffic=f.cargoTraffic;
            int id=flow.Head;
            for (int count=0;count<12 && id>0 && id<traffic.beltCursor;count++)
            {
                var belt=traffic.beltPool[id];
                if (belt.id!=id || belt.leftInputId!=0 || belt.rightInputId!=0 ||
                    FactoryStock.Generation(f,belt.entityId)<=0) return false;
                if (belt.entityId==output.EntityId) return belt.outputId==0;
                int next=belt.outputId;
                if (next<=0 || next>=traffic.beltCursor || traffic.beltPool[next].backInputId!=id ||
                    !ConstructionRecovery.BeltConnected(traffic,id,next)) return false;
                id=next;
            }
            return false;
        }

        // The first survey has no local edges. Its station input is the
        // upstream limit, so a loop can never mint its own recurring rate.
        // There is one supplier and one destination per item. Reserve equal
        // shares of both drone time and charging for every configured color.
        internal Func<StationComponent,int,int,int,double> Allocate(PlanetFactory f,FactorySurvey proof,
            Func<StationComponent,int,int,int,double> prior)
        {
            if (!HasClaims || factory!=f || prior==null || !Enabled(GameMain.history) || !Isolated()) return null;
            var rates=new Dictionary<StationComponent,Dictionary<int,double>>();
            foreach (var pad in pads)
            {
                var hub=pad.Hub;
                if (pad.Supply || pad.Fleet<=0 || !Serviced(f,hub)) continue;
                foreach (var line in pad.Lines.Values)
                {
                    if (line.Rate<=0 || !Linked(pad,line) || GameMain.gameTick-line.Last>18000 ||
                        GameMain.gameTick-line.PreviousTick>1) continue;
                    Pad from=null;
                    bool ambiguous=false;
                    foreach (var padSource in pads)
                    {
                        Line inputLine;
                        if (!padSource.Supply || !padSource.Lines.TryGetValue(line.Item,out inputLine)) continue;
                        if (inputLine.Port<0)
                        {
                            var spare=padSource.Hub.storage[inputLine.Index];
                            if (spare.count!=0 || spare.localOrder!=0 || inputLine.Received!=0) ambiguous=true;
                        }
                        else if (from!=null) ambiguous=true;
                        else from=padSource;
                    }
                    if (ambiguous) continue;
                    double input;
                    StationComponent origin;
                    ImportPin remote;
                    if (imports.TryGetValue(line.Item,out remote))
                    {
                        if (from!=null) continue;
                        input=Imported(remote,prior);
                        origin=remote.Hub;
                    }
                    else
                    {
                        if (from==null || !Linked(from,from.Lines[line.Item]) || !Serviced(f,from.Hub) ||
                            from.Lines[line.Item].Branches.Any(q=>!Linked(from,q))) continue;
                        origin=from.Hub;
                        if (!proof.StationInputs.TryGetValue(Tuple.Create(origin.id,line.Item),out input)) continue;
                    }
                    if (!(input>0)) continue;
                    input=SplitMeasured(input,pads.Count(q=>!q.Supply && q.Lines.ContainsKey(line.Item)));
                    float speed=GameMain.history.logisticDroneSpeed*GameMain.history.logisticDroneSpeedScale;
                    int ticks=2*hub.CalcLocalSingleTripTime(origin,speed);
                    var a=hub.droneDock; var b=origin.droneDock;
                    double arc=Vector3.Angle(a,b)*Math.PI/180*(a.magnitude+b.magnitude)*.5;
                    double energy=800000+40000*arc;
                    double joules=pad.Charge*FactorySurvey.NetworkFraction(f.powerSystem,pad.Consumer,pad.Pin.Entity)-1000;
                    double ceiling=3600d*GameMain.history.logisticDroneCarries/pad.Configured*
                        Math.Min(pad.Fleet/(ticks+20d),Math.Max(0,joules)/energy);
                    double rate=Math.Min(Math.Min(ceiling,input),Math.Min(line.Rate,f.cargoTraffic.beltPool[line.Head].speed*360d));
                    if (!(rate>0)) continue;
                    if (!rates.ContainsKey(hub)) rates[hub]=new Dictionary<int,double>();
                    // A station has one native draw counter per item, even
                    // when several paid arms consume the same shipment.
                    if (line.Branches.Any(tap=>!Linked(pad,tap))) continue;
                    double part=SplitMeasured(rate,1+line.Branches.Count);
                    rates[hub].Add(line.Port,part);
                    foreach (var branch in line.Branches) rates[hub].Add(branch.Port,part);
                }
            }
            if (rates.Count==0) return null;
            return (hub,item,port,head)=>{
                Dictionary<int,double> map;
                double rate;
                if (!rates.TryGetValue(hub,out map)) return prior(hub,item,port,head);
                if (!map.TryGetValue(port,out rate)) return 0;
                var p=pads.First(q=>q.Hub==hub);
                Line flow;
                if (!p.Lines.TryGetValue(item,out flow) || !Live(p)) return 0;
                if (flow.Port!=port) flow=flow.Branches.FirstOrDefault(b=>b.Port==port);
                return flow!=null && flow.Head==head && Linked(p,flow) ? rate : 0;
            };
        }
    }

    internal static class RemoteProcurement
    {
        internal static int CargoRoom(Player player, int item, int concurrentInputs = 1)
        {
            ItemProto proto = LDB.items.Select(item);
            if (proto == null)
                return 0;
            var bag=player.package;
            int total=ReactorFuel.Room(bag,proto);
            if (concurrentInputs<=1) return total;
            // Only free, unrestricted slots compete with the other inputs.
            // Partial stacks and dedicated slots can carry this item alone.
            int common=bag.grids.Take(Math.Max(0,bag.size-bag.bans)).Count(s=>s.filter==0 && s.count==0);
            int shared=common==0 ? 0 : Math.Max(1,common/concurrentInputs);
            return total-(common-shared)*proto.StackSize;
        }

        internal static bool CanGet(PlanetFactory factory, int item)
        {
            return factory != null && (BatteryCharge.CanMake(item) || OreExpedition.CanImport(factory, item) || StationSupply.CanGet(factory.planet, item));
        }

        internal static IAutomaticConstruction Start(int item, int count, SurfaceOutlet[] sources, long outstanding = 0,
            Vector3 inlet = default(Vector3), long beltQuantity = 0)
        {
            PlanetData home = AutomationActor.Planet;
            if (BatteryCharge.CanMake(item) && !StationSupply.CanGet(home, item))
                return new BatteryCharge(item, count, sources);
            var industry=RemoteIndustry.Current;
            if (industry!=null && CompanionOre.Supported(item))
            {
                bool deferred=industry.Deferred(item);
                if (deferred || industry.Exporter(home,item)==null)
                    return new RemoteProject(item,count,outstanding,sources,inlet,beltQuantity,deferred);
            }
            if (StationSupply.CanGet(home, item) &&
                (!OreExpedition.CanImport(home.factory, item) || GameMain.history.ItemUnlocked(StationSupply.StationItem)))
                return new StationSupply(item, count, sources, inlet: inlet, beltQuantity: beltQuantity);
            if (CompanionOre.Supported(item)) return new CompanionOre(item, count, outstanding);
            int room = CargoRoom(AutomationActor.Current, item);
            if (GameMain.history.ItemUnlocked(StationSupply.StationItem) && OreExpedition.CanImport(home.factory, item) && room > 0 &&
                LogisticsSimulation.TripsNeeded(Math.Max(count, outstanding), room) > 1)
                return new StationSupply(item, count, sources, establishExport: true, inlet: inlet, beltQuantity: beltQuantity);
            return new OreExpedition(item, count);
        }

        internal static SurfaceOutlet Outlet(IAutomaticConstruction trip)
        {
            var station=trip as StationSupply;
            if (station!=null) return station.DirectOutlet;
            var project=trip as RemoteProject;
            return project==null ? null : project.DirectOutlet;
        }

        internal static double EstimateMinutes(PlanetFactory factory, int item, long count)
        {
            if (count <= 0)
                return 0;
            if (!CanGet(factory, item))
                return double.PositiveInfinity;
            PlanetData home = factory.planet;
            PlanetData supplier = StationSupply.SourcePlanet(home, item);
            GameHistoryData history = GameMain.history;
            Player player = AutomationActor.Current;
            if (supplier != null)
                return LogisticsSimulation.DeliveryMinutes((int)Math.Min(int.MaxValue, count), double.PositiveInfinity, history.logisticShipCarries,
                    (supplier.uPosition - home.uPosition).magnitude + supplier.realRadius + home.realRadius, history.logisticShipSailSpeedModified);
            double courier = OreExpedition.EstimateMinutes(factory, item, count, player);
            if (!double.IsPositiveInfinity(courier))
                return courier;
            double gas = StationSupply.EstimateGasMinutes(home, item, count);
            return Math.Min(gas, BatteryCharge.EstimateMinutes(item, count));
        }
    }

    internal sealed class StationSupply : IAutomaticConstruction, IInterplanetaryRun
    {
        internal const int StationItem = 2104;
        internal const int ShipItem = 5002;
        private const int DispatchPercent = 1;
        private static GameData hubGame;
        private static readonly Dictionary<int, int> ownedHubs = new Dictionary<int, int>();

        internal static bool HasOwnedHub(PlanetData home)
        {
            if (RemoteIndustry.Current!=null) return RemoteIndustry.Current.Receiver(home)>0;
            int gid;
            if (hubGame!=GameMain.data || !ownedHubs.TryGetValue(home.id,out gid) || gid<=0) return false;
            var transport=GameMain.data.galacticTransport;
            var station=gid<transport.stationCursor ? transport.stationPool[gid] : null;
            return station!=null && station.gid==gid && station.planetId==home.id &&
                station.isStellar && station.idleShipCount+station.workShipCount>0;
        }
        private readonly Player player = AutomationActor.Current;
        private readonly GameData game = GameMain.data;
        private readonly PlanetData home = AutomationActor.Planet;
        private readonly PlanetFactory factory;
        private readonly GameHistoryData history = GameMain.history;
        private readonly int item, goal, initial;
        private readonly SurfaceOutlet[] sources;
        private readonly ItemProto collector;
        private readonly bool establishExport, recurring;
        private int recurringPort = -1, recurringBelt, recurringEnd;
        private readonly Func<bool> paidPhotonRoute;
        private readonly Vector3 inlet;
        private readonly long outletQuantity;
        private readonly Queue<TechProto> research = new Queue<TechProto>();
        private StationComponent receiver;
        private int receiverId,receiverGid,receiverEntity;
        private StationStore[] receiverStores;
        private StationStore quotedStore;
        private int quoteIndex=-1, outletIndex;

        private void PinReceiver()
        {
            receiverId=receiver.id; receiverGid=receiver.gid; receiverEntity=receiver.entityId;
            receiverStores=receiver.storage;
            quoteIndex=slot;
            if (slot<0 && receiverStores!=null)
            {
                quoteIndex=Array.FindIndex(receiverStores,s=>s.itemId==item && s.remoteLogic==ELogisticStorage.Demand);
                if (managed && quoteIndex<0) quoteIndex=Array.FindIndex(receiverStores,s=>s.itemId==item && s.remoteLogic==ELogisticStorage.None);
                if (managed && quoteIndex<0) quoteIndex=Array.FindIndex(receiverStores,s=>s.itemId==0);
            }
            if (receiverStores!=null && quoteIndex>=0 && quoteIndex<receiverStores.Length)
                quotedStore=receiverStores[quoteIndex];
        }

        private bool SameReceiver()
        {
            if (home==null || home.factory!=factory || !StationFeed.Live(factory,receiver,receiverId,receiverGid,receiverEntity) ||
                receiver.storage!=receiverStores || quoteIndex<0 || quoteIndex>=receiverStores.Length ||
                configured && slot!=quoteIndex) return false;
            if (pendingFeed!=null) return pendingFeed.Valid();
            var now=receiverStores[quoteIndex];
            return now.itemId==quotedStore.itemId && now.max==quotedStore.max && now.remoteLogic==quotedStore.remoteLogic &&
                now.localLogic==quotedStore.localLogic && now.keepMode==quotedStore.keepMode &&
                (recurringPort<0 || StationFeed.OutputPort(factory,receiver,recurringPort,recurringBelt,slot+1)) &&
                (fleetTarget<=0 || StationFeed.OutputPort(factory,receiver,priorPort,priorHead,slot+1));
        }

        internal sealed class ReceiverChanged : ProductionSiteUnavailable
        {
            internal ReceiverChanged() : base("수입 기지나 포트 설정이 변경되어 다른 운송 경로를 확인합니다.") { }
        }

        private ProductionSiteUnavailable DetachReceiver()
        {
            if (walk!=null) { walk.Dispose(); walk=null; }
            configured=managed=false;
            receiver=null;
            return new ReceiverChanged();
        }
        private int slot = -1;
        private AutoBuilder preparation;
        private IEnumerator<int> receiverSurvey;
        private SurfaceGround.SiteState receiverGround;
        private StationPlacement receiverSite;
        private IAutomaticConstruction procurement;
        private GasCollectorTrip gasTrip;
        private SolidExportTrip solidTrip;
        private PlanetData gas;
        private SurfaceWalk walk;
        private long nextTick, progressDeadline;
        private int progressStock = -1, progressOrder = -1, progressShips = -1;
        private long nextSupplySample, previousSupply, previousCharge;
        private bool buildingStation, managed, configured, gasInstalled, exportAttempted, useCourier, priorOrder;
        private bool directAttempted, manualFreight;
        private int temporaryLimit;
        private string exportFailure;
        private SurfaceSupply.StationOutletPlan outletPlan;
        private StationFeed pendingFeed;
        private SurfaceOutlet pendingOutlet;
        private long outletDeadline;

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal SurfaceOutlet DirectOutlet { get; private set; }
        public bool Travelling
        {
            get
            {
                return gasTrip != null && gasTrip.Travelling || solidTrip != null && solidTrip.Travelling ||
                    procurement is IInterplanetaryRun && ((IInterplanetaryRun)procurement).Travelling;
            }
        }

        internal StationSupply(int item, int count, SurfaceOutlet[] sources, bool establishExport = false,
            Vector3 inlet = default(Vector3), long beltQuantity = 0, bool recurring = false)
            : this(item,count,sources,establishExport,inlet,beltQuantity,recurring,null) { }

        private StationSupply(int item,int count,SurfaceOutlet[] sources,bool establishExport,
            Vector3 inlet,long beltQuantity,bool recurring,Func<bool> paidPhotonRoute)
        {
            if (home == null || home.type == EPlanetType.Gas || home.factory == null || player.movementState != EMovementState.Walk ||
                player.currentOrder != null || player.inhandItemId != 0 || count <= 0)
                throw new InvalidOperationException("항성계 운송을 시작할 수 있는 지상 상태가 아닙니다.");
            factory = home.factory;
            this.sources = sources ?? new SurfaceOutlet[0];
            this.item = item;
            this.establishExport = establishExport;
            this.recurring = recurring;
            this.paidPhotonRoute=paidPhotonRoute;
            this.inlet = inlet;
            outletQuantity = beltQuantity;
            initial = player.package.GetItemCount(item);
            int room = CargoRoom();
            if (!recurring && room <= 0)
                throw new InvalidOperationException("물류 기지에서 화물을 받을 인벤토리 공간이 부족합니다.");
            goal = recurring ? count : Math.Min(room, count);
            if (hubGame != game)
            {
                hubGame = game;
                ownedHubs.Clear();
            }
            collector = FindCollector();
            if (CurrentSupplier() == null && (paidPhotonRoute==null || !paidPhotonRoute()))
            {
                if (AutomationActor.IsCompanion)
                {
                    if (recurring) throw new ProductionSiteUnavailable("이 자재를 보내는 물류 기지가 없습니다.");
                    throw new LocalSupplyNeeded(item);
                }
                if (!establishExport && (collector == null || !ChooseGas()))
                    throw new InvalidOperationException(LayoutPlanner.ItemName(item) + "을 공급할 물류 기지나 해당 가스 행성이 없습니다.");
                var needed = OreExpedition.NeededResearch(history, player.mecha);
                foreach (TechProto tech in needed)
                    research.Enqueue(tech);
                if (!establishExport)
                    QueueEquipment(collector.ID);
            }
            QueueEquipment(StationItem);
            QueueEquipment(ShipItem);
            Status = LayoutPlanner.ItemName(item) + " 항성계 물류 준비 중";
        }

        private PlanetData CurrentSupplier()
        {
            return recurring ? FactoryStock.Freight(factory).Supplier(item) : SourcePlanet(home, item);
        }

        // Commission a verified physical receiver's import line before sunrise.
        // A sleeping source has no advertised flow and never creates a DirectOutlet.
        internal static StationSupply ConnectReceiver(long units,SurfaceOutlet[] known,Func<bool> intact)
        {
            int load=(int)Math.Max(1,Math.Min(GameMain.history.logisticShipCarries,units));
            return new StationSupply(PhotonSupply.Item,load,known,false,AutomationActor.Current.position,units,true,intact);
        }

        private double outletRate;
        private int fleetTarget, priorLimit, priorHead, priorPort;
        internal static StationSupply Connect(int item,long units,SurfaceOutlet[] known,double rate)
        {
            var supply=Recurring(new MissingFactoryFeed(item,units),known);
            supply.outletRate=rate;
            return supply;
        }

        internal static int ScienceShips(int have,int slots,int required,bool advanced)
        {
            int limit=Math.Min(slots,advanced ? 10 : 3);
            return Math.Max(have,Math.Min(Math.Min(have+2,limit),required));
        }

        // Use the shared route's design bill for procurement. A short
        // orbital leg or a temporarily full slot can lower the instantaneous
        // purchase quote while the other ore is still waiting for ships.
        internal static int ScienceFleetNeed(FreightNetwork freight,StationComponent dock,bool advanced)
        {
            int live=freight.RequiredShips(dock.gid);
            if (advanced && live>0 && FreightNetwork.StandingDemand(dock,1120) &&
                FreightNetwork.StandingDemand(dock,1121) && FreightNetwork.StandingDemand(dock,1004))
                live=Math.Max(live,GasFleet(freight.SourceRate(1120),freight.Assigned(1120),freight.SourceRate(1121)));
            if (!advanced || live<=0 || !FreightNetwork.StandingDemand(dock,1004) ||
                !FreightNetwork.StandingDemand(dock,1003)) return live;
            return SharedFleet(live,freight.SourceRate(1004),freight.SourceRate(1003),
                freight.Assigned(1004),freight.Assigned(1003),GameMain.history.logisticShipCarries);
        }

        // Two simultaneous H2 consumers draw 60 and 50 per minute.
        // Leave capacity for the Ti slot when the first gas parcel lands.
        internal static int GasFleet(double source,double assigned,double deuterium)
        {
            return source>=110 && assigned<110 && deuterium>0 ? 3 : 0;
        }

        internal static int SharedFleet(int live,double titanium,double silicon,double tiFlow,double siFlow,int cargo)
        {
            if (live<=0 || titanium<=0 || silicon<=0 ||
                tiFlow>=Math.Min(300,titanium)-.01 && siFlow>=Math.Min(600,silicon)-.01) return live;
            return Math.Max(live,Math.Min(10,ShipsNeeded(Math.Min(300,titanium)+Math.Min(600,silicon),
                240,cargo,.8)));
        }

        internal static StationSupply Grow(int item,StationComponent dock,int target,SurfaceOutlet[] known)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !owner.Scaling || !owner.Owns(AutomationActor.Planet,dock) ||
                !FreightNetwork.StandingDemand(dock,item) || StationFeed.HasActive(dock,item)) return null;
            int slot=Array.FindIndex(dock.storage,s=>s.itemId==item && s.remoteLogic==ELogisticStorage.Demand &&
                s.localLogic==ELogisticStorage.None && s.keepMode==0);
            int port=Array.FindIndex(dock.slots,s=>s.storageIdx==slot+1 && s.dir==IODir.Output && s.beltId>0);
            if (slot<0 || port<0) return null;
            var fleet=new StationSupply(item,1,known,false,AutomationActor.Current.position,1,true) {
                receiver=dock,slot=slot,configured=true,fleetTarget=target,priorLimit=dock.storage[slot].max,
                priorHead=dock.slots[port].beltId,priorPort=port };
            fleet.PinReceiver();
            return fleet;
        }

        private void AdvanceFleet()
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !owner.Scaling || !owner.Owns(home,receiver) || StationFeed.HasActive(receiver,item) ||
                receiver.storage[slot].max!=priorLimit || receiver.storage[slot].localLogic!=ELogisticStorage.None ||
                receiver.storage[slot].keepMode!=0 || receiver.slots[priorPort].storageIdx!=slot+1 ||
                receiver.slots[priorPort].dir!=IODir.Output || receiver.slots[priorPort].beltId!=priorHead ||
                receiver.workShipDatas==null || fleetTarget>Math.Min(10,receiver.workShipDatas.Length))
                throw new ProductionSiteUnavailable("Import fleet reservation changed");
            int have=receiver.idleShipCount+receiver.workShipCount;
            int missing=fleetTarget-have;
            if (missing<=0) { Complete=true; return; }
            var pricing=FactoryStock.Freight(factory);
            bool grow=history.TechUnlocked(1312) && (item==1003 || item==1004) &&
                owner.Standing(home,item).Count()>1 && pricing.SourceRate(item)>0 &&
                pricing.Assigned(item)<Math.Max(owner.Rate(item),item==1003 ? 600 : 300);
            // A paid Green expansion reserves berths on both existing hubs.
            // Do not cancel the owned order when a delivery briefly fills
            // the receiver and the opening science estimate falls.
            bool staffed=owner.GreenReceipt>0 && (fleetTarget==10 || owner.ScalingSupply &&
                fleetTarget<=DysonResearch.PaidFleet(have,receiver.workShipDatas.Length,owner.GreenReceipt)) && have>0 &&
                history.currentTech==DysonForecast.StressTech && history.techQueueLength==1 &&
                FreightNetwork.StandingDemand(receiver,item) && pricing.SourceRate(item)>0;
            if (have>0 && !grow && !staffed && ScienceFleetNeed(pricing,receiver,history.TechUnlocked(1312))<fleetTarget)
            { Complete=true; return; }
            if (player.package.GetItemCount(ShipItem)<missing)
            {
                preparation=new AutoBuilder(new Dictionary<int,int>{{ShipItem,missing}},"물류선 증설",sources)
                    { ExpeditionEquipment=true, Phase=owner.Campaign, CommissioningPower=history.TechUnlocked(1312) };
                return;
            }
            if (!MoveToReceiver()) return;
            int held=player.package.GetItemCount(ShipItem);
            SupplyCompanionShips(player,receiver,fleetTarget);
            if (receiver.workShipCount+receiver.idleShipCount!=fleetTarget || held-player.package.GetItemCount(ShipItem)!=missing)
                throw new ProductionSiteUnavailable("Incomplete vessel registration");
            int maximum=LDB.items.Select(StationItem).prefabDesc.stationMaxItemCount+history.remoteStationExtraStorage;
            int size=LogisticsSimulation.RecurringBuffer(maximum,history.logisticShipCarries,fleetTarget);
            if (size>priorLimit) factory.transport.SetStationStorage(receiver.id,slot,item,size,
                ELogisticStorage.None,ELogisticStorage.Demand,player);
            FactoryStock.Changed(factory);
            Complete=true;
        }

        internal static StationSupply Recurring(MissingFactoryFeed need, SurfaceOutlet[] known)
        {
            var player = AutomationActor.Current;
            int load = (int)Math.Max(1, Math.Min(GameMain.history.logisticShipCarries, need.Units));
            bool mine = FactoryStock.Freight(player.factory).Supplier(need.Material) == null && OreExpedition.CanImport(player.factory, need.Material);
            var collector = mine ? FindCollector() : null;
            if (collector != null && player.planetData.star.planets.Any(world => world.type == EPlanetType.Gas &&
                world.gasItems != null && world.gasItems.Contains(need.Material) && GasCollectorTrip.PaidSite(world,collector,Vector3.zero).id > 0))
                mine = false;
            return new StationSupply(need.Material, load, known, mine, player.position, need.Units, true);
        }

        // A split shares the existing inventory, fleet and charging budget.
        // Only a free native socket may be purchased, never an occupied one.
        internal static bool SecondOrePort(StationComponent hub,int item)
        {
            if (hub==null || hub.slots==null || hub.storage==null || (item!=1003 && item!=1004) ||
                hub.workShipCount+hub.idleShipCount<=0 || StationFeed.HasActive(hub,item)) return false;
            int slot=Array.FindIndex(hub.storage,s=>s.itemId==item && s.max>0 && s.keepMode==0 &&
                s.remoteLogic==ELogisticStorage.Demand && s.localLogic==ELogisticStorage.None);
            return slot>=0 && hub.slots.Count(p=>p.dir==IODir.Output && p.beltId>0 && p.storageIdx==slot+1)==1 &&
                hub.slots.Any(p=>p.beltId==0 && (p.storageIdx==0 || p.storageIdx==slot+1));
        }

        internal static bool ExtraScienceSocket(StationComponent dock,int material)
        {
            if (dock==null || dock.slots==null || dock.storage==null ||
                dock.idleShipCount+dock.workShipCount<=0 || StationFeed.HasActive(dock,material)) return false;
            // Existing titanium discharges can already serve Yellow and
            // equipment. The Green bank only requires one spare discharge.
            int limit=material==1004 ? 5 : material==1003 ? 3 : material==1120 ? 2 : 0;
            if (limit==0) return false;
            int index=Array.FindIndex(dock.storage,x=>x.itemId==material && x.max>0 && x.keepMode==0 &&
                x.remoteLogic==ELogisticStorage.Demand && x.localLogic==ELogisticStorage.None);
            if (index<0) return false;
            int used=dock.slots.Count(x=>x.beltId>0 && x.dir==IODir.Output && x.storageIdx==index+1);
            return used>0 && used<limit && dock.slots.Any(x=>x.beltId==0 && (x.storageIdx==0 || x.storageIdx==index+1));
        }

        private bool optionalSocket;
        private bool newScienceReceiver;
        private bool staffedOpeningDock;

        internal static bool ExpansionSocket(StationComponent dock,int material)
        {
            if (dock==null || dock.storage==null || dock.slots==null ||
                dock.idleShipCount+dock.workShipCount<=0 || StationFeed.HasActive(dock,material) ||
                material!=1003 && material!=1004 && material!=1120 && material!=1121) return false;
            int i=Array.FindIndex(dock.storage,v=>v.itemId==material && v.max>0 && v.count>0 &&
                v.remoteLogic==ELogisticStorage.Demand && v.localLogic==ELogisticStorage.None && v.keepMode==0);
            return i>=0 && dock.slots.Any(p=>p.beltId==0 && SocketMatches(i,p.storageIdx));
        }

        internal static bool NeedReceiver(int hubs,double source,double transport,double free,double bill)
        {
            return hubs==2 && source>0 && transport>0 && free>=0 && bill>0 && free+.01<bill &&
                (source>transport+.01 || source>=bill*2);
        }

        internal static StationSupply ExpandScience(int material,double rate,SurfaceOutlet[] known)
        {
            var owner=RemoteIndustry.Current;
            var planet=AutomationActor.Planet;
            if (!AutomationActor.IsCompanion || owner==null || !owner.Scaling || owner.GreenReceipt<=0 ||
                planet==null || planet.factory==null || !(rate>0) || double.IsInfinity(rate) ||
                material!=1003 && material!=1004 && material!=1120 && material!=1121) return null;
            var freight=FactoryStock.Freight(planet.factory);
            if (freight.Supplier(material)==null) return null;
            var hubs=new[]{1003,1004,1120,1121}.SelectMany(id=>owner.Standing(planet,id)).Distinct().ToArray();
            bool larger=false;
            if (DysonResearch.StressShift(GameMain.gameTick,GameMain.history.currentTech))
            {
                double free=new SurfaceSupply(planet,GameMain.history,known).InstalledFeeds(material)
                    .Select(p=>p.PerMinute).DefaultIfEmpty().Max();
                larger=NeedReceiver(hubs.Length,freight.SourceRate(material),freight.TransportRate(material),
                    free,Math.Min(rate,material==1003 ? 192 : material==1004 ? 90 : material==1121 ? 75 : 180));
            }
            var serving=owner.Standing(planet,material).ToArray();
            bool fullFleet=serving.Length>0 && serving.All(h=>h.idleShipCount+h.workShipCount>=10 &&
                !StationFeed.HasActive(h,material));
            // A further ILS adds a large continuous charging load. Fill
            // the four paid fleets and prove recurring fuel before a fifth.
            bool capacity=owner.ScalingSupply && fullFleet && hubs.Length>=2 &&
                (hubs.Length<4 || hubs.All(h=>h.idleShipCount+h.workShipCount>=10) &&
                 FactoryStock.PowerSupplyReady(planet.factory)) &&
                Math.Min(owner.Rate(material),freight.SourceRate(material))>freight.TransportRate(material)+.01;
            if (!larger && !capacity && known.Any(o=>o.ItemId==material && o.SelfFed &&
                freight.IdleDischarge(o.EntityId,material))) return null;
            var docks=owner.Standing(planet,material).ToArray();
            bool saturated=capacity || larger && docks.Any(h=>h.idleShipCount+h.workShipCount>=10 &&
                h.storage.Any(x=>x.itemId==material && x.count>=x.max && x.max>0));
            foreach (var dock in docks.Where(h=>!saturated && ExpansionSocket(h,material)).OrderBy(h=>h.slots.Count(x=>x.beltId>0)))
            {
                int slot=Array.FindIndex(dock.storage,x=>x.itemId==material);
                if (!SocketRoute(dock,slot)) continue;
                var extra=Connect(material,1000,known,rate);
                extra.receiver=dock;
                extra.slot=slot;
                extra.optionalSocket=extra.priorOrder=extra.configured=true;
                extra.PinReceiver();
                Debug.Log("DSP Layout Planner site search: expansion socket tick="+GameMain.gameTick+
                    " item="+material+" gid="+dock.gid+" stock="+dock.storage[slot].count);
                return extra;
            }
            // A blocked station is not a feed. The normal receiver survey
            // buys the ILS, first vessel, power and belt before taking credit.
            if (!capacity && hubs.Length>=3 || docks.Length==0 || docks.Any(h=>StationFeed.HasActive(h,material)) ||
                !capacity && !docks.Any(h=>h.storage.Any(x=>x.itemId==material && x.count>=x.max && x.max>0)) ||
                !GameMain.history.ItemUnlocked(StationItem) || !GameMain.history.ItemUnlocked(ShipItem) ||
                !GameMain.history.ItemUnlocked(2001) || owner.NoReceiverSpace(planet)) return null;
            var receiver=Connect(material,1000,known,rate);
            receiver.newScienceReceiver=true;
            Debug.Log("DSP Layout Planner site search: expansion receiver tick="+GameMain.gameTick+" item="+material);
            return receiver;
        }

        internal static bool SocketMatches(int slot,int filter)
        {
            return slot>=0 && (filter==0 || filter==slot+1);
        }

        // A free port index alone does not establish a buildable path.
        // Price the same two-tile clearance that BeginOutlet will recheck.
        private static bool SocketRoute(StationComponent dock,int slot)
        {
            var actor=AutomationActor.Current;
            var belt=LDB.items.Select(2001);
            if (belt==null || !GameMain.history.ItemUnlocked(2001) || slot<0) return false;
            var map=new SurfaceSupply(AutomationActor.Planet,GameMain.history);
            var plan=map.PlanOutlet(dock,belt,actor.position,actor.position,actor.mecha.buildArea-2,true);
            return plan!=null && plan.Port>=0 && plan.Port<dock.slots.Length &&
                SocketMatches(slot,dock.slots[plan.Port].storageIdx);
        }

        // Keep existing cargo, orders, fleet and energy settings. If an
        // ore tower is boxed in, survey a vacant slot on the paid gas hub.
        internal static StationSupply AddScienceSocket(StationComponent dock,int material,double rate,SurfaceOutlet[] known)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !owner.Scaling || !ExtraScienceSocket(dock,material) ||
                !owner.Owns(AutomationActor.Planet,dock)) return null;
            int index=Array.FindIndex(dock.storage,x=>x.itemId==material && x.max>0 && x.keepMode==0 &&
                x.remoteLogic==ELogisticStorage.Demand && x.localLogic==ELogisticStorage.None);
            bool vacant=false;
            if (!SocketRoute(dock,index))
            {
                if ((material!=1004 && material!=1003) || !AutomationActor.IsCompanion) return null;
                var spare=owner.Standing(AutomationActor.Planet,1120).FirstOrDefault(h=>h!=dock &&
                    h.idleShipCount+h.workShipCount>0 && h.slots!=null && !StationFeed.HasActive(h,material) &&
                    !FreightNetwork.HasOutlet(h,material) && !h.storage.Any(x=>x.itemId==material) &&
                    h.storage.All(x=>x.itemId!=0 || x.count==0 && x.localOrder==0 && x.remoteOrder==0 &&
                        x.keepMode==0 && x.localLogic==ELogisticStorage.None && x.remoteLogic==ELogisticStorage.None) &&
                    SocketRoute(h,Array.FindIndex(h.storage,x=>x.itemId==0)));
                if (spare==null) return null;
                Debug.Log("DSP Layout Planner site search: alternate socket tick="+GameMain.gameTick+
                    " item="+material+" blocked="+dock.gid+" receiver="+spare.gid);
                dock=spare;
                vacant=true;
            }
            var extra=Connect(material,1000,known,rate);
            if (extra==null) return null;
            extra.receiver=dock;
            extra.optionalSocket=true;
            extra.slot=vacant ? -1 : index;
            extra.managed=vacant;
            extra.priorOrder=extra.configured=!vacant;
            extra.PinReceiver();
            Debug.Log("DSP Layout Planner site search: gravity socket tick="+GameMain.gameTick+" dock="+dock.gid+" item="+material);
            return extra;
        }

        internal static bool CanStartRecurring(PlanetFactory factory, int item)
        {
            var history = GameMain.history;
            if(factory==null || factory.transport==null || factory.transport.stationPool==null || history==null) return false;
            if (!history.ItemUnlocked(StationItem) || !history.ItemUnlocked(ShipItem) || !history.ItemUnlocked(2001)) return false;
            var world = factory.planet;
            var exporter = FactoryStock.Freight(factory).Supplier(item);
            bool attached=false;
            for (int i = 1; exporter != null && i < factory.transport.stationCursor; i++)
            {
                var s = factory.transport.stationPool[i];
                if(s==null || s.id!=i || s.storage==null) continue;
                if(FactoryStock.Foreign(factory,s.entityId))
                {
                    if(s.storage.Any(x=>x.itemId==item && x.localLogic==ELogisticStorage.Supply &&
                        x.remoteLogic==ELogisticStorage.Demand && RemoteOreStation.Unreserved(x)>0) &&
                        PlayerStock.Rate(factory,-item)>0) return false;
                    continue;
                }
                if (FreightNetwork.StandingDemand(s, item) && !StationFeed.HasActive(s, item))
                {
                    var owner=RemoteIndustry.Current;
                    attached=true;
                    if (owner!=null && owner.Scaling && owner.Owns(world,s) && SecondOrePort(s,item)) return true;
                }
            }
            // An older, fully connected tower may precede a new receiver.
            if (attached) return false;
            if (AutomationActor.IsCompanion)
            {
                if(exporter==null) return false;
                var industry=RemoteIndustry.Current;
                if(industry!=null && (RemoteSmelter.Ore(item)>0 || RemoteAssembly.Primary(item)>0) &&
                    industry.Receiver(world,item,true)==0)
                    return !industry.NoReceiverSpace(world) && industry.CanSparePort(world,true);
                return true;
            }
            return exporter != null || OreExpedition.CanImport(factory, item) ||
                history.ItemUnlocked(ItemProto.stationCollectorId) && world.star.planets.Any(body => body.type == EPlanetType.Gas &&
                    body.gasItems != null && body.gasItems.Contains(item));
        }

        internal static bool CanGet(PlanetData planet, int item)
        {
            if (planet == null)
                return false;
            return SourcePlanet(planet, item) != null || planet.star.planets.Any(world => world.type == EPlanetType.Gas &&
                world.gasItems != null && world.gasItems.Contains(item));
        }

        private static ItemProto FindCollector()
        {
            ItemProto proto = LDB.items.Select(ItemProto.stationCollectorId);
            return proto != null && proto.prefabDesc != null && proto.prefabDesc.isCollectStation && proto.BuildInGas ? proto : null;
        }

        internal static double EstimateGasMinutes(PlanetData home, int item, long count)
        {
            ItemProto collector = FindCollector();
            return collector == null ? double.PositiveInfinity : home.star.planets.Select(world => GasMinutes(home, world, collector, item, count)).Min();
        }

        private static double GasMinutes(PlanetData home, PlanetData world, ItemProto collector, int item, long count)
        {
            if (world.type != EPlanetType.Gas || world.gasItems == null || world.gasSpeeds == null)
                return double.PositiveInfinity;
            int index = Array.IndexOf(world.gasItems, item);
            if (index < 0 || index >= world.gasSpeeds.Length)
                return double.PositiveInfinity;
            GameHistoryData history = GameMain.history;
            PrefabDesc desc = collector.prefabDesc;
            double rate = LogisticsSimulation.CollectorPerMinute(world.gasSpeeds[index], desc.stationCollectSpeed,
                world.gasTotalHeat, desc.workEnergyPerTick, history.miningSpeedScale);
            AstroData[] astros = home.galaxy.astrosData;
            double distance = (world.uPosition - home.uPosition).magnitude + astros[home.id].uRadius + astros[world.id].uRadius;
            ItemProto receivingStation = LDB.items.Select(StationItem);
            if (receivingStation == null || LogisticsSimulation.ShipTripEnergy(distance, history.logisticShipSailSpeedModified) >
                receivingStation.prefabDesc.stationMaxEnergyAcc)
                return double.PositiveInfinity;
            double setup=0;
            var actor=AutomationActor.Current;
            if (RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling && actor.package.GetItemCount(collector.ID)==0)
            {
                if (actor.mecha.maxSailSpeed<=0 || rate<=0) return double.PositiveInfinity;
                var r=LDB.recipes.Select(111);
                int missing=RemoteGas.MissingCells(actor,r);
                var bill=r.Items.Select((id,i)=>new {id,i}).Where(p=>p.id!=2207).ToDictionary(p=>p.id,p=>r.ItemCounts[p.i]);
                if (missing>0) bill[2206]=missing;
                if (!RemoteIndustry.Current.HasDock(home)) bill[StationItem]++;
                if (!HasOwnedHub(home)) bill[ShipItem]=1;
                var budget=new ConstructionBudget(actor,new SurfaceSupply(home,history));
                setup=budget.Minutes(bill)+BatteryCharge.EstimateMinutes(2207,missing)+
                    r.TimeSpend/(3600d*Math.Max(.01,actor.mecha.replicateSpeed))+1/60d;
                if (r.preTech!=null && !history.TechUnlocked(r.preTech.ID))
                    setup+=DysonForecast.HashesRemaining(r.preTech,history.TechState(r.preTech.ID))/(3600d*Math.Max(1,history.techSpeed));
            }
            double cruise = RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling ?
                actor.mecha.maxSailSpeed*.75 : Math.Max(75,actor.mecha.maxSailSpeed*.75);
            double travel = ExpeditionSimulation.TransitSeconds(distance, cruise, InterplanetaryFlight.Acceleration) / 30;
            return setup + travel + LogisticsSimulation.DeliveryMinutes((int)Math.Min(int.MaxValue, count), rate, history.logisticShipCarries,
                distance, history.logisticShipSailSpeedModified);
        }

        internal static PlanetData SourcePlanet(PlanetData home, int item)
        {
            var industry=RemoteIndustry.Current;
            if (industry!=null && CompanionOre.Supported(item)) return industry.Exporter(home,item);
            if (industry!=null && (RemoteSmelter.Ore(item)>0 || RemoteAssembly.Primary(item)>0))
            {
                var own=industry.Exporter(home,item);
                if(own!=null) return own;
            }
            GalacticTransport transport = GameMain.data.galacticTransport;
            PlanetData best = null;
            double bestDistance = double.PositiveInfinity;
            for (int index = 1; index < transport.stationCursor; index++)
            {
                StationComponent station = transport.stationPool[index];
                if (station == null || station.gid != index || station.planetId == home.id || station.planetId / 100 != home.id / 100 ||
                    station.storage == null || !station.storage.Any(slot => slot.itemId == item && slot.remoteLogic == ELogisticStorage.Supply &&
                        (slot.remoteSupplyCount > 0 || station.isCollector && Collects(station, item) || SolidExportTrip.KnownSupply(station, item))))
                    continue;
                PlanetData other = home.star.planets.FirstOrDefault(planet => planet.id == station.planetId);
                if (other == null)
                    continue;
                double distance = (other.uPosition - home.uPosition).sqrMagnitude;
                if (distance < bestDistance)
                {
                    best = other;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private static bool Collects(StationComponent station, int item)
        {
            int index = station.collectionIds == null ? -1 : Array.IndexOf(station.collectionIds, item);
            return index >= 0 && station.collectionPerTick != null && index < station.collectionPerTick.Length && station.collectionPerTick[index] > 0;
        }

        private bool ChooseGas()
        {
            double best = double.PositiveInfinity;
            bool finishingPaid = false;
            foreach (PlanetData world in home.star.planets)
            {
                double score = GasMinutes(home, world, collector, item, goal);
                if (double.IsInfinity(score)) continue;
                bool paid = GasCollectorTrip.PaidSite(world,collector,Vector3.zero).id > 0;
                if (paid && !finishingPaid || paid == finishingPaid && score < best)
                {
                    best = score;
                    gas = world;
                    finishingPaid = paid;
                }
            }
            return gas != null;
        }

        private void QueueEquipment(int id)
        {
            if (history.ItemUnlocked(id))
                return;
            ItemProto proto = LDB.items.Select(id);
            TechProto tech = proto == null || proto.handcraft == null ? null : proto.handcraft.preTech;
            if (tech == null)
                throw new InvalidOperationException(LayoutPlanner.ItemName(id) + "의 정상 해금 경로가 없습니다.");
            if (!research.Contains(tech))
                research.Enqueue(tech);
        }

        private bool stalledStation;
        private void RecheckStation(bool stop)
        {
            stalledStation=stop;
            if(walk!=null) { walk.Dispose(); walk=null; }
            nextTick=GameMain.gameTick;
        }
        public void Tick()
        {
            if(stalledStation && !Complete)
            {
                stalledStation=false;
                throw new ProductionSiteUnavailable("물류 기지 작업을 잠시 미뤘어") { WaitExpired=true };
            }
            if(JobWatch.Sample!=null)
            {
                var sample=JobWatch.Sample;
                sample.Note(this,"StationSupply",preparation!=null ? "kit" : configured ? "shipment" :
                    receiver==null ? "survey" : "receiver",item,previousSupply,RecheckStation);
                sample.Add(previousCharge);
                sample.Stock(receiver,item,true);
                if(receiver!=null && receiver.storage!=null && slot>=0 && slot<receiver.storage.Length &&
                    receiver.storage[slot].itemId==item && receiver.storage[slot].remoteOrder>0 &&
                    GameMain.gameTick<progressDeadline) sample.Moving();
                if(Travelling) sample.Moving();
                if(research.Count>0 && history.currentTech>0) sample.Add(history.TechState(history.currentTech).hashUploaded);
            }
            if (Complete || GameMain.isPaused)
                return;
            if (GameMain.data != game || AutomationActor.Current != player || !player.isAlive)
                throw new InvalidOperationException("항성계 물류를 시작한 플레이어 또는 세이브가 바뀌었습니다.");
            if (procurement != null)
            {
                procurement.Tick();
                Status = procurement.Status;
                var charge=procurement as BatteryCharge;
                if(charge!=null && charge.Parked) throw new ProductionSiteUnavailable(Status);
                if (procurement.Complete)
                {
                    procurement.Dispose();
                    procurement = null;
                    if(manualFreight)
                    {
                        Complete=true;
                        Status=LayoutPlanner.ItemName(item)+" 직접 운송 완료 · 수입 기지 증설 부지 대기";
                    }
                    else if (preparation != null)
                        preparation.ResumeAfterExpedition();
                }
                return;
            }
            if (gasTrip != null)
            {
                gasTrip.Tick();
                Status = gasTrip.Status;
                if (gasTrip.Complete)
                {
                    gasTrip.Dispose();
                    gasTrip = null;
                    gasInstalled = true;
                    FactoryStock.Changed(factory);
                    progressDeadline = 0;
                }
                return;
            }
            if (solidTrip != null)
            {
                try { solidTrip.Tick(); }
                catch (SupplyShortage shortage)
                {
                    if (solidTrip.Travelling)
                        throw;
                    solidTrip.Dispose();
                    solidTrip = null;
                    useCourier = true;
                    Status = LayoutPlanner.ItemName(shortage.Item) + " 수출 기지 자재 부족 · 원정 채굴로 전환";
                    return;
                }
                Status = solidTrip.Status;
                if (solidTrip.Complete)
                {
                    useCourier = !solidTrip.Installed;
                    exportFailure = solidTrip.Failure;
                    FactoryStock.Changed(factory);
                    solidTrip.Dispose();
                    solidTrip = null;
                    progressDeadline = 0;
                }
                return;
            }
            if (AutomationActor.Planet != home || player.factory != factory || player.sailing || player.inhandItemId != 0)
                throw new InvalidOperationException("물류 기지에서 작업하던 이카루스의 행성이나 상태가 바뀌었습니다.");
            try { TickHome(); }
            catch (SupplyShortage shortage)
            {
                if (BatteryCharge.CanMake(shortage.Item))
                    procurement = new BatteryCharge(shortage.Item, shortage.Needed, sources);
                else if (OreExpedition.CanImport(factory, shortage.Item))
                    procurement = RemoteIndustry.Current!=null && CompanionOre.Supported(shortage.Item)
                        ? (IAutomaticConstruction)new RemoteProject(shortage.Item,shortage.Needed,shortage.Outstanding,sources,Vector3.zero,0,true)
                        : CompanionOre.Supported(shortage.Item)
                        ? (IAutomaticConstruction)new CompanionOre(shortage.Item, shortage.Needed, shortage.Outstanding)
                        : new OreExpedition(shortage.Item, shortage.Needed);
                else
                    throw;
                Status = procurement.Status;
            }
        }

        private void TickHome()
        {
            long tick = GameMain.gameTick;
            if (receiver!=null && (tick>=nextTick || preparation!=null)) VerifyStation();
            if (preparation != null)
            {
                try { preparation.Tick(); }
                catch (ProductionSiteUnavailable)
                {
                    if (outletPlan == null || recurring)
                        throw;
                    preparation.Dispose();
                    preparation = null;
                    outletPlan = null;
                    return;
                }
                Status = LayoutPlanner.ItemName(item) + " 항성계 물류\n" + preparation.Status;
                if (!preparation.Complete)
                    return;
                if (buildingStation)
                {
                    int entityId = preparation.GetFacility(StationItem);
                    if (entityId<=0 || entityId>=factory.entityCursor || factory.transport==null ||
                        factory.entityPool[entityId].stationId<=0 || factory.entityPool[entityId].stationId>=factory.transport.stationCursor)
                        throw DetachReceiver();
                    receiver = factory.transport.GetStationComponent(factory.entityPool[entityId].stationId);
                    if (receiver == null || !receiver.isStellar || receiver.isCollector || receiver.gid <= 0)
                        throw DetachReceiver();
                    managed=true;
                    PinReceiver();
                    VerifyStation();
                    if (RemoteIndustry.Current!=null) RemoteIndustry.Current.RegisterHub(factory,receiver);
                    else ownedHubs[home.id] = receiver.gid;
                    ImportStationPower.Commission(factory, receiver);
                    managed = true;
                    buildingStation = false;
                }
                else if (outletPlan != null)
                    EnableOutlet(tick);
                preparation.Dispose();
                preparation = null;
                return;
            }
            if (tick < nextTick)
                return;
            nextTick = tick + 6;
            if (SurfaceWalk.Pending(ref walk, tick))
            {
                if (walk.RecoveryStatus != null) Status = walk.RecoveryStatus;
                return;
            }
            if (player.currentOrder != null)
                throw new ForeignOrder("다른 이동 명령이 들어와 물류 작업을 정지했습니다.");
            if (research.Count > 0)
            {
                TechProto tech = research.Dequeue();
                if (!history.TechUnlocked(tech.ID))
                    preparation = new AutoBuilder(tech, sources);
                return;
            }
            if (receiver == null)
            {
                try { PrepareReceiver(); if (receiver!=null) PinReceiver(); }
                catch(ProductionSiteUnavailable)
                {
                    var industry=RemoteIndustry.Current;
                    if(receiverSurvey==null || industry==null || receiverSite!=null) throw;
                    industry.NoReceiverPad();
                    CloseSurvey();
                    if(!DirectFreight(industry)) throw;
                }
                return;
            }
            if (pendingOutlet != null)
            {
                VerifyOutlet(tick);
                return;
            }
            VerifyStation();
            if (fleetTarget>0) { AdvanceFleet(); return; }
            int delivered = player.package.GetItemCount(item) - initial;
            if (!recurring && managed && configured && outletQuantity==0 && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Scaling && RemoteIndustry.Current.Campaign.Controller!=null &&
                RemoteIndustry.Current.Campaign.Controller.OpeningDock(item,receiver))
            {
                staffedOpeningDock=true;
                StopNewOrders();
                Complete=true;
                Status="Hub export staffed";
                return;
            }
            if (!recurring && delivered >= goal)
            {
                StopNewOrders();
                Status = LayoutPlanner.ItemName(item) + " " + delivered + "개 물류선 도착·수거 완료";
                Complete = true;
                return;
            }
            if (!configured)
                ConfigureReceiver();
            StationStore store = receiver.storage[slot];
            if (RemoteOreStation.Unreserved(store)>0 && !recurring)
            {
                if (managed && !directAttempted && inlet.sqrMagnitude > 1 && outletQuantity > 0)
                {
                    directAttempted = true;
                    if (BeginOutlet())
                        return;
                }
                if (MoveToReceiver())
                    TakeCargo(Math.Min(goal - delivered, store.count));
                return;
            }
            if (receiver.idleShipCount + receiver.workShipCount == 0)
            {
                if (!managed)
                    throw DetachReceiver();
                if (player.package.GetItemCount(ShipItem) == 0)
                {
                    // The first vessel is part of the import job, just like later
                    // fleet additions. A permanent vessel factory may need this very dock.
                    preparation = new AutoBuilder(ShipItem, 1, sources) {
                        ExpeditionEquipment=AutomationActor.IsCompanion && RemoteIndustry.Current!=null &&
                            RemoteIndustry.Current.Scaling && RemoteIndustry.Current.Owns(home,receiver) };
                    return;
                }
                if (!MoveToReceiver())
                    return;
                if (AutomationActor.IsCompanion) RegisterCompanionShip(player, receiver);
                else
                {
                    ItemBundle transferred;
                    factory.EntityFastFillIn(receiver.entityId, true, out transferred);
                }
                if (receiver.idleShipCount + receiver.workShipCount == 0)
                    throw new InvalidOperationException("인벤토리의 물류선을 기지에 등록할 수 없습니다.");
            }

            if(paidPhotonRoute!=null && !paidPhotonRoute())
                throw new ProductionSiteUnavailable("개척 행성 광선 수신기의 출고 경로가 변경됐습니다.");
            PlanetData supplier = CurrentSupplier();
            if (supplier==null && RemoteIndustry.Current!=null && CompanionOre.Supported(item))
            {
                // Reserving the last load can take free supply below the minimum
                // while this station's vessel is already en route. Keep its order
                // and the normal progress deadline, without advertising a live mine.
                if (!recurring && store.remoteOrder>0 && receiver.workShipCount>0)
                {
                    TrackShipment(tick,null,delivered,store);
                    return;
                }
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item)+" 수출 광산과 벨트를 재점검합니다.");
            }
            if (recurring && recurringPort < 0)
            {
                if (directAttempted || !BeginOutlet())
                {
                    if (optionalSocket && !directAttempted && AutomationActor.IsCompanion) throw DetachReceiver();
                    throw new ProductionSiteUnavailable(exportFailure ?? "상시 수입 벨트를 연결할 기지 출구가 없습니다.");
                }
                directAttempted = outletPlan!=null;
                return;
            }
            if (recurring && (supplier != null || paidPhotonRoute!=null))
            {
                var port = receiver.slots[recurringPort];
                if (port.beltId != recurringBelt || port.dir != IODir.Output || port.storageIdx != slot + 1)
                    throw new ProductionSiteUnavailable("건설한 수입 벨트의 기지 연결이 바뀌었습니다.");
                var outlet = FactoryStock.In(factory).FirstOrDefault(o => o.EntityId == recurringEnd && o.ItemId == item && o.SelfFed);
                if(outlet==null && paidPhotonRoute!=null)
                {
                    if(recurringEnd<=0 || recurringEnd>=factory.entityCursor || factory.entityPool[recurringEnd].id!=recurringEnd ||
                        factory.entityPool[recurringEnd].beltId<=0 || !FreightNetwork.HasOutlet(receiver,item))
                        throw new ProductionSiteUnavailable("임계 광자 수입선이 끊겼습니다.");
                    recurringPort=-1;
                    configured=false;
                    Complete=true;
                    Status="임계 광자 수입선 연결 · 일조가 회복되면 자동 운항";
                    return;
                }
                Vector3 forward;
                if (outlet == null || !outlet.TryGetOpenDirection(factory, out forward))
                    throw new ProductionSiteUnavailable("수출 생산량·물류선·전력으로 유지할 수 있는 항성 간 공급량이 없습니다.");
                if (RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                    RemoteIndustry.Current.Owns(home,receiver)) SurfaceSupply.ReserveExit(factory,outlet);
                // The paid ship and ordinary station can fill the belt while Icarus builds downstream.
                DirectOutlet = outlet;
                recurringPort = -1;
                configured = false;
                Complete = true;
                Status = LayoutPlanner.ItemName(item) + " 상시 수입 벨트 연결 완료 · 물류선 자동 운항 중";
                return;
            }
            if (supplier == null && recurring && (useCourier || exportAttempted || gasInstalled))
                throw new ProductionSiteUnavailable(exportFailure ?? "상시 납품할 수 있는 수출 채굴기 또는 궤도 채집기의 출력을 확인하지 못했습니다.");
            if (supplier == null && useCourier)
            {
                procurement = new OreExpedition(item, goal - delivered);
                return;
            }
            if (supplier == null && establishExport && !exportAttempted)
            {
                solidTrip = new SolidExportTrip(item, recurring ? goal : goal - delivered, sources, receiver);
                exportAttempted = true;
                return;
            }
            if (supplier == null && !gasInstalled && gas != null)
            {
                if (player.package.GetItemCount(collector.ID) == 0 && GasCollectorTrip.PaidSite(gas, collector, Vector3.zero).id == 0)
                {
                    preparation = new AutoBuilder(collector.ID, 1, sources);
                    return;
                }
                double cruise;
                ItemProto fuel;
                int more;
                if (!OreExpedition.FuelPlan(player, out cruise, out fuel, out more))
                {
                    preparation = new AutoBuilder(fuel.ID, player.package.GetItemCount(fuel.ID) + more, sources);
                    return;
                }
                ReactorFuel.LoadForTravel(player);
                gasTrip = new GasCollectorTrip(gas, collector, item, cruise);
                return;
            }
            TrackShipment(tick, supplier, delivered, store);
        }

        internal static void RegisterCompanionShip(Player worker, StationComponent station)
        {
            SupplyCompanionShips(worker,station,1);
        }

        internal static void SupplyCompanionShips(Player worker, StationComponent station, int target)
        {
            // EntityFastFillIn also reads the human's inventory, including cargo
            // unrelated to the single ship requested by this job.
            if (!station.isStellar || station.isCollector || station.isVeinCollector ||
                station.workShipDatas == null || station.workShipDatas.Length == 0) return;
            int inc,missing=Math.Min(target,Math.Min(10,station.workShipDatas.Length))-station.workShipCount-station.idleShipCount;
            if (missing>0) station.idleShipCount+=worker.package.TakeItem(ShipItem,missing,out inc);
        }

        internal static int GasBeltKit(int item,int parts,long reserved,int held,int room)
        {
            return item==1120 || item==1121 ? OutletKit(parts,reserved,held,room) : 0;
        }

        internal static int OreBeltKit(int item,int parts,long reserved,int held,int room)
        {
            return item==1003 || item==1004 ? OutletKit(parts,reserved,held,room) : 0;
        }

        private static int OutletKit(int parts,long reserved,int held,int room)
        {
            if (parts<=0 || reserved<0 || held<0 || room<=0 ||
                reserved>int.MaxValue-parts || reserved+parts<=held || reserved+parts>held+(long)room) return 0;
            return (int)reserved+parts;
        }

        private bool BeginOutlet()
        {
            ItemProto belt = LDB.items.dataArray.Where(proto => proto != null && proto.prefabDesc != null && proto.prefabDesc.isBelt &&
                history.ItemUnlocked(proto.ID)).OrderBy(proto => LayoutPlanner.BeltPerMinute(proto)).FirstOrDefault();
            if (belt == null || !recurring && CurrentSupplier() == null || StationFeed.HasActive(receiver, item))
                return false;
            var map = new SurfaceSupply(home, history);
            if (recurring && paidPhotonRoute==null && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                RemoteIndustry.Current.Owns(home,receiver))
            {
                var bids=new List<BeltBid>();
                var layouts=new Dictionary<int,SurfaceSupply.StationOutletPlan>();
                var budget=new ConstructionBudget(player,map);
                double rate=outletRate>0 ? outletRate : RemoteIndustry.Current.Rate(item);
                int missingBelt=0,missingCount=0;
                var choices=LDB.items.dataArray.Where(t=>t!=null && t.prefabDesc!=null && t.prefabDesc.isBelt &&
                    history.ItemUnlocked(t.ID)).OrderBy(t=>LayoutPlanner.BeltPerMinute(t)).ToArray();
                // This bid buys one outlet. Further flow needs a separately paid path.
                rate=Math.Min(rate,LayoutPlanner.BeltPerMinute(choices.Last()));
                foreach (var type in choices)
                {
                    double speed=LayoutPlanner.BeltPerMinute(type);
                    if (speed<rate) continue;
                    // A legal two-tile output can leave no exit to a furnace.
                    // Price onward clearance while the original sockets are
                    // still free. The ore search also includes the short bids.
                    var layout=map.PlanOutlet(receiver,type,player.position,inlet,player.mecha.buildArea-2,
                    item==1003 || item==1004 || recurring && (item==1120 || item==1121) &&
                    RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling);
                    if (layout==null) continue;
                    var bill=layout.Parts.Where(p=>p.objId<=0).GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
                    bool stocked=bill.All(p=>player.package.GetItemCount(p.Key)+MallStock.CollectableCount(factory,p.Key)
                        -FactoryStock.InstallationNeeds(factory).Due(p.Key)>=p.Value);
                    if (!stocked && missingBelt==0 && bill.ContainsKey(type.ID))
                    { missingBelt=type.ID; missingCount=bill[type.ID]; }
                    bids.Add(new BeltBid(type.ID,speed,budget.Minutes(bill),true,stocked,true));
                    layouts[type.ID]=layout;
                }
                int choice=OutletBelt(rate,bids);
                if (choice==0 && missingBelt!=0)
                {
                    // The receiver has already been paid for. Keep its demand
                    // slot pinned while procuring the unlocked belt, then survey
                    // the station again. Never treat a quoted outlet as built.
                    long reserved=FactoryStock.InstallationNeeds(factory).Due(missingBelt);
                    int held=player.package.GetItemCount(missingBelt);
                    int room=ReactorFuel.Room(player.package,LDB.items.Select(missingBelt));
                    int kit=GasBeltKit(item,missingCount,reserved,held,room);
                if (kit==0 && (history.TechUnlocked(1705) || history.TechUnlocked(1312) &&
                    receiver.idleShipCount+receiver.workShipCount>0))
                        kit=OreBeltKit(item,missingCount,reserved,held,room);
                    if (kit>0 && RemoteIndustry.Current.Campaign.Local(factory))
                    {
                        preparation=new AutoBuilder(new Dictionary<int,int>{{missingBelt,kit}},
                            "수입 기지 출력 벨트 준비",sources) { Phase=RemoteIndustry.Current.Campaign,
                                ExpeditionEquipment=true,CommissioningPower=true };
                        return true;
                    }
                    FactoryStock.InstallationNeeds(factory).Record(missingBelt,missingCount);
                    throw new ProductionSiteUnavailable("Waiting for outlet belt kit");
                }
                layouts.TryGetValue(choice,out outletPlan);
            }
            else outletPlan = map.PlanStationOutlet(receiver, belt, player.position, inlet, player.mecha.buildArea - 2);
            if (outletPlan == null)
            {
                exportFailure = map.StationOutletFailure;
                return false;
            }
            VerifyStation();
            if (outletPlan.Port<0 || outletPlan.Port>=receiver.slots.Length) throw DetachReceiver();
            outletIndex=receiver.slots[outletPlan.Port].storageIdx;
            if (outletIndex!=0 && outletIndex!=slot+1) throw DetachReceiver();
            preparation = new AutoBuilder(outletPlan.Parts, outletPlan.Stand, "물류 기지 출력 벨트 설치", sources, 1, receiver);
            // Independent outlet extensions need the same paid generation
            // record as a new tower. Otherwise the subsequent reservation
            // cannot distinguish a surviving belt from an entity ID reuse.
            var owner=RemoteIndustry.Current;
            if (recurring && owner!=null && owner.Scaling && owner.Owns(home,receiver) &&
                (item==1003 || item==1004 || item==1120 || item==1121))
                preparation.Phase=owner.Campaign;
            preparation.LeaveOverlap(outletPlan.Escape);
            return true;
        }

        private void EnableOutlet(long tick)
        {
            VerifyStation();
            BuildPreview first = outletPlan.Parts[0], end = outletPlan.Parts[outletPlan.Parts.Length - 1];
            int firstEntity = preparation.GetBuiltEntity(first), lastEntity = preparation.GetBuiltEntity(end);
            int beltId = factory.entityPool[firstEntity].beltId, port = outletPlan.Port;
            outletPlan = null;
            if (lastEntity<=0 || !StationFeed.OutputPort(factory,receiver,port,beltId,outletIndex))
                throw DetachReceiver();
            if (recurring)
            {
                // This is an ordinary native demand slot. Its buffer, fleet and belt continue working after a reload.
                lock (receiver.storage) receiver.slots[port].storageIdx = slot + 1;
                recurringPort = port;
                recurringBelt = beltId;
                recurringEnd = lastEntity;
                FactoryStock.Changed(factory);
                return;
            }
            PlanetData supplier = CurrentSupplier();
            if (supplier == null) return;
            double metres = RouteDistance(supplier);
            float sail = Math.Max(1f, history.logisticShipSailSpeedModified);
            long energy = receiver.CalcTripEnergyCost(metres, sail, history.logisticShipWarpDrive);
            double power = new SurfacePower(home, history).AvailableFraction(receiver.entityId, false);
            if (power <= 0 || energy > receiver.energyMax)
                return;
            double chargeSeconds = energy / (Math.Max(1, receiver.energyPerTick) * power * 60);
            double rate = LogisticsSimulation.ExportRate(LayoutPlanner.BeltPerMinute(end.item), receiver.idleShipCount + receiver.workShipCount,
                history.logisticShipCarries, FreightNetwork.FlightSeconds(home,supplier,receiver,item,history), chargeSeconds);
            if (rate <= 0)
                return;
            ItemProto hub = LDB.items.Select(factory.entityPool[receiver.entityId].protoId);
            pendingFeed = new StationFeed(factory, receiver, slot, port, beltId, item, outletQuantity,
                hub.prefabDesc.stationMaxItemCount + history.remoteStationExtraStorage);
            lock (receiver.storage)
            {
                receiver.slots[port].storageIdx = slot + 1;
                pendingFeed.Register();
            }
            pendingOutlet = new SurfaceOutlet(lastEntity, item, end.item.ID, end.lpos, rate, new int[0], station: pendingFeed);
            outletDeadline = tick + 3600;
        }

        private void VerifyOutlet(long tick)
        {
            Vector3 forward;
            if (pendingOutlet.TryGetOpenDirection(factory, out forward) && pendingOutlet.HasCargo(factory))
            {
                FactoryStock.Add(factory, new[] { pendingOutlet });
                DirectOutlet = pendingOutlet;
                pendingFeed = null;
                pendingOutlet = null;
                configured = false;
                Complete = true;
                Status = LayoutPlanner.ItemName(item) + " 물류 기지 출력 벨트에서 도착한 화물을 확인했습니다.";
                return;
            }
            if (tick >= outletDeadline)
            {
                pendingFeed.ClearOutput(player);
                pendingFeed = null;
                pendingOutlet = null;
                configured = false;
                return;
            }
            Status = "물류 기지 출력 벨트로 첫 화물을 보내는 중";
        }

        internal int ReturnByCourier()
        {
            var industry=RemoteIndustry.Current;
            if(industry==null || Complete || recurring || manualFreight || procurement!=null ||
                !buildingStation || preparation==null || preparation.HasCommittedConstruction || receiver!=null ||
                player.factory!=factory || AutomationActor.Planet!=home ||
                RemoteProcurement.CargoRoom(player,item,2)<=0 || !DirectFreight(industry)) return 0;
            preparation.Dispose();
            preparation=null;
            buildingStation=false;
            Status="수입 기지 자재 조달 지연 · 기존 원격 수출 기지에서 "+LayoutPlanner.ItemName(item)+" 직접 수거";
            return item;
        }

        private bool DirectFreight(RemoteIndustry industry)
        {
            if(recurring) return false;
            if(CompanionOre.Supported(item))
            {
                if(industry.Exporter(home,item)==null || !OreExpedition.CanImport(factory,item)) return false;
                procurement=new RemoteProject(item,goal,Math.Max(goal,outletQuantity),sources,Vector3.zero,0,true);
            }
            else
            {
                int slot;
                var source=industry.FinishedStock(home,item,out slot);
                if(source==null) return false;
                procurement=new RemoteProject(source,item,goal,sources);
            }
            manualFreight=true;
            Status="수입 기지 공간·자재 부족 · 기존 수출 기지에서 직접 운송";
            return true;
        }

        internal static bool SurveyGasReceiver(int item,bool oreHub,bool attached,bool ordered)
        {
            return (item==1120 || item==1121) && oreHub && !attached && !ordered;
        }

        private bool GasOutletBlocked(StationComponent hub)
        {
            // A free storage slot on the ore tower can face nine unusable
            // sockets. Survey before configuring the slot or moving cargo.
            if (!SurveyGasReceiver(item,FreightNetwork.StandingDemand(hub,1004) ||
                FreightNetwork.StandingDemand(hub,1003),FreightNetwork.HasOutlet(hub,item),
                hub.storage.Any(v=>v.itemId==item && (v.count!=0 || v.localOrder!=0 || v.remoteOrder!=0 ||
                    v.localLogic!=ELogisticStorage.None || v.remoteLogic!=ELogisticStorage.None)))) return false;
            var map=new SurfaceSupply(home,history);
            var belt=LDB.items.Select(2001);
            return belt!=null && history.ItemUnlocked(belt.ID) &&
                map.PlanOutlet(hub,belt,player.position,inlet,player.mecha.buildArea-2,true)==null;
        }

        private void PrepareReceiver()
        {
            if (factory.transport == null || factory.transport.stationPool == null) return;
            if(receiverSurvey!=null)
            {
                if(receiverGround.Matches(factory)) { SurveyReceiver(); return; }
                CloseSurvey();
            }
            int owned;
            var industry=RemoteIndustry.Current;
            if (industry!=null) owned=industry.Receiver(home,item,recurring);
            else ownedHubs.TryGetValue(home.id, out owned);
            StationComponent[] candidates = factory.transport.stationPool.Take(factory.transport.stationCursor)
                .Where(station => station!=null && station.isStellar && !station.isCollector && !station.isVeinCollector &&
                    StationFeed.Live(factory,station,station.id,station.gid,station.entityId) && !StationFeed.HasActive(station,item) &&
                    (industry==null || !industry.LocalRoutes.Reserved(station)) &&
                    (industry==null || industry.Owns(home,station))).ToArray();
            if (newScienceReceiver) candidates=new StationComponent[0];
            if (recurring && CurrentSupplier() == null)
            {
                foreach (var station in candidates.Where(s => s.idleShipCount + s.workShipCount > 0 && FreightNetwork.StandingDemand(s, item))
                    .OrderBy(s => (factory.entityPool[s.entityId].pos - player.position).sqrMagnitude))
                    if (ResumePort(station)) return;
            }
            receiver = candidates.Where(station => (!recurring || !FreightNetwork.HasOutlet(station, item) ||
                    industry!=null && industry.Scaling && station.gid==owned && SecondOrePort(station,item)) &&
                    station.storage.Any(store => store.itemId == item && store.remoteLogic == ELogisticStorage.Demand &&
                        (!recurring || store.localLogic != ELogisticStorage.Supply)) &&
                    (station.idleShipCount + station.workShipCount > 0 || station.gid == owned))
                .OrderByDescending(station=>recurring && station.gid==owned)
                .ThenBy(station => (factory.entityPool[station.entityId].pos - player.position).sqrMagnitude).FirstOrDefault();
            if (receiver == null && owned != 0)
                receiver = candidates.FirstOrDefault(station => station.gid == owned && !FreightNetwork.HasOutlet(station, item) &&
                    !station.storage.Any(store => store.itemId == item && store.remoteLogic != ELogisticStorage.None) &&
                    station.storage.Any(store => store.itemId == 0 || store.itemId == item));
            if (receiver!=null && recurring && (item==1120 || item==1121) && industry!=null && industry.Scaling &&
                receiver.gid==owned && AutomationActor.IsCompanion && CurrentSupplier()!=null && GasOutletBlocked(receiver))
            {
                // Prefer another owned receiver. A null result goes through
                // the normal station, ship, ground and power purchase below.
                int blocked=receiver.gid;
                receiver=candidates.FirstOrDefault(h=>h.gid!=blocked && !FreightNetwork.HasOutlet(h,item) &&
                    !h.storage.Any(v=>v.itemId==item) && h.storage.Any(v=>v.itemId==0) && !GasOutletBlocked(h));
                owned=receiver==null ? 0 : receiver.gid;
                Debug.Log("DSP Layout Planner site search: gas receiver tick="+GameMain.gameTick+
                    " item="+item+" blocked="+blocked+" alternative="+owned);
            }
            if (receiver != null)
            {
                // A one-off pickup may borrow actual cargo without changing a factory's standing order.
                managed = receiver.gid == owned && !FreightNetwork.StandingDemand(receiver, item);
                return;
            }
            // A save can land between drone completion, slot setup and paying the first ship.
            // Recommission an unused powered terminal without borrowing another factory's cargo.
            if (recurring && industry==null)
            {
                receiver = candidates.Where(s => s.idleShipCount + s.workShipCount == 0 && s.pcId > 0 &&
                    factory.powerSystem.consumerPool[s.pcId].networkId > 0 && s.slots.All(p => p.beltId == 0) &&
                    s.storage.All(v => v.count == 0 && v.localOrder == 0 && v.remoteOrder == 0 &&
                        (v.itemId == 0 || v.itemId == item && v.remoteLogic == ELogisticStorage.Demand && v.localLogic == ELogisticStorage.None)))
                    .OrderBy(s => (factory.entityPool[s.entityId].pos - player.position).sqrMagnitude).FirstOrDefault();
                if (receiver != null)
                {
                    managed = true;
                    ownedHubs[home.id] = receiver.gid;
                    return;
                }
            }
            ItemProto proto = LDB.items.Select(StationItem);
            if (proto == null || !history.ItemUnlocked(StationItem))
                throw new InvalidOperationException("항성 간 물류 기지의 일반 연구가 끝나지 않았습니다.");
            if(industry!=null && industry.NoReceiverSpace(home))
            {
                if(DirectFreight(industry)) return;
                throw new ProductionSiteUnavailable("수입 기지 부지와 전력 조건이 바뀌면 확장을 재개합니다.");
            }
            if(industry!=null && !recurring && (RemoteSmelter.Ore(item)>0 || RemoteAssembly.Primary(item)>0) &&
                (industry.Deferred(item) || !industry.CanSparePort(home,true)) && DirectFreight(industry)) return;
            // Procure the complete second receiver before reserving its site.
            // Re-survey after the worker returns with both paid items.
            if (recurring && industry!=null && industry.Scaling && industry.HasDock(home) &&
                AutomationActor.IsCompanion && (player.package.GetItemCount(StationItem)<1 ||
                player.package.GetItemCount(ShipItem)<1))
            {
                preparation=new AutoBuilder(new Dictionary<int,int>{{StationItem,1},{ShipItem,1}},
                    "수입 기지와 첫 수송선 준비",FactoryStock.In(factory)) {
                    ExpeditionEquipment=true, Phase=industry.Campaign, CommissioningPower=true };
                return;
            }
            receiverGround=new SurfaceGround.SiteState(factory);
            receiverSurvey=StationPlacement.Survey(player,proto,p=>receiverSite=p,true,null,0,
                AutomationActor.IsCompanion && industry!=null && industry.Scaling && !industry.HasDock(home)
                    ? PlanetaryFreight.BlockWorks.HubRoom(home,player.mecha.buildArea-2) : null).GetEnumerator();
            SurveyReceiver();
        }

        private void CloseSurvey()
        {
            if(receiverSurvey!=null) receiverSurvey.Dispose();
            receiverSurvey=null;
            receiverSite=null;
        }

        private void SurveyReceiver()
        {
            long allowance=SearchBudget.Ticks(2);
            if(allowance<=0) return;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            int steps=0;
            while(receiverSurvey.MoveNext())
            {
                if(++steps<96 && System.Diagnostics.Stopwatch.GetTimestamp()-began<allowance) continue;
                Status="수입 기지 부지 조사 중 · 후보 "+receiverSurvey.Current+"곳 · 접근로와 전력 확인";
                return;
            }
            var placement=receiverSite;
            CloseSurvey();
            var proto=LDB.items.Select(StationItem);
            preparation = new AutoBuilder(placement.Parts, placement.Stand, proto.name + " 자동 건설", sources, placement.MinimumPower) { ImportHub=true };
            // The first port and vessel have already been procured by the
            // expedition. Pay the local pad's small power and belt bill directly.
            var owner=RemoteIndustry.Current;
            if (owner!=null && owner.Scaling && player.package.GetItemCount(StationItem)>0 &&
                (CompanionOre.Supported(item) || recurring && (item==1120 || item==1121) &&
                 owner.HasDock(home) && player.package.GetItemCount(ShipItem)>0))
            {
                preparation.Phase=owner.Campaign;
                preparation.CommissioningPower=true;
            }
            buildingStation = true;
        }

        private bool ResumePort(StationComponent station)
        {
            var traffic = factory.cargoTraffic;
            for (int port = 0; port < station.slots.Length; port++)
            {
                var connection = station.slots[port];
                int index = connection.storageIdx - 1;
                if (connection.dir != IODir.Output || index < 0 || index >= station.storage.Length) continue;
                var store = station.storage[index];
                if (store.itemId != item || store.remoteLogic != ELogisticStorage.Demand || store.localLogic == ELogisticStorage.Supply) continue;
                int belt = connection.beltId;
                for (int n = 0; belt > 0 && belt < traffic.beltCursor && n < traffic.beltCursor; n++)
                {
                    var segment = traffic.beltPool[belt];
                    if (segment.id != belt || segment.entityId <= 0) break;
                    if (segment.outputId == 0)
                    {
                        receiver = station;
                        slot = index;
                        recurringPort = port;
                        recurringBelt = connection.beltId;
                        recurringEnd = segment.entityId;
                        directAttempted = configured = true;
                        return true;
                    }
                    belt = segment.outputId;
                }
            }
            return false;
        }

        // One slow collector may take hours to fill a ten-vessel buffer.
        // Size the initial D2 demand for two loads. The standing belt
        // keeps its full shipload reserve and every actual outbound order.
        internal static int StarterBuffer(int item,int normal,int cargo,bool growing)
        {
            return growing && item==1121 && cargo>0 && normal>2L*cargo ? 2*cargo : normal;
        }

        private void ConfigureReceiver()
        {
            var local=RemoteIndustry.Current;
            if (local!=null && (local.LocalRoutes.Reserved(receiver) ||
                !recurring && local.LocalRoutes.Committed(item))) throw DetachReceiver();
            slot = Array.FindIndex(receiver.storage, entry => entry.itemId == item && entry.remoteLogic == ELogisticStorage.Demand);
            // Retrying a belt quote must not cancel the working ore service
            // or reconfigure its storage while another cargo is in flight.
            var owner=RemoteIndustry.Current;
            priorOrder=recurring && managed && slot>=0 && CompanionOre.Supported(item) &&
                owner!=null && owner.Scaling && owner.Owns(home,receiver) &&
                receiver.storage[slot].localLogic==ELogisticStorage.None && receiver.storage[slot].max>0;
            if (managed && !priorOrder)
            {
                if (slot < 0)
                    slot = Array.FindIndex(receiver.storage, entry => entry.itemId == item && entry.remoteLogic == ELogisticStorage.None);
                if (slot < 0)
                    slot = Array.FindIndex(receiver.storage, entry => entry.itemId == 0);
                if (slot < 0)
                    throw DetachReceiver();
                PrefabDesc desc = LDB.items.Select(factory.entityPool[receiver.entityId].protoId).prefabDesc;
                int load = !directAttempted && outletQuantity > 0 ? (int)Math.Min(goal, outletQuantity) : goal;
                bool sharesSettings = receiver.storage.Any(s => s.itemId != item && s.itemId > 0 && s.remoteLogic != ELogisticStorage.None);
                if (!sharesSettings)
                {
                    double systemRadius = home.star.planets.Max(planet => planet.orbitRadius +
                        (planet.orbitAroundPlanet == null ? 0 : planet.orbitAroundPlanet.orbitRadius)) * 40000;
                    receiver.tripRangeShips = Math.Max(10000, systemRadius * 2.25);
                    receiver.includeOrbitCollector = true;
                    receiver.warperNecessary = false;
                    if(receiver.warperCount<2)
                        receiver.warpEnableDist = Math.Max(receiver.warpEnableDist, receiver.tripRangeShips);
                    receiver.deliveryShips = recurring ? 100 : DispatchPercent;
                }
                int stock = LogisticsSimulation.DemandCapacity(load, desc.stationMaxItemCount + history.remoteStationExtraStorage,
                    history.logisticShipCarries, receiver.deliveryShips);
                if (recurring) stock = LogisticsSimulation.RecurringBuffer(desc.stationMaxItemCount + history.remoteStationExtraStorage,
                    history.logisticShipCarries, receiver.idleShipCount + receiver.workShipCount);
                stock=StarterBuffer(item,stock,history.logisticShipCarries,recurring && owner!=null && owner.Scaling &&
                    owner.OreDock(home,1004) && owner.Owns(home,receiver));
                temporaryLimit=!recurring && receiver.storage[slot].itemId==0 ? stock : 0;
                // A freshly allocated one-off has no recurring discharge.
                // Initialize the sentinel here too when reconstituting an order.
                if (temporaryLimit>0 && recurringBelt==0 && recurringEnd==0 && pendingFeed==null &&
                    !receiver.slots.Any(p=>p.storageIdx==slot+1)) recurringPort=-1;
                factory.transport.SetStationStorage(receiver.id, slot, item, stock, recurring ? ELogisticStorage.None : ELogisticStorage.Supply, ELogisticStorage.Demand, player);
            }
            if (slot < 0 || receiver.storage[slot].max <= 0)
                throw DetachReceiver();
            PinReceiver();
            configured = true;
        }

        private void VerifyStation()
        {
            if (RemoteIndustry.Current!=null && RemoteIndustry.Current.LocalRoutes.Reserved(receiver)) throw DetachReceiver();
            if (!SameReceiver()) throw DetachReceiver();
        }

        private bool MoveToReceiver()
        {
            Vector3 position = factory.entityPool[receiver.entityId].pos;
            float reach = player.mecha.buildArea - 2;
            float distance = Math.Min(22f, reach);
            if ((position - player.position).sqrMagnitude <= distance * distance)
                return true;
            ItemProto proto = LDB.items.Select(factory.entityPool[receiver.entityId].protoId);
            if (proto == null) throw new InvalidOperationException("수신 물류 기지의 설비 정보가 변경됐습니다.");
            walk = SurfaceWalk.BeginApproach(player, position, StationPlacement.ApproachDistance(proto.prefabDesc), distance);
            Status = "물류 기지의 화물을 받으러 이동 중";
            return false;
        }

        private int CargoRoom()
        {
            return RemoteProcurement.CargoRoom(player, item);
        }

        private void TakeCargo(int desired)
        {
            VerifyStation();
            int count=Math.Min(desired,CargoRoom());
            if (count<=0) throw new ProductionSiteUnavailable("수입 화물 인벤토리 공간 확보 대기");
            if (RemoteOreStation.TakeAvailable(receiver,player,item,count,slot)>0)
            {
                if (player.package.GetItemCount(item) - initial >= goal)
                    StopNewOrders();
                progressDeadline = 0;
            }
        }

        internal static bool KeepOreDemand(StationStore slot,int item,bool owned,bool recurring,int ships)
        {
            return owned && recurring && ships>0 && (item==1003 || item==1004) &&
                slot.itemId==item && slot.max>0 && slot.keepMode==0 &&
                slot.remoteLogic==ELogisticStorage.Demand && slot.localLogic==ELogisticStorage.None;
        }

        private void StopNewOrders()
        {
            if (RemoteIndustry.Current!=null && RemoteIndustry.Current.LocalRoutes.Reserved(receiver)) return;
            if (priorOrder || !managed || !configured || !SameReceiver() || slot < 0 || slot >= receiver.storage.Length || receiver.storage[slot].itemId != item ||
                receiver.storage[slot].remoteLogic != ELogisticStorage.Demand || FreightNetwork.StandingDemand(receiver, item))
                return;
            StationStore store = receiver.storage[slot];
            // An automatic sphere order has a continuing demand for both
            // ores after the first shipment. Keep only its own dedicated
            // terminals supplied, bounded by a round-trip working buffer.
            var industry=RemoteIndustry.Current;
            // A new receiver with its first paid vessel can already have
            // inbound orders while the filtered output is being purchased.
            if (KeepOreDemand(store,item,industry!=null && industry.Scaling && industry.Owns(home,receiver),
                recurring,receiver.idleShipCount+receiver.workShipCount)) return;
            if (industry!=null && !recurring && CompanionOre.Supported(item) && industry.Owns(home,receiver) &&
                (player.package.GetItemCount(item)-initial>=goal || staffedOpeningDock))
            {
                var desc=LDB.items.Select(StationItem).prefabDesc;
                int buffer=LogisticsSimulation.RecurringBuffer(desc.stationMaxItemCount+history.remoteStationExtraStorage,
                    history.logisticShipCarries,receiver.idleShipCount+receiver.workShipCount);
                receiver.deliveryShips=100;
                factory.transport.SetStationStorage(receiver.id,slot,item,buffer,ELogisticStorage.None,ELogisticStorage.Demand,player);
                RecordClosedOrder();
                FactoryStock.Changed(factory);
                return;
            }
            if(industry!=null && industry.Owns(home,receiver) && EmptyTemporarySlot(store))
            {
                factory.transport.SetStationStorage(receiver.id,slot,0,0,ELogisticStorage.None,ELogisticStorage.None,player);
                FactoryStock.Changed(factory);
            }
            else factory.transport.SetStationStorage(receiver.id, slot, item, store.max, store.localLogic, ELogisticStorage.None, player);
            RecordClosedOrder();
        }

        // TakeCargo can close a temporary order one tick before TickHome
        // observes the paid goal. Keep the exact new quote across that tick.
        private void RecordClosedOrder()
        {
            configured=false;
            if(StationFeed.Live(factory,receiver,receiverId,receiverGid,receiverEntity) &&
                receiver.storage==receiverStores && slot==quoteIndex && slot>=0 && slot<receiverStores.Length)
                quotedStore=receiverStores[slot];
        }

        private bool EmptyTemporarySlot(StationStore store)
        {
            return temporaryLimit>0 && temporaryLimit==store.max && store.localLogic==ELogisticStorage.Supply &&
                store.remoteLogic==ELogisticStorage.Demand && store.count==0 && store.inc==0 && store.keepMode==0 &&
                store.localOrder==0 && store.remoteOrder==0 && receiver.slots!=null &&
                !receiver.slots.Any(p=>p.storageIdx==slot+1) && !StationFeed.HasActive(receiver,item);
        }

        private double RouteDistance(PlanetData supplier)
        {
            AstroData[] astros = home.galaxy.astrosData;
            return (supplier.uPosition - home.uPosition).magnitude + astros[home.id].uRadius + astros[supplier.id].uRadius;
        }

        private void TrackShipment(long tick, PlanetData supplier, int delivered, StationStore store)
        {
            long energy = supplier == null ? 0 : receiver.CalcTripEnergyCost(RouteDistance(supplier),
                history.logisticShipSailSpeedModified, history.logisticShipWarpDrive);
            bool loading = false;
            if (tick >= nextSupplySample && supplier != null && supplier.factory != null)
            {
                nextSupplySample = tick + 300;
                var transport = supplier.factory.transport;
                long available = 0;
                for (int id = 1; transport != null && id < transport.stationCursor; id++)
                {
                    var station = transport.stationPool[id];
                    if (station == null || station.id != id || station.storage == null) continue;
                    foreach (var stock in station.storage)
                        if (stock.itemId == item && stock.remoteLogic == ELogisticStorage.Supply)
                            available += Math.Max(0, stock.remoteSupplyCount);
                }
                long load = LogisticsSimulation.LoadMinimum(history.logisticShipCarries, receiver.deliveryShips);
                long supply = Math.Min(load, available), charge = Math.Min(energy, receiver.energy);
                loading = supply > previousSupply || charge > previousCharge;
                previousSupply = supply;
                previousCharge = charge;
            }
            if (progressDeadline == 0 || loading || store.count != progressStock || store.remoteOrder != progressOrder || receiver.workShipCount != progressShips)
            {
                double travel=supplier==null ? 900 : FreightNetwork.FlightSeconds(home,supplier,receiver,item,history);
                progressDeadline = tick + (long)(Math.Max(1200, travel * 3 + 300) * 60);
                progressStock = store.count;
                progressOrder = store.remoteOrder;
                progressShips = receiver.workShipCount;
            }
            if (tick >= progressDeadline)
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) + " 물류선 도착이 멈췄습니다. 공급량과 기지 충전을 확인하세요.");
            if (managed && energy > receiver.energyMax)
                throw new ProductionSiteUnavailable("이 항로에는 현재 물류 기지의 최대 충전량보다 많은 에너지가 필요합니다.");
            Status = string.Format("{0} 수거 {1:N0}/{2:N0} · 운송 중 {3:N0} · 남은 주문 {4:N0}\n물류선 {5:N0}대 · 기지 에너지 {6:N0} MJ",
                LayoutPlanner.ItemName(item), Math.Max(0, delivered), goal, Math.Max(0, store.remoteOrder),
                LogisticsSimulation.Backlog(goal, delivered, store.count, store.remoteOrder), receiver.workShipCount,
                receiver.energy / 1000000.0);
        }

        public void Dispose()
        {
            CloseSurvey();
            if (walk != null)
                walk.Dispose();
            if (pendingFeed != null)
                pendingFeed.ClearOutput(player);
            if (receiver!=null && GameMain.data==game && AutomationActor.Planet==home && SameReceiver())
                StopNewOrders();
            if (preparation != null)
                preparation.Dispose();
            if (procurement != null)
                procurement.Dispose();
            if (gasTrip != null)
                gasTrip.Dispose();
            if (solidTrip != null)
                solidTrip.Dispose();
        }

        internal static int ShipsNeeded(double q,double seconds,int cargo,double uptime)
        {
            if(!(q>0 && seconds>0 && cargo>0 && uptime>0 && uptime<=1) || double.IsInfinity(q+seconds)) return 0;
            return checked((int)Math.Ceiling(q*seconds/(60d*cargo*uptime)));
        }
        // Total target on this tower. A pending payment freezes further growth.
        internal static int NextShips(int need,int idle,int work,int reserved,int slots)
        {
            int have=idle+work, cap=Math.Max(0,Math.Min(10,slots));
            int target=reserved>0?have+reserved:have<1?1:have<2?2:have<4?4:need;
            return Math.Min(cap,Math.Max(have,Math.Min(need,target)));
        }
        internal sealed class BeltBid
        {
            internal readonly int Item;
            internal readonly double Rate,Cost;
            internal readonly bool Valid;
            internal BeltBid(int item,double rate,double cost,bool unlocked,bool stocked,bool placeable)
            {Item=item; Rate=rate; Cost=cost; Valid=unlocked&&stocked&&placeable;}
        }
        internal static int OutletBelt(double rate,IEnumerable<BeltBid> bids)
        {
            return bids.Where(b=>b.Valid && b.Rate>=rate && b.Cost>=0 && !double.IsInfinity(b.Cost))
                .OrderBy(b=>b.Cost).ThenBy(b=>b.Item).Select(b=>b.Item).FirstOrDefault();
        }

        // Only a parts quote can be dropped. Never cancel a placement, port,
        // vessel registration or a shipment already moving between planets.
        internal static bool UnissuedSocket(bool extra,bool existing,bool attempted,bool planned,int port)
        {
            return extra && existing && !attempted && !planned && port<0;
        }

        internal bool OptionalParts
        {
            get { return (newScienceReceiver || fleetTarget>0 ||
                UnissuedSocket(optionalSocket,priorOrder,directAttempted,outletPlan!=null,recurringPort)) &&
                recurring && !buildingStation &&
                preparation!=null && !preparation.HasCommittedConstruction && !preparation.CarryingLabCargo &&
                procurement==null && gasTrip==null && solidTrip==null && pendingFeed==null &&
                pendingOutlet==null && walk==null && !Travelling && !player.sailing && player.factory==factory &&
                AutomationActor.Planet==home && AutomationActor.Current==player && AutomationActor.IsCompanion; }
        }

        internal bool CanStudyAtHome
        {
            get {
                var rack=procurement as BatteryCharge;
                var nested=procurement as RemoteProject;
                return !player.sailing && player.factory==factory && AutomationActor.Planet==home && gasTrip==null &&
                    solidTrip==null && (procurement==null || rack!=null && rack.CanStudyAtHome || nested!=null && nested.CanStudyAtHome) &&
                    (preparation==null || !preparation.NeedsOwnStudy && (RemoteIndustry.Current==null ||
                    !RemoteIndustry.Current.Scaling || preparation.CanPauseForDelivery && !preparation.HasCommittedConstruction)) &&
                !research.Any(t=>!history.TechUnlocked(t.ID));
            }
        }
    }
}
