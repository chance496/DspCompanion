using System;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class LaunchWindow
    {
        private const int WindowStep = 120;
        private readonly PlanetData planet;
        private readonly DysonSphere sphere;
        private readonly int[] orbits;
        private readonly Sample[] samples;
        internal bool HasOrbit { get { return orbits.Length > 0; } }
        internal struct Result { internal int Orbit, Shots, GapShots; internal int[] ShotsBySample; }

        private sealed class Sample
        {
            internal VectorLF3 Center;
            internal Quaternion Rotation;
            internal VectorLF3[] Blockers;
            internal double[] Radius;
        }

        internal LaunchWindow(PlanetData planet, DysonSphere sphere, long startTick)
        {
            this.planet = planet;
            this.sphere = sphere;
            orbits = Enumerable.Range(1, sphere.swarm.orbitCursor - 1)
                .Where(id => sphere.swarm.orbits[id].id == id && sphere.swarm.orbits[id].enabled).ToArray();
            samples = PredictWindows(startTick);
        }

        internal int WindowTicks { get { return WindowStep * samples.Length; } }

        internal Result Evaluate(Vector3 position, PrefabDesc desc, double ratio)
        {
            return Evaluate(position,desc,ratio,null,0);
        }

        internal Result Evaluate(Vector3 position, PrefabDesc desc, double ratio,int[] active,int fixedOrbit)
        {
            var plan = new Result();
            if (!desc.isEjector)
            {
                plan.Shots = LaunchSimulation.Simulate(new[] { true }, samples.Length * WindowStep,
                    desc.siloChargeFrame, desc.siloColdFrame, ratio);
                return plan;
            }
            foreach (int orbit in orbits)
            {
                if (fixedOrbit>0 && orbit!=fixedOrbit) continue;
                bool[] windows = samples.Select(sample => Visible(sample, position, desc, orbit)).ToArray();
                int[] profile=active==null ? null : new int[samples.Length];
                int shots = LaunchSimulation.Simulate(windows, WindowStep, desc.ejectorChargeFrame, desc.ejectorColdFrame, ratio,profile);
                int gap=profile==null ? 0 : PhaseCPolicy.GapShots(active,profile);
                if (shots > plan.Shots || shots==plan.Shots && gap>plan.GapShots)
                {
                    plan.ShotsBySample=profile;
                    plan.GapShots=gap;
                    plan.Shots = shots;
                    plan.Orbit = orbit;
                }
            }
            return plan;
        }

        internal bool Fires(Vector3 position,PrefabDesc desc,double ratio,int orbit,int start,int end)
        {
            if (end<=start || !orbits.Contains(orbit)) return false;
            bool[] windows=samples.Skip(start).Take(end-start).Select(s=>Visible(s,position,desc,orbit)).ToArray();
            return LaunchSimulation.Simulate(windows,WindowStep,desc.ejectorChargeFrame,desc.ejectorColdFrame,ratio)>0;
        }

        private bool Visible(Sample sample, Vector3 position, PrefabDesc desc, int orbit)
        {
            VectorLF3 up = Maths.QRotateLF(sample.Rotation, position.normalized);
            VectorLF3 center = sphere.starData.uPosition;
            VectorLF3 start = sample.Center + up * (position.magnitude + desc.ejectorMuzzleY), beam = VectorLF3.zero;
            for (int i = 0; i < 2; i++)
            {
                VectorLF3 target = center + VectorLF3.Cross(sphere.swarm.orbits[orbit].up, center - start).normalized * sphere.swarm.orbits[orbit].radius;
                beam = (target - start).normalized;
                if (i == 0)
                {
                    double sine = VectorLF3.Dot(up, beam);
                    double height = desc.ejectorPivotY + (desc.ejectorMuzzleY - desc.ejectorPivotY) / Math.Max(0.1, Math.Sqrt(Math.Max(0, 1 - sine * sine)));
                    start = sample.Center + up * (position.magnitude + height);
                }
            }
            if (!LaunchSimulation.CanAim(VectorLF3.Dot(up, beam)))
                return false;
            for (int i = 0; i < sample.Blockers.Length; i++)
            {
                VectorLF3 delta = sample.Blockers[i] - start;
                double depth = VectorLF3.Dot(delta, beam);
                if (depth > 0 && delta.sqrMagnitude - depth * depth < sample.Radius[i] * sample.Radius[i])
                    return false;
            }
            return true;
        }

        private Sample[] PredictWindows(long startTick)
        {
            PlanetData[] blocking = sphere.starData.planets.Where(other => other.id != planet.id && other.id <= planet.id + 2 &&
                other.realRadius > 1f).ToArray();
            double orbit = planet.orbitAroundPlanet == null ? planet.orbitalPeriod : planet.orbitAroundPlanet.orbitalPeriod;
            double day = Math.Abs(planet.rotationPeriod - orbit) < 1 ? Math.Abs(orbit) :
                Math.Abs(1 / (1 / planet.rotationPeriod - 1 / orbit));
            double horizon = Math.Min(1500, Math.Max(300, day));
            int count = (int)Math.Ceiling(horizon * 60 / WindowStep);
            var result = new Sample[count];
            for (int i = 0; i < count; i++)
            {
                double time = (startTick + (i + 0.5) * WindowStep) / 60;
                var sample = new Sample { Blockers = new VectorLF3[blocking.Length], Radius = new double[blocking.Length] };
                planet.PredictUPose(time, out sample.Center, out sample.Rotation);
                for (int j = 0; j < blocking.Length; j++)
                {
                    Quaternion rotation;
                    blocking[j].PredictUPose(time, out sample.Blockers[j], out rotation);
                    float radius = sphere.starData.galaxy.astrosData[blocking[j].id].uRadius;
                    sample.Radius[j] = (radius > 1 ? radius : blocking[j].realRadius) + 120;
                }
                result[i] = sample;
            }
            return result;
        }
    }
}
