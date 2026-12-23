using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    // Port of the existing MeroTools ShaderPrecompiler strategy. No SDK references,
    // no global shader settings, no avatar selection, no writes to scene objects.
    internal sealed class ShaderCandidate
    {
        internal string path,name,guid,reason;
        internal bool selected;
    }

    [Serializable] internal sealed class ShaderRow
    {
        public string name;
        public long local,remote,compiled;
        public double seconds;
        public string Rate => local+remote+compiled>0
            ? ((local+remote)*100.0/(local+remote+compiled)).ToString("F1")+"%" : "不明";
    }

    [Serializable] internal sealed class WarmResult
    {
        public string utc,unity,state;
        public int assets,finished;
        public long wallMs;
        public bool partial;
        public List<ShaderRow> rows=new List<ShaderRow>();
        public string Summary
        {
            get
            {
                string s=state+"　"+finished+"/"+assets+" 件　実時間 "+(wallMs/1000.0).ToString("F2")+" 秒";
                if(partial)return s+"　ログ欠損・全体再利用率不明";
                if(rows.Count==0)return s+"　ログの再利用率は未取得";
                var total=new ShaderRow {local=rows.Sum(x=>x.local),remote=rows.Sum(x=>x.remote),compiled=rows.Sum(x=>x.compiled)};
                return s+$"　ログ再利用 {total.Rate}　新規 {total.compiled:N0}";
            }
        }
    }

    [Serializable] internal sealed class ShaderHistory
    {
        public int version=1;
        public List<WarmResult> runs=new List<WarmResult>();
        internal static ShaderHistory Read()
        {
            var h=Store.Read<ShaderHistory>("shader-history.json");
            Gate.Need(h.version==1 && h.runs!=null && h.runs.All(x=>x!=null && x.rows!=null &&
                x.rows.All(y=>y!=null && y.local>=0 && y.remote>=0 && y.compiled>=0 && y.seconds>=0)),
                "事前コンパイル履歴が不正です。");
            return h;
        }
        internal void Add(WarmResult result)
        {
            runs.Insert(0,result);runs=runs.Take(30).ToList();
            Store.Save("shader-history.json",this);
        }
    }

    internal static class Warmup
    {
        static readonly HashSet<string> Allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "ltspass_opaque","ltspass_transparent","ltspass_cutout",
            "lts","lts_o","lts_trans","lts_trans_o","lts_cutout","lts_cutout_o",
            "lts_onetrans","lts_onetrans_o","lts_twotrans","lts_twotrans_o"
        };
        static bool SupportedName(string n)=> n=="lilToon" || n.StartsWith("Hidden/lilToon",StringComparison.Ordinal) ||
            n.StartsWith("Hidden/ltspass_",StringComparison.Ordinal) ||
            n.StartsWith("Hidden/ClothGrab/lilToon/",StringComparison.Ordinal) ||
            n.StartsWith("ClothGrab/lilToon/",StringComparison.Ordinal) || n.StartsWith("_lil/",StringComparison.Ordinal);
        static bool IsShader(string path) => !string.IsNullOrEmpty(path) &&
            (path.StartsWith("Assets/",StringComparison.Ordinal) || path.StartsWith("Packages/",StringComparison.Ordinal)) &&
            (path.EndsWith(".shader",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lilcontainer",StringComparison.OrdinalIgnoreCase));
        internal static List<ShaderCandidate> Find(bool presets)
        {
            Gate.EditorReady();
            var sources=new Dictionary<string,string>(StringComparer.Ordinal);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var garment=Gate.Find("ClothGrab.ClothGrabGarment");
            bool hasGrab=false;
            void Add(string path,string info)
            {
                if(!IsShader(path))return;
                seen.Add(Path.GetFileNameWithoutExtension(path));
                if(!sources.ContainsKey(path))sources[path]=info;
            }
            foreach(var s in Gate.Loaded())
            {
                foreach(var root in s.GetRootGameObjects())
                {
                    if(garment!=null && root.GetComponentInChildren(garment,true))hasGrab=true;
                    foreach(var r in root.GetComponentsInChildren<Renderer>(true))
                        foreach(var m in r.sharedMaterials)
                            if(m && m.shader)Add(AssetDatabase.GetAssetPath(m.shader),"Renderer");
                }
                if(s.path!="" && !s.isDirty)
                    foreach(var p in AssetDatabase.GetDependencies(s.path,true))Add(p,"保存済みシーンの依存");
            }
            if(presets || hasGrab)
            {
                string[] paths=AssetDatabase.GetAllAssetPaths();
                for(int i=0;i<paths.Length;i++)
                {
                    if(i%1000==0)Gate.Tick("Shader候補の検索","導入済みの基本系列",i,paths.Length);
                    string p=paths[i];
                    if(!IsShader(p) || sources.ContainsKey(p))continue;
                    string stem=Path.GetFileNameWithoutExtension(p);
                    if(!Allowed.Contains(stem))continue;
                    bool pair=hasGrab && seen.Contains(stem) && p.IndexOf("clothgrab",StringComparison.OrdinalIgnoreCase)>=0;
                    if(!pair && !presets)continue;
                    var shader=AssetDatabase.LoadAssetAtPath<Shader>(p);
                    if(shader && SupportedName(shader.name))sources[p]=pair?"ClothGrab対応候補":"追加の基本系列";
                }
            }
            var list=new List<ShaderCandidate>();
            foreach(var kv in sources)
            {
                var shader=AssetDatabase.LoadAssetAtPath<Shader>(kv.Key);
                if(!shader)continue;
                string guid=AssetDatabase.AssetPathToGUID(kv.Key);
                if(!Store.IsGuid(guid))continue;
                list.Add(new ShaderCandidate {name=shader.name,path=kv.Key,guid=guid,reason=kv.Value,
                    selected=Allowed.Contains(Path.GetFileNameWithoutExtension(kv.Key)) && SupportedName(shader.name)});
            }
            return list.OrderByDescending(x=>x.selected).ThenBy(x=>x.path,StringComparer.Ordinal).ToList();
        }

        static readonly Regex Result=new Regex(
            @"finished in ([0-9]+(?:\.[0-9]+)?) seconds?\.\s+Local cache hits (\d+).*?remote cache hits (\d+).*?compiled (\d+) variants",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));

        internal static List<ShaderRow> Parse(string text)
        {
            var rows=new Dictionary<string,ShaderRow>();
            string name=null;
            const string start="Compiling shader \"";
            using(var sr=new StringReader(text))
            {
                while(sr.ReadLine() is string line)
                {
                    if(line.Length>4096){name=null;continue;}
                    if(line.StartsWith(start,StringComparison.Ordinal))
                    {
                        int end=line.IndexOf('"',start.Length);
                        name=end>start.Length ? line.Substring(start.Length,end-start.Length) : null;
                        continue;
                    }
                    if(name==null || line.IndexOf("finished in",StringComparison.OrdinalIgnoreCase)<0)continue;
                    var m=Result.Match(line);
                    string key=name; name=null;
                    if(!m.Success || !double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double seconds)
                        || double.IsInfinity(seconds) || !int.TryParse(m.Groups[2].Value,out int local) ||
                        !int.TryParse(m.Groups[3].Value,out int remote) || !int.TryParse(m.Groups[4].Value,out int fresh))continue;
                    if(!rows.TryGetValue(key,out var row))rows[key]=row=new ShaderRow {name=key};
                    row.local+=local;row.remote+=remote;row.compiled+=fresh;row.seconds+=seconds;
                }
            }
            return rows.Values.OrderByDescending(x=>x.seconds).ToList();
        }

        static long LogOffset(string p,out byte[] marker)
        {
            marker=null;
            try
            {
                if(string.IsNullOrEmpty(p)||!File.Exists(p))return -1;
                using(var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                {
                    long offset=f.Length;
                    f.Position=Math.Max(0,offset-128);
                    using(var b=new BinaryReader(f))marker=b.ReadBytes((int)(offset-f.Position));
                    return offset;
                }
            }
            catch(IOException){return -1;}
            catch(UnauthorizedAccessException){return -1;}
        }

        static void Collect(WarmResult r,string path,long offset,byte[] bytes)
        {
            r.partial=true;
            try
            {
                if(offset<0 || bytes==null || !File.Exists(path))return;
                using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                {
                    if(f.Length<offset)return;
                    f.Position=offset-bytes.Length;
                    using(var b=new BinaryReader(f))if(!b.ReadBytes(bytes.Length).SequenceEqual(bytes))return;
                }
                string log=LogTimes.Read(path,offset,out var partial);
                r.rows=Parse(log);
                int headings=log.Split(new[]{"Compiling shader \""},StringSplitOptions.None).Length-1;
                r.partial=partial || (headings>0 && Result.Matches(log).Count!=headings);
            }
            catch(Exception){r.partial=true;}
        }

        internal static WarmResult Build(IEnumerable<ShaderCandidate> selection,Func<int,bool> cancel=null)
        {
            Gate.Clean();
            Gate.Need(EditorUserBuildSettings.activeBuildTarget==BuildTarget.StandaloneWindows64,
                "この機能はWindows 64bit向けの編集状態でのみ実行できます。");
            var request=selection.Where(x=>x.selected).GroupBy(x=>x.guid).Select(g=>g.First()).ToArray();
            Gate.Need(request.Length>0 && request.Length<=32,"1～32件だけを選択してください。");
            foreach(var a in request)
            {
                Gate.Need(Store.IsGuid(a.guid) && IsShader(a.path) && AssetDatabase.GUIDToAssetPath(a.guid)==a.path &&
                    AssetDatabase.LoadAssetAtPath<Shader>(a.path)?.name==a.name,"対象が変わりました。再検索してください。");
            }
            var prior=ShaderHistory.Read();
            var r=new WarmResult {utc=Store.Utc,unity=Application.unityVersion,state="失敗",assets=request.Length};
            string job=Store.Id(),path=Application.consoleLogPath;
            long offset=LogOffset(path,out var marker);
            var sw=Stopwatch.StartNew();
            try
            {
                for(int i=0;i<request.Length;i+=3)
                {
                    Gate.Clean();
                    var chunk=request.Skip(i).Take(3).ToArray();
                    if(Gate.Progress("Shaderを事前準備（組の間で中止可能）",chunk[0].name,i,request.Length)||
                        (cancel!=null && cancel(i))){r.state="中断";return r;}
                    string dir="Temp/MeroToolsPM/"+job+"/"+i;
                    var output=Store.PathIn(dir,"Temp");
                    Gate.Need(!Directory.Exists(output),"同名の処理場所が存在します。中止しました。");
                    Directory.CreateDirectory(output);
                    var build=new AssetBundleBuild {assetBundleName="meropm_shaders",assetNames=chunk.Select(x=>x.path).ToArray()};
                    var manifest=BuildPipeline.BuildAssetBundles(dir,new[]{build},
                        BuildAssetBundleOptions.UncompressedAssetBundle|BuildAssetBundleOptions.StrictMode,BuildTarget.StandaloneWindows64);
                    Gate.Need(manifest && manifest.GetAllAssetBundles().Contains(build.assetBundleName),
                        "Bundleの作成に失敗しました。Consoleで対象Shaderを確認してください。");
                    r.finished+=chunk.Length;
                }
                r.state="準備完了";return r;
            }
            finally
            {
                sw.Stop();r.wallMs=sw.ElapsedMilliseconds;
                Collect(r,path,offset,marker);
                prior.Add(r);
            }
        }
    }
}