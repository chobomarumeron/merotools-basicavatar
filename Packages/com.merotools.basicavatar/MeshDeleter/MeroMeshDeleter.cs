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

        public List<int> DeletedTriangles => deletedTriangles;
        public int DeletedCount => deletedTriangles != null ? deletedTriangles.Count : 0;

        public bool PreviewInScene
        {
            get => previewInScene;
            set => previewInScene = value;
        }
    }
}
