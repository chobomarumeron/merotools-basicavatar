using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal sealed class RenderQueuePlanItem
    {
        internal Renderer renderer;
        internal int slotIndex;
        internal Material material;
        internal string roleLabel;
        internal int currentQueue;
        internal int suggestedQueue;
        internal bool hasStencil;
        internal bool selected;
    }

    internal static class MaterialStudio
    {
        const string FolderPref="MeroTools.ProjectManager.MaterialFolder";

        static readonly string[] LightingFloatProps={
            "_LightMinLimit","_LightMaxLimit","_AsUnlit","_MonochromeLighting",
            "_VertexLightStrength","_ShadowStrength","_ShadowEnvStrength"
        };

        static readonly string[] FaceEyeWords={"face","eye","eyelash","eyebrow","brow","cheek","lip","顔","目","瞳","まつげ","眉","頬","唇"};
        static readonly string[] HairWords={"hair","bang","ahoge","髪","前髪"};
        static readonly string[] SkinBodyWords={"body","skin","素体","肌","体"};
        static readonly string[] GlassTransWords={"glass","lens","effect","aura","wing","veil","lace","眼鏡","メガネ","透過","半透明"};

        internal static string CustomFolder
        {
            get => EditorPrefs.GetString(FolderPref,"");
            set => EditorPrefs.SetString(FolderPref,value??"");
        }

        internal static string ResolveMaterialFolder(GameObject avatarRoot)
        {
            string custom=CustomFolder;
            if(!string.IsNullOrEmpty(custom) && custom.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase))
                return custom.TrimEnd('/');

            string scenePath=avatarRoot && avatarRoot.scene.IsValid()?avatarRoot.scene.path:"";
            if(!string.IsNullOrEmpty(scenePath) && scenePath.StartsWith(Store.Scenes+"/",StringComparison.OrdinalIgnoreCase))
            {
                string dir=Path.GetDirectoryName(scenePath)?.Replace('\\','/');
                if(!string.IsNullOrEmpty(dir))return dir+"/Materials";
            }
            string safe=PackageExport.SafeName(avatarRoot?avatarRoot.name:"Avatar");
            return Store.Scenes+"/Materials/"+safe;
        }

        static void EnsureAssetFolder(string assetFolder)
        {
            string norm=assetFolder.Replace('\\','/').TrimEnd('/');
            if(AssetDatabase.IsValidFolder(norm))return;
            var parts=norm.Split('/');
            string cur=parts[0];
            for(int i=1;i<parts.Length;i++)
            {
                string next=cur+"/"+parts[i];
                if(!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(cur,parts[i]);
                cur=next;
            }
        }

        static bool ContainsAny(string text,string[] words)=>
            !string.IsNullOrEmpty(text) && words.Any(w=>text.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0);

        static bool IsLilToon(Material m)=>
            m && m.shader && m.shader.name.IndexOf("lilToon",StringComparison.OrdinalIgnoreCase)>=0;

        static bool IsTransparentOrSpecial(Material m)
        {
            if(!m || !m.shader)return false;
            string sn=m.shader.name;
            if(sn.IndexOf("Transparent",StringComparison.OrdinalIgnoreCase)>=0 ||
               sn.IndexOf("Refraction",StringComparison.OrdinalIgnoreCase)>=0 ||
               sn.IndexOf("Gem",StringComparison.OrdinalIgnoreCase)>=0 ||
               sn.IndexOf("Fur",StringComparison.OrdinalIgnoreCase)>=0)return true;
            return m.renderQueue>=2900;
        }

        static bool HasEmission(Material m)=>
            m && m.HasProperty("_UseEmission") && m.GetFloat("_UseEmission")>0.5f;

        static Material CloneMaterialIntoFolder(Material src,string folder,Dictionary<Material,Material> cache)
        {
            if(!src)return null;
            if(cache.TryGetValue(src,out var existing))return existing;

            EnsureAssetFolder(folder);
            string srcPath=AssetDatabase.GetAssetPath(src);
            string baseName=PackageExport.SafeName(src.name);
            string dest=AssetDatabase.GenerateUniqueAssetPath(folder+"/"+baseName+".mat");
            Material cloned=null;

            // Only use CopyAsset for standalone main .mat assets; embedded sub-assets (e.g. inside .fbx/.glb/.asset)
            // share the container path/GUID and MUST be instantiated individually via new Material(src).
            bool isStandaloneMat=!string.IsNullOrEmpty(srcPath)
                && srcPath.EndsWith(".mat",StringComparison.OrdinalIgnoreCase)
                && AssetDatabase.IsMainAsset(src);

            if(isStandaloneMat && AssetDatabase.CopyAsset(srcPath,dest))
                cloned=AssetDatabase.LoadAssetAtPath<Material>(dest);

            if(!cloned)
            {
                cloned=new Material(src){name=Path.GetFileNameWithoutExtension(dest)};
                AssetDatabase.CreateAsset(cloned,dest);
            }
            cache[src]=cloned;
            return cloned;
        }

        internal static Material FindPrimaryMaterial(GameObject obj)
        {
            if(!obj)return null;
            var r=obj.GetComponent<Renderer>() ?? obj.GetComponentInChildren<Renderer>(true);
            if(!r)return null;
            return r.sharedMaterials.FirstOrDefault(m=>IsLilToon(m)) ?? r.sharedMaterials.FirstOrDefault(m=>m);
        }

        static bool IsExcludedByRoots(Transform tr,IList<GameObject> excludedRoots)
        {
            if(!tr || excludedRoots==null || excludedRoots.Count==0)return false;
            foreach(var ex in excludedRoots)
            {
                if(!ex)continue;
                if(tr==ex.transform || tr.IsChildOf(ex.transform))return true;
            }
            return false;
        }

        internal static string SyncLightingFromReference(GameObject avatarRoot,GameObject referenceObj,bool skipFaceEye,bool skipSpecial,IList<GameObject> excludedRoots=null)
        {
            Gate.Need(avatarRoot && referenceObj,"対象アバターと基準オブジェクトを指定してください。");
            var refMat=FindPrimaryMaterial(referenceObj);
            Gate.Need(refMat && IsLilToon(refMat),"基準オブジェクトに lilToon マテリアルが見つかりません。");

            string folder=ResolveMaterialFolder(avatarRoot);
            var renderers=avatarRoot.GetComponentsInChildren<Renderer>(true)
                .Where(r=>(r is SkinnedMeshRenderer || r is MeshRenderer) && !IsExcludedByRoots(r.transform,excludedRoots)).ToArray();
            var snap=SetupUndo.CaptureMaterials(avatarRoot,"明るさ・ライティングを統一",renderers);

            var cache=new Dictionary<Material,Material>();
            int changedMats=0;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Sync Lighting");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var r in renderers)
                {
                    var mats=r.sharedMaterials;
                    bool rendererChanged=false;
                    for(int i=0;i<mats.Length;i++)
                    {
                        var m=mats[i];
                        if(!IsLilToon(m) || m==refMat)continue;
                        if(skipFaceEye && (ContainsAny(r.name,FaceEyeWords) || ContainsAny(m.name,FaceEyeWords)))continue;
                        if(skipSpecial && (IsTransparentOrSpecial(m) || HasEmission(m)))continue;

                        var cloned=CloneMaterialIntoFolder(m,folder,cache);
                        if(!cloned)continue;
                        Undo.RecordObject(cloned,"Sync Lighting");
                        foreach(var prop in LightingFloatProps)
                        {
                            if(refMat.HasProperty(prop) && cloned.HasProperty(prop))
                                cloned.SetFloat(prop,refMat.GetFloat(prop));
                        }
                        EditorUtility.SetDirty(cloned);
                        if(mats[i]!=cloned){ mats[i]=cloned; rendererChanged=true; }
                        changedMats++;
                    }
                    if(rendererChanged)
                    {
                        Undo.RecordObject(r,"Assign Cloned Materials");
                        r.sharedMaterials=mats;
                        EditorUtility.SetDirty(r);
                    }
                }
            }
            finally { Undo.CollapseUndoOperations(group); }

            AssetDatabase.SaveAssets();
            if(changedMats>0)
            {
                SetupUndo.Push(avatarRoot,snap);
                if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            }
            return $"明るさ・ライティングを統一しました（対象 {changedMats} 枠 / 保存先: {folder}）。";
        }

        static void EnableLilToonOutlineShader(Material mat)
        {
            if(!mat || !mat.shader)return;
            if(mat.HasProperty("_OutlineWidth"))return;
            string name=mat.shader.name;
            string target=null;
            if(name=="lilToon")target="Hidden/lilToonOutline";
            else if(name=="Hidden/lilToonCutout")target="Hidden/lilToonCutoutOutline";
            else if(name=="Hidden/lilToonTransparent")target="Hidden/lilToonTransparentOutline";
            if(target!=null)
            {
                var sh=Shader.Find(target);
                if(sh)mat.shader=sh;
            }
        }

        internal static string ApplyOutline(GameObject avatarRoot,float width,Color tint,bool useMainTex,bool skipFaceEye,bool skipTransparent,IList<GameObject> excludedRoots=null)
        {
            Gate.Need(avatarRoot,"対象アバターを選択してください。");
            string folder=ResolveMaterialFolder(avatarRoot);
            var renderers=avatarRoot.GetComponentsInChildren<Renderer>(true)
                .Where(r=>(r is SkinnedMeshRenderer || r is MeshRenderer) && !IsExcludedByRoots(r.transform,excludedRoots)).ToArray();
            var snap=SetupUndo.CaptureMaterials(avatarRoot,"輪郭線（アウトライン）を調整",renderers);

            var cache=new Dictionary<Material,Material>();
            int changedMats=0;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Apply Outline");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var r in renderers)
                {
                    var mats=r.sharedMaterials;
                    bool rendererChanged=false;
                    for(int i=0;i<mats.Length;i++)
                    {
                        var m=mats[i];
                        if(!IsLilToon(m))continue;
                        bool isFace=ContainsAny(r.name,FaceEyeWords) || ContainsAny(m.name,FaceEyeWords);
                        if(skipFaceEye && isFace)continue;
                        if(skipTransparent && IsTransparentOrSpecial(m))continue;

                        var cloned=CloneMaterialIntoFolder(m,folder,cache);
                        if(!cloned)continue;
                        Undo.RecordObject(cloned,"Apply Outline");
                        EnableLilToonOutlineShader(cloned);
                        if(cloned.HasProperty("_OutlineWidth"))
                        {
                            float w=isFace?width*0.5f:width;
                            cloned.SetFloat("_OutlineWidth",w);
                            if(cloned.HasProperty("_OutlineColor"))cloned.SetColor("_OutlineColor",tint);
                            if(useMainTex && cloned.HasProperty("_OutlineTex") && cloned.HasProperty("_MainTex"))
                                cloned.SetTexture("_OutlineTex",cloned.GetTexture("_MainTex"));
                            if(cloned.HasProperty("_OutlineFixWidth"))cloned.SetFloat("_OutlineFixWidth",0.5f);
                            EditorUtility.SetDirty(cloned);
                            if(mats[i]!=cloned){ mats[i]=cloned; rendererChanged=true; }
                            changedMats++;
                        }
                    }
                    if(rendererChanged)
                    {
                        Undo.RecordObject(r,"Assign Cloned Materials");
                        r.sharedMaterials=mats;
                        EditorUtility.SetDirty(r);
                    }
                }
            }
            finally { Undo.CollapseUndoOperations(group); }

            AssetDatabase.SaveAssets();
            if(changedMats>0)
            {
                SetupUndo.Push(avatarRoot,snap);
                if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            }
            return $"輪郭線を調整しました（対象 {changedMats} 枠 / 保存先: {folder}）。";
        }

        internal static List<RenderQueuePlanItem> AnalyzeRenderQueues(GameObject avatarRoot,IList<GameObject> excludedRoots=null)
        {
            var list=new List<RenderQueuePlanItem>();
            if(!avatarRoot)return list;

            foreach(var r in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                if(!(r is SkinnedMeshRenderer || r is MeshRenderer))continue;
                if(IsExcludedByRoots(r.transform,excludedRoots))continue;
                var mats=r.sharedMaterials;
                for(int i=0;i<mats.Length;i++)
                {
                    var m=mats[i];
                    if(!m || !m.shader)continue;
                    bool stencil=m.HasProperty("_StencilRef") && m.GetFloat("_StencilRef")>0.5f;
                    bool trans=IsTransparentOrSpecial(m) || ContainsAny(r.name,GlassTransWords) || ContainsAny(m.name,GlassTransWords);
                    bool cutout=m.shader.name.IndexOf("Cutout",StringComparison.OrdinalIgnoreCase)>=0;
                    bool faceEye=ContainsAny(r.name,FaceEyeWords) || ContainsAny(m.name,FaceEyeWords);
                    bool hair=ContainsAny(r.name,HairWords) || ContainsAny(m.name,HairWords);
                    bool body=ContainsAny(r.name,SkinBodyWords) || ContainsAny(m.name,SkinBodyWords);

                    string role;
                    int suggested;
                    if(stencil && faceEye)
                    {
                        role="眉・まつげ（前髪透過）";
                        suggested=2465;
                    }
                    else if(trans)
                    {
                        role="半透明・メガネ";
                        suggested=3000;
                    }
                    else if(faceEye && (cutout || m.name.IndexOf("eye",StringComparison.OrdinalIgnoreCase)>=0 || m.name.IndexOf("lash",StringComparison.OrdinalIgnoreCase)>=0))
                    {
                        role="瞳・まつげ";
                        suggested=2455;
                    }
                    else if(cutout)
                    {
                        role="切り抜き（Cutout）";
                        suggested=2450;
                    }
                    else if(hair)
                    {
                        role="髪";
                        suggested=2000;
                    }
                    else if(body)
                    {
                        role="体・肌";
                        suggested=2000;
                    }
                    else
                    {
                        role="衣装・小物";
                        suggested=2000;
                    }

                    int cur=m.renderQueue;
                    bool diff=cur!=suggested;
                    list.Add(new RenderQueuePlanItem
                    {
                        renderer=r,
                        slotIndex=i,
                        material=m,
                        roleLabel=role,
                        currentQueue=cur,
                        suggestedQueue=suggested,
                        hasStencil=stencil,
                        selected=diff
                    });
                }
            }
            return list;
        }

        internal static string ApplyRenderQueues(GameObject avatarRoot,List<RenderQueuePlanItem> items)
        {
            var chosen=items.Where(x=>x.selected && x.renderer && x.material && x.currentQueue!=x.suggestedQueue).ToList();
            if(chosen.Count==0)return "変更対象がありませんでした。";

            string folder=ResolveMaterialFolder(avatarRoot);
            var snap=SetupUndo.CaptureMaterials(avatarRoot,"描画順（レンダーキュー）を調整",chosen.Select(x=>x.renderer));
            var cache=new Dictionary<Material,Material>();
            int changed=0;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Apply RenderQueue");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var grp in chosen.GroupBy(x=>x.renderer))
                {
                    var r=grp.Key;
                    var mats=r.sharedMaterials;
                    bool rendererChanged=false;
                    foreach(var item in grp)
                    {
                        if(item.slotIndex<0 || item.slotIndex>=mats.Length)continue;
                        var cloned=CloneMaterialIntoFolder(item.material,folder,cache);
                        if(!cloned)continue;
                        Undo.RecordObject(cloned,"Set RenderQueue");
                        cloned.renderQueue=item.suggestedQueue;
                        EditorUtility.SetDirty(cloned);
                        if(mats[item.slotIndex]!=cloned){ mats[item.slotIndex]=cloned; rendererChanged=true; }
                        item.material=cloned;
                        item.currentQueue=item.suggestedQueue;
                        item.selected=false;
                        changed++;
                    }
                    if(rendererChanged)
                    {
                        Undo.RecordObject(r,"Assign Cloned Materials");
                        r.sharedMaterials=mats;
                        EditorUtility.SetDirty(r);
                    }
                }
            }
            finally { Undo.CollapseUndoOperations(group); }

            AssetDatabase.SaveAssets();
            if(changed>0)
            {
                SetupUndo.Push(avatarRoot,snap);
                if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            }
            return $"描画順を調整しました（{changed} 枠 / 保存先: {folder}）。";
        }

        /// <summary>
        /// Scans the tool's generated Materials folder and finds .mat assets not currently referenced
        /// by any Renderer in the loaded scene(s). Never touches materials outside the generated folder.
        /// </summary>
        internal static List<string> FindUnusedGeneratedMaterials(GameObject avatarRoot)
        {
            var unused=new List<string>();
            if(!avatarRoot)return unused;
            string folder=ResolveMaterialFolder(avatarRoot).Replace('\\','/').TrimEnd('/');
            if(!AssetDatabase.IsValidFolder(folder))return unused;

            var usedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int sceneCount=UnityEngine.SceneManagement.SceneManager.sceneCount;
            for(int s=0;s<sceneCount;s++)
            {
                var sc=UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if(!sc.IsValid() || !sc.isLoaded)continue;
                foreach(var root in sc.GetRootGameObjects())
                {
                    foreach(var r in root.GetComponentsInChildren<Renderer>(true))
                    {
                        foreach(var m in r.sharedMaterials)
                        {
                            if(!m)continue;
                            string p=AssetDatabase.GetAssetPath(m);
                            if(!string.IsNullOrEmpty(p))usedPaths.Add(p.Replace('\\','/'));
                        }
                    }
                }
            }

            string[] guids=AssetDatabase.FindAssets("t:Material",new[]{folder});
            foreach(var g in guids)
            {
                string path=AssetDatabase.GUIDToAssetPath(g)?.Replace('\\','/');
                if(string.IsNullOrEmpty(path))continue;
                if(!path.EndsWith(".mat",StringComparison.OrdinalIgnoreCase))continue;
                if(!usedPaths.Contains(path))unused.Add(path);
            }
            return unused;
        }

        internal static string DeleteUnusedGeneratedMaterials(GameObject avatarRoot)
        {
            var unused=FindUnusedGeneratedMaterials(avatarRoot);
            if(unused.Count==0)return "このツールが作成した未使用マテリアルはありませんでした。";

            int deleted=0;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach(var path in unused)
                {
                    if(AssetDatabase.DeleteAsset(path))deleted++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.Refresh();
            }
            return $"このツールで作成した未使用マテリアル {deleted} 件を一括削除しました（使用中のマテリアルは保持しています）。";
        }

        static Texture2D EnsureRainbowTexture(string folder)
        {
            EnsureAssetFolder(folder);
            string assetPath=folder.TrimEnd('/')+"/MeroPM_RainbowGrad.png";
            var existing=AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if(existing)return existing;

            const int w=256, h=16;
            var tex=new Texture2D(w,h,TextureFormat.RGBA32,false);
            try
            {
                var cols=new Color[w*h];
                for(int x=0;x<w;x++)
                {
                    Color c=Color.HSVToRGB((float)x/w,1f,1f);
                    for(int y=0;y<h;y++)cols[y*w+x]=c;
                }
                tex.SetPixels(cols);
                tex.Apply();
                File.WriteAllBytes(Store.Asset(assetPath),tex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
            AssetDatabase.ImportAsset(assetPath,ImportAssetOptions.ForceSynchronousImport);
            if(AssetImporter.GetAtPath(assetPath) is TextureImporter ti)
            {
                ti.wrapMode=TextureWrapMode.Repeat;
                ti.filterMode=FilterMode.Bilinear;
                ti.sRGBTexture=true;
                ti.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        internal static string ApplyRainbowEmission(GameObject avatarRoot,GameObject targetObj)
        {
            Gate.Need(avatarRoot!=null,"アバターを選択してください。");
            Gate.Need(targetObj!=null,"Hierarchyで対象オブジェクトを選択してください。");
            var renderers=targetObj.GetComponentsInChildren<Renderer>(true)
                .Where(r=>r is SkinnedMeshRenderer || r is MeshRenderer).ToArray();
            Gate.Need(renderers.Length>0,"選択中のオブジェクト配下にメッシュが見つかりません。");

            string folder=ResolveMaterialFolder(avatarRoot);
            var rainbowTex=EnsureRainbowTexture(folder);
            Gate.Need(rainbowTex!=null,"虹テクスチャの生成に失敗しました。");

            var snap=SetupUndo.CaptureMaterials(avatarRoot,"超激熱 ("+targetObj.name+")",renderers);

            var cloneMap=new Dictionary<Material,Material>();
            int changedSlots=0;
            foreach(var r in renderers)
            {
                if(!r)continue;
                var mats=r.sharedMaterials;
                bool dirty=false;
                for(int i=0;i<mats.Length;i++)
                {
                    var m=mats[i];
                    if(!IsLilToon(m))continue;
                    bool isNew=!cloneMap.ContainsKey(m);
                    var cloned=CloneMaterialIntoFolder(m,folder,cloneMap);
                    if(!cloned)continue;
                    if(isNew)
                    {
                        if(cloned.HasProperty("_UseEmission"))cloned.SetFloat("_UseEmission",1f);
                        if(cloned.HasProperty("_EmissionMap"))
                        {
                            cloned.SetTexture("_EmissionMap",rainbowTex);
                            cloned.SetTextureScale("_EmissionMap",new Vector2(1.5f,1.5f));
                        }
                        if(cloned.HasProperty("_EmissionColor"))cloned.SetColor("_EmissionColor",new Color(1.8f,1.8f,1.8f,1f));
                        if(cloned.HasProperty("_EmissionBlend"))cloned.SetFloat("_EmissionBlend",0.92f);
                        if(cloned.HasProperty("_EmissionBlendMode"))cloned.SetFloat("_EmissionBlendMode",0f);
                        if(cloned.HasProperty("_EmissionMainStrength"))cloned.SetFloat("_EmissionMainStrength",0f);
                        if(cloned.HasProperty("_EmissionUseGrad"))cloned.SetFloat("_EmissionUseGrad",0f);
                        if(cloned.HasProperty("_EmissionMap_ScrollRotate"))cloned.SetVector("_EmissionMap_ScrollRotate",new Vector4(0.85f,0.2f,0f,0f));
                        EditorUtility.SetDirty(cloned);
                    }
                    mats[i]=cloned;
                    dirty=true;
                    changedSlots++;
                }
                if(dirty)
                {
                    Undo.RecordObject(r,"MeroTools Rainbow Emission");
                    r.sharedMaterials=mats;
                    EditorUtility.SetDirty(r);
                }
            }
            AssetDatabase.SaveAssets();
            if(changedSlots>0)
            {
                SetupUndo.Push(avatarRoot,snap);
                if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            }
            return changedSlots>0
                ? $"超激熱化しました！（{targetObj.name} / {changedSlots} 枠）"
                : "選択中のオブジェクト配下に lilToon マテリアルが見つかりませんでした。";
        }
    }
}
