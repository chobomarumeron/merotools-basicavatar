using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    [Serializable] internal sealed class Entry
    {
        public string sceneGuid,path,sourceSceneGuid,sourceKey,label,tags="",group="",lastUsedUtc="",thumbnailKey="";
        public bool favorite;
        public string displayPath => AssetDatabase.GUIDToAssetPath(sceneGuid);
        public Entry Copy() => (Entry)MemberwiseClone();
        public bool Match(string filter,bool stars)
        {
            if(stars && !favorite)return false;
            if(string.IsNullOrWhiteSpace(filter))return true;
            return (label+"\n"+group+"\n"+tags).IndexOf(filter.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
        }
        public static Entry From(string path,string label,string source=null,string key=null)
        {
            string guid=Backups.SceneGuid(path);
            return new Entry {sceneGuid=guid,path=path,label=label,sourceSceneGuid=source??guid,sourceKey=key??""};
        }
    }

    [Serializable] internal sealed class Registry
    {
        public int version=1;
        public List<Entry> entries=new List<Entry>();
        const string FileName="workspace.json";
        [NonSerialized] string signature;
        [NonSerialized] public double lastSwitchMs;

        static string DiskStamp()
        {
            string path=Store.Local(FileName);
            return File.Exists(path)?Store.Hash(path):"";
        }

        static void Validate(List<Entry> entries)
        {
            var keys=new HashSet<string>();
            Gate.Need(entries!=null && entries.Count<50000,"管理記録の形式が不正です。");
            foreach(var e in entries)
            {
                Gate.Need(e!=null && Store.IsGuid(e.sceneGuid) && Store.IsGuid(e.sourceSceneGuid) &&
                    !string.IsNullOrWhiteSpace(e.label) && keys.Add(e.sceneGuid) &&
                    (string.IsNullOrEmpty(e.thumbnailKey) || Store.IsGuid(e.thumbnailKey)),
                    "管理記録に不正な項目または重複があります。");
            }
        }

        internal static Registry Open()
        {
            var r=Store.Read<Registry>(FileName);
            Gate.Need(r.version==1,"未対応のデータ形式です。");
            Validate(r.entries);
            r.signature=DiskStamp();return r;
        }

        internal void Replace(IEnumerable<Entry> next)
        {
            var list=next.ToList();
            Validate(list);
            Gate.Need(DiskStamp()==signature,"別の操作で管理記録が変更されました。一覧を読み直してください。");
            Store.Save(FileName,new Registry {entries=list});
            signature=DiskStamp();entries=list;
        }

        internal void Put(Entry updated)
        {
            Gate.Need(entries.Any(e=>e.sceneGuid==updated.sceneGuid),"登録先が変更されました。");
            Replace(entries.Select(e=>e.sceneGuid==updated.sceneGuid?updated:e));
        }
        internal void Remove(Entry item) => Replace(entries.Where(e=>e.sceneGuid!=item.sceneGuid));
        internal IEnumerable<Entry> Find(string filter="",bool stars=false) =>
            entries.Where(e=>e.Match(filter,stars)).OrderByDescending(e=>e.favorite)
                .ThenByDescending(e=>e.lastUsedUtc,StringComparer.Ordinal).ThenBy(e=>e.label,StringComparer.OrdinalIgnoreCase);

        internal Entry Register()
        {
            Gate.Clean();
            Gate.Need(Gate.Avatar!=null,"VRChat Avatars SDKが必要です。");
            var s=SceneManager.GetActiveScene();
            var avatars=s.GetRootGameObjects().SelectMany(Analyzer.Descriptors).ToArray();
            Gate.Need(avatars.Length==1,"アクティブなシーンにアバターが1体だけある場合に登録できます。");
            var e=Entry.From(s.path,avatars[0].name);
            Gate.Need(!entries.Any(x=>x.sceneGuid==e.sceneGuid),"このシーンは登録済みです。");
            Replace(entries.Append(e));
            return e;
        }

        internal Entry Duplicate(Entry e)
        {
            Gate.Clean();
            var t=Backups.Begin(Resolve(e.sceneGuid),"個別複製");
            string output=Backups.NewCopy(t,t.id+"/Duplicate.unity");
            Backups.Unchanged(t);
            var copy=Entry.From(output,e.label+"（複製）",e.sourceSceneGuid,e.sourceKey);
            copy.group=e.group;copy.tags=e.tags;copy.thumbnailKey=e.thumbnailKey;
            Replace(entries.Append(copy));t.Mark("複製・登録済み");
            return copy;
        }

        internal static string Resolve(string guid)
        {
            Gate.Need(Store.IsGuid(guid),"シーンIDが正しくありません。");
            string p=AssetDatabase.GUIDToAssetPath(guid);
            Gate.Need(!string.IsNullOrEmpty(p) && Backups.SceneGuid(p)==guid,"シーンが見つかりません。移動・取込・.metaを確認してください。");
            return p;
        }

        internal string[] Closing(string guid)
        {
            string p=Resolve(guid);
            return Gate.Loaded().Where(s=>s.path!=p).Select(s=>s.path).ToArray();
        }

        internal void Switch(string guid,bool additive,bool confirmed=false)
        {
            Gate.Clean();
            string p=Resolve(guid);
            var previous=Gate.Loaded().ToArray();
            string[] expected=previous.Select(x=>x.path).ToArray();
            string active=SceneManager.GetActiveScene().path;
            if(!additive)
            {
                var others=previous.Where(s=>s.path!=p).ToArray();
                // One registered workspace is the only implicit replacement. Never
                // silently remove a different user's scene or their additive layout.
                Gate.Need(confirmed || others.Length==0 ||
                    (previous.Length==1 && entries.Any(e=>e.displayPath==others[0].path)),
                    "切替で閉じるシーンを確認してから実行してください。");
            }
            var sw=Stopwatch.StartNew();
            try
            {
                var target=SceneManager.GetSceneByPath(p);
                if(!target.IsValid()||!target.isLoaded)target=EditorSceneManager.OpenScene(p,OpenSceneMode.Additive);
                Gate.Need(target.IsValid() && target.isLoaded && target.path==p,"シーンの読込を確認できません。");
                Gate.Clean();
                Activate(target);
                if(!additive)
                    foreach(var s in previous.Where(x=>x.path!=p))
                    {
                        Gate.Clean();
                        Gate.Need(EditorSceneManager.CloseScene(s,true),"シーンを閉じられません。");
                    }
                Gate.Need(SceneManager.GetActiveScene().path==p,"別の拡張で選択シーンが変わりました。");
            }
            catch(Exception cause)
            {
                if(Gate.Loaded().Any(x=>x.isDirty))
                    throw new InvalidOperationException("読込時に未保存の変更が発生。内容を保持し、そのまま止めました。"+cause.Message);
                try
                {
                    Gate.Clean();
                    
                    foreach(var path in expected)
                    {
                        Gate.Clean();
                        if(!SceneManager.GetSceneByPath(path).isLoaded)EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
                    }
                    Gate.Clean(); Activate(SceneManager.GetSceneByPath(active));
                    var unexpected=SceneManager.GetSceneByPath(p);
                    if(!expected.Contains(p) && unexpected.isLoaded && !unexpected.isDirty)EditorSceneManager.CloseScene(unexpected,true);
                }
                catch(Exception){throw new InvalidOperationException("切替と復帰が停止しました。保存済みシーンを確認してください。"+cause.Message);}
                throw;
            }
            finally {sw.Stop();lastSwitchMs=sw.Elapsed.TotalMilliseconds;}
            var entry=entries.Find(e=>e.sceneGuid==guid);
            if(entry==null)return;
            var change=entry.Copy();change.path=p;change.lastUsedUtc=Store.Utc;
            try{Put(change);}
            catch(Exception e){throw new InvalidOperationException("シーンは開きましたが、履歴を保存できません。"+e.Message);}
        }

        internal static void Activate(Scene requested)
        {
            Gate.Need(requested.IsValid() && requested.isLoaded && !Gate.NdmfPreview(requested) &&
                !EditorSceneManager.IsPreviewScene(requested),"選択できないシーンです。");
            if(SceneManager.GetActiveScene()!=requested)SceneManager.SetActiveScene(requested);
            Gate.Need(SceneManager.GetActiveScene()==requested,"シーンの選択を確認できません。");
        }

        internal static void Unload(Entry e)
        {
            Gate.Clean(); string path=Resolve(e.sceneGuid);
            Gate.Need(Gate.Loaded().Count()>1,"最後のシーンは閉じられません。他のシーンに切り替えてください。");
            var s=SceneManager.GetSceneByPath(path);
            Gate.Need(s.isLoaded && !s.isDirty && EditorSceneManager.CloseScene(s,true),"閉じられませんでした。");
        }
    }

    internal static class Thumbs
    {
        internal static string Capture(Texture2D source)
        {
            Gate.EditorReady();
            Gate.Need(source && AssetDatabase.GetAssetPath(source).StartsWith("Assets/",StringComparison.Ordinal) &&
                SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Null,
                "プロジェクトの画像を選択してください。描画可能なEditorが必要です。");
            string key=Store.Id();
            string file=Store.Local("Thumbs/"+key+".png");
            Store.EnsureParent(file);
            var prior=RenderTexture.active;
            var rt=RenderTexture.GetTemporary(96,96,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            Texture2D small=null;
            try
            {
                float ar=(float)source.width/source.height;
                var scale=ar>1 ? new Vector2(1f/ar,1) : new Vector2(1,ar);
                Graphics.Blit(source,rt,scale,(Vector2.one-scale)*.5f);
                RenderTexture.active=rt;
                small=new Texture2D(96,96,TextureFormat.RGBA32,false);
                small.ReadPixels(new Rect(0,0,96,96),0,0);small.Apply();
                var data=small.EncodeToPNG();
                using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) f.Write(data,0,data.Length);
                return key;
            }
            finally
            {
                RenderTexture.active=prior;RenderTexture.ReleaseTemporary(rt);
                if(small)Object.DestroyImmediate(small);
            }
        }
        internal static string SavePngBytes(byte[] pngBytes)
        {
            Gate.Need(pngBytes!=null && pngBytes.Length>33 && pngBytes.Length<=524288,"サムネイル画像が不正です。");
            string key=Store.Id();
            string file=Store.Local("Thumbs/"+key+".png");
            Store.EnsureParent(file);
            using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                f.Write(pngBytes,0,pngBytes.Length);
            return key;
        }
        internal static Texture2D Load(string key)
        {
            if(!Store.IsGuid(key)) return null;
            var p=Store.Local("Thumbs/"+key+".png");
            if(!File.Exists(p) || new FileInfo(p).Length>524288)return null;
            var bytes=File.ReadAllBytes(p);
            if(bytes.Length<33 || bytes[0]!=137 || bytes[1]!=80 || bytes[2]!=78 || bytes[3]!=71)return null;
            var tex=new Texture2D(2,2){hideFlags=HideFlags.HideAndDontSave};
            if(tex.LoadImage(bytes,true))return tex;
            Object.DestroyImmediate(tex);return null;
        }
    }
}