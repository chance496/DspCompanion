using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class PlanetPowerSites
    {
        internal const int MaxAdditions = 12, BeamWidth = 8;

        // Walk the perimeter of each successive square of snapped cells.
        internal static IEnumerable<Vector3> Near(PlanetData planet, Vector3 center, int rings)
        {
            Quaternion rotation = Maths.SphericalRotation(center,0);
            float step = planet.realRadius * BlueprintUtils.GetLatitudeRadPerGrid(planet.aux.activeGrid.segment);
            Vector3 east = rotation.Right()*step, north = rotation.Forward()*step;
            var seen = new HashSet<Vector3> { center };
            for (int r=1; r<=rings; r++)
            for (int side=0; side<4; side++)
            for (int k=-r; k<r; k++)
            {
                int x = side==0 ? r : side==1 ? -k : side==2 ? -r : k;
                int y = side==0 ? k : side==1 ? r : side==2 ? -k : -r;
                var point = planet.aux.Snap(center+east*x+north*y,true);
                if (seen.Add(point)) yield return point;
            }
        }

        internal static IEnumerable<Vector3> Covering(PlanetData planet, Vector3 consumer, float cover, Vector3 stand, float reach)
        {
            // Check snapped building sites throughout the small coverage disk, including across grid bands.
            var tangent = Maths.SphericalRotation(consumer, 0);
            Vector3 east = tangent.Right(), north = tangent.Forward();
            var seen = new HashSet<Vector3>();
            int bound = (int)Mathf.Ceil(cover + 1);
            for (int y = -bound; y <= bound; y++)
                for (int x = -bound; x <= bound; x++)
                {
                    Vector3 pos = planet.aux.Snap(consumer + x * east + y * north, true);
                    if (seen.Add(pos) && (pos - stand).sqrMagnitude <= reach * reach &&
                        (pos.normalized - consumer.normalized).sqrMagnitude * (planet.realRadius + 0.2f) * (planet.realRadius + 0.2f) <= cover * cover)
                        yield return pos;
                }
        }

        internal static IEnumerable<Vector3> WithinReach(PlanetData planet, Vector3 center, Vector3 approach, float reach)
        {
            var sampled = new List<Vector3>();
            Vector3 east = Maths.SphericalRotation(center, 0).Right();
            Vector3 north = Maths.SphericalRotation(center, 0).Forward();
            foreach (float radius in new[] { 0f, 5f, 9f, 13f, 18f, 24f, 31f })
            {
                int points = radius == 0 ? 1 : (radius < 18f ? 8 : 12);
                for (int i = 0; i < points; i++)
                {
                    float angle = i * (2 * Mathf.PI / points);
                    Vector3 position = planet.aux.Snap(center + radius * (Mathf.Cos(angle) * east + Mathf.Sin(angle) * north), true);
                    if ((position - approach).sqrMagnitude > reach * reach || sampled.Any(p => (p - position).sqrMagnitude < 0.25f)) continue;
                    sampled.Add(position);
                    yield return position;
                }
            }
        }

        // An extractor, its receiving sorter and the refinery can all fit in the
        // 80 m construction radius while belonging to different power districts.
        internal static IEnumerable<Vector3> LoadDistricts(Vector3 center, Vector3 stand, float reach,
            IEnumerable<Vector3> consumers)
        {
            var surveyed = new List<Vector3> { center };
            foreach (var socket in consumers.OrderByDescending(p => (p - center).sqrMagnitude))
            {
                if ((socket - stand).sqrMagnitude > reach * reach ||
                    surveyed.Any(other => (other - socket).sqrMagnitude <= 24f * 24f)) continue;
                surveyed.Add(socket);
                yield return socket;
            }
        }
    }
}
