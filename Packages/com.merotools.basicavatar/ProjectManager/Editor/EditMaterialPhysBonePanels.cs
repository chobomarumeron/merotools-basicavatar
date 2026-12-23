using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        // ==================== マテリアル除外リスト永続化 ====================
        static string MatExclPrefKey(GameObject avatarRoot)
        {
            if(!avatarRoot)return null;
            string scenePath=avatarRoot.scene.IsValid()?avatarRoot.scene.path:"";
            return "MeroTools.PM.MatExcl."+Hash128.Compute(scenePath+"|"+avatarRoot.name);
        }

        static string GetRelativePathFromAvatar(Transform avatarRoot,Transform target)
        {
            if(!avatarRoot || !target)return null;
            if(target==avatarRoot)return "__ROOT__";
            if(target.IsChildOf(avatarRoot))
            {
                var stack=new List<string>();
                for(var cur=target;cur && cur!=avatarRoot;cur=cur.parent)
                    stack.Add(cur.name);
                stack.Reverse();
                return string.Join("/",stack);
            }
            return "__SCENE__/"+target.name;
        }

        void SaveMatExcludedRoots(GameObject avatarRoot)
        {
            string key=MatExclPrefKey(avatarRoot);
            if(string.IsNullOrEmpty(key))return;
            matExcludedRoots.RemoveAll(x=>!x);
            var paths=new List<string>();
            foreach(var go in matExcludedRoots)
            {
                string p=GetRelativePathFromAvatar(avatarRoot.transform,go.transform);
                if(!string.IsNullOrEmpty(p) && !paths.Contains(p))paths.Add(p);
            }
            if(paths.Count==0)EditorPrefs.DeleteKey(key);
            else EditorPrefs.SetString(key,string.Join("\n",paths));
        }

        void LoadMatExcludedRoots(GameObject avatarRoot)
        {
            matExcludedRoots.Clear();
            string key=MatExclPrefKey(avatarRoot);
            if(string.IsNullOrEmpty(key) || !EditorPrefs.HasKey(key))return;
            string raw=EditorPrefs.GetString(key,"");
            if(string.IsNullOrEmpty(raw))return;
            var sceneRoots=avatarRoot.scene.IsValid()?avatarRoot.scene.GetRootGameObjects():Array.Empty<GameObject>();
            foreach(var line in raw.Split('\n'))
            {
                string p=line.Trim();
                if(string.IsNullOrEmpty(p))continue;
                GameObject found=null;
                if(p=="__ROOT__")found=avatarRoot;
                else if(p.StartsWith("__SCENE__/",StringComparison.Ordinal))
                {
                    string n=p.Substring("__SCENE__/".Length);
                    found=sceneRoots.FirstOrDefault(r=>r && r.name==n);
                }
                else
                {
                    var tr=avatarRoot.transform.Find(p);
                    if(tr)found=tr.gameObject;
                }
                if(found && !matExcludedRoots.Contains(found))matExcludedRoots.Add(found);
            }
        }

        // ==================== 2. マテリアル ====================
        void FinishMaterialSubTab(GameObject targetRoot)
        {
            Small("元のマテリアルは上書きせず、専用フォルダへ複製してから調整します。いつでも「診断」タブまたは下のボタンから元に戻せます。");
            showMatFolderSettings=EditorGUILayout.Foldout(showMatFolderSettings,"複製先フォルダ："+MaterialStudio.ResolveMaterialFolder(targetRoot),true);
            if(showMatFolderSettings)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    Small("空欄なら専用シーン横の Materials フォルダへ自動保存されます。");
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        SmallButton("保存先フォルダを選ぶ",()=>{
                            string picked=EditorUtility.OpenFolderPanel("複製マテリアルの保存先（Assets内）",Application.dataPath,"");
                            if(string.IsNullOrEmpty(picked))return;
                            string norm=picked.Replace('\\','/');
                            string data=Application.dataPath.Replace('\\','/');
                            if(norm.StartsWith(data,StringComparison.OrdinalIgnoreCase))
                            {
                                MaterialStudio.CustomFolder="Assets"+norm.Substring(data.Length);
                                Notice("保存先フォルダを設定しました："+MaterialStudio.CustomFolder);
                            }
                            else Notice("プロジェクトの Assets フォルダ内を選んでください。",MessageType.Warning);
                        });
                        SmallButton("既定に戻す",()=>{ MaterialStudio.CustomFolder=""; Notice("保存先を既定フォルダへ戻しました。"); });
                    }
                }
            }

            // 除外オブジェクト（配下も含めて除外・アバターごとに記憶）
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("除外オブジェクト（配下も対象外・自動記憶）",Amber);
                Small("ここへD&Dしたパーツと配下は、明るさ・アウトライン・レンダーキューの対象外になります。");
                matExcludedRoots.RemoveAll(x=>!x);
                using(new EditorGUILayout.HorizontalScope())
                {
                    var added=(GameObject)EditorGUILayout.ObjectField("除外を追加 (D&D)",null,typeof(GameObject),true);
                    if(added && !matExcludedRoots.Contains(added))
                    {
                        matExcludedRoots.Add(added);
                        SaveMatExcludedRoots(targetRoot);
                        queuePlan=null;
                        Notice($"「{added.name}」（配下含む）を除外に追加・記憶しました。");
                    }
                    if(GUILayout.Button("選択中を追加",GUILayout.Width(86)) && Selection.activeGameObject)
                    {
                        var sel=Selection.activeGameObject;
                        if(!matExcludedRoots.Contains(sel))
                        {
                            matExcludedRoots.Add(sel);
                            SaveMatExcludedRoots(targetRoot);
                            queuePlan=null;
                            Notice($"「{sel.name}」（配下含む）を除外に追加・記憶しました。");
                        }
                    }
                }
                if(matExcludedRoots.Count>0)
                {
                    for(int i=matExcludedRoots.Count-1;i>=0;i--)
                    {
                        var ex=matExcludedRoots[i];
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            Small($"・{ex.name}（配下含む）");
                            GUILayout.FlexibleSpace();
                            if(GUILayout.Button("×",GUILayout.Width(24)))
                            {
                                matExcludedRoots.RemoveAt(i);
                                SaveMatExcludedRoots(targetRoot);
                                queuePlan=null;
                            }
                        }
                    }
                    if(matExcludedRoots.Count>1)
                    {
                        ColorSmallButton("除外をすべて解除",()=>{
                            matExcludedRoots.Clear();
                            SaveMatExcludedRoots(targetRoot);
                            queuePlan=null;
                            Notice("除外リストを解除しました。");
                        },Amber,false);
                    }
                }
            }

            // A. 明るさ統一
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("① 明るさ統一",Purple);
                Small("基準パーツの明るさ・ライティングを髪や衣装へそろえます。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    lightRefObj=(GameObject)EditorGUILayout.ObjectField("基準パーツ",lightRefObj,typeof(GameObject),true);
                    if(GUILayout.Button("選択中",GUILayout.Width(54)) && Selection.activeGameObject)
                        lightRefObj=Selection.activeGameObject;
                }
                lightSkipFace=NeonToggle("顔・瞳は残す（おすすめ）",lightSkipFace,Purple);
                lightSkipSpecial=NeonToggle("発光・半透明は残す",lightSkipSpecial,Purple);
                using(new EditorGUI.DisabledScope(!lightRefObj))
                    ColorButton("✦ 明るさ統一",()=>{
                        string msg=MaterialStudio.SyncLightingFromReference(targetRoot,lightRefObj,lightSkipFace,lightSkipSpecial,matExcludedRoots);
                        unusedMatCountCache=null;InvalidateUndoCache();
                        Notice(msg);
                    },Purple,true);
            }

            // B. アウトライン統一
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("② アウトライン統一",Purple);
                Small("メイン画像を輪郭線になじませ、自然なアウトラインを一括設定します。");
                outlineWidth=EditorGUILayout.Slider("線の太さ",outlineWidth,0.01f,0.12f);
                outlineTint=EditorGUILayout.ColorField("線の暗さ・色味",outlineTint);
                outlineUseMainTex=NeonToggle("メイン画像をなじませる（おすすめ）",outlineUseMainTex,Purple);
                outlineSkipFace=NeonToggle("顔・瞳はつけない（おすすめ）",outlineSkipFace,Purple);
                outlineSkipTrans=NeonToggle("半透明パーツはつけない",outlineSkipTrans,Purple);
                ColorButton("✦ アウトライン統一",()=>{
                    string msg=MaterialStudio.ApplyOutline(targetRoot,outlineWidth,outlineTint,outlineUseMainTex,outlineSkipFace,outlineSkipTrans,matExcludedRoots);
                    unusedMatCountCache=null;InvalidateUndoCache();
                    Notice(msg);
                },Purple,false);
            }

            // C. レンダーキューチェック
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("③ レンダーキューチェック",Cyan);
                Small("前髪透過を壊さず、体→服→髪→瞳・まつげ→半透明の順に整えます。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("✦ レンダーキューチェック",()=>{
                        queuePlan=MaterialStudio.AnalyzeRenderQueues(targetRoot,matExcludedRoots);
                        int diffs=queuePlan.Count(x=>x.currentQueue!=x.suggestedQueue);
                        Notice(diffs>0?$"調整候補が {diffs} 箇所見つかりました。内容を確認して適用できます。":"すべての描画順はすでに適切です！");
                    },Cyan,true);
                    if(queuePlan!=null)
                        showQueueNumbers=GUILayout.Toggle(showQueueNumbers,"数値表示",GUILayout.Width(70));
                }
                if(queuePlan!=null)
                {
                    var diffs=queuePlan.Where(x=>x.currentQueue!=x.suggestedQueue).ToList();
                    if(diffs.Count==0) Small("変更が必要なマテリアルはありません。");
                    else
                    {
                        foreach(var item in diffs.Take(25))
                        {
                            string num=showQueueNumbers?$" ({item.currentQueue}→{item.suggestedQueue})":"";
                            string st=item.hasStencil?" [透過あり]":"";
                            item.selected=NeonToggle($"{item.renderer.name}：{item.roleLabel}{st}{num}",item.selected,Cyan);
                        }
                        if(diffs.Count>25)Small($"ほか {diffs.Count-25} 件…");
                        ColorButton("✦ レンダーキュー適用",()=>{
                            string msg=MaterialStudio.ApplyRenderQueues(targetRoot,queuePlan);
                            unusedMatCountCache=null;InvalidateUndoCache();
                            Notice(msg);
                        },Cyan,true);
                    }
                }
            }

            // D. 超激熱（遊び機能：最小UI）
            Space();
            using(new EditorGUILayout.HorizontalScope())
            {
                var selObj=Selection.activeGameObject;
                using(new EditorGUI.DisabledScope(!selObj))
                    RainbowButton("✦ 超激熱",()=>{
                        string msg=MaterialStudio.ApplyRainbowEmission(targetRoot,selObj);
                        unusedMatCountCache=null;InvalidateUndoCache();
                        Notice(msg);
                    });
                var snapsCheck=GetCachedUndoList(targetRoot);
                int matCnt=snapsCheck.Count(s=>SetupUndo.MatchesCategory(s,SetupUndoCategory.Material));
                using(new EditorGUI.DisabledScope(matCnt==0))
                    ColorSmallButton("↺ 戻す",()=>{
                        queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.Material,false);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Amber,false);
            }

            // E. マテリアルだけ元に戻す（キャッシュ利用）
            var snaps=GetCachedUndoList(targetRoot);
            int matCount=snaps.Count(s=>SetupUndo.MatchesCategory(s,SetupUndoCategory.Material));
            if(matCount>0)
            {
                Space();
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton($"↺ 1つ戻す（{matCount}件）",()=>{
                        queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.Material,false);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Amber,false);
                    ColorSmallButton("↺ 全部戻す",()=>{
                        if(!Confirm("マテリアルを元に戻す","マテリアル（明るさ・輪郭線・描画順）の変更記録をすべて元に戻しますか？\n※揺れもの設定は維持されます。","マテリアルを戻す"))return;
                        queuePlan=null;unusedMatCountCache=null;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.Material,true);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Danger,false);
                }
            }

            // E. 複製マテリアル削除
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("複製マテリアル削除",Amber);
                Small("使われていない複製マテリアルだけを安全に掃除します。");
                if(unusedMatCountCache.HasValue)
                    Small($"未使用マテリアル：{unusedMatCountCache.Value} 個");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("未使用を確認",()=>{
                        var unused=MaterialStudio.FindUnusedGeneratedMaterials(targetRoot);
                        unusedMatCountCache=unused.Count;
                        Notice(unused.Count>0?$"使われていない複製マテリアルが {unused.Count} 個見つかりました。":"未使用の複製マテリアルはありません。");
                    },Cyan,false);
                    ColorSmallButton("✕ 複製マテリアル削除",()=>{
                        var unused=MaterialStudio.FindUnusedGeneratedMaterials(targetRoot);
                        unusedMatCountCache=unused.Count;
                        if(unused.Count==0)
                        {
                            Notice("削除できる未使用マテリアルはありません。");
                            return;
                        }
                        if(!Confirm("複製マテリアル削除",
                            $"このツールが作成したフォルダ内で、現在のシーン上で使われていないマテリアル {unused.Count} 個を削除します。\n※使用中のマテリアルや元のアセットは削除されません。",
                            "一括削除する"))return;
                        string msg=MaterialStudio.DeleteUnusedGeneratedMaterials(targetRoot);
                        unusedMatCountCache=0;
                        Notice(msg);
                    },Danger,unusedMatCountCache.GetValueOrDefault()>0);
                }
            }
        }

        // ==================== 3. 揺れもの（PB） ====================
        void FinishPhysBoneSubTab(GameObject targetRoot)
        {
            if(pbCache==null || pbCacheRoot!=targetRoot)
            {
                pbCache=PhysBoneManager.Analyze(targetRoot);
                pbCacheRoot=targetRoot;
            }

            // A. 選択パーツから揺れON/OFF
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("① 画面・Hierarchyで選んだパーツの揺れ制御",Emerald);
                var sel=Selection.activeGameObject;
                bool selInAvatar=sel && sel.transform.IsChildOf(targetRoot.transform) && sel!=targetRoot;
                if(!selInAvatar)
                {
                    Small("Scene画面またはHierarchyで、髪・スカート・リボンなどのパーツをクリックすると紐づく揺れものが表示されます。");
                }
                else
                {
                    var hits=PhysBoneManager.FilterForSelection(pbCache,sel);
                    Small($"選択中：{sel.name}（紐づく揺れもの {hits.Count} 件）");
                    if(hits.Count==0) Small("このパーツを揺らしているPhysBoneは見つかりませんでした。");
                    else
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            ColorSmallButton("このパーツを揺らす（ON）",()=>{
                                PhysBoneManager.SetEnabled(targetRoot,hits.Select(h=>h.component),true,sel.name+" を揺らす");
                                pbCache=PhysBoneManager.Analyze(targetRoot);
                                InvalidateUndoCache();
                                Notice(sel.name+" の揺れものを有効にしました。");
                            },Emerald,true);
                            ColorSmallButton("揺らさない（OFF）",()=>{
                                PhysBoneManager.SetEnabled(targetRoot,hits.Select(h=>h.component),false,sel.name+" を揺らさない");
                                pbCache=PhysBoneManager.Analyze(targetRoot);
                                InvalidateUndoCache();
                                Notice(sel.name+" の揺れものを無効にしました（削除していません）。");
                            },Danger,false);
                        }
                        foreach(var h in hits.Take(12))
                        {
                            string state=h.isEnabled?"ON ":"OFF";
                            string shared=h.IsSharedAcrossVisible?" ⚠他パーツと共有中":"";
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                Small($"[{state}] {h.displayName}{shared}");
                                if(GUILayout.Button(h.isEnabled?"止める":"揺らす",GUILayout.Width(58)))
                                {
                                    Later(()=>{
                                        PhysBoneManager.SetEnabled(targetRoot,new[]{h.component},!h.isEnabled,h.displayName+" 切替");
                                        pbCache=PhysBoneManager.Analyze(targetRoot);
                                        InvalidateUndoCache();
                                    });
                                }
                            }
                        }
                    }
                }
            }

            // B. 非表示パーツの自動整理（着替えアニメ保護）
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("② 非表示パーツの揺れものを安全に自動整理",Amber);
                Small("着替えメニューやアニメーションで表示される衣装の揺れものは自動で保護します。");
                int inUse=pbCache.Count(x=>x.usage==PbUsageKind.ActiveInUse);
                int animProt=pbCache.Count(x=>x.usage==PbUsageKind.ProtectedByAnimation);
                int unusedOn=pbCache.Count(x=>x.usage==PbUsageKind.UnusedHidden && x.isEnabled);
                int unusedOff=pbCache.Count(x=>x.usage==PbUsageKind.UnusedHidden && !x.isEnabled);
                Small($"使用中 {inUse} 件 ／ 着替えアニメ保護 {animProt} 件 ／ 未使用（停止可）{unusedOn} 件（停止済 {unusedOff} 件）");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("再スキャン",()=>{ pbCache=PhysBoneManager.Analyze(targetRoot); Notice("揺れものを再スキャンしました。"); },Cyan,false);
                    ColorSmallButton("未使用を自動整理",()=>{
                        string msg=PhysBoneManager.AutoSyncHiddenPhysBones(targetRoot,pbCache);
                        pbCache=PhysBoneManager.Analyze(targetRoot);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Amber,unusedOn>0);
                }
            }

            showAllPbs=EditorGUILayout.Foldout(showAllPbs,$"詳細：すべての揺れもの一覧（{pbCache.Count} 件）",true);
            if(showAllPbs)
            {
                foreach(var h in pbCache.Take(40))
                {
                    string kind=h.usage==PbUsageKind.ActiveInUse?"使用中":h.usage==PbUsageKind.ProtectedByAnimation?"着替え保護":h.usage==PbUsageKind.UnusedHidden?"未使用":"ギミック";
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        Small($"[{(h.isEnabled?"ON":"OFF")}] {h.displayName}（{kind}）");
                        if(GUILayout.Button(h.isEnabled?"止める":"揺らす",GUILayout.Width(56)))
                        {
                            Later(()=>{
                                PhysBoneManager.SetEnabled(targetRoot,new[]{h.component},!h.isEnabled,h.displayName+" 切替");
                                pbCache=PhysBoneManager.Analyze(targetRoot);
                                InvalidateUndoCache();
                            });
                        }
                    }
                }
            }

            var pbSnaps=GetCachedUndoList(targetRoot);
            int pbCount=pbSnaps.Count(s=>SetupUndo.MatchesCategory(s,SetupUndoCategory.PhysBone));
            if(pbCount>0)
            {
                Space();
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton($"↺ 1つ戻す（{pbCount}件）",()=>{
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.PhysBone,false);
                        pbCache=PhysBoneManager.Analyze(targetRoot);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Amber,false);
                    ColorSmallButton("↺ 全部戻す",()=>{
                        if(!Confirm("揺れものを元に戻す","揺れもの（PhysBone）のON/OFF変更記録をすべて元に戻しますか？\n※マテリアル設定は維持されます。","揺れものを戻す"))return;
                        string msg=SetupUndo.Restore(targetRoot,SetupUndoCategory.PhysBone,true);
                        pbCache=PhysBoneManager.Analyze(targetRoot);
                        InvalidateUndoCache();
                        Notice(msg);
                    },Danger,false);
                }
            }
        }
    }
}
