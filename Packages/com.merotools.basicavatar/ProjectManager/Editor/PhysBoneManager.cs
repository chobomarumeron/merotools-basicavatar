using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal enum PbUsageKind
    {
        ActiveInUse,
        ProtectedByAnimation,
        UnusedHidden,
        NoMeshGimmick
    }

    internal sealed class PhysBoneInfo
    {
        internal Behaviour component;
        internal Transform rootBone;
        internal string displayName;
        internal bool isEnabled;
        internal bool isSwitchGroup;
        internal PbUsageKind usage;
        internal readonly List<Renderer> visibleMeshes=new List<Renderer>();
        internal readonly List<Renderer> animatedHiddenMeshes=new List<Renderer>();
        internal readonly List<Renderer> unusedHiddenMeshes=new List<Renderer>();
        internal bool IsSharedAcrossVisible => visibleMeshes.Count>1;
    }

    internal static class PhysBoneManager
    {
        const string PbTypeName="VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        const string MaToggleTypeName="nadena.dev.modular_avatar.core.ModularAvatarObjectToggle";

        static HashSet<Transform> CollectPbBones(Component pb,out Transform rootBone)
        {
            rootBone=pb.transform;
            var ignores=new HashSet<Transform>();
            using(var so=new SerializedObject(pb))
            {
                var rt=so.FindProperty("rootTransform")?.objectReferenceValue as Transform;
                if(rt)rootBone=rt;
                var ig=so.FindProperty("ignoreTransforms");
                if(ig!=null && ig.isArray)
                {
                    for(int i=0;i<ig.arraySize;i++)
                    {
                        var t=ig.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                        if(t)ignores.Add(t);
                    }
                }
            }
            var bones=new HashSet<Transform>();
            void Walk(Transform t)
            {
                if(!t || ignores.Contains(t))return;
                bones.Add(t);
                for(int i=0;i<t.childCount;i++)Walk(t.GetChild(i));
            }
            Walk(rootBone);
            return bones;
        }

        static HashSet<Transform> WeightedBones(Renderer renderer)
        {
            var set=new HashSet<Transform>();
            if(renderer is SkinnedMeshRenderer smr)
            {
                var bones=smr.bones;
                var mesh=smr.sharedMesh;
                if(bones!=null && bones.Length>0)
                {
                    if(mesh)
                    {
                        var weights=mesh.boneWeights;
                        if(weights!=null && weights.Length>0)
                        {
                            var usedIdx=new HashSet<int>();
                            for(int i=0;i<weights.Length;i++)
                            {
                                var w=weights[i];
                                if(w.weight0>0.01f)usedIdx.Add(w.boneIndex0);
                                if(w.weight1>0.01f)usedIdx.Add(w.boneIndex1);
                                if(w.weight2>0.01f)usedIdx.Add(w.boneIndex2);
                                if(w.weight3>0.01f)usedIdx.Add(w.boneIndex3);
                            }
                            foreach(int idx in usedIdx)
                                if(idx>=0 && idx<bones.Length && bones[idx])set.Add(bones[idx]);
                            if(set.Count>0)return set;
                        }
                    }
                    foreach(var b in bones)if(b)set.Add(b);
                }
            }
            // Static MeshRenderer or fallback: check parent transform chain
            for(var t=renderer.transform;t;t=t.parent)set.Add(t);
            return set;
        }

        static HashSet<string> CollectAnimatedActivePaths(GameObject avatarRoot)
        {
            var animatedPaths=new HashSet<string>(StringComparer.Ordinal);
            var clips=new HashSet<AnimationClip>();

            // Scan all RuntimeAnimatorControllers referenced anywhere under avatarRoot (FX, MA MergeAnimator, VRCFury, etc.)
            foreach(var comp in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if(!comp)continue;
                using(var so=new SerializedObject(comp))
                {
                    var it=so.GetIterator();
                    while(it.Next(true))
                    {
                        if(it.propertyType!=SerializedPropertyType.ObjectReference)continue;
                        if(it.objectReferenceValue is RuntimeAnimatorController ctrl && ctrl)
                        {
                            foreach(var c in ctrl.animationClips)
                            {
                                if(c)clips.Add(c);
                            }
                        }
                        else if(it.objectReferenceValue is AnimationClip clip && clip)
                        {
                            clips.Add(clip);
                        }
                    }
                }
            }

            foreach(var clip in clips)
            {
                foreach(var b in AnimationUtility.GetCurveBindings(clip))
                {
                    if(b.propertyName!="m_IsActive" && b.propertyName!="m_Enabled")continue;
                    var curve=AnimationUtility.GetEditorCurve(clip,b);
                    // #12: Protect any target animated by m_IsActive/m_Enabled (including OFF-only keys).
                    if(curve==null || curve.keys.Length==0)continue;
                    animatedPaths.Add(b.path ?? "");
                }
            }

            // Also scan Modular Avatar ObjectToggle targets
            var toggleType=BasicAvatarCore.FindType(MaToggleTypeName);
            if(toggleType!=null)
            {
                foreach(var comp in avatarRoot.GetComponentsInChildren(toggleType,true))
                {
                    using(var so=new SerializedObject(comp))
                    {
                        var list=so.FindProperty("Objects");
                        if(list==null || !list.isArray)continue;
                        for(int i=0;i<list.arraySize;i++)
                        {
                            var el=list.GetArrayElementAtIndex(i);
                            var activeProp=el.FindPropertyRelative("Active");
                            var refPath=el.FindPropertyRelative("Object.referencePath")?.stringValue;
                            if((activeProp==null || activeProp.boolValue) && !string.IsNullOrEmpty(refPath))
                                animatedPaths.Add(refPath);
                        }
                    }
                }
            }

            return animatedPaths;
        }

        static bool IsActiveWithinAvatar(Transform avatarRoot,Transform target)
        {
            if(!target)return false;
            for(var t=target;t && t!=avatarRoot;t=t.parent)
            {
                if(!t.gameObject.activeSelf)return false;
            }
            return true;
        }

        static bool IsAnimatedOn(Transform root,Transform target,HashSet<string> animatedPaths)
        {
            if(!target)return false;
            if(target==root)return animatedPaths.Contains("");
            for(var t=target;t && t!=root;t=t.parent)
            {
                string rel=AnimationUtility.CalculateTransformPath(t,root);
                if(animatedPaths.Contains(rel))return true;
            }
            return false;
        }

        internal static List<PhysBoneInfo> Analyze(GameObject avatarRoot)
        {
            var result=new List<PhysBoneInfo>();
            if(!avatarRoot)return result;
            var pbType=BasicAvatarCore.FindType(PbTypeName);
            if(pbType==null)return result;

            var pbs=avatarRoot.GetComponentsInChildren(pbType,true).OfType<Behaviour>().ToArray();
            if(pbs.Length==0)return result;

            var animatedPaths=CollectAnimatedActivePaths(avatarRoot);
            var renderers=avatarRoot.GetComponentsInChildren<Renderer>(true)
                .Where(r=>r is SkinnedMeshRenderer || r is MeshRenderer).ToArray();
            var rendererBones=renderers.ToDictionary(r=>r,WeightedBones);

            var pbData=new List<(Behaviour pb,HashSet<Transform> bones,Transform rootBone)>(pbs.Length);
            var rootBoneCounts=new Dictionary<Transform,int>();
            foreach(var pb in pbs)
            {
                var bones=CollectPbBones(pb,out var rootBone);
                pbData.Add((pb,bones,rootBone));
                if(rootBone)
                {
                    rootBoneCounts.TryGetValue(rootBone,out int c);
                    rootBoneCounts[rootBone]=c+1;
                }
            }

            foreach(var (pb,bones,rootBone) in pbData)
            {
                bool isSwitch=rootBone && rootBoneCounts.TryGetValue(rootBone,out int rc) && rc>1;
                bool pbAnimated=IsAnimatedOn(avatarRoot.transform,pb.transform,animatedPaths);
                var info=new PhysBoneInfo
                {
                    component=pb,
                    rootBone=rootBone,
                    displayName=rootBone?rootBone.name:pb.gameObject.name,
                    isEnabled=pb.enabled,
                    isSwitchGroup=isSwitch
                };

                foreach(var r in renderers)
                {
                    if(!rendererBones[r].Overlaps(bones))continue;
                    // C-05: Evaluate visibility relative to avatarRoot (ignore hidden avatar root / ancestors).
                    bool visible=IsActiveWithinAvatar(avatarRoot.transform,r.transform) && r.enabled;
                    if(visible)info.visibleMeshes.Add(r);
                    else if(IsAnimatedOn(avatarRoot.transform,r.transform,animatedPaths))info.animatedHiddenMeshes.Add(r);
                    else info.unusedHiddenMeshes.Add(r);
                }

                if(pbAnimated || isSwitch)info.usage=PbUsageKind.ProtectedByAnimation;
                else if(info.visibleMeshes.Count>0)info.usage=PbUsageKind.ActiveInUse;
                else if(info.animatedHiddenMeshes.Count>0)info.usage=PbUsageKind.ProtectedByAnimation;
                else if(info.unusedHiddenMeshes.Count>0)info.usage=PbUsageKind.UnusedHidden;
                else info.usage=PbUsageKind.NoMeshGimmick;

                result.Add(info);
            }
            return result;
        }

        internal static List<PhysBoneInfo> FilterForSelection(List<PhysBoneInfo> all,GameObject selected)
        {
            if(!selected || all==null)return new List<PhysBoneInfo>();
            var selectedRenderers=new HashSet<Renderer>(selected.GetComponentsInChildren<Renderer>(true));
            if(selectedRenderers.Count==0)return new List<PhysBoneInfo>();
            return all.Where(info=>
                info.visibleMeshes.Any(selectedRenderers.Contains) ||
                info.animatedHiddenMeshes.Any(selectedRenderers.Contains) ||
                info.unusedHiddenMeshes.Any(selectedRenderers.Contains)).ToList();
        }

        internal static void SetEnabled(GameObject avatarRoot,IEnumerable<Behaviour> targets,bool enable,string label)
        {
            var list=targets.Where(b=>b && b.enabled!=enable).Distinct().ToList();
            if(list.Count==0)return;
            var snap=SetupUndo.CapturePhysBones(avatarRoot,label,list);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools PhysBone Toggle");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var pb in list)
                {
                    Undo.RecordObject(pb,"Toggle PhysBone");
                    pb.enabled=enable;
                    if(PrefabUtility.IsPartOfPrefabInstance(pb))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(pb);
                    EditorUtility.SetDirty(pb);
                }
            }
            finally { Undo.CollapseUndoOperations(group); }
            SetupUndo.Push(avatarRoot,snap);
            if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
        }

        internal static string AutoSyncHiddenPhysBones(GameObject avatarRoot,List<PhysBoneInfo> _)
        {
            if(!avatarRoot || EditorUtility.IsPersistent(avatarRoot) ||
               UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage()!=null)
                return "PrefabアセットやPrefab編集モード中は安全のため自動整理を実行しません。";

            // W-09: Always re-analyze immediately before modifying PhysBones (never rely on stale UI cache).
            var fresh=Analyze(avatarRoot);
            // Never auto-enable PhysBones that are intentionally OFF (e.g. breast size variants, tongue PB, user-disabled).
            var toDisable=fresh.Where(x=>x.usage==PbUsageKind.UnusedHidden && x.isEnabled).Select(x=>x.component).Distinct().ToList();
            if(toDisable.Count==0)return "停止できる未使用の揺れものはありませんでした（アニメ制御・切替用・手動OFFのPBは保護済み）。";

            var snap=SetupUndo.CapturePhysBones(avatarRoot,"揺れものの自動整理",toDisable);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Auto Sync PhysBones");
            int group=Undo.GetCurrentGroup();
            try
            {
                foreach(var pb in toDisable)
                {
                    Undo.RecordObject(pb,"Disable Unused PhysBone");
                    pb.enabled=false;
                    if(PrefabUtility.IsPartOfPrefabInstance(pb))PrefabUtility.RecordPrefabInstancePropertyModifications(pb);
                    EditorUtility.SetDirty(pb);
                }
            }
            finally { Undo.CollapseUndoOperations(group); }
            SetupUndo.Push(avatarRoot,snap);
            if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);
            return $"未使用の揺れものを停止しました（{toDisable.Count} 件／OFFのPBは自動ONしません）。";
        }
    }
}
