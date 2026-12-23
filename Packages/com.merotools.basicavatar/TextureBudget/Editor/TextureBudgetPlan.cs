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
            "hair", "髪", "face", "body", "skin", "head", "顔", "頭", "素体", "肌", "身体",
            "eye", "eyelash", "eyebrow", "brow", "cheek", "lip", "目", "瞳", "まつげ", "眉", "頬", "唇"
        };
        private static readonly string[] ClothingExclusionWords = {
            "dress", "cloth", "outfit", "wear", "shirt", "skirt", "pants", "ribbon",
            "hat", "cap", "accessory", "accessories", "acc_", "_acc", "pin", "clip",
            "belt", "shoe", "sock", "glove", "sleeve", "衣装", "服", "リボン", "帽子", "アクセ"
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
            internal bool IsRuntimeGenerated;
            internal string ProtectionReason;
            internal float Complexity;
            internal bool Analyzed;
            internal int MinimumDivisor = 1;
            internal bool MainColor;
            internal bool CapOnly;
            internal bool HasManualSize;
            internal bool IsNormal;
            internal bool IsNameProtected;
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


            var eligibleList = new List<Entry>();
            foreach (var group in plan.Textures.Where(entry => !string.IsNullOrEmpty(entry.Guid)).GroupBy(entry => entry.Guid))
            {
                if (group.Any(e => e.Protected))
                    continue;
                var first = group.First();
                if (group.Count() > 1)
                {
                    first.CapOnly = group.Any(e => e.CapOnly);
                    first.MainColor = group.Any(e => e.MainColor);
                    first.IsNormal = group.Any(e => e.IsNormal);
                    first.IsNameProtected = group.Any(e => e.IsNameProtected);
                    if (first.CapOnly && string.IsNullOrEmpty(first.ProtectionReason))
                        first.ProtectionReason = group.Select(e => e.ProtectionReason).FirstOrDefault(r => !string.IsNullOrEmpty(r));
                }
                if (first.Texture is Texture2D t2d && EligibleDimensions(t2d))
                    eligibleList.Add(first);
            }
            foreach (var entry in plan.Textures.Where(entry => entry.IsRuntimeGenerated && !entry.Protected))
            {
                if (entry.Texture is Texture2D t2d && EligibleDimensions(t2d))
                    eligibleList.Add(entry);
            }
            var overrideByGuid = new Dictionary<string, int>(StringComparer.Ordinal);
            if (settings.SizeOverrides != null)
            {
                foreach (var ov in settings.SizeOverrides)
                {
                    if (!ov.texture || ov.maxSize <= 0) continue;
                    string g = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(ov.texture));
                    if (!string.IsNullOrEmpty(g))
                        overrideByGuid[g] = Mathf.Clamp(ov.maxSize, 64, 4096);
                }
            }

            var eligible = eligibleList.ToArray();
            foreach (var entry in eligible)
            {
                var texture = (Texture2D)entry.Texture;
                bool hasAlpha = HasAlpha(entry);
                if (plan.Mobile)
                {
                    entry.OutputFormat = (!entry.MainColor && !entry.CapOnly)
                        ? TextureFormat.ASTC_6x6
                        : TextureFormat.ASTC_4x4;
                }
                else
                {
                    entry.OutputFormat = TextureFormat.BC7;
                    if (texture.format == TextureFormat.BC5)
                        entry.OutputFormat = TextureFormat.BC5;
                    else if (!hasAlpha && (!entry.MainColor && !entry.CapOnly || texture.format == TextureFormat.DXT1))
                        entry.OutputFormat = TextureFormat.DXT1;
                }

                int maxAllowed = 2048;
                int manualMax = 0;
                bool hasManualSize = !string.IsNullOrEmpty(entry.Guid) && overrideByGuid.TryGetValue(entry.Guid, out manualMax);
                if (hasManualSize)
                {
                    maxAllowed = manualMax;
                    entry.HasManualSize = true;
                    entry.CapOnly = true;
                    entry.ProtectionReason = $"指定解像度({manualMax})";
                }

                int divisor = 1;
                while (Mathf.Max(texture.width, texture.height) / divisor > maxAllowed && divisor < 16)
                    divisor *= 2;
                if (divisor == 1)
                    continue;
                entry.MinimumDivisor = divisor;
                entry.PlannedBytes = EstimatedOutput(entry, divisor);
                plan.EstimatedBytes -= entry.Bytes - entry.PlannedBytes;
                plan.Changes.Add(entry, divisor);
            }

            // Uncompressed maps can save memory at full resolution, including normals
            // and skin. Explicit exclusions were already removed from eligible.
            plan.CompressAtCurrentSize(eligible);
            if (plan.EstimatedBytes <= plan.TargetBytes)
                return plan;
            var candidates = eligible.Where(entry => !entry.CapOnly).ToArray();
            plan.EligibleCount = candidates.Length;

            if (candidates.Length > 0)
            {
                var scores = lac.AnalyzeComplexity(candidates.Select(entry => (Texture2D)entry.Texture));
                var colorDivisor = lac.CreateDivisorCalculator(0.23f, 0.06f, 4);
                var supportingDivisor = lac.CreateDivisorCalculator(0.30f, 0.10f, 4);
                foreach (var entry in candidates)
                {
                    if (!scores.TryGetValue((Texture2D)entry.Texture, out float score) || float.IsNaN(score) || float.IsInfinity(score))
                        continue;

                    entry.Analyzed = true;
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
                if (plan.EstimatedBytes > plan.TargetBytes)
                {
                    // Stage 3: Relax resolution floors on normal candidates before touching auto-protected textures.
                    plan.AllocateToTarget(candidates.Where(e => !e.MainColor).ToArray(), new[] { 256, 128 });
                    plan.AllocateToTarget(candidates.Where(e => e.MainColor).ToArray(), new[] { 1024, 512, 256 });
                }
            }
            if (plan.EstimatedBytes > plan.TargetBytes)
            {
                // Stage 4: Gradually relax auto-protection (normals -> protected normals -> face/hair/body)
                // while strictly keeping manually protected textures and manual size overrides untouched.
                var autoCap = eligible.Where(e => e.CapOnly && !e.HasManualSize).ToArray();
                plan.AllocateToTarget(autoCap.Where(e => e.IsNormal && !e.IsNameProtected).ToArray(), new[] { 1024, 512, 256 });
                plan.AllocateToTarget(autoCap.Where(e => e.IsNormal && e.IsNameProtected).ToArray(), new[] { 1024, 512 });
                plan.AllocateToTarget(autoCap.Where(e => !e.IsNormal).ToArray(), new[] { 1024, 512 });
                if (plan.EstimatedBytes > plan.TargetBytes)
                    plan.AllocateToTarget(autoCap, new[] { 256 });
            }
            plan.RestoreDetail();
            return plan;
        }

        private void CompressAtCurrentSize(Entry[] eligible)
        {
            if (EstimatedBytes <= TargetBytes)
                return;

            var options = eligible.Where(entry => !Changes.ContainsKey(entry)
                    && !GraphicsFormatUtility.IsCompressedFormat(entry.Texture.graphicsFormat))
                .Select(entry => (entry, bytes: EstimatedOutput(entry, 1)))
                .Where(option => option.bytes < option.entry.Bytes)
                .OrderBy(option => option.entry.CapOnly)
                .ThenBy(option => option.entry.MainColor)
                .ThenByDescending(option => option.entry.Bytes - option.bytes)
                .ThenBy(option => option.entry.Guid, StringComparer.Ordinal);
            foreach (var (entry, bytes) in options)
            {
                EstimatedBytes -= entry.Bytes - bytes;
                entry.PlannedBytes = bytes;
                Changes.Add(entry, 1);
                if (EstimatedBytes <= TargetBytes)
                    break;
            }
        }

        private void Allocate(Entry[] candidates, bool useBudgetDivisor)
        {
            foreach (var (divisor, mainColor) in new[] { (2, false), (4, false), (2, true), (8, false), (4, true), (8, true) })
            {
                var options = candidates.Where(entry => entry.MainColor == mainColor && (useBudgetDivisor ? entry.BudgetDivisor : entry.MaxDivisor) >= divisor)
                    .Select(entry => (entry, bytes: EstimatedOutput(entry, divisor)))
                    .Where(option => option.bytes < option.entry.PlannedBytes)
                    .ToList();
                while (options.Count > 0 && EstimatedBytes > TargetBytes)
                {
                    long needed = EstimatedBytes - TargetBytes;
                    // Within a similar complexity range, prefer the smallest sufficient saving.
                    var option = options.OrderBy(item => Mathf.FloorToInt(item.entry.Complexity * 20))
                        .ThenBy(item => Math.Abs(needed - (item.entry.PlannedBytes - item.bytes)))
                        .ThenBy(item => item.entry.Guid, StringComparer.Ordinal)
                        .First();

                    EstimatedBytes -= option.entry.PlannedBytes - option.bytes;
                    option.entry.PlannedBytes = option.bytes;
                    Changes[option.entry] = divisor;
                    options.Remove(option);
                }
            }
        }

        // Gradually halve textures down to each resolution floor until EstimatedBytes <= TargetBytes.
        private void AllocateToTarget(Entry[] pool, int[] resolutionFloors)
        {
            if (pool.Length == 0 || EstimatedBytes <= TargetBytes)
                return;

            foreach (int floor in resolutionFloors)
            {
                while (EstimatedBytes > TargetBytes)
                {
                    long needed = EstimatedBytes - TargetBytes;
                    Entry bestEntry = null;
                    int bestDivisor = 0;
                    long bestBytes = 0;
                    long bestScore = long.MaxValue;

                    foreach (var entry in pool)
                    {
                        int currentDivisor = Changes.TryGetValue(entry, out int d) ? d : 1;
                        int nextDivisor = currentDivisor * 2;
                        if (nextDivisor > 16)
                            continue;
                        int shortestSide = Mathf.Min(entry.Texture.width, entry.Texture.height);
                        if (shortestSide / nextDivisor < floor)
                            continue;

                        long nextBytes = EstimatedOutput(entry, nextDivisor);
                        long saving = entry.PlannedBytes - nextBytes;
                        if (saving <= 0)
                            continue;

                        // Prefer the texture whose saving gets closest to the remaining overshoot,
                        // breaking ties toward lower complexity so detailed textures stay sharper.
                        long overshootPenalty = Math.Abs(needed - saving);
                        long complexityBias = (long)(entry.Complexity * 256 * 1024);
                        long score = overshootPenalty + complexityBias;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestEntry = entry;
                            bestDivisor = nextDivisor;
                            bestBytes = nextBytes;
                        }
                    }

                    if (bestEntry == null)
                        break;

                    EstimatedBytes -= bestEntry.PlannedBytes - bestBytes;
                    bestEntry.PlannedBytes = bestBytes;
                    Changes[bestEntry] = bestDivisor;
                }

                if (EstimatedBytes <= TargetBytes)
                    break;
            }
        }

        // A discrete resize can free more than required. Spend the remainder on detail
        // without undoing the mandatory 2048 cap or re-encoding an unchanged original.
        private void RestoreDetail()
        {
            if (EstimatedBytes >= TargetBytes)
                return;

            var ranked = Changes.Keys.Where(entry => !entry.HasManualSize)
                .OrderByDescending(entry => entry.IsNameProtected)
                .ThenByDescending(entry => entry.MainColor)
                .ThenByDescending(entry => entry.IsNormal)
                .ThenByDescending(entry => entry.Complexity)
                .ThenBy(entry => entry.Guid, StringComparer.Ordinal).ToArray();
            foreach (var entry in ranked)
            {
                int divisor = Changes[entry];
                while (divisor > entry.MinimumDivisor)
                {
                    int next = divisor / 2;
                    long bytes = EstimatedOutput(entry, next);
                    if (next == 1)
                        bytes = Math.Min(bytes, entry.Bytes);
                    if (bytes - entry.PlannedBytes > TargetBytes - EstimatedBytes)
                        break;
                    EstimatedBytes += bytes - entry.PlannedBytes;
                    entry.PlannedBytes = bytes;
                    divisor = next;
                    Changes[entry] = divisor;
                }

                if (divisor == 1 && entry.Bytes - entry.PlannedBytes <= TargetBytes - EstimatedBytes)
                {
                    EstimatedBytes += entry.Bytes - entry.PlannedBytes;
                    entry.PlannedBytes = entry.Bytes;
                    Changes.Remove(entry);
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
                var path = original ? AssetDatabase.GetAssetPath(original) : "";
                var importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as TextureImporter;
                bool isRuntime = texture is Texture2D && string.IsNullOrEmpty(path);
                bool isManual = (original && manual.Contains(original)) || (texture is Texture2D t2 && manual.Contains(t2));
                bool badImporterType = importer != null && importer.textureType != TextureImporterType.Default && importer.textureType != TextureImporterType.NormalMap;
                bool isProtected = (!isRuntime && (!original || !importer || badImporterType)) || isManual;
                bool isNameProtected = IsProtectedName(texture.name) || (original && IsProtectedName(original.name));
                bool isNormalImporter = importer != null && importer.textureType == TextureImporterType.NormalMap;
                string reason = isManual ? "手動保護"
                    : badImporterType ? "テクスチャ種別保護"
                    : isNormalImporter ? "ノーマルマップ保護"
                    : isNameProtected ? "名前保護"
                    : isRuntime ? "ビルド時生成"
                    : "";
                entry = new Entry
                {
                    Texture = texture,
                    Original = original,
                    Guid = string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path),
                    IsRuntimeGenerated = isRuntime,
                    Protected = isProtected,
                    IsNormal = isNormalImporter,
                    IsNameProtected = isNameProtected,
                    CapOnly = isNameProtected || isNormalImporter,
                    ProtectionReason = reason,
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

                bool rendererProtected = source is Renderer renderer
                    && (renderer.sharedMaterials == null || renderer.sharedMaterials.Length <= 1)
                    && IsProtectedName(renderer.name);
                bool protectedUse = protectBinding || IsProtectedName(material.name) || rendererProtected;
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
                    if (normal && string.IsNullOrEmpty(entry.ProtectionReason))
                        entry.ProtectionReason = "ノーマルマップ保護";
                    if (protectedUse && color && string.IsNullOrEmpty(entry.ProtectionReason))
                        entry.ProtectionReason = "名前保護";
                    entry.IsNormal |= normal;
                    entry.IsNameProtected |= (protectedUse && color);
                    entry.CapOnly |= normal || (protectedUse && color);
                    bool knownSlot = normal || color || SupportingSlots.Contains(slot) || lac.IsKnownSlot(slot);
                    bool unsupportedSlot = !knownSlot;
                    if (unsupportedSlot)
                    {
                        entry.Protected = true;
                        if (string.IsNullOrEmpty(entry.ProtectionReason) || entry.ProtectionReason == "ビルド時生成")
                            entry.ProtectionReason = "未対応スロット保護";
                    }
                }
            }

            foreach (var reference in lac.Collect(root, context))
                AddMaterial(reference.material, reference.source);
            foreach (var (binding, value) in animationObjects)
            {
                if (value is Texture texture && texture)
                {
                    var e = GetEntry(texture);
                    e.Protected = true;
                    e.ProtectionReason = "アニメ参照保護";
                }
                if (value is Material material)
                    AddMaterial(material, null, IsProtectedName(binding.path));
            }

            return entries.Values;
        }


        private static bool HasAlpha(Entry entry)
        {
            if (entry.Original && AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(entry.Original)) is TextureImporter imp)
                return imp.DoesSourceTextureHaveAlpha();
            return GraphicsFormatUtility.HasAlphaChannel(entry.Texture.graphicsFormat);
        }

        private static bool IsProtectedName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            if (ClothingExclusionWords.Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0))
                return false;
            return ProtectedNames.Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        }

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
