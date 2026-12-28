using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Native paid prebuilds survive a save even when there is no F7 ledger.
    // Only the game's drones build them. Seeing one does not confer ownership.
    internal sealed class ExistingConstruction : IAutomaticConstruction
    {
        private readonly Player player;
        private readonly PlanetFactory factory;
        private readonly List<PrebuildData> pending;
        private PrebuildData target;
        private SurfaceWalk walk;
        private long waitUntil;
        private float approachRange;
        public bool Complete { get; private set; }
        public string Status { get; private set; }

        private ExistingConstruction(Player player, List<PrebuildData> pending)
        {
            this.player = player; factory = player.factory; this.pending = pending;
            Status = "기존 건설 예정지에 드론 파견 준비 중";
        }

        internal static ExistingConstruction Find(Player player)
        {
            var factory = player.factory;
            if (factory == null) return null;
            var pending = new List<PrebuildData>();
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                var pre = factory.prebuildPool[id];
                if (pre.id == id && pre.protoId > 0 && !pre.isDestroyed && pre.ruinId == 0 && pre.itemRequired == 0) pending.Add(pre);
            }
            return pending.Count == 0 ? null : new ExistingConstruction(player, pending);
        }

        private bool StillPending(PrebuildData saved)
        {
            if (saved.id <= 0 || saved.id >= factory.prebuildCursor) return false;
            var live = factory.prebuildPool[saved.id];
            var proto = LDB.items.Select(saved.protoId);
            return live.id == saved.id && live.protoId == saved.protoId && live.pos.Equals(saved.pos) &&
                (live.rot.Equals(saved.rot) || proto!=null && proto.prefabDesc!=null && proto.prefabDesc.isBelt) &&
                !live.isDestroyed && live.ruinId == 0 && live.itemRequired == 0;
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused) return;
            if (AutomationActor.Current != player || player.factory != factory) throw new InvalidOperationException("건설 예정지가 있는 행성이 바뀌었습니다.");
            if (!StillPending(target))
            {
                Dispose();
                pending.RemoveAll(p => !StillPending(p));
                if (pending.Count == 0) { Complete = true; return; }
                target = pending.OrderBy(p => (p.pos - player.position).sqrMagnitude).First();
                pending.Remove(target);
                waitUntil = 0;
                approachRange = Math.Max(1f, player.mecha.buildArea - 1f);
                var proto = LDB.items.Select(target.protoId);
                if (proto != null && proto.prefabDesc != null)
                {
                    var part = new BuildPreview { desc = proto.prefabDesc };
                    if (ConstructionWorksite.WorkClose(part)) approachRange = Math.Min(approachRange, ConstructionWorksite.CloseRange(part));
                }
            }
            long tick = GameMain.gameTick;
            if (walk != null)
            {
                try { if (walk.Advance(tick)) return; }
                catch (ProductionSiteUnavailable)
                {
                    float reach = Math.Max(1f, player.mecha.buildArea - 1f);
                    if (approachRange < reach) approachRange = reach;
                    else target = default(PrebuildData);
                }
                Dispose();
                return;
            }
            var module = player.mecha.constructionModule;
            if (!module.droneEnabled || !module.droneConstructEnabled) { Complete = true; return; }
            if (player.currentOrder != null || player.navigation.hasTask || player.movementState != EMovementState.Walk) return;
            if ((target.pos - player.position).sqrMagnitude > approachRange * approachRange)
            {
                walk = SurfaceWalk.BeginApproach(player, target.pos, Math.Min(5f, approachRange), approachRange);
                Status = "이미 자재를 지불한 " + LayoutPlanner.ItemName(target.protoId) + " 건설 예정지로 이동 중";
                return;
            }
            if (player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.3) ReactorFuel.LoadForTravel(player);
            Status = "기존 건설 드론 작업 중 · " + LayoutPlanner.ItemName(target.protoId);
            if (waitUntil == 0)
                waitUntil = tick + (long)(60 * (30 + 2 * approachRange / Math.Max(0.1f, GameMain.history.constructionDroneSpeed)));
            if (tick >= waitUntil) target = default(PrebuildData);
        }

        public void Dispose() { if (walk != null) { walk.Dispose(); walk = null; } }
    }

    internal sealed class RecoveryReturn : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly PlanetData home;
        private readonly Vector3 landing;
        private InterplanetaryFlight flight;
        private AutoBuilder fuel;
        public string Status { get; private set; }
        public bool Complete { get; private set; }
        public bool Travelling { get { return flight != null; } }
        internal bool LocalLanding { get; private set; }

        internal RecoveryReturn(PlanetData home, Vector3 landing, bool airborne = false)
        {
            if (home == null || home.star != AutomationActor.Star || landing.sqrMagnitude < 0.5f)
                throw new InvalidOperationException("저장된 스피어 작업의 출발 항성 또는 착륙 지점을 확인할 수 없습니다.");
            this.home = home; this.landing = landing;
            if (airborne) flight = InterplanetaryFlight.ResumeAboard(home, landing);
            Status = home.displayName + " 공사 현장으로 이동 준비 중";
        }

        internal RecoveryReturn(SurfaceWalkMap.Path landing)
        {
            LocalLanding = true;
            home = AutomationActor.Planet;
            this.landing = landing.Points[0];
            flight = new InterplanetaryFlight(landing, true);
            Status = "저장된 행성 비행에서 착륙 중";
        }

        public void Tick()
        {
            if (flight != null) { flight.Tick(); Status = flight.Status; Complete = flight.Complete; return; }
            if (fuel != null)
            {
                fuel.Tick(); Status = fuel.Status;
                if (fuel.Complete) { fuel.Dispose(); fuel = null; }
                return;
            }
            var player = AutomationActor.Current;
            if (player.currentOrder != null || player.navigation.hasTask || player.movementState != EMovementState.Walk) return;
            double cruise; ItemProto item; int extra;
            if (OreExpedition.FuelPlan(player, out cruise, out item, out extra))
            {
                ReactorFuel.LoadForTravel(player);
                flight = new InterplanetaryFlight(home, landing, cruise);
            }
            else fuel = new AutoBuilder(item.ID, player.package.GetItemCount(item.ID) + extra, FactoryStock.In(player.factory));
        }

        public void Dispose()
        {
            if (flight != null) flight.Dispose();
            if (fuel != null) fuel.Dispose();
        }
    }

    internal sealed partial class ConstructionRecovery : IAutomaticConstruction, IInterplanetaryRun
    {
        private sealed class Sortie
        {
            internal SavedWork Job;
            internal int Part, Owner;
            internal Vector3 Target;
            internal long Arrival;
        }

        private sealed class World
        {
            internal readonly List<SavedWork> Jobs = new List<SavedWork>();
            // Kept in Jobs for normal save/load and ownership invalidation.
            internal readonly HashSet<SavedWork> Held = new HashSet<SavedWork>();
            internal readonly HashSet<SavedWork> ResumeBuild = new HashSet<SavedWork>();
            internal int BooksJobs,BooksDeferred,BooksPlanet;
            internal ProductionOrder Order;
            internal bool Wake, Campaign;
            internal int AutomaticStudy, TemporaryStudy;
            internal int RemoteJob, RemotePart;
            // Drones in the air. A reload forgets them, and the paid ghosts stay.
            internal readonly List<Sortie> Sorties = new List<Sortie>();
            internal long[] DroneFree = new long[0];
            internal readonly HashSet<int> CheckedPlanets = new HashSet<int>();
            internal readonly HashSet<int> OverlappingPlanets = new HashSet<int>();
            internal long NextLandingSearch;
        }
        private static readonly ConditionalWeakTable<GameData, World> worlds = new ConditionalWeakTable<GameData, World>();
        private readonly GameData game;
        private readonly PlanetFactory factory;
        private readonly Player player;
        private readonly World world;
        private SavedWork current;
        private AutoBuilder builder;
        private IAutomaticConstruction expedition;
        private BatteryCharge charging;
        private SurfaceWalk walk;
        private int salvageIndex;
        private int walkingToGhost, useFullReachForGhost;
        private bool salvage;
        private bool singleProject;
        private long salvageAfter;
        private HashSet<int> keep;
        private int resumed, removed, retained;
        private long nextTick;
        public bool Complete { get; private set; }
        public string Status { get; private set; }
        public bool Travelling { get { var run = expedition as IInterplanetaryRun; return charging != null && charging.Travelling || run != null && run.Travelling; } }

        internal ConstructionRecovery(GameData game)
        {
            this.game = game;
            player = AutomationActor.Current;
            factory = player.factory;
            world = worlds.GetOrCreateValue(game);
            Status = "저장된 미완성 공장을 확인 중";
        }

        internal static ConstructionRecovery RetireProject(GameData game, SavedWork job)
        {
            var recovery = new ConstructionRecovery(game);
            if (!recovery.world.Jobs.Contains(job) || job.Planet != recovery.factory.planet.id || job.PaidOnly) return null;
            recovery.current = job;
            recovery.singleProject = true;
            recovery.BeginSalvage();
            return recovery;
        }

        internal static byte[] Capture(GameData game, bool automatic, bool campaign)
        {
            var state = worlds.GetOrCreateValue(game);
            if (state.Wake) { automatic = true; campaign |= state.Campaign; }
            if (!automatic && state.Jobs.Count == 0) return null;
            if (state.Order != null && automatic && !campaign)
            {
                var jobs = state.Jobs.ToList();
                var terminal = state.Order.Terminal;
                bool detached = terminal != null && !jobs.Contains(terminal);
                if (detached) jobs.Add(terminal);
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write((byte)3); writer.Write((byte)1); state.Order.Write(writer);
                    writer.Write(terminal == null ? -1 : jobs.IndexOf(terminal)); writer.Write(detached);
                    writer.Write(ConstructionLedger.Write(jobs)); return FactoryGridCheckpoint.Wrap(game, stream.ToArray(), automatic);
                }
            }
            var plans = ConstructionLedger.Write(state.Jobs);
            bool study = automatic && campaign && state.AutomaticStudy > 0 && game.history.TechInQueue(state.AutomaticStudy);
            int header = study ? 10 : 2;
            var bytes = new byte[plans.Length + header];
            bytes[0] = (byte)(study ? 5 : 1);
            bytes[1] = (byte)((automatic ? 1 : 0) | (campaign ? 2 : 0));
            if (study)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(state.AutomaticStudy), 0, bytes, 2, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(state.TemporaryStudy), 0, bytes, 6, 4);
            }
            Buffer.BlockCopy(plans, 0, bytes, header, plans.Length);
            return FactoryGridCheckpoint.Wrap(game, bytes, automatic);
        }

        internal static void Loaded(GameData game, byte[] manifest)
        {
            if (FactoryGridCheckpoint.Restore(game, manifest)) return;
            worlds.Remove(game);
            CompanionConstruction.Restore(game, null);
            PlanetFactory.onFactoryBuildEntity -= OnBuilt;
            PlanetFactory.onFactoryBuildEntity += OnBuilt;
            PlanetFactory.beforeFactoryDismantleObject -= OnDismantled;
            PlanetFactory.beforeFactoryDismantleObject += OnDismantled;
            PlanetFactory.beforeFactoryKillEntity -= OnKilled;
            PlanetFactory.beforeFactoryKillEntity += OnKilled;
            PlanetFactory.onFactoryKillObject -= FogMending.BindGhost;
            PlanetFactory.onFactoryKillObject += FogMending.BindGhost;
            if (manifest == null) return;
            if (manifest.Length < 2 || manifest[0] != 1 && manifest[0] != 3 && manifest[0] != 5 || manifest[1] > 3)
                throw new InvalidDataException("지원되지 않는 F7 작업 기록입니다.");
            ProductionOrder order = null;
            int automaticStudy = 0, temporaryStudy = 0;
            List<SavedWork> jobs;
            using (var reader = new BinaryReader(new MemoryStream(manifest)))
            {
                reader.ReadByte(); reader.ReadByte();
                if (manifest[0] == 5)
                {
                    automaticStudy = reader.ReadInt32(); temporaryStudy = reader.ReadInt32();
                    if (manifest[1] != 3 || automaticStudy <= 0 || temporaryStudy < 0 || temporaryStudy == automaticStudy ||
                        LDB.techs.Select(automaticStudy) == null || temporaryStudy > 0 && LDB.techs.Select(temporaryStudy) == null)
                        throw new InvalidDataException("저장된 F7 연구 대기열을 확인할 수 없습니다.");
                }
                int terminal = -1;
                bool detached = false;
                if (manifest[0] == 3)
                {
                    if (manifest[1] != 1) throw new InvalidDataException("잘못된 단독 생산 목표 상태입니다.");
                    order = ProductionOrder.Read(reader);
                    terminal = reader.ReadInt32(); detached = reader.ReadBoolean();
                }
                jobs = ConstructionLedger.Read(reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position)));
                if (order != null)
                {
                    if (terminal < -1 || terminal >= jobs.Count || detached && (terminal < 0 || terminal != jobs.Count - 1) ||
                        terminal >= 0 && jobs[terminal].Planet != order.Planet)
                        throw new InvalidDataException("잘못된 최종 생산 라인 영수증입니다.");
                    if (order.RepairTerminal && (terminal < 0 || detached)) throw new InvalidDataException("최종 라인 복구 기록을 확인할 수 없습니다.");
                    if (terminal >= 0) order.Terminal = jobs[terminal];
                    if (detached) jobs.RemoveAt(terminal);
                }
            }
            var state = worlds.GetOrCreateValue(game);
            state.Jobs.AddRange(jobs);
            CompanionConstruction.Restore(game, jobs);
            state.Order = order;
            state.AutomaticStudy = automaticStudy;
            state.TemporaryStudy = temporaryStudy;
            state.Wake = (manifest[1] & 1) != 0;
            state.Campaign = (manifest[1] & 2) != 0;
        }

        internal static int StudyQueue(GameData game, out int temporary)
        {
            var state = worlds.GetOrCreateValue(game);
            temporary = state.TemporaryStudy;
            return state.AutomaticStudy;
        }

        internal static void StudyQueue(GameData game, int automatic, int temporary)
        {
            var state = worlds.GetOrCreateValue(game);
            state.AutomaticStudy = automatic;
            state.TemporaryStudy = temporary;
        }

        internal static void Uninstall()
        {
            PlanetFactory.onFactoryBuildEntity -= OnBuilt;
            PlanetFactory.beforeFactoryDismantleObject -= OnDismantled;
            PlanetFactory.beforeFactoryKillEntity -= OnKilled;
            PlanetFactory.onFactoryKillObject -= FogMending.BindGhost;
        }
        internal static void SaveFlights(GameData game,BlockRecord r)
        {
            World w;
            if(!worlds.TryGetValue(game,out w)) return;
            var flights=r.Add("flights");
            flights.T=w.DroneFree;
            foreach(var s in w.Sorties)
                flights.Add("arrival",s.Job.Planet,s.Owner).T=new[]{s.Arrival};
        }
        internal static void LoadFlights(GameData game,BlockRecord r)
        {
            World w;
            if(r==null || !worlds.TryGetValue(game,out w)) return;
            w.Sorties.Clear();
            w.DroneFree=r.T;
            foreach(var a in r.All("arrival"))
            {
                var j=w.Jobs.FirstOrDefault(x=>x.ByCompanion && x.Planet==a.I[0] && a.I[1]<0 && x.Owners.Contains(a.I[1]));
                if(j==null) continue;
                int i=Array.IndexOf(j.Owners,a.I[1]);
                w.Sorties.Add(new Sortie{Job=j,Part=i,Owner=a.I[1],Arrival=a.T[0],Target=j.Parts[i].lpos});
            }
        }
        internal static SavedWork BlockJob(PlanetFactory f,SavedWork plan)
        {
            World w;
            if(!worlds.TryGetValue(f.gameData,out w)) return null;
            var candidates=w.Jobs.Where(x=>x.ByCompanion && !x.Invalidated && !x.Retiring &&
                x.Planet==f.planet.id && x.Name==plan.Name && x.Parts.Length<=plan.Parts.Length &&
                !plan.Issued.Skip(x.Parts.Length).Any(v=>v) &&
                Enumerable.Range(0,x.Parts.Length).All(i=>x.Issued[i]==plan.Issued[i] &&
                    x.Parts[i].item.ID==plan.Parts[i].item.ID && x.Parts[i].lpos.Equals(plan.Parts[i].lpos) &&
                    (x.Owners[i]==plan.Owners[i] || plan.Owners[i]<0 && x.Owners[i]>0 && x.Issued[i])))
                .Take(2).ToArray();
            if(candidates.Length!=1) return null;
            var j=candidates[0];
            for(int i=0;i<j.Parts.Length;i++)
            {
                int id=j.Owners[i];
                if(j.Issued[i] && (!Matches(f,id,j.Parts[i]) ||
                    id<0 && !CompanionConstruction.Owned(f,-id))) return null;
            }
            return j;
        }

        // The ledger format is fixed. Keep the builder's purpose alongside it,
        // in job order, including jobs on planets other than the current home.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SavedWork,int[]> purposes=
            new System.Runtime.CompilerServices.ConditionalWeakTable<SavedWork,int[]>();
        internal static void Purpose(SavedWork job,int flags)
        {
            if(job!=null && job.ByCompanion) purposes.GetValue(job,k=>new[]{flags});
        }
        internal static void SavePurposes(GameData game,BlockRecord root)
        {
            World w;
            if(!worlds.TryGetValue(game,out w)) return;
            for(int i=0;i<w.Jobs.Count;i++)
            {
                int[] flags;
                var j=w.Jobs[i];
                if(!purposes.TryGetValue(j,out flags) && j.AdoptedSlots==null) continue;
                var a=flags==null ? root.Add("purpose",i,j.Planet) : root.Add("purpose",i,j.Planet,flags[0]);
                a.S=new[]{j.Name};
                if(j.AdoptedSlots!=null) a.Add("sorterSlots",j.AdoptedSlots.ToArray());
            }
        }
        internal static void LoadPurposes(GameData game,BlockRecord root)
        {
            World w;
            if(root==null || !worlds.TryGetValue(game,out w)) return;
            foreach(var a in root.All("purpose"))
                if((a.I.Length==3 || a.I.Length==2) && a.I[0]>=0 && a.I[0]<w.Jobs.Count && a.S.Length==1)
                {
                    var j=w.Jobs[a.I[0]];
                    if(j.Planet!=a.I[1] || j.Name!=a.S[0]) continue;
                    if(a.I.Length==3) Purpose(j,a.I[2]);
                    var slots=a.Get("sorterSlots");
                    if(slots!=null && j.ByCompanion && j.Parts!=null)
                        j.AdoptedSlots=new HashSet<int>(slots.I.Where(i=>i>=0 && i<j.Parts.Length &&
                            j.Parts[i]!=null && j.Parts[i].desc!=null && j.Parts[i].desc.isInserter));
                }
        }
        private readonly HashSet<SavedWork> deferred=new HashSet<SavedWork>();
        private void Defer(BlockRecord record)
        {
            if(record==null || record.Bytes.Length==0) return;
            try
            {
                var plan=ConstructionLedger.Read(record.Bytes).Single();
                if(plan.Planet!=factory.planet.id || !plan.Issued.Any(v=>v)) return;
                var claim=BlockJob(factory,plan) ?? EditedBlock(factory,plan);
                if(claim!=null) deferred.Add(claim);
            }
            catch(Exception ex) { BlockRecord.Drop("deferred job "+ex.Message); }
        }
        internal static string BookJobs(GameData game,int planet)
        {
            World state;
            if(game==null || !worlds.TryGetValue(game,out state)) return " jobs=0 jobsDeferred=0";
            return state.BooksPlanet==planet ? " jobs="+state.BooksJobs+" jobsDeferred="+state.BooksDeferred :
                " jobs="+state.Jobs.Count(j=>j.Planet==planet)+" jobsDeferred=0";
        }
        internal static ConstructionRecovery ForCompanion(GameData game,int planet,BlockRecord pending)
        {
            if(!PendingAt(game,planet)) return null;
            var r=new ConstructionRecovery(game);
            if(pending!=null && pending.I.Length>0 && pending.I[0]==planet)
            {
                var blocks=pending.Get("blocks");
                var work=blocks==null ? null : blocks.Get("work");
                var bench=pending.Get("bench");
                var imports=blocks==null ? null : blocks.Get("imports");
                var orbit=imports==null ? null : imports.Get("orbit");
                var charge=orbit==null ? null : orbit.Get("charge");
                if(work!=null) r.Defer(work.Get("job"));
                if(EnemyGround.Active && blocks!=null)
                    foreach(var held in blocks.All("fogJob"))
                        if(held.Get("work")!=null) r.Defer(held.Get("work").Get("job"));
                if(EnemyGround.Active && blocks!=null) foreach(var tower in blocks.All("fallenTower"))
                {
                    foreach(var line in tower.All("line"))
                    {
                        var layout=line.Get("layout");
                        var pause=layout==null ? null : layout.Get("pausedRepair");
                        if(pause!=null && pause.Get("work")!=null) r.Defer(pause.Get("work").Get("job"));
                    }
                    if(tower.Get("paid")==null || tower.I.Length<2 || tower.I[1]<=0 || tower.D.Length!=3) continue;
                    foreach(var job in r.world.Jobs)
                        if(job.Planet==planet && job.ByCompanion && job.PaidOnly && job.Name==FogMending.Receipt &&
                            job.Owners.Length==1 && job.Owners[0]==-tower.I[1] && job.Parts[0].item.ID==tower.I[0] &&
                            (job.Parts[0].lpos-tower.Point()).sqrMagnitude<.01f) r.deferred.Add(job);
                }
                if(blocks!=null) foreach(var line in blocks.All("line"))
                {
                    var layout=line.Get("layout");
                    var pause=layout==null ? null : layout.Get("pausedRepair");
                    if(pause!=null && pause.Get("work")!=null) r.Defer(pause.Get("work").Get("job"));
                }
                if(bench!=null) r.Defer(bench.Get("job"));
                if(charge!=null)
                {
                    r.Defer(charge.Get("builder"));
                    foreach(var rack in charge.Children.Where(c=>c.Key=="live" || c.Key=="prior")) r.Defer(rack.Get("plan"));
                }
            }
            int count=r.world.Jobs.Count(j=>j.Planet==planet && !j.OverlapsBuiltEntity &&
                j.RetryCharge<=GameMain.gameTick && !r.world.Held.Contains(j) && !r.deferred.Contains(j));
            r.world.BooksJobs=count; r.world.BooksDeferred=r.deferred.Count; r.world.BooksPlanet=planet;
            Debug.Log("DSP Layout Planner site search: recovery jobs="+count+" deferred="+r.deferred.Count);
            return count>0 ? r : null;
        }

        internal static bool PendingAt(GameData game, int planet)
        {
            World state;
            return game != null && worlds.TryGetValue(game, out state) &&
                state.Jobs.Any(j => j.Planet == planet && !j.OverlapsBuiltEntity && j.RetryCharge<=GameMain.gameTick && !state.Held.Contains(j));
        }

        // A row that draws on a finite lot is not resumed after a restart. Its
        // machines stay on hold half-built, and until then they produce nothing.
        internal static bool Unfinished(PlanetFactory f, int entity)
        {
            World state;
            return f != null && f.gameData != null && entity > 0 && worlds.TryGetValue(f.gameData, out state) &&
                state.Jobs.Any(j => j.Planet == f.planet.id && !j.Issued.All(v => v) && Array.IndexOf(j.Owners, entity) >= 0);
        }

        // Receiver registration follows the native construction receipt.
        // Match the paid part itself during that short interval.
        internal static bool CompanionStation(PlanetFactory f,int owner)
        {
            World state;
            if(f==null || f.gameData==null || owner==0 || !worlds.TryGetValue(f.gameData,out state)) return false;
            foreach(var job in state.Jobs)
            {
                if(!job.ByCompanion || job.Invalidated || job.Planet!=f.planet.id) continue;
                for(int i=0;i<job.Parts.Length;i++)
                    if(job.Issued[i] && job.Owners[i]==owner && job.Parts[i].desc.isStation &&
                        Matches(f,owner,job.Parts[i]) && (owner>0 || CompanionConstruction.Owned(f,-owner))) return true;
            }
            return false;
        }

        internal static void ReserveUnfinished(PlanetFactory f,Dictionary<int,int> due)
        {
            World state;
            if(f==null || f.gameData==null || !worlds.TryGetValue(f.gameData,out state)) return;
            foreach(var j in state.Jobs)
            {
                if(!j.ByCompanion || j.Retiring || j.Invalidated || j.Parts==null || j.Issued==null ||
                    j.Issued.Length!=j.Parts.Length || !j.Issued.Any(v=>v)) continue;
                for(int i=0;i<j.Parts.Length;i++)
                    if(!j.Issued[i] && j.Parts[i]!=null && j.Parts[i].item!=null)
                    {
                        int id=j.Parts[i].item.ID,n;
                        due.TryGetValue(id,out n);
                        due[id]=n+1;
                    }
            }
        }

        internal static int PendingLaunchers(PlanetFactory f,int type)
        {
            World state;
            if (f==null || f.gameData==null || !worlds.TryGetValue(f.gameData,out state)) return 0;
            var paid=new HashSet<int>();
            foreach (var job in state.Jobs.Where(j=>j.Planet==f.planet.id && j.ByCompanion && !j.Retiring))
                for (int i=0;i<job.Parts.Length;i++)
                    if (job.Issued[i] && job.Owners[i]<0 && job.Parts[i].item.ID==type &&
                        Matches(f,job.Owners[i],job.Parts[i]) && CompanionConstruction.Owned(f,-job.Owners[i]))
                        paid.Add(job.Owners[i]);
            return paid.Count;
        }

        internal static ConstructionRecovery ResumeDeferred(GameData game)
        {
            World state;
            var actor=AutomationActor.Current;
            if(game==null || game!=GameMain.data || !AutomationActor.IsCompanion || actor==null ||
                actor.factory==null || actor.factory.planet==null || !worlds.TryGetValue(game,out state) || state.Held.Count==0) return null;
            bool tool=NativeConstruction.RecoveryTool(actor,actor.factory)!=null;
            if(!tool && state.ResumeBuild.Count==0) return null;
            var project=state.Held.FirstOrDefault(j=>j.Planet==actor.factory.planet.id &&
                !j.OverlapsBuiltEntity && j.RetryCharge<=GameMain.gameTick && (tool || state.ResumeBuild.Contains(j)) &&
                state.Jobs.Contains(j));
            if(project==null) return null;
            state.Held.Remove(project);
            var task=new ConstructionRecovery(game){current=project,singleProject=true};
            if(!state.ResumeBuild.Remove(project)) task.BeginSalvage();
            return task;
        }

        internal static void CancelGrid(GameData game)
        {
            if (game != null) FactoryGridCheckpoint.Cancel(game, worlds.GetOrCreateValue(game).Jobs);
        }

        internal static ProductionOrder GetOrder(GameData game)
        {
            World state;
            return game != null && worlds.TryGetValue(game, out state) ? state.Order : null;
        }

        internal static void SetOrder(GameData game, ProductionOrder order)
        {
            if (game != null) worlds.GetOrCreateValue(game).Order = order;
        }

        internal static ConstructionRecovery RepairFinal(GameData game, ProductionOrder order)
        {
            var state = worlds.GetOrCreateValue(game);
            if (!order.RepairTerminal) order.Terminal.Resume = true;
            order.RepairTerminal = true;
            if (!state.Jobs.Contains(order.Terminal)) state.Jobs.Add(order.Terminal);
            return new ConstructionRecovery(game);
        }

        internal static PlanetData NextWorkPlanet(GameData game, PlanetData fallback, out Vector3 landing)
        {
            World state;
            landing = Vector3.zero;
            if (fallback == null || !worlds.TryGetValue(game, out state)) return fallback;
            var here = AutomationActor.ForGame(game).uPosition;
            var next = state.Jobs.Select(j => new { Job = j, Body = game.galaxy.PlanetById(j.Planet) })
                .Where(p => p.Body != null && p.Body.star == fallback.star && p.Body.type != EPlanetType.Gas && p.Job.Stand.sqrMagnitude > 0.5f)
                .OrderBy(p => (p.Body.uPosition - here).sqrMagnitude).FirstOrDefault();
            if (next == null) return fallback;
            landing = next.Job.Stand.normalized;
            return next.Body;
        }

        internal static RecoveryReturn WakeLocalFlight(GameData game, PlanetData home, Vector3 homeLanding)
        {
            World state;
            var body = AutomationActor.Planet;
            var player = AutomationActor.ForGame(game);
            if (body == null || !body.factoryLoaded || body.type == EPlanetType.Gas || player.movementState != EMovementState.Fly ||
                player.mecha.thrusterLevel < 1 || player.warping || !worlds.TryGetValue(game, out state) || !state.Wake ||
                game.guideRunning || player.currentOrder != null || player.navigation.hasTask || player.inhandItemId != 0 ||
                player.controller.actionBuild.active || GameMain.gameTick < state.NextLandingSearch) return null;
            Vector3 destination;
            if (state.Campaign && NextWorkPlanet(game, home, out destination) != body) return null;
            if (!state.Campaign && state.Order == null && !PendingAt(game, body.id)) return null;
            var path = SurfaceGround.LandingFromHover(player, homeLanding);
            state.NextLandingSearch = GameMain.gameTick + 180;
            // The existing wake record is consumed only after landing. A second save
            // during descent must still resume the original factory or campaign.
            return path == null ? null : new RecoveryReturn(path);
        }

        internal static RecoveryReturn WakeAboard(GameData game, PlanetData home, Vector3 homeLanding)
        {
            World state;
            if (home == null || home.star != AutomationActor.Star || !worlds.TryGetValue(game, out state) || !state.Wake ||
                !state.Campaign && state.Order == null) return null;
            var player = AutomationActor.ForGame(game);
            if (game.guideRunning || player.mecha.thrusterLevel < 2 || player.currentOrder != null || player.navigation.hasTask ||
                player.inhandItemId != 0 || player.controller.actionBuild.active) return null;
            Vector3 landing;
            var next = NextWorkPlanet(game, home, out landing);
            var trip = new RecoveryReturn(next, landing.sqrMagnitude < 0.5f ? homeLanding : landing, true);
            state.Wake = false;
            return trip;
        }
        internal static bool TakeWake(GameData game, out bool campaign)
        {
            World state;
            campaign = false;
            if (!worlds.TryGetValue(game, out state) || !state.Wake) return false;
            state.Wake = false;
            campaign = state.Campaign;
            return true;
        }

        internal static SavedWork Track(PlanetFactory f, SavedWork job, BuildPreview[][] steps, BuildPreview[] submitted,
            Vector3 stand, string name, bool resume, BuildPreview stock, int stockItem, double stockRate)
        {
            if (!submitted.Any(p => p.objId < 0)) return job;
            var world = worlds.GetOrCreateValue(f.gameData);
            if (job == null)
            {
                job = new SavedWork { Planet = f.planet.id, Name = name, Stand = stand, Resume = resume,
                    ByCompanion = AutomationActor.IsCompanion,
                    Parts = new BuildPreview[0], Owners = new int[0], Issued = new bool[0],
                    ExternalInProto = new int[0], ExternalOutProto = new int[0], ExternalInPos = new Vector3[0], ExternalOutPos = new Vector3[0],
                    StockItem = stockItem, StockRate = stockRate };
                world.Jobs.Add(job);
            }
            if (submitted.Any(p => Array.IndexOf(job.Parts, p) < 0))
            {
                var old = job.Parts.Length;
                job.Parts = job.Parts.Concat(steps.SelectMany(s => s)).Distinct().ToArray();
                int n = job.Parts.Length;
                Array.Resize(ref job.Owners, n); Array.Resize(ref job.Issued, n);
                Array.Resize(ref job.ExternalInProto, n); Array.Resize(ref job.ExternalOutProto, n);
                Array.Resize(ref job.ExternalInPos, n); Array.Resize(ref job.ExternalOutPos, n);
                job.StockIndex = stock == null ? -1 : Array.IndexOf(job.Parts, stock);
                for (int i = old; i < n; i++)
                {
                    var p = job.Parts[i];
                    if (p.input == null && p.inputObjId > 0)
                        ReadExternal(f, p.inputObjId, out job.ExternalInProto[i], out job.ExternalInPos[i]);
                    if (p.output == null && p.outputObjId > 0)
                        ReadExternal(f, p.outputObjId, out job.ExternalOutProto[i], out job.ExternalOutPos[i]);
                }
            }
            foreach (var p in submitted.Where(p => p.objId < 0))
            {
                int i = Array.IndexOf(job.Parts, p);
                job.Issued[i] = true;
                job.Owners[i] = p.objId;
                CompanionConstruction.Record(f.gameData, job, i, false);
            }
            return job;
        }

        private static void ReadExternal(PlanetFactory f, int id, out int proto, out Vector3 pos)
        {
            proto = 0; pos = Vector3.zero;
            if (id > 0 && id < f.entityCursor && f.entityPool[id].id == id)
            { proto = f.entityPool[id].protoId; pos = f.entityPool[id].pos; }
        }

        // In the old companion, NotifyBuilt could fail between creating an entity
        // and removing its ghost. Do not dispatch a second build into that footprint.
        internal static bool CheckLegacySites(PlanetFactory factory)
        {
            World state;
            if (factory == null || !worlds.TryGetValue(factory.gameData, out state)) return false;
            int planet = factory.planet.id;
            if (!state.CheckedPlanets.Add(planet)) return state.OverlappingPlanets.Contains(planet);
            var ghosts = new Dictionary<int,List<KeyValuePair<SavedWork,Vector3>>>();
            foreach (var job in state.Jobs)
            {
                if (job.Planet != planet || job.ByCompanion) continue;
                for (int i = 0; i < job.Owners.Length; i++)
                {
                    int id = job.Owners[i];
                    if (id >= 0 || !Matches(factory,id,job.Parts[i])) continue;
                    var ghost = factory.prebuildPool[-id];
                    List<KeyValuePair<SavedWork,Vector3>> sites;
                    if (!ghosts.TryGetValue(ghost.protoId, out sites))
                        ghosts[ghost.protoId] = sites = new List<KeyValuePair<SavedWork,Vector3>>();
                    sites.Add(new KeyValuePair<SavedWork,Vector3>(job,ghost.pos));
                }
            }
            if (ghosts.Count == 0) return false;
            for (int i = 1; i < factory.entityCursor; i++)
            {
                var entity = factory.entityPool[i];
                List<KeyValuePair<SavedWork,Vector3>> sites;
                if (entity.id != i || !ghosts.TryGetValue(entity.protoId, out sites)) continue;
                foreach (var point in sites)
                    if ((entity.pos - point.Value).sqrMagnitude < 0.0001f)
                    {
                        point.Key.OverlapsBuiltEntity = true;
                        state.OverlappingPlanets.Add(planet);
                    }
            }
            return state.OverlappingPlanets.Contains(planet);
        }

        internal static bool Eligible(PlanetFactory factory,int owner,BuildPreview part)
        {
            if (owner>=0 || owner==int.MinValue || factory==null || part==null ||
                part.item==null || part.desc==null) return false;
            try
            {
                if(EnemyGround.Active && (CompanionConstruction.Unsafe(factory,part) ||
                    (factory.planet==null || factory.planet!=AutomationActor.Planet) && EnemyGround.Blocked(factory,part,true)))
                {
                    EnemyGround.Note(factory,"site","completion deferred");
                    return false;
                }
                if(part.desc.isSpraycoster) return ConstructionClearance.SprayFits(factory,part,false,owner);
                return ConstructionClearance.RuinFits(factory,owner,part) &&
                    CompanionConstruction.LabAllowed(factory,part,1,owner);
            }
            // An unloading catalog or malformed native pool is not permission
            // to promote a paid order. Retry the original claim when due.
            catch (NullReferenceException) { return false; }
            catch (IndexOutOfRangeException) { return false; }
        }

        private static void DeferBlockedPart(SavedWork job, int index, long tick)
        {
            job.OverlapsBuiltEntity = true;
            job.BlockedPartNumber = index + 1;
            job.NextClearanceCheck = tick + 300;
        }

        // A player can cancel an obstructing blueprint or remove a building
        // after our reservation has been paid. Recheck only that part. Keep
        // the reservation, payment and drone ownership unchanged while blocked.
        private static bool StillBlocked(PlanetFactory factory, SavedWork job, long tick)
        {
            if (!job.OverlapsBuiltEntity) return false;
            int index = job.BlockedPartNumber - 1;
            if (index < 0 || tick < job.NextClearanceCheck) return true;
            int owner = job.Owners[index];
            if (owner < 0 && job.Issued[index] && Matches(factory, owner, job.Parts[index]))
            {
                if (!MuzzleClearance.Ready(factory)) return true;
                // A previously obstructed part may now be under attack.
                // Let the per-part gates above each drone debit handle it.
                if (!Eligible(factory,owner,job.Parts[index]) && !(EnemyGround.Active && job.ByCompanion &&
                    (CompanionConstruction.Unsafe(factory,job.Parts[index]) || factory.planet!=AutomationActor.Planet &&
                    EnemyGround.Blocked(factory,job.Parts[index]))))
                {
                    job.NextClearanceCheck = tick + 300;
                    return true;
                }
            }
            job.BlockedPartNumber = 0;
            job.OverlapsBuiltEntity = false;
            return false;
        }

        // The campaign's books are put away while the companion follows the person or takes a break. Its paid
        // ghosts wait for them. A favour brings newer orders of its own, and only those are built meanwhile.
        private static HashSet<SavedWork> earlier;
        internal static HashSet<SavedWork> OpenOrders(GameData game)
        {
            World state;
            return game!=null && worlds.TryGetValue(game,out state) ? new HashSet<SavedWork>(state.Jobs) : new HashSet<SavedWork>();
        }
        internal static void BuildFavor(Player worker,HashSet<SavedWork> before)
        {
            if(worker==null || before==null) return;
            earlier=before;
            try { BuildForCompanion(worker); }
            finally { earlier=null; }
        }

        // Native construction drones use the world's single mecha as their
        // return target. The companion therefore flies its own fleet at the
        // native drone count, speed and stops per flight, on its own energy.
        internal static void BuildForCompanion(Player worker)
        {
            var factory = worker.factory;
            World state;
            if (factory == null || !worlds.TryGetValue(factory.gameData, out state)) return;
            var mecha = worker.mecha;
            long tick = GameMain.gameTick;
            for (int n = 0; n < state.Sorties.Count;)
            {
                var landed = state.Sorties[n];
                if (landed.Arrival > tick || earlier != null && earlier.Contains(landed.Job)) { n++; continue; }
                state.Sorties.RemoveAt(n);
                if (!state.Jobs.Contains(landed.Job) || !Buildable(worker, factory, landed.Job, landed.Part) ||
                    landed.Job.Owners[landed.Part] != landed.Owner) continue;
                var part = landed.Job.Parts[landed.Part];
                // Recheck the live stack here even if StillBlocked just cleared a prior hold.
                if (!Eligible(factory,landed.Owner,part))
                {
                    DeferBlockedPart(landed.Job, landed.Part, tick);
                    continue;
                }
                if (AutomationActor.Away) UnloadedConstruction.Finish(worker,factory,-landed.Owner,part);
                else factory.BuildFinally(worker, -landed.Owner);
            }
            var module = mecha.constructionModule;
            float speed = GameMain.history.constructionDroneSpeed;
            if (module == null || module.droneAliveCount <= 0 || speed <= 0) return;
            if (state.DroneFree.Length != module.droneAliveCount) Array.Resize(ref state.DroneFree, module.droneAliveCount);
            int visits = Math.Max(1, Math.Min(4, GameMain.history.constructionDroneMovement));
            for (int drone = 0; drone < state.DroneFree.Length; drone++)
            {
                if (state.DroneFree[drone] > tick) continue;
                Vector3 last = worker.position;
                long arrival = tick;
                int stops = 0;
                for (; stops < visits; stops++)
                {
                    var next = NextSortie(worker, factory, state, tick, last);
                    if (next == null) break;
                    if(stops==0)
                    {
                        if(!module.droneEnabled || !module.droneConstructEnabled || !CanEject(worker)) return;
                        arrival+=EjectTicks(speed);
                    }
                    float leg = Vector3.Distance(last, next.Target);
                    double meters = leg + Vector3.Distance(next.Target, worker.position) - Vector3.Distance(last, worker.position);
                    double cost = (stops == 0 ? mecha.droneEjectEnergy : 0) + Math.Max(0, meters) * mecha.droneEnergyPerMeter;
                    if (mecha.coreEnergy < cost) break;
                    EnergyLedger.Pay(mecha,cost,8);
                    arrival += (long)Math.Ceiling(60 * leg / speed);
                    next.Arrival = arrival;
                    state.Sorties.Add(next);
                    last = next.Target;
                }
                if (stops == 0) return;
                if(drone==0 && tick%600==0) Debug.Log("DSP Layout Planner site search: drone launch tick="+tick+
                    " eject="+EjectTicks(speed)+" stops="+stops+" arrival="+arrival+" speed="+speed);
                state.DroneFree[drone] = arrival + (long)Math.Ceiling(60 * Vector3.Distance(last, worker.position) / speed);
            }
        }

        // Share the same return clocks with ordinary work. Dispatch at most one
        // drone per call. A rejected stop consumes neither flight time nor energy.
        internal static void FlyPlans(Player worker,Queue<CompanionConstruction.Plan> ready,
            List<CompanionConstruction.Plan> air,Func<int,int> available,Action<CompanionConstruction.Plan,string> fail,bool trace)
        {
            var f=worker.factory;
            var mecha=worker.mecha;
            var module=mecha.constructionModule;
            float speed=GameMain.history.constructionDroneSpeed;
            if(module==null || !module.droneEnabled || !module.droneConstructEnabled ||
                module.droneAliveCount<=0 || speed<=0 || !CanEject(worker)) return;
            var state=worlds.GetOrCreateValue(f.gameData);
            if(state.DroneFree.Length!=module.droneAliveCount) Array.Resize(ref state.DroneFree,module.droneAliveCount);
            long tick=GameMain.gameTick,arrival=tick+EjectTicks(speed);
            int drone=Array.FindIndex(state.DroneFree,t=>t<=tick);
            if(drone<0) return;
            Vector3 last=worker.position;
            int stops=0,debit=0,first=0;
            double spent=0;
            for(int i=0;i<Visits && ready.Count>0;i++)
            {
                var p=ready.Peek();
                if(!p.Free(f) || !p.Supported(f) || Vector3.Distance(worker.position,p.At)>mecha.buildArea ||
                    p.Due>0 && available(p.Item)<p.Due)
                { ready.Dequeue(); continue; }
                float leg=Vector3.Distance(last,p.At);
                double meters=leg+Vector3.Distance(p.At,worker.position)-Vector3.Distance(last,worker.position);
                double cost=(stops==0 ? mecha.droneEjectEnergy : 0)+Math.Max(0,meters)*mecha.droneEnergyPerMeter;
                if(mecha.coreEnergy<cost) break;
                ready.Dequeue();
                int due=p.Due;
                if(!p.Claim(worker)) { fail(p,p.EnemyNear(f) ? "enemy" : "claim"); continue; }
                air.Add(p);
                if(stops++==0) first=p.Id;
                debit+=due;
                spent+=cost;
                EnergyLedger.Pay(mecha,cost,8);
                arrival+=(long)Math.Ceiling(60*leg/speed);
                p.Arrival=arrival;
                last=p.At;
                state.DroneFree[drone]=arrival+(long)Math.Ceiling(60*Vector3.Distance(last,worker.position)/speed);
            }
            if(trace && stops>0) Debug.Log("DSP Layout Planner site search: help build flight drone="+drone+
                " first="+first+" stops="+stops+" paid="+debit+" energy="+(long)spent+" return="+state.DroneFree[drone]);
        }

        // A remote site has no local ghosts to visit. Its parts follow the
        // same fleet at an average distance of twenty metres: count, speed and
        // stops per flight come from the live game, energy from the worker.
        // DroneComponent.InternalUpdate, stage 1. The drone cannot make travel progress during ejection.
        private static int EjectTicks(float speed)
        {
            float delta=(1f/60)*Math.Max(1f,Math.Min(3f,.35f*speed));
            float progress=0;
            int ticks=0;
            while(progress<1f && ticks<61) { progress+=delta; ticks++; }
            return ticks;
        }

        private const float RemoteReach = 20f, RemoteStep = 3f;
        private static int Visits
        {
            get { return Math.Max(1, Math.Min(4, GameMain.history.constructionDroneMovement)); }
        }
        internal static int PartTicks(Player worker)
        {
            var module = worker==null || worker.mecha==null ? null : worker.mecha.constructionModule;
            float speed = GameMain.history.constructionDroneSpeed;
            if (module == null || module.droneAliveCount <= 0 || speed <= 0) return 3600;
            int visits = Visits;
            double flight = EjectTicks(speed) + 60 * (2 * RemoteReach + RemoteStep * (visits - 1)) / speed;
            return Math.Max(1, (int)Math.Ceiling(flight / (module.droneAliveCount * visits)));
        }
        internal static long SinglePartTicks()
        {
            float speed = GameMain.history.constructionDroneSpeed;
            return speed <= 0 ? 3600 : EjectTicks(speed) + (long)Math.Ceiling(60 * RemoteReach / speed);
        }
        // Mecha.CheckEjectConstructionDroneCondition reads mecha.player, which can be
        // unbound for a second body. Use the actual worker and the same thresholds.
        private static bool CanEject(Player worker)
        {
            var m=worker.mecha;
            if(m.coreEnergy<m.droneEjectEnergy || worker.movementState>=EMovementState.Sail ||
                worker.factory==null) return false;
            return worker.movementState<EMovementState.Fly || worker.planetData.type==EPlanetType.Gas ||
                worker.controller!=null && worker.controller.horzSpeed<=m.walkSpeed*1.2f;
        }

        private static bool RemoteDronesReady(Player worker)
        {
            var module=worker.mecha.constructionModule;
            return module!=null && module.droneEnabled && module.droneConstructEnabled &&
                module.droneAliveCount>0 && GameMain.history.constructionDroneSpeed>0 && CanEject(worker);
        }

        internal static double CollectorCost(Mecha mecha,PlanetData gas)
        {
            double hover=3.5*Math.Sqrt(gas.realRadius)*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio;
            return mecha.droneEjectEnergy+2*RemoteReach*mecha.droneEnergyPerMeter+hover*SinglePartTicks()/60;
        }
        internal static bool SpendCollector(Player worker,PlanetData gas)
        {
            var mecha=worker.mecha;
            double cost=CollectorCost(mecha,gas);
            if(!RemoteDronesReady(worker) || mecha.coreEnergy<cost) return false;
            EnergyLedger.Pay(mecha,cost,8);
            Debug.Log("DSP Layout Planner site search: collector drone paid="+cost+" tick="+GameMain.gameTick);
            return true;
        }

        internal static bool SpendPart(Player worker)
        {
            var mecha = worker.mecha;
            if(!RemoteDronesReady(worker)) return false;
            int visits = Visits;
            double cost = (mecha.droneEjectEnergy + (2 * RemoteReach + RemoteStep * (visits - 1)) * mecha.droneEnergyPerMeter) / visits;
            if (mecha.coreEnergy < cost) return false;
            EnergyLedger.Pay(mecha,cost,8);
            return true;
        }

        private static bool Buildable(Player worker, PlanetFactory factory, SavedWork job, int i)
        {
            int owner = job.Owners[i];
            if (job.Planet != worker.planetId || owner >= 0 || !job.Issued[i] || !Matches(factory, owner, job.Parts[i])) return false;
            var ghost = factory.prebuildPool[-owner];
            if(EnemyGround.Active && (CompanionConstruction.Unsafe(factory,ghost.pos) ||
                CompanionConstruction.Unsafe(factory,job.Parts[i]))) return false;
            return !ghost.builderLaunched && ghost.itemRequired == 0 && !ghost.isDestroyed && ghost.ruinId == 0;
        }

        // The oldest order goes first. Within it a drone takes the nearest part.
        private static Sortie NextSortie(Player worker, PlanetFactory factory, World state, long tick, Vector3 from)
        {
            foreach (var job in state.Jobs)
            {
                if (job.Planet != worker.planetId || earlier != null && earlier.Contains(job) ||
                    job.OverlapsBuiltEntity && StillBlocked(factory, job, tick)) continue;
                int pick = -1;
                float nearest = float.MaxValue;
                for (int i = 0; i < job.Owners.Length; i++)
                {
                    int owner = job.Owners[i];
                    if (!Buildable(worker, factory, job, i) || state.Sorties.Any(s => s.Owner == owner && s.Job == job)) continue;
                    var target = factory.prebuildPool[-owner].pos;
                    float reach = (target - from).sqrMagnitude;
                    if (reach >= nearest || Vector3.Distance(worker.position, target) > worker.mecha.buildArea) continue;
                    pick = i;
                    nearest = reach;
                }
                if (pick < 0) continue;
                // Both promotion paths must pass this gate before the first energy debit.
                if (!Eligible(factory,job.Owners[pick],job.Parts[pick]))
                {
                    DeferBlockedPart(job, pick, tick);
                    continue;
                }
                return new Sortie { Job = job, Part = pick, Owner = job.Owners[pick], Target = factory.prebuildPool[-job.Owners[pick]].pos };
            }
            return null;
        }

        // Kept for the frozen recovery proof only. No gameplay caller. Paid ghosts
        // must wait for the worker to return and launch a local construction drone.
        internal static bool BuildRemoteForCompanion(Player worker)
        {
            World state;
            var game = GameMain.data;
            if (game == null || !AutomationActor.IsCompanion || worker != AutomationActor.Current ||
                game.localPlanet==null || worker.planetData != game.localPlanet || worker.factory == null ||
                !worlds.TryGetValue(game, out state) || state.Jobs.Count == 0) return false;
            var build = worker.controller.actionBuild;
            if (build.active) return false;
            // Limit work across all planets, even if the ledger holds a very large factory.
            for (int checks = 0; checks < 32; checks++)
            {
                if (state.RemoteJob >= state.Jobs.Count)
                {
                    state.RemoteJob = state.RemotePart = 0;
                    break;
                }
                var job = state.Jobs[state.RemoteJob];
                if (!job.ByCompanion || !job.Resume || job.Retiring || job.PaidOnly || job.ChargeItem != 0 ||
                    job.Planet == game.localPlanet.id || state.RemotePart >= job.Parts.Length)
                {
                    state.RemoteJob++;
                    state.RemotePart = 0;
                    continue;
                }
                var planet = game.galaxy.PlanetById(job.Planet);
                if (planet == null || planet.type == EPlanetType.Gas || planet.factoryLoaded || planet.factoryLoading ||
                    planet.factingCompletedStage >= 4 || planet.physics != null || planet.factory == null ||
                    planet.factory.gameData != game || planet.factory.planet != planet ||
                    job.OverlapsBuiltEntity && StillBlocked(planet.factory, job, GameMain.gameTick))
                {
                    state.RemoteJob++;
                    state.RemotePart = 0;
                    continue;
                }
                var factory = planet.factory;
                int i = state.RemotePart++;
                int owner = job.Owners[i];
                var part = job.Parts[i];
                long check;
                if(EnemyGround.Active && job.FogChecks!=null && job.FogChecks.TryGetValue(i,out check) && check>GameMain.gameTick) continue;
                if (!job.Issued[i] || owner >= 0 || !Matches(factory, owner, part)) continue;
                var desc = part.desc;
                if (desc.isStation || desc.isDispenser || desc.isLab ||
                    !(desc.isAssembler || desc.isStorage || desc.isBelt || desc.isInserter || desc.isPowerNode)) continue;
                var ghost = factory.prebuildPool[-owner];
                if (ghost.builderLaunched || ghost.itemRequired != 0 || ghost.isDestroyed || ghost.ruinId != 0 ||
                    ghost.modelId != 0 || ghost.colliderId != 0) continue;
                if (!MuzzleClearance.Ready(factory)) { state.RemotePart--; return false; }
                var mecha = worker.mecha;
                double cost = mecha.droneEjectEnergy + 2 * mecha.buildArea * mecha.droneEnergyPerMeter;
                if (mecha.coreEnergy < cost)
                {
                    state.RemotePart--;
                    return false;
                }
                // Use the native, non-localized entity path. No terrain or mesh edits.
                if (!Eligible(factory,owner,part))
                {
                    if(EnemyGround.Active && (CompanionConstruction.Unsafe(factory,part) ||
                        factory.planet!=AutomationActor.Planet && EnemyGround.Blocked(factory,part)))
                    {
                        // Keep walking the other paid parts. After six minutes leave
                        // the outstanding claim to the ordinary on-planet recovery.
                        if(job.FogUntil==0) job.FogUntil=GameMain.gameTick+21600;
                        if(GameMain.gameTick>=job.FogUntil)
                        {
                            job.Resume=false;
                            Debug.Log("DSP Layout Planner site search: fog local recovery planet="+job.Planet+" part="+i);
                        }
                        else
                        {
                            if(job.FogChecks==null) job.FogChecks=new Dictionary<int,long>();
                            job.FogChecks[i]=GameMain.gameTick+600;
                        }
                        continue;
                    }
                    DeferBlockedPart(job, i, GameMain.gameTick);
                    continue;
                }
                factory.BuildFinally(worker, -owner, false, false);
                if (job.Owners[i] <= 0) throw new InvalidOperationException("원격 완공 결과를 확인하지 못했습니다.");
                EnergyLedger.Pay(mecha,cost,8);
                FactoryStock.Changed(factory);
                return true;
            }
            return false;
        }

        internal static void Finished(GameData game, SavedWork job)
        {
            World state;
            if (job==null || !worlds.TryGetValue(game,out state)) return;
            state.Held.Remove(job);
            state.ResumeBuild.Remove(job);
            if (state.Jobs.Remove(job) && job.ByCompanion)
                foreach (int id in job.Owners)
                    if (id < 0) CompanionConstruction.Forget(game, job.Planet, -id);
        }

        internal static void ChangedOwner(PlanetFactory f, SavedWork job, int entity, int ghost)
        {
            if (job == null || ghost <= 0) return;
            int i = Array.IndexOf(job.Owners, -ghost);
            if (i >= 0 && Matches(f, entity, job.Parts[i]))
            {
                job.Owners[i] = entity;
                if (job.ByCompanion)
                {
                    CompanionConstruction.Forget(f.gameData, job.Planet, ghost);
                    FactoryStock.NoteBuilt(f, entity);
                }
            }
        }
        // Changes with every load.
        internal static object JobsOf(GameData game)
        {
            World w;
            return game != null && worlds.TryGetValue(game, out w) ? w : null;
        }
        internal static void CollectBuilt(PlanetFactory f, HashSet<int> ids)
        {
            World w;
            if (f.gameData == null || f.planet == null || !worlds.TryGetValue(f.gameData, out w)) return;
            foreach (var job in w.Jobs)
            {
                if (job == null || !job.ByCompanion || job.Planet != f.planet.id || job.Owners == null || job.Parts == null) continue;
                for (int i = 0; i < job.Owners.Length && i < job.Parts.Length; i++)
                    if (job.Owners[i] > 0 && Matches(f, job.Owners[i], job.Parts[i])) ids.Add(job.Owners[i]);
            }
        }

        private static void OnBuilt(PlanetFactory f, int entity, int ghost)
        {
            // DSP still has its own build notifications to deliver after this event.
            try { RecordBuild(f,entity,ghost); }
            catch(Exception ex) { Companion.HookFailure("build receipt",ex); }
        }

        private static void RecordBuild(PlanetFactory f,int entity,int ghost)
        {
            if(f==null || f.planet==null) return;
            try { GroundNews.Note(f,entity,false); }
            catch(Exception ex) { Companion.HookFailure("build location",ex); }
            World state;
            if (f.gameData == null) return;
            if (!worlds.TryGetValue(f.gameData, out state)) { FogMending.ForgetGhost(f,ghost); return; }
            SavedWork mend=null;
            foreach (var job in state.Jobs)
                if (job!=null && job.Planet == f.planet.id) try
                {
                    // A broken receipt cannot own the build or block the next receipt.
                    if(job.Parts==null || job.Owners==null || job.Parts.Length!=job.Owners.Length)
                    {
                        job.Invalidated=true;
                        continue;
                    }
                    ChangedOwner(f, job, entity, ghost);
                    if(job.PaidOnly && job.ByCompanion && job.Name==FogMending.Receipt &&
                        job.Owners.Length==1 && job.Owners[0]==entity) mend=job;
                }
                catch(Exception ex)
                {
                    job.Invalidated=true;
                    Companion.HookFailure("job receipt",ex);
                }
            if(mend!=null) try
            {
                // Retire the single paid ghost only after the job walk has ended.
                Finished(f.gameData,mend);
                FogMending.For(f.gameData).Built(f,entity,ghost,mend);
            }
            catch(Exception ex) { BlockRecord.Drop("fog mend built "+ex.Message); }
            // The person rebuilt the ruin. Its slot may soon hold something else.
            else if(ghost>0) FogMending.ForgetGhost(f,ghost);
        }

        internal static void Invalidate(PlanetFactory f, int id)
        {
            if(f!=null && id!=int.MinValue) Invalidate(f,id,!GroundNews.Live(f,id));
        }

        internal static void Invalidate(PlanetFactory f,int id,bool removed)
        {
            if (f==null || f.planet==null || id==0 || id==int.MinValue) return;
            if(removed && id>0) Companion.LostPowerTarget(f,id);
            try { NoteLoss(f,id,removed); }
            catch(Exception ex) { Companion.HookFailure("invalidation",ex); }
        }
        private static void NoteLoss(PlanetFactory f,int id,bool removed)
        {
            World state;
            if(removed) FactoryStock.NearbyRemoval(f,id);
            GroundNews.Note(f,id,removed);
            ConstructionClearance.Changed(f, id);
            FactoryStock.ForgetOwned(f,id);
            LegacyCleanup.Forget(f, id);
            RemoteIndustry.ForgetWorkshop(f,id);
            if (id < 0 && f.planet != null)
            {
                FogMending.ForgetGhost(f,-id);
                CompanionConstruction.Forget(f.gameData, f.planet.id, -id);
            }
            if (f.gameData == null || !worlds.TryGetValue(f.gameData, out state)) return;
            var terminal = state.Order == null ? null : state.Order.Terminal;
            if (terminal != null && terminal.Planet == f.planet.id && !state.Jobs.Contains(terminal))
            {
                int i = Array.IndexOf(terminal.Owners, id);
                if (i >= 0) terminal.Owners[i] = 0;
            }
            foreach (var job in state.Jobs)
            {
                if(job==null || job.Planet!=f.planet.id || job.Owners==null || job.Parts==null) continue;
                int i=Array.IndexOf(job.Owners,id);
                if(i>=0) job.Owners[i]=0;
                else if(id<0 || !job.Resume && !job.ByCompanion || !job.Parts.Any(p=>p!=null &&
                    (p.input==null && p.inputObjId==id || p.output==null && p.outputObjId==id))) continue;
                if(job.ByCompanion && !job.Retiring && !job.PaidOnly)
                    edits.GetOrCreateValue(job).Add(id);
                else { job.Invalidated=true; if(i<0) job.Resume=false; }
            }
        }

        // Keep the other drones' receipts valid until the builder can check the gap.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SavedWork,HashSet<int>> edits=
            new System.Runtime.CompilerServices.ConditionalWeakTable<SavedWork,HashSet<int>>();
        internal static HashSet<int> Edits(SavedWork job)
        {
            HashSet<int> ids;
            return edits.TryGetValue(job,out ids) ? ids : null;
        }
        internal static SavedWork EditedBlock(PlanetFactory f,SavedWork plan)
        {
            World w;
            if(!worlds.TryGetValue(f.gameData,out w)) return null;
            var matches=w.Jobs.Where(j=>j.ByCompanion && !j.Retiring && !j.PaidOnly && j.Planet==plan.Planet &&
                j.Name==plan.Name && j.Parts.Length==plan.Parts.Length &&
                Enumerable.Range(0,j.Parts.Length).All(i=>j.Issued[i]==plan.Issued[i] &&
                    j.Parts[i].lpos.Equals(plan.Parts[i].lpos) && j.Parts[i].item.ID==plan.Parts[i].item.ID &&
                    (!j.Issued[i] || j.Owners[i]==0 || (j.Owners[i]==plan.Owners[i] ||
                        plan.Owners[i]<0 && j.Owners[i]>0) && Matches(f,j.Owners[i],j.Parts[i]) &&
                        (j.Owners[i]>0 || CompanionConstruction.Owned(f,-j.Owners[i])))) &&
                j.Owners.Where((id,i)=>id==0 && j.Issued[i]).Any()).Take(2).ToArray();
            if(matches.Length!=1) return null;
            var job=matches[0];
            edits.GetOrCreateValue(job).Add(0);
            return job;
        }
        internal static bool Rejoin(PlanetFactory f,SavedWork plan,bool issued)
        {
            if(f==null || AutomationActor.Current==null || AutomationActor.Current.factory!=f) return false;
            for(int i=0;i<plan.Owners.Length;i++)
            {
                int id=plan.Owners[i];
                if(!issued && id==-1) continue;
                if(id<=0 || !Matches(f,id,plan.Parts[i]) ||
                    (issued ? !plan.Issued[i] : FactoryStock.Generation(f,id)<=0)) return false;
            }
            if(RequiredConnections(f,plan)) return true;
            // Existing recovery can close a vacant reciprocal socket from
            // within reach. Never run it against a player's endpoint.
            if(plan.Parts.Where((p,i)=>plan.Owners[i]>0).Any(p=>p.input==null && p.inputObjId>0 && FactoryStock.Generation(f,p.inputObjId)<=0 ||
                p.output==null && p.outputObjId>0 && FactoryStock.Generation(f,p.outputObjId)<=0)) return false;
            using(var check=new ConstructionRecovery(f.gameData))
            {
                check.current=plan;
                for(int i=0;i<plan.Parts.Length*2;i++)
                {
                    Vector3 point;
                    var repair=check.NextLinkRepair(out point);
                    if(repair==null || (point-check.player.position).magnitude>check.player.mecha.buildArea-2 || !repair()) return false;
                    if(RequiredConnections(f,plan)) return true;
                }
            }
            return false;
        }
        private static void OnDismantled(PlanetFactory f, int id)
        {
            if(f==null || f.planet==null || id==0) return;
            if(AutomationActor.IsCompanion) Invalidate(f,id);
            else
            {
                try { FactoryStock.PlayerRemoval(f,id); }
                catch(Exception ex) { Companion.HookFailure("player removal",ex); }
                Invalidate(f,id,true);
            }
        }

        // An enemy destroys a building without the removal signal. This is a loss,
        // never a decision of the player: the neighbours stay in the books.
        private static void OnKilled(PlanetFactory f,int id)
        {
            if(f!=null && f.planet!=null && id!=0) Invalidate(f,id,true);
        }

        // A part that already stands in a gap of a finished row joins the books.
        // A broken-off job that still lists it must not take it down again.
        internal static bool Adopt(PlanetFactory f,SavedWork plan,BuildPreview part,int id)
        {
            World state;
            if(f==null || f.planet==null || f.gameData==null || id<=0 || !Matches(f,id,part)) return false;
            if(worlds.TryGetValue(f.gameData,out state))
                foreach(var job in state.Jobs.ToArray())
                {
                    if(job==null || job.Planet!=f.planet.id || job.Owners==null) continue;
                    int k=Array.IndexOf(job.Owners,id);
                    if(k<0) continue;
                    if(!job.ByCompanion || !job.PaidOnly && !job.Retiring) return false;
                    job.Owners[k]=0;
                    if(job.Owners.All(owner=>owner==0)) Finished(f.gameData,job);
                }
            if(FactoryStock.Generation(f,id)>0) return true;
            var book=AutoBuilder.BlockPlan(f,new[]{part},plan.Stand,plan.Name);
            book.Issued=new[]{true}; book.Owners=new[]{id};
            FactoryStock.RecordOwned(f,book);
            return FactoryStock.Generation(f,id)>0;
        }

        internal static bool IssuedPart(PlanetFactory f,SavedWork job,BuildPreview part,int ghost,int entity)
        {
            if (job==null || job.Invalidated || f==null || f.planet==null || part==null || job.Parts==null ||
                job.Issued==null || job.Owners==null || ghost<=0 || entity<=0 || job.Planet!=f.planet.id) return false;
            int i=Array.IndexOf(job.Parts,part);
            if (i<0 || i>=job.Issued.Length || i>=job.Owners.Length || !job.Issued[i] ||
                job.Owners[i]!=-ghost && job.Owners[i]!=entity || !Matches(f,entity,part)) return false;
            var e=f.entityPool[entity];
            return (!part.desc.isBelt || e.beltId>0 && f.cargoTraffic!=null &&
                e.beltId<f.cargoTraffic.beltCursor && f.cargoTraffic.beltPool[e.beltId].id==e.beltId &&
                f.cargoTraffic.beltPool[e.beltId].entityId==entity) &&
                (!part.desc.isAssembler || e.assemblerId>0) && (!part.desc.isLab || e.labId>0) &&
                (!part.desc.isInserter || e.inserterId>0);
        }

        internal static bool Matches(PlanetFactory f, int id, BuildPreview p)
        {
            if (id == 0 || id == int.MinValue) return false;
            if (id < 0)
            {
                if (f.prebuildPool == null || -id >= f.prebuildCursor || -id >= f.prebuildPool.Length) return false;
                var pre = f.prebuildPool[-id];
                return pre.id == -id && pre.protoId == p.item.ID && (pre.pos - p.lpos).sqrMagnitude < 0.04f &&
                    (p.desc.isBelt || Quaternion.Angle(pre.rot, p.lrot) < 3f) &&
                    (!p.desc.isInserter || (pre.pos2 - p.lpos2).sqrMagnitude < 0.04f && pre.filterId == p.filterId) &&
                    (p.recipeId == 0 || pre.recipeId == p.recipeId);
            }
            if (f.entityPool==null || id>=f.entityCursor || id>=f.entityPool.Length) return false;
            var e = f.entityPool[id];
            if (e.id != id || e.protoId != p.item.ID || (e.pos - p.lpos).sqrMagnitude >= 0.04f) return false;
            if (!p.desc.isBelt && Quaternion.Angle(e.rot, p.lrot) >= 3f) return false;
            var sys=f.factorySystem;
            if (p.desc.isAssembler && e.assemblerId>0 && (sys==null || e.assemblerId>=sys.assemblerCursor ||
                    sys.assemblerPool[e.assemblerId].id!=e.assemblerId || sys.assemblerPool[e.assemblerId].entityId!=id) ||
                p.desc.isLab && e.labId>0 && (sys==null || e.labId>=sys.labCursor || sys.labPool[e.labId].id!=e.labId ||
                    sys.labPool[e.labId].entityId!=id || p.recipeId>0 && sys.labPool[e.labId].researchMode) ||
                p.desc.isInserter && e.inserterId>0 && (sys==null || e.inserterId>=sys.inserterCursor ||
                    sys.inserterPool[e.inserterId].id!=e.inserterId || sys.inserterPool[e.inserterId].entityId!=id)) return false;
            if (e.assemblerId > 0 && f.factorySystem.assemblerPool[e.assemblerId].recipeId != p.recipeId ||
                e.labId > 0 && p.recipeId > 0 && f.factorySystem.labPool[e.labId].recipeId != p.recipeId ||
                e.inserterId > 0 && f.factorySystem.inserterPool[e.inserterId].filter != p.filterId) return false;
            return true;
        }

        private static bool External(PlanetFactory factory, int id, int proto, Vector3 pos)
        {
            return proto == 0 ? id <= 0 : id > 0 && id < factory.entityCursor && factory.entityPool[id].id == id &&
                factory.entityPool[id].protoId == proto && (factory.entityPool[id].pos - pos).sqrMagnitude < 0.04f;
        }

        private bool Intact()
        {
            var indices = new Dictionary<int, int>();
            for (int i = 0; i < current.Parts.Length; i++)
                if (current.Issued[i] && current.Owners[i] != 0) indices[current.Owners[i]] = i;
            for (int i = 0; i < current.Parts.Length; i++)
            {
                var p = current.Parts[i];
                if (current.Issued[i] && !Matches(factory, current.Owners[i], p) ||
                    p.input == null && !External(factory, p.inputObjId, current.ExternalInProto[i], current.ExternalInPos[i]) ||
                    p.output == null && !External(factory, p.outputObjId, current.ExternalOutProto[i], current.ExternalOutPos[i])) return false;
            }
            foreach (var claimed in indices)
            {
                if (claimed.Key > 0 && !ExpectedBuiltLinks(factory, current, claimed.Value)) return false;
                for (int slot = 0; slot < 16; slot++)
                {
                    bool output; int other, otherSlot;
                    factory.ReadObjectConn(claimed.Key, slot, out output, out other, out otherSlot);
                    if (other != 0 && !PlannedConnection(claimed.Value, slot, output, other, otherSlot, indices)) return false;
                }
                foreach (var other in BeltNeighbors(claimed.Key))
                    if (!PlannedBelt(claimed.Value, other, indices)) return false;
            }
            var system = factory.factorySystem;
            for (int i = 1; i < system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                int index;
                if (arm.id != i) continue;
                if (indices.TryGetValue(arm.entityId, out index))
                {
                    if (!ArmMatches(current, index, arm)) return false;
                    continue;
                }
                if (indices.ContainsKey(arm.pickTarget) || indices.ContainsKey(arm.insertTarget)) return false;
            }
            return true;
        }

        internal static bool RequiredConnections(PlanetFactory factory, SavedWork current)
        {
            // A finished output can have new consumers. Verify only the connections
            // paid for by this layout, including the transport network behind each belt.
            var owners = new Dictionary<BuildPreview,int>(current.Parts.Length);
            for (int i = 0; i < current.Parts.Length; i++) owners.Add(current.Parts[i], current.Owners[i]);
            for (int i = 0; i < current.Parts.Length; i++)
            {
                var p = current.Parts[i];
                int id = current.Owners[i];
                if(id==-1 && !current.Issued[i]) continue;
                if(id<=0) return false;
                if (p.input == null && !External(factory, p.inputObjId, current.ExternalInProto[i], current.ExternalInPos[i]) ||
                    p.output == null && !External(factory, p.outputObjId, current.ExternalOutProto[i], current.ExternalOutPos[i]) ||
                    !ExpectedBuiltLinks(factory, current, i, owners)) return false;
                var e = factory.entityPool[id];
                if (p.desc.isInserter && (e.inserterId <= 0 || !ArmMatches(current, i, factory.factorySystem.inserterPool[e.inserterId], owners))) return false;
                if (!p.desc.isBelt) continue;
                if (e.beltId <= 0) return false;
                var belt = factory.cargoTraffic.beltPool[e.beltId];
                int upstream = EndpointOwner(current, p.input, p.inputObjId, owners);
                int downstream = EndpointOwner(current, p.output, p.outputObjId, owners);
                int other = upstream > 0 ? factory.entityPool[upstream].beltId : 0;
                if (other > 0 && !BeltConnected(factory.cargoTraffic, other, belt.id)) return false;
                other = downstream > 0 ? factory.entityPool[downstream].beltId : 0;
                if (other > 0 && !BeltConnected(factory.cargoTraffic, belt.id, other)) return false;
            }
            return true;
        }

        private static int EndpointOwner(SavedWork current, BuildPreview part, int external, Dictionary<BuildPreview,int> owners)
        {
            if (part == null) return external;
            return owners == null ? current.Owners[Array.IndexOf(current.Parts, part)] : owners[part];
        }

        // Return one reversible repair. Occupied or replaced endpoints go through
        // the ordinary ownership- and inventory-aware dismantle/replan path.
        private Func<bool> NextLinkRepair(out Vector3 point)
        {
            point = current.Stand;
            var owners = new Dictionary<BuildPreview,int>(current.Parts.Length);
            for (int i=0; i<current.Parts.Length; i++) owners.Add(current.Parts[i], current.Owners[i]);
            for (int i=0; i<current.Parts.Length; i++)
            {
                var part = current.Parts[i];
                int id = current.Owners[i];
                if(id==-1 && !current.Issued[i]) continue;
                if(id<=0) return null;
                if (part.input == null && !External(factory, part.inputObjId, current.ExternalInProto[i], current.ExternalInPos[i]) ||
                    part.output == null && !External(factory, part.outputObjId, current.ExternalOutProto[i], current.ExternalOutPos[i])) return null;
                int from = EndpointOwner(current, part.input, part.inputObjId, owners);
                int to = EndpointOwner(current, part.output, part.outputObjId, owners);
                point = part.lpos;
                if (!ExistsWhenBuilt(factory, id, part.inputToSlot, false, from))
                    return RestoreSlot(id, part.inputToSlot, false, from, part.inputFromSlot);
                if (!ExistsWhenBuilt(factory, id, part.outputFromSlot, true, to))
                    return RestoreSlot(id, part.outputFromSlot, true, to, part.outputToSlot);
                var entity = factory.entityPool[id];
                if (part.desc.isInserter)
                {
                    int armId = entity.inserterId;
                    if (armId <= 0) return null;
                    var arm = factory.factorySystem.inserterPool[armId];
                    if (from!=-1 && arm.pickTarget != from)
                        return arm.pickTarget != 0 || from <= 0 ? null : (Func<bool>)(() => {
                            factory.factorySystem.SetInserterPickTarget(armId, from, part.inputOffset);
                            return factory.factorySystem.inserterPool[armId].pickTarget == from;
                        });
                    if (to!=-1 && arm.insertTarget != to)
                        return arm.insertTarget != 0 || to <= 0 ? null : (Func<bool>)(() => {
                            factory.factorySystem.SetInserterInsertTarget(armId, to, part.outputOffset);
                            return factory.factorySystem.inserterPool[armId].insertTarget == to;
                        });
                }
                if (!part.desc.isBelt) continue;
                int belt = entity.beltId;
                if (belt <= 0) return null;
                int upstream = from <= 0 ? 0 : factory.entityPool[from].beltId;
                int downstream = to <= 0 ? 0 : factory.entityPool[to].beltId;
                if (upstream > 0 && !BeltConnected(factory.cargoTraffic, upstream, belt)) return RestoreBelt(upstream, belt);
                if (downstream > 0 && !BeltConnected(factory.cargoTraffic, belt, downstream)) return RestoreBelt(belt, downstream);
            }
            return null;
        }

        private Func<bool> RestoreSlot(int id, int slot, bool output, int other, int remote)
        {
            bool direction; int actual, reciprocal;
            factory.ReadObjectConn(id, slot, out direction, out actual, out reciprocal);
            if (actual != 0) return null;
            if (remote >= 0)
            {
                factory.ReadObjectConn(other, remote, out direction, out actual, out reciprocal);
                if (actual != 0 && (actual != id || direction == output || reciprocal != slot)) return null;
            }
            return () => {
                factory.WriteObjectConn(id, slot, output, other, remote);
                return ExistsWhenBuilt(factory, id, slot, output, other);
            };
        }

        private static bool Receives(BeltComponent belt, int source)
        {
            return belt.backInputId == source || belt.leftInputId == source || belt.rightInputId == source;
        }

        internal static bool BeltConnected(CargoTraffic traffic, int source, int target)
        {
            var a = traffic.beltPool[source]; var b = traffic.beltPool[target];
            if (a.id != source || b.id != target || a.outputId != target || !Receives(b, source)) return false;
            var from = traffic.GetCargoPath(a.segPathId); var to = traffic.GetCargoPath(b.segPathId);
            if (from == null || to == null) return false;
            if (from == to) return a.segIndex + a.segLength == b.segIndex ||
                from.closed && a.segIndex + a.segLength == from.pathLength && b.segIndex == 0;
            return from.outputPath == to && from.outputIndex >= b.segIndex && from.outputIndex < b.segIndex + b.segLength;
        }

        private Func<bool> RestoreBelt(int source, int target)
        {
            var traffic = factory.cargoTraffic;
            var a = traffic.beltPool[source]; var b = traffic.beltPool[target];
            if (a.id != source || b.id != target || a.outputId != 0 && a.outputId != target) return null;
            bool reciprocal = Receives(b, source);
            if (a.segPathId <= 0 || b.segPathId <= 0) return null;
            if (a.segPathId == b.segPathId)
            {
                // The cargo path is still physically continuous. Restore only missing
                // component references, preserving every cargo cell and side input.
                if (a.segIndex + a.segLength != b.segIndex || !reciprocal && b.backInputId != 0) return null;
                return () => {
                    traffic.beltPool[source].outputId = target;
                    if (!reciprocal) traffic.beltPool[target].backInputId = source;
                    return BeltConnected(traffic, source, target);
                };
            }
            if (a.outputId != 0 || reciprocal || b.backInputId != 0 && b.leftInputId != 0 && b.rightInputId != 0) return null;
            return () => {
                traffic.AlterBeltConnections(source, target, a.backInputId, a.leftInputId, a.rightInputId, false);
                return BeltConnected(traffic, source, target);
            };
        }

        private static bool ExpectedBuiltLinks(PlanetFactory factory, SavedWork current, int i, Dictionary<BuildPreview,int> owners = null)
        {
            var p = current.Parts[i];
            return ExistsWhenBuilt(factory, current.Owners[i], p.inputToSlot, false, EndpointOwner(current, p.input, p.inputObjId, owners)) &&
                ExistsWhenBuilt(factory, current.Owners[i], p.outputFromSlot, true, EndpointOwner(current, p.output, p.outputObjId, owners));
        }

        private static bool ExistsWhenBuilt(PlanetFactory factory, int id, int slot, bool expectedOutput, int target)
        {
            if (target <= 0 || slot < 0) return true;
            bool output; int actual, remote;
            factory.ReadObjectConn(id, slot, out output, out actual, out remote);
            return actual == target && output == expectedOutput;
        }

        private IEnumerable<int> BeltNeighbors(int entity)
        {
            if (entity <= 0 || factory.entityPool[entity].beltId <= 0) yield break;
            var traffic = factory.cargoTraffic;
            var b = traffic.beltPool[factory.entityPool[entity].beltId];
            foreach (int other in new[] { b.outputId, -b.backInputId, -b.leftInputId, -b.rightInputId })
            {
                if (other == 0) continue;
                int index = Math.Abs(other);
                if (index < traffic.beltCursor && traffic.beltPool[index].id == index)
                    yield return Math.Sign(other) * traffic.beltPool[index].entityId;
            }
        }

        private bool PlannedBelt(int i, int signedOther, Dictionary<int,int> indices)
        {
            var part = current.Parts[i];
            int other = Math.Abs(signedOther), j;
            BuildPreview neighbor = indices.TryGetValue(other, out j) ? current.Parts[j] : null;
            return signedOther > 0 ? (neighbor == null ? part.outputObjId == other : part.output == neighbor || neighbor.input == part) :
                (neighbor == null ? part.inputObjId == other : part.input == neighbor || neighbor.output == part);
        }

        private static bool ArmMatches(SavedWork current, int i, InserterComponent arm, Dictionary<BuildPreview,int> owners = null)
        {
            var p = current.Parts[i];
            int from = EndpointOwner(current, p.input, p.inputObjId, owners);
            int to = EndpointOwner(current, p.output, p.outputObjId, owners);
            return (arm.pickTarget==from || from==-1 && p.input!=null && !current.Issued[Array.IndexOf(current.Parts,p.input)]) &&
                (arm.insertTarget==to || to==-1 && p.output!=null && !current.Issued[Array.IndexOf(current.Parts,p.output)]);
        }

        private bool PlannedConnection(int i, int slot, bool output, int other, int otherSlot, Dictionary<int,int> indices)
        {
            var p = current.Parts[i];
            int j;
            BuildPreview q = indices.TryGetValue(other, out j) ? current.Parts[j] : null;
            if (output && p.item.ID==2313)
                return ConstructionClearance.SprayLink(factory,p,current.Owners[i],slot,other,otherSlot);
            if (output)
            {
                if ((q == null ? p.output == null && p.outputObjId == other : p.output == q) &&
                    (p.outputFromSlot == slot || p.outputFromSlot < 0) && (p.outputToSlot == otherSlot || p.outputToSlot < 0)) return true;
                return q != null && q.input == p && (q.inputFromSlot == slot || q.inputFromSlot < 0) && (q.inputToSlot == otherSlot || q.inputToSlot < 0);
            }
            if ((q == null ? p.input == null && p.inputObjId == other : p.input == q) &&
                (p.inputToSlot == slot || p.inputToSlot < 0) && (p.inputFromSlot == otherSlot || p.inputFromSlot < 0)) return true;
            return q != null && q.output == p && (q.outputToSlot == slot || q.outputToSlot < 0) && (q.outputFromSlot == otherSlot || q.outputFromSlot < 0);
        }

        private int watchGhost;
        private void RetryRecovery(bool stop)
        {
            if(current==null || Complete || Travelling) return;
            nextTick=GameMain.gameTick;
            if(walk!=null) { walk.Dispose(); walk=null; }
            walkingToGhost=useFullReachForGhost=0;
            if(!stop) return;
            // Leave all paid IDs and the resume flag in Jobs. Only an
            // already retiring project may enter the salvage queue.
            current.RetryCharge=nextTick+3600;
            world.Held.Add(current);
            if(!salvage) world.ResumeBuild.Add(current);
            if(builder!=null) { builder.Dispose(); builder=null; }
            if(expedition!=null) { expedition.Dispose(); expedition=null; }
            if(charging!=null) { charging.Dispose(); charging=null; }
            current=null; salvage=false;
            Complete=singleProject || !PendingAt(game,factory.planet.id);
        }

        public void Tick()
        {
            if(JobWatch.Sample!=null && current!=null)
            {
                var sample=JobWatch.Sample;
                sample.Note(current,"ConstructionRecovery",salvage ? "salvage" : charging!=null ? "charge" :
                    builder!=null ? "build" : "resume",current.StockItem,salvageIndex,RetryRecovery);
                sample.Add(walkingToGhost); sample.Add(watchGhost);
                if(Travelling) sample.Moving();
            }
            if (Complete || GameMain.isPaused || GameMain.gameTick < nextTick) return;
            nextTick = GameMain.gameTick + 6;
            if (charging != null)
            {
                charging.Tick();
                Status = "저장된 축전지 랙 · " + charging.Status;
                if (charging.Parked)
                {
                    charging.Dispose(); charging=null; current=null;
                    return;
                }
                if (charging.Complete) { charging.Dispose(); charging = null; resumed++; EndProject(); }
                return;
            }
            if (expedition != null)
            {
                expedition.Tick(); Status = expedition.Status;
                if (expedition.Complete)
                {
                    builder.ResumeAfterExpedition(RemoteProcurement.Outlet(expedition));
                    expedition.Dispose(); expedition = null;
                }
                return;
            }
            if (game != GameMain.data || player != AutomationActor.Current || player.factory != factory)
                throw new InvalidOperationException("미완성 공장이 있는 행성이 바뀌었습니다.");
            if (walk != null)
            {
                try
                {
                    bool delivered = walkingToGhost < 0 && Array.IndexOf(current.Owners, walkingToGhost) < 0;
                    if ((!delivered || player.movementState != EMovementState.Walk) && walk.Advance(GameMain.gameTick)) return;
                }
                catch (SurfaceRouteUnavailable)
                {
                    if (!salvage && world.Order != null && world.Order.RepairTerminal && current == world.Order.Terminal)
                    {
                        walk.Dispose(); walk = null; BeginSalvage(); return;
                    }
                    if (walkingToGhost == 0 || useFullReachForGhost == walkingToGhost) throw;
                    useFullReachForGhost = walkingToGhost;
                }
                walk.Dispose(); walk = null;
                walkingToGhost = 0;
            }
            if (builder != null)
            {
                try { builder.Tick(); }
                catch (SupplyShortage need)
                {
                    expedition = RemoteProcurement.Start(need.Item, need.Needed, FactoryStock.In(factory), need.Outstanding, need.Inlet, need.BeltQuantity);
                    Status = expedition.Status; return;
                }
                catch (ProductionSiteUnavailable) { builder.Dispose(); builder = null; BeginSalvage(); return; }
                catch (InvalidOperationException)
                {
                    if (Intact()) throw;
                    builder.Dispose(); builder = null; BeginSalvage(); return;
                }
                Status = "중단된 공장 이어짓기 · " + builder.Status;
                if (builder.Complete) { builder.Dispose(); builder = null; resumed++; EndProject(); }
                return;
            }
            if (current == null)
            {
                current = world.Jobs.LastOrDefault(j => j.Planet == factory.planet.id &&
                    !j.OverlapsBuiltEntity && j.RetryCharge<=GameMain.gameTick && !world.Held.Contains(j) && !deferred.Contains(j));
                if (current == null)
                {
                    Complete = true;
                    Status = string.Format("미완성 공장 확인 완료 · 이어지은 작업 {0}건 · 설비 {1}개 회수 · 연결·재고가 있는 설비 {2}개 보존", resumed, removed, retained);
                    return;
                }
            }
            // An older companion could mark a whole working layout for
            // recovery after a single blocked, never-issued sorter.
            if (current.Retiring && !salvage && !TryRestoreSorterLayout()) BeginSalvage();
            if (salvage) { SalvageOne(); return; }
            if (current.ChargeItem != 0)
            {
                charging = BatteryCharge.ResumeRack(current);
                return;
            }
            if (world.Order != null && world.Order.Terminal == current &&
                (world.Order.RepairTerminal || world.Order.HasAllParts(factory)))
            {
                if (world.Order.RepairTerminal && !current.Resume || !world.Order.HasAllParts(factory)) { BeginSalvage(); return; }
                if (RequiredConnections(factory, current)) { EndProject(); return; }
                world.Order.RepairTerminal = true;
                current.Resume = true;
                Vector3 point;
                var repair = NextLinkRepair(out point);
                if (repair == null) { BeginSalvage(); return; }
                Status = "기존 최종 라인의 빈 연결을 원래 포트에 복구하는 중";
                try
                {
                    if (!Approach(point, Math.Min(8f, Math.Max(2f, player.mecha.buildArea - 2)))) return;
                    if (!repair()) BeginSalvage();
                    else FactoryStock.Changed(factory);
                }
                catch (SurfaceRouteUnavailable) { BeginSalvage(); }
                return;
            }
            // A partially issued job that depends on a lost supply or station port
            // will be replanned. Cancel its paid prebuilds before sending drones.
            if (!current.PaidOnly && (!Intact() || !current.Resume && !current.Issued.All(v => v))) { BeginSalvage(); return; }
            int pending = NearestPaidPrebuild();
            if (pending >= 0)
            {
                watchGhost=current.Owners[pending];
                Status = "이미 지불한 건설 예정지에 드론 파견 대기 · " + current.Parts[pending].item.name;
                if (!player.mecha.constructionModule.droneEnabled || !player.mecha.constructionModule.droneConstructEnabled)
                { Status += " · 건설 드론 활성화 대기"; return; }
                if (player.mecha.coreEnergy < player.mecha.coreEnergyCap * 0.3) ReactorFuel.LoadForTravel(player);
                var part = current.Parts[pending];
                float reach = Math.Max(1f, player.mecha.buildArea - 1f);
                if (current.Owners[pending] != useFullReachForGhost && ConstructionWorksite.WorkClose(part))
                    reach = Math.Min(reach, ConstructionWorksite.CloseRange(part));
                if (!Approach(part.lpos, reach)) walkingToGhost = current.Owners[pending];
                return;
            }
            if (current.PaidOnly) { EndProject(); return; }
            if (current.Resume)
            {
                if (player.currentOrder != null || player.navigation.navigating || player.inhandItemId != 0 ||
                    player.controller.actionBuild.active || player.movementState != EMovementState.Walk)
                { Status = "현재 이동·건설 명령이 끝나면 미완성 공장을 이어짓습니다."; return; }
                try { builder = AutoBuilder.ResumeSaved(current); }
                catch (ProductionSiteUnavailable) { BeginSalvage(); return; }
                Status = "중단된 공장의 남은 설비·벨트 연결 중";
                return;
            }
            EndProject();
        }

        private void BeginSalvage()
        {
            salvage = true;
            if (world.Order != null && world.Order.Terminal == current) world.Order.RepairTerminal = true;
            current.Resume = false;
            current.Retiring = !current.PaidOnly;
            salvageIndex = current.Parts.Length;
            salvageAfter=0;
            keep = new HashSet<int>();
            Status = "배치가 바뀐 미완성 공장의 자재 회수 중";
        }

        private int NearestPaidPrebuild()
        {
            int nearest = -1;
            float best = float.PositiveInfinity;
            Vector3 here = player.position;
            for (int i = 0; i < current.Owners.Length; i++)
            {
                if (current.Owners[i] >= 0 || current.PaidOnly && !Matches(factory, current.Owners[i], current.Parts[i])) continue;
                float distance = (current.Parts[i].lpos - here).sqrMagnitude;
                if (distance < best) { nearest = i; best = distance; }
            }
            return nearest;
        }

        private bool Approach(Vector3 pos, float range)
        {
            if ((pos - player.position).sqrMagnitude <= range * range) return true;
            if (player.currentOrder != null || player.navigation.hasTask || player.movementState != EMovementState.Walk) return false;
            walk = SurfaceWalk.BeginApproach(player, pos, Math.Min(5f, range / 2), range);
            return false;
        }

        private void SalvageOne()
        {
            ProtectConnected();
            while (salvageIndex > 0)
            {
                int i = salvageIndex - 1;
                int id = current.Owners[i];
                if (!current.Issued[i] || !Matches(factory, id, current.Parts[i]))
                { salvageIndex--; continue; }
                // Return an issued companion ghost before Finished drops its receipt.
                if (keep.Contains(id) && !(id<0 && current.ByCompanion && CompanionConstruction.Owned(factory,-id) &&
                    factory.prebuildPool[-id].itemRequired==0)) { salvageIndex--; retained++; continue; }
                Status = current.Parts[i].item.name+" 설치 경로 개선 중 · 배치가 바뀐 미완성 설비 회수";
                var tool = NativeConstruction.RecoveryTool(player,factory);
                if(AutomationActor.IsCompanion && tool==null)
                {
                    world.Held.Add(current);
                    Status="미완성 설비 보존 · 현지에서 회수할 수 있을 때까지 생산·연구 계속";
                    current=null;
                    salvage=false;
                    Complete=singleProject || !PendingAt(game,factory.planet.id);
                    return;
                }
                if (!Approach(current.Parts[i].lpos, Math.Max(2f, player.mecha.buildArea - 3))) return;
                if (tool == null) { Status = "미완성 설비 보존 · 현지 회수 도구 연결 확인 중"; return; }
                if(RemoteIndustry.Current!=null)
                {
                    if(salvageAfter==0) salvageAfter=GameMain.gameTick+90;
                    RemoteIndustry.Current.Workshops.RecoveryNotice(Status);
                    if(GameMain.gameTick<salvageAfter) return;
                }
                int amount = tool.ObjectAssetValue(id);
                if (amount > 0 && !HasRoom(current.Parts[i].item.ID, amount))
                {
                    if(!AutomationActor.IsCompanion)
                        throw new InvalidOperationException("미완성 설비 회수에 필요한 가방 공간이 부족합니다. " + current.Parts[i].item.name);
                    var routes=RemoteIndustry.Current==null ? null : RemoteIndustry.Current.LocalRoutes;
                    if(routes!=null && routes.Blocks!=null) routes.Blocks.RefundBlocked(factory,player);
                    else CompanionNews.Tell("bag.full");
                    current.RetryCharge=GameMain.gameTick+3600;
                    world.Held.Add(current);
                    Status="가방이 가득 차서 회수는 1분 뒤에 다시 시도합니다.";
                    current=null;
                    salvage=false;
                    Complete=singleProject || !PendingAt(game,factory.planet.id);
                    return;
                }
                if (!tool.DoDismantleObject(id))
                    throw new InvalidOperationException("게임이 미완성 설비 회수를 거절했습니다. " + current.Parts[i].item.name);
                current.Owners[i] = 0;
                removed++;
                salvageIndex--;
                return;
            }
            EndProject();
        }

        private bool HasRoom(int item, int count)
        {
            var bag = player.package;
            var room = new StorageComponent(bag.size) { bans = bag.bans };
            try
            {
                Array.Copy(bag.grids, room.grids, bag.size);
                int rest;
                return room.AddItemStacked(item, count, 0, out rest) == count;
            }
            finally { room.Free(); }
        }

        private void ProtectConnected()
        {
            // Without the arm graph, no paid part is known to be safe to remove.
            var system = factory.factorySystem;
            if (system == null || system.inserterPool == null || system.inserterCursor > system.inserterPool.Length)
            {
                keep.UnionWith(current.Owners);
                return;
            }
            var indices = Enumerable.Range(0, current.Parts.Length).Where(i => current.Issued[i] && Matches(factory, current.Owners[i], current.Parts[i]))
                .ToDictionary(i => current.Owners[i]);
            var graph = indices.Keys.ToDictionary(x => x, x => new HashSet<int>());
            Action<int,int> link = (id, other) =>
            {
                if (other == 0 || !graph.ContainsKey(id)) return;
                if (graph.ContainsKey(other)) { graph[id].Add(other); graph[other].Add(id); }
                else keep.Add(id);
            };
            foreach (int id in graph.Keys)
            {
                for (int slot = 0; slot < 16; slot++)
                {
                    bool output; int other, remote;
                    factory.ReadObjectConn(id, slot, out output, out other, out remote);
                    link(id, other);
                    if (other != 0 && !PlannedConnection(indices[id], slot, output, other, remote, indices)) keep.Add(id);
                }
                if (id < 0) continue;
                var e = factory.entityPool[id];
                foreach (var other in BeltNeighbors(id))
                {
                    link(id, Math.Abs(other));
                    if (!PlannedBelt(indices[id], other, indices)) keep.Add(id);
                }
                if (e.storageId > 0 && !factory.factoryStorage.storagePool[e.storageId].isEmpty || e.stationId > 0 ||
                    e.tankId > 0 && factory.factoryStorage.tankPool[e.tankId].fluidCount > 0) keep.Add(id);
                if (e.inserterId > 0 && factory.factorySystem.inserterPool[e.inserterId].itemCount > 0) keep.Add(id);
                if (e.beltId > 0)
                {
                    var belt = factory.cargoTraffic.beltPool[e.beltId];
                    var path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
                    for (int k = Math.Max(0, belt.segIndex); path != null && k < Math.Min(path.pathLength, belt.segIndex + belt.segLength); k++)
                    {
                        Cargo cargo; int cargoId, offset;
                        if (path.GetCargoAtIndex(k, out cargo, out cargoId, out offset)) { keep.Add(id); break; }
                    }
                }
                if (HasProductionInProgress(e)) keep.Add(id);
                if (e.powerNodeId > 0)
                {
                    var power = factory.powerSystem;
                    if (power == null || power.nodePool == null || e.powerNodeId >= power.nodePool.Length)
                    { keep.Add(id); continue; }
                    int net = power.nodePool[e.powerNodeId].networkId;
                    if (net > 0 && (power.netPool == null || net >= power.netPool.Length || power.netPool[net] == null ||
                        power.netPool[net].consumers == null || power.consumerPool == null ||
                        power.netPool[net].consumers.Any(pc => pc <= 0 || pc >= power.consumerPool.Length ||
                            !graph.ContainsKey(power.consumerPool[pc].entityId)))) keep.Add(id);
                }
            }
            foreach (var arm in system.inserterPool.Take(system.inserterCursor))
            {
                if (arm.id <= 0) continue;
                int row;
                if (indices.TryGetValue(arm.entityId, out row) && !ArmMatches(current, row, arm)) keep.Add(arm.entityId);
                link(arm.pickTarget, arm.entityId); link(arm.insertTarget, arm.entityId);
                link(arm.entityId, arm.pickTarget); link(arm.entityId, arm.insertTarget);
            }
            var open = new Queue<int>(keep.Where(graph.ContainsKey));
            while (open.Count > 0)
                foreach (int next in graph[open.Dequeue()]) if (keep.Add(next)) open.Enqueue(next);
        }

        private bool HasProductionInProgress(EntityData e)
        {
            var system = factory.factorySystem;
            if (e.assemblerId > 0)
            {
                var machine = system.assemblerPool[e.assemblerId];
                return machine.replicating || machine.time > 0 || machine.extraTime > 0 ||
                    HasItems(machine.served) || HasItems(machine.produced);
            }
            if (e.labId > 0)
            {
                var lab = system.labPool[e.labId];
                return lab.replicating || lab.time > 0 || lab.extraTime > 0 || lab.hashBytes > 0 ||
                    lab.extraHashBytes > 0 || HasItems(lab.served) || HasItems(lab.produced) || HasItems(lab.matrixServed);
            }
            if (e.minerId > 0) return system.minerPool[e.minerId].productCount > 0;
            if (e.siloId > 0) return system.siloPool[e.siloId].bulletCount > 0 || system.siloPool[e.siloId].time > 0;
            if (e.ejectorId > 0) return system.ejectorPool[e.ejectorId].bulletCount > 0 || system.ejectorPool[e.ejectorId].time > 0;
            if (e.fractionatorId > 0)
            {
                var machine = system.fractionatorPool[e.fractionatorId];
                return machine.fluidInputCount > 0 || machine.fluidOutputCount > 0 || machine.productOutputCount > 0;
            }
            var power = factory.powerSystem;
            if (e.powerGenId > 0)
            {
                var gen = power.genPool[e.powerGenId];
                return gen.fuelCount > 0 || gen.fuelEnergy > 0 || gen.catalystCount > 0 || gen.catalystPoint > 0 || gen.productCount > 0;
            }
            if (e.powerAccId > 0) return power.accPool[e.powerAccId].curEnergy > 0;
            if (e.powerExcId > 0)
            {
                var exchanger = power.excPool[e.powerExcId];
                return exchanger.emptyCount > 0 || exchanger.fullCount > 0 || exchanger.currPoolEnergy > 0;
            }
            return false;
        }

        private static bool HasItems(int[] items) { return items != null && Array.Exists(items, n => n > 0); }

        private void EndProject()
        {
            if (world.Order != null && world.Order.Terminal == current)
            {
                if (salvage) world.Order.Terminal = null;
                world.Order.RepairTerminal = false;
            }
            var industry=RemoteIndustry.Current;
            if (current!=null && current.ByCompanion && (salvage || !current.Retiring) && !current.PaidOnly)
            {
                int[] flags;
                int use=purposes.TryGetValue(current,out flags) ? flags[0] :
                    current.Parts.Any(p=>p.desc.isLab && p.recipeId>0) || current.StockItem>=6001 && current.StockItem<=6006 ? 1 : 0;
                FactoryStock.RecordStanding(factory,current,(use&1)!=0,salvage);
                if((use&2)!=0) FactoryStock.RecordProcess(factory,current);
                if((use&4)!=0) FactoryStock.PowerPath(factory,current);
                if((use&8)!=0) FactoryStock.NoteIgnition(factory,current);
                if(industry!=null && !salvage) industry.Wind.Record(factory,current);
                Debug.Log("DSP Layout Planner site search: recovered parts booked count="+
                    current.Owners.Count(id=>FactoryStock.Generation(factory,id)>0)+" job="+current.Name+" flags="+use);
                bool hubJob=current.Name=="공동 생산용 물류 기지" || current.Name=="행성 물류 기지 건설" ||
                    (use&16)!=0 || PlanetaryFreight.BlockWorks.ImportRow(current.Name);
                bool registered=false;
                if(industry!=null && (hubJob || flags==null))
                    foreach(int id in current.Owners)
                    {
                        if(FactoryStock.Generation(factory,id)<=0 || factory.entityPool[id].protoId!=2104) continue;
                        try
                        {
                            var h=factory.transport.GetStationComponent(factory.entityPool[id].stationId);
                            if(h==null || h.entityId!=id || h.storage==null || !hubJob && !industry.Owns(factory.planet,h) ||
                                h.storage.Any(s=>s.itemId!=0)) continue;
                            industry.RegisterHub(factory,h); registered=true;
                            Debug.Log("DSP Layout Planner site search: recovered hub registered id="+h.id);
                            ImportStationPower.Commission(factory,h);
                        }
                        catch(Exception ex) { BlockRecord.Drop("recovered hub "+ex.Message); }
                    }
                var launch=industry==null ? null : industry.Launch ?? industry.SetAside;
                if(launch!=null && launch.Pinned) launch.Recovered(factory,current);
                if(flags==null && use==0 && !registered && (launch==null || !launch.Pinned ||
                    !current.Parts.Any(p=>p.desc.isSilo || p.desc.isEjector)))
                    Debug.Log("DSP Layout Planner site search: recovered ordinary job="+current.Name);
            }
            Finished(game, current);
            FactoryStock.Changed(factory);
            walkingToGhost = useFullReachForGhost = 0;
            current = null; salvage = false;
            if (singleProject) Complete = true;
        }

        public void Dispose()
        {
            if (charging != null) charging.Dispose();
            if (expedition != null) expedition.Dispose();
            if (walk != null) walk.Dispose();
            if (builder != null) builder.Dispose();
        }
    }
}
