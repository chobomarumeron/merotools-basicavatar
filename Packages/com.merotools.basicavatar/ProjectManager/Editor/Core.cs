using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MeroPM.EditModeTests")]

namespace MeroTools.ProjectManager
{
    // All SDK interaction is optional and on the editor main thread.
    internal static class Gate
    {
        internal static Type Find(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(fullName,false)).FirstOrDefault(t => t!=null);
        internal static readonly Type Avatar = Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
        static readonly Type SdkPanel = Find("VRCSdkControlPanel");
        internal static bool Busy { get; private set; }

        internal static void Need(bool ok,string reason)
        {
            if(!ok) throw new InvalidOperationException(reason);
        }

        static readonly MethodInfo NdmfOwns=Find("nadena.dev.ndmf.preview.NDMFPreviewSceneManager")?.GetMethod("IsPreviewScene",BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(Scene)},null);

        // NDMF opens a regular additive scene. Never request GetPreviewScene (it may
        // create a scene), close the helper, or guess ownership from a display name.
        internal static bool NdmfPreview(Scene s)
        {
            if(!s.IsValid() || !s.isLoaded || string.IsNullOrEmpty(s.path) ||
               !s.path.StartsWith("Packages/nadena.dev.ndmf/",StringComparison.Ordinal) ||
               NdmfOwns==null || NdmfOwns.ReturnType!=typeof(bool))return false;
            try{return (bool)NdmfOwns.Invoke(null,new object[]{s});}
            catch(Exception){return false;}
        }
        static IEnumerable<Scene> Tracked()
        {
            for(int i=0;i<SceneManager.sceneCount;i++)
            {
                var s=SceneManager.GetSceneAt(i);
                if(!NdmfPreview(s))yield return s;
            }
        }
        internal static int UserSceneCount=>Tracked().Count();
        internal static IEnumerable<Scene> Loaded()=>Tracked().Where(s=>
            s.IsValid() && s.isLoaded && !EditorSceneManager.IsPreviewScene(s));

