using UnityEngine;
using VRC.SDKBase;

namespace MeroTools.TextureBudget
{
    [DisallowMultipleComponent]
    [AddComponentMenu("MeroTools/Texture Budget (LAC)")]
    public sealed class AvatarTextureBudget : MonoBehaviour, IEditorOnly
    {
        [SerializeField, Min(1)] private int targetMegabytes = 95;
        [SerializeField] private Texture2D[] protectedTextures = new Texture2D[0];

        public int TargetMegabytes => Mathf.Max(1, targetMegabytes);
        public Texture2D[] ProtectedTextures => protectedTextures;
    }
}
