using System;
using UnityEditor;
using UnityEngine;

namespace MeroTools.TextureBudget
{
    internal sealed class SdkBuildTextureRecord : VRC.SDKBase.Editor.BuildPipeline.IVRCSDKPreprocessAvatarCallback
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, string> tracked =
            new System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, string>();
        public int callbackOrder => int.MaxValue;

        private static string Key(GameObject root)
        {
            var pipeline = root.GetComponent<VRC.Core.PipelineManager>();
            return pipeline && !string.IsNullOrEmpty(pipeline.blueprintId)
                ? $"Mero.TextureBudget.{EditorUserBuildSettings.activeBuildTarget}.{pipeline.blueprintId}"
                : null;
        }

        internal static void Track(GameObject root)
        {
            string key = Key(root);
            if (key != null && !tracked.TryGetValue(root, out _))
                tracked.Add(root, key);
        }

        public bool OnPreprocessAvatar(GameObject root)
        {
            if (tracked.TryGetValue(root, out string key))
            {
                tracked.Remove(root);
                try
                {
                    double mb = ProcessedTextureMeasurement.SDKTextureMegabytes(root);
                    SessionState.SetString(key, $"{mb:0.00} MB ({DateTime.Now:MM/dd HH:mm})");
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[Texture Budget] SDK 計測: " + exception.Message);
                }
            }
            return true;
        }

        internal static string Last(GameObject root)
        {
            string key = Key(root);
            return key == null ? "" : SessionState.GetString(key, "");
        }
    }
}
