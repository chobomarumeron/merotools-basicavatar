using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    [Serializable] internal sealed class Ticket
    {
        public int version=1;
        public string id,utc,kind,state,path,guid,sceneHash,metaHash;
        public List<string> outputs=new List<string>();
        public List<string> results=new List<string>();
        public string Dir => "Operations/"+id;
        public string Record => Dir+"/record.json";
        public string Copy => Store.Local(Dir+"/scene.unity");
        public string Meta => Store.Local(Dir+"/scene.unity.meta");
        internal void Mark(string step)
        {
            state=step;
            Store.Save(Record,this);
        }
    }

    internal static class Backups
    {
        internal static string SceneGuid(string path)
        {
            Gate.Need(path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Store.Asset(path)) && File.Exists(Store.Asset(path+".meta")),
                "シーンまたは.metaが見つかりません。移動・取込を確認してください。");
            string guid=AssetDatabase.AssetPathToGUID(path);
            Gate.Need(Store.IsGuid(guid) && AssetDatabase.GUIDToAssetPath(guid)==path,
                "シーンのGUIDが一致しません。復元やコピーの前に確認してください。");
            return guid;
        }

        internal static void OutputDir(string path)
        {
            Store.PathIn(path+"/check",Store.Scenes);
            string parent="Assets";
            foreach(string segment in path.Split('/').Skip(1))
            {
                string dest=parent+"/"+segment;
                Store.Asset(dest+".meta");
                if(!AssetDatabase.IsValidFolder(dest))
                {
                    Gate.Need(!File.Exists(Store.Asset(dest)) && !Directory.Exists(Store.Asset(dest)) && !File.Exists(Store.Asset(dest+".meta")),
                        "取込未完了のフォルダ名と衝突しました。再取込の完了後に再試行してください。");
                    var guid=AssetDatabase.CreateFolder(parent,segment);
                    Gate.Need(!string.IsNullOrEmpty(guid) && AssetDatabase.GUIDToAssetPath(guid)==dest,
                        "出力フォルダを作成できませんでした。");
                }
                parent=dest;
            }
        }

        internal static Ticket Begin(string path,string kind)
        {
            Gate.Clean();
            string id=Store.Id();
            var t=new Ticket {id=id,utc=Store.Utc,kind=kind,path=path,guid=SceneGuid(path),
                sceneHash=Store.Hash(Store.Asset(path)),metaHash=Store.Hash(Store.Asset(path+".meta"))};
            Gate.Need(!Directory.Exists(Store.Local(t.Dir)),"処理IDが重複しました。中止します。");
            t.Mark("退避中");
            File.Copy(Store.Asset(path),t.Copy,false);
            File.Copy(Store.Asset(path+".meta"),t.Meta,false);
            Validate(t);
            Unchanged(t);
            t.Mark("退避済み");
            return t;
        }

        internal static void Unchanged(Ticket t)
        {
            Gate.Need(SceneGuid(t.path)==t.guid && Store.Hash(Store.Asset(t.path))==t.sceneHash &&
                Store.Hash(Store.Asset(t.path+".meta"))==t.metaHash,
                "処理中に元シーンか.metaが変わりました。管理情報は更新せず停止しました。");
        }

        internal static void Validate(Ticket t)
        {
            Gate.Need(t!=null && t.version==1 && Store.IsGuid(t.id) && Store.IsGuid(t.guid) &&
                t.path!=null && t.path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase),
                "取引記録の形式が不正です。");
            Store.Asset(t.path);Store.Asset(t.path+".meta");
            Gate.Need(File.Exists(t.Copy) && File.Exists(t.Meta) && Store.Hash(t.Copy)==t.sceneHash &&
                Store.Hash(t.Meta)==t.metaHash,"退避データのハッシュが一致しません。復帰を中止しました。");
        }

        internal static List<Ticket> List(out int incomplete)
        {
            incomplete=0;
            var result=new List<Ticket>();
            var dir=Store.Local("Operations");
            if(!Directory.Exists(dir))return result;
            foreach(var sub in Directory.EnumerateDirectories(dir))
            {
                string id=Path.GetFileName(sub);
                if(!Store.IsGuid(id)){incomplete++;continue;}
                try
                {
                    var t=Store.Read<Ticket>("Operations/"+id+"/record.json");
                    Gate.Need(t.version==1 && t.id==id && t.results!=null && t.outputs!=null,"破損");
                    result.Add(t);
                }
                catch(Exception){incomplete++;}
            }
            return result.OrderByDescending(r=>r.utc,StringComparer.Ordinal).ToList();
        }

        internal static string Compare(Ticket t)
        {
            Validate(t);
            string scene=Store.Asset(t.path),meta=Store.Asset(t.path+".meta");
            bool here=File.Exists(scene),md=File.Exists(meta);
            var label=!here?"元シーンなし":Store.Hash(scene)==t.sceneHash?"退避時と同じ":"退避後に変更あり";
            var m=!md?".meta なし":Store.Hash(meta)==t.metaHash?".meta 一致":".meta 変更あり";
            string now=AssetDatabase.GUIDToAssetPath(t.guid);
            var g=now==""?"GUID未登録":now==t.path?"元と同じGUID":"GUIDは別の場所にあります";
            return label+"　"+m+"　"+g+"\nSHA-256: "+t.sceneHash;
        }

        // Even recovery is a fresh scene, never an overwrite. A copy preserves the
        // serialized Pipeline Manager, so publishing it requires independent review.
        internal static string NewCopy(Ticket t,string relative)
        {
            Validate(t);
            string output=Store.Scenes+"/"+relative;
            string path=Store.PathIn(output,Store.Scenes);
            string meta=Store.PathIn(output+".meta",Store.Scenes);
            Gate.Need(output.EndsWith(".unity",StringComparison.Ordinal) && !File.Exists(path) &&
                !File.Exists(meta) && string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(output)),
                "コピー先に既存データがあります。上書きはしません。");
            OutputDir(output.Substring(0,output.LastIndexOf('/')));
            t.outputs.Add(output);t.Mark("別名出力中");
            File.Copy(t.Copy,path,false);
            Gate.Need(Store.Hash(path)==t.sceneHash,"シーン複製の内容が一致しません。");
            AssetDatabase.ImportAsset(output,ImportAssetOptions.ForceSynchronousImport);
            Gate.Need(SceneGuid(output)!=t.guid && Store.Hash(path)==t.sceneHash,"新しいGUIDまたは複製内容を確認できません。");
            return output;
        }

        // Only our own newly-created, closed, byte-for-byte unchanged staging
        // scene may be removed. Originals and outputs are never cleanup targets.
        internal static void RemoveVerifiedScratch(Ticket t,string path,string guid)
        {
            Gate.Need((path==Store.Scenes+"/"+t.id+"/Picked_ForReview.unity" ||
                path==Store.Scenes+"/"+t.id+"/Shared_ForReview.unity") &&
                t.outputs.Contains(path) && guid!=t.guid && path!=t.path &&
                !SceneManager.GetSceneByPath(path).isLoaded && SceneGuid(path)==guid &&
                Store.Hash(Store.Asset(path))==t.sceneHash,"検証用コピーの状態が変わりました。削除せず中止します。");
            Gate.Need(AssetDatabase.DeleteAsset(path),"専用の検証用コピーを片付けられません。");
            t.outputs.Remove(path);
        }

        internal static string Rescue(Ticket from)
        {
            Gate.Clean();Validate(from);
            string path=NewCopy(from,Store.Id()+"/Recovered.unity");
            from.results.Add("別名で復旧 "+path);
            from.Mark("別名復旧済み");
            return path;
        }
    }
}