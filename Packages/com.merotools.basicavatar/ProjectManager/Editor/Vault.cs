using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    [Serializable] internal sealed class VaultItem
    {
        public int version=1;
        public string id,utc,path,guid,assetHash,metaHash,state;

        internal string Dir=>"Vault/"+id;
        internal string Log=>Dir+"/record.json";
        internal string Original=>Store.Asset(path);
        internal string OriginalMeta=>Store.Asset(path+".meta");
        internal string Safety=>Store.Local(Dir+"/backup.data");
        internal string SafetyMeta=>Store.Local(Dir+"/backup.meta");
        internal string Moved=>Store.Local(Dir+"/asset.data");
        internal string MovedMeta=>Store.Local(Dir+"/asset.meta");
        internal void Mark(string label){state=label;Store.Save(Log,this);}
    }

    internal static class Vault
    {
        static bool Has(string file,string hash)=>File.Exists(file) && Store.Hash(file)==hash;

        static void RequireNoPendingEdits()
        {
            Gate.Clean();
            foreach(var o in Resources.FindObjectsOfTypeAll<Object>())
                if(o && EditorUtility.IsPersistent(o) && EditorUtility.IsDirty(o) &&
                    AssetDatabase.GetAssetPath(o).StartsWith("Assets/",StringComparison.Ordinal))
                    throw new InvalidOperationException("保存前のアセットがあります。確認してからもう一度実行してください。");
        }

        static bool MatchGuid(string meta,string guid) => File.ReadLines(meta).Take(8).Any(line=>line.Trim()=="guid: "+guid);
        static void Check(VaultItem item)
        {
            Gate.Need(item!=null && item.version==1 && Store.IsGuid(item.id) && Store.IsGuid(item.guid) &&
                Audit.Restriction(item.path)=="","取引記録または対象形式が不正です。");
            Gate.Need(Has(item.Safety,item.assetHash) && Has(item.SafetyMeta,item.metaHash) && MatchGuid(item.SafetyMeta,item.guid),
                "退避データが元と一致しません。変更せず停止しました。");
        }

        internal static List<VaultItem> List(out int unreadable)
        {
            var result=new List<VaultItem>();unreadable=0;
            string dir=Store.Local("Vault");
            if(!Directory.Exists(dir))return result;
            foreach(string path in Directory.EnumerateDirectories(dir))
            {
                string id=Path.GetFileName(path);
                try
                {
                    Gate.Need(Store.IsGuid(id),"不明な取引");
                    var row=Store.Read<VaultItem>("Vault/"+id+"/record.json");
                    Gate.Need(row.id==id && row.version==1,"不明な取引");
                    result.Add(row);
                }
                catch(Exception){unreadable++;}
            }
            return result.OrderByDescending(m=>m.utc,StringComparer.Ordinal).ToList();
        }

        static void DetectCollision(VaultItem item)
        {
            string registered=AssetDatabase.GUIDToAssetPath(item.guid);
            Gate.Need(string.IsNullOrEmpty(registered) || registered==item.path,"このGUIDが他の場所で使用中です。");
            var stack=new Stack<string>();stack.Push("Assets");
            int count=0;
            while(stack.Count>0)
            {
                string dir=stack.Pop();
                if(count++%20==0)Gate.Tick("GUIDの衝突を確認",dir,count,count+stack.Count+1);
                string root=dir=="Assets"?Application.dataPath:Store.Asset(dir);
                foreach(string folder in Directory.EnumerateDirectories(root))
                {
                    string rel=dir+"/"+Path.GetFileName(folder);
                    Store.Asset(rel);stack.Push(rel);
                }
                foreach(string file in Directory.EnumerateFiles(root,"*.meta",SearchOption.TopDirectoryOnly))
                {
                    string rel=dir+"/"+Path.GetFileName(file);
                    if(rel==item.path+".meta")continue;
                    Gate.Need(!MatchGuid(Store.Asset(rel),item.guid),"同一GUIDが残っています: "+rel);
                }
            }
        }

        static void ConfirmOriginal(VaultItem x)
        {
            Gate.Need(Has(x.Original,x.assetHash) && Has(x.OriginalMeta,x.metaHash) && MatchGuid(x.OriginalMeta,x.guid),
                "ファイル又は.metaが変わりました。");
        }

        internal static void Purge(VaultItem item)
        {
            Gate.Need(item!=null && item.version==1 && Store.IsGuid(item.id),"対象データが見つかりません。");
            Gate.Need(item.state!="復元済み" && item.state!="完全削除済み","すでに復元または削除済みです。");
            foreach(var f in new[]{item.Safety,item.SafetyMeta,item.Moved,item.MovedMeta})
            {
                if(File.Exists(f))File.Delete(f);
            }
            item.Mark("完全削除済み");
        }

        internal static VaultItem Hold(string path,string guid,bool ownerVerified)
        {
            Gate.Need(ownerVerified && Audit.Restriction(path)=="" && Store.IsGuid(guid),"対象と動的な参照がないことの確認が必要です。");
            RequireNoPendingEdits();
            var current=Audit.Scan(false);
            Gate.Need(current.errors.Count==0 && current.assets.TryGetValue(path,out var asset) &&
                asset.Candidate && asset.guid==guid,"参照あり・保護対象・調査不完全のため隔離できません。");
            var reg=Registry.Open();
            foreach(var e in reg.entries)Registry.Resolve(e.sceneGuid);
            var importer=AssetImporter.GetAtPath(path);
            Gate.Need(importer && string.IsNullOrEmpty(importer.assetBundleName) &&
                string.IsNullOrEmpty(AssetDatabase.GetImplicitAssetBundleName(path)) && AssetDatabase.IsOpenForEdit(path),
                "読取専用・AssetBundle・判定不能のため隔離できません。");
            Audit.RejectTextReference(path,guid);
            var item=new VaultItem {id=Store.Id(),path=path,utc=Store.Utc,guid=guid,
                assetHash=Store.Hash(Store.Asset(path)),metaHash=Store.Hash(Store.Asset(path+".meta"))};
            Gate.Need(!Directory.Exists(Store.Local(item.Dir)),"取引記録が重複しています。");
            Gate.Need((File.GetAttributes(item.Original)&FileAttributes.ReadOnly)==0 &&
                (File.GetAttributes(item.OriginalMeta)&FileAttributes.ReadOnly)==0,"読み取り専用のため移動しません。");
            DetectCollision(item);
            item.Mark("退避開始");
            File.Copy(item.Original,item.Safety,false);
            File.Copy(item.OriginalMeta,item.SafetyMeta,false);
            Check(item);ConfirmOriginal(item);RequireNoPendingEdits();
            item.Mark("退避確認・移動前");
            AssetDatabase.DisallowAutoRefresh();
            try
            {
                ConfirmOriginal(item);
                File.Move(item.Original,item.Moved);
                try{File.Move(item.OriginalMeta,item.MovedMeta);}
                catch
                {
                    if(!File.Exists(item.Original) && Has(item.Moved,item.assetHash))File.Move(item.Moved,item.Original);
                    throw;
                }
                Gate.Need(Has(item.Moved,item.assetHash) && Has(item.MovedMeta,item.metaHash),
                    "移動後の照合に失敗しました。退避先を確認してください。");
            }
            finally{AssetDatabase.AllowAutoRefresh();}
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Gate.Need(!File.Exists(item.Original) && !File.Exists(item.OriginalMeta) &&
                string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path,AssetPathToGUIDOptions.OnlyExistingAssets)),
                "Unityの認識が一致しません。元と退避先の両方を確認してください。");
            item.Mark("隔離済み");
            return item;
        }

        internal static void Restore(VaultItem item)
        {
            RequireNoPendingEdits();Check(item);
            Gate.Need(item.state!="復元済み","すでに復元済みです。");
            string original=item.Original,meta=item.OriginalMeta;
            Gate.Need(Directory.Exists(Path.GetDirectoryName(original)) && !Directory.Exists(original) &&
                !Directory.Exists(meta),"元フォルダがないか、フォルダと衝突しています。");
            // A partially completed move can leave exactly one original side in place.
            bool hasA=File.Exists(original),hasM=File.Exists(meta);
            Gate.Need((!hasA || Has(original,item.assetHash)) && (!hasM || Has(meta,item.metaHash)) &&
                (item.state!="隔離済み" || (!hasA && !hasM)),
                "元のパスを使用中です。既存ファイルには上書きしません。");
            DetectCollision(item);
            RequireNoPendingEdits();Check(item);
            item.Mark("復旧中");
            AssetDatabase.DisallowAutoRefresh();
            try
            {
                if(!hasM)File.Copy(item.SafetyMeta,meta,false);
                if(!hasA)File.Copy(item.Safety,original,false);
                ConfirmOriginal(item);
            }
            finally{AssetDatabase.AllowAutoRefresh();}
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            ConfirmOriginal(item);
            Gate.Need(AssetDatabase.AssetPathToGUID(item.path,AssetPathToGUIDOptions.OnlyExistingAssets)==item.guid &&
                AssetDatabase.GUIDToAssetPath(item.guid)==item.path,"復元GUIDを確認できません。退避データはそのままです。");
            item.Mark("復元済み");
        }
    }
}