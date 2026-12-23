using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(MeroTools.MeshDeleter.MeshDeleterPlugin))]

namespace MeroTools.MeshDeleter
{
    internal sealed class MeshDeleterPlugin : Plugin<MeshDeleterPlugin>
    {
        public override string DisplayName => "MeroTools Mesh Deleter";

        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming)
                .Run(MeshDeleterPass.Instance)
                .PreviewingWith(MeshDeleterPreviewFilter.Instance);
        }

        private sealed class MeshDeleterPass : Pass<MeshDeleterPass>
        {
            public override string DisplayName => "Delete selected mesh parts";
            protected override void Execute(BuildContext context) => ApplyMeshDeletion(context);
        }

        private static void ApplyMeshDeletion(BuildContext context)
        {
            var root = context.AvatarRootObject;
            var components = root.GetComponentsInChildren<MeroMeshDeleter>(true);
            foreach (var comp in components)
            {
                if (!comp) continue;
                try
                {
                    if (comp.enabled && comp.DeletedCount > 0)
                    {
                        var srcMesh = MeshDeleterCore.GetSourceMesh(comp.gameObject);
                        if (!MeshDeleterCore.ValidateTopology(comp, srcMesh, out string reason))
                        {
                            Debug.LogWarning($"[MeroTools MeshDeleter] {comp.gameObject.name}: {reason}", comp.gameObject);
                        }
                        else
                        {
                            ApplyToGameObject(comp.gameObject, comp.DeletedTriangles, compactVertices: true);
                        }
                    }
                }
                finally
                {
                    Object.DestroyImmediate(comp);
                }
            }
        }

        private static void ApplyToGameObject(GameObject go, List<int> deletedTriangles, bool compactVertices)
        {
            var smr = go.GetComponent<SkinnedMeshRenderer>();
            if (smr && smr.sharedMesh)
            {
                var orig = smr.sharedMesh;
                var filtered = MeshDeleterCore.BuildFilteredMesh(orig, deletedTriangles, compactVertices);
                if (filtered)
                {
                    ObjectRegistry.RegisterReplacedObject(orig, filtered);
                    smr.sharedMesh = filtered;
                }
                return;
            }

            var mf = go.GetComponent<MeshFilter>();
            if (mf && mf.sharedMesh)
            {
                var orig = mf.sharedMesh;
                var filtered = MeshDeleterCore.BuildFilteredMesh(orig, deletedTriangles, compactVertices);
                if (filtered)
                {
                    ObjectRegistry.RegisterReplacedObject(orig, filtered);
                    mf.sharedMesh = filtered;
                }
            }
        }
    }

    internal sealed class MeshDeleterPreviewFilter : IRenderFilter
    {
        public static readonly MeshDeleterPreviewFilter Instance = new MeshDeleterPreviewFilter();

        private readonly TogglablePreviewNode _toggleNode =
            TogglablePreviewNode.Create(() => "MeroTools Mesh Deleter", "com.merotools.mesh-deleter");

        public IEnumerable<TogglablePreviewNode> GetPreviewControlNodes() => new[] { _toggleNode };
        public bool IsEnabled(ComputeContext context) => context.Observe(_toggleNode.IsEnabled);

        public ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var components = context.GetComponentsByType<MeroMeshDeleter>();
            var groups = ImmutableList.CreateBuilder<RenderGroup>();

            foreach (var comp in components)
            {
                if (!comp) continue;
                var renderer = MeshDeleterCore.GetRenderer(comp.gameObject);
                if (!renderer) continue;
                groups.Add(RenderGroup.For(renderer).WithData(comp, (a, b) => a == b));
            }

            return groups.ToImmutable();
        }

        public Task<IRenderFilterNode> Instantiate(
            RenderGroup group,
            IEnumerable<(Renderer, Renderer)> proxyPairs,
            ComputeContext context)
        {
            var pair = proxyPairs.FirstOrDefault();
            var deleter = group.GetData<MeroMeshDeleter>();
            // W-04: Never return null from Instantiate (NDMF 1.15.1 NodeController requires a valid node).
            if (!deleter || !pair.Item1 || !pair.Item2)
                return Task.FromResult<IRenderFilterNode>(MeshDeleterPreviewNode.Empty);

            bool active = context.Observe(deleter, d => d && d.enabled && d.PreviewInScene);
            int[] deletedSnapshot = context.Observe(
                deleter,
                d => d && d.DeletedTriangles != null ? d.DeletedTriangles.ToArray() : Array.Empty<int>(),
                (a, b) => a.SequenceEqual(b)
            );
            string hashSnapshot = context.Observe(deleter, d => d ? d.TopologyHash : "");

            Mesh generated = null;
            if (active && deletedSnapshot.Length > 0)
            {
                var srcMesh = GetMesh(pair.Item2) ?? GetMesh(pair.Item1);
                if (srcMesh && MeshDeleterCore.ValidateTopology(deleter, srcMesh, out _))
                {
                    try
                    {
                        generated = MeshDeleterCore.BuildFilteredMesh(srcMesh, deletedSnapshot, compactVertices: false);
                        if (generated)
                            SetMesh(pair.Item2, generated);
                    }
                    catch
                    {
                        if (generated) Object.DestroyImmediate(generated);
                        throw;
                    }
                }
            }

            return Task.FromResult<IRenderFilterNode>(
                generated ? new MeshDeleterPreviewNode(generated) : MeshDeleterPreviewNode.Empty
            );
        }

        private static Mesh GetMesh(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr) return smr.sharedMesh;
            if (r && r.TryGetComponent<MeshFilter>(out var mf)) return mf.sharedMesh;
            return null;
        }

        private static void SetMesh(Renderer r, Mesh mesh)
        {
            if (r is SkinnedMeshRenderer smr) smr.sharedMesh = mesh;
            else if (r && r.TryGetComponent<MeshFilter>(out var mf)) mf.sharedMesh = mesh;
        }
    }

    internal sealed class MeshDeleterPreviewNode : IRenderFilterNode
    {
        public static readonly MeshDeleterPreviewNode Empty = new MeshDeleterPreviewNode(null, isSharedEmpty: true);

        private Mesh _generatedMesh;
        private readonly bool _isSharedEmpty;
        private bool _disposed;

        public RenderAspects WhatChanged => _generatedMesh ? RenderAspects.Mesh : 0;

        public MeshDeleterPreviewNode(Mesh generatedMesh, bool isSharedEmpty = false)
        {
            _generatedMesh = generatedMesh;
            _isSharedEmpty = isSharedEmpty;
        }

        public void OnFrame(Renderer original, Renderer proxy)
        {
            if (_disposed || !_generatedMesh || !proxy) return;
            if (proxy is SkinnedMeshRenderer smr)
                smr.sharedMesh = _generatedMesh;
            else if (proxy.TryGetComponent<MeshFilter>(out var mf))
                mf.sharedMesh = _generatedMesh;
        }

        public void Dispose()
        {
            if (_isSharedEmpty || _disposed) return;
            _disposed = true;
            if (_generatedMesh)
            {
                Object.DestroyImmediate(_generatedMesh);
                _generatedMesh = null;
            }
        }
    }
}
