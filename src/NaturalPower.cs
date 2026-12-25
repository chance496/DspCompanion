using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class NaturalPower
    {
        internal static BuildPreview Part(int id,Vector3 position)
        {
            var item=LDB.items.Select(id);
            var rot=Maths.SphericalRotation(position,0f);
            return new BuildPreview {item=item,desc=item.prefabDesc,lpos=position,lpos2=position,
                lrot=rot,lrot2=rot,parameters=new int[0],condition=EBuildCondition.Ok};
        }

        internal static IEnumerable<BuildPreview> Vents(PlanetData planet,Vector3 anchor)
        {
            if(!Lava(planet) || planet.aux==null || planet.data==null) yield break;
            var spec=LDB.items.Select(GeothermalPlant);
            if(spec==null || spec.prefabDesc==null) yield break;
            float distance=spec.prefabDesc.powerConnectDistance;
            var found=new Dictionary<Vector3,long>();
            var frame=Maths.SphericalRotation(anchor,0);
            for(int step=0;step<3;step++)
            for(int k=0;k<24;k++)
            {
                float angle=(k+step*0.5f)*Mathf.PI/12;
                var point=anchor+frame*new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*(distance*(0.94f-step*0.29f));
                var pos=planet.aux.Snap(point,true);
                if((anchor-pos).sqrMagnitude>distance*distance || found.ContainsKey(pos)) continue;
                long output=Geothermal(planet,pos,Maths.SphericalRotation(pos,0));
                if(output>0) found.Add(pos,output);
            }
            foreach(var entry in found.OrderByDescending(e=>e.Value).ThenBy(e=>(anchor-e.Key).sqrMagnitude))
                yield return Part(GeothermalPlant,entry.Key);
        }

        internal static IEnumerable<BuildPreview> Equator(PlanetData planet,Vector3 anchor,int count,int sign)
        {
            var start=anchor;
            float max=LDB.items.Select(Panel).prefabDesc.powerConnectDistance;
            for(int i=0;i<count;i++)
            {
                Vector3 east=Vector3.Cross(Vector3.up,start).normalized;
                var next=planet.aux.Snap(start+east*(sign*max*0.83f),true);
                float distance=(start-next).magnitude;
                if(distance>max || distance<PowerSimulation.NodeSpacing) yield break;
                yield return Part(Panel,next);
                start=next;
            }
        }

        internal const int GeothermalPlant=2213,Panel=2205,Pole=2201;
        internal static bool Offshore(GameHistoryData history,PrefabDesc model,int water)
        {
            if(water==0 || model==null || !model.windForcedPower || !model.allowBuildInWater ||
                model.waterTypes==null || Array.IndexOf(model.waterTypes,water)<0) return false;
            return !model.needBuildInWaterTech || history!=null && history.featureKeys!=null &&
                history.HasFeatureKey(1600000+2203);
        }

        internal static bool MayFloat(PlanetData world,PrefabDesc model)
        {
            return world!=null && model.windForcedPower && model.allowBuildInWater &&
                Offshore(GameMain.history,model,world.waterItemId);
        }

        internal static bool Water(PlanetData planet,Vector3 pos)
        {
            return planet!=null && planet.waterItemId!=0 && planet.data!=null &&
                planet.data.QueryModifiedHeight(pos.normalized)<planet.radius+planet.waterHeight;
        }
        internal static bool Lava(PlanetData planet) { return planet!=null && planet.waterItemId==-1; }

        // The placement tool checks every water contact, not just the centre of
        // the casing. A landfill or a shallow bank can invalidate yesterday's pad.
        internal static bool Submerged(PlanetData planet,PrefabDesc plant,Vector3 pos,Quaternion rot)
        {
            if(!Lava(planet) || planet.data==null || plant==null || !plant.geothermal ||
                plant.waterPoints==null || plant.waterPoints.Length==0 || plant.waterTypes==null ||
                Array.IndexOf(plant.waterTypes,planet.waterItemId)<0 || pos.sqrMagnitude<1) return false;
            float limit=planet.radius+planet.waterHeight-0.27f;
            foreach(var part in plant.waterPoints)
            {
                var point=pos+rot*new Vector3(part.x,planet.waterHeight,part.z);
                float level=planet.data.QueryModifiedHeight(point.normalized);
                if(!(level>0 && level<limit)) return false;
            }
            return true;
        }

        // Native CalculateGeothermalStrength generates a copy of a whole planet
        // when unloaded. Sample the already prepared terrain with the same probes.
        private static float Temperature(PlanetRawData data,Vector3 point)
        {
            float depth=196f-data.QueryModifiedHeight(point);
            return Mathf.Clamp(depth*(depth>0 ? 0.8f : 0.9f),-0.9f,0.3f);
        }

        internal static long Geothermal(PlanetData planet,Vector3 pos,Quaternion rot)
        {
            var model=LDB.items.Select(GeothermalPlant);
            if(model==null || !Submerged(planet,model.prefabDesc,pos,rot)) return 0;
            var probes=PowerSystem.gthDetectionPos;
            float strength=0;
            for(int i=0;i<probes.Length;i++)
            {
                if(i<2) strength+=Temperature(planet.data,pos)*0.1f;
                else
                {
                    var offset=rot*probes[i];
                    strength+=Temperature(planet.data,pos+offset)*0.08f;
                    strength+=Temperature(planet.data,pos+offset*2)*0.02f;
                }
            }
            return (long)(model.prefabDesc.genEnergyPerTick*(strength+1));
        }

        internal static long[] ArrayOutput(Vector3[] sky,IEnumerable<Vector3> points,float luminosity)
        {
            if(sky.Length==0 || luminosity<=0) return new long[2];
            var total=new long[sky.Length];
            foreach(var pos in points)
            {
                var p=Sunlight(sky,pos,luminosity);
                for(int i=0;i<total.Length;i++) total[i]+=p[i];
            }
            return new[]{total.Min(),total.Sum()/total.Length};
        }

        private sealed class Bank
        {
            internal long Until,Floor,Average;
            internal int Signature;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,Bank> arrays=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,Bank>();

        internal static long MarginalFloor(Vector3[] sky, IEnumerable<Vector3> live,
            IEnumerable<Vector3> added, float luminosity)
        {
            var before=live.ToArray();
            return Math.Max(0,ArrayOutput(sky,before.Concat(added),luminosity)[0]*9/10 -
                ArrayOutput(sky,before,luminosity)[0]*9/10);
        }

        internal static long SolarCapacity(PlanetFactory f,PowerNetwork net,bool firm)
        {
            var system=f.powerSystem;
            if(net==null || net.generators==null || system==null || system.genPool==null) return 0;
            int signature=17;
            int panels=0;
            foreach(int id in net.generators)
            {
                if(id<=0 || id>=system.genCursor) return 0;
                var unit=system.genPool[id];
                if(!unit.photovoltaic || unit.id!=id || unit.networkId!=net.id) continue;
                signature=unchecked(signature*31+id+new Vector3(unit.x,unit.y,unit.z).GetHashCode());
                panels++;
            }
            if(panels==0 || f.planet==null || f.planet.star==null) return 0;
            var bank=arrays.GetOrCreateValue(net);
            long tick=GameMain.gameTick;
            if(bank.Signature!=signature || tick>=bank.Until || tick<bank.Until-3600)
            {
                var points=net.generators.Select(id=>system.genPool[id])
                    .Where(g=>g.photovoltaic && g.id>0 && g.networkId==net.id)
                    .Select(g=>new Vector3(g.x,g.y,g.z));
                var output=ArrayOutput(StellarExposure.Directions(f.planet,tick),points,f.planet.luminosity);
                bank.Signature=signature;bank.Until=tick+3600;
                // Keep a derating margin between sampled phases.
                bank.Floor=output[0]*9/10;bank.Average=output[1];
            }
            return firm ? bank.Floor : bank.Average;
        }

        internal static long[] Sunlight(Vector3[] sky,Vector3 point,float luminosity)
        {
            var n=point.normalized;
            var panel=new PowerGeneratorComponent {x=n.x,y=n.y,z=n.z,photovoltaic=true,
                genEnergyPerTick=LDB.items.Select(Panel).prefabDesc.genEnergyPerTick};
            var power=new long[sky.Length];
            for(int i=0;i<power.Length;i++)
                power[i]=panel.EnergyCap_PV(sky[i].x,sky[i].y,sky[i].z,luminosity);
            return power;
        }
    }
}
