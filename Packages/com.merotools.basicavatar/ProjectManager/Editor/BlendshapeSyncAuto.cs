using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal sealed class BlendshapeSyncCandidate
    {
        internal SkinnedMeshRenderer outfitRenderer;
        internal List<string> newMatches=new List<string>();
        internal int alreadyBoundCount;
        internal bool selected=true;
    }

    internal static class BlendshapeSyncAuto
    {
        const string SyncTypeName="nadena.dev.modular_avatar.core.ModularAvatarBlendshapeSync";

        static bool IsFacialOrViseme(string name)
        {
            if(string.IsNullOrEmpty(name))return true;
            string low=name.ToLowerInvariant();
            return low.StartsWith("vrc.v_",StringComparison.Ordinal) ||
                   low.StartsWith("vrc.blink",StringComparison.Ordinal) ||
                   low.StartsWith("vrc.lowerlid",StringComparison.Ordinal);
        }

        internal static bool IsInstalled() => BasicAvatarCore.FindType(SyncTypeName)!=null;

        internal static SkinnedMeshRenderer FindDefaultBody(GameObject avatarRoot)
        {
            if(!avatarRoot)return null;
            var smrs=avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s=>s && s.sharedMesh && s.sharedMesh.blendShapeCount>0).ToArray();
            if(smrs.Length==0)return null;

            var exact=smrs.FirstOrDefault(s=>string.Equals(s.name,"Body",StringComparison.OrdinalIgnoreCase));
            if(exact)return exact;
            var contains=smrs.FirstOrDefault(s=>s.name.IndexOf("Body",StringComparison.OrdinalIgnoreCase)>=0);
            if(contains)return contains;
            return smrs.OrderByDescending(s=>s.sharedMesh.blendShapeCount).First();
        }

        static HashSet<string> GetBlendshapeNames(SkinnedMeshRenderer smr,bool excludeViseme)
        {
            var set=new HashSet<string>(StringComparer.Ordinal);
            if(!smr || !smr.sharedMesh)return set;
            var mesh=smr.sharedMesh;
            for(int i=0;i<mesh.blendShapeCount;i++)
            {
                string n=mesh.GetBlendShapeName(i);
                if(excludeViseme && IsFacialOrViseme(n))continue;
                set.Add(n);
            }
            return set;
        }

        static HashSet<string> GetExistingSyncedNames(Component syncComp)
        {
            var set=new HashSet<string>(StringComparer.Ordinal);
            if(!syncComp)return set;
            using(var so=new SerializedObject(syncComp))
            {
                var list=so.FindProperty("Bindings");
                if(list==null || !list.isArray)return set;
                for(int i=0;i<list.arraySize;i++)
                {
                    var el=list.GetArrayElementAtIndex(i);
                    string local=el.FindPropertyRelative("LocalBlendshape")?.stringValue;
                    string src=el.FindPropertyRelative("Blendshape")?.stringValue;
                    if(!string.IsNullOrEmpty(local))set.Add(local);
                    else if(!string.IsNullOrEmpty(src))set.Add(src);
                }
            }
            return set;
        }

        internal static List<BlendshapeSyncCandidate> Scan(GameObject avatarRoot,SkinnedMeshRenderer bodyRenderer)
        {
            var list=new List<BlendshapeSyncCandidate>();
            if(!avatarRoot || !bodyRenderer || !bodyRenderer.sharedMesh)return list;
            var bodyShapes=GetBlendshapeNames(bodyRenderer,true);
            if(bodyShapes.Count==0)return list;

            var syncType=BasicAvatarCore.FindType(SyncTypeName);
            foreach(var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!smr || smr==bodyRenderer || !smr.sharedMesh || smr.sharedMesh.blendShapeCount==0)continue;
                var outfitShapes=GetBlendshapeNames(smr,true);
                var matched=outfitShapes.Where(bodyShapes.Contains).OrderBy(x=>x,StringComparer.Ordinal).ToList();
                if(matched.Count==0)continue;

                var existingComp=syncType!=null?smr.GetComponent(syncType):null;
                var bound=GetExistingSyncedNames(existingComp);
                var toAdd=matched.Where(m=>!bound.Contains(m)).ToList();
                int already=matched.Count-toAdd.Count;
                if(toAdd.Count==0 && already==0)continue;

                list.Add(new BlendshapeSyncCandidate
                {
                    outfitRenderer=smr,
                    newMatches=toAdd,
                    alreadyBoundCount=already,
                    selected=toAdd.Count>0
                });
            }
            return list;
        }

        internal static string Apply(GameObject avatarRoot,SkinnedMeshRenderer bodyRenderer,List<BlendshapeSyncCandidate> candidates)
        {
            var syncType=BasicAvatarCore.FindType(SyncTypeName);
            Gate.Need(syncType!=null,"Modular Avatar（MA Blendshape Sync）が見つかりません。");
            Gate.Need(avatarRoot && bodyRenderer,"アバターと素体（Body）メッシュを指定してください。");

            var chosen=candidates.Where(c=>c.selected && c.outfitRenderer && c.newMatches.Count>0).ToList();
            if(chosen.Count==0)return "新しく追加するシェイプキー同期はありませんでした。";

            string bodyRelPath=AnimationUtility.CalculateTransformPath(bodyRenderer.transform,avatarRoot.transform);
            int addedMeshCount=0,addedBindingCount=0;

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Auto MA Blendshape Sync");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var c in chosen)
                {
                    var go=c.outfitRenderer.gameObject;
                    var comp=go.GetComponent(syncType);
                    if(!comp)comp=Undo.AddComponent(go,syncType);
                    Undo.RecordObject(comp,"Add BlendshapeSync Bindings");

                    using(var so=new SerializedObject(comp))
                    {
                        so.Update();
                        var bindings=so.FindProperty("Bindings");
                        if(bindings==null || !bindings.isArray)continue;
                        foreach(var shapeName in c.newMatches)
                        {
                            int idx=bindings.arraySize;
                            bindings.InsertArrayElementAtIndex(idx);
                            var el=bindings.GetArrayElementAtIndex(idx);
                            var refPath=el.FindPropertyRelative("ReferenceMesh.referencePath");
                            if(refPath!=null)refPath.stringValue=bodyRelPath;
                            var bsProp=el.FindPropertyRelative("Blendshape");
                            if(bsProp!=null)bsProp.stringValue=shapeName;
                            var localProp=el.FindPropertyRelative("LocalBlendshape");
                            if(localProp!=null)localProp.stringValue=shapeName;
                            var validProp=el.FindPropertyRelative("RemapCurveIsValid");
                            if(validProp!=null)validProp.boolValue=false;
                            addedBindingCount++;
                        }
                        so.ApplyModifiedProperties();
                    }
                    if(PrefabUtility.IsPartOfPrefabInstance(comp))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
                    EditorUtility.SetDirty(comp);
                    addedMeshCount++;
                }
            }
            finally { Undo.CollapseUndoOperations(group); }

            if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            return $"衣装 {addedMeshCount} メッシュに MA Blendshape Sync（計 {addedBindingCount} シェイプ）を追加しました（Ctrl+Zで戻せます）。";
        }
    }
}
