using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal static class FaceDetach
    {
        const string FaceNs="Suzuryg.FaceEmo.Components.";
        const string LauncherType=SceneMap.LauncherType;
        const string RepoType=FaceNs+"Data.MenuRepositoryComponent";
        const string CheckpointType=FaceNs+"RestorationCheckpoint";
        const string MA="nadena.dev.modular_avatar.core.ModularAvatar";

        static readonly string[][] ExtraSlots={
            new[]{"AdditionalSkinnedMeshes","AdditionalSkinnedMeshPaths"},
            new[]{"AdditionalToggleObjects","AdditionalToggleObjectPaths"},
            new[]{"AdditionalTransformObjects","AdditionalTransformObjectPaths"},
            new[]{"ContactReceivers","ContactReceiverPaths"}
        };

        internal static GameObject FindFaceEmoHelper(Scene scene)
        {
            if(!scene.IsValid() || !scene.isLoaded)return null;
            foreach(var root in scene.GetRootGameObjects())
            {
                var c=root.GetComponentsInChildren<MonoBehaviour>(true)
                    .FirstOrDefault(x=>x && x.GetType().FullName==LauncherType);
                if(c)return c.gameObject;
            }
            return null;
        }

        internal static bool FindAppliedFaceEmoPrefab(GameObject avatar,out GameObject instanceRoot,out GameObject sourceAsset)
        {
            instanceRoot=null;sourceAsset=null;
            if(!avatar)return false;
            foreach(Transform child in avatar.transform)
            {
                var go=child.gameObject;
                if(!PrefabUtility.IsAnyPrefabInstanceRoot(go))continue;
                if(PrefabUtility.GetPrefabInstanceStatus(go)!=PrefabInstanceStatus.Connected)continue;
                var asset=PrefabUtility.GetCorrespondingObjectFromSource(go);
                if(!asset)continue;
                bool looksLikeFaceEmo=go.name=="FaceEmoPrefab" || asset.name=="FaceEmoPrefab";
                if(!looksLikeFaceEmo)
                {
                    var comps=go.GetComponents<Component>();
                    bool hasFx=comps.Any(c=>c && c.GetType().FullName==MA+"MergeAnimator");
                    bool hasEx=comps.Any(c=>c && c.GetType().FullName==MA+"MenuInstaller");
                    looksLikeFaceEmo=hasFx && hasEx && AssetDatabase.GetAssetPath(asset).IndexOf("FaceEmo",StringComparison.OrdinalIgnoreCase)>=0;
                }
                if(!looksLikeFaceEmo)continue;
                instanceRoot=go;
                sourceAsset=asset;
                return true;
            }
            return false;
        }

        internal static bool CanAttachFromSource(Scene activeScene,Registry registry,
            out GameObject avatarRoot,out GameObject prefabInstance,out GameObject sourcePrefab,out string sourceScenePath)
        {
            avatarRoot=null;prefabInstance=null;sourcePrefab=null;sourceScenePath=null;
            if(Gate.Avatar==null || !activeScene.IsValid() || !activeScene.isLoaded || string.IsNullOrEmpty(activeScene.path))return false;
            if(FindFaceEmoHelper(activeScene)!=null)return false;

            var avatars=activeScene.GetRootGameObjects()
                .Where(g=>g.GetComponent(Gate.Avatar)!=null).ToArray();
            if(avatars.Length!=1)return false;
            avatarRoot=avatars[0];

            if(!FindAppliedFaceEmoPrefab(avatarRoot,out prefabInstance,out sourcePrefab))return false;

            if(registry!=null)
            {
                string activeGuid=AssetDatabase.AssetPathToGUID(activeScene.path);
                var entry=registry.entries.FirstOrDefault(e=>e.sceneGuid==activeGuid);
                if(entry!=null && Store.IsGuid(entry.sourceSceneGuid) && entry.sourceSceneGuid!=activeGuid)
                {
                    string p=AssetDatabase.GUIDToAssetPath(entry.sourceSceneGuid);
                    if(!string.IsNullOrEmpty(p) && File.Exists(Store.Asset(p)))
                        sourceScenePath=p;
                }
            }
            return !string.IsNullOrEmpty(sourceScenePath);
        }

        static Transform FindByRelativePath(Transform root,string relPath)
        {
            if(string.IsNullOrEmpty(relPath))return root;
            Transform cur=root;
            foreach(var seg in relPath.Split('/'))
            {
                if(string.IsNullOrEmpty(seg))continue;
                Transform next=null;
                foreach(Transform child in cur)
                {
                    if(child.name==seg){next=child;break;}
                }
                if(!next)return null;
                cur=next;
            }
            return cur;
        }

        static Object MapObjectByPath(Object original,Transform fromRoot,Transform toRoot)
        {
            if(!original || !fromRoot || !toRoot)return null;
            Transform srcTr=original is GameObject go?go.transform:(original as Component)?.transform;
            if(!srcTr || !srcTr.IsChildOf(fromRoot))return null;
            string rel=AnimationUtility.CalculateTransformPath(srcTr,fromRoot);
            var dstTr=FindByRelativePath(toRoot,rel);
            if(!dstTr)return null;
            if(original is GameObject)return dstTr.gameObject;
            var comps=dstTr.GetComponents(original.GetType());
            return comps.Length>0?comps[0]:null;
        }

        static void ReconfigureHelper(GameObject helperRoot,Component oldMainAvatar,Component newAvatar,GameObject freshPrefab,string newName)
        {
            var launcher=helperRoot.GetComponents<MonoBehaviour>().FirstOrDefault(c=>c && c.GetType().FullName==LauncherType);
            var checkpoint=helperRoot.GetComponents<MonoBehaviour>().FirstOrDefault(c=>c && c.GetType().FullName==CheckpointType);
            Gate.Need(launcher,"複製元のFaceEmoLauncherComponentが見つかりません。");

            using(var l=new SerializedObject(launcher))
            {
                var idProp=l.FindProperty("InstanceId");
                if(idProp!=null)
                {
                    int newId=BitConverter.ToInt32(Guid.NewGuid().ToByteArray(),0);
                    if(newId==0)newId=123456789;
                    idProp.intValue=newId;
                }
                var settings=l.FindProperty("AV3Setting")?.objectReferenceValue as ScriptableObject;
                Gate.Need(settings,"複製元のAV3Settingが見つかりません。");

                using(var cfg=new SerializedObject(settings))
                {
                    var targetProp=cfg.FindProperty("TargetAvatar");
                    var targetPathProp=cfg.FindProperty("TargetAvatarPath");
                    var subProp=cfg.FindProperty("SubTargetAvatars");
                    var subPathProp=cfg.FindProperty("SubTargetAvatarPaths");
                    var prefabProp=cfg.FindProperty("MARootObjectPrefab");
                    Gate.Need(targetProp!=null && prefabProp!=null,"AV3Settingの項目を確認できません。");

                    Transform fromRoot=oldMainAvatar?oldMainAvatar.transform:null;
                    Transform toRoot=newAvatar.transform;

                    foreach(var slot in ExtraSlots)
                    {
                        var objs=cfg.FindProperty(slot[0]);
                        var paths=cfg.FindProperty(slot[1]);
                        if(objs==null || !objs.isArray || paths==null || !paths.isArray)continue;
                        var mappedObjs=new List<Object>();
                        var mappedPaths=new List<string>();
                        for(int i=0;i<objs.arraySize;i++)
                        {
                            var orig=objs.GetArrayElementAtIndex(i).objectReferenceValue;
                            var mapped=MapObjectByPath(orig,fromRoot,toRoot);
                            if(!mapped)continue;
                            var tr=mapped is GameObject g?g.transform:(mapped as Component)?.transform;
                            string rel=AnimationUtility.CalculateTransformPath(tr,toRoot);
                            mappedObjs.Add(mapped);
                            mappedPaths.Add("/"+newAvatar.name+(string.IsNullOrEmpty(rel)?"":"/"+rel));
                        }
                        objs.arraySize=mappedObjs.Count;
                        paths.arraySize=mappedPaths.Count;
                        for(int i=0;i<mappedObjs.Count;i++)
                        {
                            objs.GetArrayElementAtIndex(i).objectReferenceValue=mappedObjs[i];
                            paths.GetArrayElementAtIndex(i).stringValue=mappedPaths[i];
                        }
                    }

                    targetProp.objectReferenceValue=newAvatar;
                    if(targetPathProp!=null)targetPathProp.stringValue="/"+newAvatar.name;
                    if(subProp!=null && subProp.isArray)subProp.ClearArray();
                    if(subPathProp!=null && subPathProp.isArray)subPathProp.ClearArray();
                    prefabProp.objectReferenceValue=freshPrefab;
                    cfg.ApplyModifiedPropertiesWithoutUndo();
                }
                l.ApplyModifiedPropertiesWithoutUndo();
            }

            if(checkpoint)
            {
                using(var cp=new SerializedObject(checkpoint))
                {
                    var tProp=cp.FindProperty("TargetAvatar");
                    if(tProp!=null)tProp.objectReferenceValue=newAvatar;
                    var bProp=cp.FindProperty("LatestBackup");
                    if(bProp!=null)bProp.objectReferenceValue=null;
                    cp.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            helperRoot.name=newName;
        }

        internal static GameObject AttachIndependentFaceEmo(Scene targetScene,GameObject avatarRoot,
            GameObject prefabInstance,GameObject sourcePrefab,string sourceScenePath)
        {
            Gate.Clean(allowAutoSave:true);
            Gate.Need(!Resources.FindObjectsOfTypeAll<EditorWindow>().Any(w=>w && w.GetType().FullName=="Suzuryg.FaceEmo.AppMain.MainWindow"),
                "FaceEmoのウィンドウを閉じてから実行してください。");
            Gate.Need(targetScene.IsValid() && targetScene.isLoaded && !string.IsNullOrEmpty(targetScene.path),"保存済みの専用シーンで実行してください。");
            Gate.Need(avatarRoot && prefabInstance && sourcePrefab && !string.IsNullOrEmpty(sourceScenePath),"複製元のFaceEmo情報を確認できません。");

            var newDescriptor=avatarRoot.GetComponent(Gate.Avatar);
            Gate.Need(newDescriptor,"アバターにVRCAvatarDescriptorがありません。");

            var sourceFiles=FaceFiles.Read(sourcePrefab);
            var t=Backups.Begin(sourceScenePath,"FaceEmo 編集用複製");
            string scratch=Backups.NewCopy(t,t.id+"/FaceSource_ForCopy.unity");
            string scratchGuid=Backups.SceneGuid(scratch);
            Scene work=default;
            GameObject movedHelper=null;
            try
            {
                work=EditorSceneManager.OpenScene(scratch,OpenSceneMode.Additive);
                Gate.Need(work.IsValid() && work.isLoaded && work!=targetScene,"複製元シーンの作業コピーを開けません。");

                GameObject matchedHelper=null;
                GameObject fallbackHelper=null;
                int helperCount=0;
                Component oldMainAvatar=null;
                Component fallbackMainAvatar=null;

                foreach(var root in work.GetRootGameObjects())
                {
                    var launcher=root.GetComponents<MonoBehaviour>().FirstOrDefault(c=>c && c.GetType().FullName==LauncherType);
                    if(!launcher)continue;
                    helperCount++;
                    using(var so=new SerializedObject(launcher))
                    {
                        var settings=so.FindProperty("AV3Setting")?.objectReferenceValue as ScriptableObject;
                        if(!settings)continue;
                        using(var cfg=new SerializedObject(settings))
                        {
                            var mp=cfg.FindProperty("MARootObjectPrefab")?.objectReferenceValue as GameObject;
                            var ta=cfg.FindProperty("TargetAvatar")?.objectReferenceValue as Component;
                            if(mp==sourcePrefab)
                            {
                                matchedHelper=root;
                                oldMainAvatar=ta;
                                break;
                            }
                            if(!fallbackHelper)
                            {
                                fallbackHelper=root;
                                fallbackMainAvatar=ta;
                            }
                        }
                    }
                }

                if(!matchedHelper && helperCount==1)
                {
                    matchedHelper=fallbackHelper;
                    oldMainAvatar=fallbackMainAvatar;
                }
                Gate.Need(matchedHelper,"元シーンにこのFaceEmoPrefabに対応するFaceEmo設定が見つかりません。");

                string folder=Store.Scenes+"/"+t.id+"/FaceEmo_Solo";
                var freshFiles=sourceFiles.Copy(folder,t);

                SceneManager.MoveGameObjectToScene(matchedHelper,targetScene);
                movedHelper=matchedHelper;

                string safeLabel="FaceEmo_"+PackageExport.SafeName(avatarRoot.name);
                ReconfigureHelper(movedHelper,oldMainAvatar,newDescriptor,freshFiles.prefab,safeLabel);

                PrefabUtility.ReplacePrefabAssetOfPrefabInstance(prefabInstance,freshFiles.prefab,new PrefabReplacingSettings{
                    objectMatchMode=ObjectMatchMode.ByHierarchy,
                    changeRootNameToAssetName=false,
                    prefabOverridesOptions=PrefabOverridesOptions.KeepAllPossibleOverrides
                },InteractionMode.AutomatedAction);

                Gate.Need(EditorSceneManager.CloseScene(work,true),"作業コピーを閉じられません。");
                work=default;
                Registry.Activate(targetScene);
                Gate.Need(!EditorSceneManager.DetectCrossSceneReferences(targetScene),"他シーンへの参照が残っています。");
                Gate.Need(EditorSceneManager.SaveScene(targetScene),"専用シーンを保存できませんでした。");

                Backups.Unchanged(t);
                if(scratch.StartsWith(Store.Scenes+"/"+t.id+"/",StringComparison.Ordinal) &&
                   scratch.EndsWith("/FaceSource_ForCopy.unity",StringComparison.Ordinal) &&
                   scratch!=sourceScenePath && scratch!=targetScene.path)
                    AssetDatabase.DeleteAsset(scratch);
                t.results.Add(safeLabel+" を独立複製・割当済み");
                t.Mark("FaceEmo 独立複製済み");

                Selection.activeGameObject=movedHelper;
                EditorGUIUtility.PingObject(movedHelper);
                return movedHelper;
            }
            catch(Exception)
            {
                try{t.Mark("中断（検査用）");}catch(Exception){}
                throw;
            }
            finally
            {
                if(work.IsValid() && work.isLoaded && work!=targetScene)
                    EditorSceneManager.CloseScene(work,true);
                if(targetScene.IsValid() && targetScene.isLoaded && SceneManager.GetActiveScene()!=targetScene)
                    Registry.Activate(targetScene);
            }
        }
    }
}
