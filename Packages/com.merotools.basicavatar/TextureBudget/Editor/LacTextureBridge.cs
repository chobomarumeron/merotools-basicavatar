using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeroTools.TextureBudget
{
    // LAC 0.9.0 exposes these members on internal types. Keep integration details here.
    internal sealed class LacTextureBridge
    {
        private const string RuntimeNamespace = "dev.limitex.avatar.compressor.";
        private readonly Type compressor;
        private readonly Type frozen;
        private readonly Type collector;
        private readonly PropertyInfo materialProperty;
        private readonly PropertyInfo sourceProperty;

        internal LacTextureBridge()
        {
            compressor = FindType(RuntimeNamespace + "TextureCompressor", "dev.limitex.avatar-compressor");
            frozen = FindType(RuntimeNamespace + "FrozenTextureSettings", "dev.limitex.avatar-compressor");
            collector = FindType(RuntimeNamespace + "editor.texture.MaterialCollector", "dev.limitex.avatar-compressor.editor");
            var reference = FindType(RuntimeNamespace + "editor.texture.MaterialReference", "dev.limitex.avatar-compressor.editor");
            materialProperty = reference.GetProperty("Material");
            sourceProperty = reference.GetProperty("SourceObject");
        }

        private static Type FindType(string name, string assembly)
        {
            return Type.GetType(name + ", " + assembly) ??
                throw new InvalidOperationException("LAC Texture Compressor 0.9.0 が必要です。");
        }

        internal IEnumerable<(Material material, Object source)> Collect(GameObject root, BuildContext context)
        {
            var method = collector.GetMethod("CollectAll", new[] {
                context == null ? typeof(GameObject) : typeof(BuildContext)
            });
            foreach (var entry in (IEnumerable)method.Invoke(null, new object[] { (object)context ?? root }))
                yield return ((Material)materialProperty.GetValue(entry), (Object)sourceProperty.GetValue(entry));
        }

        private static Type EditorTextureType(string name) =>
            FindType(RuntimeNamespace + "editor.texture." + name, "dev.limitex.avatar-compressor.editor");

        private readonly MethodInfo category = EditorTextureType("TexturePropertyDefinitions").GetMethod("GetCategory");
        private readonly MethodInfo knownProperty = EditorTextureType("TexturePropertyDefinitions").GetMethod("IsKnownTextureProperty");
        internal bool IsNormalSlot(string slot) => category.Invoke(null, new object[] { slot }).ToString() == "Normal";
        internal bool IsKnownSlot(string slot) => knownProperty != null && (bool)knownProperty.Invoke(null, new object[] { slot });

        internal Dictionary<Texture2D, float> AnalyzeComplexity(IEnumerable<Texture2D> textures)
        {
            var infoType = EditorTextureType("TextureInfo");
            var input = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(
                typeof(Texture2D), infoType));
            foreach (var texture in textures)
                input.Add(texture, Activator.CreateInstance(infoType));

            var preferences = EditorTextureType("TextureCompressorPreferences");
            var resizeBackend = preferences.GetProperty("ResizeBackend").GetValue(null);
            var analysisBackend = preferences.GetProperty("AnalysisBackend").GetValue(null);
            var processor = Activator.CreateInstance(EditorTextureType("TextureProcessor"), 4, 16384, false, resizeBackend);
            var strategy = FindType(RuntimeNamespace + "AnalysisStrategyType", "dev.limitex.avatar-compressor");
            var analyzerType = EditorTextureType("TextureAnalyzer");
            // Match LAC High Quality's Combined analysis weights.
            var analyzer = Activator.CreateInstance(analyzerType, Enum.Parse(strategy, "Combined"),
                0.1f, 0.5f, 0.4f, processor, analysisBackend);
            return (Dictionary<Texture2D, float>)analyzerType.GetMethod("AnalyzeBatch").Invoke(analyzer, new object[] { input });
        }

        internal Func<float, int> CreateDivisorCalculator(float high, float low, int maxDivisor)
        {
            var type = EditorTextureType("ComplexityCalculator");
            var calculator = Activator.CreateInstance(type, high, low, 1, maxDivisor);
            return (Func<float, int>)Delegate.CreateDelegate(typeof(Func<float, int>),
                calculator, type.GetMethod("CalculateRecommendedDivisor"));
        }

        internal void RemoveCompressor(GameObject root)
        {
            foreach (var component in root.GetComponentsInChildren(compressor, true))
                Object.DestroyImmediate(component);
        }

        internal void Apply(BuildContext context, TextureBudgetPlan plan)
        {
            var root = context.AvatarRootObject;
            var existing = root.GetComponentsInChildren(compressor, true);
            if (plan.Changes.Count == 0)
            {
                foreach (var component in existing)
                    Object.DestroyImmediate(component);
                return;
            }

            var pinned = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(frozen));
            var formatType = frozen.GetField("Format").FieldType;
            var runtimeChanges = new List<KeyValuePair<TextureBudgetPlan.Entry, int>>();
            foreach (var change in plan.Changes)
            {
                if (string.IsNullOrEmpty(change.Key.Guid))
                {
                    runtimeChanges.Add(change);
                    continue;
                }
                var format = Enum.Parse(formatType, change.Key.OutputFormat.ToString());
                pinned.Add(Activator.CreateInstance(frozen, change.Key.Guid, change.Value, format, false));
            }

            if (pinned.Count > 0)
            {
                var exclusions = plan.Textures
                    .Where(entry => !plan.Changes.ContainsKey(entry) && entry.Original)
                    .Select(entry => entry.Original).Distinct().ToList();
                var fields = new Dictionary<string, object>
                {
                    ["DetectUnusedTextures"] = false,
                    ["BakeLilToonTextures"] = false,
                    ["ProcessMainTextures"] = true,
                    ["ProcessNormalMaps"] = true,
                    ["ProcessEmissionMaps"] = true,
                    ["ProcessOtherTextures"] = true,
                    ["SkipUnknownUncompressedTextures"] = true,
                    ["ExcludedPaths"] = new List<string>(),
                    ["ExcludedTextures"] = exclusions,
                    ["FrozenTextures"] = pinned,
                    ["MinSourceSize"] = 1,
                    ["SkipIfSmallerThan"] = 0,
                    ["MinResolution"] = 4,
                    ["MaxResolution"] = 16384,
                    ["ForcePowerOfTwo"] = false
                };
                var platform = compressor.GetField("TargetPlatform");
                fields.Add("TargetPlatform", Enum.Parse(platform.FieldType, plan.Mobile ? "Mobile" : "Desktop"));
                var assignments = fields.Select(pair => (
                    field: compressor.GetField(pair.Key) ?? throw new MissingFieldException(compressor.FullName, pair.Key),
                    value: pair.Value)).ToArray();

                var config = root.GetComponent(compressor) ?? root.AddComponent(compressor);
                foreach (var assignment in assignments)
                    assignment.field.SetValue(config, assignment.value);
                foreach (var component in existing)
                    if (component != config)
                        Object.DestroyImmediate(component);
                var pass = EditorTextureType("TextureCompressorPass");
                pass.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(Activator.CreateInstance(pass, nonPublic: true), new object[] { context });
            }
            else
            {
                foreach (var component in existing)
                    Object.DestroyImmediate(component);
            }

            if (runtimeChanges.Count > 0)
                ApplyRuntimeTextures(context, runtimeChanges);
        }

        private static void ApplyRuntimeTextures(BuildContext context, List<KeyValuePair<TextureBudgetPlan.Entry, int>> changes)
        {
            var replacements = new Dictionary<Texture, Texture2D>();
            foreach (var change in changes)
            {
                var entry = change.Key;
                if (!(entry.Texture is Texture2D src))
                    continue;
                var size = TextureBudgetPlan.OutputDimensions(src, change.Value);
                bool linear = !UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(src.graphicsFormat);
                var rt = RenderTexture.GetTemporary(size.x, size.y, 0, RenderTextureFormat.ARGB32,
                    linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
                var prev = RenderTexture.active;
                try
                {
                    Graphics.Blit(src, rt);
                    RenderTexture.active = rt;
                    var dst = new Texture2D(size.x, size.y, TextureFormat.RGBA32, src.mipmapCount > 1, linear)
                    {
                        name = src.name,
                        wrapMode = src.wrapMode,
                        filterMode = src.filterMode,
                        anisoLevel = src.anisoLevel
                    };
                    dst.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0);
                    dst.Apply(src.mipmapCount > 1, false);
                    EditorUtility.CompressTexture(dst, entry.OutputFormat, TextureCompressionQuality.Best);
                    dst.Apply(false, true);
                    ObjectRegistry.RegisterReplacedObject(src, dst);
                    replacements[src] = dst;
                }
                finally
                {
                    RenderTexture.active = prev;
                    RenderTexture.ReleaseTemporary(rt);
                }
            }
            if (replacements.Count == 0)
                return;

            // C-02: Never mutate persistent Material assets directly; clone once per shared asset and register with NDMF.
            var clonedMaterials = new Dictionary<Material, Material>();
            foreach (var renderer in context.AvatarRootObject.GetComponentsInChildren<Renderer>(true))
            {
                var mats = renderer.sharedMaterials;
                bool rendererChanged = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (!mat) continue;

                    bool needsUpdate = false;
                    foreach (var slot in mat.GetTexturePropertyNames())
                    {
                        var tex = mat.GetTexture(slot);
                        if (tex && replacements.ContainsKey(tex))
                        {
                            needsUpdate = true;
                            break;
                        }
                    }
                    if (!needsUpdate) continue;

                    Material targetMat = mat;
                    if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(mat)) || EditorUtility.IsPersistent(mat))
                    {
                        if (!clonedMaterials.TryGetValue(mat, out targetMat))
                        {
                            targetMat = Object.Instantiate(mat);
                            targetMat.name = mat.name;
                            ObjectRegistry.RegisterReplacedObject(mat, targetMat);
                            clonedMaterials[mat] = targetMat;
                        }
                        mats[i] = targetMat;
                        rendererChanged = true;
                    }

                    foreach (var slot in targetMat.GetTexturePropertyNames())
                    {
                        var tex = targetMat.GetTexture(slot);
                        if (tex && replacements.TryGetValue(tex, out var next))
                            targetMat.SetTexture(slot, next);
                    }
                }
                if (rendererChanged)
                    renderer.sharedMaterials = mats;
            }
        }
    }
}
