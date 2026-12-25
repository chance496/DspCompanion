using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static partial class ConstructionClearance
    {
        // Construction footprints include service space and sorter arcs.
        // Walk using the model colliders present in the foreground scene.
        // Only a detached worker allocates this index.
        private sealed class WorkerColliders
        {
            private sealed class Body
            {
                internal int Owner;
                internal ColliderData Shape;
                internal float Radius;
            }
            private readonly Dictionary<int,List<Body>> cells=new Dictionary<int,List<Body>>();
            private static int Cell(float x) { return Mathf.FloorToInt(x*.125f); }
            private static int Key(int x,int y,int z) { return ((x&1023)<<20)|((y&1023)<<10)|(z&1023); }

            internal void Register(int owner,Occupant entry,bool remove)
            {
                var item=LDB.items.Select(entry.Item);
                var desc=item==null ? null : item.prefabDesc;
                if (desc==null) return;
                var parts=desc.colliders ?? desc.buildColliders;
                if (parts==null && desc.buildCollider.ext.sqrMagnitude>0) parts=new[]{desc.buildCollider};
                if (parts==null) return;
                foreach(var part in parts)
                    Register(owner,part.BindToObject(Math.Abs(owner),0,EObjectType.Entity,entry.Position,entry.Rotation),remove);
            }

            internal void Register(int owner,ColliderData shape,bool remove)
            {
                float pad=shape.ext.magnitude+shape.radius+.01f;
                var p=shape.pos;
                var body=remove ? null : new Body { Owner=owner, Shape=shape, Radius=pad };
                int x0=Cell(p.x-pad), x1=Cell(p.x+pad), y0=Cell(p.y-pad), y1=Cell(p.y+pad), z0=Cell(p.z-pad), z1=Cell(p.z+pad);
                for(int z=z0;z<=z1;z++)
                for(int y=y0;y<=y1;y++)
                for(int x=x0;x<=x1;x++)
                {
                    var key=Key(x,y,z);
                    List<Body> list;
                    if (!cells.TryGetValue(key,out list))
                    {
                        if (remove) continue;
                        cells.Add(key,list=new List<Body>());
                    }
                    if (!remove) list.Add(body);
                    else
                    {
                        for(int i=list.Count-1;i>=0;i--) if(list[i].Owner==owner) list.RemoveAt(i);
                        if (list.Count==0) cells.Remove(key);
                    }
                }
            }

            internal bool Hits(Vector3 a,Vector3 b,float radius)
            {
                var lo=Vector3.Min(a,b)-Vector3.one*radius;
                var hi=Vector3.Max(a,b)+Vector3.one*radius;
                int x0=Cell(lo.x), x1=Cell(hi.x), y0=Cell(lo.y), y1=Cell(hi.y), z0=Cell(lo.z), z1=Cell(hi.z);
                for(int z=z0;z<=z1;z++)
                for(int y=y0;y<=y1;y++)
                for(int x=x0;x<=x1;x++)
                {
                    List<Body> list;
                    if (!cells.TryGetValue(Key(x,y,z),out list)) continue;
                    foreach (var member in list)
                    {
                        var pos=member.Shape.pos;
                        float r=member.Radius;
                        if (pos.x+r<lo.x || pos.x-r>hi.x || pos.y+r<lo.y || pos.y-r>hi.y || pos.z+r<lo.z || pos.z-r>hi.z) continue;
                        if (Touches(member,a,b,radius)) return true;
                    }
                }
                return false;
            }

            private static float ToSegment(Vector3 point,Vector3 a,Vector3 b)
            {
                Vector3 axis=b-a;
                var t=Mathf.Clamp01(Vector3.Dot(point-a,axis)/Mathf.Max(1e-12f,axis.sqrMagnitude));
                return (a+t*axis-point).sqrMagnitude;
            }

            private static float Distance(Vector3 point,Vector3 ext,bool capsule)
            {
                if (capsule) return ToSegment(point,-ext,ext);
                float x=Mathf.Max(0,Mathf.Abs(point.x)-ext.x);
                float y=Mathf.Max(0,Mathf.Abs(point.y)-ext.y);
                float z=Mathf.Max(0,Mathf.Abs(point.z)-ext.z);
                return x*x+y*y+z*z;
            }

            // Distance to a solid box or to a capsule axis is convex along
            // the segment. Check both ends, then narrow the interior interval.
            private static bool Touches(Body body, Vector3 a,Vector3 b,float radius)
            {
                var shape=body.Shape;
                float r=radius+shape.radius, bound=body.Radius+radius;
                float d=ToSegment(shape.pos,a,b);
                if (d>=bound*bound) return false;
                if (shape.shape==EColliderShape.Sphere) return d<r*r;
                bool capsule=shape.shape==EColliderShape.Capsule;
                var ext=shape.ext;
                a-=shape.pos; b-=shape.pos;
                if (!capsule)
                {
                    var q=Quaternion.Inverse(shape.q);
                    a=q*a; b=q*b;
                    if (Math.Min(a.x,b.x)>ext.x+r || Math.Max(a.x,b.x)<-ext.x-r ||
                        Math.Min(a.y,b.y)>ext.y+r || Math.Max(a.y,b.y)<-ext.y-r ||
                        Math.Min(a.z,b.z)>ext.z+r || Math.Max(a.z,b.z)<-ext.z-r) return false;
                }
                if (Distance(a,ext,capsule)<r*r || Distance(b,ext,capsule)<r*r) return true;
                for(int n=0;n<14;n++)
                {
                    var left=Vector3.Lerp(a,b,1f/3);
                    var right=Vector3.Lerp(a,b,2f/3);
                    float x=Distance(left,ext,capsule),y=Distance(right,ext,capsule);
                    if (x<r*r || y<r*r) return true;
                    if (x<=y) b=right; else a=left;
                }
                return Distance((a+b)*.5f,ext,capsule)<r*r;
            }
        }
    }
}
