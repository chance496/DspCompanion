using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Forecast only. The game owns the actual generation, catalyst, photon and grid registers.
    internal static class StellarExposure
    {
        internal sealed class Site
        {
            internal PlanetData World;
            internal Vector3 Point;
            internal Output Profile;
            internal double Score { get { return Profile.Score; } }
        }

        internal sealed class Orbit
        {
            private readonly PlanetData world;
            private readonly Vector3[] sky;
            private readonly float step,aperture,eta;
            private readonly long budget;
            private readonly bool photons;

            internal Orbit(PlanetData planet,long tick,float radius,float efficiency,bool produce,long power)
            {
                world=planet;
                sky=Directions(planet,tick);
                step=(float)(Year(planet)/sky.Length);
                aperture=(float)(radius/(40000.0*planet.sunDistance));
                eta=efficiency;
                photons=produce;
                budget=power;
            }

            internal Site At(Vector3 point,int lens=0)
            {
                return new Site {World=world,Point=point,Profile=Receiver(sky,step,point,aperture,eta,photons,
                    lens,lens==0 ? 0 : Refraction(world),budget)};
            }

            // Sampling a coarse globe costs no terrain generation. Snap to the actual
            // construction grid and test the ports only on the selected body.
            internal IEnumerable<Site> Globe()
            {
                foreach(float latitude in new[]{-84f,-75f,-60f,-45f,-30f,-15f,0f,15f,30f,45f,60f,75f,84f})
                {
                    float lat=latitude*Mathf.Deg2Rad;
                    int count=Math.Max(4,(int)Math.Round(16*Mathf.Cos(lat)));
                    for(int i=0;i<count;i++)
                    {
                        float a=2*Mathf.PI*i/count;
                        var pos=new Vector3(Mathf.Sin(a)*Mathf.Cos(lat),Mathf.Sin(lat),Mathf.Cos(a)*Mathf.Cos(lat));
                        yield return At(pos*world.realRadius);
                    }
                }
            }
        }

        internal static Site[] Rank(IEnumerable<PlanetData> planets,long tick,float radius,float efficiency,bool photons,long budget)
        {
            if(budget<=0 || efficiency<=0) return new Site[0];
            return planets.Where(p=>p!=null && p.type!=EPlanetType.Gas && p.sunDistance>0 && p.realRadius>0)
                .SelectMany(p=>new Orbit(p,tick,radius,efficiency,photons,budget).Globe())
                .Where(s=>s.Score>0).OrderByDescending(s=>s.Score).ThenBy(s=>s.World.id).ToArray();
        }

        internal struct Output
        {
            internal long Mean,Minimum,Request,Opening;
            internal int Lit;
            internal double Score { get { return Mean+Minimum*0.20; } }
        }

        internal static double Year(PlanetData world)
        {
            var primary=world.orbitAroundPlanet??world;
            return Math.Max(1,Math.Abs(primary.orbitalPeriod));
        }

        // Spread samples across orbital seasons. Respect the signed rotation period and
        // evaluate the moon's own position, not the centre of the parent gas giant.
        internal static Vector3[] Directions(PlanetData world,long tick)
        {
            double year=Year(world);
            double days=world.rotationPeriod==0 ? 1 : Math.Abs(year/world.rotationPeriod-1);
            int count=(int)Math.Min(256,Math.Max(96,Math.Ceiling(days*16)));
            var result=new Vector3[count];
            for(int i=0;i<count;i++)
            {
                VectorLF3 center;
                Quaternion rotation;
                double offset=i+(days>16 ? (i*0.61803398875)%1 : 0);
                world.PredictUPose(tick/60.0+year*offset/count,out center,out rotation);
                result[i]=((Vector3)Maths.QInvRotateLF(rotation,(world.star.uPosition-center).normalized)).normalized;
            }
            return result;
        }

        internal static float Refraction(PlanetData world)
        {
            double radius=world.realRadius,ion=radius+0.6*Math.Max(0,world.ionHeight);
            return ion>radius ? (float)(Math.Sqrt(ion*ion-radius*radius)/ion) : 0;
        }

        internal static Output Receiver(Vector3[] sky,float seconds,Vector3 site,float aperture,float efficiency,
            bool photons,int catalyst,float ion,long budget)
        {
            var item=LDB.items.Select(PhotonSupply.Receiver);
            if(sky.Length==0 || item==null || item.prefabDesc==null || efficiency<=0 || budget<=0) return new Output();
            var pos=site.normalized;
            var receiver=new PowerGeneratorComponent {gamma=true,x=pos.x,y=pos.y,z=pos.z,
                genEnergyPerTick=item.prefabDesc.genEnergyPerTick,productId=photons?PhotonSupply.Item:0,
                catalystId=catalyst,catalystCount=(short)(catalyst>0 ? 1 : 0),ionEnhance=ion};
            var result=new Output { Minimum=long.MaxValue };
            int opening=Math.Max(1,Math.Min(sky.Length,(int)Math.Ceiling(120/Math.Max(1,seconds))));
            int sample=0;
            // Settle over a full illumination cycle before measuring the next one.
            for(int pass=0;pass<2;pass++)
            foreach(var ray in sky)
            {
                long wanted=receiver.EnergyCap_Gamma_Req(ray.x,ray.y,ray.z,aperture,efficiency);
                float response=wanted>budget ? (float)((double)budget/wanted) : 1f;
                receiver.EnergyCap_Gamma(response);
                receiver.warmup=Math.Max(0,Math.Min(1,receiver.warmup+receiver.warmupSpeed*60*seconds));
                if(pass==0)
                {
                    if(sample++<opening) result.Opening+=receiver.capacityCurrentTick;
                    continue;
                }
                long produced=receiver.capacityCurrentTick;
                if(produced>0) result.Lit++;
                result.Minimum=Math.Min(result.Minimum,produced);
                result.Mean+=produced;
                result.Request+=wanted;
            }
            result.Opening/=opening;
            result.Mean/=sky.Length;
            result.Request/=sky.Length;
            return result;
        }
    }
}
