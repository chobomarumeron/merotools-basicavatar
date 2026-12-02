using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace MeroTools.TextureBudget
{
    internal sealed class TextureBudgetPlan
    {
        private const long BytesPerMb = 1024L * 1024;
        private static readonly string[] ProtectedNames = {
            "hair", "髪", "face", "body", "skin", "head", "顔", "頭", "素体", "肌", "身体"
        };
        private static readonly HashSet<string> SupportingSlots = new HashSet<string> {
            "_MatCapTex", "_MatCap2ndTex", "_MatCapBlendMask", "_MatCap2ndBlendMask",
            "_EmissionBlendMask", "_Emission2ndBlendMask", "_MainColorAdjustMask",
            "_Main2ndBlendMask", "_Main3rdBlendMask", "_ShadowStrengthMask",
            "_ShadowBorderMask", "_ShadowBlurMask", "_RimShadeMask", "_MetallicGlossMap",
            "_RimColorTex", "_BacklightColorTex", "_OutlineWidthMask", "_AnisotropyScaleMask"
        };
        private static readonly HashSet<string> ColorSlots = new HashSet<string> {
            "_MainTex", "_BaseMap", "_BaseColorMap", "_Main2ndTex", "_Main3rdTex",
            "_EmissionMap", "_Emission2ndMap", "_OutlineTex", "_ShadowColorTex",
            "_Shadow2ndColorTex", "_Shadow3rdColorTex"
        };

        internal sealed class Entry
        {
            internal Texture Texture;
            internal Texture2D Original;
            internal string Guid;
            internal bool Protected;
            internal float Complexity;
            internal bool MainColor;
            internal bool CapOnly;
            internal string Usage;
            internal long Bytes;
            internal long PlannedBytes;
            internal int MaxDivisor;
            internal int BudgetDivisor;
            internal TextureFormat OutputFormat;
        }

        internal readonly List<Entry> Textures = new List<Entry>();
        internal readonly Dictionary<Entry, int> Changes = new Dictionary<Entry, int>();
        internal long CurrentBytes;
        internal long EstimatedBytes;
        internal long TargetBytes;
        internal int EligibleCount;
        internal bool Mobile;

        internal static string Mb(long bytes) => (bytes / (double)BytesPerMb).ToString("0.0");

        internal static TextureBudgetPlan Analyze(AvatarTextureBudget settings, GameObject root,
            LacTextureBridge lac, BuildContext context, IEnumerable<(EditorCurveBinding binding, Object obj)> animationObjects,
            IEnumerable<Texture2D> protectedOverride = null, double? measuredMb = null)
        {
            var plan = new TextureBudgetPlan
            {
                Mobile = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android,
                TargetBytes = settings.TargetMegabytes * BytesPerMb
            };
            plan.Textures.AddRange(CollectTextures(settings, root, lac, context, animationObjects, protectedOverride));
            plan.CurrentBytes = measuredMb.HasValue
                ? (long)Math.Round(measuredMb.Value * BytesPerMb)
                : plan.Textures.Sum(entry => entry.Bytes);
            plan.EstimatedBytes = plan.CurrentBytes;


            var eligible = plan.Textures.Where(entry => !string.IsNullOrEmpty(entry.Guid))
                .GroupBy(entry => entry.Guid).Where(group => group.Count() == 1)
                .Select(group => group.First())
                .Where(entry => !entry.Protected && entry.Texture is Texture2D
                    && EligibleDimensions((Texture2D)entry.Texture)).ToArray();
            foreach (var entry in eligible)
            {
                var texture = (Texture2D)entry.Texture;
                entry.OutputFormat = plan.Mobile ? TextureFormat.ASTC_4x4 : TextureFormat.BC7;
                if (!plan.Mobile && texture.format == TextureFormat.BC5)
                    entry.OutputFormat = TextureFormat.BC5;
                if (!plan.Mobile && texture.format == TextureFormat.DXT1
                    && AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(entry.Original)) is TextureImporter importer
                    && !importer.DoesSourceTextureHaveAlpha())
                    entry.OutputFormat = TextureFormat.DXT1;

                int divisor = 1;
                while (Mathf.Max(texture.width, texture.height) / divisor > 2048)
                    divisor *= 2;
                if (divisor == 1)
                    continue;
                entry.PlannedBytes = EstimatedOutput(entry, divisor);
                plan.EstimatedBytes -= entry.Bytes - entry.PlannedBytes;
                plan.Changes.Add(entry, divisor);
            }

            if (plan.EstimatedBytes <= plan.TargetBytes)
                return plan;
            var candidates = eligible.Where(entry => !entry.CapOnly).ToArray();
            plan.EligibleCount = candidates.Length;

            if (candidates.Length == 0)
                return plan;
            var scores = lac.AnalyzeComplexity(candidates.Select(entry => (Texture2D)entry.Texture));
            var colorDivisor = lac.CreateDivisorCalculator(0.23f, 0.06f, 4);
            var supportingDivisor = lac.CreateDivisorCalculator(0.30f, 0.10f, 4);
            foreach (var entry in candidates)
            {
                if (!scores.TryGetValue((Texture2D)entry.Texture, out float score) || float.IsNaN(score))
                    continue;

                entry.Complexity = Mathf.Clamp01(score);
                int maxDivisor = entry.MainColor
                    ? colorDivisor(entry.Complexity)
                    : supportingDivisor(entry.Complexity);
                int shortestSide = Mathf.Min(entry.Texture.width, entry.Texture.height);
                while (maxDivisor > 1 && shortestSide / maxDivisor < (entry.MainColor ? 512 : 256))
                    maxDivisor /= 2;
                entry.MaxDivisor = maxDivisor;
                // Only spend additional resolution if the quality-first plan misses the budget.
                int floor = entry.MainColor
                    ? (entry.Complexity >= 0.30f ? 2048 : entry.Complexity >= 0.15f ? 1024 : 512)
                    : (entry.Complexity >= 0.30f ? 512 : 128);
                entry.BudgetDivisor = maxDivisor;
                while (entry.BudgetDivisor < 8 && shortestSide / (entry.BudgetDivisor * 2) >= floor)
                    entry.BudgetDivisor *= 2;

            }
            plan.Allocate(candidates, false);
            if (plan.EstimatedBytes > plan.TargetBytes)
                plan.Allocate(candidates, true);
            return plan;
        }

        private void Allocate(Entry[] candidates, bool useBudgetDivisor)
        {
            foreach (var (divisor, mainColor) in new[] { (1, false), (2, false), (1, true), (4, false), (2, true), (8, false), (4, true), (8, true) })
            {
                var options = candidates.Where(entry => entry.MainColor == mainColor && (useBudgetDivisor ? entry.BudgetDivisor : entry.MaxDivisor) >= divisor)
                    .Select(entry => (entry, bytes: EstimatedOutput(entry, divisor)))
                    .Where(option => option.bytes < option.entry.PlannedBytes)
                    .ToList();
                while (options.Count > 0 && EstimatedBytes > TargetBytes)
                {
                    long needed = EstimatedBytes - TargetBytes;
                    var ordered = options.OrderBy(option => option.entry.PlannedBytes - option.bytes)
                        .ThenBy(option => option.entry.Guid, StringComparer.Ordinal);
                    var option = ordered.Where(item => item.entry.PlannedBytes - item.bytes >= needed)
                        .OrderBy(item => item.entry.Complexity)
                        .ThenBy(item => item.entry.PlannedBytes - item.bytes)
                        .ThenBy(item => item.entry.Guid, StringComparer.Ordinal).FirstOrDefault();
                    if (option.entry == null)
                        option = options.OrderBy(item => item.entry.Complexity)
                            .ThenByDescending(item => item.entry.PlannedBytes - item.bytes).First();

                    EstimatedBytes -= option.entry.PlannedBytes - option.bytes;
                    option.entry.PlannedBytes = option.bytes;
                    Changes[option.entry] = divisor;
                    options.Remove(option);
                }
            }
        }

        internal static IEnumerable<(EditorCurveBinding binding, Object obj)> GetAnimationObjects(VRCAvatarDescriptor descriptor)
        {
            if (!descriptor)
                yield break;

            var clips = new HashSet<AnimationClip>();
            foreach (var component in descriptor.GetComponentsInChildren<Component>(true))
            {
                if (!component)
                    continue;
                using var serialized = new SerializedObject(component);
                var property = serialized.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference)
                        continue;
                    if (property.objectReferenceValue is RuntimeAnimatorController controller)
                        clips.UnionWith(controller.animationClips);
                }
            }
            foreach (var clip in clips)
            {
                if (!clip)
                    continue;
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                        if (key.value)
                            yield return (binding, key.value);
            }
        }

        internal static IEnumerable<Entry> CollectTextures(AvatarTextureBudget settings, GameObject root,
            LacTextureBridge lac, BuildContext context, IEnumerable<(EditorCurveBinding binding, Object obj)> animationObjects,
            IEnumerable<Texture2D> protectedOverride = null)
        {
            var entries = new Dictionary<Texture, Entry>();
            var manual = new HashSet<Texture2D>(protectedOverride ?? settings.ProtectedTextures ?? Array.Empty<Texture2D>());

            Entry GetEntry(Texture texture)
            {
                if (entries.TryGetValue(texture, out var entry))
                    return entry;

                var original = (ObjectRegistry.ActiveRegistry?.GetReference(texture, create: false)?.Object
                    ?? texture) as Texture2D;
                var path = AssetDatabase.GetAssetPath(original);
                var importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as TextureImporter;
                entry = new Entry
                {
                    Texture = texture,
                    Original = original,
                    Guid = AssetDatabase.AssetPathToGUID(path ?? ""),
                    Protected = !original || !importer || (importer.textureType != TextureImporterType.Default && importer.textureType != TextureImporterType.NormalMap)
                        || manual.Contains(original),
                    CapOnly = IsProtectedName(texture.name) || (importer && importer.textureType == TextureImporterType.NormalMap),
                    Bytes = TextureBytes(texture)
                };
                entry.PlannedBytes = entry.Bytes;
                entries.Add(texture, entry);
                return entry;
            }

            void AddMaterial(Material material, Object source, bool protectBinding = false)
            {
                if (!material || !material.shader)
                    return;

                bool lilToon = material.shader.name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0;
                bool protectedUse = protectBinding || IsProtectedName(material.name)
                    || (source is Renderer renderer && IsProtectedName(renderer.name));
                foreach (string slot in material.GetTexturePropertyNames())
                {
                    var texture = material.GetTexture(slot);
                    if (!texture)
                        continue;
                    var entry = GetEntry(texture);
                    bool color = ColorSlots.Contains(slot);
                    if (entry.Usage == null || color)
                        entry.Usage = material.name + " / " + slot;
                    entry.MainColor |= color;
                    bool normal = lac.IsNormalSlot(slot);
                    entry.CapOnly |= normal || (protectedUse && color);
                    entry.Protected |= (!normal && !color && !SupportingSlots.Contains(slot))
                        || (!normal && !lilToon && !(slot == "_MainTex" || slot == "_BaseMap" || slot == "_BaseColorMap"));
                }
            }

            foreach (var reference in lac.Collect(root, context))
                AddMaterial(reference.material, reference.source);
            foreach (var (binding, value) in animationObjects)
            {
                if (value is Texture texture && texture)
                    GetEntry(texture).Protected = true;
                if (value is Material material)
                    AddMaterial(material, null, IsProtectedName(binding.path));
            }

            return entries.Values;
        }


        private static bool IsProtectedName(string name) => ProtectedNames.Any(
            word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

        private static bool EligibleDimensions(Texture2D texture) =>
            !GraphicsFormatUtility.IsHDRFormat(texture.graphicsFormat) &&
            Mathf.Min(texture.width, texture.height) >= 128 &&
            Mathf.Max(texture.width, texture.height) <= 16384 &&
            texture.width % 4 == 0 && texture.height % 4 == 0;

        private static long TextureBytes(Texture texture)
        {
            if (texture is Texture2D tex)
                return MipBytes(tex.width, tex.height, tex.mipmapCount, tex.graphicsFormat);
            return UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(texture);
        }

        internal static Vector2Int OutputDimensions(Texture texture, int divisor) =>
            new Vector2Int((texture.width / divisor + 3) / 4 * 4,
                (texture.height / divisor + 3) / 4 * 4);

        private static long EstimatedOutput(Entry entry, int divisor)
        {
            var size = OutputDimensions(entry.Texture, divisor);
            int mips = entry.Texture.mipmapCount > 1
                ? 1 + Mathf.FloorToInt(Mathf.Log(Mathf.Max(size.x, size.y), 2)) : 1;
            return MipBytes(size.x, size.y, mips, GraphicsFormatUtility.GetGraphicsFormat(entry.OutputFormat, false));
        }

        private static long MipBytes(int width, int height, int mips, GraphicsFormat format)
        {
            int blockWidth = Math.Max(1, (int)GraphicsFormatUtility.GetBlockWidth(format));
            int blockHeight = Math.Max(1, (int)GraphicsFormatUtility.GetBlockHeight(format));
            long blockBytes = GraphicsFormatUtility.GetBlockSize(format);
            long bytes = 0;
            for (var mip = 0; mip < mips; mip++)
            {
                bytes += ((width + blockWidth - 1) / blockWidth)
                    * ((height + blockHeight - 1) / blockHeight) * blockBytes;
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            return bytes;
        }

    }
}
