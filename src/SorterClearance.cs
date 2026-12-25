using UnityEngine;

namespace DspLayoutPlanner
{
    internal static partial class ConstructionClearance
    {
        private static bool BeltEnd(PlanetFactory f, BuildPreview part, int id)
        {
            if (part != null) return part.desc != null && part.desc.isBelt;
            if (f == null || id == 0 || id == int.MinValue || id >= f.entityCursor || -id >= f.prebuildCursor) return false;
            if (id > 0 && f.entityPool[id].beltId > 0) return true;
            var proto = LDB.items.Select(id > 0 ? f.entityPool[id].protoId : f.prebuildPool[-id].protoId);
            return proto != null && proto.prefabDesc != null && proto.prefabDesc.isBelt;
        }

        // The usual worksite collider is static. A sorter stretches its local
        // Z axis between two sockets and extends into a belt on either end.
        // Build the same oriented volume at survey, payment and completion.
        private static bool TestSorter(World world, Grid planned, int owner, BuildPreview arm, bool remove)
        {
            if (arm == null) return false;
            var delta = arm.lpos2 - arm.lpos;
            float length = delta.magnitude;
            if (length < 0.01f || length > 32f) return false;
            Vector3 z = delta / length;
            Vector3 up = arm.lrot * Vector3.up + arm.lrot2 * Vector3.up;
            Vector3 x = Vector3.Cross(up,z).normalized;
            if (x.sqrMagnitude < 0.1f) return false;
            Vector3 y = Vector3.Cross(z,x);
            Vector3 middle = (arm.lpos + arm.lpos2) * 0.5f;
            var f = world == null ? null : world.Factory;
            bool inputBelt = arm.inputFromSlot < 0 || BeltEnd(f,arm.input,arm.inputObjId);
            bool outputBelt = arm.outputToSlot < 0 || BeltEnd(f,arm.output,arm.outputObjId);
            float before = inputBelt ? 0.35f : 0, after = outputBelt ? 0.35f : 0;
            var colliders = arm.desc.buildColliders;
            int count = colliders == null ? 0 : colliders.Length;
            for (int i = 0; i < System.Math.Max(count,1); i++)
            {
                var c = count > 0 ? colliders[i] : arm.desc.buildCollider;
                if (c.ext.sqrMagnitude <= 0)
                {
                    // Older headless catalogs omitted the common Mk.I–IV box.
                    c.pos = new Vector3(0,0.83f,0);
                    c.ext = new Vector3(0.26f,0.15f,0.115f);
                    c.q = Quaternion.identity;
                }
                c.ext.z = Mathf.Max(0.1f,c.ext.z + 0.5f * (length-1) + before + after);
                c.pos.z += after - before;
                var shape = new Shape {
                    Center = middle + Transform(x,y,z,c.pos), Half = c.ext, Radius = c.ext.magnitude,
                    X = Transform(x,y,z,c.q * Vector3.right), Y = Transform(x,y,z,c.q * Vector3.up),
                    Z = Transform(x,y,z,c.q * Vector3.forward), Sorter = true, Owner = owner, Part = arm
                };
                if (world == null) planned.Visit(ref shape,true,0,remove);
                else if (world.Built.Visit(ref shape,false,owner) || world.Reserved.Visit(ref shape,false,owner) ||
                    planned != null && planned.Visit(ref shape,false,0)) return true;
            }
            return false;
        }

        private static Vector3 Transform(Vector3 x, Vector3 y, Vector3 z, Vector3 point)
        {
            return x*point.x + y*point.y + z*point.z;
        }

        private static bool SameArm(PlanetFactory factory, bool ghost, int id, BuildPreview prior)
        {
            Vector3 end;
            Quaternion rotation;
            return EndPose(factory,ghost,id,out end,out rotation) &&
                end.Equals(prior.lpos2) && rotation.Equals(prior.lrot2);
        }

        private static bool EndPose(PlanetFactory f, bool ghost, int id, out Vector3 end, out Quaternion rotation)
        {
            if (ghost)
            {
                end = f.prebuildPool[id].pos2;
                rotation = f.prebuildPool[id].rot2;
                return true;
            }
            int index = f.entityPool[id].inserterId;
            var sys = f.factorySystem;
            if (index > 0 && sys != null && index < sys.inserterCursor && sys.inserterPosePool != null &&
                index < sys.inserterPosePool.Length && sys.inserterPool[index].id == index && sys.inserterPool[index].entityId == id)
            {
                end = sys.inserterPosePool[index].pos2;
                rotation = sys.inserterPosePool[index].rot2;
                return true;
            }
            end = Vector3.zero;
            rotation = Quaternion.identity;
            return false;
        }

        private static BuildPreview ExistingArm(PlanetFactory f, bool ghost, int id, int item, Vector3 p, Quaternion q)
        {
            if (ghost ? f.prebuildPool[id].pos2.sqrMagnitude == 0 : f.entityPool[id].inserterId <= 0) return null;
            var proto = LDB.items.Select(item);
            if (proto == null || proto.prefabDesc == null || !proto.prefabDesc.isInserter) return null;
            var arm = new BuildPreview { item=proto, desc=proto.prefabDesc, lpos=p, lrot=q };
            if (!EndPose(f,ghost,id,out arm.lpos2,out arm.lrot2)) return null;
            if (ghost && f.prebuildConnPool != null)
            {
                bool outgoing;
                int slot;
                f.ReadObjectConn(-id,1,out outgoing,out arm.inputObjId,out slot);
                if (outgoing) arm.inputObjId=0;
                f.ReadObjectConn(-id,0,out outgoing,out arm.outputObjId,out slot);
                if (!outgoing) arm.outputObjId=0;
            }
            else if (!ghost)
            {
                var live = f.factorySystem.inserterPool[f.entityPool[id].inserterId];
                arm.inputObjId=live.pickTarget;
                arm.outputObjId=live.insertTarget;
            }
            if (BeltEnd(f,null,arm.inputObjId)) arm.inputFromSlot=-1;
            if (BeltEnd(f,null,arm.outputObjId)) arm.outputToSlot=-1;
            return arm;
        }

        // Screen power candidates before choosing the cheapest connected
        // grid. Checking the complete grid only would reject the entire site
        // even when moving just one tower can keep every connection.
        internal static float SorterDistanceSquared(BuildPreview arm, Vector3 point)
        {
            Vector3 d = arm.lpos2 - arm.lpos;
            float t = d.sqrMagnitude < 0.0001f ? 0 : Mathf.Clamp01(Vector3.Dot(point-arm.lpos,d) / d.sqrMagnitude);
            return (point-arm.lpos-t*d).sqrMagnitude;
        }
    }
}
