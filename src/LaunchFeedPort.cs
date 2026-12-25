using System;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal struct LaunchFeedPort
    {
        internal Vector3 Center, End, Direction;
        internal Quaternion Rotation;
        internal int Span;

        internal static bool TryPlace(PlanetData planet, Vector3 belt, Vector3 side, Pose socket, float yaw, float gap, out LaunchFeedPort port)
        {
            return TryPlace(planet,belt,side,socket,yaw,gap,false,out port);
        }

        internal static bool TryPlaceOnGrid(PlanetData planet, Vector3 belt, Vector3 side, Pose socket, float yaw, float gap, out LaunchFeedPort port)
        {
            return TryPlace(planet,belt,side,socket,yaw,gap,true,out port);
        }

        private static bool TryPlace(PlanetData planet, Vector3 belt, Vector3 side, Pose socket, float yaw, float gap,
            bool usePlanetGrid, out LaunchFeedPort port)
        {
            port = new LaunchFeedPort();
            Quaternion orientation = Maths.SphericalRotation(belt, yaw);
            if (Vector3.Dot(orientation * socket.forward, side) < 0.93f) return false;
            port.Center = planet.aux.Snap(belt - orientation * (socket.position + socket.forward * gap), true);
            port.Rotation = Maths.SphericalRotation(port.Center, yaw);
            port.End = port.Center + port.Rotation * socket.position;
            Vector3 delta = port.End - belt;
            port.Direction = Vector3.ProjectOnPlane(delta, port.Center.normalized).normalized;
            if (usePlanetGrid)
            {
                // BuildTool_Inserter.CheckBuildConditions measures the span against the
                // grid at the building's center. One grid segment need not be one metre.
                return Vector3.Dot(port.Direction, port.Rotation * socket.forward) < -0.94f &&
                    BoxFeedPort.TryBeltSpan(planet,port.Center,belt,port.End,out port.Span);
            }
            port.Span = Math.Max(1, Mathf.RoundToInt(delta.magnitude + 0.3f));
            return delta.magnitude >= 0.93f && delta.magnitude <= 3.15f &&
                Vector3.Dot(port.Direction, port.Rotation * socket.forward) < -0.94f;
        }
    }
}
