using System;
using System.Collections.Generic;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed class BeltSurfaceGrid
    {
        private readonly int segment, band, quarterTurns, extent;
        private readonly float longitude, latitude, longitudeStep, latitudeStep, radius;
        private readonly Dictionary<int, Vector2> rows;
        internal readonly PlanetAuxData Aux;

        internal BeltSurfaceGrid(PlanetData planet, Vector3 origin, Vector3 laneForward = default(Vector3), bool crossBands = false)
            : this(planet, origin, laneForward, crossBands, 65) { }

        internal BeltSurfaceGrid(PlanetData planet, Vector3 origin, Vector3 laneForward, bool crossBands, int extent)
        {
            this.extent = extent;
            Aux=planet.aux;
            segment = planet.aux.activeGrid.segment;
            band = BlueprintUtils.GetLongitudeSegmentCount(origin.normalized, segment);
            longitude = BlueprintUtils.GetSnappedLongitudeRad(origin.normalized, segment);
            latitude = BlueprintUtils.GetSnappedLatitudeRad(origin.normalized, segment);
            longitudeStep = BlueprintUtils.GetLongitudeRadPerGrid(origin.normalized, segment);
            latitudeStep = BlueprintUtils.GetLatitudeRadPerGrid(segment);
            radius = planet.realRadius + 0.2f;
            if (crossBands) rows = new Dictionary<int, Vector2>();
            if (laneForward.sqrMagnitude > 0)
            {
                Vector3 center = NativeWorld(new Cell(0, 0));
                Vector3 east = (NativeWorld(new Cell(1, 0)) - center).normalized;
                Vector3 north = (NativeWorld(new Cell(0, 1)) - center).normalized;
                quarterTurns = BeltRouting.Heading(Vector3.Dot(east, laneForward), Vector3.Dot(north, laneForward));
            }
        }

        internal Cell Cell(Vector3 position)
        {
            Vector3 direction = position.normalized;
            float north = BlueprintUtils.GetLatitudeRad(direction) - latitude;
            int y = Mathf.RoundToInt(north / latitudeStep);
            var row = Row(y);
            float east = Mathf.Repeat(BlueprintUtils.GetLongitudeRad(direction) - row.x + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
            var native = new Cell(Mathf.RoundToInt(east / row.y), y);
            return BeltRouting.Rotate(native, -quarterTurns);
        }

        internal Vector3 World(Cell cell)
        {
            return NativeWorld(BeltRouting.Rotate(cell, quarterTurns));
        }

        private Vector3 NativeWorld(Cell cell)
        {
            var row = Row(cell.Y);
            return BlueprintUtils.GetDir(row.x + cell.X * row.y, latitude + cell.Y * latitudeStep) * radius;
        }

        private Vector2 Row(int y)
        {
            if (rows == null) return new Vector2(longitude, longitudeStep);
            Vector2 row;
            if (rows.TryGetValue(y, out row)) return row;
            Vector3 at = BlueprintUtils.GetDir(longitude, latitude + y * latitudeStep);
            row = new Vector2(BlueprintUtils.GetSnappedLongitudeRad(at, segment), BlueprintUtils.GetLongitudeRadPerGrid(at, segment));
            rows.Add(y, row);
            return row;
        }

        internal bool Neighbors(Cell from, Cell to)
        {
            if (rows == null) return true;
            var a = BeltRouting.Rotate(from, quarterTurns);
            var b = BeltRouting.Rotate(to, quarterTurns);
            if (a.Y == b.Y || Row(a.Y).y == Row(b.Y).y) return true;
            // At a latitude boundary the two rings contain different numbers of tiles. Only
            // connect when the next row's tile is the nearest meridian to this one.
            var first = Row(a.Y);
            var second = Row(b.Y);
            float west = first.x + a.X * first.y, east = second.x + b.X * second.y;
            float gap = Mathf.Abs(Mathf.Repeat(west - east + Mathf.PI, 2 * Mathf.PI) - Mathf.PI);
            return gap <= Math.Min(first.y, second.y) * 0.5f + 0.000001f;
        }

        internal bool Contains(Cell cell)
        {
            int latitudeOffset = BeltRouting.Rotate(cell, quarterTurns).Y;
            float lat = latitude + latitudeOffset * latitudeStep;
            return Math.Abs(cell.X) <= extent && Math.Abs(cell.Y) <= extent && (rows == null ?
                BlueprintUtils.GetLongitudeSegmentCount(lat, segment) == band : Mathf.Abs(lat) < Mathf.PI * 0.5f - latitudeStep);
        }

        internal int Heading(Cell cell, Vector3 direction)
        {
            Vector3 origin = World(cell);
            Vector3 east = (World(new Cell(cell.X + 1, cell.Y)) - origin).normalized;
            Vector3 north = (World(new Cell(cell.X, cell.Y + 1)) - origin).normalized;
            return BeltRouting.Heading(Vector3.Dot(east, direction), Vector3.Dot(north, direction));
        }

        internal bool TryPort(Vector3 position, Vector3 forward, out Cell cell, out int heading)
        {
            cell = Cell(position + forward * 1.1f);
            Vector3 offset = World(cell) - position;
            float distance = offset.magnitude;
            heading = Heading(cell, forward);
            return Contains(cell) && distance >= 0.45f && distance <= 1.9f && Vector3.Dot(offset.normalized, forward) >= 0.7f;
        }

        internal static Cell Step(Cell cell, int heading)
        {
            switch (heading)
            {
                case 0: return new Cell(cell.X + 1, cell.Y);
                case 1: return new Cell(cell.X, cell.Y + 1);
                case 2: return new Cell(cell.X - 1, cell.Y);
                default: return new Cell(cell.X, cell.Y - 1);
            }
        }
    }
}
