using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeroTools.MeshDeleter
{
    public enum MeshDeleteSelectionMode
    {
        Island = 0,
        Brush = 1
    }

    public static class MeshDeleterSceneTool
    {
        public static MeroMeshDeleter ActiveTarget { get; private set; }
        public static Transform SymmetryRoot { get; private set; }
        public static bool RestoreMode { get; set; }
        public static bool MirrorX { get; set; } = true;
        public static MeshDeleteSelectionMode SelectionMode { get; set; } = MeshDeleteSelectionMode.Island;
        public static float BrushRadius { get; set; } = 0.025f;

        public static event Action StateChanged;

        private static MeshIslandCache _cache;
        private static Vector3[] _worldVerts;
        private static double _lastBakeTime;
        private static readonly HashSet<int> _deletedSet = new HashSet<int>();
        private static readonly List<int> _hoverTris = new List<int>();
        private static Vector3 _hoverPoint;
        private static bool _hasHover;
        private static Material _overlayMaterial;
        private static bool _hooked;

        static MeshDeleterSceneTool()
        {
            AssemblyReloadEvents.beforeAssemblyReload += CleanupAllResources;
        }

        public static bool IsEditing(MeroMeshDeleter target) => target && ActiveTarget == target;

        public static bool CanEditSceneObject(GameObject go, out string reason)
        {
            if (!go)
            {
                reason = "対象オブジェクトが見つかりません。";
                return false;
            }
            if (EditorUtility.IsPersistent(go))
            {
                reason = "Project内のPrefab/FBXアセットは直接編集できません。Scene上のオブジェクトを選んでください。";
                return false;
            }
            if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                reason = "Prefab編集モード（Prefab Stage）中は元Prefab保護のため操作できません。Sceneへ戻ってから実行してください。";
                return false;
            }
            if (!go.scene.IsValid() || !go.scene.isLoaded || UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(go.scene))
            {
                reason = "有効なScene上のオブジェクトのみ編集できます。";
                return false;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer)
            {
                reason = "Play Mode中またはビルド中は編集できません。";
                return false;
            }
            reason = "";
            return true;
        }

        public static void StartEditing(MeroMeshDeleter target, Transform symmetryRoot = null)
        {
            if (!target || !CanEditSceneObject(target.gameObject, out _))
            {
                StopEditing();
                return;
            }

            // CR-02: Validate topology before starting Scene editing.
            var mesh = MeshDeleterCore.GetSourceMesh(target.gameObject);
            if (!MeshDeleterCore.ValidateTopology(target, mesh, out string reason))
            {
                Debug.LogWarning($"[MeroTools MeshDeleter] 編集開始不可: {reason}", target.gameObject);
                StopEditing();
                return;
            }

            ActiveTarget = target;
            SymmetryRoot = symmetryRoot ? symmetryRoot : target.transform.root;
            RestoreMode = false;
            _cache = null;
            _worldVerts = null;
            _hoverTris.Clear();
            _hasHover = false;
            SyncDeletedSet();
            EnsureHooked();

            Selection.activeGameObject = target.gameObject;
            var sv = SceneView.lastActiveSceneView;
            if (sv)
            {
                sv.Focus();
                sv.Repaint();
            }
            StateChanged?.Invoke();
        }

        public static void StopEditing()
        {
            if (!ActiveTarget && !_hooked) return;
            ActiveTarget = null;
            SymmetryRoot = null;
            _cache = null;
            _worldVerts = null;
            _hoverTris.Clear();
            _hasHover = false;
            Unhook();
            DestroyOverlayMaterial();
            SceneView.RepaintAll();
            StateChanged?.Invoke();
        }

        private static void CleanupAllResources()
        {
            StopEditing();
            DestroyOverlayMaterial();
        }

        private static void DestroyOverlayMaterial()
        {
            if (_overlayMaterial)
            {
                UnityEngine.Object.DestroyImmediate(_overlayMaterial);
                _overlayMaterial = null;
            }
        }

        public static void ClearAllDeleted(MeroMeshDeleter target)
        {
            if (!target || !CanEditSceneObject(target.gameObject, out _)) return;
            var mesh = MeshDeleterCore.GetSourceMesh(target.gameObject);
            Undo.RecordObject(target, "メッシュ削除をすべて復元");
            target.DeletedTriangles.Clear();
            // CR-02: Refresh topology signature when clearing all deletions so future edits match current mesh.
            if (mesh && MeshDeleterCore.CheckMeshSupported(mesh, out _))
                MeshDeleterCore.CaptureTopologySignature(target, mesh);
            RecordPrefabAndDirty(target);
            if (ActiveTarget == target)
            {
                _cache = null;
                _worldVerts = null;
                SyncDeletedSet();
            }
            SceneView.RepaintAll();
            StateChanged?.Invoke();
        }

        public static bool RecreateForCurrentMesh(MeroMeshDeleter target)
        {
            if (!target || !CanEditSceneObject(target.gameObject, out _)) return false;
            var mesh = MeshDeleterCore.GetSourceMesh(target.gameObject);
            if (!mesh || !MeshDeleterCore.CheckMeshSupported(mesh, out _)) return false;

            MeshDeleterCore.ClearTopologyHashCache();
            Undo.RecordObject(target, "現在のメッシュで削除設定を再作成");
            MeshDeleterCore.ResetForCurrentMesh(target, mesh);
            RecordPrefabAndDirty(target);
            if (ActiveTarget == target)
            {
                _cache = null;
                _worldVerts = null;
                _hoverTris.Clear();
                _hasHover = false;
                SyncDeletedSet();
            }
            SceneView.RepaintAll();
            StateChanged?.Invoke();
            return true;
        }

        private static void RecordPrefabAndDirty(MeroMeshDeleter target)
        {
            if (!target) return;
            if (PrefabUtility.IsPartOfPrefabInstance(target))
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            EditorUtility.SetDirty(target);
        }

        private static void EnsureHooked()
        {
            if (_hooked) return;
            _hooked = true;
            SceneView.duringSceneGui += OnSceneGUI;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            SceneView.duringSceneGui -= OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
                StopEditing();
        }

        private static void OnUndoRedo()
        {
            if (!ActiveTarget)
            {
                StopEditing();
                return;
            }
            SyncDeletedSet();
            SceneView.RepaintAll();
            StateChanged?.Invoke();
        }

        private static void SyncDeletedSet()
        {
            _deletedSet.Clear();
            if (ActiveTarget && ActiveTarget.DeletedTriangles != null)
            {
                for (int i = 0; i < ActiveTarget.DeletedTriangles.Count; i++)
                    _deletedSet.Add(ActiveTarget.DeletedTriangles[i]);
            }
        }

        private static bool EnsureCache()
        {
            if (!ActiveTarget) return false;
            var mesh = MeshDeleterCore.GetSourceMesh(ActiveTarget.gameObject);
            if (!mesh) return false;
            if (_cache == null || _cache.SourceMesh != mesh)
            {
                _cache = new MeshIslandCache(mesh);
                _worldVerts = null;
            }
            if (!_cache.IsSupported)
                return false;

            double now = EditorApplication.timeSinceStartup;
            if (_worldVerts == null || _worldVerts.Length != mesh.vertexCount || now - _lastBakeTime > 0.35)
            {
                MeshDeleterCore.BakeWorldVertices(ActiveTarget.gameObject, ref _worldVerts);
                _lastBakeTime = now;
            }
            return _worldVerts != null && _worldVerts.Length > 0;
        }

        private static void OnSceneGUI(SceneView sceneView)
        {
            var ev = Event.current;
            // W-05: Always allow Escape to exit edit mode even if target or mesh disappeared.
            if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
            {
                ev.Use();
                StopEditing();
                return;
            }

            if (!ActiveTarget || !ActiveTarget.gameObject)
            {
                StopEditing();
                return;
            }

            if (!EnsureCache())
            {
                DrawMissingMeshOverlay("対象の Mesh が読み込めません（Esc または 終了 で解除）", allowRecreate: false);
                return;
            }

            // CR-02: Detect mesh replacement or topology change during active editing.
            if (!MeshDeleterCore.ValidateTopology(ActiveTarget, _cache.SourceMesh, out string topoErr))
            {
                DrawMissingMeshOverlay(topoErr, allowRecreate: true);
                return;
            }

            SyncDeletedSet();
            bool effectiveRestore = RestoreMode ^ ev.shift;
            DrawOverlayUI(effectiveRestore);

            // Let Alt+drag (orbit), right-click (fly), middle-click (pan), and scroll pass through.
            bool cameraNav = ev.alt || ev.button == 1 || ev.button == 2;
            if (!cameraNav)
            {
                int controlId = GUIUtility.GetControlID(FocusType.Passive);
                HandleUtility.AddDefaultControl(controlId);

                if (ev.type == EventType.MouseMove || ev.type == EventType.MouseDrag)
                {
                    UpdateHover(ev.mousePosition, effectiveRestore);
                    sceneView.Repaint();
                }
                else if (ev.type == EventType.MouseDown && ev.button == 0)
                {
                    UpdateHover(ev.mousePosition, effectiveRestore);
                    if (_hasHover && _hoverTris.Count > 0)
                    {
                        ApplyEdit(_hoverTris, effectiveRestore);
                        UpdateHover(ev.mousePosition, effectiveRestore);
                        ev.Use();
                        sceneView.Repaint();
                    }
                }
            }

            if (ev.type == EventType.Repaint)
                DrawHighlights(effectiveRestore);
        }

        private static void UpdateHover(Vector2 mousePos, bool restore)
        {
            _hoverTris.Clear();
            _hasHover = false;

            var ray = HandleUtility.GUIPointToWorldRay(mousePos);
            if (restore && _deletedSet.Count == 0)
                return;

            int hitTri = restore
                ? RaycastOnlyInSet(ray, _deletedSet, out _hoverPoint)
                : MeshDeleterCore.RaycastTriangle(ray, _cache, _worldVerts, _deletedSet, out _hoverPoint);

            if (hitTri < 0) return;
            _hasHover = true;

            if (SelectionMode == MeshDeleteSelectionMode.Island)
            {
                int islandId = _cache.TriangleToIsland[hitTri];
                AddIslandTriangles(islandId, restore);
                if (MirrorX)
                {
                    int mirrorId = MeshDeleterCore.FindMirrorIsland(islandId, _cache, _worldVerts, SymmetryRoot);
                    if (mirrorId >= 0)
                        AddIslandTriangles(mirrorId, restore);
                }
            }
            else
            {
                var inSphere = MeshDeleterCore.FindTrianglesInSphere(_hoverPoint, BrushRadius, _cache, _worldVerts);
                for (int i = 0; i < inSphere.Count; i++)
                {
                    int t = inSphere[i];
                    if (restore ? _deletedSet.Contains(t) : !_deletedSet.Contains(t))
                        _hoverTris.Add(t);
                }

                if (MirrorX && SymmetryRoot)
                {
                    Vector3 local = SymmetryRoot.InverseTransformPoint(_hoverPoint);
                    if (Mathf.Abs(local.x) >= 0.005f)
                    {
                        Vector3 mirrorWorld = SymmetryRoot.TransformPoint(new Vector3(-local.x, local.y, local.z));
                        var mirrorTris = MeshDeleterCore.FindTrianglesInSphere(mirrorWorld, BrushRadius, _cache, _worldVerts);
                        for (int i = 0; i < mirrorTris.Count; i++)
                        {
                            int t = mirrorTris[i];
                            if (restore ? _deletedSet.Contains(t) : !_deletedSet.Contains(t))
                                _hoverTris.Add(t);
                        }
                    }
                }
            }
        }

        private static int RaycastOnlyInSet(Ray ray, HashSet<int> includeSet, out Vector3 hitPoint)
        {
            hitPoint = Vector3.zero;
            int bestTri = -1;
            float bestDist = float.MaxValue;
            int vCount = _worldVerts.Length;

            foreach (int t in includeSet)
            {
                if (t < 0 || t >= _cache.TotalTriangles) continue;
                int ia = _cache.TriA[t], ib = _cache.TriB[t], ic = _cache.TriC[t];
                if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                if (MeshDeleterCore.IntersectRayTriangle(ray, _worldVerts[ia], _worldVerts[ib], _worldVerts[ic], out float dist))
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

        private static void AddIslandTriangles(int islandId, bool restore)
        {
            if (islandId < 0 || islandId >= _cache.Islands.Count) return;
            var tris = _cache.Islands[islandId];
            for (int i = 0; i < tris.Length; i++)
            {
                int t = tris[i];
                if (restore ? _deletedSet.Contains(t) : !_deletedSet.Contains(t))
                    _hoverTris.Add(t);
            }
        }

        private static void ApplyEdit(List<int> tris, bool restore)
        {
            Undo.RecordObject(ActiveTarget, restore ? "メッシュパーツを復元" : "メッシュパーツを削除");
            if (!ActiveTarget.HasTopologySignature && _cache != null && _cache.SourceMesh)
                MeshDeleterCore.CaptureTopologySignature(ActiveTarget, _cache.SourceMesh);

            if (restore)
            {
                for (int i = 0; i < tris.Count; i++)
                    _deletedSet.Remove(tris[i]);
            }
            else
            {
                for (int i = 0; i < tris.Count; i++)
                    _deletedSet.Add(tris[i]);
            }

            ActiveTarget.DeletedTriangles.Clear();
            ActiveTarget.DeletedTriangles.AddRange(_deletedSet.OrderBy(i => i));
            RecordPrefabAndDirty(ActiveTarget);
            StateChanged?.Invoke();
        }

        private static Material GetOverlayMaterial()
        {
            if (_overlayMaterial) return _overlayMaterial;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (!shader) return null;
            _overlayMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _overlayMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _overlayMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _overlayMaterial.SetInt("_Cull", (int)CullMode.Off);
            _overlayMaterial.SetInt("_ZWrite", 0);
            _overlayMaterial.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            return _overlayMaterial;
        }

        private static void DrawHighlights(bool restore)
        {
            var mat = GetOverlayMaterial();
            if (!mat) return;
            mat.SetPass(0);

            int vCount = _worldVerts.Length;

            if (restore && _deletedSet.Count > 0)
            {
                GL.Begin(GL.TRIANGLES);
                GL.Color(new Color(0.24f, 0.74f, 0.97f, 0.25f));
                foreach (int t in _deletedSet)
                {
                    if (t < 0 || t >= _cache.TotalTriangles) continue;
                    int ia = _cache.TriA[t], ib = _cache.TriB[t], ic = _cache.TriC[t];
                    if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                    GL.Vertex(_worldVerts[ia]);
                    GL.Vertex(_worldVerts[ib]);
                    GL.Vertex(_worldVerts[ic]);
                }
                GL.End();
            }

            if (_hasHover && _hoverTris.Count > 0)
            {
                GL.Begin(GL.TRIANGLES);
                GL.Color(restore
                    ? new Color(0.20f, 0.90f, 0.55f, 0.65f)
                    : new Color(1.00f, 0.25f, 0.55f, 0.65f));
                for (int i = 0; i < _hoverTris.Count; i++)
                {
                    int t = _hoverTris[i];
                    if (t < 0 || t >= _cache.TotalTriangles) continue;
                    int ia = _cache.TriA[t], ib = _cache.TriB[t], ic = _cache.TriC[t];
                    if (ia >= vCount || ib >= vCount || ic >= vCount) continue;
                    GL.Vertex(_worldVerts[ia]);
                    GL.Vertex(_worldVerts[ib]);
                    GL.Vertex(_worldVerts[ic]);
                }
                GL.End();

                if (SelectionMode == MeshDeleteSelectionMode.Brush)
                {
                    Handles.color = restore ? new Color(0.20f, 0.90f, 0.55f, 0.9f) : new Color(1f, 0.35f, 0.65f, 0.9f);
                    Handles.DrawWireDisc(_hoverPoint, Camera.current ? Camera.current.transform.forward : Vector3.up, BrushRadius);
                }
            }
        }

        private static void DrawMissingMeshOverlay(string msg, bool allowRecreate)
        {
            Handles.BeginGUI();
            var rect = new Rect(12, 12, 380, 68);
            EditorGUI.DrawRect(rect, new Color(0.09f, 0.08f, 0.12f, 0.94f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 3), new Color(0.96f, 0.65f, 0.18f));
            GUILayout.BeginArea(new Rect(rect.x + 10, rect.y + 8, rect.width - 20, rect.height - 12));
            GUILayout.Label("▲ " + msg, EditorStyles.whiteMiniLabel);
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (allowRecreate && ActiveTarget && GUILayout.Button("現在のメッシュで設定を再作成", GUILayout.Height(22)))
                RecreateForCurrentMesh(ActiveTarget);
            if (GUILayout.Button("編集終了", GUILayout.Width(80), GUILayout.Height(22)))
                StopEditing();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            Handles.EndGUI();
        }

        private static void DrawOverlayUI(bool effectiveRestore)
        {
            Handles.BeginGUI();
            var rect = new Rect(12, 12, 340, 86);
            EditorGUI.DrawRect(rect, new Color(0.09f, 0.08f, 0.12f, 0.92f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 3),
                effectiveRestore ? new Color(0.20f, 0.85f, 0.55f) : new Color(1f, 0.39f, 0.65f));

            GUILayout.BeginArea(new Rect(rect.x + 10, rect.y + 8, rect.width - 20, rect.height - 12));
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                $"✦ メッシュ削除中: {ActiveTarget.name}  ({ActiveTarget.DeletedCount} / {_cache.TotalTriangles}面)",
                EditorStyles.whiteBoldLabel
            );
            GUILayout.EndHorizontal();

            GUILayout.Space(2);
            GUILayout.Label(
                effectiveRestore
                    ? "左クリック: 復元  |  Shift離す: 削除  |  Esc: 終了"
                    : "左クリック: 削除  |  Shift+クリック: 復元  |  Esc: 終了",
                EditorStyles.whiteMiniLabel
            );

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(RestoreMode ? "モード: 復元" : "モード: 削除", GUILayout.Height(22)))
                RestoreMode = !RestoreMode;
            if (GUILayout.Button(SelectionMode == MeshDeleteSelectionMode.Island ? "範囲: パーツ" : "範囲: ブラシ", GUILayout.Height(22)))
                SelectionMode = SelectionMode == MeshDeleteSelectionMode.Island
                    ? MeshDeleteSelectionMode.Brush
                    : MeshDeleteSelectionMode.Island;
            if (GUILayout.Button(MirrorX ? "対称: ON" : "対称: OFF", GUILayout.Height(22)))
                MirrorX = !MirrorX;
            if (GUILayout.Button("終了", GUILayout.Width(48), GUILayout.Height(22)))
                StopEditing();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            Handles.EndGUI();
        }
    }
}
