using System;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Kinematic movement of the separate companion body. Placement, terrain
    // support, cargo transfer and drone reach always use the physical factory.
    internal static class CompanionTransit
    {
        internal static bool Enabled=true;
        internal static bool Active { get { return Enabled && AutomationActor.IsCompanion; } }

        internal static bool On(PlanetData planet)
        {
            if(!Active || planet==null || planet.type==EPlanetType.Gas) return false;
            var local=AutomationActor.Current.planetData;
            return local!=null && local.data!=null && local.id==planet.id &&
                (local==planet || local.factory!=null && local.factory.planet==planet);
        }

        internal static bool Project(PlanetData planet,Vector3 point,out Vector3 ground)
        {
            ground=Vector3.zero;
            if(!On(planet) || point.sqrMagnitude<0.01f) return false;
            var up=point.normalized;
            var local=AutomationActor.Current.planetData;
            float height=local.data.QueryModifiedHeight(up);
            if(!(height>0) || float.IsInfinity(height)) return false;
            if(local.waterItemId!=0) height=Math.Max(height,local.radius+local.waterHeight);
            ground=up*height;
            return true;
        }

        // Rotate along the minor arc, with an explicit tangent at the antipode.
        // A chord to a distant target would slow to zero on the far hemisphere.
        internal static Vector3 Step(Player worker,Vector3 target)
        {
            var here=worker.position;
            var mecha=worker.mecha;
            if(here.sqrMagnitude<1 || target.sqrMagnitude<1 || mecha.walkSpeed<=0) return here;
            var up=here.normalized;
            var goal=target.normalized;
            var side=Vector3.Cross(up,goal);
            double arc=Math.Atan2(side.magnitude,Vector3.Dot(up,goal));
            if(arc<0.000001) return here;
            var tangent=side.sqrMagnitude>1e-10f ? Vector3.Cross(side.normalized,up) :
                Maths.SphericalRotation(here,0).Forward();
            // The knees of a landed mecha take 0.7 s of its next stride.
            long rest=GameMain.gameTick-touchdown;
            if(rest>=0 && rest<42) return here;
            float stride=mecha.walkSpeed/60f;
            double angle=Math.Min(arc,stride/here.magnitude);
            var next=angle>=arc ? goal : up*(float)Math.Cos(angle)+tangent*(float)Math.Sin(angle);
            Vector3 ground;
            if(!Project(worker.planetData,next,out ground)) return here;
            float paid=PayStride(mecha);
            if(GameMain.gameTick%43200==0) Debug.Log("DSP Layout Planner site search: walk tick="+GameMain.gameTick+
                " speed="+mecha.walkSpeed+" joules="+(paid*StrideCost(mecha)).ToString("F1"));
            return Vector3.MoveTowards(here,ground,FuelBudget.PaidSpeed(mecha.walkSpeed,paid)/60f);
        }

        // PlayerMove_Drift ends with the last charge and PlayerMove_Walk takes over:
        // the mecha sinks and crosses the sea floor, at 2 m/s without energy.
        internal static Vector3 Wade(Player worker,Vector3 target)
        {
            var here=worker.position;
            var mecha=worker.mecha;
            var data=AutomationActor.Current.planetData.data;
            long rest=GameMain.gameTick-touchdown;
            if(data==null || here.sqrMagnitude<1 || target.sqrMagnitude<1 || mecha.walkSpeed<=0 || rest>=0 && rest<42) return here;
            // The surface lies meters above and must not use up the stride.
            float pace=FuelBudget.PaidSpeed(mecha.walkSpeed,PayStride(mecha))/60f;
            var up=Turn(here.normalized,target.normalized,pace/here.magnitude);
            float floor=data.QueryModifiedHeight(up);
            if(!(floor>0) || float.IsInfinity(floor)) return here;
            return floor<here.magnitude ? up*Mathf.MoveTowards(here.magnitude,floor,.15f) :
                Vector3.MoveTowards(here,up*floor,pace);
        }

        // Use atan2 for the last few centimetres as well as nearly opposite points.
        // Both cases can round to a dot product of +/-1 on a 200 m planet.
        // PlayerMove_Walk.UseWalkEnergy at full stride, including the speed surcharge.
        internal static float PayStride(Mecha mecha)
        {
            double cost=StrideCost(mecha);
            if(mecha.energyChanges!=null) mecha.MarkEnergyChange(3,-cost);
            return mecha.UseEnergy(cost);
        }

        // Resting on the projected water surface needs the same support as a moving drift.
        internal static bool SupportDrift(Player worker)
        {
            if(worker==null || worker.mecha==null) return false;
            // The flight to another planet carries its own price.
            if(FlightReturn.Owed(worker)) return true;
            var planet=worker.planetData;
            if(worker.movementState>=EMovementState.Fly || planet==null || planet.waterItemId==0 ||
                !Active || planet.type==EPlanetType.Gas || worker.position.magnitude>planet.radius+planet.waterHeight+.05f) return true;
            if(planet.data==null) return false;
            float height=planet.data.QueryModifiedHeight(worker.position.normalized);
            if(height>=planet.radius+planet.waterHeight-.4f && height>=planet.realRadius-.8f) return true;
            var mecha=worker.mecha;
            if(mecha.coreEnergy<=500000) return false;
            double cost=3.5*Math.Sqrt(planet.realRadius)*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio/60;
            if(mecha.energyChanges!=null) mecha.MarkEnergyChange(4,-cost);
            return mecha.UseEnergy(cost)>=.99f;
        }

        private static double StrideCost(Mecha mecha)
        {
            return mecha.walkPower/60*Math.Max(1f,mecha.walkSpeed/6f)*mecha.reactorPowerConsRatio;
        }

        internal static Vector3 Turn(Vector3 up,Vector3 goal,double angle)
        {
            var axis=Vector3.Cross(up,goal);
            double left=Math.Atan2(axis.magnitude,Vector3.Dot(up,goal));
            if(left<=angle) return goal;
            var tangent=axis.sqrMagnitude>1e-10f ? Vector3.Cross(axis.normalized,up) :
                Maths.SphericalRotation(up,0).Forward();
            return (up*(float)Math.Cos(angle)+tangent*(float)Math.Sin(angle)).normalized;
        }


        private static long touchdown=long.MinValue/2,departure=long.MinValue/2;
        internal static void Touchdown() { touchdown=GameMain.gameTick; }

        // A trip to another planet lifts off with 85% of the core charge.
        internal static void SaveCharge() { departure=GameMain.gameTick; }

        // Native planetary flight runs at 2.5 times the walking speed. The
        // rest is take-off, gathering speed, and the landing.
        internal static double FlightSeconds(Mecha mecha,double arc,double height)
        {
            double speed=Math.Max(0.1,mecha.walkSpeed)*2.5;
            return arc/speed+0.35+22.5/speed+Math.Max(0,height-15)*1.5/speed;
        }

        internal static double FlightEnergy(Mecha mecha,PlanetData planet,double arc,double height)
        {
            double speed=Math.Max(0.1,mecha.walkSpeed)*2.5;
            return (FlightSeconds(mecha,arc,height)*3.5*Math.Sqrt(planet.realRadius)*mecha.thrustPowerPerAcc+
                arc/speed*mecha.walkPower*1.5625*Math.Max(1,speed/6)+
                height*15*mecha.thrustPowerPerAcc+mecha.jumpEnergy)*mecha.reactorPowerConsRatio;
        }

        private static bool Flies(Player worker,double arc,out double saved)
        {
            saved=0;
            var mecha=worker.mecha;
            var planet=worker.planetData;
            if(mecha==null || mecha.thrusterLevel<1 || mecha.walkSpeed<=0 || !On(planet) || !planet.factoryLoaded ||
                worker!=AutomationActor.Current || worker.movementState!=EMovementState.Walk) return false;
            double walk=arc/mecha.walkSpeed;
            saved=walk-FlightSeconds(mecha,arc,15);
            if(saved<=0.5) return false;
            double cost=FlightEnergy(mecha,planet,arc,15),left=(mecha.coreEnergy-cost)/mecha.coreEnergyCap;
            long since=GameMain.gameTick-departure;
            if(left<(since>=0 && since<600 ? 0.85 : 0.2)) return false;
            // The reactor makes about a megawatt and a flight takes four. A full
            // core flies anywhere, a low one only where a joule saves the most.
            return saved>=(cost-walk*mecha.walkPower)*0.45e-6*Math.Max(0,(0.7-left)*2);
        }

        internal static float WalkSpeed(Player worker)
        {
            var m=worker.mecha;
            float speed=Math.Max(.1f,m.walkSpeed);
            if(!AutomationActor.IsCompanion || worker!=AutomationActor.Current) return speed;
            double cost=StrideCost(m);
            if(cost<=0 || m.coreEnergy>=cost) return speed;
            return FuelBudget.PaidSpeed(speed,(float)((m.coreEnergy+ReactorFuel.Income(m)/60)/cost));
        }

        internal static double TravelSeconds(Player worker,double arc)
        {
            double saved;
            return Flies(worker,arc,out saved) ? FlightSeconds(worker.mecha,arc,15) : arc/WalkSpeed(worker);
        }

        internal static SurfaceWalkMap.Path Flight(Player worker,Vector3 stand)
        {
            double saved;
            if(!On(worker.planetData) || !InterplanetaryFlight.Free(worker)) return null;
            float arc=SurfaceGround.ArcLength(worker.planetData,worker.position,stand);
            Vector3 ground;
            if((worker.position.normalized+stand.normalized).sqrMagnitude<0.0001f || !Flies(worker,arc,out saved) ||
                !Project(worker.planetData,stand,out ground)) return null;
            return new SurfaceWalkMap.Path { Points=new[]{ground},Length=arc+30,FlightAltitude=15,
                FlightSeconds=FlightSeconds(worker.mecha,arc,15) };
        }

        internal static SurfaceWalkMap.Path Approach(PlanetData planet,Vector3 from,Vector3 target,float preferred,float range)
        {
            Vector3 stand;
            var towards=Vector3.ProjectOnPlane(from-target,target.normalized).normalized;
            float offset=Math.Min(preferred,range*0.90f);
            if(!Project(planet,target+towards*offset,out stand) || (stand-target).sqrMagnitude>range*range)
            {
                if(!Project(planet,target,out stand) || (stand-target).sqrMagnitude>range*range) return null;
            }
            return new SurfaceWalkMap.Path { Points=new[]{stand},Length=SurfaceGround.ArcLength(planet,from,stand) };
        }
    }
}
