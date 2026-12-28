using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The regular construction ledger owns paid objects. This record retains the plant's
    // footprint and the remaining power sites across waves. It never owns an external port.
    internal static class FactoryGridCheckpoint
    {
        private sealed class Entry
        {
            internal int Planet, Recipe;
            internal bool Loaded;
            internal StagedPowerRequired Plan;
        }

        private static readonly ConditionalWeakTable<GameData, List<Entry>> projects =
            new ConditionalWeakTable<GameData, List<Entry>>();

        internal static SiteConflict.Evidence Observe(PlanetFactory factory, StagedPowerRequired plan, int recipe)
        {
            var points=plan.Site.Production.Concat(plan.Power).Select(p=>p.lpos).Distinct().ToArray();
            return new SiteConflict.Evidence(factory,new SiteFailure(PhaseADecisions.Failure.NoPower,
                recipe,plan.Site.Product,1,0,plan.Site.Grid,plan.Power.Select(p=>p.item.ID)),points);
        }

        internal static void Remember(PlanetFactory factory, int recipe, StagedPowerRequired plan)
        {
            var entries = projects.GetOrCreateValue(factory.gameData);
            entries.RemoveAll(e => e.Planet == factory.planet.id && e.Recipe == recipe && e.Plan.Site.Product == plan.Site.Product);
            entries.Add(new Entry { Planet = factory.planet.id, Recipe = recipe, Plan = plan });
        }

        internal static void Forget(PlanetFactory factory, StagedPowerRequired plan)
        {
            List<Entry> entries;
            if (projects.TryGetValue(factory.gameData, out entries)) entries.RemoveAll(e => e.Plan == plan);
        }

        internal static void Cancel(GameData game, List<SavedWork> jobs)
        {
            List<Entry> entries;
            if (!projects.TryGetValue(game, out entries)) return;
            foreach (var job in jobs.ToArray())
            {
                bool partOfGrid = entries.Any(e => e.Planet == job.Planet && (
                    job.Parts.All(p => p.desc.isPowerNode && e.Plan.Power.Any(node => SameSite(p, node))) ||
                    job.Parts.Any(p => p.desc.isAssembler && p.recipeId == e.Recipe && e.Plan.Site.Production.Any(machine => SameSite(p, machine)))));
                if (!partOfGrid) continue;
                if (!RetainPaid(game, job)) jobs.Remove(job);
            }
            projects.Remove(game);
        }

        internal static bool RetainPaid(GameData game, SavedWork job)
        {
            int[] keep = Enumerable.Range(0, job.Parts.Length).Where(i => job.Issued[i] && job.Owners[i] != 0).ToArray();
            if (keep.Length == 0) { ConstructionRecovery.Finished(game, job); return false; }
            // Keep only receipts. A later recovery must never replay the rejected layout.
            if (job.BlockedPartNumber > 0)
            {
                job.BlockedPartNumber = Array.IndexOf(keep, job.BlockedPartNumber - 1) + 1;
                job.OverlapsBuiltEntity = job.BlockedPartNumber > 0;
            }
            job.Parts = keep.Select(i => Footprint(job.Parts[i])).ToArray();
            job.Owners = keep.Select(i => job.Owners[i]).ToArray();
            job.Issued = keep.Select(i => true).ToArray();
            job.ExternalInProto = new int[keep.Length]; job.ExternalOutProto = new int[keep.Length];
            job.ExternalInPos = new Vector3[keep.Length]; job.ExternalOutPos = new Vector3[keep.Length];
            job.StockIndex = -1; job.StockItem = 0; job.StockRate = 0; job.Resume = false; job.PaidOnly = true;
            // A pending drone claim holds the original index into this exact SavedWork.
            for (int i = 0; i < keep.Length; i++)
                if (keep[i] != i) CompanionConstruction.Record(game, job, i, false);
            return true;
        }

        private static bool SameSite(BuildPreview a, BuildPreview b)
        {
            return a.item.ID == b.item.ID && (a.lpos - b.lpos).sqrMagnitude < 0.0025f;
        }

        private static bool PlacedAssembler(PlanetFactory factory,int recipe,BuildPreview machine)
        {
            var sys=factory.factorySystem;
            for(int i=1;i<sys.assemblerCursor && i<sys.assemblerPool.Length;i++)
            {
                var a=sys.assemblerPool[i];
                int id=a.entityId;
                if(a.id!=i || a.recipeId!=recipe || id<=0 || id>=factory.entityCursor || id>=factory.entityPool.Length) continue;
                var e=factory.entityPool[id];
                if(e.id==id && e.assemblerId==i && e.protoId==machine.item.ID && (e.pos-machine.lpos).sqrMagnitude<.05f) return true;
            }
            return false;
        }

        internal static StagedPowerRequired Find(PlanetFactory factory, int recipe, int product)
        {
            List<Entry> entries;
            if (!projects.TryGetValue(factory.gameData, out entries)) return null;
            var entry = entries.FirstOrDefault(e => e.Loaded && e.Planet == factory.planet.id && e.Recipe == recipe && e.Plan.Site.Product == product);
            if (entry == null || factory.entityPool == null || factory.factorySystem == null ||
                factory.factorySystem.assemblerPool == null) return null;
            entry.Loaded = false;
            var machines = entry.Plan.Site.Production.Where(p => p.desc.isAssembler && p.recipeId == recipe);
            if (machines.Any(p => PlacedAssembler(factory,recipe,p)))
            {
                entries.Remove(entry);
                return null;
            }
            return entry.Plan;
        }

        private static BuildPreview Footprint(BuildPreview p)
        {
            return new BuildPreview { item = p.item, desc = p.desc, lpos = p.lpos, lpos2 = p.lpos2,
                lrot = p.lrot, lrot2 = p.lrot2, recipeId = p.recipeId, filterId = p.filterId, tilt = p.tilt,
                parameters = p.parameters == null ? new int[0] : (int[])p.parameters.Clone(), paramCount = p.paramCount };
        }

        internal static byte[] Wrap(GameData game, byte[] old, bool automatic)
        {
            List<Entry> entries;
            if (!automatic || !projects.TryGetValue(game, out entries) || entries.Count == 0) return old;
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Write((byte)4); w.Write(old[1]); w.Write(old.Length); w.Write(old); w.Write(entries.Count);
                foreach (var e in entries)
                {
                    var site = e.Plan.Site;
                    w.Write(e.Recipe); w.Write(site.Product); w.Write(site.Turn); w.Write(site.Reach);
                    w.Write(site.Center.x); w.Write(site.Center.y); w.Write(site.Center.z); w.Write(e.Plan.Power.Length);
                    var rows = e.Plan.Power.Concat(site.Production).Select(Footprint).ToArray();
                    var bytes = ConstructionLedger.Write(new[] { new SavedWork { Name = "공장 전력망", Planet = e.Planet,
                        Parts = rows, Stand = site.Stand, StockIndex = -1 } });
                    w.Write(bytes.Length); w.Write(bytes);
                }
                return stream.ToArray();
            }
        }

        private static byte[] Block(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            if (size < 2 || size > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("잘못된 전력망 작업 기록입니다.");
            return reader.ReadBytes(size);
        }

        private static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

        internal static bool Restore(GameData game, byte[] payload)
        {
            projects.Remove(game);
            if (payload == null || payload.Length == 0 || payload[0] != 4) return false;
            using (var reader = new BinaryReader(new MemoryStream(payload)))
            {
                reader.ReadByte(); int flags = reader.ReadByte();
                var old = Block(reader);
                if ((old[0] != 1 && old[0] != 3 && old[0] != 5) || old[1] != flags) throw new InvalidDataException("잘못된 전력망 캠페인 서명입니다.");
                int count = reader.ReadInt32();
                if (count < 1 || count > 2048) throw new InvalidDataException("잘못된 저장 전력망 수입니다.");
                var entries = new List<Entry>(count);
                for (int i = 0; i < count; i++)
                {
                    int recipe = reader.ReadInt32(), product = reader.ReadInt32(), turn = reader.ReadInt32();
                    float reach = reader.ReadSingle();
                    var center = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    int bank = reader.ReadInt32();
                    var rows = ConstructionLedger.Read(Block(reader));
                    var make = LDB.recipes.Select(recipe);
                    if (rows.Count != 1 || make == null || !make.Results.Contains(product) || turn < 0 || turn > 3 ||
                        !Finite(reach) || reach <= 0 || !Finite(center.sqrMagnitude) || center.sqrMagnitude < 1 ||
                        bank < 1 || bank >= rows[0].Parts.Length || !rows[0].Parts.Take(bank).All(p => p.desc.isPowerNode))
                        throw new InvalidDataException("저장된 전력망과 공장 부지를 확인할 수 없습니다.");
                    var saved = rows[0];
                    var site = new FactoryPowerSite { Product = product, Turn = turn, Reach = reach, Center = center,
                        Stand = saved.Stand, Production = saved.Parts.Skip(bank).ToArray() };
                    entries.Add(new Entry { Planet = saved.Planet, Recipe = recipe, Loaded = true,
                        Plan = new StagedPowerRequired(site, saved.Parts.Take(bank).ToArray()) });
                }
                if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("전력망 작업 기록에 잉여 데이터가 있습니다.");
                ConstructionRecovery.Loaded(game, old);
                projects.Add(game, entries);
                return true;
            }
        }
    }
}
