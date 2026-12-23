using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        static readonly string[] Filters={"容量が大きい順","参照なし候補","重複","生成名"};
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
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("アセット整理（重い・重複・未使用の調査）",Cyan);
                Small("Assets内の大容量ファイル・重複・どこからも使われていない候補を調べます。勝手に削除はしません。");
                Small("※「参照なし候補」の詳細画面から、安全に一時退避（隔離）または完全削除ができます。");
                ColorButton("✦ プロジェクト全体を調べる",()=>{
                    audit=Audit.Scan(true);ShowMatches();LoadVault();
                    Notice("参照を調べたファイル: "+audit.inspected.ToString("N0")+" 件");
                },Pink,true);
            }

            if(audit!=null)
            {
                Space();
                if(audit.errors.Count>0 || audit.dirty)
                    EditorGUILayout.HelpBox("未保存のシーン（*）または読取エラーがあるため、未使用候補は判定しません。先にシーンを保存してから再スキャンしてください。\n"+
                        string.Join("\n",audit.errors.Take(3)),MessageType.Warning);
                if(audit.addressables)
                    EditorGUILayout.HelpBox("Addressablesを検出。動的参照の見落としを防ぐため隔離はできません。",MessageType.Info);

                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P($"Assets内 {audit.assets.Count:N0} ファイル　重複 {audit.duplicates:N0} 件（理論上限 {Store.Bytes(audit.maxSavings)}）");
                    int next=GUILayout.SelectionGrid(bucket,Filters,position.width<440?2:4,
                        GUILayout.Height(position.width<440?64:32));
                    string text=GUILayout.TextField(query??"",EditorStyles.toolbarSearchField);
                    if(next!=bucket || text!=query){bucket=next;query=text;ShowMatches();}
                }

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
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                Small($"{Store.Bytes(row.length)}　参照元 {row.owners.Count} 件");
                                GUILayout.FlexibleSpace();
                                ColorSmallButton("詳細・整理",()=>{
                                    picked=row;reviewed=false;scroll=Vector2.zero;
                                },row.Candidate?Amber:Cyan,row.Candidate);
                            }
                        }
                    }
                    if(last>0)
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            using(new EditorGUI.DisabledScope(auditPage==0))SmallButton("← 前へ",()=>{auditPage--;scroll=Vector2.zero;});
                            using(new EditorGUI.DisabledScope(auditPage==last))SmallButton("次へ →",()=>{auditPage++;scroll=Vector2.zero;});
                        }
                    }
                }
            }

            if(!VerifiedVault)return;
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("一時退避（隔離）と復元・完全削除",Amber);
                Small("隔離したファイルは Assets の外へ退避されています。問題なければ下のボタンで完全削除して容量を空けられます。");
                ColorSmallButton("隔離記録を読み直す",LoadVault,Cyan,false);
                if(vault==null)return;
                if(unreadable>0)Small("読み込めない記録があります。管理データを確認してください。");
                if(vault.Count==0)Small("現在、隔離中のファイルはありません。");
                foreach(var item in vault)
                {
                    using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        P($"[{item.state}] {item.path}");
                        Small($"{item.utc}  ID: {item.id}");
                        if(item.state!="復元済み" && item.state!="完全削除済み")
                        {
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                ColorSmallButton("↺ 元の場所へ復元",()=>{
                                    if(!Confirm("元のパスへ復元",item.path+"\nGUID・ハッシュ・既存ファイルを確認して元の場所へ戻します。","復元する"))return;
                                    Vault.Restore(item);audit=null;LoadVault();Notice("元の場所へ復元しました："+item.path);
                                },Emerald,false);
                                ColorSmallButton("✕ 隔離データを完全削除",()=>{
                                    if(!Confirm("隔離データを完全削除",
                                        item.path+"\n\n退避フォルダ内のバックアップ実体を完全に削除して空き容量を確保します。\n※この操作は元に戻せません。",
                                        "完全削除する"))return;
                                    Vault.Purge(item);LoadVault();Notice("隔離データを完全削除しました："+item.path);
                                },Danger,false);
                            }
                        }
                    }
                }
            }
        }

        void AssetDetail(AssetInfo row)
        {
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("ファイル詳細",row.Candidate?Amber:Cyan);
                P(row.path+"  ("+Store.Bytes(row.length)+")");
                if(row.duplicate!=null)P("本体が一致: "+row.duplicate+"（.metaは比較対象外）");
                if(row.reason!="")P("保留理由: "+row.reason);
                if(row.owners.Count>0)
                {
                    Small($"参照元（{row.owners.Count} 件）：");
                    foreach(var owner in row.owners.Take(15))Small("← "+owner);
                    if(row.owners.Count>15)Small("ほか "+(row.owners.Count-15)+" 件");
                }
                if(row.Candidate)
                {
                    Space();
                    Small("保存済みのシーン・Prefab等からの直接参照はありません（スクリプトからの動的読み込みは除く）。");
                    if(VerifiedVault)
                    {
                        reviewed=NeonToggle("使っていないことを自分で確認した",reviewed,Amber);
                        using(new EditorGUI.DisabledScope(!reviewed))
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            ColorSmallButton("一時退避（隔離）する",()=>{
                                if(!Confirm("一時退避（隔離）の確認",row.path+"\n\nアセットと .meta を Assets の外へ移動します（あとから元の場所へ復元できます）。","隔離する"))return;
                                var item=Vault.Hold(row.path,row.guid,reviewed);
                                LoadVault();audit=null;picked=null;
                                Notice("一時退避（隔離）しました。復元用データ: "+Store.Folder+"/"+item.Dir);
                            },Amber,true);

                            ColorSmallButton("✕ 完全に削除する",()=>{
                                if(!Confirm("完全削除の確認",
                                    row.path+"\n\nこのアセットをUnityプロジェクトから完全に削除（OSのゴミ箱へ移動）します。\n※迷う場合は先に「一時退避（隔離）」をおすすめします。",
                                    "完全に削除する"))return;
                                Gate.Clean();
                                bool ok=AssetDatabase.MoveAssetToTrash(row.path);
                                Gate.Need(ok,"削除に失敗しました。ファイルが開かれていないか確認してください。");
                                AssetDatabase.Refresh();
                                audit=null;picked=null;
                                Notice("アセットを完全に削除しました（OSのゴミ箱へ移動）："+row.path);
                            },Danger,false);
                        }
                    }
                }
                Space();
                ColorSmallButton("詳細を閉じる",()=>picked=null,Cyan,false);
            }
        }
    }
}
