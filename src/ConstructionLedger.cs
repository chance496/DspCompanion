using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class SavedWork
    {
        internal int Planet;
        internal string Name;
        internal Vector3 Stand;
        internal bool Resume, PaidOnly, Retiring, ByCompanion;
        internal bool OverlapsBuiltEntity, Invalidated; // live owner lost, distinct from a temporary obstruction
        // Runtime-only retry state. A zero index is reserved for a legacy
        // duplicate, which must never be completed automatically.
        internal int BlockedPartNumber;
        internal long NextClearanceCheck;
        internal long FogUntil;
        internal Dictionary<int,long> FogChecks;
        internal int StockItem, StockIndex = -1;
        internal double StockRate, MinimumPower = 1;
        // A positive pair identifies paid accumulator construction awaiting collection.
        internal int ChargeItem, ChargeGoal;
        internal long RetryCharge;
        internal HashSet<int> AdoptedSlots; // Part indices, saved alongside the job in SavePurposes.
        internal BuildPreview[] Parts;
        internal int[] Owners;
        internal bool[] Issued;
        internal int[] ExternalInProto, ExternalOutProto;
        internal Vector3[] ExternalInPos, ExternalOutPos;

        internal SavedWork WithSupplement(PlanetFactory f,BuildPreview[] parts)
        {
            if(parts.Length==Parts.Length) return this;
            var copy=(SavedWork)MemberwiseClone();
            var plan=AutoBuilder.BlockPlan(f,parts,Stand,Name);
            copy.Parts=parts;
            copy.Owners=new int[parts.Length]; Owners.CopyTo(copy.Owners,0);
            copy.Issued=new bool[parts.Length]; Issued.CopyTo(copy.Issued,0);
            copy.ExternalInProto=plan.ExternalInProto; ExternalInProto.CopyTo(copy.ExternalInProto,0);
            copy.ExternalOutProto=plan.ExternalOutProto; ExternalOutProto.CopyTo(copy.ExternalOutProto,0);
            copy.ExternalInPos=plan.ExternalInPos; ExternalInPos.CopyTo(copy.ExternalInPos,0);
            copy.ExternalOutPos=plan.ExternalOutPos; ExternalOutPos.CopyTo(copy.ExternalOutPos,0);
            return copy;
        }
    }

    internal static class ConstructionLedger
    {
        private const int Magic = 0x4B575344, Version = 6;
        private const int MaxJobs = 2048, MaxParts = 200000, MaxParameters = 65536;
        private const int MaxBytes = 32 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static byte[] Write(IEnumerable<SavedWork> jobs)
        {
            var work = jobs.Take(MaxJobs + 1).ToArray();
            Range(work.Length, 0, MaxJobs);
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8))
            {
                writer.Write(Magic);
                int version = work.Any(j => j != null && j.ByCompanion) ? Version :
                    work.Any(j => j != null && j.MinimumPower != 1) ? 5 :
                    work.Any(j => j != null && j.Retiring) ? 4 : work.Any(j => j != null && j.PaidOnly) ? 3 : 2;
                writer.Write(version);
                writer.Write(work.Length);
                int total = 0;
                foreach (var job in work)
                {
                    if (job == null || job.Parts == null) throw new InvalidDataException("Missing construction plan.");
                    int count = job.Parts.Length;
                    Range(count, 1, MaxParts - total);
                    total += count;
                    CheckLength(job.Owners, count); CheckLength(job.Issued, count);
                    CheckLength(job.ExternalInProto, count); CheckLength(job.ExternalOutProto, count);
                    CheckLength(job.ExternalInPos, count); CheckLength(job.ExternalOutPos, count);
                    Range(job.Planet, 1, int.MaxValue);
                    Range(job.StockIndex, -1, count - 1);
                    if (job.StockItem < 0 || double.IsNaN(job.StockRate) || double.IsInfinity(job.StockRate) || job.StockRate < 0)
                        throw new InvalidDataException("Invalid stock order.");
                    writer.Write(job.Planet); WriteText(writer, job.Name, 16384);
                    WriteVector(writer, job.Stand); writer.Write(job.Resume);
                    writer.Write(job.StockItem); writer.Write(job.StockIndex); writer.Write(job.StockRate);
                    CheckCharge(job); writer.Write(job.ChargeItem); writer.Write(job.ChargeGoal);
                    if (version >= 3) writer.Write(job.PaidOnly);
                    if (version >= 4) writer.Write(job.Retiring);
                    if (version >= 5) writer.Write(CheckPower(job.MinimumPower));
                    if (version >= 6) writer.Write(job.ByCompanion);
                    writer.Write(count);
                    var index = new Dictionary<BuildPreview, int>(count);
                    var owned = new Dictionary<int, int>();
                    for (int i = 0; i < count; i++)
                    {
                        var part = job.Parts[i];
                        if (part == null || part.item == null || index.ContainsKey(part)) throw new InvalidDataException("Invalid construction part.");
                        index.Add(part, i);
                        int owner = job.Owners == null ? 0 : job.Owners[i];
                        if (owner == int.MinValue || owner != 0 && owned.ContainsKey(owner)) throw new InvalidDataException("Ambiguous owned object.");
                        if (owner != 0) owned.Add(owner, i);
                    }
                    for (int i = 0; i < count; i++)
                    {
                        var part = job.Parts[i];
                        writer.Write(part.item.ID);
                        WriteVector(writer, part.lpos); WriteRotation(writer, part.lrot);
                        WriteVector(writer, part.lpos2); WriteRotation(writer, part.lrot2);
                        writer.Write(Valid(part.tilt)); writer.Write(Valid(part.genNearColliderArea2));
                        writer.Write(part.recipeId); writer.Write(part.filterId);
                        writer.Write(part.inputFromSlot); writer.Write(part.inputToSlot);
                        writer.Write(part.outputFromSlot); writer.Write(part.outputToSlot);
                        writer.Write(part.inputOffset); writer.Write(part.outputOffset);
                        writer.Write(part.addonAreaIdx); writer.Write(part.previewIndex);
                        writer.Write(part.isConnNode); writer.Write(part.needModel);
                        WriteText(writer, part.content, 65536);
                        Range(part.paramCount, 0, Math.Min(MaxParameters, part.parameters == null ? 0 : part.parameters.Length));
                        writer.Write(part.paramCount);
                        for (int p = 0; p < part.paramCount; p++) writer.Write(part.parameters[p]);
                        int owner = job.Owners == null ? 0 : job.Owners[i];
                        bool issued = job.Issued == null ? owner != 0 : job.Issued[i];
                        if (owner != 0 && !issued) throw new InvalidDataException("Unissued construction cannot own a game object.");
                        writer.Write(owner); writer.Write(issued);
                        WriteEndpoint(writer, part.input, part.inputObjId, i, job.ExternalInProto, job.ExternalInPos, index, owned);
                        WriteEndpoint(writer, part.output, part.outputObjId, i, job.ExternalOutProto, job.ExternalOutPos, index, owned);
                        writer.Write(Link(part.coverbp, index)); writer.Write(Link(part.addonbp, index));
                        if (stream.Length > MaxBytes) throw new InvalidDataException("Construction ledger exceeds the size limit.");
                    }
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        internal static List<SavedWork> Read(byte[] bytes)
        {
            var result = new List<SavedWork>();
            if (bytes == null || bytes.Length == 0) return result;
            Range(bytes.Length, 12, MaxBytes);
            try
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var reader = new BinaryReader(stream, Utf8))
                {
                    if (reader.ReadInt32() != Magic) throw new InvalidDataException("Unknown construction ledger format.");
                    int version = Range(reader.ReadInt32(), 1, Version);
                    int jobs = Range(reader.ReadInt32(), 0, MaxJobs);
                    int total = 0;
                    for (int k = 0; k < jobs; k++)
                    {
                        var job = new SavedWork { Planet = Range(reader.ReadInt32(), 1, int.MaxValue), Name = ReadText(reader, 16384),
                            Stand = ReadVector(reader), Resume = ReadFlag(reader), StockItem = Range(reader.ReadInt32(), 0, int.MaxValue),
                            StockIndex = reader.ReadInt32(), StockRate = reader.ReadDouble() };
                        if (version >= 2)
                        {
                            job.ChargeItem = reader.ReadInt32(); job.ChargeGoal = reader.ReadInt32();
                            CheckCharge(job);
                        }
                        if (version >= 3) job.PaidOnly = ReadFlag(reader);
                        if (version >= 4) job.Retiring = ReadFlag(reader);
                        if (version >= 5) job.MinimumPower = CheckPower(reader.ReadDouble());
                        if (version >= 6) job.ByCompanion = ReadFlag(reader);
                        if (job.Retiring && (job.Resume || job.PaidOnly)) throw new InvalidDataException("Invalid retiring construction job.");
                        if (double.IsInfinity(job.StockRate) || double.IsNaN(job.StockRate) || job.StockRate < 0)
                            throw new InvalidDataException("Invalid stock rate.");
                        int count = Range(reader.ReadInt32(), 1, MaxParts - total);
                        RequireBytes(reader, 100L * count);
                        total += count;
                        Range(job.StockIndex, -1, count - 1);
                        job.Parts = new BuildPreview[count]; job.Owners = new int[count]; job.Issued = new bool[count];
                        job.ExternalInProto = new int[count]; job.ExternalOutProto = new int[count];
                        job.ExternalInPos = new Vector3[count]; job.ExternalOutPos = new Vector3[count];
                        var owners = new HashSet<int>();
                        // Create the whole object graph up front, including forward references and cycles.
                        for (int i = 0; i < count; i++) job.Parts[i] = new BuildPreview();
                        for (int i = 0; i < count; i++)
                        {
                            var part = job.Parts[i];
                            int id = Range(reader.ReadInt32(), 1, int.MaxValue);
                            part.item = LDB.items.Select(id);
                            if (part.item == null || part.item.prefabDesc == null) throw new InvalidDataException("Missing building prototype " + id);
                            part.desc = part.item.prefabDesc;
                            part.lpos = ReadVector(reader); part.lrot = ReadRotation(reader);
                            part.lpos2 = ReadVector(reader); part.lrot2 = ReadRotation(reader);
                            part.tilt = Valid(reader.ReadSingle()); part.genNearColliderArea2 = Valid(reader.ReadSingle());
                            part.recipeId = reader.ReadInt32(); part.filterId = reader.ReadInt32();
                            part.inputFromSlot = reader.ReadInt32(); part.inputToSlot = reader.ReadInt32();
                            part.outputFromSlot = reader.ReadInt32(); part.outputToSlot = reader.ReadInt32();
                            part.inputOffset = reader.ReadInt32(); part.outputOffset = reader.ReadInt32();
                            part.addonAreaIdx = reader.ReadInt32(); part.previewIndex = reader.ReadInt32();
                            part.isConnNode = ReadFlag(reader); part.needModel = ReadFlag(reader);
                            part.content = ReadText(reader, 65536);
                            part.paramCount = Range(reader.ReadInt32(), 0, MaxParameters);
                            RequireBytes(reader, 4L * part.paramCount);
                            part.parameters = new int[part.paramCount];
                            for (int p = 0; p < part.paramCount; p++) part.parameters[p] = reader.ReadInt32();
                            int owner = job.Owners[i] = reader.ReadInt32();
                            if (owner == int.MinValue || owner != 0 && !owners.Add(owner)) throw new InvalidDataException("Ambiguous owned object.");
                            job.Issued[i] = ReadFlag(reader);
                            if (owner != 0 && !job.Issued[i]) throw new InvalidDataException("Unissued construction cannot own a game object.");
                            part.input = ReadEndpoint(reader, job.Parts, out part.inputObjId, out job.ExternalInProto[i], out job.ExternalInPos[i]);
                            part.output = ReadEndpoint(reader, job.Parts, out part.outputObjId, out job.ExternalOutProto[i], out job.ExternalOutPos[i]);
                            part.coverbp = ReadLink(reader, job.Parts); part.addonbp = ReadLink(reader, job.Parts);
                            // Object IDs/physics verdicts from the previous game session are not build reservations.
                            part.objId = 0; part.condition = EBuildCondition.Ok;
                        }
                        if (job.PaidOnly && (job.Resume || job.ChargeItem != 0 || job.StockItem != 0 || job.Issued.Any(v => !v)))
                            throw new InvalidDataException("Invalid paid construction receipts.");
                        result.Add(job);
                    }
                    if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected trailing construction ledger data.");
                }
            }
            catch (EndOfStreamException ex) { throw new InvalidDataException("Incomplete construction ledger.", ex); }
            catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid construction ledger text.", ex); }
            return result;
        }

        private static void WriteEndpoint(BinaryWriter writer, BuildPreview neighbor, int objectId, int row, int[] prototypes,
            Vector3[] positions, Dictionary<BuildPreview, int> parts, Dictionary<int, int> owned)
        {
            int index;
            if (neighbor != null && parts.TryGetValue(neighbor, out index) || objectId != 0 && owned.TryGetValue(objectId, out index))
            {
                writer.Write(index);
                return;
            }
            writer.Write(-1);
            if (neighbor == null && objectId == 0) { writer.Write(0); return; }
            if (objectId <= 0 || prototypes == null || row >= prototypes.Length || prototypes[row] <= 0 ||
                positions == null || row >= positions.Length) { writer.Write(0); return; }
            writer.Write(objectId); writer.Write(prototypes[row]); WriteVector(writer, positions[row]);
        }

        private static void CheckCharge(SavedWork job)
        {
            if (job.ChargeItem == 0 && job.ChargeGoal == 0) return;
            if (job.ChargeItem <= 0 || job.ChargeGoal <= 0 || !BatteryCharge.CanMake(job.ChargeItem))
                throw new InvalidDataException("Invalid accumulator charging order.");
        }

        private static BuildPreview ReadEndpoint(BinaryReader reader, BuildPreview[] parts, out int externalId, out int proto, out Vector3 position)
        {
            var neighbor = ReadLink(reader, parts);
            externalId = 0; proto = 0; position = Vector3.zero;
            if (neighbor != null) return neighbor;
            externalId = Range(reader.ReadInt32(), 0, int.MaxValue);
            if (externalId != 0) { proto = Range(reader.ReadInt32(), 1, int.MaxValue); position = ReadVector(reader); }
            return null;
        }

        private static int Link(BuildPreview neighbor, Dictionary<BuildPreview, int> parts)
        {
            if (neighbor == null) return -1;
            int index;
            if (!parts.TryGetValue(neighbor, out index)) throw new InvalidDataException("Unresolved construction link.");
            return index;
        }

        private static BuildPreview ReadLink(BinaryReader reader, BuildPreview[] parts)
        {
            int index = Range(reader.ReadInt32(), -1, parts.Length - 1);
            return index == -1 ? null : parts[index];
        }

        private static void WriteText(BinaryWriter writer, string value, int limit)
        {
            if (value == null) { writer.Write(-1); return; }
            Range(Utf8.GetByteCount(value), 0, limit);
            byte[] text = Utf8.GetBytes(value);
            writer.Write(text.Length); writer.Write(text);
        }

        private static string ReadText(BinaryReader reader, int limit)
        {
            int length = Range(reader.ReadInt32(), -1, limit);
            if (length < 0) return null;
            RequireBytes(reader, length);
            return Utf8.GetString(reader.ReadBytes(length));
        }

        private static bool ReadFlag(BinaryReader reader)
        {
            return Range(reader.ReadByte(), 0, 1) != 0;
        }

        private static double CheckPower(double value)
        {
            if (!(value > 0 && value <= 1)) throw new InvalidDataException("Invalid construction power fraction.");
            return value;
        }

        private static void WriteVector(BinaryWriter writer, Vector3 value)
        { writer.Write(Valid(value.x)); writer.Write(Valid(value.y)); writer.Write(Valid(value.z)); }

        private static Vector3 ReadVector(BinaryReader reader)
        { return new Vector3(Valid(reader.ReadSingle()), Valid(reader.ReadSingle()), Valid(reader.ReadSingle())); }

        private static void WriteRotation(BinaryWriter writer, Quaternion value)
        { writer.Write(Valid(value.x)); writer.Write(Valid(value.y)); writer.Write(Valid(value.z)); writer.Write(Valid(value.w)); }

        private static Quaternion ReadRotation(BinaryReader reader)
        { return new Quaternion(Valid(reader.ReadSingle()), Valid(reader.ReadSingle()), Valid(reader.ReadSingle()), Valid(reader.ReadSingle())); }

        private static float Valid(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Invalid construction coordinate.");
            return value;
        }

        private static void RequireBytes(BinaryReader reader, long count)
        {
            if (count > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("Incomplete construction ledger.");
        }

        private static int Range(int value, int low, int high)
        {
            if (value < low || value > high) throw new InvalidDataException("Construction ledger value out of bounds.");
            return value;
        }

        private static void CheckLength(Array values, int count)
        {
            if (values != null && values.Length != count) throw new InvalidDataException("Construction part and ownership arrays differ in length.");
        }
    }
}
