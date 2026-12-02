using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace MeroTools.TextureBudget
{
    internal sealed class ProtectedTextureWindow : EditorWindow
    {
        [SerializeField] private AvatarTextureBudget budget;
        private readonly Dictionary<Texture2D, bool> pending = new Dictionary<Texture2D, bool>();
        private readonly List<(Texture2D texture, long bytes)> textures =
            new List<(Texture2D texture, long bytes)>();
        private HashSet<Texture2D> saved = new HashSet<Texture2D>();
        private Action onApplied;
        private Vector2 scroll;
        private string search = "";
        private string error;
        private bool selectedOnly;
        private bool sortBySize = true;
        private string measurement;
        private MessageType measurementType;
        private bool processing;

        internal static void Open(AvatarTextureBudget target, Action onApplied)
        {
            var window = Resources.FindObjectsOfTypeAll<ProtectedTextureWindow>()
                .FirstOrDefault(existing => existing.budget == target);
            if (!window)
            {
                window = CreateInstance<ProtectedTextureWindow>();
                window.budget = target;
                window.titleContent = new GUIContent("圧縮しないテクスチャ");
                window.minSize = new Vector2(470, 320);
                window.RefreshList();
                window.Show();
            }
            window.onApplied = onApplied;
            window.Focus();
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += RefreshList;
            if (budget)
                RefreshList();
        }

        private void OnDisable() => Undo.undoRedoPerformed -= RefreshList;

        private void RefreshSelection()
        {
            if (!budget)
                return;
            saved = new HashSet<Texture2D>((budget.ProtectedTextures ?? Array.Empty<Texture2D>())
                .Where(texture => texture));
            Repaint();
        }

        private void RefreshList()
        {
            if (!budget)
                return;
            measurement = null;
            RefreshSelection();
            textures.Clear();
            error = null;
            try
            {
                var descriptor = budget.GetComponent<VRCAvatarDescriptor>();
                var entries = TextureBudgetPlan.CollectTextures(budget, budget.gameObject,
                    new LacTextureBridge(), null, TextureBudgetPlan.GetAnimationObjects(descriptor));
                textures.AddRange(entries.Where(entry => entry.Original)
                    .GroupBy(entry => entry.Original)
                    .Select(group => (group.Key, group.Max(entry => entry.Bytes))));
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
            }

            foreach (var texture in saved.Concat(pending.Keys).Distinct())
                if (texture && !textures.Any(row => row.texture == texture))
                    textures.Add((texture, 0));
        }

        private bool IsSelected(Texture2D texture) =>
            pending.TryGetValue(texture, out bool value) ? value : saved.Contains(texture);

        private void OnGUI()
        {
            if (!budget)
            {
                EditorGUILayout.HelpBox("対象のコンポーネントが見つかりません。", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                search = GUILayout.TextField(search, EditorStyles.toolbarSearchField);
                selectedOnly = GUILayout.Toggle(selectedOnly, "選択済みのみ", EditorStyles.toolbarButton);
                if (GUILayout.Button("再取得", EditorStyles.toolbarButton))
                    RefreshList();
            }

            if (!string.IsNullOrEmpty(error))
                EditorGUILayout.HelpBox(error, MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("保護", GUILayout.Width(46));
                if (GUILayout.Button(sortBySize ? "テクスチャ名" : "テクスチャ名 ▲", EditorStyles.toolbarButton))
                    sortBySize = false;
                GUILayout.Label("解像度", GUILayout.Width(100));
                if (GUILayout.Button(sortBySize ? "容量 ▼" : "容量", EditorStyles.toolbarButton, GUILayout.Width(85)))
                    sortBySize = true;
            }

            var rows = textures.Where(row => row.texture && (!selectedOnly || IsSelected(row.texture))
                && row.texture.name.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            var sorted = sortBySize
                ? rows.OrderByDescending(row => row.bytes).ThenBy(row => row.texture.name)
                : rows.OrderBy(row => row.texture.name);
            var visibleRows = sorted.ToArray();

            using (var view = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = view.scrollPosition;
                for (int i = 0; i < visibleRows.Length; i++)
                    DrawRow(visibleRows[i].texture, visibleRows[i].bytes, i);
                if (visibleRows.Length == 0)
                    EditorGUILayout.LabelField("表示できるテクスチャがありません。");
            }

            if (!string.IsNullOrEmpty(measurement))
                EditorGUILayout.HelpBox(measurement, measurementType);

            using (new EditorGUI.DisabledScope(processing || EditorApplication.isPlayingOrWillChangePlaymode))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("選択後の予測を計算"))
                    QueueMeasurement(false);
                if (GUILayout.Button("NDMF・AAO 適用後を計測"))
                    QueueMeasurement(true);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"保護するテクスチャ  {textures.Count(row => row.texture && IsSelected(row.texture))} 枚");
                if (GUILayout.Button(pending.Count == 0 ? "閉じる" : "キャンセル", GUILayout.Width(100)))
                    Close();
                using (new EditorGUI.DisabledScope(pending.Count == 0))
                    if (GUILayout.Button("適用", GUILayout.Width(100)))
                        ApplySelection();
            }
        }

        private void DrawRow(Texture2D texture, long bytes, int index)
        {
            using (var row = new EditorGUILayout.HorizontalScope(GUILayout.Height(38)))
            {
                bool selected = IsSelected(texture);
                if (Event.current.type == EventType.Repaint && (selected || index % 2 == 1))
                    EditorGUI.DrawRect(row.rect, selected ? new Color(0.22f, 0.58f, 0.67f, 0.20f) : new Color(0.5f, 0.5f, 0.5f, 0.08f));
                bool next = EditorGUILayout.Toggle(selected, GUILayout.Width(18));
                if (next != selected)
                {
                    measurement = null;
                    if (next == saved.Contains(texture))
                        pending.Remove(texture);
                    else
                        pending[texture] = next;
                }

                var previewRect = GUILayoutUtility.GetRect(32, 32, GUILayout.Width(32));
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawPreviewTexture(previewRect, texture, null, ScaleMode.ScaleToFit);
                if (GUILayout.Button(new GUIContent(texture.name, AssetDatabase.GetAssetPath(texture)),
                    EditorStyles.label, GUILayout.ExpandWidth(true)))
                    EditorGUIUtility.PingObject(texture);
                GUILayout.Label($"{texture.width} × {texture.height}", GUILayout.Width(100));
                GUILayout.Label(bytes > 0 ? TextureBudgetPlan.Mb(bytes) + " MB" : "—", GUILayout.Width(75));
            }
        }

        private void QueueMeasurement(bool processAvatar)
        {
            var selection = GetSelection();
            processing = true;
            measurement = "計測中…";
            measurementType = MessageType.Info;
            EditorApplication.delayCall += () =>
            {
                if (!this || !budget)
                    return;
                try
                {
                    if (processAvatar)
                    {
                        var result = ProcessedTextureMeasurement.Measure(budget, selection);
                        measurement = $"NDMF・AAO 適用後のテクスチャメモリ  {result.megabytes:0.00} MB";
                        if (result.report != null)
                            measurement += "\n" + result.report.Summary;
                    }
                    else
                    {
                        var descriptor = budget.GetComponent<VRCAvatarDescriptor>();
                        var plan = TextureBudgetPlan.Analyze(budget, budget.gameObject, new LacTextureBridge(), null,
                            TextureBudgetPlan.GetAnimationObjects(descriptor), selection);
                        measurement = $"現在 {TextureBudgetPlan.Mb(plan.CurrentBytes)} MB → 選択後の予測 {TextureBudgetPlan.Mb(plan.EstimatedBytes)} MB";
                        if (plan.EstimatedBytes > plan.TargetBytes)
                            measurement += $"（目標 {TextureBudgetPlan.Mb(plan.TargetBytes)} MB）";
                    }
                }
                catch (Exception exception)
                {
                    measurement = exception.GetBaseException().Message;
                    measurementType = MessageType.Error;
                }
                finally
                {
                    processing = false;
                    Repaint();
                }
            };
        }

        private List<Texture2D> GetSelection()
        {
            var result = (budget.ProtectedTextures ?? Array.Empty<Texture2D>())
                .Where(texture => texture && (!pending.TryGetValue(texture, out bool selected) || selected))
                .Distinct().ToList();
            result.AddRange(pending.Where(pair => pair.Key && pair.Value && !result.Contains(pair.Key))
                .Select(pair => pair.Key));
            return result;
        }

        private void ApplySelection()
        {
            string previousMeasurement = measurement;
            ProcessedTextureMeasurement.WriteSelection(budget, GetSelection(), true);
            pending.Clear();
            RefreshSelection();
            measurement = previousMeasurement;
            onApplied?.Invoke();
        }


    }
}
