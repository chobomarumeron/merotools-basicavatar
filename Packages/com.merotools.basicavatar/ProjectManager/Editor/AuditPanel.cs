using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        static readonly string[] Filters={"容量","参照なし候補","重複","生成名"};
        [NonSerialized] Audit audit;
        [NonSerialized] AssetInfo picked;
        [NonSerialized] List<VaultItem> vault;
        [NonSerialized] List<AssetInfo> visible;
        [NonSerialized] int unreadable,bucket,auditPage;
        [NonSerialized] bool reviewed;
        [NonSerialized] string query="";
        static readonly bool VerifiedVault=true;
        void ShowMatches()
        {
            var rows=audit.assets.Values.Where(x=>x.path.IndexOf(query??"",StringComparison.OrdinalIgnoreCase)>=0);
            if(bucket==1) rows=rows.Where(x=>x.Candidate);
            if(bucket==2) rows=rows.Where(x=>x.duplicate!=null);
            if(bucket==3) rows=rows.Where(x=>x.generated);
            visible=rows.OrderByDescending(x=>x.length).ThenBy(x=>x.path,StringComparer.Ordinal).ToList();
            auditPage=0;picked=null;reviewed=false;
        }
        void LoadVault()
        {
            vault=Vault.List(out unreadable);
        }

        void CleanerPanel()
        {
            H("アセット整理");
            P("参照と重複を確認。削除・統合はしません。");
            Button("全体を調べる",()=>{
                audit=Audit.Scan(true);ShowMatches();LoadVault();
                Notice("参照を調べたファイル: "+audit.inspected.ToString("N0")+" 件");
            },true);
            if(audit!=null)
            {
                if(audit.errors.Count>0 || audit.dirty)
                    EditorGUILayout.HelpBox("未保存のシーンまたは読取エラーがあるため、未使用候補は判定しません。\n"+
                        string.Join("\n",audit.errors.Take(3)),MessageType.Warning);
                if(audit.addressables)
                    EditorGUILayout.HelpBox("Addressablesを検出。動的参照の見落としを防ぐため隔離はできません。",MessageType.Info);
                P($"Assets内 {audit.assets.Count:N0} ファイル　重複 {audit.duplicates:N0} 件");
                Small("重複の理論上限 "+Store.Bytes(audit.maxSavings)+"。ファイル本体が同じでもGUIDや取込設定は別です。隔離は空き容量を増やしません。");
                Small("参照なし候補も動的な読込は不明です。生成名はファイル名からの推定です。");
                int next=GUILayout.SelectionGrid(bucket,Filters,position.width<440?2:4,
                    GUILayout.Height(position.width<440?72:36));
                string text=GUILayout.TextField(query??"",EditorStyles.toolbarSearchField);
                if(next!=bucket || text!=query){bucket=next;query=text;ShowMatches();}
                if(picked!=null)AssetDetail(picked);
                if(visible!=null)
                {
                    int last=Math.Max(0,(visible.Count-1)/PageSize);
                    Small($"該当 {visible.Count:N0} 件　{auditPage+1} / {last+1} ページ");
                    foreach(var row in visible.Skip(auditPage*PageSize).Take(PageSize))
                    {
                        using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            P(row.path);
                            Button(Store.Bytes(row.length)+"　参照元 "+row.owners.Count+" 件　詳細",()=>{
                                picked=row;reviewed=false;scroll=Vector2.zero;});
                        }
                    }
                    if(last>0)
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            using(new EditorGUI.DisabledScope(auditPage==0))Button("前へ",()=>{auditPage--;scroll=Vector2.zero;});
                            using(new EditorGUI.DisabledScope(auditPage==last))Button("次へ",()=>{auditPage++;scroll=Vector2.zero;});
                        }
                    }
                }
            }
            if(!VerifiedVault)return;
            H("隔離と復元");
            Button("隔離記録を読み直す",LoadVault);
            if(vault==null)return;
            if(unreadable>0)Small("読み込めない記録があります。管理データを確認してください。");
            foreach(var item in vault)
            {
                P(item.state+"　"+item.path);
                Small(item.utc+"  "+item.id);
                if(item.state!="復元済み")Button("復元を確認…",()=>{
                    if(!Confirm("元のパスへ復元",item.path+"\nGUID・ハッシュ・既存ファイルを確認します。衝突時は中止します。","復元する"))return;
                    Vault.Restore(item);audit=null;LoadVault();Notice("復元と照合が完了しました。");
                });
            }
        }

        void AssetDetail(AssetInfo row)
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                P(row.path+"　"+Store.Bytes(row.length));
                if(row.duplicate!=null)P("本体が一致: "+row.duplicate+"（.metaは比較対象外）");
                if(row.reason!="")P("保留: "+row.reason);
                foreach(var owner in row.owners.Take(20))Small("← "+owner);
                if(row.owners.Count>20)Small("ほか "+(row.owners.Count-20)+" 件");
                if(row.Candidate)
                {
                    P("保存済みの直接参照なし。動的な利用は不明です。");
                    if(VerifiedVault)
                    {
                        reviewed=EditorGUILayout.ToggleLeft("動的な利用もないと自分で確認した",reviewed);
                        using(new EditorGUI.DisabledScope(!reviewed))Button("1ファイルだけ隔離…",()=>{
                            if(!Confirm("隔離前の再確認",row.path+"\n\nアセットと.metaをAssetsの外へ移動します。"+
                              "コードから動的に読む対象は壊れる可能性があります。事前に保存し、作業を止めてから行ってください。","再検査して隔離"))return;
                            var item=Vault.Hold(row.path,row.guid,reviewed);
                            LoadVault();audit=null;Notice("照合して隔離しました。復元用データ: "+Store.Folder+"/"+item.Dir);
                        });
                    }
                }
                Button("詳細を閉じる",()=>picked=null);
            }
        }
    }
}
