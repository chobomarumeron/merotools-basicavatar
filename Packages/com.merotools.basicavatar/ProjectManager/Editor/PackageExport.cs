using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal sealed class PackagePlan
    {
        internal string scenePath;
        internal string[] assets;
        internal string[] vpmPackages;
        internal long totalBytes;
    }

    internal static class PackageExport
    {
        internal static string SafeName(string label)
        {
            if(string.IsNullOrWhiteSpace(label))return "Avatar";
            var invalid=Path.GetInvalidFileNameChars();
            var clean=new string(label.Trim().Select(c=>invalid.Contains(c)?'_':c).ToArray());
            return string.IsNullOrWhiteSpace(clean)?"Avatar":clean;
        }

        internal static PackagePlan Inspect(Entry entry)
        {
            Gate.Need(entry!=null,"書き出し対象のアバターを選択してください。");
            string scenePath=Registry.Resolve(entry.sceneGuid);
            var deps=AssetDatabase.GetDependencies(scenePath,true);
            var assets=new HashSet<string>(StringComparer.OrdinalIgnoreCase){scenePath};
            var packages=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach(var dep in deps)
            {
                if(string.IsNullOrEmpty(dep))continue;
                string norm=dep.Replace('\\','/');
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
                string full=Store.Asset(norm);
                if(File.Exists(full))assets.Add(norm);
            }

            var list=assets.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            long bytes=0;
            foreach(var a in list)
            {
                try{bytes+=new FileInfo(Store.Asset(a)).Length;}
                catch(Exception){}
            }
            return new PackagePlan
            {
                scenePath=scenePath,
                assets=list,
                vpmPackages=packages.ToArray(),
                totalBytes=bytes
            };
        }

        internal static string Export(Entry entry,string outputPath,out PackagePlan plan)
        {
            Gate.Clean(allowAutoSave:true);
            plan=Inspect(entry);
            Gate.Need(plan.assets.Length>0,"書き出すアセットが見つかりません。");
            Gate.Need(!string.IsNullOrWhiteSpace(outputPath),"保存先が指定されていません。");
            if(!outputPath.EndsWith(".unitypackage",StringComparison.OrdinalIgnoreCase))
                outputPath+=".unitypackage";
            string dir=Path.GetDirectoryName(outputPath);
            if(!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))Directory.CreateDirectory(dir);
            AssetDatabase.ExportPackage(plan.assets,outputPath,ExportPackageOptions.Default);
            Gate.Need(File.Exists(outputPath) && new FileInfo(outputPath).Length>0,
                "UnityPackageの書き出しを確認できませんでした。");
            return outputPath;
        }
    }
}
