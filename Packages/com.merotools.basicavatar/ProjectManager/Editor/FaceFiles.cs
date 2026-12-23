using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    // FaceEmo 1.7 creates a new FX/EX pair when applying, but saves to its assigned
    // prefab again. Copy all three before making a new assignment. Never invoke Apply.
    internal sealed class FaceFiles
    {
        const string MA="nadena.dev.modular_avatar.core.ModularAvatar";
        const string Name="FaceEmoPrefab";
        internal GameObject prefab;
        internal string[] paths,guids;
        internal string[] checks;
        internal long bytes;
        internal string Stamp=>string.Join("/",guids.Concat(checks));
        static SerializedObject RootField(GameObject root,string suffix)
        {
            var comps=root.GetComponents<Component>().Where(c=>c && c.GetType().FullName==MA+suffix).ToArray();
            Gate.Need(comps.Length==1,"FaceEmoPrefabの "+suffix+" を確認してください。");
            return new SerializedObject(comps[0]);
        }
        static Object Slot(GameObject root,string suffix,string property,Object write=null)
        {
            using(var so=RootField(root,suffix))
            {
                var field=so.FindProperty(property);
                Gate.Need(field!=null && field.propertyType==SerializedPropertyType.ObjectReference &&
                    field.objectReferenceValue,"MA出力の参照を確認してください："+property);
                if(write!=null)
                {
                    Gate.Need(field.editable && !field.prefabOverride,"生成Prefabの参照を書き換えられません。");
                    field.objectReferenceValue=write;
                    Gate.Need(so.ApplyModifiedPropertiesWithoutUndo(),"新しい出力先の割当てに失敗しました。");
                }
                return field.objectReferenceValue;
            }
        }
        static Object FX(GameObject root,Object write=null)=>Slot(root,"MergeAnimator","animator",write);
        static Object EX(GameObject root,Object write=null)=>Slot(root,"MenuInstaller","menuToAppend",write);
        static string PathOf(Object o,string ext)
        {
            var path=AssetDatabase.GetAssetPath(o);
            Gate.Need(!string.IsNullOrEmpty(path) && path.StartsWith("Assets/",StringComparison.Ordinal) &&
                path.EndsWith(ext,StringComparison.OrdinalIgnoreCase) && File.Exists(Store.Asset(path)) &&
                AssetDatabase.LoadMainAssetAtPath(path)==o && !EditorUtility.IsDirty(o),
                "保存済みの出力 "+ext+" を確認してください。");
            return path;
        }
        internal static FaceFiles Read(GameObject asset)
        {
            Gate.Need(asset && asset.name==Name && PrefabUtility.GetPrefabAssetType(asset)==PrefabAssetType.Regular,
                "標準の適用済みFaceEmoPrefabが必要です。");
            var controller=FX(asset);
            var menu=EX(asset);
            Gate.Need(controller is AnimatorController && menu.GetType().FullName=="VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu",
                "FXとEXメニューの生成形式を確認してください。");
            var p=new[]{PathOf(asset,".prefab"),PathOf(controller,".controller"),PathOf(menu,".asset")};
            var ids=p.Select(x=>AssetDatabase.AssetPathToGUID(x)).ToArray();
            Gate.Need(ids.Distinct().Count()==3 && ids.All(Store.IsGuid),"出力ファイルの識別情報が一致しません。");
            var hashes=p.SelectMany(x=>new[]{Store.Hash(Store.Asset(x)),Store.Hash(Store.Asset(x+".meta"))}).ToArray();
            // External VRC submenus would remain mutable shared targets. External
            // animation clips, template prefabs and icons are deliberately read-only.
            foreach(var sub in AssetDatabase.LoadAllAssetsAtPath(p[2]).Where(o=>o && o.GetType()==menu.GetType()))
                Analyzer.Visit(sub,prop=>{
                    if(prop.propertyType!=SerializedPropertyType.ObjectReference)return;
                    var linked=prop.objectReferenceValue;
                    Gate.Need(linked || prop.objectReferenceInstanceIDValue==0,"EXメニューに参照切れがあります。");
                    if(linked && linked.GetType()==menu.GetType())
                        Gate.Need(AssetDatabase.GetAssetPath(linked)==p[2],"外部のサブメニューがあります。未対応の構成です。");
                });
            return new FaceFiles {prefab=asset,paths=p,guids=ids,checks=hashes,bytes=p.Sum(x=>new FileInfo(Store.Asset(x)).Length)};
        }
        internal GameObject Placement(GameObject actor)
        {
            var roots=actor.GetComponentsInChildren<Transform>(true).Where(x=>x!=actor.transform &&
                (x.parent==actor.transform && x.name==Name || PrefabUtility.IsAnyPrefabInstanceRoot(x.gameObject) &&
                    PrefabUtility.GetCorrespondingObjectFromSource(x.gameObject)==prefab)).ToArray();
            Gate.Need(roots.Length==1 && roots[0].parent==actor.transform && roots[0].name==Name,
                "直下のFaceEmoPrefabが1つではありません。");
            var g=roots[0].gameObject;
            Gate.Need(PrefabUtility.GetCorrespondingObjectFromSource(g)==prefab && PrefabUtility.IsOutermostPrefabInstanceRoot(g) &&
                PrefabUtility.GetPrefabInstanceStatus(g)==PrefabInstanceStatus.Connected,
                "編集設定と適用先が違うか、元のPrefab内に組込済みです。");
            Gate.Need(FX(g)==FX(prefab) && EX(g)==EX(prefab),"適用先のFXかメニューが変更されています。");
            var changes=PrefabUtility.GetPropertyModifications(g)??Array.Empty<PropertyModification>();
            Gate.Need(changes.All(m=>m!=null && m.target &&
                ((m.target==prefab && m.propertyPath=="m_Name" && m.value==prefab.name) ||
                 (m.target is Transform && (m.propertyPath=="m_RootOrder" || m.propertyPath.StartsWith("m_LocalPosition.") ||
                 m.propertyPath.StartsWith("m_LocalRotation.") || m.propertyPath.StartsWith("m_LocalEulerAnglesHint."))))),
                "適用先に個別の変更があります。コピー元と比較してください。");
            Gate.Need(PrefabUtility.GetAddedComponents(g).Count==0 && PrefabUtility.GetAddedGameObjects(g).Count==0 &&
                PrefabUtility.GetRemovedComponents(g).Count==0 && PrefabUtility.GetRemovedGameObjects(g).Count==0,
                "FaceEmoPrefab内に個別の追加・削除があります。");
            return g;
        }
        internal static void NewOnly(string path,Ticket t)
        {
            var root=Store.Scenes+"/"+t.id+"/";
            Gate.Need(Store.IsGuid(t.id) && path.StartsWith(root,StringComparison.Ordinal) &&
                !File.Exists(Store.PathIn(path,Store.Scenes)) && !Directory.Exists(Store.PathIn(path,Store.Scenes)) &&
                !File.Exists(Store.PathIn(path+".meta",Store.Scenes)) && string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)),
                "作成先が使用中です。既存ファイルは変更しません。");
        }
        internal FaceFiles Copy(string folder,Ticket t)
        {
            NewOnly(folder,t);
            Backups.OutputDir(folder);
            var copy=paths.Select(p=>folder+"/"+Path.GetFileName(p)).ToArray();
            for(int i=0;i<copy.Length;i++)
            {
                NewOnly(copy[i],t);
                Gate.Need(AssetDatabase.CopyAsset(paths[i],copy[i]),"新しい生成ファイルを複製できません。");
                var g=AssetDatabase.AssetPathToGUID(copy[i]);
                Gate.Need(Store.IsGuid(g) && !guids.Contains(g) && AssetDatabase.GUIDToAssetPath(g)==copy[i] &&
                    Store.Hash(Store.Asset(copy[i]))==checks[2*i],"生成ファイルを正しくコピーできません。");
            }
            var fresh=AssetDatabase.LoadAssetAtPath<GameObject>(copy[0]);
            var fx=AssetDatabase.LoadAssetAtPath<AnimatorController>(copy[1]);
            var menu=AssetDatabase.LoadMainAssetAtPath(copy[2]);
            // Never touch the shared asset, even if the importer resolves a stale path.
            Gate.Need(fresh && fresh!=prefab && AssetDatabase.GetAssetPath(fresh)==copy[0] && fx && menu &&
                FX(fresh)==FX(prefab) && EX(fresh)==EX(prefab) && fx!=FX(prefab) && menu!=EX(prefab) &&
                AssetDatabase.IsOpenForEdit(fresh) && AssetDatabase.IsOpenForEdit(fx) && AssetDatabase.IsOpenForEdit(menu),
                "個別の生成先を編集できません。");
            FX(fresh,fx); EX(fresh,menu);
            Gate.Need(AssetDatabase.GetAssetPath(fresh)==copy[0] && fresh!=prefab && Store.Hash(Store.Asset(copy[0]))==checks[0],
                "保存先が変わりました。");
            PrefabUtility.SavePrefabAsset(fresh,out bool success);
            Gate.Need(success,"個別のPrefabを保存できません。");
            AssetDatabase.ImportAsset(copy[0],ImportAssetOptions.ForceSynchronousImport);
            var result=Read(AssetDatabase.LoadAssetAtPath<GameObject>(copy[0]));
            Gate.Need(result.paths.SequenceEqual(copy) && !result.guids.Intersect(guids).Any() &&
                !AssetDatabase.GetDependencies(copy[0],true).Intersect(paths).Any(),"元の出力へのリンクが残っています。");
            Gate.Need(result.checks[2]==checks[2] && result.checks[4]==checks[4],"FXまたはメニューの内容が変わりました。");
            return result;
        }
        internal void Rebind(GameObject actor,FaceFiles fresh)
        {
            var instance=Placement(actor);
            PrefabUtility.ReplacePrefabAssetOfPrefabInstance(instance,fresh.prefab,new PrefabReplacingSettings{
                objectMatchMode=ObjectMatchMode.ByHierarchy,
                changeRootNameToAssetName=false,
                prefabOverridesOptions=PrefabOverridesOptions.KeepAllPossibleOverrides
            },InteractionMode.AutomatedAction);
            Gate.Need(fresh.Placement(actor)==instance,"配置先を正しく引き継げません。");
        }
        internal Dictionary<string,string> Aliases(FaceFiles target)
        {
            var aliases=new Dictionary<string,string>();
            for(int i=0;i<paths.Length;i++)
            {
                aliases.Add(target.paths[i],paths[i]);
                aliases.Add(target.guids[i],guids[i]);
            }
            return aliases;
        }
    }
}
