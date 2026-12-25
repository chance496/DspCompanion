using System;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static partial class ConstructionClearance
    {
        // Unity physics contains only the player's surroundings. Reuse the
        // per-factory spatial index for dormant terrain, buildings and paid
        // ghosts. Include the source model's ore and vegetation colliders.
        private sealed class Landscape
        {
            private Grid ore, trees;
            private WorkerColliders veins, plants;
            private int veinCount=-1, plantCount=-1, veinCursor, plantCursor;

            private static void Add(Grid grid,WorkerColliders physical,ColliderData target)
            {
                physical.Register(0,target,false);
                // Capsules/spheres have a nonzero radius in addition to the
                // axis-aligned half extent. A box bounds the full obstacle.
                target.ext+=Vector3.one*target.radius;
                var shape=Shape.Box(target,Vector3.zero,Quaternion.identity);
                grid.Visit(ref shape,true,0);
            }

            private static ColliderData[] Model(int index)
            {
                var model=LDB.models.Select(index);
                return model==null || model.prefabDesc==null ? null : model.prefabDesc.colliders;
            }

            internal bool HitsCapsule(PlanetFactory factory,Vector3 start,Vector3 end,float radius,int mask)
            {
                Ensure(factory,mask);
                return (mask&(1<<(int)Layer.Vein))!=0 && veins.Hits(start,end,radius) ||
                    (mask&(1<<(int)Layer.Vegetable))!=0 && plants.Hits(start,end,radius);
            }

            internal bool Hit(PlanetFactory factory,ref Shape shape,int mask)
            {
                Ensure(factory,mask);
                return (mask&(1<<(int)Layer.Vein))!=0 && ore.Visit(ref shape,false,0) ||
                    (mask&(1<<(int)Layer.Vegetable))!=0 && trees.Visit(ref shape,false,0);
            }

            private void Ensure(PlanetFactory factory,int mask)
            {
                if ((mask&(1<<(int)Layer.Vein))!=0)
                {
                    if (ore==null || veinCount!=factory.veinCount || veinCursor!=factory.veinCursor)
                    {
                        ore=new Grid();
                        veins=new WorkerColliders();
                        veinCount=factory.veinCount;
                        veinCursor=factory.veinCursor;
                        for (int i=1;i<veinCursor;i++)
                        {
                            var v=factory.veinPool[i];
                            if (v.id!=i || v.amount<=0) continue;
                            var parts=Model(v.modelIndex);
                            if (parts==null) continue;
                            foreach (var part in parts)
                                Add(ore,veins,part.BindToObject(i,0,EObjectType.Vein,v.pos,Quaternion.FromToRotation(Vector3.up,v.pos.normalized)));
                        }
                    }
                }
                if ((mask&(1<<(int)Layer.Vegetable))!=0)
                {
                    if (trees==null || plantCount!=factory.vegeCount || plantCursor!=factory.vegeCursor)
                    {
                        trees=new Grid();
                        plants=new WorkerColliders();
                        plantCount=factory.vegeCount;
                        plantCursor=factory.vegeCursor;
                        for (int i=1;i<plantCursor;i++)
                        {
                            var v=factory.vegePool[i];
                            if (v.id!=i) continue;
                            var parts=Model(v.modelIndex);
                            if (parts==null) continue;
                            foreach (var part in parts) Add(trees,plants,part.BindToObject(i,0,EObjectType.Vegetable,v.pos,v.rot,v.scl));
                        }
                    }
                }
            }
        }

        private static bool Occupied(Vector3 center,Vector3 extent,Quaternion rotation,int mask,int connected)
        {
            var factory=AutomationActor.Planet.factory;
            var world=Get(factory,false);
            var shape=Shape.Box(new ColliderData{ext=extent,q=Quaternion.identity},center,rotation);
            if ((mask&(1<<(int)Layer.BuildingCollider))!=0 && world.Built.Visit(ref shape,false,connected)) return true;
            if ((mask&((1<<(int)Layer.Prebuild)|(1<<(int)Layer.BuildPreview)))!=0 &&
                world.Reserved.Visit(ref shape,false,0)) return true;
            if (world.Land==null) world.Land=new Landscape();
            return world.Land.Hit(factory,ref shape,mask);
        }

        internal static bool CheckBox(Vector3 center,Vector3 extent,Quaternion rotation,int mask,QueryTriggerInteraction triggers)
        {
            return AutomationActor.Away ? Occupied(center,extent,rotation,mask,0) :
                Physics.CheckBox(center,extent,rotation,mask,triggers);
        }

        private static readonly Shape remoteProbe=Shape.Box(new ColliderData{ext=Vector3.one*.48f,q=Quaternion.identity},
            Vector3.zero,Quaternion.identity);

        internal static bool RemoteBeltFits(PlanetFactory factory,Vector3 center,int connected)
        {
            var world=Get(factory,false);
            if(world.Ore.Hits(factory,null,center,Quaternion.identity,false)) return false;
            var shape=remoteProbe;
            shape.Center=center;
            if(world.Built.Visit(ref shape,false,connected,beltProbe:true) ||
                world.Reserved.Visit(ref shape,false,0,beltProbe:true)) return false;
            if(world.Land==null) world.Land=new Landscape();
            return !world.Land.Hit(factory,ref shape,1<<(int)Layer.Vein);
        }

        internal static bool CheckSphere(Vector3 center,float radius,int mask,QueryTriggerInteraction triggers,int connected=0)
        {
            return AutomationActor.Away ? Occupied(center,Vector3.one*radius,Quaternion.identity,mask,connected) :
                Physics.CheckSphere(center,radius,mask,triggers);
        }

        internal static bool CheckCapsule(Vector3 start,Vector3 end,float radius,int mask,QueryTriggerInteraction triggers)
        {
            if (!AutomationActor.Away) return Physics.CheckCapsule(start,end,radius,mask,triggers);
            var factory=AutomationActor.Planet.factory;
            var world=Get(factory,false);
            if ((mask&(1<<(int)Layer.BuildingCollider))!=0 && world.Entities.Models.Hits(start,end,radius)) return true;
            if ((mask&((1<<(int)Layer.Prebuild)|(1<<(int)Layer.BuildPreview)))!=0 &&
                world.Prebuilds.Models.Hits(start,end,radius)) return true;
            if (world.Land==null) world.Land=new Landscape();
            return world.Land.HitsCapsule(factory,start,end,radius,mask);
        }
    }
}
