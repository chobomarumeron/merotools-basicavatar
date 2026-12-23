using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace MeroTools.TextureBudget
{
    [CustomEditor(typeof(AvatarTextureBudget))]
    internal sealed class AvatarTextureBudgetInspector : Editor
    {
        private TextureBudgetPlan plan;
        private string error;
        private bool showDetails;
        private bool showLargest;
        private bool expanded;
        private bool measuring;
        private (double megabytes, TextureBudgetBuildReport report)? processed;
        private string measurementError;

        public override void OnInspectorGUI()
        {
            var budget = (AvatarTextureBudget)target;
            var descriptor = budget.GetComponent<VRCAvatarDescriptor>();
            if (!descriptor)
                EditorGUILayout.HelpBox("アバターのルートに追加してください。", MessageType.Warning);

            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("targetMegabytes"),
                new GUIContent("目標容量 (MB)", "ビルド時のテクスチャメモリ目標。LAC のテクスチャ圧縮設定に優先します。"));
            if (serializedObject.ApplyModifiedProperties())
                ClearResults();

            EditorGUILayout.Space(5);
            using (new EditorGUI.DisabledScope(!descriptor))
            {
                int selected = budget.ProtectedTextures?.Count(texture => texture) ?? 0;
                if (GUILayout.Button($"保護するテクスチャを選ぶ　·　{selected} 枚", GUILayout.Height(25)))
                    ProtectedTextureWindow.Open(budget, () =>
                    {
                        if (!this) return;
                        ClearResults();
                        Repaint();
                    });
            }

            EditorGUILayout.Space(8);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.Space(3);
                EditorGUILayout.LabelField("テクスチャメモリ", EditorStyles.boldLabel);
                var lastBuild = SdkBuildTextureRecord.Last(budget.gameObject);
                EditorGUILayout.LabelField("前回の SDK ビルド", string.IsNullOrEmpty(lastBuild) ? "記録なし" : lastBuild);
                EditorGUILayout.LabelField("編集時プレビュー", processed.HasValue ? $"{processed.Value.megabytes:0.00} MB" : "未計測");
                EditorGUILayout.Space(4);
                using (new EditorGUI.DisabledScope(!descriptor || measuring || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button(measuring ? "計測中…" : "NDMF・AAO 適用後を計測", GUILayout.Height(28)))
                        QueueProcessedMeasurement(budget);
                using (new EditorGUI.DisabledScope(!descriptor || !budget.enabled || measuring || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button("アバターの圧縮前後を見る", GUILayout.Height(25)))
                        AvatarComparisonWindow.Open(budget);
                EditorGUILayout.Space(3);
            }
            if (!string.IsNullOrEmpty(measurementError))
                EditorGUILayout.HelpBox(measurementError, MessageType.Error);

            EditorGUILayout.Space(6);
            expanded = EditorGUILayout.Foldout(expanded, "圧縮の内訳と予測", true);
            if (!expanded) return;
            if (processed.HasValue && processed.Value.report != null)
            {
                EditorGUILayout.LabelField(processed.Value.report.Summary, EditorStyles.wordWrappedLabel);
                showLargest = EditorGUILayout.Foldout(showLargest, "容量の大きいテクスチャ", true);
                if (showLargest)
                    EditorGUILayout.HelpBox(processed.Value.report.Largest, MessageType.None);
            }
            using (new EditorGUI.DisabledScope(!descriptor))
                if (GUILayout.Button("適用前の容量と圧縮予測を計算", GUILayout.Height(24)))
                    UpdatePlan(budget, descriptor);

            if (!string.IsNullOrEmpty(error))
                EditorGUILayout.HelpBox(error, MessageType.Error);
            if (plan != null)
            {
                EditorGUILayout.LabelField("現在のテクスチャメモリ", TextureBudgetPlan.Mb(plan.CurrentBytes) + " MB");
                EditorGUILayout.LabelField("圧縮後の予測", TextureBudgetPlan.Mb(plan.EstimatedBytes) + " MB");
                long savings = plan.CurrentBytes - plan.EstimatedBytes;
                EditorGUILayout.LabelField("削減見込み", TextureBudgetPlan.Mb(savings) + " MB");
                if (plan.EstimatedBytes > plan.TargetBytes)
                    EditorGUILayout.HelpBox(plan.Changes.Count == 0
                        ? $"調査対象 {plan.EligibleCount} 枚から、画質保護の範囲で容量を削減できる候補が見つかりませんでした。"
                        : "画質を保てる候補だけでは目標に届きません。", MessageType.Info);

                showDetails = EditorGUILayout.Foldout(showDetails, $"圧縮候補 ({plan.Changes.Count} 枚)", true);
                if (showDetails)
                {
                    foreach (var change in plan.Changes.OrderBy(item => item.Key.Texture.name))
                    {
                        var texture = change.Key.Texture;
                        var size = TextureBudgetPlan.OutputDimensions(texture, change.Value);
                        string reason = change.Value == 1 ? "形式のみ（解像度維持）" : change.Key.Analyzed ? $"複雑度 {change.Key.Complexity:P0}" : "2048 上限";
                        EditorGUILayout.LabelField(texture.name,
                            $"{texture.width}×{texture.height} → {size.x}×{size.y} ({change.Key.OutputFormat}, {reason})");
                    }
                    var skippedHeavy = plan.Textures
                        .Where(e => !plan.Changes.ContainsKey(e) && !string.IsNullOrEmpty(e.ProtectionReason))
                        .OrderByDescending(e => e.Bytes).Take(6).ToArray();
                    if (skippedHeavy.Length > 0)
                    {
                        EditorGUILayout.Space(4);
                        EditorGUILayout.LabelField("保護により維持される主なテクスチャ", EditorStyles.miniBoldLabel);
                        foreach (var e in skippedHeavy)
                            EditorGUILayout.LabelField(e.Texture.name,
                                $"{e.Texture.width}×{e.Texture.height} ({TextureBudgetPlan.Mb(e.Bytes)} MB) [{e.ProtectionReason}]");
                    }
                }
            }
        }

        private void ClearResults()
        {
            plan = null;
            processed = null;
            measurementError = null;
        }

        private void QueueProcessedMeasurement(AvatarTextureBudget budget)
        {
            measuring = true;
            processed = null;
            measurementError = null;
            EditorApplication.delayCall += () =>
            {
                try
                {
                    if (this && budget)
                        processed = ProcessedTextureMeasurement.Measure(budget);
                }
                catch (Exception exception)
                {
                    measurementError = exception.GetBaseException().Message;
                }
                finally
                {
                    measuring = false;
                    if (this)
                        Repaint();
                }
            };
        }

        private void UpdatePlan(AvatarTextureBudget budget, VRCAvatarDescriptor descriptor)
        {
            plan = null;
            error = null;
            try
            {
                var lac = new LacTextureBridge();
                plan = TextureBudgetPlan.Analyze(budget, descriptor.gameObject, lac, null,
                    TextureBudgetPlan.GetAnimationObjects(descriptor));
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
            }
        }

    }
}
