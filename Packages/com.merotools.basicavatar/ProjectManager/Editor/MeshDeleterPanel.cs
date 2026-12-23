using System;
using System.Collections.Generic;
using System.Linq;
using MeroTools.MeshDeleter;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] GameObject meshDeletePickObj;
        [NonSerialized] bool meshDeleteSubscribed;

        void EnsureMeshDeleteSubscription()
        {
            if (meshDeleteSubscribed) return;
            meshDeleteSubscribed = true;
            MeshDeleterSceneTool.StateChanged -= OnMeshDeleteStateChanged;
            MeshDeleterSceneTool.StateChanged += OnMeshDeleteStateChanged;
        }

        void DisposeMeshDeleteUi()
        {
            if (meshDeleteSubscribed)
            {
                MeshDeleterSceneTool.StateChanged -= OnMeshDeleteStateChanged;
                meshDeleteSubscribed = false;
            }
            if (MeshDeleterSceneTool.ActiveTarget)
                MeshDeleterSceneTool.StopEditing();
        }

        void OnMeshDeleteStateChanged()
        {
            if (this) Repaint();
        }

        // ==================== 4. メッシュ削除（非破壊） ====================
        void FinishMeshDeleteSubTab(GameObject targetRoot)
        {
            EnsureMeshDeleteSubscription();

            // 1. 対象オブジェクトを追加
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("オブジェクトを追加（非破壊）", Pink);
                Small("元のFBXやPrefabは変更せず、クリックしたパーツだけビルド時に削除します。");
                GUILayout.Space(4);

                using (new EditorGUILayout.HorizontalScope())
                {
                    meshDeletePickObj = (GameObject)EditorGUILayout.ObjectField(
                        "対象 (D&D)", meshDeletePickObj, typeof(GameObject), true);
                    if (GUILayout.Button("選択中", GUILayout.Width(54)))
                    {
                        if (Selection.activeGameObject)
                            meshDeletePickObj = Selection.activeGameObject;
                        else
                            Notice("Hierarchyでメッシュオブジェクトを選択してください。", MessageType.Warning);
                    }
                }

                GUILayout.Space(4);
                bool canAddSelected = Selection.activeGameObject && IsUnderRoot(Selection.activeGameObject, targetRoot);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!meshDeletePickObj))
                    {
                        ColorButton("＋ 対象を追加", () => AddMeshDeleterTarget(meshDeletePickObj, targetRoot), Pink, true);
                    }
                    using (new EditorGUI.DisabledScope(!canAddSelected))
                    {
                        ColorButton("選択中をそのまま追加", () => AddMeshDeleterTarget(Selection.activeGameObject, targetRoot), Purple, false);
                    }
                }
            }

            Space();

            // 2. 登録済みメッシュ一覧
            var deleters = targetRoot.GetComponentsInChildren<MeroMeshDeleter>(true);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader($"登録済みメッシュ（{deleters.Length} 件）", Cyan);
                if (deleters.Length == 0)
                {
                    Small("まだ登録されていません。上の欄にメッシュ（例：FS_Frillband）を追加してください。");
                }
                else
                {
                    foreach (var comp in deleters)
                    {
                        if (!comp) continue;
                        DrawMeshDeleterRow(comp, targetRoot);
                    }
                }
            }

            // 3. クリック編集オプション
            var active = MeshDeleterSceneTool.ActiveTarget;
            if (active && IsUnderRoot(active.gameObject, targetRoot))
            {
                Space();
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    SectionHeader($"✦ 編集中: {active.name}", Pink);
                    Small("Sceneビューで消したいパーツを左クリックしてください（Shift+クリックで復元 / Escで終了）。");
                    GUILayout.Space(4);

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (TileColored("クリックで削除", CompactHeight, nav, Pink, false, !MeshDeleterSceneTool.RestoreMode))
                        {
                            MeshDeleterSceneTool.RestoreMode = false;
                            SceneView.RepaintAll();
                        }
                        if (TileColored("クリックで復元", CompactHeight, nav, Emerald, false, MeshDeleterSceneTool.RestoreMode))
                        {
                            MeshDeleterSceneTool.RestoreMode = true;
                            SceneView.RepaintAll();
                        }
                    }
                    GUILayout.Space(2);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (TileColored("パーツ単位（まとまり）", CompactHeight, nav, Cyan, false,
                            MeshDeleterSceneTool.SelectionMode == MeshDeleteSelectionMode.Island))
                        {
                            MeshDeleterSceneTool.SelectionMode = MeshDeleteSelectionMode.Island;
                            SceneView.RepaintAll();
                        }
                        if (TileColored("ブラシ（範囲指定）", CompactHeight, nav, Purple, false,
                            MeshDeleterSceneTool.SelectionMode == MeshDeleteSelectionMode.Brush))
                        {
                            MeshDeleterSceneTool.SelectionMode = MeshDeleteSelectionMode.Brush;
                            SceneView.RepaintAll();
                        }
                    }

                    if (MeshDeleterSceneTool.SelectionMode == MeshDeleteSelectionMode.Brush)
                    {
                        GUILayout.Space(4);
                        float nextRadius = EditorGUILayout.Slider("ブラシ半径 (m)", MeshDeleterSceneTool.BrushRadius, 0.005f, 0.12f);
                        if (!Mathf.Approximately(nextRadius, MeshDeleterSceneTool.BrushRadius))
                        {
                            MeshDeleterSceneTool.BrushRadius = nextRadius;
                            SceneView.RepaintAll();
                        }
                    }

                    GUILayout.Space(4);
                    bool mirror = NeonToggle("左右対称（X ミラー）で同時削除", MeshDeleterSceneTool.MirrorX, Pink);
                    if (mirror != MeshDeleterSceneTool.MirrorX)
                    {
                        MeshDeleterSceneTool.MirrorX = mirror;
                        SceneView.RepaintAll();
                    }

                    GUILayout.Space(4);
                    ColorButton("■ 編集を終了する", () => MeshDeleterSceneTool.StopEditing(), Amber, true);
                }
            }
        }

        void DrawMeshDeleterRow(MeroMeshDeleter comp, GameObject targetRoot)
        {
            var mesh = MeshDeleterCore.GetSourceMesh(comp.gameObject);
            int total = MeshDeleterCore.GetTotalTriangleCount(mesh);
            bool editing = MeshDeleterSceneTool.IsEditing(comp);
            bool topoValid = MeshDeleterCore.ValidateTopology(comp, mesh, out string topoError, out bool isLegacy);
            bool canEditObj = MeshDeleterSceneTool.CanEditSceneObject(comp.gameObject, out _);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(comp.gameObject.name, EditorStyles.boldLabel))
                    {
                        Selection.activeGameObject = comp.gameObject;
                        EditorGUIUtility.PingObject(comp.gameObject);
                    }
                    GUILayout.FlexibleSpace();
                    Small(total > 0 ? $"削除 {comp.DeletedCount:N0} / {total:N0} 面" : "メッシュなし");
                }

                if (!topoValid && mesh)
                {
                    Small("⚠ " + topoError);
                    GUILayout.Space(2);
                    bool supported = MeshDeleterCore.CheckMeshSupported(mesh, out _);
                    using (new EditorGUI.DisabledScope(!canEditObj || !supported))
                    {
                        ColorButton("現在のメッシュで設定を再作成", () =>
                        {
                            if (MeshDeleterSceneTool.RecreateForCurrentMesh(comp))
                                Notice($"「{comp.gameObject.name}」の削除設定を現在のメッシュに合わせて再作成しました。");
                            else
                                Notice($"「{comp.gameObject.name}」の設定を再作成できませんでした（MeshのRead/Write等を確認してください）。", MessageType.Warning);
                        }, Amber, true);
                    }
                }
                else if (isLegacy && comp.DeletedCount > 0)
                {
                    Small("※ 旧バージョン設定（署名なし）。編集または再作成で現行形式へ移行できます。");
                }

                GUILayout.Space(2);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (editing)
                    {
                        ColorButton("■ 編集終了", () => MeshDeleterSceneTool.StopEditing(), Amber, true);
                    }
                    else
                    {
                        using (new EditorGUI.DisabledScope(!mesh || !topoValid || !canEditObj))
                            ColorButton("✦ 編集する", () => MeshDeleterSceneTool.StartEditing(comp, targetRoot.transform), Pink, true);
                    }

                    using (new EditorGUI.DisabledScope((comp.DeletedCount == 0 && topoValid) || !canEditObj))
                    {
                        if (GUILayout.Button("全復元", GUILayout.Width(54), GUILayout.Height(ActionHeight)))
                            MeshDeleterSceneTool.ClearAllDeleted(comp);
                    }

                    using (new EditorGUI.DisabledScope(!canEditObj))
                    {
                        if (GUILayout.Button("解除", GUILayout.Width(44), GUILayout.Height(ActionHeight)))
                        {
                            string goName = comp.gameObject ? comp.gameObject.name : "(不明)";
                            if (editing) MeshDeleterSceneTool.StopEditing();
                            Undo.DestroyObjectImmediate(comp);
                            SceneView.RepaintAll();
                            Notice($"{goName} のメッシュ削除設定を解除しました。");
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        void AddMeshDeleterTarget(GameObject go, GameObject targetRoot)
        {
            if (!go) return;
            // W-07 / #11: Unified check for persistent Prefab/FBX, Prefab Stage, Preview Scene, PlayMode.
            if (!MeshDeleterSceneTool.CanEditSceneObject(go, out string editErr))
            {
                Notice(editErr, MessageType.Warning);
                return;
            }
            if (!IsUnderRoot(go, targetRoot))
            {
                Notice($"選択オブジェクト「{go.name}」は対象アバター「{targetRoot.name}」の配下にありません。", MessageType.Warning);
                return;
            }

            var mesh = MeshDeleterCore.GetSourceMesh(go);
            if (!mesh)
            {
                var childRenderers = go.GetComponentsInChildren<Renderer>(true)
                    .Where(r => MeshDeleterCore.GetSourceMesh(r.gameObject) != null)
                    .ToArray();
                if (childRenderers.Length == 1)
                {
                    go = childRenderers[0].gameObject;
                    mesh = MeshDeleterCore.GetSourceMesh(go);
                }
                else
                {
                    Notice("SkinnedMeshRenderer または MeshFilter を持つオブジェクトを選んでください。", MessageType.Warning);
                    return;
                }
            }

            if (!MeshDeleterCore.CheckMeshSupported(mesh, out string unsupported))
            {
                Notice(unsupported, MessageType.Warning);
                return;
            }

            var existing = go.GetComponent<MeroMeshDeleter>();
            if (!existing)
            {
                existing = Undo.AddComponent<MeroMeshDeleter>(go);
                MeshDeleterCore.CaptureTopologySignature(existing, mesh);
                if (PrefabUtility.IsPartOfPrefabInstance(existing))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(existing);
                EditorUtility.SetDirty(existing);
                Notice($"「{go.name}」を追加しました。「編集する」を押すとSceneビューでクリック削除できます。");
            }
            else
            {
                Notice($"「{go.name}」はすでに追加済みです。");
            }

            meshDeletePickObj = go;
            Selection.activeGameObject = go;
            Repaint();
        }

        static bool IsUnderRoot(GameObject go, GameObject root)
        {
            if (!go || !root) return false;
            return go == root || go.transform.IsChildOf(root.transform);
        }
    }
}
