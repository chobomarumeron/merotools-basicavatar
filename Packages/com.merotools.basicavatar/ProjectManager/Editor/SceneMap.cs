using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal sealed class RootRecord
    {
        internal GameObject root;
        internal int order, descriptors, external, prefabs, overrides, components;
        internal string key,name,hash;
        internal bool selected;
        internal int localData;
        internal readonly List<RootRecord> companions=new List<RootRecord>();
        internal readonly List<RootRecord> outbound=new List<RootRecord>();
        internal RootRecord[] Bundle => companions.Append(this).OrderBy(x=>x.order).ToArray();
        internal readonly List<string> errors=new List<string>();
        internal readonly Dictionary<string,string> parts=new Dictionary<string,string>();
        internal bool Eligible => descriptors==1 && errors.Count==0;

        internal void Error(string reason)
        {
            if(errors.Count<10 && !errors.Contains(reason))errors.Add(reason);
        }
        internal void Compare(RootRecord other)
        {
            if(hash==other.hash && descriptors==other.descriptors && prefabs==other.prefabs &&
               overrides==other.overrides && external==other.external && components==other.components && localData==other.localData)return;
            string at=parts.Keys.Union(other.parts.Keys).FirstOrDefault(k=>
                !parts.TryGetValue(k,out string a) || !other.parts.TryGetValue(k,out string b) || a!=b);
            throw new InvalidOperationException("保存内容に差: "+name+"  "+(at??"構成または参照数")+
                "。新しいシーンは登録しません。");
        }
    }

    // Compare content rather than object instance numbers, which change on load.
    // Root-local paths use sibling and component positions, never names.
    internal sealed partial class SceneMap
    {
        struct Node {internal RootRecord owner;internal string key;}
        internal readonly List<RootRecord> roots=new List<RootRecord>();
        internal readonly List<string> stops=new List<string>();
        readonly Dictionary<Object,Node> ids=new Dictionary<Object,Node>();
        internal string path,guid,fileHash,metaHash;
        Dictionary<string,string> comparedAssets;
        // Only the original full-scene tool requires a completely clean scene.
        // Candidate copies do not alter or save any unselected root.
        internal bool scoped;
        void RootStop(RootRecord r,string reason)
        {
            if(scoped)r.Error(reason);
            else Stop(reason);
        }
        internal RootRecord At(int order)
        {
            Gate.Need(order>=0 && order<roots.Count,"対象ルートが見つかりません。もう一度確認してください。");
            return roots[order];
        }
        internal void MatchBundle(RootRecord expected)
        {
            var actual=At(expected.order);
            Gate.Need(actual.Eligible,"分割可否が変わりました: "+actual.name+" "+string.Join(" / ",actual.errors.Take(2)));
            Gate.Need(expected.Bundle.Select(r=>r.order).SequenceEqual(actual.Bundle.Select(r=>r.order)),
                "一緒にコピーする設定が変わりました。再チェックしてください。");
            foreach(var part in expected.Bundle)MatchRoot(part);
        }
        internal void MatchRoot(RootRecord expected)
        {
            var actual=At(expected.order);
            expected.Compare(actual);
            Gate.Need(expected.outbound.Select(r=>r.order).SequenceEqual(actual.outbound.Select(r=>r.order)),
                "参照先が変わりました: "+expected.name);
        }
        string Original(string value) => comparedAssets!=null && value!=null && comparedAssets.TryGetValue(value,out string old)?old:value;
        internal IEnumerable<RootRecord> Avatars=>roots.Where(r=>r.descriptors>0);
        internal IEnumerable<RootRecord> Selected=>Avatars.Where(r=>r.selected && r.Eligible);
        internal int Count => Selected.Count();

        void Stop(string reason)
        {
            if(stops.Count<15 && !stops.Contains(reason))stops.Add(reason);
        }
        static void Add(StringBuilder b,string input)
        {
            if(input==null){b.Append("-1:");return;}
            b.Append(input.Length).Append(':').Append(input);
        }
        static string Hash(string s)
        {
            using(var sha=SHA256.Create())return Store.Hex(sha.ComputeHash(Store.Utf8.GetBytes(s)));
        }

        void Index(RootRecord r,Transform node,string key)
        {
            if(Analyzer.Transient(node.gameObject)) RootStop(r,"一時オブジェクトが含まれています: "+r.name);
            ids[node.gameObject]=new Node{owner=r,key=key+"/go"};
            var components=node.GetComponents<Component>();
            for(var i=0;i<components.Length;i++)
            {
                var c=components[i];
                if(!c){r.Error("Missing Script");RootStop(r,"Missing Scriptがあり逆参照を保証できません: "+r.name+" "+key);continue;}
                if((c.hideFlags&HideFlags.DontSaveInEditor)!=0) RootStop(r,"保存対象外のコンポーネント: "+r.name+" "+key);
                ids[c]=new Node {owner=r,key=key+"/"+i+":"+c.GetType().FullName};
                r.components++;
            }
            for(int i=0;i<node.childCount;i++)Index(r,node.GetChild(i),key+"."+i);
        }

        string Ref(RootRecord r,Object o,string where)
        {
            if(!o)return "null";
            if(ids.TryGetValue(o,out var n))
            {
                if(n.owner==r)return "local:"+n.key;
                r.external++; if(!scoped)n.owner.external++;
                links.Add(new Connection{from=r,to=n.owner,property=where});
                r.outbound.Add(n.owner);
                return "external:"+n.owner.name+":"+n.key;
            }
            if(o is ScriptableObject data && IsEmbedded(data))
                return RegisterEmbedded(data,r,where);
            if(EditorUtility.IsPersistent(o) &&
               AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o,out string guid,out long local) && Store.IsGuid(guid))
            {
                if(guid==this.guid)RootStop(r,"元シーン自体への参照: "+r.name+" "+where);
                return "asset:"+Original(guid)+":"+local;
            }
            r.Error("解決不能な参照: "+where);
            RootStop(r,"永続化できない参照: "+r.name+" "+where);
            return "unknown";
        }

        void Prefab(RootRecord r,GameObject g,StringBuilder text)
        {
            var status=PrefabUtility.GetPrefabInstanceStatus(g);
            if(status!=PrefabInstanceStatus.NotAPrefab && status!=PrefabInstanceStatus.Connected)
            {r.Error("Prefab接続が不完全");RootStop(r,"Prefabの接続切れ: "+r.name);}
            Add(text,status.ToString());
            if(!PrefabUtility.IsAnyPrefabInstanceRoot(g))return;
            r.prefabs++;
            Add(text,Original(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(g)));
            // The outermost instance owns the complete override list, including nested ones.
            if(PrefabUtility.GetOutermostPrefabInstanceRoot(g)!=g)return;
            var mods=PrefabUtility.GetPropertyModifications(g)??Array.Empty<PropertyModification>();
            var entries=new List<string>();
            Object rootSource=PrefabUtility.GetCorrespondingObjectFromSource(g.transform);
            foreach(var m in mods)
            {
                if(m==null || !m.target)
                {r.Error("参照のないPrefab Override");RootStop(r,"変更元を特定できないOverride: "+r.name);continue;}
                if(g==r.root && m.target==rootSource && m.propertyPath=="m_RootOrder")continue;
                var b=new StringBuilder();
                Add(b,Ref(r,m.target,"Prefab"));Add(b,m.propertyPath);Add(b,m.value);
                Add(b,Ref(r,m.objectReference,"Override "+m.propertyPath));
                entries.Add(b.ToString());r.overrides++;
            }
            foreach(var s in entries.OrderBy(v=>v,StringComparer.Ordinal))Add(text,s);
        }

        void Inspect(Object o,Node n)
        {
            var r=n.owner;
            var b=new StringBuilder();
            Add(b,n.key);
            if(o is GameObject go)Prefab(r,go,b);
            if(o is GameObject || o is Component) Add(b,Ref(r,PrefabUtility.GetCorrespondingObjectFromSource(o),"Prefab元"));
            if((o is MonoBehaviour || o is ScriptableObject) && SerializationUtility.HasManagedReferencesWithMissingTypes(o))
                RootStop(r,"不明なSerializeReference型: "+r.name+" "+n.key);
            Analyzer.Visit(o,p=>{
                var k=p.propertyPath;
                // The editor's instance bookkeeping IDs are not stable. Prefab root/source
                // identity and every override are checked explicitly above instead.
                // VRC Dynamics Constraints also update internal execution-group cache indices in Edit Mode.
                if(k=="m_PrefabInstance" || k=="m_PrefabAsset" || k=="m_CorrespondingSourceObject" ||
                   (k=="m_RootOrder" && o==r.root.transform) ||
                   ((k=="cachedExecutionGroupIndex" || k=="latestValidExecutionGroupIndex") &&
                    o is Component && o.GetType().FullName!=null &&
                    o.GetType().FullName.StartsWith("VRC.SDK3.Dynamics.Constraint.",StringComparison.Ordinal)))return;
                Add(b,k);Add(b,p.type);
                switch(p.propertyType)
                {
                    case SerializedPropertyType.ObjectReference:
                        if(!p.objectReferenceValue && p.objectReferenceInstanceIDValue!=0)
                        {
                            RootStop(r,"参照切れ: "+r.name+" "+n.key+"."+k);
                            r.Error("参照切れ: "+n.key+"."+k);
                        }
                        Add(b,Ref(r,p.objectReferenceValue,n.key+"."+k));
                        break;
                    case SerializedPropertyType.ExposedReference:
                        RootStop(r,"解決できない外部参照: "+r.name+" "+n.key+"."+k);break;
                    case SerializedPropertyType.ManagedReference:
                        Add(b,p.managedReferenceFullTypename);Add(b,p.managedReferenceId.ToString());break;
                    case SerializedPropertyType.Generic:
                        if(p.isArray)Add(b,p.arraySize.ToString());
                        break;
                    case SerializedPropertyType.String:
                        // Hash all serialized strings, including pipeline identifiers; never log their values.
                        Add(b,p.stringValue);
                        if(k=="GUID" && o.GetType().FullName==FaceAnimation) CheckClip(r,p.stringValue,n.key);
                        break;
                    default:Add(b,p.contentHash.ToString());break;
                }
            });
            r.parts[n.key]=Hash(b.ToString());
        }

        internal static SceneMap Read(Scene s,bool progress=false,Dictionary<string,string> aliases=null,bool scoped=false,HashSet<int> onlyOrders=null)
        {
            Gate.Need(Gate.Avatar!=null,"VRChat Avatars SDKが必要です。");
            Gate.Need(s.isLoaded && !EditorSceneManager.IsPreviewScene(s),"通常のシーンが必要です。");
            var map=new SceneMap {path=s.path,comparedAssets=aliases,scoped=scoped};
            if(!string.IsNullOrEmpty(s.path))map.guid=Backups.SceneGuid(s.path);
            if(!scoped && EditorSceneManager.DetectCrossSceneReferences(s))map.Stop("別のシーンへの参照があります。");
            var top=s.GetRootGameObjects().OrderBy(g=>g.transform.GetSiblingIndex()).ToArray();
            HashSet<int> inspectSet=null;
            if(scoped && onlyOrders!=null) inspectSet=new HashSet<int>(onlyOrders);
            for(int i=0;i<top.Length;i++)
            {
                var g=top[i];var ds=Analyzer.Descriptors(g);
                var r=new RootRecord {root=g,order=i,name=g.name,key="root:"+i,descriptors=ds.Length};
                if(ds.Length>1)r.Error("同じ親の中に複数のDescriptorがあります");
                if(ds.Length==1 && ds[0].gameObject!=g)r.Error("親グループの中にあります");
                map.roots.Add(r);map.Index(r,g.transform,"root");
                if(inspectSet!=null && !inspectSet.Contains(i) &&
                   g.GetComponentsInChildren<MonoBehaviour>(true).Any(c=>c && c.GetType().FullName==LauncherType))
                    inspectSet.Add(i);
            }
            int num=0;
            // Discovery order is deterministic. Nodes are queued before traversing references:
            // cycles terminate and repeated links preserve their identity, not an instance ID.
            var work=map.pending;
            work.AddRange(map.ids
                .Where(p=>inspectSet==null || inspectSet.Contains(p.Value.owner.order))
                .OrderBy(p=>p.Value.owner.order).ThenBy(p=>p.Value.key,StringComparer.Ordinal));
            for(;num<work.Count;num++)
            {
                var pair=work[num];
                if(progress && (num%160)==0) Gate.Tick("参照と変更点を確認",pair.Value.owner.name,num,work.Count);
                try {map.Inspect(pair.Key,pair.Value);}
                catch(Exception e)
                {
                    var r=pair.Value.owner;
                    r.Error("比較不能: "+pair.Value.key);
                    map.RootStop(r,r.name+" "+pair.Value.key+" 判定不能: "+e.GetType().Name);
                }
            }
            map.Classify();
            // No need to keep a second copy of all scene objects in the window.
            work.Clear();map.ids.Clear();map.links.Clear();
            foreach(var r in map.roots)
            {
                r.hash=Hash(string.Join("",r.parts.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Value)));
                r.selected=r.Eligible;
            }
            return map;
        }

        internal static SceneMap Preflight(bool scoped=false,HashSet<int> onlyOrders=null)
        {
            Gate.Clean(allowAutoSave:scoped); Gate.Need(Gate.UserSceneCount==1,"分割するシーン1つだけを開いてください。");
            var s=SceneManager.GetActiveScene();
            var map=Read(s,true,scoped:scoped,onlyOrders:onlyOrders);
            map.fileHash=Store.Hash(Store.Asset(s.path));map.metaHash=Store.Hash(Store.Asset(s.path+".meta"));
            if(!map.Avatars.Any())map.Stop("ルートにアバターが見つかりません。");
            if(s.isDirty)map.Stop("確認中にシーンが変更されました。");
            return map;
        }

        internal void Verify(IEnumerable<RootRecord> expected,bool ignoreDefaultTools=false)
        {
            Gate.Need(stops.Count==0,"読み込んだコピーの再検査で停止: "+string.Join(" / ",stops.Take(2)));
            var rows=expected.ToArray();
            var actual=ignoreDefaultTools?roots.Where(r=>!Migration.IsDefaultSceneTool(r)).ToArray():roots.ToArray();
            Gate.Need(rows.Length==actual.Length,"ルート数が変わりました。自動登録は中止しました。");
            var original=new Dictionary<RootRecord,int>();
            for(int i=0;i<rows.Length;i++)original.Add(rows[i],i);
            for(int i=0;i<actual.Length;i++)
            {
                rows[i].Compare(actual[i]);
                // Reference identity cannot be inferred from display names, especially repeated avatar names.
                Gate.Need(rows[i].outbound.Count==actual[i].outbound.Count,"接続数が変わりました。登録しません。");
                for(int j=0;j<rows[i].outbound.Count;j++)
                    Gate.Need(original.TryGetValue(rows[i].outbound[j],out int target) &&
                        actual[i].outbound[j]==actual[target],"別の対象に参照が変わりました。登録しません。");
            }
        }
    }
}
