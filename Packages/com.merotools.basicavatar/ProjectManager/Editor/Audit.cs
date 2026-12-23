using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace MeroTools.ProjectManager
{
    internal sealed class AssetInfo
    {
        internal string path,guid,reason,duplicate;
        internal long length;
        internal bool generated;
        internal readonly List<string> owners=new List<string>();
        internal bool Candidate => string.IsNullOrEmpty(reason) && owners.Count==0;
    }

    internal sealed class Audit
    {
        internal readonly Dictionary<string,AssetInfo> assets=new Dictionary<string,AssetInfo>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> errors=new List<string>();
        internal int inspected,duplicates;
        internal long maxSavings;
        internal bool dirty,addressables;
        internal static bool Addressables(IEnumerable<string> paths) =>
            Gate.Find("UnityEditor.AddressableAssets.Settings.AddressableAssetSettings")!=null ||
            paths.Any(p=>p.StartsWith("Packages/com.unity.addressables/",StringComparison.OrdinalIgnoreCase) ||
                p.IndexOf("/AddressableAssetsData/",StringComparison.OrdinalIgnoreCase)>=0);
        static readonly HashSet<string> movable=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {".png",".tga",".jpg",".jpeg",".bmp",".exr",".wav",".ogg",".mp3"};
        static readonly string[] protectedNames={"resources","editor","editor default resources","streamingassets",
            "gizmos","plugins","standard assets","merotoolsworkspace","merotools","settings","vrcsdk","webgltemplates"};

        internal static string Restriction(string path)
        {
            if(string.IsNullOrEmpty(path) || !path.StartsWith("Assets/",StringComparison.Ordinal))return "管理領域の外";
            if(!movable.Contains(Path.GetExtension(path)))return "保護対象の形式";
            foreach(string part in path.ToLowerInvariant().Split('/'))
            {
                if(protectedNames.Contains(part) || part.StartsWith(".") || part.EndsWith("~") || part.Contains("addressabl") ||
                   part.Contains("generated") || part.Contains("ndmf") || part.Contains("packagecache") || part.Contains("shadercache") ||
                   part.Contains("assetbundle") || part.Contains("editoronly") || part.Contains("vrchat"))
                    return "特殊な読込先・生成資産";
            }
            return "";
        }

        static bool Equal(byte[] a,byte[] b,int n)
        {
            for(int i=0;i<n;i++)if(a[i]!=b[i])return false;
            return true;
        }

        static bool SameFile(string a,string b)
        {
            using(var left=File.OpenRead(Store.Asset(a)))
            using(var right=File.OpenRead(Store.Asset(b)))
            {
                if(left.Length!=right.Length)return false;
                var x=new byte[65536];var y=new byte[65536];
                int n;
                while((n=left.Read(x,0,x.Length))!=0)
                    if(right.Read(y,0,n)!=n || !Equal(x,y,n))return false;
                return right.ReadByte()==-1;
            }
        }

        void Err(string path)
        {
            if(errors.Count<100)errors.Add(path);
        }

        internal static Audit Scan(bool compare)
        {
            Gate.EditorReady();
            var audit=new Audit();
            var paths=AssetDatabase.GetAllAssetPaths().Where(p=>
                (p.StartsWith("Assets/",StringComparison.Ordinal) || p.StartsWith("Packages/",StringComparison.Ordinal)) &&
                !AssetDatabase.IsValidFolder(p)).ToArray();
            audit.addressables=Addressables(paths);
            int i=0;
            foreach(var p in paths)
            {
                if((i++%100)==0)Gate.Tick("容量を確認",p,i,paths.Length);
                if(!p.StartsWith("Assets/",StringComparison.Ordinal))continue;
                try
                {
                    string resolved=Store.Asset(p);
                    string meta=Store.Asset(p+".meta");
                    if(!File.Exists(resolved) || !File.Exists(meta)){audit.Err(p);continue;}
                    var info=new AssetInfo {path=p,length=new FileInfo(resolved).Length,
                        guid=AssetDatabase.AssetPathToGUID(p,AssetPathToGUIDOptions.OnlyExistingAssets),
                        reason=Restriction(p),generated=p.IndexOf("generated",StringComparison.OrdinalIgnoreCase)>=0};
                    if(!Store.IsGuid(info.guid) || AssetDatabase.GUIDToAssetPath(info.guid)!=p)audit.Err(p);
                    if(info.reason=="")
                    {
                        if(audit.addressables)info.reason="Addressablesの動的参照を判定できません";
                        else if(!AssetImporter.GetAtPath(p))info.reason="取込情報が不明です";
                        else if(!string.IsNullOrEmpty(AssetDatabase.GetImplicitAssetBundleName(p)))info.reason="AssetBundle（親からの継承を含む）";
                    }
                    audit.assets.Add(p,info);
                }
                catch(Exception){audit.Err(p);}
            }
            i=0;
            foreach(var p in paths)
            {
                if((i++%25)==0)Gate.Tick("参照元を確認（未読込のシーン・Packagesも含む）",p,i,paths.Length);
                try
                {
                    foreach(var dep in AssetDatabase.GetDependencies(p,false))
                    {
                        if(dep==p || !audit.assets.TryGetValue(dep,out var info)) continue;
                        info.owners.Add(p);
                    }
                    audit.inspected++;
                }
                catch(Exception){audit.Err(p);}
            }
            audit.dirty=Gate.Loaded().Any(s=>s.isDirty || s.path=="");
            if(compare)
            {
                var candidates=audit.assets.Values.Where(t=>t.length>0).GroupBy(t=>t.length)
                    .Where(g=>g.Count()>1).SelectMany(g=>g).ToArray();
                var hashes=new Dictionary<string,AssetInfo>(StringComparer.Ordinal);
                i=0;
                foreach(var item in candidates)
                {
                    if((i++%10)==0 || item.length>16*1024*1024)Gate.Tick("重複を照合",item.path,i,candidates.Length);
                    try
                    {
                        string hash=Store.Hash(Store.Asset(item.path));
                        if(!hashes.TryGetValue(hash,out var first))hashes.Add(hash,item);
                        else if(SameFile(first.path,item.path))
                        {
                            first.duplicate=first.duplicate??item.path;
                            item.duplicate=first.path;
                            audit.duplicates++;audit.maxSavings+=item.length;
                        }
                    }
                    catch(Exception){audit.Err(item.path);}
                }
            }
            if(audit.errors.Count!=0 || audit.dirty)
                foreach(var x in audit.assets.Values.Where(x=>x.Candidate))x.reason="参照調査が未完了";
            return audit;
        }

        // A second, focused pass for the one path the owner selected. Plain text
        // matches are deliberately conservative; generated names remain unknown.
        internal static void RejectTextReference(string path,string guid)
        {
            string[] paths=AssetDatabase.GetAllAssetPaths();
            var formats=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {".cs",".json",".xml",".txt",".yaml",".yml",".uss",".uxml",".shader",".cginc",".hlsl",".asmdef"};
            int i=0;
            foreach(string p in paths)
            {
                if((i++%128)==0)Gate.Tick("文字列の参照も確認",p,i,paths.Length);
                if(!p.StartsWith("Assets/",StringComparison.Ordinal) || !formats.Contains(Path.GetExtension(p)))continue;
                string file=Store.Asset(p);
                Gate.Need(File.Exists(file) && new FileInfo(file).Length<32L*1024*1024,
                    "設定やコードの調査を完了できないため、隔離しません。");
                foreach(var line in File.ReadLines(file))
                    Gate.Need(line.IndexOf(path,StringComparison.OrdinalIgnoreCase)<0 &&
                        line.IndexOf(guid,StringComparison.OrdinalIgnoreCase)<0 &&
                        line.IndexOf(Path.GetFileName(path),StringComparison.OrdinalIgnoreCase)<0,
                        "文字列から参照されている可能性があります: "+p);
            }
        }
    }
}