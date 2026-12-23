using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeroTools.MeshDeleter
{
    public sealed class MeshIslandCache
    {
        public readonly Mesh SourceMesh;
        public readonly int TotalTriangles;
        public readonly int[] TriA;
        public readonly int[] TriB;
        public readonly int[] TriC;
        public readonly int[] TriangleToIsland;
        public readonly List<int[]> Islands;
        public readonly string TopologyHash;
        public readonly bool IsSupported;
        public readonly string UnsupportedReason;

        public MeshIslandCache(Mesh mesh)
        {
            SourceMesh = mesh;
            Islands = new List<int[]>();

            if (!mesh)
            {
                TriA = TriB = TriC = TriangleToIsland = Array.Empty<int>();
                TopologyHash = "";
                IsSupported = false;
                UnsupportedReason = "Mesh が設定されていません。";
                return;
            }

            if (!MeshDeleterCore.CheckMeshSupported(mesh, out string reason))
            {
                TriA = TriB = TriC = TriangleToIsland = Array.Empty<int>();
                TopologyHash = "";
                IsSupported = false;
                UnsupportedReason = reason;
                return;
            }

            IsSupported = true;
            UnsupportedReason = "";

            int subCount = mesh.subMeshCount;
            var allA = new List<int>();
            var allB = new List<int>();
            var allC = new List<int>();
            for (int s = 0; s < subCount; s++)
            {
                var tris = mesh.GetTriangles(s);
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    allA.Add(tris[i]);
                    allB.Add(tris[i + 1]);
                    allC.Add(tris[i + 2]);
                }
            }

            TotalTriangles = allA.Count;
            TriA = allA.ToArray();
            TriB = allB.ToArray();
            TriC = allC.ToArray();
            TriangleToIsland = new int[TotalTriangles];
            TopologyHash = MeshDeleterCore.ComputeTopologyHash(mesh);

            if (TotalTriangles == 0)
                return;

            // Group vertices by quantized spatial position (0.1mm) so UV seams and hard edges
            // on the same physical part are treated as connected.
            var verts = mesh.vertices;
            var posToTris = new Dictionary<Vector3Int, List<int>>(verts.Length);
            var vertPosKey = new Vector3Int[verts.Length];
            for (int v = 0; v < verts.Length; v++)
            {
                var p = verts[v];
                vertPosKey[v] = new Vector3Int(
                    Mathf.RoundToInt(p.x * 10000f),
                    Mathf.RoundToInt(p.y * 10000f),
                    Mathf.RoundToInt(p.z * 10000f)
                );
            }

            void Register(int vertIndex, int triIndex)
            {
                if (vertIndex < 0 || vertIndex >= vertPosKey.Length) return;
                var key = vertPosKey[vertIndex];
                if (!posToTris.TryGetValue(key, out var list))
                {
                    list = new List<int>(6);
                    posToTris.Add(key, list);
                }
                list.Add(triIndex);
            }

            for (int t = 0; t < TotalTriangles; t++)
            {
                Register(TriA[t], t);
                Register(TriB[t], t);
                Register(TriC[t], t);
                TriangleToIsland[t] = -1;
            }

            var queue = new Queue<int>();
            var currentIsland = new List<int>();
            for (int t = 0; t < TotalTriangles; t++)
            {
                if (TriangleToIsland[t] >= 0) continue;
                int islandId = Islands.Count;
                currentIsland.Clear();
                TriangleToIsland[t] = islandId;
                queue.Enqueue(t);

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    currentIsland.Add(cur);
                    EnqueueNeighbors(vertPosKey[TriA[cur]], islandId);
                    EnqueueNeighbors(vertPosKey[TriB[cur]], islandId);
                    EnqueueNeighbors(vertPosKey[TriC[cur]], islandId);
                }
                Islands.Add(currentIsland.ToArray());
            }

            void EnqueueNeighbors(Vector3Int key, int islandId)
            {
                if (!posToTris.TryGetValue(key, out var neighbors)) return;
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int nt = neighbors[i];
                    if (TriangleToIsland[nt] < 0)
                    {
                        TriangleToIsland[nt] = islandId;
                        queue.Enqueue(nt);
                    }
                }
            }
        }
    }

    public static class MeshDeleterCore
    {
        public static Mesh GetSourceMesh(GameObject go)
        {
            if (!go) return null;
            var smr = go.GetComponent<SkinnedMeshRenderer>();
            if (smr) return smr.sharedMesh;
            var mf = go.GetComponent<MeshFilter>();
            if (mf) return mf.sharedMesh;
            return null;
        }

        public static Renderer GetRenderer(GameObject go)
        {
            if (!go) return null;
            var smr = go.GetComponent<SkinnedMeshRenderer>();
            if (smr) return smr;
            return go.GetComponent<MeshRenderer>();
        }

        public static bool CheckMeshSupported(Mesh mesh, out string reason)
        {
            if (!mesh)
            {
                reason = "Mesh が設定されていません。";
                return false;
            }
            if (!mesh.isReadable)
            {
                reason = $"Mesh '{mesh.name}' の Read/Write が無効です。FBX の Import Settings で Read/Write を有効にしてください。";
                return false;
            }
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles)
                {
                    reason = $"Mesh '{mesh.name}' の SubMesh {s} が三角形トポロジーではないため対応できません。";
                    return false;
                }
            }
            reason = "";
            return true;
        }

        public static int GetTotalTriangleCount(Mesh mesh)
        {
            if (!mesh) return 0;
            int total = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) == MeshTopology.Triangles)
                    total += (int)(mesh.GetIndexCount(s) / 3);
            }
            return total;
        }

        private static readonly Dictionary<int, (int vertCount, int subCount, string hash)> s_topologyHashCache =
            new Dictionary<int, (int, int, string)>();

        /// <summary>
        /// Computes a deterministic 64-bit FNV-1a hash of vertex count, submesh layout, and all triangle indices.
        /// Cached per Mesh instanceId + (vertexCount, subMeshCount) to avoid per-frame OnGUI/SceneGUI overhead (S-01).
        /// </summary>
        public static string ComputeTopologyHash(Mesh mesh, bool bypassCache = false)
        {
            if (!mesh || !mesh.isReadable) return "";
            int id = mesh.GetInstanceID();
            int vc = mesh.vertexCount;
            int sc = mesh.subMeshCount;
            if (!bypassCache && s_topologyHashCache.TryGetValue(id, out var cached) &&
                cached.vertCount == vc && cached.subCount == sc)
            {
                return cached.hash;
            }

            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;

            void Mix(int val)
            {
                unchecked
                {
                    hash ^= (uint)val;
                    hash *= prime;
                }
            }

            Mix(vc);
            Mix(sc);
            for (int s = 0; s < sc; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles)
                {
                    Mix(-1);
                    continue;
                }
                var tris = mesh.GetTriangles(s);
                Mix(tris.Length);
                for (int i = 0; i < tris.Length; i++)
                    Mix(tris[i]);
            }
            string result = hash.ToString("X16");
            s_topologyHashCache[id] = (vc, sc, result);
            return result;
        }

        public static void ClearTopologyHashCache() => s_topologyHashCache.Clear();

        public static bool ValidateTopology(MeroMeshDeleter deleter, Mesh mesh, out string reason)
        {
            return ValidateTopology(deleter, mesh, out reason, out _);
        }

        public static bool ValidateTopology(MeroMeshDeleter deleter, Mesh mesh, out string reason, out bool isLegacy)
        {
            isLegacy = false;
            if (!deleter || !mesh)
            {
                reason = "対象または Mesh が見つかりません。";
                return false;
            }
            if (!CheckMeshSupported(mesh, out reason))
                return false;

            // #6: Legacy data without a stored hash: keep existing data, validate index range, and flag as legacy.
            if (!deleter.HasTopologySignature)
            {
                isLegacy = true;
                int total = GetTotalTriangleCount(mesh);
                if (deleter.DeletedTriangles != null)
                {
                    for (int i = 0; i < deleter.DeletedTriangles.Count; i++)
                    {
                        int t = deleter.DeletedTriangles[i];
                        if (t < 0 || t >= total)
                        {
                            reason = $"保存された削除面番号が現在の Mesh '{mesh.name}' の範囲外です。";
                            return false;
                        }
                    }
                }
                reason = "";
                return true;
            }

            string currentHash = ComputeTopologyHash(mesh);
            if (!string.Equals(deleter.TopologyHash, currentHash, StringComparison.Ordinal))
            {
                reason = $"Mesh '{mesh.name}' のトポロジーが設定時から変更されているため、誤削除防止のため編集・適用を停止しました。";
                return false;
            }
            reason = "";
            return true;
        }

        public static void CaptureTopologySignature(MeroMeshDeleter deleter, Mesh mesh)
        {
            if (!deleter || !mesh || !mesh.isReadable) return;
            deleter.SourceMesh = mesh;
            deleter.TopologyHash = ComputeTopologyHash(mesh);
            deleter.SourceVertexCount = mesh.vertexCount;
            deleter.SourceTriangleCount = GetTotalTriangleCount(mesh);
        }

        public static void ResetForCurrentMesh(MeroMeshDeleter deleter, Mesh mesh)
        {
            if (!deleter || !mesh) return;
            deleter.DeletedTriangles.Clear();
            CaptureTopologySignature(deleter, mesh);
        }

        public static void BakeWorldVertices(GameObject go, ref Vector3[] worldVerts)
        {
            if (!go)
            {
                worldVerts = Array.Empty<Vector3>();
                return;
            }

            var smr = go.GetComponent<SkinnedMeshRenderer>();
            if (smr && smr.sharedMesh)
            {
                var baked = new Mesh();
                try
                {
                    smr.BakeMesh(baked, true);
                    var verts = baked.vertices;
                    var tr = smr.transform;
                    var mat = Matrix4x4.TRS(tr.position, tr.rotation, Vector3.one);
                    if (worldVerts == null || worldVerts.Length != verts.Length)
                        worldVerts = new Vector3[verts.Length];
                    for (int i = 0; i < verts.Length; i++)
                        worldVerts[i] = mat.MultiplyPoint3x4(verts[i]);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(baked);
                }
                return;
            }

            var mf = go.GetComponent<MeshFilter>();
            if (mf && mf.sharedMesh)
            {
                var verts = mf.sharedMesh.vertices;
                var mat = mf.transform.localToWorldMatrix;
                if (worldVerts == null || worldVerts.Length != verts.Length)
                    worldVerts = new Vector3[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                    worldVerts[i] = mat.MultiplyPoint3x4(verts[i]);
                return;
            }

            worldVerts = Array.Empty<Vector3>();
        }

        public static int RaycastTriangle(
            Ray ray,
            MeshIslandCache cache,
            Vector3[] worldVerts,
            HashSet<int> skipSet,
            out Vector3 hitPoint)
        {
            hitPoint = Vector3.zero;
            int bestTri = -1;
            float bestDist = float.MaxValue;
            int vCount = worldVerts.Length;

            for (int t = 0; t < cache.TotalTriangles; t++)
            {
                if (skipSet != null && skipSet.Contains(t)) continue;
                int ia = cache.TriA[t], ib = cache.TriB[t], ic = cache.TriC[t];
                if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                if (IntersectRayTriangle(ray, worldVerts[ia], worldVerts[ib], worldVerts[ic], out float dist))
                {
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestTri = t;
                    }
                }
            }

            if (bestTri >= 0)
                hitPoint = ray.origin + ray.direction * bestDist;
            return bestTri;
        }

        public static bool IntersectRayTriangle(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
        {
            t = 0f;
            const float eps = 1e-7f;
            var e1 = v1 - v0;
            var e2 = v2 - v0;
            var p = Vector3.Cross(ray.direction, e2);
            float det = Vector3.Dot(e1, p);
            if (det > -eps && det < eps) return false;
            float invDet = 1f / det;
            var s = ray.origin - v0;
            float u = Vector3.Dot(s, p) * invDet;
            if (u < 0f || u > 1f) return false;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(ray.direction, q) * invDet;
            if (v < 0f || u + v > 1f) return false;
            float dist = Vector3.Dot(e2, q) * invDet;
            if (dist <= eps) return false;
            t = dist;
            return true;
        }

        public static List<int> FindTrianglesInSphere(
            Vector3 center,
            float radius,
            MeshIslandCache cache,
            Vector3[] worldVerts)
        {
            var result = new List<int>();
            float r2 = radius * radius;
            int vCount = worldVerts.Length;
            for (int t = 0; t < cache.TotalTriangles; t++)
            {
                int ia = cache.TriA[t], ib = cache.TriB[t], ic = cache.TriC[t];
                if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                var centroid = (worldVerts[ia] + worldVerts[ib] + worldVerts[ic]) * (1f / 3f);
                if ((centroid - center).sqrMagnitude <= r2)
                    result.Add(t);
            }
            return result;
        }

        public static int FindMirrorIsland(
            int islandId,
            MeshIslandCache cache,
            Vector3[] worldVerts,
            Transform symmetryRoot)
        {
            if (islandId < 0 || islandId >= cache.Islands.Count) return -1;
            Vector3 srcCenter = ComputeIslandLocalCenter(cache.Islands[islandId], cache, worldVerts, symmetryRoot);
            if (Mathf.Abs(srcCenter.x) < 0.005f) return -1;

            var targetCenter = new Vector3(-srcCenter.x, srcCenter.y, srcCenter.z);
            int srcCount = cache.Islands[islandId].Length;
            int bestId = -1;
            float bestDistSq = 0.08f * 0.08f;

            for (int i = 0; i < cache.Islands.Count; i++)
            {
                if (i == islandId) continue;
                int count = cache.Islands[i].Length;
                if (Mathf.Abs(count - srcCount) > Mathf.Max(4, srcCount / 4)) continue;
                Vector3 c = ComputeIslandLocalCenter(cache.Islands[i], cache, worldVerts, symmetryRoot);
                float d2 = (c - targetCenter).sqrMagnitude;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestId = i;
                }
            }
            return bestId;
        }

        private static Vector3 ComputeIslandLocalCenter(
            int[] tris,
            MeshIslandCache cache,
            Vector3[] worldVerts,
            Transform symmetryRoot)
        {
            if (tris.Length == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            int vCount = worldVerts.Length;
            int counted = 0;
            for (int i = 0; i < tris.Length; i++)
            {
                int t = tris[i];
                int ia = cache.TriA[t], ib = cache.TriB[t], ic = cache.TriC[t];
                if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                sum += (worldVerts[ia] + worldVerts[ib] + worldVerts[ic]) * (1f / 3f);
                counted++;
            }
            if (counted == 0) return Vector3.zero;
            Vector3 worldCenter = sum / counted;
            return symmetryRoot ? symmetryRoot.InverseTransformPoint(worldCenter) : worldCenter;
        }

        /// <summary>
        /// Creates a non-destructive copy of src with deletedTriangles removed.
        /// When compactVertices is true (for build), unused vertices, variable bone weights,
        /// UV dimensions, and blendshape deltas are compacted safely without corrupting vertex order.
        /// </summary>
        public static Mesh BuildFilteredMesh(Mesh src, ICollection<int> deletedTriangles, bool compactVertices)
        {
            if (!src || !CheckMeshSupported(src, out _)) return null;
            var deleted = deletedTriangles is HashSet<int> hs ? hs : new HashSet<int>(deletedTriangles);

            int subCount = src.subMeshCount;
            var filteredSubs = new List<int>[subCount];
            int flatTri = 0;
            int remainingTris = 0;

            for (int s = 0; s < subCount; s++)
            {
                var srcTris = src.GetTriangles(s);
                var kept = new List<int>(srcTris.Length);
                for (int i = 0; i + 2 < srcTris.Length; i += 3)
                {
                    if (!deleted.Contains(flatTri))
                    {
                        kept.Add(srcTris[i]);
                        kept.Add(srcTris[i + 1]);
                        kept.Add(srcTris[i + 2]);
                        remainingTris++;
                    }
                    flatTri++;
                }
                filteredSubs[s] = kept;
            }

            // #14: Detect baseVertex or >65535 vertices so SetTriangles never overflows UInt16.
            bool needsUInt32 = src.vertexCount > 65535;
            if (!needsUInt32)
            {
                for (int s = 0; s < subCount; s++)
                {
                    if (src.GetBaseVertex(s) != 0)
                    {
                        needsUInt32 = true;
                        break;
                    }
                }
            }

            // Fast path for preview or when no triangles remain.
            if (!compactVertices || remainingTris == 0)
            {
                var dst = UnityEngine.Object.Instantiate(src);
                try
                {
                    dst.name = src.name + " (Filtered)";
                    if (needsUInt32 && dst.indexFormat != IndexFormat.UInt32)
                    {
                        dst.indexFormat = IndexFormat.UInt32;
                        // CR-03: Changing indexFormat resets subMeshCount to 1 in Unity; restore it.
                        dst.subMeshCount = subCount;
                    }
                    for (int s = 0; s < subCount; s++)
                        dst.SetTriangles(filteredSubs[s], s, calculateBounds: false);
                    dst.RecalculateBounds();
                    return dst;
                }
                catch
                {
                    if (dst) UnityEngine.Object.DestroyImmediate(dst);
                    throw;
                }
            }

            // C-01 fix: Check whether any vertex is actually unused BEFORE mutating filteredSubs.
            int oldVertCount = src.vertexCount;
            var used = new bool[oldVertCount];
            int usedCount = 0;
            for (int s = 0; s < subCount; s++)
            {
                var tris = filteredSubs[s];
                for (int i = 0; i < tris.Count; i++)
                {
                    int v = tris[i];
                    if (v >= 0 && v < oldVertCount && !used[v])
                    {
                        used[v] = true;
                        usedCount++;
                    }
                }
            }

            // If every vertex is still referenced, keep original vertex array & untouched indices (identity mapping).
            if (usedCount == oldVertCount)
            {
                var dst = UnityEngine.Object.Instantiate(src);
                try
                {
                    dst.name = src.name + " (Deleted)";
                    if (needsUInt32 && dst.indexFormat != IndexFormat.UInt32)
                    {
                        dst.indexFormat = IndexFormat.UInt32;
                        // CR-03: Changing indexFormat resets subMeshCount to 1 in Unity; restore it.
                        dst.subMeshCount = subCount;
                    }
                    for (int s = 0; s < subCount; s++)
                        dst.SetTriangles(filteredSubs[s], s, calculateBounds: false);
                    dst.RecalculateBounds();
                    return dst;
                }
                catch
                {
                    if (dst) UnityEngine.Object.DestroyImmediate(dst);
                    throw;
                }
            }

            // Build monotonic old->new vertex mapping (preserves original relative vertex order).
            var oldToNew = new int[oldVertCount];
            var newToOld = new List<int>(usedCount);
            for (int v = 0; v < oldVertCount; v++)
            {
                if (used[v])
                {
                    oldToNew[v] = newToOld.Count;
                    newToOld.Add(v);
                }
                else
                {
                    oldToNew[v] = -1;
                }
            }

            for (int s = 0; s < subCount; s++)
            {
                var tris = filteredSubs[s];
                for (int i = 0; i < tris.Count; i++)
                    tris[i] = oldToNew[tris[i]];
            }

            int newVertCount = newToOld.Count;
            var compact = new Mesh
            {
                name = src.name + " (Deleted)",
                indexFormat = (newVertCount > 65535 || needsUInt32) ? IndexFormat.UInt32 : src.indexFormat
            };

            try
            {
                compact.vertices = RemapArray(src.vertices, newToOld);
                if (src.normals != null && src.normals.Length == oldVertCount)
                    compact.normals = RemapArray(src.normals, newToOld);
                if (src.tangents != null && src.tangents.Length == oldVertCount)
                    compact.tangents = RemapArray(src.tangents, newToOld);

                // W-03: Preserve vertex color precision (float Color if present, otherwise Color32).
                if (src.colors != null && src.colors.Length == oldVertCount)
                    compact.colors = RemapArray(src.colors, newToOld);
                else if (src.colors32 != null && src.colors32.Length == oldVertCount)
                    compact.colors32 = RemapArray(src.colors32, newToOld);

                // W-03: Preserve exact UV channel dimensions (2/3/4) for UV0..UV7.
                for (int ch = 0; ch < 8; ch++)
                {
                    var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                    if (!src.HasVertexAttribute(attr)) continue;
                    int dim = src.GetVertexAttributeDimension(attr);
                    if (dim == 2)
                    {
                        var uvs = new List<Vector2>();
                        src.GetUVs(ch, uvs);
                        if (uvs.Count == oldVertCount)
                        {
                            var remapped = new List<Vector2>(newVertCount);
                            for (int i = 0; i < newVertCount; i++) remapped.Add(uvs[newToOld[i]]);
                            compact.SetUVs(ch, remapped);
                        }
                    }
                    else if (dim == 3)
                    {
                        var uvs = new List<Vector3>();
                        src.GetUVs(ch, uvs);
                        if (uvs.Count == oldVertCount)
                        {
                            var remapped = new List<Vector3>(newVertCount);
                            for (int i = 0; i < newVertCount; i++) remapped.Add(uvs[newToOld[i]]);
                            compact.SetUVs(ch, remapped);
                        }
                    }
                    else
                    {
                        var uvs = new List<Vector4>();
                        src.GetUVs(ch, uvs);
                        if (uvs.Count == oldVertCount)
                        {
                            var remapped = new List<Vector4>(newVertCount);
                            for (int i = 0; i < newVertCount; i++) remapped.Add(uvs[newToOld[i]]);
                            compact.SetUVs(ch, remapped);
                        }
                    }
                }

                // W-02: Preserve variable-count bone weights (>4 bones per vertex) via GetBonesPerVertex/GetAllBoneWeights.
                CopyVariableBoneWeights(src, compact, newToOld);
                if (src.bindposes != null && src.bindposes.Length > 0)
                    compact.bindposes = src.bindposes;

                compact.subMeshCount = subCount;
                for (int s = 0; s < subCount; s++)
                    compact.SetTriangles(filteredSubs[s], s, calculateBounds: false);

                // Remap all blendshapes (vertices, normals, tangents, multi-frame weights).
                int shapeCount = src.blendShapeCount;
                if (shapeCount > 0)
                {
                    var dv = new Vector3[oldVertCount];
                    var dn = new Vector3[oldVertCount];
                    var dt = new Vector3[oldVertCount];
                    var ndv = new Vector3[newVertCount];
                    var ndn = new Vector3[newVertCount];
                    var ndt = new Vector3[newVertCount];

                    for (int b = 0; b < shapeCount; b++)
                    {
                        string shapeName = src.GetBlendShapeName(b);
                        int frameCount = src.GetBlendShapeFrameCount(b);
                        for (int f = 0; f < frameCount; f++)
                        {
                            float weight = src.GetBlendShapeFrameWeight(b, f);
                            src.GetBlendShapeFrameVertices(b, f, dv, dn, dt);
                            for (int i = 0; i < newVertCount; i++)
                            {
                                int o = newToOld[i];
                                ndv[i] = dv[o];
                                ndn[i] = dn[o];
                                ndt[i] = dt[o];
                            }
                            compact.AddBlendShapeFrame(shapeName, weight, ndv, ndn, ndt);
                        }
                    }
                }

                compact.RecalculateBounds();
                return compact;
            }
            catch
            {
                if (compact) UnityEngine.Object.DestroyImmediate(compact);
                throw;
            }
        }

        private static void CopyVariableBoneWeights(Mesh src, Mesh dst, List<int> newToOld)
        {
            var srcBpv = src.GetBonesPerVertex();
            var srcWeights = src.GetAllBoneWeights();
            if (!srcBpv.IsCreated || srcBpv.Length != src.vertexCount || !srcWeights.IsCreated || srcWeights.Length == 0)
                return;

            // Prefix sum to locate each old vertex's bone weights slice.
            var offsets = new int[src.vertexCount];
            int cursor = 0;
            for (int i = 0; i < src.vertexCount; i++)
            {
                offsets[i] = cursor;
                cursor += srcBpv[i];
            }

            int totalNewWeights = 0;
            for (int i = 0; i < newToOld.Count; i++)
                totalNewWeights += srcBpv[newToOld[i]];

            if (totalNewWeights == 0)
                return;

            var dstBpv = new NativeArray<byte>(newToOld.Count, Allocator.Temp);
            var dstWeights = new NativeArray<BoneWeight1>(totalNewWeights, Allocator.Temp);
            try
            {
                int wIdx = 0;
                for (int i = 0; i < newToOld.Count; i++)
                {
                    int oldV = newToOld[i];
                    byte count = srcBpv[oldV];
                    dstBpv[i] = count;
                    int start = offsets[oldV];
                    for (int k = 0; k < count; k++)
                        dstWeights[wIdx++] = srcWeights[start + k];
                }
                dst.SetBoneWeights(dstBpv, dstWeights);
            }
            finally
            {
                if (dstBpv.IsCreated) dstBpv.Dispose();
                if (dstWeights.IsCreated) dstWeights.Dispose();
            }
        }

        private static T[] RemapArray<T>(T[] src, List<int> newToOld)
        {
            var dst = new T[newToOld.Count];
            for (int i = 0; i < newToOld.Count; i++)
                dst[i] = src[newToOld[i]];
            return dst;
        }
    }
}
