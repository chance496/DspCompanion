using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class LabStack
    {
        internal const int TopSlot = 15, BottomSlot = 14;

        internal static int HeightLimit(PrefabDesc desc, GameHistoryData history)
        {
            return desc.isLab && desc.multiLevel && desc.lapJoint.y > 0
                ? Math.Max(1, Math.Min(GameHistoryData.MAX_LAB_LEVEL, history.labLevel)) : 1;
        }

        internal static bool IsUpper(BuildPreview part)
        {
            return part.desc.isLab && part.inputFromSlot == TopSlot && part.inputToSlot == BottomSlot &&
                (part.input != null || part.inputObjId > 0);
        }

        internal static BuildPreview PlannedBase(BuildPreview part)
        {
            while (IsUpper(part) && part.input != null) part = part.input;
            return part;
        }

        internal static int BaseEntity(PlanetFactory factory, int entity)
        {
            for (int i = 0; i < GameHistoryData.MAX_LAB_LEVEL; i++)
            {
                bool output; int below, slot;
                factory.ReadObjectConn(entity, BottomSlot, out output, out below, out slot);
                if (below == 0) return entity;
                if (output || slot != TopSlot || below < 0 || below >= factory.entityCursor ||
                    factory.entityPool[below].id != below || factory.entityPool[below].labId <= 0) return 0;
                entity = below;
            }
            return 0;
        }

        internal static IEnumerable<LabComponent> Members(FactorySystem system, int lab)
        {
            for (int floor = 0; lab > 0 && lab < system.labCursor && floor < GameHistoryData.MAX_LAB_LEVEL; floor++)
            {
                var unit = system.labPool[lab];
                if (unit.id != lab) yield break;
                yield return unit;
                lab = unit.nextLabId;
            }
        }

        internal static Vector3 PowerPosition(PlanetFactory factory, BuildPreview part)
        {
            part = PlannedBase(part);
            if (IsUpper(part))
            {
                int root = BaseEntity(factory, part.inputObjId);
                if (root > 0) return factory.entityPool[root].pos;
            }
            return part.lpos;
        }

        internal static bool ValidParameters(BuildPreview part)
        {
            return part.paramCount == 0 || part.paramCount > 0 && part.parameters != null &&
                part.parameters.Length >= part.paramCount && part.parameters[0] == (part.recipeId == 0 ? 2 : 1) &&
                (part.recipeId == 0 || part.paramCount < 2 || part.parameters[1] == 0 || part.parameters[1] == 1);
        }

        internal static bool SameMode(LabComponent lab, BuildPreview part)
        {
            return ValidParameters(part) && SameMode(lab, part.recipeId, part.paramCount > 1 && part.parameters[1] == 1);
        }

        private static bool SameMode(LabComponent lab, int recipe, bool forceAcc)
        {
            if (lab.researchMode != (recipe == 0) || lab.recipeId != recipe) return false;
            if (!lab.researchMode) return lab.forceAccMode == forceAcc;
            if (lab.techId == 0) return true;
            var tech = LDB.techs.Select(lab.techId);
            return tech != null && tech.IsLabTech;
        }

        internal static int[] MatrixParameters(bool baseForceAcc)
        {
            return new[] { 1, baseForceAcc ? 1 : 0 };
        }

        // Only an unbound blueprint floor inherits a setting. Payment and recovery
        // must compare the original request, even after the player flips the switch.
        internal static bool PlanMatrixExtension(PlanetFactory factory, BuildPreview upper)
        {
            bool forceAcc;
            if (upper.objId != 0 || !IsUpper(upper) || upper.recipeId <= 0 ||
                !CheckSupports(factory, upper, true, out forceAcc)) return false;
            upper.parameters = MatrixParameters(forceAcc);
            upper.paramCount = upper.parameters.Length;
            return true;
        }

        internal static bool SupportAvailable(PlanetFactory factory, BuildPreview upper)
        {
            bool forceAcc;
            return CheckSupports(factory, upper, false, out forceAcc);
        }

        private static bool CheckSupports(PlanetFactory factory, BuildPreview upper, bool planning, out bool forceAcc)
        {
            forceAcc = false;
            var system = factory.factorySystem;
            if (system == null || system.labPool == null || factory.entityPool == null ||
                factory.entityConnPool == null || !ValidParameters(upper)) return false;
            forceAcc = upper.paramCount > 1 && upper.parameters[1] == 1;
            int id = upper.inputObjId, child = 0, next = 0, firstTech = 0;
            var target = upper.lpos;
            for (int i = 0; i < GameHistoryData.MAX_LAB_LEVEL; i++)
            {
                if (id <= 0 || id >= factory.entityCursor || id >= factory.entityPool.Length ||
                    id >= factory.entityConnPool.Length / 16) return false;
                var support = factory.entityPool[id];
                if (support.id != id || support.protoId != upper.item.ID || support.labId <= 0 ||
                    support.labId >= system.labCursor || support.labId >= system.labPool.Length ||
                    !((support.pos + support.rot * upper.desc.lapJoint - target).sqrMagnitude <= 0.04f)) return false;
                var lab = system.labPool[support.labId];
                if (planning && i == 0) forceAcc = lab.forceAccMode;
                if (lab.id != support.labId || lab.entityId != id || lab.nextLabId != next ||
                    !SameMode(lab, upper.recipeId, forceAcc))
                    return false;
                // Native synchronization can clear partially served matrices on a technology change.
                if (i == 0) firstTech = lab.techId;
                else if (lab.researchMode && lab.techId != firstTech) return false;
                bool output; int above, slot;
                factory.ReadObjectConn(id, TopSlot, out output, out above, out slot);
                if (above != child || child != 0 && (!output || slot != BottomSlot)) return false;
                child = id;
                next = lab.id;
                target = support.pos;
                factory.ReadObjectConn(child, BottomSlot, out output, out id, out slot);
                if (id == 0) return true;
                if (output || slot != TopSlot) return false;
            }
            return false;
        }
    }
}
