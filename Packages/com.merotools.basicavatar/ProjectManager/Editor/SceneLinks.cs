using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal sealed class RefNote
    {
        internal string title,tip,description;
        internal bool expanded;
        internal GameObject source;
        internal bool review;
    }

    internal sealed partial class SceneMap
    {
        // ScriptableObjects can be part of a .unity file, not separate .asset files.
        // Retain the actual object graph. Never replace links by names or copy its fields.
        const string Face="Suzuryg.FaceEmo.Components.";
        const string FaceAnimation=Face+"Data.SerializableAnimation";
        internal const string LauncherType=Face+"FaceEmoLauncherComponent";
        struct Connection { internal RootRecord from,to;internal string property; }
        readonly List<Connection> links=new List<Connection>();
        readonly Dictionary<RootRecord,HashSet<RootRecord>> faceOwners=new Dictionary<RootRecord,HashSet<RootRecord>>();
        internal bool FaceTargets(RootRecord helper,HashSet<RootRecord> targets) =>
            faceOwners.TryGetValue(helper,out var owners) && owners.Overlaps(targets);
        readonly List<KeyValuePair<Object,Node>> pending=new List<KeyValuePair<Object,Node>>();
        readonly Dictionary<string,bool> clips=new Dictionary<string,bool>(StringComparer.Ordinal);
        internal readonly List<RefNote> notices=new List<RefNote>();
        internal int Helpers,Shared,Review,ClipLinks;
        internal string FaceSummary => $"FaceEmo  {Helpers} 組　共有 {Shared}　要確認 {Review}";
        void Note(GameObject source,string title,string tip,bool review,string description="")
        {
            notices.Add(new RefNote{source=source,title=title,tip=tip,review=review,description=description});
        }
        bool IsEmbedded(ScriptableObject so)
        {
            if(so is EditorWindow || so is Editor)return false;
            var asset=AssetDatabase.GetAssetPath(so);
            if(!string.IsNullOrEmpty(asset))return asset==path;
            return !EditorUtility.IsPersistent(so);
        }
        string RegisterEmbedded(ScriptableObject so,RootRecord r,string where)
        {
            Gate.Need(r.localData<20000 && ids.Count<1000000,"シーン設定が多すぎるため停止しました。");
            if((so.hideFlags&HideFlags.DontSaveInEditor)!=0)
            {
                r.Error("保存対象外の設定: "+where);
                RootStop(r,"保存できない一時設定: "+r.name+" "+where);
            }
            if(!string.IsNullOrEmpty(guid))
            {
                var id=GlobalObjectId.GetGlobalObjectIdSlow(so);
                if(id.identifierType!=0 && (id.identifierType!=2 || id.assetGUID.ToString()!=guid))
                    RootStop(r,"別の保存先に属する設定です: "+r.name+" "+where);
            }
            var node=new Node{owner=r,key="data:"+(r.localData++)+":"+so.GetType().FullName};
            ids.Add(so,node);
            pending.Add(new KeyValuePair<Object,Node>(so,node));
            return "local:"+node.key;
        }
        void CheckClip(RootRecord r,string clipGuid,string slot)
        {
            if(string.IsNullOrEmpty(clipGuid))return;
            ClipLinks++;
            if(!clips.TryGetValue(clipGuid,out bool valid))
            {
                string p=Store.IsGuid(clipGuid)?AssetDatabase.GUIDToAssetPath(clipGuid):null;
                valid=!string.IsNullOrEmpty(p) && AssetDatabase.LoadAssetAtPath<AnimationClip>(p)!=null;
                clips[clipGuid]=valid;
            }
            if(!valid)r.Error("FaceEmo：クリップの参照先がありません。表情を確認してください。 "+slot);
        }
        void ProtectPath(string value)
        {
            // A saved path is only a hint, never a license to rebind. Keep *every*
            // possible matching root on the common side, including duplicate names.
            if(string.IsNullOrWhiteSpace(value))return;
            string candidate=value.TrimStart('/');
            foreach(var row in Avatars)
                if(candidate==row.name || candidate.StartsWith(row.name+"/",StringComparison.Ordinal))
                    row.Error("FaceEmo：保存パスのみ。対象を確認してから再チェックしてください。");
        }
        static bool IsSimpleHelper(RootRecord r)
        {
            if(r.descriptors!=0 || r.root.transform.childCount!=0 || r.prefabs!=0)return false;
            foreach(var c in r.root.GetComponents<Component>())
            {
                if(!c)return false;
                var t=c.GetType().FullName;
                if(c.GetType()!=typeof(Transform) && t!=LauncherType && t!=Face+"Data.MenuRepositoryComponent" &&
                    t!=Face+"RestorationCheckpoint")return false;
            }
            return true;
        }
        // Direct object references are authoritative. Backup strings are never used
        // to move an avatar, even when there is a unique name match.
        void CheckSlots(SerializedObject cfg,string objects,string paths,string label,List<string> details,ref string warning)
        {
            var direct=cfg.FindProperty(objects);
            var hints=cfg.FindProperty(paths);
            if(direct==null || !direct.isArray || hints==null || !hints.isArray)
            {
                if(warning=="")warning=label+"の形式を確認できません。";
                return;
            }
            int count=Math.Max(direct.arraySize,hints.arraySize);
            for(int i=0;i<count;i++)
            {
                if(i<direct.arraySize && direct.GetArrayElementAtIndex(i).objectReferenceValue)continue;
                string hint=i<hints.arraySize?hints.GetArrayElementAtIndex(i).stringValue:"";
                if(string.IsNullOrWhiteSpace(hint))continue; // intentionally empty optional row
                ProtectPath(hint);
                details.Add(label+" #"+(i+1)+"：空欄（保存パス "+hint+"）");
                if(warning=="")warning=label+"に保存パスだけが残っています。";
            }
        }

        RootRecord InspectFace(Component component,RootRecord helper,HashSet<RootRecord> owners,List<string> details,out string warning)
        {
            warning="";
            details.Add("設定元："+Analyzer.Label(component.transform));
            var repo=component.GetComponents<MonoBehaviour>().FirstOrDefault(c=>c && c.GetType().FullName==Face+"Data.MenuRepositoryComponent");
            if(repo)
            {
                using(var saved=new SerializedObject(repo))
                {
                    var data=saved.FindProperty("SerializableMenu")?.objectReferenceValue;
                    if(!data)warning="保存メニューが空です。FaceEmoで確認してください。";
                    else details.Add("保存メニュー：あり");
                }
            }
            else warning="保存メニューを確認できません。FaceEmoで確認してください。";
            using(var source=new SerializedObject(component))
            {
                var prop=source.FindProperty("AV3Setting");
                var settings=prop?.objectReferenceValue as ScriptableObject;
                if(!settings || settings.GetType().FullName!=Face+"Settings.AV3Setting" || !IsEmbedded(settings))
                {warning="AV3Setting を確認してください。";return null;}
                using(var cfg=new SerializedObject(settings))
                {
                    var primary=cfg.FindProperty("TargetAvatar")?.objectReferenceValue as Component;
                    RootRecord target=null;
                    if(primary && Gate.Avatar.IsInstanceOfType(primary) && ids.TryGetValue(primary,out var node))
                    {target=node.owner;owners.Add(target);details.Add("対象："+Analyzer.Label(primary.transform));}
                    else
                    {
                        string hint=cfg.FindProperty("TargetAvatarPath")?.stringValue;
                        ProtectPath(hint);
                        details.Add("対象：空欄"+(string.IsNullOrEmpty(hint)?"":"（保存パス "+hint+"）"));
                        warning=string.IsNullOrEmpty(hint)?"対象が未設定です。":"対象が空欄です。保存パスを確認してください。";
                    }
                    var subs=cfg.FindProperty("SubTargetAvatars");
                    var paths=cfg.FindProperty("SubTargetAvatarPaths");
                    if(subs==null || !subs.isArray || paths==null || !paths.isArray)
                    {warning="追加対象の形式を確認できません。";return null;}
                    int missing=0;
                    for(int i=0;i<subs.arraySize;i++)
                    {
                        var sub=subs.GetArrayElementAtIndex(i).objectReferenceValue as Component;
                        string label="追加対象 #"+(i+1)+"：";
                        if(sub && Gate.Avatar.IsInstanceOfType(sub) && ids.TryGetValue(sub,out var sn))
                        {
                            owners.Add(sn.owner);details.Add(label+Analyzer.Label(sub.transform));
                        }
                        else
                        {
                            string hint=i<paths.arraySize?paths.GetArrayElementAtIndex(i).stringValue:"";
                            details.Add(label+"空欄"+(string.IsNullOrEmpty(hint)?"":"（保存パス "+hint+"）"));
                            missing++;
                        }
                    }
                    if(missing>0 || paths.arraySize>subs.arraySize)
                    {
                        for(int i=0;i<paths.arraySize;i++)ProtectPath(paths.GetArrayElementAtIndex(i).stringValue);
                        warning+=(missing>0?" 追加対象の空欄 "+missing+" 件。":" 追加対象に保存パスだけが残っています。");
                    }
                    for(int i=subs.arraySize;i<paths.arraySize;i++)
                        details.Add("追加対象 #"+(i+1)+"：保存パス "+paths.GetArrayElementAtIndex(i).stringValue);
                    CheckSlots(cfg,"AdditionalSkinnedMeshes","AdditionalSkinnedMeshPaths","追加メッシュ",details,ref warning);
                    CheckSlots(cfg,"AdditionalToggleObjects","AdditionalToggleObjectPaths","切替対象",details,ref warning);
                    CheckSlots(cfg,"AdditionalTransformObjects","AdditionalTransformObjectPaths","移動対象",details,ref warning);
                    CheckSlots(cfg,"ContactReceivers","ContactReceiverPaths","接触判定",details,ref warning);
                    if((cfg.FindProperty("UseBlinkClip")?.boolValue==true && !cfg.FindProperty("BlinkClip")?.objectReferenceValue) ||
                        (cfg.FindProperty("UseMouthMorphCancelClip")?.boolValue==true && !cfg.FindProperty("MouthMorphCancelClip")?.objectReferenceValue))
                    {
                        if(warning=="")warning="有効な設定のクリップが空欄です。";
                        details.Add("まばたき・口の補正クリップを確認してください。");
                    }
                    return target;
                }
            }
        }
        void Classify()
        {
            var pairs=new Dictionary<RootRecord,RootRecord>();
            var faces=ids.Keys.OfType<Component>().Where(x=>x.GetType().FullName==LauncherType).ToArray();
            var grouped=faces.GroupBy(x=>ids[x].owner).ToDictionary(x=>x.Key,x=>x.ToArray());
            Helpers=faces.Length;
            foreach(var launcher in faces)
            {
                var helper=ids[launcher].owner;
                var owners=new HashSet<RootRecord>();
                var details=new List<string>();
                RootRecord target=null;
                string warning;
                try {target=InspectFace(launcher,helper,owners,details,out warning);}
                catch(Exception e) when(scoped && !(e is OperationCanceledException))
                {warning="FaceEmoの設定を検査できません: "+e.GetType().Name;}
                if(scoped)
                {
                    if(!faceOwners.TryGetValue(helper,out var known))faceOwners[helper]=known=new HashSet<RootRecord>();
                    known.UnionWith(owners);
                }
                string description=string.Join("\n",details);
                bool shared=owners.Count>1;
                bool direct=target!=null && target==helper;
                var involved=links.Where(x=>x.from==helper || x.to==helper).ToArray();
                bool canJoin=target!=null && !direct && target.descriptors==1 &&
                    grouped[helper].Length==1 && IsSimpleHelper(helper) &&
                    involved.Any(x=>x.from==helper && x.to==target) &&
                    involved.All(x=>(scoped && x.to==helper) || (x.from==helper && x.to==target));
                if(grouped[helper].Length>1)warning="同じ親に複数の設定があります。";
                if(helper.errors.Count>0 && warning=="")warning=helper.errors.First();
                if(shared)Shared++;
                if(warning.Length!=0)
                {
                    Review++;
                    helper.Error("FaceEmo：対象または設定を要確認");
                    foreach(var item in owners)item.Error("FaceEmo：対象または設定を要確認");
                    Note(launcher.gameObject,"FaceEmo ・ 要確認",warning+" 自動で付け替えません。",true,description);
                }
                else if(shared)
                {
                    helper.Error("FaceEmo：複数の対象で共有");
                    foreach(var item in owners)item.Error("FaceEmo：共有のため分けずに保持");
                    Note(launcher.gameObject,$"FaceEmo ・ {owners.Count} 体で共有","全員を同じシーンに残します。",false,description);
                }
                else if(canJoin)
                {
                    pairs.Add(helper,target);
                    target.companions.Add(helper);
                    Note(launcher.gameObject,"FaceEmo ・ "+target.name,"専用設定です。分割時も一緒に保ちます。",false,description);
                }
                else if(direct)
                    Note(launcher.gameObject,"FaceEmo ・ "+target.name,"アバター内の設定です。",false,description);
                else
                {
                    Review++;helper.Error("FaceEmo：他の参照もあります。");
                    Note(launcher.gameObject,"FaceEmo ・ 別の参照あり","ほかの設定とつながっています。分けずに残します。",true,description);
                }
            }
            foreach(var x in links)
            {
                if(pairs.TryGetValue(x.from,out var target) && target==x.to)continue;
                if(grouped.ContainsKey(x.from))
                {
                    x.from.Error("FaceEmo：対象と分けずに保持");
                    x.to.Error("FaceEmo："+x.from.name+" と一緒に保持");
                }
                else
                {
                    x.from.Error("参照先: "+x.to.name+" / "+x.property);
                    if(!scoped)x.to.Error("参照元: "+x.from.name+" / "+x.property);
                }
            }
            notices.Sort((a,b)=>b.review.CompareTo(a.review));
        }
    }
}
