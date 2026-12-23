using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal sealed class FaceRow
    {
        internal RootRecord actor;
        internal int slot;
        internal string reason="";
        internal bool selected;
        internal bool CanCopy => reason=="";
        internal string Role=>slot==0?"メイン":"追加 "+slot;
    }

    internal sealed class FacePlan
    {
        internal SceneMap scene;
        internal RootRecord helper;
        internal FaceFiles files;
        internal string blocked="";
        internal bool expanded;
        internal readonly List<FaceRow> rows=new List<FaceRow>();
        internal IEnumerable<FaceRow> Selection=>rows.Where(r=>r.selected && r.CanCopy);
        internal int Count=>Selection.Count();
        internal string Key=>helper.key+" / "+helper.name;
        internal IEnumerable<string> Hints=>rows.Where(x=>!x.CanCopy).Select(x=>x.reason).Distinct();
        internal string Assignment=>string.Join(",",rows.Select(r=>r.slot+":"+r.actor.key));
        internal static FacePlan[] Find(SceneMap map,Registry registry,HashSet<RootRecord> targetsOnly=null,int helperOnly=-1)
        {
            Gate.Need(map!=null && map.stops.Count==0,map?.stops.FirstOrDefault()??"シーンを確認できません。");
            var list=new List<FacePlan>();
            foreach(var root in map.roots)
            {
                if(helperOnly>=0 && root.order!=helperOnly)continue;
                if(targetsOnly!=null && !map.FaceTargets(root,targetsOnly))continue;
                var launchers=root.root.GetComponentsInChildren<MonoBehaviour>(true)
                    .Where(c=>c && c.GetType().FullName==SceneMap.LauncherType).ToArray();
                if(launchers.Length==0)continue;
                var plan=new FacePlan{scene=map,helper=root};
                try
                {
                    Gate.Need(launchers.Length==1 && launchers[0].gameObject==root.root,"共有設定を単独のルートに置いてください。");
                    var setup=FaceBinding.For(root);
                    var targets=setup.Targets();
                    if(targets.Length<2)continue;
                    Gate.Need(!map.notices.Any(n=>n.source==root.root && n.review),"空欄か不明な参照があります。診断の詳細を確認してください。");
                    Gate.Need(root.errors.All(x=>x=="FaceEmo：複数の対象で共有" || x=="FaceEmo：対象と分けずに保持"),
                        "共有以外の保留があります。診断を確認してください。");
                    Gate.Need(map.scoped || !map.roots.Any(r=>r.outbound.Contains(root)),"ほかのオブジェクトがこの設定を参照しています。");
                    Gate.Need(targets.All(t=>t && Gate.Avatar.IsInstanceOfType(t)) && targets.Distinct().Count()==targets.Length,
                        "メイン・追加対象が空欄または重複しています。FaceEmoで直してください。");
                    for(int i=0;i<targets.Length;i++)
                    {
                        var actor=map.roots.SingleOrDefault(a=>a.root==targets[i].gameObject);
                        Gate.Need(actor!=null && actor.descriptors==1,"対象は1体ずつルートに置いてください。");
                        plan.rows.Add(new FaceRow{slot=i,actor=actor});
                    }
                    Gate.Need(root.outbound.All(a=>plan.rows.Any(x=>x.actor==a)),"対象外のアバターと設定がつながっています。");
                    plan.files=FaceFiles.Read(setup.Prefab);
                    var clips=setup.Clips();
                    foreach(var row in plan.rows)
                    {
                        var a=row.actor;
                        try
                        {
                            Gate.Need(a.name.Length>0 && !a.name.Contains("/") && map.roots.Count(x=>x.name==a.name)==1,
                                "同じ名前のルートまたは / があります。名前を区別してください。");
                            Gate.Need(registry!=null && !registry.entries.Any(e=>e.sourceSceneGuid==map.guid && e.sourceKey==a.key),
                                "すでに登録済みです。一覧から開いてください。");
                            Gate.Need(a.outbound.Count==0 && (map.scoped || !map.roots.Any(x=>x!=root && x.outbound.Contains(a))),
                                "他のルートとつながっています。診断で設定元を確認してください。");
                            Gate.Need(a.errors.All(x=>x=="FaceEmo：共有のため分けずに保持" ||
                                x=="FaceEmo："+root.name+" と一緒に保持"),"別の参照またはコンポーネントに保留があります。");
                            setup.Configure(targets[row.slot],null);
                            FaceBinding.MatchClips(a.root,clips);
                            plan.files.Placement(a.root);
                        }
                        catch(InvalidOperationException e){row.reason=e.Message;}
                    }
                }
                catch(InvalidOperationException e){plan.blocked=e.Message;}
                list.Add(plan);
            }
            return list.ToArray();
        }
    }

    // Only live, direct references determine membership. No fuzzy name lookup,
    // Object.Find, editor callbacks, import of backups or invocation of FaceEmo.
    internal sealed class FaceBinding
    {
        const string C="Suzuryg.FaceEmo.Components.";
        const string Repo=C+"Data.MenuRepositoryComponent",Checkpoint=C+"RestorationCheckpoint";
        internal Component launcher,repo,checkpoint;
        internal ScriptableObject settings,menu;
        internal GameObject Prefab;
        static SerializedProperty Field(SerializedObject obj,string key)
        {
            var p=obj.FindProperty(key);
            Gate.Need(p!=null,"設定項目を認識できません："+key+"。対応構成はFaceEmo 1.7.0です。");
            return p;
        }
        static readonly string[][] Slots={
            new[]{"AdditionalSkinnedMeshes","AdditionalSkinnedMeshPaths","追加メッシュ"},
            new[]{"AdditionalToggleObjects","AdditionalToggleObjectPaths","切替"},
            new[]{"AdditionalTransformObjects","AdditionalTransformObjectPaths","移動"},
            new[]{"ContactReceivers","ContactReceiverPaths","接触判定"}
        };
        internal static FaceBinding For(RootRecord helper)
        {
            var go=helper.root;
            var all=go.GetComponents<Component>().Where(c=>c && !(c is Transform)).ToArray();
            Gate.Need(helper.descriptors==0 && helper.prefabs==0 && go.transform.childCount==0 &&
                all.All(c=>new[]{Repo,Checkpoint,SceneMap.LauncherType}.Contains(c.GetType().FullName)) &&
                all.Select(c=>c.GetType().FullName).Distinct().Count()==all.Length,
                "設定の親に別の構成があります。FaceEmoだけのルートにしてください。");
            Component Item(string n)=>all.SingleOrDefault(c=>c.GetType().FullName==n);
            var a=new FaceBinding{launcher=Item(SceneMap.LauncherType),repo=Item(Repo),checkpoint=Item(Checkpoint)};
            Gate.Need(a.launcher && a.repo,"保存設定とメニューを確認してください。");
            var package=UnityEditor.PackageManager.PackageInfo.FindForAssembly(a.launcher.GetType().Assembly);
            Gate.Need(package==null || (package.name=="jp.suzuryg.face-emo" && package.version=="1.7.0"),"このFaceEmoの版は未検証です。共有のまま残します。");
            using(var l=new SerializedObject(a.launcher))
            using(var r=new SerializedObject(a.repo))
            {
                a.settings=Field(l,"AV3Setting").objectReferenceValue as ScriptableObject;
                a.menu=Field(r,"SerializableMenu").objectReferenceValue as ScriptableObject;
                Gate.Need(a.settings && a.menu && !EditorUtility.IsPersistent(a.settings) && !EditorUtility.IsPersistent(a.menu) &&
                    a.settings.GetType().FullName==C+"Settings.AV3Setting" && a.menu.GetType().FullName==C+"Data.SerializableMenu",
                    "シーンに保存されたFaceEmoの編集データが必要です。");
                Field(l,"InstanceId");
                using(var cfg=new SerializedObject(a.settings))
                    a.Prefab=Field(cfg,"MARootObjectPrefab").objectReferenceValue as GameObject;
            }
            return a;
        }
        internal Component[] Targets()
        {
            using(var cfg=new SerializedObject(settings))
            {
                var subs=Field(cfg,"SubTargetAvatars");
                var targets=new List<Component>{Field(cfg,"TargetAvatar").objectReferenceValue as Component};
                for(int i=0;i<subs.arraySize;i++)targets.Add(subs.GetArrayElementAtIndex(i).objectReferenceValue as Component);
                return targets.ToArray();
            }
        }
        internal AnimationClip[] Clips()
        {
            var seen=new HashSet<ScriptableObject>();
            var todo=new Queue<ScriptableObject>();
            var clips=new HashSet<AnimationClip>();
            todo.Enqueue(menu);todo.Enqueue(settings);
            while(todo.Count!=0)
            {
                var obj=todo.Dequeue();if(!seen.Add(obj))continue;
                Gate.Need(seen.Count<=20000,"設定の件数を確認してください。");
                Analyzer.Visit(obj,p=>{
                    if(p.propertyType==SerializedPropertyType.ObjectReference)
                    {
                        if(p.objectReferenceValue is AnimationClip clip)clips.Add(clip);
                        if(p.objectReferenceValue is ScriptableObject child && !EditorUtility.IsPersistent(child))todo.Enqueue(child);
                    }
                    if(obj.GetType().FullName!=C+"Data.SerializableAnimation" || p.propertyPath!="GUID" || string.IsNullOrEmpty(p.stringValue))return;
                    var loaded=AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(p.stringValue));
                    Gate.Need(loaded,"表情クリップがありません。FaceEmoで設定を確認してください。");
                    clips.Add(loaded);
                });
            }
            return clips.ToArray();
        }
        static Transform Exact(Transform parent,string path)
        {
            if(string.IsNullOrEmpty(path))return parent;
            foreach(var segment in path.Split('/'))
            {
                var children=parent.Cast<Transform>().Where(x=>x.name==segment).Take(2).ToArray();
                Gate.Need(segment!="" && children.Length==1,"表情の対象がないか同名です："+path);
                parent=children[0];
            }
            return parent;
        }
        internal static void MatchClips(GameObject avatar,AnimationClip[] clips)
        {
            foreach(var clip in clips)
            {
                foreach(var b in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
                {
                    var obj=Exact(avatar.transform,b.path);
                    if(b.type==typeof(GameObject))continue;
                    Gate.Need(b.type!=null && typeof(Component).IsAssignableFrom(b.type),"未対応のアニメーション："+clip.name);
                    var c=obj.GetComponents(b.type);
                    Gate.Need(c.Length==1,"表情クリップの対象を一意に確認できません："+b.path);
                    if(c[0] is SkinnedMeshRenderer skin && b.propertyName.StartsWith("blendShape.",StringComparison.Ordinal))
                        Gate.Need(skin.sharedMesh && skin.sharedMesh.GetBlendShapeIndex(b.propertyName.Substring(11))>=0,
                            "表情キーが見つかりません："+b.path+" / "+b.propertyName);
                }
            }
        }
        static Transform Owner(Object x)=>x is GameObject go?go.transform:(x as Component)?.transform;
        // A path alone is not proof. Require the *same* prefab source object and
        // unique identity under the second descriptor, plus exact unambiguous paths.
        static Object Equivalent(Object original,Component main,Component next,string label)
        {
            var from=Owner(original);
            Gate.Need(from && from.IsChildOf(main.transform),label+"がメインの外にあります。");
            var rel=AnimationUtility.CalculateTransformPath(from,main.transform);
            Gate.Need(Exact(main.transform,rel)==from,label+"の元が曖昧です。");
            if(next==main)return original;
            var source=PrefabUtility.GetCorrespondingObjectFromSource(original);
            Gate.Need(source,label+"に共通のPrefab元がありません："+rel);
            var to=Exact(next.transform,rel);
            var candidates=(original is GameObject ? new Object[]{to.gameObject}:to.GetComponents(original.GetType()).Cast<Object>())
                .Where(o=>PrefabUtility.GetCorrespondingObjectFromSource(o)==source).ToArray();
            Gate.Need(candidates.Length==1,label+"のPrefab元が一致しません："+rel);
            return candidates[0];
        }
        // No writes when the new prefab is null. This exact path backs the dry run.
        internal void Configure(Component next,GameObject fresh)
        {
            bool editing=fresh!=null;
            using(var cfg=new SerializedObject(settings))
            {
                var avatar=Field(cfg,"TargetAvatar");
                var main=avatar.objectReferenceValue as Component;
                Gate.Need(next && main && Gate.Avatar.IsInstanceOfType(next),"対象のDescriptorが空です。");
                foreach(var slot in Slots)
                {
                    var src=Field(cfg,slot[0]);var paths=Field(cfg,slot[1]);
                    Gate.Need(paths.arraySize<=src.arraySize,slot[2]+"に保存パスだけが残っています。");
                    if(editing)paths.arraySize=src.arraySize;
                    for(int i=0;i<src.arraySize;i++)
                    {
                        var element=src.GetArrayElementAtIndex(i);
                        Gate.Need(element.objectReferenceValue,slot[2]+"の空欄 #"+(i+1)+" を確認してください。");
                        var mapped=Equivalent(element.objectReferenceValue,main,next,slot[2]);
                        if(slot[0]=="ContactReceivers")
                        {
                            using(var c1=new SerializedObject(element.objectReferenceValue))
                            using(var c2=new SerializedObject(mapped))
                                Gate.Need(Field(c1,"parameter").stringValue==Field(c2,"parameter").stringValue,"接触判定のパラメータが異なります。");
                        }
                        if(editing)
                        {
                            element.objectReferenceValue=mapped;
                            string path=AnimationUtility.CalculateTransformPath(Owner(mapped),next.transform);
                            paths.GetArrayElementAtIndex(i).stringValue="/"+next.name+(path==""?"":"/"+path);
                        }
                    }
                }
                if(checkpoint)
                {
                    using(var saved=new SerializedObject(checkpoint))
                    {
                        var target=Field(saved,"TargetAvatar");
                        Gate.Need(!target.objectReferenceValue || target.objectReferenceValue==main,"復元設定がメインと異なります。");
                        if(editing)
                        {
                            target.objectReferenceValue=next;
                            Field(saved,"LatestBackup").objectReferenceValue=null;
                            saved.ApplyModifiedPropertiesWithoutUndo();
                        }
                    }
                }
                if(!editing)return;
                avatar.objectReferenceValue=next;
                Field(cfg,"TargetAvatarPath").stringValue="/"+next.name;
                Field(cfg,"SubTargetAvatars").ClearArray();
                Field(cfg,"SubTargetAvatarPaths").ClearArray();
                Field(cfg,"MARootObjectPrefab").objectReferenceValue=fresh;
                cfg.ApplyModifiedPropertiesWithoutUndo();
            }
        }
        internal string SettingsDigest()
        {
            var b=new System.Text.StringBuilder();
            var remapped=new HashSet<string>(Slots.SelectMany(fields=>fields.Take(2))){
                "TargetAvatar","TargetAvatarPath","SubTargetAvatars","SubTargetAvatarPaths","MARootObjectPrefab"
            };
            Analyzer.Visit(settings,p=>{
                if(remapped.Contains(p.propertyPath.Split('.')[0]) || p.propertyType==SerializedPropertyType.Generic)return;
                b.Append(p.propertyPath).Append(':');
                if(p.propertyType!=SerializedPropertyType.ObjectReference)b.Append(p.contentHash.ToString());
                else if(p.objectReferenceValue)
                {
                    Gate.Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(p.objectReferenceValue,out string guid,out long local) &&
                        Store.IsGuid(guid),"不明な参照があります："+p.propertyPath);
                    b.Append(guid).Append(':').Append(local);
                }
                b.Append(';');
            });
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return Store.Hex(sha.ComputeHash(Store.Utf8.GetBytes(b.ToString())));
        }
        internal void Assign(int id,string name)
        {
            using(var data=new SerializedObject(launcher))
            {
                Field(data,"InstanceId").intValue=id;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            launcher.gameObject.name=name;
        }
        internal void Verify(Component target,GameObject expected,int id,string name)
        {
            Gate.Need(launcher.gameObject.name==name && Targets().SequenceEqual(new[]{target}) && Prefab==expected,
                "個別設定の対象数または参照が変わりました。");
            using(var data=new SerializedObject(launcher))
            using(var cfg=new SerializedObject(settings))
            {
                Gate.Need(Field(data,"InstanceId").intValue==id && Field(cfg,"TargetAvatarPath").stringValue=="/"+target.name &&
                    Field(cfg,"SubTargetAvatarPaths").arraySize==0,"識別値または復元パスが一致しません。");
                foreach(var slot in Slots)
                {
                    var src=Field(cfg,slot[0]);var paths=Field(cfg,slot[1]);
                    Gate.Need(src.arraySize==paths.arraySize,"補助設定数が変化しました。");
                    for(int i=0;i<src.arraySize;i++)
                    {
                        var tr=Owner(src.GetArrayElementAtIndex(i).objectReferenceValue);
                        Gate.Need(tr && tr.IsChildOf(target.transform),"補助設定が別アバターを参照しています。");
                        string rel=AnimationUtility.CalculateTransformPath(tr,target.transform);
                        Gate.Need(paths.GetArrayElementAtIndex(i).stringValue=="/"+target.name+(rel==""?"":"/"+rel),"補助設定のパスが異なります。");
                    }
                }
            }
            if(checkpoint)using(var cp=new SerializedObject(checkpoint))
                Gate.Need(Field(cp,"TargetAvatar").objectReferenceValue==target && !Field(cp,"LatestBackup").objectReferenceValue,
                    "復元先が独立していません。");
        }
    }
}
