using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(MeroTools.TextureBudget.TextureBudgetPlugin))]

namespace MeroTools.TextureBudget
{
    internal sealed class TextureBudgetPlugin : Plugin<TextureBudgetPlugin>
    {
        protected override void Configure()
        {
            InPhase(BuildPhase.Optimizing)
                .BeforePlugin("dev.limitex.avatar-compressor.texture")
                .Run("Defer LAC for Texture Budget avatars", context =>
                {
                    var root = context.AvatarRootObject;
                    var budget = root.GetComponent<AvatarTextureBudget>();
                    if (budget && budget.enabled)
                        new LacTextureBridge().RemoveCompressor(root);
                });

            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("dev.limitex.avatar-compressor.texture")
                .AfterPlugin("com.anatawa12.avatar-optimizer")
                .AfterPlugin("net.rs64.tex-trans-tool")
                .WithRequiredExtensions(new[] { typeof(AnimatorServicesContext) },
                    sequence => sequence.Run("Apply LAC texture budget after optimization", ApplyBudget));
        }

        private static void ApplyBudget(BuildContext context)
        {
            var root = context.AvatarRootObject;
            var budget = root.GetComponent<AvatarTextureBudget>();
            if (!budget || !budget.enabled)
                return;

            if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode
                && !UnityEditor.BuildPipeline.isBuildingPlayer
                && UnityEditor.EditorPrefs.GetBool("MeroTools.PM.SkipTexBudgetInPlay", false))
            {
                Object.DestroyImmediate(budget);
                return;
            }

            var lac = new LacTextureBridge();
            var animationObjects = context.Extension<AnimatorServicesContext>()
                .AnimationIndex.GetPPtrReferencedObjectsWithBinding;
            var before = ProcessedTextureMeasurement.SDKTextureMegabytes(root);
            var plan = TextureBudgetPlan.Analyze(budget, root, lac, context, animationObjects, measuredMb: before);
            AvatarComparisonWindow.Capture(root, false);
            lac.Apply(context, plan);
            AvatarComparisonWindow.Capture(root, true);
            var after = ProcessedTextureMeasurement.SDKTextureMegabytes(root);
            var report = context.GetState<TextureBudgetBuildReport>();
            report.PlannedCount = plan.Changes.Count;
            if (ProcessedTextureMeasurement.RequestsBreakdown(root))
            {
                try
                {
                    var remaining = TextureBudgetPlan.CollectTextures(budget, root, lac, context,
                        context.Extension<AnimatorServicesContext>().AnimationIndex.GetPPtrReferencedObjectsWithBinding);
                    report.Largest = string.Join("\n", remaining.OrderByDescending(entry => entry.Bytes).Take(10)
                        .Select(entry =>
                        {
                            string tag = string.IsNullOrEmpty(entry.ProtectionReason) ? "" : $" [{entry.ProtectionReason}]";
                            return $"{entry.Texture.name}  {entry.Texture.width}×{entry.Texture.height}  {TextureBudgetPlan.Mb(entry.Bytes)} MB  {entry.Texture.graphicsFormat}{tag}\n  {entry.Usage}";
                        }));
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[Texture Budget] 内訳ログ生成をスキップしました: {ex.Message}", root);
                }
            }
            SdkBuildTextureRecord.Track(root);
            report.BeforeMb = before;
            report.AfterMb = after;
            int targetMb = budget.TargetMegabytes;

            try
            {
                if (after > targetMb + 5)
                {
                    var remaining = TextureBudgetPlan.CollectTextures(budget, root, lac, context,
                        context.Extension<AnimatorServicesContext>().AnimationIndex.GetPPtrReferencedObjectsWithBinding);
                    string top = string.Join(" / ", remaining.OrderByDescending(entry => entry.Bytes).Take(5)
                        .Select(entry =>
                        {
                            string tag = string.IsNullOrEmpty(entry.ProtectionReason) ? "" : $"[{entry.ProtectionReason}]";
                            return $"{entry.Texture.name}({entry.Texture.width}x{entry.Texture.height},{TextureBudgetPlan.Mb(entry.Bytes)}MB{tag})";
                        }));
                    Debug.LogWarning($"[Texture Budget] 目標 {targetMb} MB / SDK 計測 {before:0.00} → {after:0.00} MB（圧縮対象 {report.PlannedCount} 枚）残存上位: {top}", root);
                }
                else
                {
                    Debug.Log($"[Texture Budget] 目標 {targetMb} MB / SDK 計測 {before:0.00} → {after:0.00} MB（圧縮対象 {report.PlannedCount} 枚）", root);
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[Texture Budget] 診断ログ生成をスキップしました: {ex.Message}", root);
            }
            finally
            {
                if (budget) Object.DestroyImmediate(budget);
            }
        }
    }

    internal sealed class TextureBudgetBuildReport
    {
        internal int PlannedCount;
        internal string Largest;
        internal double BeforeMb;
        internal double AfterMb;

        internal string Summary =>
            $"AAO 後に LAC を適用（対象 {PlannedCount} 枚）  {BeforeMb:0.0} → {AfterMb:0.0} MB";
    }
}
