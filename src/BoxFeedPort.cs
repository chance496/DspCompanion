using System;
using System.Collections.Generic;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal struct BoxFeedPort
    {
        internal Cell Tile;
        internal int Heading, Span;
        internal Vector3 Direction;

        internal static BuildPreview Export(int entity, int slot, Vector3 socket, int span, ItemProto sorter, int item, BuildPreview firstBelt)
        {
            var rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(firstBelt.lpos - socket, socket.normalized), socket.normalized);
            return new BuildPreview { item = sorter, desc = sorter.prefabDesc, lpos = socket, lpos2 = firstBelt.lpos,
                lrot = rotation, lrot2 = rotation, condition = EBuildCondition.Ok, inputObjId = entity, inputFromSlot = slot,
                inputToSlot = 1, output = firstBelt, outputToSlot = -1, filterId = item, parameters = new[] { span }, paramCount = 1 };
        }

        internal static IEnumerable<BoxFeedPort> Candidates(BeltSurfaceGrid grid, Vector3 socket, Vector3 outward,
            PlanetData planet = null, Vector3 facility = default(Vector3))
        {
            Cell center = grid.Cell(socket + outward * 2);
            for (int x = -2; x <= 2; x++)
                for (int y = -2; y <= 2; y++)
                {
                    var cell = new Cell(center.X + x, center.Y + y);
                    if (!grid.Contains(cell)) continue;
                    Vector3 tile = grid.World(cell), delta = tile - socket;
                    float distance = delta.magnitude;
                    Vector3 direction = Vector3.ProjectOnPlane(delta, tile.normalized).normalized;
                    if (Vector3.Dot(direction, outward) < 0.9f) continue;
                    int span;
                    if (planet != null)
                    {
                        if (!TryBeltSpan(planet, facility, tile, socket, out span)) continue;
                    }
                    else
                    {
                        if (distance < 0.93f || distance > 3.15f) continue;
                        span = Math.Max(1, Mathf.RoundToInt(distance + 0.3f));
                    }
                    for (int heading = 0; heading < 4; heading++)
                    {
                        var next = BeltSurfaceGrid.Step(cell, heading);
                        if (!grid.Contains(next) || Math.Abs(Vector3.Dot(direction, (grid.World(next) - tile).normalized)) > 0.15f) continue;
                        yield return new BoxFeedPort { Tile = cell, Heading = heading, Direction = direction,
                            Span = span };
                    }
                }
        }

        internal static bool TryBeltSpan(PlanetData planet, Vector3 center, Vector3 belt, Vector3 socket, out int span)
        {
            span = 0;
            float distance = (socket - belt).sqrMagnitude;
            if (distance < 1f || distance > 5.5f * 5.5f) return false;
            float segments = planet.aux.mainGrid.CalcSegmentsAcross(center,belt,socket);
            float height = (socket.magnitude - belt.magnitude) / 0.2f;
            if (segments > 3.499f || segments * segments + height * height < 0.88f * 0.88f) return false;
            span = Mathf.RoundToInt(Mathf.Clamp(segments,1,3));
            return true;
        }
    }
}
