using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] PackagePlan exportPlan;
        [NonSerialized] List<DetectedTransfer> detectedTransfers;
        [NonSerialized] bool transferScanDone;

        void InvalidateTransferScan(){ transferScanDone=false; detectedTransfers=null; }

        void EnsureTransferScan()
        {
            if(transferScanDone)return;
            transferScanDone=true;
            detectedTransfers=PackageExport.ScanTransferManifests(registry);
        }

        void OpenExportConfigurator(Entry entry)
        {
            var autoSaved=Gate.AutoSave?Gate.SaveDirtyScenes():Array.Empty<string>();
            exportPlan=PackageExport.Inspect(entry,excludeScriptsAndTools:true);
            draft=null;
            scroll=Vector2.zero;
            if(autoSaved.Length>0)Notice("未保存の変更を自動保存しました。書き出すフォルダを選んでください。");
            else Notice($"「{entry.label}」の書き出し設定を開きました。不要なフォルダはOFFにできます。");
        }

        void ExportConfiguratorPanel()
        {
            if(exportPlan==null)return;
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader($"引き継ぎパック書き出し：{exportPlan.entry.label}",Pink);
                Small($"シーン：{exportPlan.scenePath}");
                Small($"書き出し対象：{exportPlan.SelectedFileCount()} 件 ／ 合計約 {Store.Bytes(exportPlan.SelectedBytes())}");

                Space();
                bool nextExcl=NeonToggle($"スクリプト・ツール類を自動除外（除外中 {exportPlan.scriptCount} 件）",exportPlan.excludeScriptsAndTools,Emerald);
                if(nextExcl!=exportPlan.excludeScriptsAndTools)
                {
                    bool keepClone=exportPlan.cloneSceneForSafeTransfer;
                    bool keepMan=exportPlan.includeTransferManifest;
                    exportPlan=PackageExport.Inspect(exportPlan.entry,nextExcl);
                    exportPlan.cloneSceneForSafeTransfer=keepClone;
                    exportPlan.includeTransferManifest=keepMan;
                }
                exportPlan.cloneSceneForSafeTransfer=NeonToggle("移行先で上書きしないよう新シーンとして書き出す（衝突防止）",exportPlan.cloneSceneForSafeTransfer,Cyan);
                exportPlan.includeTransferManifest=NeonToggle("Project Manager 引き継ぎデータ（顔写真・タグ・除外設定）を同梱",exportPlan.includeTransferManifest,Pink);

                Space();
                SectionHeader($"含めるフォルダ（容量順：{exportPlan.folders.Count} フォルダ）",Purple);
                Small("移行先プロジェクトにすでにある共通素体・衣装フォルダはOFFにすると軽量＆既存を上書きしません。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(GUILayout.Button("全選択",GUILayout.Width(58)))
                        foreach(var f in exportPlan.folders)f.included=true;
                    if(GUILayout.Button("全解除",GUILayout.Width(58)))
                        foreach(var f in exportPlan.folders)f.included=false;
                    if(GUILayout.Button("100MB以上をOFF",GUILayout.Width(112)))
                        foreach(var f in exportPlan.folders)if(f.totalBytes>=100L*1024*1024)f.included=false;
                }
                foreach(var grp in exportPlan.folders.Take(30))
                {
                    string tag=grp.isToolFolder?" [ツール]":"";
                    string label=$"{grp.folderPath}{tag}  ({Store.Bytes(grp.totalBytes)} / {grp.files.Count}件)";
                    grp.included=NeonToggle(label,grp.included,grp.isToolFolder?Amber:Purple);
                }
                if(exportPlan.folders.Count>30)
                    Small($"ほか {exportPlan.folders.Count-30} フォルダ…");

                if(exportPlan.vpmPackages.Length>0)
                {
                    Space();
                    Small("移行先に必要なVPMパッケージ："+string.Join(", ",exportPlan.vpmPackages.Take(8))+(exportPlan.vpmPackages.Length>8?" ほか":""));
                    ColorSmallButton("必要VPM一覧をコピー",()=>{
                        EditorGUIUtility.systemCopyBuffer=string.Join("\n",exportPlan.vpmPackages);
                        Notice($"必要VPMパッケージ {exportPlan.vpmPackages.Length} 件をクリップボードへコピーしました。");
                    },Cyan,false);
                }

                Space();
                Small("※個人プロジェクト間の非破壊移行用です。購入素材を含むため第三者へ配布しないでください。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorButton("✦ 引き継ぎパックを書き出す",()=>{
                        string defaultName=PackageExport.SafeName(exportPlan.entry.label)+"_Transfer_"+DateTime.Now.ToString("yyyyMMdd")+".unitypackage";
                        string dest=EditorUtility.SaveFilePanel("引き継ぎパック (.unitypackage) を保存","",defaultName,"unitypackage");
                        if(string.IsNullOrEmpty(dest))return;
                        string savedPath=PackageExport.Export(exportPlan,dest,out int count);
                        exportPlan=null;
                        Notice($"引き継ぎパックを書き出しました（{count} 件）：{savedPath}");
                    },Pink,true);
                    ColorSmallButton("閉じる",()=>{ exportPlan=null; },Amber,false);
                }
            }
            Space();
        }

        void TransferHandoffBar()
        {
            EnsureTransferScan();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("他プロジェクトからの引き継ぎ",Cyan);
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("✦ 引き継ぎパックを読み込む",()=>{
                        string picked=EditorUtility.OpenFilePanel("引き継ぎパック (.unitypackage) を選択","","unitypackage");
                        if(string.IsNullOrEmpty(picked))return;
                        AssetDatabase.ImportPackage(picked,true);
                        InvalidateTransferScan();
                        Notice("インポート画面を開きました。完了後に下の「検出を更新」または「登録して開く」を押してください。");
                    },Cyan,true);
                    ColorSmallButton("検出を更新",()=>{
                        InvalidateTransferScan();
                        EnsureTransferScan();
                        int pending=detectedTransfers!=null?detectedTransfers.Count(x=>!x.alreadyRegistered):0;
                        Notice(pending>0?$"未登録の引き継ぎアバターを {pending} 件検出しました！":"未登録の引き継ぎパックは見つかりませんでした。");
                    },Purple,false);
                }

                var pendingList=detectedTransfers?.Where(x=>!x.alreadyRegistered).ToList();
                if(pendingList!=null && pendingList.Count>0)
                {
                    Space();
                    foreach(var dt in pendingList)
                    {
                        using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            P($"✦ 検出：{dt.manifest.label}（元：{dt.manifest.sourceProject} / {dt.manifest.exportedUtc}）");
                            if(dt.missingVpmPackages.Length>0)
                            {
                                Small("⚠ 不足しているVPMパッケージ："+string.Join(", ",dt.missingVpmPackages));
                            }
                            else
                            {
                                Small("✔ 必要なVPMパッケージはすべて導入済みです");
                            }
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                ColorSmallButton("✦ 一覧へ登録して開く",()=>{
                                    var added=PackageExport.RegisterDetectedTransfer(dt,registry);
                                    InvalidateTransferScan();
                                    ReloadRegistry();
                                    OpenScene(added.sceneGuid,false);
                                    Notice($"「{added.label}」を引き継ぎ登録して開きました！");
                                },Emerald,true);
                                ColorSmallButton("登録のみ",()=>{
                                    var added=PackageExport.RegisterDetectedTransfer(dt,registry);
                                    InvalidateTransferScan();
                                    ReloadRegistry();
                                    Notice($"「{added.label}」を登録済みアバターへ追加しました！");
                                },Cyan,false);
                            }
                        }
                    }
                }
            }
        }
    }
}
