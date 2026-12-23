using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal sealed class Report
    {
        internal int Scenes, Objects, Missing, Broken, Unknown, TextureCount, Active;
        internal int Loaded => Avatars.Count;
        internal long SceneBytes, Memory=-1, UnityBytes=-1, TextureBytes;
        // Some Mono players return 0 for WorkingSet64 without throwing.
        internal static long Physical(Process p)
        {
            try { p.Refresh(); long n=p.WorkingSet64; return n>0?n:-1; }
            catch(Exception){return -1;}
        }
        internal static long Allocated()
        {
            try { long n=Profiler.GetTotalAllocatedMemoryLong();return n>0?n:-1; }
            catch(Exception){return -1;}
        }
        internal double AnalysisMs;
        internal readonly List<SceneMap> Maps=new List<SceneMap>();
        internal readonly List<Component> Avatars=new List<Component>();
        internal readonly List<string> Problems=new List<string>();
        internal readonly List<string> Lines=new List<string>();
        internal readonly List<string> SceneNames=new List<string>();
        internal readonly Dictionary<Texture,long> Textures=new Dictionary<Texture,long>();
        internal readonly Dictionary<Mesh,long> Triangles=new Dictionary<Mesh,long>();
        internal readonly Dictionary<Material,int> Materials=new Dictionary<Material,int>();
        internal readonly Dictionary<Shader,int> Shaders=new Dictionary<Shader,int>();
        internal string Advice => Gate.Avatar==null ? "SDKが未導入か読込に失敗。アバター数は判定できません。" :
             Missing+Broken>0 ? "参照の欠損を先に確認してください。解析だけでは自動修復しません。" :
             Loaded>1 ? "非表示のアバターも読み込まれています。安全に分けられる個体から、個別シーンを開いてみてください。" :
             "読込数以外の負荷もあります。大きいテクスチャと直近の待ち時間を順に確認してください。";
        internal string Counts => Gate.Avatar==null ? "読込 不明（SDKなし）" : $"読込 {Loaded} 体  /  有効 {Active} 体";

        internal void Issue(string reason)
        {
            if(Problems.Count<200) Problems.Add(reason);
        }
    }

    internal static class LogTimes
    {
        const int Tail=4*1024*1024;
        static readonly (string,Regex)[] Rules={
            ("取込を含む更新",R(@"Asset Pipeline Refresh.*?[Tt]otal:\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("スクリプトコンパイル",R(@"Script compilation time:\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("Domain Reload",R(@"Domain Reload Profiling:\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("Playモード移行",R(@"Enter Play Mode(?: time)?:\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("NDMF",R(@"\bNDMF\b.{0,90}?\b(?:took|finished in|completed in)\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("アバタービルド",R(@"(?:Avatar build|Build avatar)\s*(?:took|finished in|completed in|time:)\s*([0-9.]+)\s*(ms|seconds?|s)\b")),
            ("Shader（直近1処理）",R(@"finished in ([0-9.]+) (seconds?)\. Local cache hits "))
        };
        static Regex R(string pattern)=>new Regex(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));
        internal static string Read(string path,long start,out bool partial)
        {
            partial=false;
            if(string.IsNullOrEmpty(path)||!File.Exists(path)) return "";
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if(start>f.Length) return "";
                long pos=Math.Max(Math.Max(start,0),f.Length-Tail);
                partial=pos>Math.Max(start,0);
                f.Position=pos;
                int length=(int)(f.Length-pos);
                using(var r=new BinaryReader(f))
                {
                    var txt=Encoding.UTF8.GetString(r.ReadBytes(Math.Min(length,Tail)));
                    if(partial){int i=txt.IndexOf('\n');return i<0?"":txt.Substring(i+1);}
                    return txt;
                }
            }
        }

        internal static IEnumerable<string> Parse(string txt)
        {
            var latest=new Dictionary<string,double>();
            using(var r=new StringReader(txt))
            {
                string s;
                while((s=r.ReadLine())!=null)
                {
                    if(s.Length>4096 || s.Length<10) continue;
                    foreach(var rule in Rules)
                    {
                        var m=rule.Item2.Match(s);
                        if(m.Success && double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,
                               CultureInfo.InvariantCulture,out var value) && value>=0 && !double.IsInfinity(value))
                            latest[rule.Item1]=value*(m.Groups[2].Value.Equals("ms",StringComparison.OrdinalIgnoreCase)?1:1000);
                    }
                }
            }
            foreach(var rule in Rules)
                yield return rule.Item1+"　"+(latest.TryGetValue(rule.Item1,out var ms)?$"{ms:F1} ms（ログ）":"未取得");
        }
    }

    internal static class Analyzer
    {
        internal static int Scans {get;private set;}
        internal static Component[] Descriptors(GameObject g) => Gate.Avatar==null ? Array.Empty<Component>() :
            g.GetComponentsInChildren(Gate.Avatar,true).Where(c=>c && !Transient(c.gameObject)).ToArray();
        internal static bool Transient(GameObject g) => (g.hideFlags&HideFlags.DontSaveInEditor)!=0;
        internal static string Label(Transform t)
        {
            var a=new Stack<string>();
            while(t!=null) { a.Push(t.name+"["+t.GetSiblingIndex()+"]"); t=t.parent; }
            return string.Join("/",a);
        }

        internal static void Visit(Object obj,Action<SerializedProperty> callback)
        {
            using(var so=new SerializedObject(obj))
            using(var p=so.GetIterator())
            {
                HashSet<long> seen=null; int n=0;
                bool descend=true;
                while(p.Next(descend))
                {
                    Gate.Need(++n<1500000,"1コンポーネントの項目数が上限を超えています。");
                    callback(p);
                    descend=p.propertyType==SerializedPropertyType.Generic;
                    if(p.propertyType==SerializedPropertyType.ManagedReference)
                    {
                        if(seen==null) seen=new HashSet<long>();
                        descend=p.managedReferenceId>=0 && seen.Add(p.managedReferenceId);
                    }
                }
            }
        }

        static void Count<T>(Dictionary<T,int> d,T key)
        {
            d.TryGetValue(key,out var n); d[key]=n+1;
        }

        static void Inspect(Report r,Component comp,bool deep)
        {
            if(comp is Renderer renderer)
            {
                foreach(var mat in renderer.sharedMaterials)
                {
                    if(!mat) continue;
                    Count(r.Materials,mat);
                    if(mat.shader) Count(r.Shaders,mat.shader);
                    else {r.Broken++;r.Issue("Shaderなし: "+mat.name);}
                }
            }
            Mesh mesh=comp is SkinnedMeshRenderer smr?smr.sharedMesh:(comp as MeshFilter)?.sharedMesh;
            if(mesh && !r.Triangles.ContainsKey(mesh))
            {
                long tris=0;
                for(int i=0;i<mesh.subMeshCount;i++)
                    if(mesh.GetTopology(i)==MeshTopology.Triangles) tris+=mesh.GetIndexCount(i)/3;
                r.Triangles.Add(mesh,tris);
            }
            if(!deep) return;
            Visit(comp,p=>{
                if(p.propertyType==SerializedPropertyType.ObjectReference &&
                   !p.objectReferenceValue && p.objectReferenceInstanceIDValue!=0)
                {
                    r.Broken++;
                    r.Issue("参照切れ: "+Label(comp.transform)+"  "+comp.GetType().Name+"."+p.propertyPath);
                }
            });
        }

        internal static Report Scan(bool deep)
        {
            Gate.EditorReady();Scans++;
            var sw=Stopwatch.StartNew();
            var r=new Report();
            r.UnityBytes=Report.Allocated();
            try { using(var proc=Process.GetCurrentProcess()) r.Memory=Report.Physical(proc); }
            catch(Exception) { r.Issue("プロセスの使用量は未取得"); }
            var roots=new List<GameObject>();
            foreach(var s in Gate.Loaded())
            {
                r.Scenes++;
                long n=File.Exists(s.path)?new FileInfo(s.path).Length:-1;
                r.SceneBytes+=Math.Max(0,n);
                r.SceneNames.Add((s.isDirty?"未保存変更あり　":"")+(s.path==""?"新規":s.path)+"   "+Store.Bytes(n));
                roots.AddRange(s.GetRootGameObjects().Where(g=>!Transient(g)));
                if(deep && Gate.Avatar!=null)
                {
                    try
                    {
                        var map=SceneMap.Read(s,true);
                        foreach(var reason in map.stops)r.Issue("分割保留: "+reason);
                        foreach(var row in map.Avatars.Where(x=>!x.Eligible))
                            foreach(var issue in row.errors)r.Issue("#"+(row.order+1)+" "+row.name+" / "+issue);
                        // The interactive view needs links to the authoring objects, not the
                        // verification hashes or every component. Split always rescans.
                        map.roots.Clear();r.Maps.Add(map);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception e)
                    {
                        r.Unknown++;r.Issue("参照を確認できません: "+s.name+" / "+e.GetBaseException().Message);
                    }
                }
            }
            for(int i=0;i<roots.Count;i++)
            {
                var root=roots[i];
                Gate.Tick("読込中のシーンを診断",root.name,i,roots.Count);
                r.Avatars.AddRange(Descriptors(root));
                foreach(var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if(Transient(t.gameObject)) continue;
                    r.Objects++;
                    if((r.Objects&255)==0) Gate.Tick("診断中",r.Objects+" オブジェクト",i,roots.Count);
                    foreach(var c in t.GetComponents<Component>())
                    {
                        if(!c){r.Missing++;r.Issue("Missing Script: "+Label(t));continue;}
                        try{Inspect(r,c,deep);}
                        catch(Exception e){r.Unknown++;r.Issue("読取不能: "+Label(t)+" "+c.GetType().Name+" "+e.GetType().Name);}
                    }
                }
            }
            r.Active=r.Avatars.Count(c=>c.gameObject.activeInHierarchy);
            foreach(var t in Resources.FindObjectsOfTypeAll<Texture>())
            {
                if(!t)continue;
                long n=Profiler.GetRuntimeMemorySizeLong(t);
                if(n<=0) continue;
                r.Textures[t]=n; r.TextureBytes+=n;
            }
            r.TextureCount=r.Textures.Count;
            r.Lines.Add($"{r.Scenes} シーン　保存済みサイズ合計 {Store.Bytes(r.SceneBytes)}　{r.Objects:N0} オブジェクト");
            r.Lines.AddRange(r.SceneNames);
            r.Lines.Add($"Editorの物理メモリ（診断開始時）　{Store.Bytes(r.Memory)}");
            r.Lines.Add($"Unity内部の割当量（別指標・加算不可）　{Store.Bytes(r.UnityBytes)}");
            r.Lines.Add($"テクスチャ（推定、Editor分含む計測可能なもの）　{r.TextureCount:N0} 件　{Store.Bytes(r.TextureBytes)}");
            r.Lines.Add($"Missing Script {r.Missing}　参照切れ {(deep?r.Broken.ToString():"詳細診断時のみ")}　判定不能 {r.Unknown}");
            r.Lines.Add("大きいテクスチャ上位 8（VRAM占有量ではありません）");
            r.Lines.AddRange(r.Textures.OrderByDescending(x=>x.Value).Take(8).Select(x=>$"{Store.Bytes(x.Value)}　{x.Key.name}　{x.Key.width}×{x.Key.height}"));
            r.Lines.Add("メッシュ上位 8（三角形面数。ユニークメッシュ単位）");
            r.Lines.AddRange(r.Triangles.OrderByDescending(x=>x.Value).Take(8).Select(x=>$"{x.Value:N0} △　{x.Key.name}"));
            r.Lines.Add("マテリアル上位 8（参照スロット数。描画時間ではありません）");
            r.Lines.AddRange(r.Materials.OrderByDescending(x=>x.Value).Take(8).Select(x=>$"{x.Value} 件　{x.Key.name}"));
            r.Lines.Add($"シェーダー全 {r.Shaders.Count} 種（参照数順）");
            r.Lines.AddRange(r.Shaders.OrderByDescending(x=>x.Value).Select(x=>$"{x.Value} 件　{x.Key.name}"));
            r.Lines.Add("直近のログ（末尾最大4 MiB。重複あり、合算不可）");
            try{r.Lines.AddRange(LogTimes.Parse(LogTimes.Read(Application.consoleLogPath,0,out _)));}
            catch(Exception){r.Lines.Add("ログを読み取れません。手動でEditor.logを確認してください。");}
            r.Lines.Add("個別拡張の時間・動的参照は専用ログがない限り未取得。");
            sw.Stop();r.AnalysisMs=sw.Elapsed.TotalMilliseconds;
            return r;
        }
    }
}