        internal static void EditorReady()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying &&
                 !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer,
                 "再生・ビルド・コンパイル・取込がすべて終わってから実行してください。");
            Need(PrefabStageUtility.GetCurrentPrefabStage()==null,"Prefabモードを終了してから実行してください。");
            if(SdkPanel==null) return;
            var field=SdkPanel.GetField("window",BindingFlags.Public|BindingFlags.Static);
            Need(field!=null,"SDKの状態を取得できません。このSDK版では安全のため実行できません。");
            var window=field.GetValue(null) as Object;
            if(!window) return;
            string state=SdkPanel.GetProperty("PanelState",BindingFlags.Public|BindingFlags.Instance)?.GetValue(window)?.ToString();
            Need(state=="Idle","VRChat SDKの処理が終わるまで待ってください。");
        }

        const string AutoSavePref="MeroTools.ProjectManager.AutoSaveOnSwitch";
        internal static bool AutoSave
        {
            get => EditorPrefs.GetBool(AutoSavePref,true);
            set => EditorPrefs.SetBool(AutoSavePref,value);
        }

        internal static string[] SaveDirtyScenes()
        {
            EditorReady();
            var saved=new List<string>();
            var scenes=Loaded().ToArray();
            Need(scenes.Length==UserSceneCount,"アンロード中のシーンがあります。開くか一覧から外してから実行してください。");
            foreach(var s in scenes)
            {
                if(!s.isDirty) continue;
                Need(!string.IsNullOrEmpty(s.path) && File.Exists(s.path),
                    "未保存の新規シーンがあります。先に名前を付けて保存してください。");
                Need(EditorSceneManager.SaveScene(s) && !s.isDirty,
                    "未保存のシーンを自動保存できませんでした: "+s.path);
                saved.Add(s.path);
            }
            return saved.ToArray();
        }

        internal static void Clean(bool allowAutoSave=false)
        {
            if(allowAutoSave && AutoSave) SaveDirtyScenes();
            EditorReady();
            var scenes=Loaded().ToArray();
            Need(scenes.Length==UserSceneCount,"アンロード中のシーンがあります。開くか一覧から外してから実行してください。");
            foreach(var s in scenes)
                Need(!s.isDirty && !string.IsNullOrEmpty(s.path) && File.Exists(s.path),
                     "未保存のシーンがあります。保存・破棄はせず停止しました。先にご自身で保存してください。");
        }

        internal static bool Progress(string title,string info,int index,int total)
        {
            if(Application.isBatchMode) return false;
            return EditorUtility.DisplayCancelableProgressBar(title,info,Mathf.Clamp01((float)index/Math.Max(1,total)));
        }

        internal static void Tick(string name,string line,int i,int n)
        {
            if(Progress(name,line,i,n)) throw new OperationCanceledException();
        }

        internal static void Run(Action work)
        {
            Need(!Busy,"別の処理が実行中です。");
            Busy=true;
            try { work(); }
            finally
            {
                Busy=false;
                if(!Application.isBatchMode) EditorUtility.ClearProgressBar();
            }
        }
    }

    internal static class Store
    {
        internal const string Folder="MeroToolsPMData";
        internal const string Scenes="Assets/MeroToolsWorkspace";
        internal static readonly string Root=Directory.GetParent(Application.dataPath).FullName;
        static readonly Regex Key=new Regex("^[a-f0-9]{32}$");
        static readonly Regex Device=new Regex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase);
        internal static bool IsGuid(string value) => value!=null && value.Length==32 && Key.IsMatch(value);
        internal static string Id() => Guid.NewGuid().ToString("N");
        internal static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal static string Utc => DateTime.UtcNow.ToString("o");
        internal static string Bytes(long n) => n<0 ? "未取得" : n>=1073741824L ? $"{n/1073741824.0:F2} GiB" :
            n>=1048576 ? $"{n/1048576.0:F1} MiB" : n>=1024 ? $"{n/1024.0:F1} KiB" : $"{n} B";

        // Never resolve an absolute path, traversal, a link or a device supplied by a JSON file.
        internal static string PathIn(string rel,string scope)
        {
            Gate.Need(!string.IsNullOrEmpty(rel) && rel.StartsWith(scope+"/",StringComparison.Ordinal) &&
                      !Path.IsPathRooted(rel) && !rel.Contains('\\'),"保存先の範囲が正しくありません。");
            var p=Root;
            CheckPlain(p);
            foreach(var s in rel.Split('/'))
            {
                Gate.Need(s.Length>0 && s!="." && s!=".." && s.TrimEnd(' ','.')==s &&
                     s.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !s.Contains(':') && !Device.IsMatch(s),
                     "無効なパスまたは予約名です: "+rel);
                p=Path.Combine(p,s);
                CheckPlain(p);
            }
            return p;
        }

        static void CheckPlain(string p)
        {
            try { Gate.Need((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"リンクを含むパスは操作できません: "+p); }
            catch(FileNotFoundException) {}
            catch(DirectoryNotFoundException) {}
        }

        internal static string Local(string rel) => PathIn(Folder+"/"+rel,Folder);
        internal static string Asset(string rel) => PathIn(rel,"Assets");
        internal static void EnsureParent(string abs) => Directory.CreateDirectory(Path.GetDirectoryName(abs));

        internal static string Hash(string path)
        {
            using(var h=SHA256.Create())
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                return Hex(h.ComputeHash(f));
        }
        internal static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-","").ToLowerInvariant();

        internal static T Read<T>(string rel) where T:class,new()
        {
            string p=Local(rel);
            if(!File.Exists(p))
            {
                Gate.Need(!File.Exists(Local(rel+".previous")),"現在の記録がありません。直前版を確認してください: "+rel);
                return new T();
            }
            string text=File.ReadAllText(p,Utf8);
            Gate.Need(Regex.IsMatch(text,"^\\s*\\{\\s*\"version\"\\s*:\\s*1\\s*[,}]"),"不明な形式です。書込を止めました: "+rel);
            var obj=JsonUtility.FromJson<T>(text);
            Gate.Need(obj!=null,"記録が読み取れません: "+rel);
            return obj;
        }

        internal static void Save<T>(string rel,T value) where T:class,new()
        {
            var p=Local(rel);
            bool replace=File.Exists(p);
            if(replace) Read<T>(rel);
            string previous=Local(rel+".previous");
            string tmp=Local(rel+"."+Id()+".tmp");
            EnsureParent(tmp);
            var data=Utf8.GetBytes(JsonUtility.ToJson(value,true));
            using(var outFile=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                outFile.Write(data,0,data.Length);
                outFile.Flush(true);
            }
            Gate.Need(data.SequenceEqual(File.ReadAllBytes(tmp)) && JsonUtility.FromJson<T>(Utf8.GetString(data))!=null,
                "書き込み検証に失敗。以前の記録は変更していません。");
            if(replace) File.Replace(tmp,p,previous);
            else
            {
                Gate.Need(!File.Exists(previous),"以前の記録を先に確認してください。");
                File.Move(tmp,p);
            }
        }
    }
}