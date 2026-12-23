using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        // ==================== 3. 診断タブ（計測・エラー出力・事故防止・元に戻す） ====================
        void DiagnosisUnifiedPanel()
        {
            var targetRoot=EnsureActiveAvatarPicker();
            Space();

            // ① コンパイル・Consoleエラー出力（0.4秒スロットルキャッシュ）
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GetCachedConsoleCounts(out int errCount,out int warnCount,out var preview);
                SectionHeader(errCount>0?$"コンパイル・Console エラー（{errCount} 件）":"コンパイル・Console エラー（0 件・正常）",errCount>0?Danger:Emerald);
                Small($"警告 {warnCount} 件 ／ 保存先：{Store.Folder}/ErrorLogs/");
                if(errCount>0 && preview!=null)
                {
                    foreach(var it in preview)
                        Small("・"+(it.firstLine.Length>90?it.firstLine.Substring(0,90)+"…":it.firstLine));
                    if(errCount>preview.Count)Small($"ほか {errCount-preview.Count} 件…");
                }
                using(new EditorGUILayout.HorizontalScope())
                {
                    using(new EditorGUI.DisabledScope(errCount==0))
                    {
                        ColorSmallButton("エラーをコピー",()=>Notice(ConsoleErrorExporter.CopyErrorsToClipboard()),errCount>0?Danger:Cyan,errCount>0);
                        ColorSmallButton("テキスト保存",()=>{
                            string msg=ConsoleErrorExporter.SaveErrorsToFile(out _);
                            Notice(msg);
                        },Emerald,errCount>0);
                    }
                    ColorSmallButton("保存先を開く",()=>ConsoleErrorExporter.OpenLogFolder(),Cyan,false);
                }
            }

            if(!targetRoot)
            {
                Space();
                EditorGUILayout.HelpBox("上の「アバター」欄にアバターを選ぶと、計測・事故防止・元に戻すが利用できます。",MessageType.Info);
                Space();
                showSceneDiagFoldout=EditorGUILayout.Foldout(showSceneDiagFoldout,"シーン参照・負荷チェック（詳細）",true);
                if(showSceneDiagFoldout)Diagnosis();
                return;
            }

            // ② アップロード前計測
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("アップロード前の計測",Cyan);
                Small("ポリゴン数・揺れもの・テクスチャ容量の目安を確認できます。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("かんたん計測",()=>{
                        preCheckReport=PreUploadCheck.Measure(targetRoot,false);
                        Notice("現在の状態を計測しました（ランク目安："+preCheckReport.pcRank+"）。");
                    },Cyan,false);
                    ColorSmallButton("ビルド後計測",()=>{
                        preCheckReport=PreUploadCheck.Measure(targetRoot,true);
                        Notice("NDMF・AAO・圧縮適用後の目安を計測しました。");
                    },Cyan,true);
                }
                if(preCheckReport!=null)
                {
                    Space();
                    P("PCランク目安："+preCheckReport.pcRank);
                    Small($"ポリゴン数：{preCheckReport.triangles:N0}　メッシュ：{preCheckReport.skinnedMeshes}　マテリアル枠：{preCheckReport.materialSlots}");
                    Small($"揺れもの：{preCheckReport.activePhysBones} 個（影響ボーン {preCheckReport.pbAffectedTransforms} 本 / 停止中 {preCheckReport.disabledPhysBones} 個）　Contact：{preCheckReport.contacts}");
                    string texLine=preCheckReport.postBuildTextureMb.HasValue
                        ? $"テクスチャ容量：{preCheckReport.textureMb:0.0} MB → ビルド後 {preCheckReport.postBuildTextureMb.Value:0.0} MB"
                        : $"テクスチャ容量（現在）：約 {preCheckReport.textureMb:0.0} MB";
                    Small(texLine);
                    if(!string.IsNullOrEmpty(preCheckReport.postBuildSummary))Small(preCheckReport.postBuildSummary);
                    Space();
                    foreach(var tip in preCheckReport.tips)Small(tip);
                }
            }

            // ③ 事故防止チェックと修正提案（すべて元に戻せます）
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("事故防止",Amber);
                Small("未使用PB・描画順ズレ・未同期シェイプキーを検出してワンクリック修正できます。");
                ColorSmallButton("✦ 事故防止チェック",()=>{
                    pbCache=PhysBoneManager.Analyze(targetRoot);
                    queuePlan=MaterialStudio.AnalyzeRenderQueues(targetRoot,matExcludedRoots);
                    if(!syncBodyRenderer)syncBodyRenderer=BlendshapeSyncAuto.FindDefaultBody(targetRoot);
                    syncCandidates=(BlendshapeSyncAuto.IsInstalled() && syncBodyRenderer)
                        ? BlendshapeSyncAuto.Scan(targetRoot,syncBodyRenderer)
                        : new List<BlendshapeSyncCandidate>();
                    diagAdviceScanned=true;
                    Notice("事故防止チェックを完了しました。");
                },Amber,true);

                if(diagAdviceScanned)
                {
                    int unusedPb=pbCache!=null?pbCache.Count(x=>x.usage==PbUsageKind.UnusedHidden && x.isEnabled):0;
                    int queueDiffs=queuePlan!=null?queuePlan.Count(x=>x.currentQueue!=x.suggestedQueue):0;
                    int unsyncedShapes=syncCandidates!=null?syncCandidates.Sum(c=>c.newMatches.Count):0;
                    int totalAdvice=(unusedPb>0?1:0)+(queueDiffs>0?1:0)+(unsyncedShapes>0?1:0);

                    if(totalAdvice==0)
                    {
                        Small("✓ 大きな不具合候補は見つかりませんでした！");
                    }
                    else
                    {
                        if(unusedPb>0)
                        {
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                Small($"・非表示で未使用の揺れものが {unusedPb} 件 ON のままです");
                                if(GUILayout.Button("停止する",GUILayout.Width(68)))
                                {
                                    Later(()=>{
                                        string msg=PhysBoneManager.AutoSyncHiddenPhysBones(targetRoot,pbCache);
                                        pbCache=PhysBoneManager.Analyze(targetRoot);
                                        InvalidateUndoCache();
                                        Notice(msg);
                                    });
                                }
                            }
                        }
                        if(queueDiffs>0)
                        {
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                Small($"・描画順（レンダーキュー）の調整候補が {queueDiffs} 箇所あります");
                                if(GUILayout.Button("整える",GUILayout.Width(68)))
                                {
                                    Later(()=>{
                                        string msg=MaterialStudio.ApplyRenderQueues(targetRoot,queuePlan);
                                        queuePlan=MaterialStudio.AnalyzeRenderQueues(targetRoot,matExcludedRoots);
                                        InvalidateUndoCache();
                                        Notice(msg);
                                    });
                                }
                            }
                        }
                        if(unsyncedShapes>0 && syncBodyRenderer)
                        {
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                Small($"・素体と一致する未同期シェイプキーが {unsyncedShapes} 件あります");
                                if(GUILayout.Button("同期追加",GUILayout.Width(68)))
                                {
                                    Later(()=>{
                                        string msg=BlendshapeSyncAuto.Apply(targetRoot,syncBodyRenderer,syncCandidates);
                                        syncCandidates=BlendshapeSyncAuto.Scan(targetRoot,syncBodyRenderer);
                                        Notice(msg);
                                    });
                                }
                            }
                        }
                    }
                }
            }

            // ④ 元に戻す（カテゴリ別＋個別履歴）
            Space();
            DrawSplitUndoCard(targetRoot);

            // ⑤ シーン参照・負荷チェック（初期ProjectManagerの診断機能）
            Space();
            showSceneDiagFoldout=EditorGUILayout.Foldout(showSceneDiagFoldout,"シーン参照・FaceEmo・負荷チェック（詳細）",true);
            if(showSceneDiagFoldout)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    Diagnosis();
            }
        }

        void DrawSplitUndoCard(GameObject targetRoot)
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var snaps=GetCachedUndoList(targetRoot);
                int matCount=snaps.Count(s=>SetupUndo.MatchesCategory(s,SetupUndoCategory.Material));
                int pbCount=snaps.Count(s=>SetupUndo.MatchesCategory(s,SetupUndoCategory.PhysBone));
                SectionHeader($"元に戻す（合計 {snaps.Count} 件）",Amber);
                Small("マテリアルだけ・揺れもの（ボーン）だけなど、カテゴリ別または履歴ごとに個別で元に戻せます。");

                Space();
                Small($"■ マテリアル（明るさ・輪郭線・描画順）：記録 {matCount} 件");
                using(new EditorGUI.DisabledScope(matCount==0))
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("マテリアルを1つ戻す",()=>{
                        queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.Material,false);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Purple,matCount>0);
                    ColorSmallButton("マテリアルを全部戻す",()=>{
                        if(!Confirm("マテリアルを元に戻す","マテリアル変更の記録をすべて元に戻しますか？\n※揺れもの設定は維持されます。","マテリアルを戻す"))return;
                        queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.Material,true);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Danger,false);
                }

                Space();
                Small($"■ 揺れもの（PhysBone）：記録 {pbCount} 件");
                using(new EditorGUI.DisabledScope(pbCount==0))
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("揺れものを1つ戻す",()=>{
                        pbCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.PhysBone,false);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Emerald,pbCount>0);
                    ColorSmallButton("揺れものを全部戻す",()=>{
                        if(!Confirm("揺れものを元に戻す","揺れもの（PhysBone）変更の記録をすべて元に戻しますか？\n※マテリアル設定は維持されます。","揺れものを戻す"))return;
                        pbCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.PhysBone,true);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Danger,false);
                }

                Space();
                using(new EditorGUI.DisabledScope(snaps.Count==0))
                {
                    ColorSmallButton("すべて最初の状態まで戻す",()=>{
                        if(!Confirm("最初の状態に戻す","マテリアル・揺れものを含むすべての記録を元に戻しますか？","すべて戻す"))return;
                        pbCache=null;queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.RestoreLast(targetRoot,true);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Danger,false);
                }

                if(snaps.Count>0)
                {
                    Space();
                    Small("履歴から個別に選んで戻す：");
                    foreach(var s in snaps.AsEnumerable().Reverse().Take(10))
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            Small($"・{s.utc} {SetupUndo.CategoryTag(s)} {s.label}");
                            if(GUILayout.Button("戻す",GUILayout.Width(48)))
                            {
                                string id=s.id;
                                Later(()=>{
                                    pbCache=null;queuePlan=null;unusedMatCountCache=null;
                                    string msg=SetupUndo.RestoreById(targetRoot,id);
                                    InvalidateUndoCache();
                                    Notice(msg);
                                });
                            }
                        }
                    }
                }
            }
        }
    }
}
