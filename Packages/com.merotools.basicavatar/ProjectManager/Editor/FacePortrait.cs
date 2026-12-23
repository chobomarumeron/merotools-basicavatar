using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    internal static class FacePortrait
    {
        const int Size=160;

        static Vector3 FindFaceCenter(GameObject avatarRoot)
        {
            var desc=Gate.Avatar!=null?avatarRoot.GetComponent(Gate.Avatar):null;
            if(desc)
            {
                using(var so=new SerializedObject(desc))
                {
                    var vp=so.FindProperty("ViewPosition");
                    if(vp!=null && vp.propertyType==SerializedPropertyType.Vector3)
                    {
                        var local=vp.vector3Value;
                        if(local.sqrMagnitude>0.0001f)
                            return avatarRoot.transform.TransformPoint(local);
                    }
                }
            }
            var anim=avatarRoot.GetComponentInChildren<Animator>(true);
            if(anim && anim.isHuman)
            {
                var head=anim.GetBoneTransform(HumanBodyBones.Head);
                if(head)return head.position+avatarRoot.transform.up*0.07f;
            }
            var rends=avatarRoot.GetComponentsInChildren<Renderer>(true);
            if(rends.Length>0)
            {
                var b=rends[0].bounds;
                foreach(var r in rends)b.Encapsulate(r.bounds);
                return new Vector3(b.center.x,b.max.y-b.size.y*0.14f,b.center.z);
            }
            return avatarRoot.transform.position+Vector3.up*1.35f;
        }

        internal static string Capture(GameObject avatarRoot)
        {
            Gate.EditorReady();
            Gate.Need(avatarRoot && SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Null,
                "顔写真を撮影できません。描画可能なEditorが必要です。");

            bool wasActive=avatarRoot.activeSelf;
            GameObject camGo=null;
            GameObject lightGo=null;
            RenderTexture rt=null;
            Texture2D tex=null;
            var prevRt=RenderTexture.active;

            try
            {
                if(!wasActive)avatarRoot.SetActive(true);

                Vector3 faceCenter=FindFaceCenter(avatarRoot);
                Vector3 fwd=avatarRoot.transform.forward;
                Vector3 up=avatarRoot.transform.up;
                if(fwd.sqrMagnitude<0.0001f)fwd=Vector3.forward;
                if(up.sqrMagnitude<0.0001f)up=Vector3.up;
                fwd.Normalize();up.Normalize();

                // Estimate head scale from height (eye height ~1.35m -> distance ~0.50m)
                float eyeHeight=Mathf.Abs(Vector3.Dot(faceCenter-avatarRoot.transform.position,up));
                float dist=Mathf.Clamp(eyeHeight*0.36f,0.22f,0.85f);
                Vector3 aimPoint=faceCenter-up*(dist*0.05f);

                camGo=new GameObject("__MeroPM_PortraitCam"){hideFlags=HideFlags.HideAndDontSave};
                camGo.transform.position=aimPoint+fwd*dist;
                camGo.transform.LookAt(aimPoint,up);
                var cam=camGo.AddComponent<Camera>();
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=new Color(0.16f,0.14f,0.20f,1f);
                cam.fieldOfView=28f;
                cam.nearClipPlane=0.03f;
                cam.farClipPlane=Mathf.Max(5f,dist*8f);
                cam.allowHDR=false;
                cam.allowMSAA=true;

                // Ensure soft front lighting if scene has no active directional light
                var existingLight=avatarRoot.scene.GetRootGameObjects()
                    .SelectMany(g=>g.GetComponentsInChildren<Light>(false))
                    .FirstOrDefault(l=>l.enabled && l.type==LightType.Directional);
                if(!existingLight)
                {
                    lightGo=new GameObject("__MeroPM_PortraitLight"){hideFlags=HideFlags.HideAndDontSave};
                    lightGo.transform.rotation=Quaternion.LookRotation(-fwd-up*0.25f,up);
                    var l=lightGo.AddComponent<Light>();
                    l.type=LightType.Directional;
                    l.color=Color.white;
                    l.intensity=1.05f;
                }

                rt=RenderTexture.GetTemporary(Size,Size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
                cam.targetTexture=rt;
                cam.Render();

                RenderTexture.active=rt;
                tex=new Texture2D(Size,Size,TextureFormat.RGBA32,false);
                tex.ReadPixels(new Rect(0,0,Size,Size),0,0);
                tex.Apply();

                byte[] png=tex.EncodeToPNG();
                string key=Store.Id();
                string file=Store.Local("Thumbs/"+key+".png");
                Store.EnsureParent(file);
                using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    f.Write(png,0,png.Length);
                return key;
            }
            finally
            {
                RenderTexture.active=prevRt;
                if(rt)RenderTexture.ReleaseTemporary(rt);
                if(tex)UnityEngine.Object.DestroyImmediate(tex);
                if(camGo)UnityEngine.Object.DestroyImmediate(camGo);
                if(lightGo)UnityEngine.Object.DestroyImmediate(lightGo);
                if(avatarRoot && avatarRoot.activeSelf!=wasActive)avatarRoot.SetActive(wasActive);
            }
        }

        internal static bool CaptureForActiveScene(Registry registry,out string label)
        {
            label="";
            if(registry==null || Gate.Avatar==null)return false;
            var active=SceneManager.GetActiveScene();
            if(!active.IsValid() || !active.isLoaded || string.IsNullOrEmpty(active.path))return false;
            string guid=AssetDatabase.AssetPathToGUID(active.path);
            var entry=registry.entries.FirstOrDefault(e=>e.sceneGuid==guid);
            if(entry==null)return false;
            var avatars=active.GetRootGameObjects().Where(g=>g.GetComponent(Gate.Avatar)!=null).ToArray();
            if(avatars.Length!=1)return false;
            string key=Capture(avatars[0]);
            var next=entry.Copy();
            next.thumbnailKey=key;
            registry.Put(next);
            label=next.label;
            return true;
        }
    }
}
