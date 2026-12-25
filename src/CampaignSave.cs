using System;
using System.IO;
using System.Security.Cryptography;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class CampaignSave
    {
#if COMPANION_ONLY
        private const string Folder = "DspCompanion";
#else
        private const string Folder = "DspLayoutPlanner";
#endif
        private const int Magic = 0x4B574C44;
        private const int Version = 1;
        private const int DigestSize = 32;
        private const int MaxPayload = 64 * 1024 * 1024;
        private static readonly object FileLock = new object();
        private static Func<GameData, byte[]> capture;
        private static Action<GameData, byte[]> loaded;

        internal static void Install(Harmony harmony, Func<GameData, byte[]> onCapture, Action<GameData, byte[]> onLoaded)
        {
            capture = onCapture;
            loaded = onLoaded;
            harmony.PatchAll(typeof(SaveHook));
            harmony.PatchAll(typeof(LoadHook));
            harmony.PatchAll(typeof(NewGameHook));
            harmony.PatchAll(typeof(KillHook));
            harmony.PatchAll(typeof(EntityAllocationHook));
            harmony.PatchAll(typeof(PrebuildAllocationHook));
            ConstructionClearance.Install(harmony);
            harmony.PatchAll(typeof(LandChanged));
            harmony.PatchAll(typeof(VeinsChanged));
            GroundHooksInstalled = true;
        }

        internal static bool GroundHooksInstalled { get; private set; }

        internal static string Notice;
        private static int warnings;
        [ThreadStatic] private static string reading;
        private static readonly System.Collections.Generic.HashSet<string> protectedFiles =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private sealed class Snapshot
        {
            internal int Warnings;
            internal GameData Game;
            internal byte[] Payload;
        }

        [HarmonyPatch(typeof(GameSave), "SaveCurrentGame")]
        private static class SaveHook
        {
            private static void Prefix(out Snapshot __state)
            {
                __state = null;
                GameData game = GameMain.data;
                if (game == null || capture == null) return;
                try { __state = new Snapshot { Game = game, Warnings = warnings, Payload = capture(game) }; }
                catch (Exception ex) { Warn("capture", ex); }
            }

            private static void Postfix(string saveName, bool __result, Snapshot __state)
            {
                if (!__result || __state == null || !ReferenceEquals(GameMain.data, __state.Game)) return;
                try
                {
                    Store(GameConfig.gameSaveFolder, GameSave.SavePath(saveName), __state.Payload);
                    if(warnings==__state.Warnings) Notice=null;
                }
                catch (Exception ex) { Warn("save", ex); }
            }
        }

        [HarmonyPatch(typeof(GameSave), "LoadCurrentGame")]
        private static class LoadHook
        {
            private static void Postfix(string saveName, bool __result)
            {
                if (!__result || GameMain.data == null) return;
                GameData game = GameMain.data;
                byte[] payload = null;
                reading=null; Notice=null;
                try { payload = ReadRecord(GameConfig.gameSaveFolder, GameSave.SavePath(saveName)); }
                catch (Exception ex) { Warn("read", ex); }
                try { Deliver(game, payload); }
                finally { reading=null; }
            }
        }

        [HarmonyPatch(typeof(GameData), "NewGame")]
        private static class NewGameHook
        {
            private static void Postfix(GameData __instance, bool __result)
            {
                if (!__result || !ReferenceEquals(__instance, GameMain.data)) return;
                Notice=null;
                Deliver(__instance, null);
            }
        }

        [HarmonyPatch(typeof(PlanetData), "UpdateDirtyMeshes")]
        private static class LandChanged
        {
            private static void Postfix(PlanetData __instance,bool __result)
            {
                if(__result) GroundNews.Landscape(__instance.factory);
            }
        }

        [HarmonyPatch(typeof(PlanetFactory), "AddVeinData")]
        private static class VeinsChanged
        {
            private static void Postfix(PlanetFactory __instance) { GroundNews.Landscape(__instance); }
        }

        [HarmonyPatch(typeof(PlanetFactory), "BeforeKillObject")]
        private static class KillHook
        {
            private static void Prefix(PlanetFactory __instance, int objId)
            {
                ConstructionRecovery.Invalidate(__instance, objId, true);
            }
        }

        // Both pool allocators return a positive slot before build notifications.
        // Forget its old occupant even if a removal bypassed native dismantle or
        // combat events. A normal build allocates the entity while its negative
        // prebuild still belongs to the plan, then OnBuildEntity transfers it.
        [HarmonyPatch(typeof(PlanetFactory), "AddEntityData")]
        private static class EntityAllocationHook
        {
            private static void Postfix(PlanetFactory __instance, int __result)
            {
                if (__result > 0)
                {
                    RemoteMineSite.Allocated(__instance,__result);
                    ConstructionRecovery.Invalidate(__instance, __result);
                }
            }
        }

        [HarmonyPatch(typeof(PlanetFactory), "AddPrebuildData")]
        private static class PrebuildAllocationHook
        {
            private static void Postfix(PlanetFactory __instance, int __result)
            {
                if (__result > 0) ConstructionRecovery.Invalidate(__instance, -__result);
            }
        }

        private static void Deliver(GameData game, byte[] payload)
        {
            SearchBudget.Reset();
            try { if (loaded != null) loaded(game, payload); }
            catch (Exception ex) { Warn("restore", ex); }
        }

        internal static void Warn(string operation, Exception error)
        {
            ++warnings;
            Notice="동료 작업 기록 일부를 저장하거나 읽지 못했습니다.";
            if(reading!=null)
            {
                lock(FileLock)
                {
                    try
                    {
                        File.Copy(reading,reading+".bak",true);
                        protectedFiles.Remove(reading);
                        Notice="동료 기록을 읽지 못해 원본을 .bak 파일로 보관했습니다.";
                    }
                    catch(Exception)
                    {
                        protectedFiles.Add(reading);
                        Notice="동료 기록을 읽지 못해 원본 덮어쓰기를 막았습니다.";
                    }
                }
            }
            try { CompanionNews.Tell(reading!=null || operation=="read" || operation=="restore" ? "save.read" : "save.write"); } catch(Exception) { }
            try { Debug.LogWarning("[" + Folder + "] Construction checkpoint " + operation + " failed: " + error.Message); }
            catch(Exception) { }
        }

        // Sample both ends and the interior at 64 evenly spaced offsets.
        private static byte[] Fingerprint(string savePath)
        {
            using(var file=new FileStream(savePath,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess))
            using(var sha=SHA256.Create())
            {
                long length=file.Length;
                var header=BitConverter.GetBytes(length);
                sha.TransformBlock(header,0,header.Length,header,0);
                var buffer=new byte[65536];
                HashRange(file,sha,buffer,0,65536);
                HashRange(file,sha,buffer,Math.Max(0,length-65536),65536);
                long span=Math.Max(0,length-4096);
                for(int i=1;i<=64;i++)
                    HashRange(file,sha,buffer,span/65*i+span%65*i/65,4096);
                sha.TransformFinalBlock(buffer,0,0);
                return sha.Hash;
            }
        }

        private static void HashRange(FileStream file,SHA256 sha,byte[] buffer,long offset,int count)
        {
            file.Position=offset;
            count=(int)Math.Min(count,file.Length-offset);
            int read=0;
            while(read<count)
            {
                int n=file.Read(buffer,read,count-read);
                if(n==0) throw new EndOfStreamException();
                read+=n;
            }
            sha.TransformBlock(buffer,0,count,buffer,0);
        }

        private static byte[] FullFingerprint(string savePath)
        {
            using (var file = new FileStream(savePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan))
            using (var sha = SHA256.Create()) return sha.ComputeHash(file);
        }

        private static string RecordPath(string folder, byte[] digest)
        {
            return Path.Combine(folder, BitConverter.ToString(digest).Replace("-", "") + ".work");
        }

        internal static void Store(string saveRoot, string savePath, byte[] payload)
        {
            string folder = Path.Combine(saveRoot, Folder);
            if (payload == null && !Directory.Exists(folder)
#if COMPANION_ONLY
                && !Directory.Exists(Path.Combine(saveRoot,"DspLayoutPlanner"))
#endif
                ) return;
            if (payload != null && payload.Length > MaxPayload) throw new InvalidDataException("Construction checkpoint exceeds 64 MiB.");
            lock (FileLock)
            {
                byte[] digest = Fingerprint(savePath);
                string record = RecordPath(folder, digest);
                if(protectedFiles.Contains(record)) throw new IOException("Unreadable checkpoint protected");
                if (payload == null)
                {
                    var full=FullFingerprint(savePath);
                    if(protectedFiles.Contains(RecordPath(folder,full))) throw new IOException("Unreadable checkpoint protected");
                    if(Directory.Exists(folder))
                    {
                        File.Delete(record);
                        File.Delete(RecordPath(folder,full));
                    }
#if COMPANION_ONLY
                    string legacy=Path.Combine(saveRoot,"DspLayoutPlanner");
                    if(protectedFiles.Contains(RecordPath(legacy,digest)) || protectedFiles.Contains(RecordPath(legacy,full)))
                        throw new IOException("Unreadable checkpoint protected");
                    if(Directory.Exists(legacy))
                    {
                        File.Delete(RecordPath(legacy,digest));
                        File.Delete(RecordPath(legacy,full));
                    }
#endif
                    return;
                }
                Directory.CreateDirectory(folder);
                string pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new BinaryWriter(file))
                    using (var sha = SHA256.Create())
                    {
                        writer.Write(Magic);
                        writer.Write(Version);
                        writer.Write(digest);
                        writer.Write(sha.ComputeHash(payload));
                        writer.Write(payload.Length);
                        writer.Write(payload);
                        writer.Flush();
                        file.Flush(true);
                    }
                    if (File.Exists(record)) File.Replace(pending, record, null);
                    else File.Move(pending, record);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            }
        }

        internal static byte[] Read(string saveRoot, string savePath)
        {
            reading=null;
            try { return ReadRecord(saveRoot,savePath); }
            catch(Exception ex) { Warn("read",ex); throw; }
            finally { reading=null; }
        }

        private static byte[] ReadRecord(string saveRoot,string savePath)
        {
            string folder = Path.Combine(saveRoot, Folder);
#if COMPANION_ONLY
            string legacy = Path.Combine(saveRoot, "DspLayoutPlanner");
            if (!Directory.Exists(folder) && !Directory.Exists(legacy)) return null;
#else
            if (!Directory.Exists(folder)) return null;
#endif
            lock (FileLock)
            {
                byte[] digest = Fingerprint(savePath);
                string record = RecordPath(folder, digest);
#if COMPANION_ONLY
                if (!File.Exists(record)) record = RecordPath(legacy, digest);
#endif
                if (!File.Exists(record))
                {
                    digest=FullFingerprint(savePath);
                    record=RecordPath(folder,digest);
#if COMPANION_ONLY
                    if(!File.Exists(record)) record=RecordPath(legacy,digest);
#endif
                    if(!File.Exists(record)) return null;
                }
                reading=record;
                using (var file = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(file))
                using (var sha = SHA256.Create())
                {
                    if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version ||
                        !EqualDigest(reader.ReadBytes(DigestSize), digest))
                        throw new InvalidDataException("Construction checkpoint identity or format changed.");
                    byte[] expected = reader.ReadBytes(DigestSize);
                    int count = reader.ReadInt32();
                    if (count < 0 || count > MaxPayload || count != file.Length - file.Position)
                        throw new InvalidDataException("Construction checkpoint length changed.");
                    byte[] payload = reader.ReadBytes(count);
                    if (!EqualDigest(expected, sha.ComputeHash(payload)))
                        throw new InvalidDataException("Construction checkpoint is incomplete.");
                    return payload;
                }
            }
        }

        private static bool EqualDigest(byte[] left, byte[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }
    }
}
