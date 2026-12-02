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
        internal bool IsNormalSlot(string slot) => category.Invoke(null, new object[] { slot }).ToString() == "Normal";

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
            foreach (var change in plan.Changes)
            {
                var format = Enum.Parse(formatType, change.Key.OutputFormat.ToString());
                pinned.Add(Activator.CreateInstance(frozen, change.Key.Guid, change.Value, format, false));
            }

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
    }
}
