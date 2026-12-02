using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeroTools.TextureBudget
{
    internal sealed class AvatarComparisonWindow : EditorWindow
    {
        private static AvatarComparisonWindow capturing;
        private GameObject expectedRoot;
        private int requestVersion;
        private readonly PreviewRenderUtility[] previews = new PreviewRenderUtility[2];
        private readonly List<Object> owned = new List<Object>();
        private Vector3 pivot, home, face;
        private Quaternion basis;
        private float yaw, pitch, distance, extent;
        private int mode;
        private string message;
        private static readonly string[] Modes = { "左右比較", "圧縮前", "圧縮後" };

        internal static void Open(AvatarTextureBudget budget)
        {
            var window = GetWindow<AvatarComparisonWindow>("アバターの圧縮前後");
            window.minSize = new Vector2(440, 300);
            window.Release();
            int version = ++window.requestVersion;
            window.message = "比較用のモデルを準備しています…";
            EditorApplication.delayCall += () =>
            {
                if (!window || !budget || version != window.requestVersion) return;
                try
                {
                    capturing = window;
                    ProcessedTextureMeasurement.Measure(budget, onClone: clone => window.expectedRoot = clone);
                    window.message = window.previews[1] != null ? null : "表示できるモデルがありません。";
                }
                catch (Exception exception) { window.Release(); window.message = exception.GetBaseException().Message; }
                finally { capturing = null; window.expectedRoot = null; if (window) window.Repaint(); }
            };
        }

        internal static void Capture(GameObject root, bool after)
        {
            if (capturing && capturing.expectedRoot == root)
                capturing.CreateModel(root, after ? 1 : 0);
        }

        private void CreateModel(GameObject root, int side)
        {
            var preview = previews[side] = new PreviewRenderUtility();
            preview.cameraFieldOfView = 32;
            preview.camera.allowMSAA = true;
            preview.camera.backgroundColor = new Color(.19f, .20f, .22f);
            preview.camera.clearFlags = CameraClearFlags.SolidColor;
            preview.ambientColor = new Color(.48f, .48f, .48f);
            var model = new GameObject("Texture Budget Preview") { hideFlags = HideFlags.HideAndDontSave };
            preview.AddSingleGO(model);
            var materials = new Dictionary<Material, Material>();
            var temporaryTextures = new Dictionary<Texture, Texture>();
            Bounds bounds = default;
            bool found = false;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || renderer.forceRenderingOff) continue;
                Mesh mesh;
                if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    mesh = new Mesh();
                    owned.Add(mesh);
                    skin.BakeMesh(mesh);
                }
                else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh)
                {
                    mesh = Object.Instantiate(filter.sharedMesh);
                    owned.Add(mesh);
                }
                else continue;

                var part = new GameObject(renderer.name);
                part.transform.SetParent(model.transform, false);
                part.transform.SetPositionAndRotation(renderer.transform.position, renderer.transform.rotation);
                part.transform.localScale = renderer.transform.lossyScale;
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                var display = part.AddComponent<MeshRenderer>();
                display.sharedMaterials = renderer.sharedMaterials.Select(original =>
                {
                    if (!original) return null;
                    if (materials.TryGetValue(original, out var cached)) return cached;
                    var copy = new Material(original);
                    owned.Add(copy);
                    materials.Add(original, copy);
                    foreach (var slot in copy.GetTexturePropertyNames())
                    {
                        var texture = copy.GetTexture(slot);
                        if (!(texture is Texture2D) || (EditorUtility.IsPersistent(texture)
                            && !AssetDatabase.GetAssetPath(texture).StartsWith("Assets/MeroTextureBudgetPreview_", StringComparison.Ordinal))) continue;
                        if (!temporaryTextures.TryGetValue(texture, out var retained))
                        {
                            retained = Object.Instantiate(texture);
                            temporaryTextures.Add(texture, retained);
                            owned.Add(retained);
                        }
                        copy.SetTexture(slot, retained);
                    }
                    return copy;
                }).ToArray();
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                display.SetPropertyBlock(block);
                if (!found) bounds = display.bounds;
                else bounds.Encapsulate(display.bounds);
                found = true;
            }
            if (!found) throw new InvalidOperationException("表示中のメッシュがありません。");
            if (side == 0)
            {
                home = bounds.center;
                basis = root.transform.rotation;
                extent = Mathf.Max(.05f, bounds.extents.magnitude);
                var animator = root.GetComponent<Animator>();
                var head = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                face = head ? head.position + root.transform.up * bounds.size.y * .05f : home + root.transform.up * bounds.extents.y * .72f;
                Frame(false);
            }
        }

        private void Frame(bool close)
        {
            pivot = close ? face : home;
            distance = extent * (close ? .8f : 4f);
            yaw = pitch = 0;
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                mode = GUILayout.Toolbar(mode, Modes, EditorStyles.toolbarButton);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("全身", EditorStyles.toolbarButton)) Frame(false);
                if (GUILayout.Button("顔", EditorStyles.toolbarButton)) Frame(true);
            }
            if (!string.IsNullOrEmpty(message) || previews[1] == null)
            {
                EditorGUILayout.HelpBox(message ?? "Inspector からプレビューを開いてください。", MessageType.Info);
                return;
            }
            GUILayout.Label("ドラッグで回転　·　中ドラッグ／Shift＋ドラッグで移動　·　ホイールでズーム", EditorStyles.centeredGreyMiniLabel);
            Rect area = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var rotation = basis * Quaternion.Euler(pitch, yaw, 0);
            var e = Event.current;
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.MouseDown && area.Contains(e.mousePosition) && e.button <= 2)
            { GUIUtility.hotControl = control; e.Use(); }
            if (e.type == EventType.MouseUp && GUIUtility.hotControl == control)
            { GUIUtility.hotControl = 0; e.Use(); }
            if (e.type == EventType.ScrollWheel && area.Contains(e.mousePosition))
            {
                distance = Mathf.Clamp(distance * Mathf.Exp(e.delta.y * .055f), extent * .015f, extent * 25);
                e.Use(); Repaint();
            }
            if (e.type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                if (e.button == 2 || e.shift)
                    pivot += rotation * new Vector3(e.delta.x, e.delta.y, 0) * (distance * .574f / Mathf.Max(1, area.height));
                else { yaw += e.delta.x * .45f; pitch = Mathf.Clamp(pitch + e.delta.y * .45f, -89, 89); }
                e.Use(); Repaint();
            }
            if (e.type != EventType.Repaint || area.height < 2) return;
            for (int side = 0; side < 2; side++)
            {
                if (mode != 0 && mode != side + 1) continue;
                var rect = area;
                if (mode == 0) { rect.width = area.width * .5f; rect.x += side * rect.width; }
                var preview = previews[side];
                var camera = preview.camera;
                camera.nearClipPlane = Mathf.Max(.001f, distance * .001f);
                camera.farClipPlane = distance + extent * 5;
                camera.transform.SetPositionAndRotation(pivot + rotation * Vector3.forward * distance,
                    rotation * Quaternion.Euler(0, 180, 0));
                preview.lights[0].transform.rotation = basis * Quaternion.Euler(28, 155, 0);
                preview.lights[0].intensity = 1f;
                preview.lights[1].intensity = .4f;
                preview.BeginPreview(rect, GUIStyle.none);
                preview.Render();
                GUI.DrawTexture(rect, preview.EndPreview(), ScaleMode.StretchToFill);
                GUI.Label(new Rect(rect.x + 6, rect.y + 4, 64, 21), Modes[side + 1], EditorStyles.helpBox);
            }
        }

        private void Release()
        {
            for (int i = 0; i < previews.Length; i++)
            { previews[i]?.Cleanup(); previews[i] = null; }
            foreach (var asset in owned) if (asset) Object.DestroyImmediate(asset);
            owned.Clear();
        }

        private void OnDisable()
        {
            requestVersion++;
            Release();
        }
    }
}
