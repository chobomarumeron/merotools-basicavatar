using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;
using Object = UnityEngine.Object;

namespace MeroTools.TextureBudget
{
    internal static class ProcessedTextureMeasurement
    {
        private static GameObject breakdownRoot;
        internal static bool RequestsBreakdown(GameObject root) => root == breakdownRoot;
        internal static (double megabytes, TextureBudgetBuildReport report) Measure(AvatarTextureBudget budget, List<Texture2D> selection = null, Action<GameObject> onClone = null)
        {
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject holder = null;
            string temporaryAssets = "Assets/MeroTextureBudgetPreview_" + Guid.NewGuid().ToString("N");
            try
            {
                holder = EditorUtility.CreateGameObjectWithHideFlags("Texture Budget Preview", HideFlags.HideAndDontSave);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(holder, preview);
                var clone = Object.Instantiate(budget.gameObject, holder.transform, true);
                clone.transform.SetParent(null, true);
                breakdownRoot = onClone == null ? clone : null;
                onClone?.Invoke(clone);
                var settings = clone.GetComponent<AvatarTextureBudget>();
                if (selection != null)
                    WriteSelection(settings, selection, false);
                using var scope = new OverrideTemporaryDirectoryScope(temporaryAssets);
                var context = AvatarProcessor.ProcessAvatar(clone, AmbientPlatform.DefaultPlatform);
                if (!context.Successful)
                    throw new InvalidOperationException("NDMF の処理中にエラーが発生しました。NDMF のエラーレポートを確認してください。");

                return (SDKTextureMegabytes(clone), budget.enabled ? context.GetState<TextureBudgetBuildReport>() : null);
            }
            finally
            {
                breakdownRoot = null;
                if (holder && holder.scene != preview)
                    Object.DestroyImmediate(holder);
                EditorSceneManager.ClosePreviewScene(preview);
                if (AssetDatabase.IsValidFolder(temporaryAssets))
                    AssetDatabase.DeleteAsset(temporaryAssets);
            }
        }

        internal static double SDKTextureMegabytes(GameObject avatar)
        {
            bool mobile = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android
                || EditorUserBuildSettings.activeBuildTarget == BuildTarget.iOS;
            var stats = new AvatarPerformanceStats(mobile);
            AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, mobile);
            if (!stats.textureMegabytes.HasValue)
                throw new InvalidOperationException("SDK のテクスチャメモリを取得できませんでした。");
            return stats.textureMegabytes.Value;
        }

        internal static void WriteSelection(AvatarTextureBudget target, List<Texture2D> selection, bool undo)
        {
            using var serialized = new SerializedObject(target);
            var property = serialized.FindProperty("protectedTextures");
            property.arraySize = selection.Count;
            for (int i = 0; i < selection.Count; i++)
                property.GetArrayElementAtIndex(i).objectReferenceValue = selection[i];
            if (undo)
                serialized.ApplyModifiedProperties();
            else
                serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
