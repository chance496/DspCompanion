using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static partial class ConstructionClearance
    {
        [Flags] private enum BeltContact { Clear=0, Capsule=1, ThroughBox=2 }

        // Scratch storage for one ordered section. Never writes to the
        // planet's traffic buffers or keeps a factory alive between quotes.
        private sealed class BeltSection
        {
            private readonly CargoTraffic geometry = new CargoTraffic();
            private Vector3 start, end, join, last;
            private int samples;
            private bool joined;
            internal BeltContact Contact;

            internal float Prepare(BuildPreview part, Vector3 prev, Vector3 next, float prevTilt, float nextTilt,
                bool hasPrev, bool hasNext, bool continuation)
            {
                Contact=BeltContact.Clear;
                Vector3 p=part.lpos, raised=p.normalized*.22f;
                // The cursor tests a short capsule centred on the turn, not
                // the chord between the two adjoining tile centres.
                // The cursor uses only direct preview neighbours. Existing
                // endpoints and implicit inputs still affect the cargo curve.
                bool before=part.input!=null && part.input.desc.isBelt;
                bool after=part.output!=null && part.output.desc.isBelt;
                start=before ? (part.input.lpos-p)*.65f+p : p;
                end=after ? (part.output.lpos-p)*.65f+p : p;
                Vector3 inset=(end-start)*.45f;
                start+=(before?inset:Vector3.zero);
                end-=(after?inset:Vector3.zero);
                start+=raised;
                end+=raised;
                joined=hasPrev && continuation;
                join=last;
                int pivot;
                samples=geometry.GetBezierArc(p,prev,next,part.tilt,prevTilt,nextTilt,Vector3.zero,Quaternion.identity,
                    false,hasPrev,hasNext,false,out pivot);
                if (samples<1 || pivot<0 || pivot>=samples) return -1f;
                var line=geometry.posTmp;
                last=line[samples-1];
                float range=Mathf.Max((start-p).sqrMagnitude,(end-p).sqrMagnitude);
                if (joined) range=Mathf.Max(range,(join-p).sqrMagnitude);
                for (int i=0;i<samples;i++) range=Mathf.Max(range,(line[i]-p).sqrMagnitude);
                return Mathf.Sqrt(range)+BeltRadius;
            }

            private static Vector3 Local(ref Shape b, Vector3 p)
            {
                var d=p-b.Center;
                return new Vector3(Vector3.Dot(d,b.X),Vector3.Dot(d,b.Y),Vector3.Dot(d,b.Z));
            }

            private static bool Crosses(Vector3 a, Vector3 b, Vector3 h)
            {
                // Intersect the complete line segment with all three open
                // slabs. Merely touching a face is not a traversal.
                float lo=0,hi=1;
                for(int k=0;k<3;k++)
                {
                    float x=a[k], y=b[k], extent=h[k];
                    if ((x>=extent && y>=extent) || (x<=-extent && y<=-extent)) return false;
                    if (x==y) continue;
                    float near=(-extent-x)/(y-x), far=(extent-x)/(y-x);
                    lo=Mathf.Max(lo,Mathf.Min(near,far));
                    hi=Mathf.Min(hi,Mathf.Max(near,far));
                    if (lo>=hi) return false;
                }
                return true;
            }

            private static bool Capsule(Vector3 a, Vector3 b, Vector3 h)
            {
                // The squared distance from a segment to a box is convex.
                for(int i=0;i<3;i++)
                    if (Mathf.Min(a[i],b[i])>h[i]+BeltRadius || Mathf.Max(a[i],b[i])< -h[i]-BeltRadius) return false;
                var direction=b-a;
                float lo=0,hi=1;
                for(int k=0;k<20;k++)
                {
                    float mid=(lo+hi)*.5f;
                    Vector3 point=a+direction*mid;
                    Vector3 delta=point-Vector3.Max(-h,Vector3.Min(h,point));
                    if(delta.sqrMagnitude<BeltRadius*BeltRadius) return true;
                    if(Vector3.Dot(direction,delta)>0) hi=mid; else lo=mid;
                }
                return false;
            }

            internal void Inspect(ref Shape probe, ref Shape obstacle)
            {
                if (obstacle.Belt || obstacle.Power || obstacle.Sorter || probe.AtPort(ref obstacle)) return;
                float range=probe.Radius+obstacle.Radius;
                if ((probe.Center-obstacle.Center).sqrMagnitude>=range*range) return;
                Vector3 half=obstacle.Half;
                if (Capsule(Local(ref obstacle,start),Local(ref obstacle,end),half)) Contact|=BeltContact.Capsule;
                // Also reject an actual passage through a box between cursor
                // probes. A nearby but disjoint curve does not disqualify a lane.
                var line=geometry.posTmp;
                Vector3 a=Local(ref obstacle,joined?join:line[0]);
                for (int i=joined?0:1;i<samples;i++)
                {
                    var b=Local(ref obstacle,line[i]);
                    if (Crosses(a,b,half)) { Contact|=BeltContact.ThroughBox; break; }
                    a=b;
                }
            }
        }

        [ThreadStatic] private static BeltSection beltSection;

        private static bool BeltNeighbour(PlanetFactory f, BuildPreview next, int id, out Vector3 pos, out float tilt)
        {
            if (next!=null && next.desc.isBelt) { pos=next.lpos; tilt=next.tilt; return true; }
            if (id>0 && id<f.entityCursor && f.entityPool[id].id==id && f.entityPool[id].beltId>0)
            { pos=f.entityPool[id].pos; tilt=f.entityPool[id].tilt; return true; }
            pos=Vector3.zero; tilt=0; return false;
        }

        // Stop at the first unsafe section when quoting. In a complete trace,
        // report the first cursor collision separately from curve-only hits.
        private static BuildPreview SweepBelts(World world, Grid proposed, BuildPreview[] layout, int[] report)
        {
            var f=world.Factory;
            BeltSection arc=null;
            BuildPreview collision=null, crossing=null, previous=null;
            Dictionary<BuildPreview,BuildPreview> incoming=null;
            for(int i=0;i<layout.Length;i++)
            {
                var p=layout[i];
                if (!p.desc.isBelt) continue;
                if (arc==null) arc=beltSection ?? (beltSection=new BeltSection());
                var input=p.input;
                if (input==null && p.inputObjId==0)
                {
                    if (previous!=null && previous.output==p) input=previous;
                    else
                    {
                        if (incoming==null)
                        {
                            incoming=new Dictionary<BuildPreview,BuildPreview>();
                            foreach (var q in layout)
                                if (q.desc.isBelt && q.output!=null && q.output.desc.isBelt) incoming[q.output]=q;
                        }
                        incoming.TryGetValue(p,out input);
                    }
                }
                Vector3 a,b; float ta,tb;
                bool left=BeltNeighbour(f,input,p.inputObjId,out a,out ta);
                bool right=BeltNeighbour(f,p.output,p.outputObjId,out b,out tb);
                // A detached worker has no BuildTool_Path confirmation. Check
                // the current research on every quote, including paid retries.
                if(report==null && !LegalGradient(f,p,left,a,right,b)) return p;
                float radius=arc.Prepare(p,a,b,ta,tb,left,right,previous!=null && input==previous);
                previous=p;
                if (!(radius>0)) return p;
                var probe=Shape.Tile(p.lpos);
                probe.Radius=radius;
                CheckSection(world,proposed,arc,ref probe);
                if (arc.Contact!=BeltContact.Clear)
                {
                    var link=new BuildPreview();
                    bool valid=SocketInPlan(f,layout,p,false,link);
                    valid|=SocketInPlan(f,layout,p,true,link);
                    if (valid)
                    {
                        probe.Part=link;
                        arc.Contact=BeltContact.Clear;
                        CheckSection(world,proposed,arc,ref probe);
                    }
                }
                if (report!=null) report[i]=(int)arc.Contact;
                if (arc.Contact==BeltContact.Clear) continue;
                if (report==null) return p;
                if (collision==null && (arc.Contact&BeltContact.Capsule)!=0) collision=p;
                if (crossing==null && (arc.Contact&BeltContact.ThroughBox)!=0) crossing=p;
            }
            return collision ?? crossing;
        }

        private static bool LegalGradient(PlanetFactory f, BuildPreview p, bool left, Vector3 a, bool right, Vector3 b)
        {
            var h=GameMain.history;
            if(h!=null && f.planet!=null && p.lpos.magnitude>f.planet.realRadius+h.buildMaxHeight+.5f) return false;
            float slope=left?Mathf.Abs(Maths.SphericalSlopeRatio(a,p.lpos)):0f;
            if(right)slope=Mathf.Max(slope,Mathf.Abs(Maths.SphericalSlopeRatio(p.lpos,b)));
            if(float.IsNaN(slope) || slope>.8f && (h==null || !h.beltVerticalConstruction)) return false;
            // Connecting to an existing belt still ends this build order.
            // A live object ID does not turn its endpoint into an interior tile.
            if (slope>.1f && (!left || !right || p.inputObjId!=0 || p.outputObjId!=0) && p.coverObjId==0) return false;
            if(right && (b-p.lpos).sqrMagnitude<.16f) return false;
            return !left || !right || slope<=.1f || Maths.SphericalAngleAOBInRAD(p.lpos,a,b)>=2.5f;
        }

        private static void CheckSection(World world, Grid proposed, BeltSection arc, ref Shape probe)
        {
            world.Built.Visit(ref probe,false,0,section:arc);
            world.Reserved.Visit(ref probe,false,0,section:arc);
            if (proposed!=null) proposed.Visit(ref probe,false,0,section:arc);
        }
    }
}
