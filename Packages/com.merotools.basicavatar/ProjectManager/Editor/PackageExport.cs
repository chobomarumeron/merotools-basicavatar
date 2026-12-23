using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal sealed class ExportFolderGroup
    {
        internal string folderPath;
        internal readonly List<string> files=new List<string>();
        internal long totalBytes;
        internal bool included=true;
        internal bool isToolFolder;
    }

    internal sealed class PackagePlan
    {
        internal Entry entry;
        internal string scenePath;
        internal readonly List<ExportFolderGroup> folders=new List<ExportFolderGroup>();
        internal string[] vpmPackages=Array.Empty<string>();
        internal bool excludeScriptsAndTools=true;
        internal bool cloneSceneForSafeTransfer=true;
        internal bool includeTransferManifest=true;
        internal int scriptCount;

        internal int SelectedFileCount()
        {
            int n=1; // scene itself
            foreach(var f in folders)
                if(f.included)n+=f.files.Count;
            return n;
        }

        internal long SelectedBytes()
        {
            long b=0;
            try
            {
                string full=Store.Asset(scenePath);
                if(File.Exists(full))b+=new FileInfo(full).Length;
            }
            catch(Exception){}
            foreach(var f in folders)
                if(f.included)b+=f.totalBytes;
            return b;
        }
    }

    [Serializable]
    internal sealed class TransferManifest
    {
        public int version=1;
        public string label="";
        public string group="";
        public string tags="";
        public bool favorite;
        public string sceneFileName="";
        public string exportedUtc="";
        public string sourceProject="";
        public string[] vpmPackages=Array.Empty<string>();
        public string materialExcludedRaw="";
        public bool hasThumb;
    }

    internal sealed class DetectedTransfer
    {
        internal string manifestAssetPath;
        internal string sceneAssetPath;
        internal string sceneGuid;
        internal string thumbAssetPath;
        internal TransferManifest manifest;
        internal string[] missingVpmPackages=Array.Empty<string>();
        internal bool alreadyRegistered;
    }

    internal static class PackageExport
    {
        internal const string ManifestFileName="MeroPM_Transfer.json";
        internal const string ThumbFileName="MeroPM_Thumb.png";
        const string TransferRoot="Assets/MeroToolsTransfer";

        static readonly HashSet<string> ScriptExts=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs",".dll",".asmdef",".asmref",".rsp",".mdb",".pdb"
        };

        static readonly string[] KnownToolPrefixes={
            "Assets/MeroTools/ProjectManager/",
            "Assets/VRCSDK/",
            "Assets/VRChat Examples/",
            "Assets/ModularAvatar/",
            "Assets/VRCFury/",
            "Assets/lilToon/",
            "Assets/FaceEmo/",
            "Assets/nadena.dev.",
            "Assets/com.vrchat.",
            "Assets/BoothPalette/"
        };

        internal static string SafeName(string label)
        {
            if(string.IsNullOrWhiteSpace(label))return "Avatar";
            var invalid=Path.GetInvalidFileNameChars();
            var clean=new string(label.Trim().Select(c=>invalid.Contains(c)?'_':c).ToArray());
            return string.IsNullOrWhiteSpace(clean)?"Avatar":clean;
        }

        static bool IsScriptFile(string normPath)
        {
            string ext=Path.GetExtension(normPath);
            return !string.IsNullOrEmpty(ext) && ScriptExts.Contains(ext);
        }

        static bool IsKnownToolPath(string normPath)
        {
            foreach(var p in KnownToolPrefixes)
                if(normPath.StartsWith(p,StringComparison.OrdinalIgnoreCase))return true;
            return false;
        }

        static string FolderBucket(string normPath)
        {
            // Group by top 2 segments under Assets/ (e.g. Assets/MAYO_Clothes or Assets/MeroToolsWorkspace/xxx)
            var parts=normPath.Split('/');
            if(parts.Length<=2)return "Assets";
            if(parts[1].Equals("MeroToolsWorkspace",StringComparison.OrdinalIgnoreCase) && parts.Length>=4)
                return parts[0]+"/"+parts[1]+"/"+parts[2];
            return parts[0]+"/"+parts[1];
        }

        internal static PackagePlan Inspect(Entry entry,bool excludeScriptsAndTools=true)
        {
            Gate.Need(entry!=null,"書き出し対象のアバターを選択してください。");
            string scenePath=Registry.Resolve(entry.sceneGuid);
            var deps=AssetDatabase.GetDependencies(scenePath,true);
            var packages=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var byFolder=new Dictionary<string,ExportFolderGroup>(StringComparer.OrdinalIgnoreCase);
            int scriptsSkipped=0;

            foreach(var dep in deps)
            {
                if(string.IsNullOrEmpty(dep))continue;
                string norm=dep.Replace('\\','/');
                if(norm.Equals(scenePath,StringComparison.OrdinalIgnoreCase))continue;
                if(norm.StartsWith("Packages/",StringComparison.OrdinalIgnoreCase))
                {
                    var parts=norm.Split('/');
                    if(parts.Length>=2 && !string.IsNullOrEmpty(parts[1]))
                        packages.Add(parts[1]);
                    continue;
                }
                if(!norm.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase))continue;
                if(norm.StartsWith("Assets/MeroTools/ProjectManager/",StringComparison.OrdinalIgnoreCase))continue;
                if(norm.EndsWith("/Picked_ForReview.unity",StringComparison.OrdinalIgnoreCase) ||
                   norm.EndsWith("/Shared_ForReview.unity",StringComparison.OrdinalIgnoreCase))continue;
                if(AssetDatabase.IsValidFolder(norm))continue;

                bool isScript=IsScriptFile(norm);
                bool isTool=IsKnownToolPath(norm);
                if(isScript)scriptsSkipped++;
                if(excludeScriptsAndTools && (isScript || isTool))continue;

                string full=Store.Asset(norm);
                if(!File.Exists(full))continue;

                long len=0;
                try{ len=new FileInfo(full).Length; }catch(Exception){}

                string bucket=FolderBucket(norm);
                if(!byFolder.TryGetValue(bucket,out var grp))
                {
                    grp=new ExportFolderGroup{folderPath=bucket,isToolFolder=isTool,included=!isTool};
                    byFolder[bucket]=grp;
                }
                grp.files.Add(norm);
                grp.totalBytes+=len;
            }

            var plan=new PackagePlan
            {
                entry=entry,
                scenePath=scenePath,
                vpmPackages=packages.ToArray(),
                excludeScriptsAndTools=excludeScriptsAndTools,
                scriptCount=scriptsSkipped
            };
            plan.folders.AddRange(byFolder.Values.OrderByDescending(g=>g.totalBytes).ThenBy(g=>g.folderPath,StringComparer.OrdinalIgnoreCase));
            return plan;
        }

        internal static string Export(PackagePlan plan,string outputPath,out int exportedCount)
        {
            Gate.Clean(allowAutoSave:true);
            Gate.Need(plan!=null && plan.entry!=null,"書き出しプランがありません。");
            Gate.Need(!string.IsNullOrWhiteSpace(outputPath),"保存先が指定されていません。");
            if(!outputPath.EndsWith(".unitypackage",StringComparison.OrdinalIgnoreCase))
                outputPath+=".unitypackage";
            string dir=Path.GetDirectoryName(outputPath);
            if(!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))Directory.CreateDirectory(dir);

            var exportPaths=new List<string>();
            foreach(var f in plan.folders)
                if(f.included)exportPaths.AddRange(f.files);

            string tempFolder=null;
            try
            {
                if(plan.cloneSceneForSafeTransfer || plan.includeTransferManifest)
                {
                    if(!AssetDatabase.IsValidFolder(TransferRoot))
                        AssetDatabase.CreateFolder("Assets","MeroToolsTransfer");
                    string stamp=SafeName(plan.entry.label)+"_"+DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string guid=AssetDatabase.CreateFolder(TransferRoot,stamp);
                    tempFolder=AssetDatabase.GUIDToAssetPath(guid);

                    string sceneToExport=plan.scenePath;
                    if(plan.cloneSceneForSafeTransfer)
                    {
                        string clonedScene=tempFolder+"/"+SafeName(plan.entry.label)+"_Transfer.unity";
                        Gate.Need(AssetDatabase.CopyAsset(plan.scenePath,clonedScene),"移行用シーンの複製に失敗しました。");
                        sceneToExport=clonedScene;
                    }
                    exportPaths.Add(sceneToExport);

                    if(plan.includeTransferManifest)
                    {
                        bool hasThumb=false;
                        if(!string.IsNullOrEmpty(plan.entry.thumbnailKey) && Store.IsGuid(plan.entry.thumbnailKey))
                        {
                            string srcThumb=Store.Local("Thumbs/"+plan.entry.thumbnailKey+".png");
                            if(File.Exists(srcThumb))
                            {
                                string dstThumbAsset=tempFolder+"/"+ThumbFileName;
                                File.Copy(srcThumb,Store.Asset(dstThumbAsset),true);
                                AssetDatabase.ImportAsset(dstThumbAsset,ImportAssetOptions.ForceSynchronousImport);
                                exportPaths.Add(dstThumbAsset);
                                hasThumb=true;
                            }
                        }

                        // Pull persisted material exclusion list for this avatar if present
                        string matExclKey="MeroTools.PM.MatExcl."+Hash128.Compute(plan.scenePath+"|"+plan.entry.label);
                        string matExclRaw=EditorPrefs.GetString(matExclKey,"");

                        var manifest=new TransferManifest
                        {
                            version=1,
                            label=plan.entry.label,
                            group=plan.entry.group ?? "",
                            tags=plan.entry.tags ?? "",
                            favorite=plan.entry.favorite,
                            sceneFileName=Path.GetFileName(sceneToExport),
                            exportedUtc=DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
                            sourceProject=Path.GetFileName(Path.GetDirectoryName(Application.dataPath) ?? ""),
                            vpmPackages=plan.vpmPackages,
                            materialExcludedRaw=matExclRaw,
                            hasThumb=hasThumb
                        };
                        string manifestAsset=tempFolder+"/"+ManifestFileName;
                        File.WriteAllText(Store.Asset(manifestAsset),JsonUtility.ToJson(manifest,true));
                        AssetDatabase.ImportAsset(manifestAsset,ImportAssetOptions.ForceSynchronousImport);
                        exportPaths.Add(manifestAsset);
                    }
                }
                else
                {
                    exportPaths.Add(plan.scenePath);
                }

                var distinct=exportPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                exportedCount=distinct.Length;
                AssetDatabase.ExportPackage(distinct,outputPath,ExportPackageOptions.Default);
                Gate.Need(File.Exists(outputPath) && new FileInfo(outputPath).Length>0,
                    "UnityPackageの書き出しを確認できませんでした。");
                return outputPath;
            }
            finally
            {
                if(!string.IsNullOrEmpty(tempFolder) && AssetDatabase.IsValidFolder(tempFolder))
                {
                    AssetDatabase.DeleteAsset(tempFolder);
                    if(AssetDatabase.IsValidFolder(TransferRoot))
                    {
                        string abs=Store.Asset(TransferRoot);
                        if(Directory.Exists(abs) && Directory.GetFileSystemEntries(abs).Length==0)
                            AssetDatabase.DeleteAsset(TransferRoot);
                    }
                    AssetDatabase.Refresh();
                }
            }
        }

        internal static List<DetectedTransfer> ScanTransferManifests(Registry registry)
        {
            var results=new List<DetectedTransfer>();
            string assetsAbs=Application.dataPath;
            if(!Directory.Exists(assetsAbs))return results;

            string[] files;
            try{ files=Directory.GetFiles(assetsAbs,ManifestFileName,SearchOption.AllDirectories); }
            catch(Exception){ return results; }

            string projectRoot=Path.GetDirectoryName(assetsAbs) ?? ".";
            string packagesAbs=Path.Combine(projectRoot,"Packages");

            foreach(var abs in files)
            {
                try
                {
                    string json=File.ReadAllText(abs);
                    var m=JsonUtility.FromJson<TransferManifest>(json);
                    if(m==null || string.IsNullOrEmpty(m.sceneFileName))continue;

                    string normDir=Path.GetDirectoryName(abs).Replace('\\','/');
                    string normData=assetsAbs.Replace('\\','/');
                    if(!normDir.StartsWith(normData,StringComparison.OrdinalIgnoreCase))continue;
                    string relDir="Assets"+normDir.Substring(normData.Length);
                    string manifestAsset=relDir+"/"+ManifestFileName;
                    string sceneAsset=relDir+"/"+m.sceneFileName;
                    if(!File.Exists(Store.Asset(sceneAsset)))
                    {
                        // fallback: find any .unity in same folder
                        var u=Directory.GetFiles(Path.GetDirectoryName(abs),"*.unity",SearchOption.TopDirectoryOnly).FirstOrDefault();
                        if(string.IsNullOrEmpty(u))continue;
                        sceneAsset=relDir+"/"+Path.GetFileName(u);
                    }
                    string sceneGuid=AssetDatabase.AssetPathToGUID(sceneAsset);
                    if(string.IsNullOrEmpty(sceneGuid))continue;

                    string thumbAsset=relDir+"/"+ThumbFileName;
                    if(!File.Exists(Store.Asset(thumbAsset)))thumbAsset="";

                    var missing=new List<string>();
                    if(m.vpmPackages!=null)
                    {
                        foreach(var pkg in m.vpmPackages)
                        {
                            if(string.IsNullOrEmpty(pkg))continue;
                            if(!Directory.Exists(Path.Combine(packagesAbs,pkg)))
                                missing.Add(pkg);
                        }
                    }

                    bool registered=registry!=null && registry.entries.Any(e=>e.sceneGuid==sceneGuid);
                    results.Add(new DetectedTransfer
                    {
                        manifestAssetPath=manifestAsset,
                        sceneAssetPath=sceneAsset,
                        sceneGuid=sceneGuid,
                        thumbAssetPath=thumbAsset,
                        manifest=m,
                        missingVpmPackages=missing.ToArray(),
                        alreadyRegistered=registered
                    });
                }
                catch(Exception){}
            }
            return results;
        }

        internal static Entry RegisterDetectedTransfer(DetectedTransfer dt,Registry registry)
        {
            Gate.Need(dt!=null && dt.manifest!=null && registry!=null,"引き継ぎデータが不正です。");
            string sceneGuid=dt.sceneGuid;
            string scenePath=dt.sceneAssetPath;
            string baseLabel=string.IsNullOrWhiteSpace(dt.manifest.label)?Path.GetFileNameWithoutExtension(scenePath):dt.manifest.label;
            string label=baseLabel;
            if(registry.entries.Any(e=>e.label.Equals(label,StringComparison.OrdinalIgnoreCase)))
                label=$"{baseLabel} (移行 {DateTime.Now:MMdd})";

            // Never overwrite an existing registry entry with the same sceneGuid
            if(registry.entries.Any(e=>e.sceneGuid==sceneGuid))
            {
                var existing=registry.entries.First(e=>e.sceneGuid==sceneGuid);
                return existing;
            }

            var entry=Entry.From(scenePath,label);
            entry.group=dt.manifest.group ?? "";
            entry.tags=dt.manifest.tags ?? "";
            entry.favorite=dt.manifest.favorite;

            if(!string.IsNullOrEmpty(dt.thumbAssetPath))
            {
                string absThumb=Store.Asset(dt.thumbAssetPath);
                if(File.Exists(absThumb))
                {
                    try{ entry.thumbnailKey=Thumbs.SavePngBytes(File.ReadAllBytes(absThumb)); }
                    catch(Exception){}
                }
            }

            if(!string.IsNullOrEmpty(dt.manifest.materialExcludedRaw))
            {
                string key="MeroTools.PM.MatExcl."+Hash128.Compute(scenePath+"|"+label);
                EditorPrefs.SetString(key,dt.manifest.materialExcludedRaw);
            }

            registry.Replace(registry.entries.Append(entry));
            return entry;
        }
    }
}
