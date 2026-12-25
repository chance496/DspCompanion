using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class FullSpherePlan
    {
        // All candidate nodes fit after five normal 15-degree stress upgrades.
        internal const int RequiredLatitude = 75;
        internal readonly Vector3[] Positions;
        internal readonly int[][] Faces;
        internal readonly KeyValuePair<int, int>[] Edges;
        internal readonly int Structure, Cells;
        private readonly int[] nodeLatitudes;
        private readonly HashSet<long> edgeKeys;
        private static FullSpherePlan cached;
        private static FullSpherePlan[] designs;
        private static float cachedRadius;
        private static int cachedLayer, cachedRocketTicks, cachedSailTicks;

        private FullSpherePlan(Vector3[] positions, int[][] faces, float radius, int layerId, float tilt = 1.5f)
        {
            var rotation = Quaternion.AngleAxis(tilt, Vector3.right);
            Positions = positions.Select(point => rotation * point.normalized * radius).ToArray();
            // UIDysonBrush_Node._OnUpdate and UIDysonBrush_Frame.CheckCondition round both limits.
            nodeLatitudes = Positions.Select(p => Mathf.RoundToInt(Mathf.Asin(Mathf.Clamp01(Mathf.Abs(p.normalized.y))) * Mathf.Rad2Deg)).ToArray();
            Faces = faces;
            var edges = new SortedDictionary<long, KeyValuePair<int, int>>();
            foreach (int[] face in Faces)
            {
                Vector3 center = face.Aggregate(Vector3.zero, (sum, id) => sum + Positions[id]).normalized;
                if (Vector3.Dot(Vector3.Cross(Positions[face[0]], Positions[face[1]]), center) < 0)
                    Array.Reverse(face);
                foreach (int id in face)
                    if ((Positions[id].normalized - center).sqrMagnitude > 0.16099441f ||
                        Math.Asin(Math.Min(1, Math.Abs(Positions[id].normalized.y))) * Mathf.Rad2Deg > RequiredLatitude)
                        throw new InvalidOperationException("쉘 패널이 연구 위도 또는 게임의 패널 크기 제한을 벗어났습니다.");
                for (int i = 0; i < face.Length; i++)
                {
                    int a = Math.Min(face[i], face[(i + 1) % face.Length]);
                    int b = Math.Max(face[i], face[(i + 1) % face.Length]);
                    float chord = (Positions[a].normalized - Positions[b].normalized).sqrMagnitude;
                    if (chord < 0.0051122503f || chord > 0.26832402f)
                        throw new InvalidOperationException("게임의 프레임 길이 제한을 벗어났습니다.");
                    edges[EdgeKey(a, b)] = new KeyValuePair<int, int>(a, b);
                }
            }
            Edges = edges.Values.ToArray();
            edgeKeys = new HashSet<long>(edges.Keys);
            DysonSphereLayer layer = Model(radius, layerId);
            if (!EnclosesStar(layer))
                throw new InvalidOperationException("쉘 패널이 항성의 전 입체각을 덮지 못했습니다.");
            LayerProgress progress = Read(layer);
            Structure = checked((int)progress.Structure);
            Cells = checked((int)progress.Cells);
        }

        private static long EdgeKey(int a, int b)
        {
            return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
        }

        internal static FullSpherePlan Select(float radius, int layerId, int rocketTicks, int sailTicks)
        {
            if (cached != null && radius == cachedRadius && layerId == cachedLayer && rocketTicks == cachedRocketTicks && sailTicks == cachedSailTicks)
                return cached;
            var candidates = new List<FullSpherePlan> {
                Cube(radius, layerId), Rings(radius, layerId, 70), Rings(radius, layerId, 73), PolarBands(radius, layerId)
            };
#if COMPANION_ONLY
            AddLearnedBands(candidates, radius, layerId, LearnedPatterns.PolarLimit);
#endif
            cached = candidates.OrderBy(plan => (long)plan.Structure * rocketTicks + (long)plan.Cells * sailTicks)
                .ThenBy(plan => plan.Structure).First();
            designs = candidates.ToArray();
            cachedRadius = radius;
            cachedLayer = layerId;
            cachedRocketTicks = rocketTicks;
            cachedSailTicks = sailTicks;
            return cached;
        }

        internal static FullSpherePlan Match(DysonSphereLayer layer, int rocketTicks, int sailTicks)
        {
            if (!HasPlanMarker(layer)) return null;
            var preferred = Select(layer.orbitRadius, layer.id, rocketTicks, sailTicks);
            return preferred.Owns(layer) ? preferred : designs.FirstOrDefault(d => d != preferred && d.Owns(layer));
        }

        // Keep older designs in the search so saved layers still match.
        // The signed blueprint latitude is a hint. The native mesh and launch
        // cost decide whether it is usable at this particular orbit radius.
        private static void AddLearnedBands(List<FullSpherePlan> candidates, float radius, int layer, int latitude)
        {
            if (latitude < 70 || latitude > RequiredLatitude) return;
            try
            {
                // Allow for the 0.125 degree tilt while keeping each step at
                // most 30 degrees and the first ring at the first unlock.
                candidates.Add(PolarBands(radius, layer, 45f, latitude - 0.25f));
            }
            catch (InvalidOperationException)
            {
                // A rejected geometry must not invalidate the four original designs.
            }
        }

        private static FullSpherePlan PolarBands(float radius, int layer, float middleLatitude = 44f, float polarLatitude = 70.5f)
        {
            // Twelve equatorial sectors fit the first latitude unlock. Six sectors
            // fit each smaller polar circle, with pentagons joining the two grids.
            const int sectors = 12, cap = sectors / 2, hemisphere = 2 * sectors + cap;
            var positions = new Vector3[2 * hemisphere];
            var faces = new List<int[]>();
            for (int side = 0; side < 2; side++)
            {
                int start = side * hemisphere, middle = start + sectors, top = middle + sectors;
                for (int ring = 0; ring < 3; ring++)
                {
                    int count = ring == 2 ? cap : sectors;
                    float latitude = (side == 0 ? 1 : -1) * (ring == 0 ? 15f : ring == 1 ? middleLatitude : polarLatitude) * Mathf.Deg2Rad;
                    for (int i = 0; i < count; i++)
                    {
                        float longitude = i * 2f * Mathf.PI / count;
                        positions[start + ring * sectors + i] = new Vector3(Mathf.Cos(latitude) * Mathf.Sin(longitude),
                            Mathf.Sin(latitude), Mathf.Cos(latitude) * Mathf.Cos(longitude));
                    }
                }
                for (int i = 0; i < sectors; i++)
                {
                    int next = (i + 1) % sectors;
                    faces.Add(new[] { start + i, start + next, middle + next, middle + i });
                }
                for (int i = 0; i < cap; i++)
                    faces.Add(new[] { middle + 2 * i, middle + 2 * i + 1, middle + (2 * i + 2) % sectors,
                        top + (i + 1) % cap, top + i });
                faces.Add(Enumerable.Range(top, cap).ToArray());
            }
            for (int i = 0; i < sectors; i++)
            {
                int next = (i + 1) % sectors;
                faces.Add(new[] { i, next, hemisphere + next, hemisphere + i });
            }
            return new FullSpherePlan(positions, faces.ToArray(), radius, layer, 0.125f);
        }

        private static FullSpherePlan Cube(float radius, int layer)
        {
            var ids = new Dictionary<Tuple<int, int, int>, int>();
            var positions = new List<Vector3>();
            var faces = new List<int[]>();
            Func<int, float> axis = value => (float)Math.Tan(Math.PI * value / 12);
            foreach (int side in new[] { -3, 3 })
                for (int normal = 0; normal < 3; normal++)
                    for (int u = -3; u < 3; u += 2)
                        for (int v = -3; v < 3; v += 2)
                        {
                            var face = new int[4];
                            for (int corner = 0; corner < 4; corner++)
                            {
                                int a = u + (corner == 1 || corner == 2 ? 2 : 0), b = v + (corner >= 2 ? 2 : 0);
                                int x = normal == 0 ? side : normal == 1 ? b : a;
                                int y = normal == 1 ? side : normal == 2 ? b : a;
                                int z = normal == 2 ? side : normal == 0 ? b : a;
                                var key = Tuple.Create(x, y, z);
                                int id;
                                if (!ids.TryGetValue(key, out id))
                                {
                                    ids.Add(key, id = positions.Count);
                                    positions.Add(new Vector3(axis(x), axis(y), axis(z)));
                                }
                                face[corner] = id;
                            }
                            faces.Add(face);
                        }
            return new FullSpherePlan(positions.ToArray(), faces.ToArray(), radius, layer);
        }

        private static FullSpherePlan Rings(float radius, int layer, int cap)
        {
            const int sides = 12, rows = 6;
            var positions = new Vector3[rows * sides];
            var faces = new List<int[]>();
            for (int row = 0; row < rows; row++)
                for (int i = 0; i < sides; i++)
                {
                    int at = row * sides + i, next = row * sides + (i + 1) % sides;
                    positions[at] = BlueprintUtils.GetDir(i * 2 * Mathf.PI / sides, (-cap + 2f * cap * row / (rows - 1)) * Mathf.Deg2Rad);
                    if (row < rows - 1)
                        faces.Add(new[] { at, next, next + sides, at + sides });
                }
            faces.Add(Enumerable.Range(0, sides).ToArray());
            faces.Add(Enumerable.Range((rows - 1) * sides, sides).ToArray());
            return new FullSpherePlan(positions, faces.ToArray(), radius, layer);
        }

        // Mirror the geometry and construction relationships created by the native design calls.
        // This detached layer has no game-data registration, renderers or dispatched inventory.
        internal DysonSphereLayer Model(float radius, int layerId)
        {
            var sphere = new DysonSphere();
            var layer = new DysonSphereLayer(sphere) { id = layerId, orbitRadius = radius };
            layer.nodePool = new DysonNode[Positions.Length + 1];
            layer.framePool = new DysonFrame[Edges.Length + 1];
            layer.shellPool = new DysonShell[Faces.Length + 1];
            layer.nodeCursor = layer.frameCursor = layer.shellCursor = 1;
            foreach (Vector3 position in Positions)
            {
                int id = layer.nodeCursor++;
                layer.nodePool[id] = new DysonNode { id = id, layerId = layerId, pos = position, spMax = DysonNode.kSpPerNode };
            }
            foreach (var edge in Edges)
            {
                int id = layer.frameCursor++;
                DysonNode a = layer.nodePool[edge.Key + 1], b = layer.nodePool[edge.Value + 1];
                var frame = new DysonFrame { id = id, layerId = layerId, nodeA = a, nodeB = b };
                frame.spMax = frame.segCount * DysonFrame.kSpPerSeg;
                layer.framePool[id] = frame;
                a.frames.Add(frame);
                b.frames.Add(frame);
            }
            foreach (int[] face in Faces)
            {
                int id = layer.shellCursor++;
                var shell = new DysonShell(layer) { id = id, layerId = layerId, randSeed = layerId * 10000 + id };
                layer.shellPool[id] = shell;
                for (int i = 0; i < face.Length; i++)
                {
                    DysonNode a = layer.nodePool[face[i] + 1], b = layer.nodePool[face[(i + 1) % face.Length] + 1];
                    DysonFrame frame = DysonNode.FrameBetween(a, b);
                    shell.frames.Add(frame);
                    shell.nodes.Add(a);
                    shell.nodeIndexMap.Add(a.id, i);
                    a.shells.Add(shell);
                    List<Vector3> path = frame.GetSegments();
                    for (int j = 0; j < path.Count - 1; j++)
                        shell.polygon.Add((VectorLF3)path[frame.nodeA == a ? j : path.Count - 1 - j]);
                }
                shell.GenerateGeometry();
                shell.nodecps = new int[face.Length + 1];
                if (shell.cellPointMax <= 0)
                    throw new InvalidOperationException("게임의 쉘 메시에서 건설할 수 없는 패널이 나왔습니다.");
            }
            return layer;
        }

        internal bool HasNodesAt(int latitude)
        {
            return nodeLatitudes.Any(limit => limit <= latitude);
        }

        internal int FirstNodeLatitude { get { return nodeLatitudes.Min(); } }

        private sealed class Footprint
        {
            internal int[] Nodes;
            internal readonly HashSet<long> Edges = new HashSet<long>();
            internal readonly HashSet<int> Faces = new HashSet<int>();
        }

        // On the supported game build, NewDysonNode/Frame clear reserved; Export/Import
        // preserve it. No simulation or drawing method reads it. Only mark new F7 parts.
        internal static bool HasPlanMarker(DysonSphereLayer layer)
        {
            for (int id = 1; id < layer.nodeCursor; id++)
                if (layer.nodePool[id] != null && layer.nodePool[id].id == id)
                    return layer.nodePool[id].reserved;
            return false;
        }

        private static bool SameBoundary(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            int start = Array.IndexOf(b, a[0]);
            if (start < 0) return false;
            bool forward = true, backward = true;
            for (int i = 1; i < a.Length; i++)
            {
                forward &= a[i] == b[(start + i) % b.Length];
                backward &= a[i] == b[(start + b.Length - i) % b.Length];
            }
            return forward || backward;
        }

        private Footprint Inspect(DysonSphereLayer layer)
        {
            var parts = new Footprint { Nodes = new int[Positions.Length] };
            var index = new Dictionary<int, int>();
            for (int id = 1; id < layer.nodeCursor; id++)
            {
                var node = layer.nodePool[id];
                if (node == null || node.id != id) continue;
                if (!node.reserved) return null;
                int slot = Array.FindIndex(Positions, p => (p - node.pos).sqrMagnitude < 0.0001f);
                if (slot < 0 || parts.Nodes[slot] != 0) return null;
                parts.Nodes[slot] = id;
                index.Add(id, slot);
            }
            for (int id = 1; id < layer.frameCursor; id++)
            {
                var frame = layer.framePool[id];
                if (frame == null || frame.id != id) continue;
                int a, b;
                if (!frame.reserved || frame.euler || frame.nodeA == null || frame.nodeB == null ||
                    !index.TryGetValue(frame.nodeA.id, out a) || !index.TryGetValue(frame.nodeB.id, out b)) return null;
                long key = EdgeKey(a, b);
                if (!edgeKeys.Contains(key) || !parts.Edges.Add(key)) return null;
            }
            for (int id = 1; id < layer.shellCursor; id++)
            {
                var shell = layer.shellPool[id];
                if (shell == null || shell.id != id) continue;
                if (shell.nodes.Count < 3 || shell.frames.Count != shell.nodes.Count) return null;
                var path = new int[shell.nodes.Count];
                for (int i = 0; i < path.Length; i++)
                {
                    var a = shell.nodes[i];
                    var b = shell.nodes[(i + 1) % path.Length];
                    if (a == null || b == null || !index.TryGetValue(a.id, out path[i]) ||
                        shell.frames[i] == null || DysonNode.FrameBetween(a, b) != shell.frames[i]) return null;
                }
                int face = Array.FindIndex(Faces, candidate => SameBoundary(candidate, path));
                if (face < 0 || !parts.Faces.Add(face)) return null;
            }
            return parts;
        }

        internal bool Owns(DysonSphereLayer layer)
        {
            return HasPlanMarker(layer) && Inspect(layer) != null;
        }

        internal void PlaceLatitude(DysonSphereLayer layer, int latitude)
        {
            var parts = Inspect(layer);
            if (parts == null) throw new InvalidOperationException("기존 스피어 구조가 F7 설계와 달라 레이어를 보존했습니다.");
            for (int i = 0; i < Positions.Length; i++)
            {
                if (parts.Nodes[i] != 0 || nodeLatitudes[i] > latitude) continue;
                int id = layer.NewDysonNode(0, Positions[i]);
                if (id <= 0)
                    throw new InvalidOperationException("게임이 스피어 노드 위치를 거절했습니다.");
                layer.nodePool[id].reserved = true;
                parts.Nodes[i] = id;
            }
            foreach (var edge in Edges)
            {
                int a = parts.Nodes[edge.Key], b = parts.Nodes[edge.Value];
                if (a == 0 || b == 0 || nodeLatitudes[edge.Key] > latitude || nodeLatitudes[edge.Value] > latitude ||
                    parts.Edges.Contains(EdgeKey(edge.Key, edge.Value))) continue;
                int id = layer.NewDysonFrame(0, a, b, false);
                if (id <= 0)
                    throw new InvalidOperationException("게임이 스피어 프레임을 거절했습니다.");
                layer.framePool[id].reserved = true;
            }
            for (int index = 0; index < Faces.Length; index++)
            {
                int[] face = Faces[index];
                if (parts.Faces.Contains(index) || face.Any(i => parts.Nodes[i] == 0 || nodeLatitudes[i] > latitude)) continue;
                if (layer.NewDysonShell(0, face.Select(i => parts.Nodes[i]).ToList()) <= 0)
                    throw new InvalidOperationException("게임이 스피어 패널을 거절했습니다.");
            }
            if (latitude >= RequiredLatitude && !EnclosesStar(layer))
                throw new InvalidOperationException("등록한 전면 쉘의 형상 또는 발사 수요가 계산과 다릅니다.");
        }

        internal struct LayerProgress
        {
            internal long Structure, Built, Cells, Absorbed, OrderedRockets, OrderedSails;
        }

        internal static LayerProgress Read(DysonSphereLayer layer)
        {
            var result = new LayerProgress();
            for (int i = 1; i < layer.nodeCursor; i++)
            {
                DysonNode node = layer.nodePool[i];
                if (node == null || node.id != i) continue;
                result.Structure += node.spMax;
                result.Built += node.sp;
                result.OrderedRockets += node.spOrdered;
                result.OrderedSails += node.cpOrdered;
            }
            for (int i = 1; i < layer.frameCursor; i++)
            {
                DysonFrame frame = layer.framePool[i];
                if (frame == null || frame.id != i) continue;
                result.Structure += frame.spMax;
                result.Built += frame.spA + frame.spB;
            }
            for (int i = 1; i < layer.shellCursor; i++)
            {
                DysonShell shell = layer.shellPool[i];
                if (shell == null || shell.id != i) continue;
                result.Cells += shell.cellPointMax;
                result.Absorbed += shell.cellPoint;
            }
            return result;
        }

        internal static bool EnclosesStar(DysonSphereLayer layer)
        {
            if (layer == null || layer.shellCursor < 5)
                return false;
            var uses = new Dictionary<long, int>();
            var balance = new Dictionary<long, int>();
            var vertices = new HashSet<int>();
            double totalArea = 0;
            int faces = 0;
            for (int id = 1; id < layer.shellCursor; id++)
            {
                DysonShell shell = layer.shellPool[id];
                if (shell == null || shell.id != id) continue;
                if (shell.layerId != layer.id || shell.nodes.Count < 3 ||
                    shell.frames.Count != shell.nodes.Count || shell.cellPointMax <= 0)
                    return false;
                VectorLF3 center = VectorLF3.zero;
                foreach (VectorLF3 point in shell.polygon)
                    center += point.normalized;
                center = center.normalized;
                double area = 0;
                for (int i = 0; i < shell.polygon.Count; i++)
                {
                    VectorLF3 a = shell.polygon[i].normalized, b = shell.polygon[(i + 1) % shell.polygon.Count].normalized;
                    area += 2 * Math.Atan2(VectorLF3.Dot(center, VectorLF3.Cross(a, b)),
                        1 + VectorLF3.Dot(center, a) + VectorLF3.Dot(center, b) + VectorLF3.Dot(a, b));
                }
                if (Math.Abs(area) < 1e-9 || double.IsNaN(area) || Math.Abs(area) >= 2 * Math.PI)
                    return false;
                totalArea += Math.Abs(area);
                faces++;
                for (int i = 0; i < shell.nodes.Count; i++)
                {
                    DysonNode a = shell.nodes[i], b = shell.nodes[(i + 1) % shell.nodes.Count];
                    DysonFrame frame = shell.frames[i];
                    // Read() totals only registered parts. A stale reference
                    // still in a panel must not make a smaller bill look complete.
                    if (a == b || a == null || b == null || frame == null ||
                        a.layerId != layer.id || a.id <= 0 || a.id >= layer.nodeCursor || layer.nodePool[a.id] != a ||
                        frame.layerId != layer.id || frame.id <= 0 || frame.id >= layer.frameCursor || layer.framePool[frame.id] != frame ||
                        !(frame.nodeA == a && frame.nodeB == b || frame.nodeA == b && frame.nodeB == a))
                        return false;
                    vertices.Add(a.id);
                    long key = EdgeKey(a.id, b.id);
                    int count, direction;
                    uses.TryGetValue(key, out count);
                    if (count >= 2) return false;
                    uses[key] = count + 1;
                    balance.TryGetValue(key, out direction);
                    balance[key] = direction + (a.id < b.id ? 1 : -1) * Math.Sign(area);
                }
            }
            return vertices.Count - uses.Count + faces == 2 && uses.Values.All(n => n == 2) && balance.Values.All(n => n == 0) &&
                Math.Abs(totalArea - 4 * Math.PI) < 0.0001;
        }
    }
}
