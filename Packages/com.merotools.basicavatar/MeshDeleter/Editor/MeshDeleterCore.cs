using System;
using System.Collections.Generic;
using UnityEngine;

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

        public MeshIslandCache(Mesh mesh)
        {
            SourceMesh = mesh;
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
            Islands = new List<int[]>();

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

        public static int GetTotalTriangleCount(Mesh mesh)
        {
            if (!mesh) return 0;
            int total = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
                total += (int)(mesh.GetIndexCount(s) / 3);
            return total;
        }

        public static void BakeWorldVertices(GameObject go, out Vector3[] worldVerts)
        {
            worldVerts = Array.Empty<Vector3>();
            if (!go) return;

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
                worldVerts = new Vector3[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                    worldVerts[i] = mat.MultiplyPoint3x4(verts[i]);
            }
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

        private static bool IntersectRayTriangle(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
        {
            t = 0f;
            const float eps = 1e-7f;
            var e1 = v1 - v0;
            var e2 = v2 - v0;
            var p = Vector3.Cross(ray.direction, e2);
            float det = Vector3.Dot(e1, p);
            // Allow double-sided hit so backfaces of thin fabrics/wings can also be clicked easily.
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
            if (Mathf.Abs(srcCenter.x) < 0.005f) return -1; // Centered part has no distinct mirror

            var targetCenter = new Vector3(-srcCenter.x, srcCenter.y, srcCenter.z);
            int srcCount = cache.Islands[islandId].Length;
            int bestId = -1;
            float bestDistSq = 0.08f * 0.08f; // within 8cm tolerance

            for (int i = 0; i < cache.Islands.Count; i++)
            {
                if (i == islandId) continue;
                int count = cache.Islands[i].Length;
                // Require roughly matching triangle count to avoid matching unrelated parts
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
        /// When compactVertices is true (for build), unused vertices and blendshape deltas are also stripped.
        /// </summary>
        public static Mesh BuildFilteredMesh(Mesh src, ICollection<int> deletedTriangles, bool compactVertices)
        {
            if (!src) return null;
            var deleted = deletedTriangles is HashSet<int> hs ? hs : new HashSet<int>(deletedTriangles);
            var dst = UnityEngine.Object.Instantiate(src);
            dst.name = src.name + " (Filtered)";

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

            if (!compactVertices || remainingTris == 0)
            {
                for (int s = 0; s < subCount; s++)
                    dst.SetTriangles(filteredSubs[s], s, calculateBounds: false);
                dst.RecalculateBounds();
                return dst;
            }

            // Build-time vertex compaction so vertex count & blendshape size actually shrink
            // even without AAO.
            int oldVertCount = src.vertexCount;
            var oldToNew = new int[oldVertCount];
            for (int i = 0; i < oldVertCount; i++) oldToNew[i] = -1;

            var newToOld = new List<int>(oldVertCount);
            for (int s = 0; s < subCount; s++)
            {
                var tris = filteredSubs[s];
                for (int i = 0; i < tris.Count; i++)
                {
                    int v = tris[i];
                    if (oldToNew[v] < 0)
                    {
                        oldToNew[v] = newToOld.Count;
                        newToOld.Add(v);
                    }
                    tris[i] = oldToNew[v];
                }
            }

            int newVertCount = newToOld.Count;
            if (newVertCount == oldVertCount)
            {
                for (int s = 0; s < subCount; s++)
                    dst.SetTriangles(filteredSubs[s], s, calculateBounds: false);
                dst.RecalculateBounds();
                return dst;
            }

            var compact = new Mesh { name = src.name + " (Deleted)", indexFormat = src.indexFormat };
            UnityEngine.Object.DestroyImmediate(dst);

            compact.vertices = RemapArray(src.vertices, newToOld);
            if (src.normals != null && src.normals.Length == oldVertCount)
                compact.normals = RemapArray(src.normals, newToOld);
            if (src.tangents != null && src.tangents.Length == oldVertCount)
                compact.tangents = RemapArray(src.tangents, newToOld);
            if (src.colors32 != null && src.colors32.Length == oldVertCount)
                compact.colors32 = RemapArray(src.colors32, newToOld);

            for (int ch = 0; ch < 8; ch++)
            {
                var uvList = new List<Vector4>();
                src.GetUVs(ch, uvList);
                if (uvList.Count == oldVertCount)
                {
                    var remapped = new List<Vector4>(newVertCount);
                    for (int i = 0; i < newVertCount; i++) remapped.Add(uvList[newToOld[i]]);
                    compact.SetUVs(ch, remapped);
                }
            }

            if (src.boneWeights != null && src.boneWeights.Length == oldVertCount)
                compact.boneWeights = RemapArray(src.boneWeights, newToOld);
            if (src.bindposes != null && src.bindposes.Length > 0)
                compact.bindposes = src.bindposes;

            compact.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                compact.SetTriangles(filteredSubs[s], s, calculateBounds: false);

            // Remap all blendshapes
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

        private static T[] RemapArray<T>(T[] src, List<int> newToOld)
        {
            var dst = new T[newToOld.Count];
            for (int i = 0; i < newToOld.Count; i++)
                dst[i] = src[newToOld[i]];
            return dst;
        }
    }
}
