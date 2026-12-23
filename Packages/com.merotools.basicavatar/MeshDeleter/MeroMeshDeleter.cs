using System.Collections.Generic;
using UnityEngine;
using VRC.SDKBase;

namespace MeroTools.MeshDeleter
{
    [DisallowMultipleComponent]
    [AddComponentMenu("MeroTools/Mesh Deleter (Non-Destructive)")]
    public sealed class MeroMeshDeleter : MonoBehaviour, IEditorOnly
    {
        [SerializeField] private List<int> deletedTriangles = new List<int>();
        [SerializeField] private bool previewInScene = true;
        [SerializeField] private Mesh sourceMesh;
        [SerializeField] private string topologyHash = "";
        [SerializeField] private int sourceVertexCount = -1;
        [SerializeField] private int sourceTriangleCount = -1;

        public List<int> DeletedTriangles => deletedTriangles;
        public int DeletedCount => deletedTriangles != null ? deletedTriangles.Count : 0;

        public bool PreviewInScene
        {
            get => previewInScene;
            set => previewInScene = value;
        }

        public Mesh SourceMesh
        {
            get => sourceMesh;
            set => sourceMesh = value;
        }

        public string TopologyHash
        {
            get => topologyHash;
            set => topologyHash = value ?? "";
        }

        public int SourceVertexCount
        {
            get => sourceVertexCount;
            set => sourceVertexCount = value;
        }

        public int SourceTriangleCount
        {
            get => sourceTriangleCount;
            set => sourceTriangleCount = value;
        }

        public bool HasTopologySignature => !string.IsNullOrEmpty(topologyHash);
    }
}
