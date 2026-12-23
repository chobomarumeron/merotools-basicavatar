using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        static readonly string[] BasicStepLabels={
            "Anchor Object 作成",
            "MA MeshSettings（ルート＋配下同期）",
            "AAO Trace And Optimize",
            "VRCFury Fix Write Defaults (Auto)",
            "テクスチャ圧縮（Texture Budget / LAC）",
            "MA Floor Adjuster（床・視点調整）"
        };

        [SerializeField] int finishSubTab; // 0:セットアップ, 1:マテリアル, 2:揺れもの
        [NonSerialized] GameObject basicAvatar;
        [NonSerialized] Transform basicAnchorBone;
        [NonSerialized] GameObject basicLastRoot;
        [NonSerialized] bool basicInit;
        [NonSerialized] bool basicSyncChildren=true;
        [NonSerialized] readonly bool[] basicEnabled=new bool[BasicAvatarCore.StepCount];
        [NonSerialized] readonly List<string> basicLog=new List<string>();

        // OnGUI 軽量化キャッシュ
        [NonSerialized] readonly bool[] stepInstalledCache=new bool[BasicAvatarCore.StepCount];
        [NonSerialized] readonly bool[] stepPresentCache=new bool[BasicAvatarCore.StepCount];
        [NonSerialized] GameObject stepStatusCacheRoot;
        [NonSerialized] bool stepStatusCacheValid;
        [NonSerialized] List<SetupSnapshot> undoCache;
        [NonSerialized] GameObject undoCacheRoot;
        [NonSerialized] double consoleCacheTime=-10;
        [NonSerialized] int cachedErrCount, cachedWarnCount;
        [NonSerialized] List<ConsoleErrorItem> cachedErrPreview;
        [NonSerialized] UnityEngine.Object cachedBudgetComp;
        [NonSerialized] SerializedObject cachedBudgetSo;
        [NonSerialized] GUIStyle exWheelLabel;

        // 見た目（マテリアル）状態
        [NonSerialized] GameObject lightRefObj;
        [NonSerialized] bool lightSkipFace=true, lightSkipSpecial=true;
        [NonSerialized] float outlineWidth=0.04f;
        [NonSerialized] Color outlineTint=new Color(0.55f,0.55f,0.55f,1f);
        [NonSerialized] bool outlineUseMainTex=true, outlineSkipFace=true, outlineSkipTrans=true;
        [NonSerialized] bool showMatFolderSettings, showQueueNumbers;
        [NonSerialized] List<RenderQueuePlanItem> queuePlan;
        [NonSerialized] readonly List<GameObject> matExcludedRoots=new List<GameObject>();
        [NonSerialized] int? unusedMatCountCache;
        [NonSerialized] GameObject texPickerObj;
        [NonSerialized] List<Texture2D> texPickerList;
        [NonSerialized] GameObject texPickerLastObj;
        [NonSerialized] bool texShowConfiguredOnly;

        // 揺れもの（PB）状態
        [NonSerialized] List<PhysBoneInfo> pbCache;
        [NonSerialized] GameObject pbCacheRoot;
        [NonSerialized] bool showAllPbs;

        // 事前チェック・Playチェック状態
        [NonSerialized] PreUploadReport preCheckReport;
        [NonSerialized] int playCheckTab; // 0:EXメニュー(円形), 1:動き・AFK, 2:手・表情
        [NonSerialized] readonly List<(string title,UnityEngine.Object menu)> exMenuStack=new List<(string,UnityEngine.Object)>();
        [NonSerialized] ExControlItem activePuppet;
        [NonSerialized] SkinnedMeshRenderer syncBodyRenderer;
        [NonSerialized] List<BlendshapeSyncCandidate> syncCandidates;
        [NonSerialized] bool showLocomotionClipFoldout;
        [NonSerialized] bool showSceneDiagFoldout;
        [NonSerialized] bool diagAdviceScanned;

        void InvalidateUndoCache(){ undoCache=null; undoCacheRoot=null; }

        void InvalidateAvatarUiCaches()
        {
            stepStatusCacheValid=false;
            InvalidateUndoCache();
            consoleCacheTime=-10;
        }

        void DisposeUiCaches()
        {
            cachedBudgetSo?.Dispose();
            cachedBudgetSo=null;
            cachedBudgetComp=null;
        }

        List<SetupSnapshot> GetCachedUndoList(GameObject targetRoot)
        {
            if(!targetRoot)return new List<SetupSnapshot>();
            if(undoCache==null || undoCacheRoot!=targetRoot)
            {
                undoCache=SetupUndo.List(targetRoot);
                undoCacheRoot=targetRoot;
            }
            return undoCache;
        }

        void EnsureStepStatusCache(GameObject targetRoot)
        {
            if(stepStatusCacheValid && stepStatusCacheRoot==targetRoot)return;
            stepStatusCacheValid=true;
            stepStatusCacheRoot=targetRoot;
            for(int i=0;i<BasicAvatarCore.StepCount;i++)
            {
                stepInstalledCache[i]=BasicAvatarCore.IsInstalled(i);
                stepPresentCache[i]=targetRoot && BasicAvatarCore.IsPresent(targetRoot,i);
            }
        }

        void GetCachedConsoleCounts(out int errCount,out int warnCount,out List<ConsoleErrorItem> preview)
        {
            double now=EditorApplication.timeSinceStartup;
            if(now-consoleCacheTime>0.4)
            {
                consoleCacheTime=now;
                ConsoleErrorExporter.GetCounts(out cachedErrCount,out cachedWarnCount,out _);
                cachedErrPreview=cachedErrCount>0?ConsoleErrorExporter.CollectErrors(5):null;
            }
            errCount=cachedErrCount;
            warnCount=cachedWarnCount;
            preview=cachedErrPreview;
        }

        SerializedObject GetCachedBudgetSo(Component budgetComp)
        {
            if(!budgetComp)
            {
                DisposeUiCaches();
                return null;
            }
            if(cachedBudgetComp!=budgetComp || cachedBudgetSo==null || cachedBudgetSo.targetObject==null)
            {
                cachedBudgetSo?.Dispose();
                cachedBudgetComp=budgetComp;
                cachedBudgetSo=new SerializedObject(budgetComp);
            }
            else
            {
                cachedBudgetSo.UpdateIfRequiredOrScript();
            }
            return cachedBudgetSo;
        }

        void EnsureBasicInit()
        {
            if(basicInit)return;
            basicInit=true;
            for(int i=0;i<basicEnabled.Length;i++)
                basicEnabled[i]=EditorPrefs.GetBool("MeroTools.Basic.step"+i,true);
            basicSyncChildren=EditorPrefs.GetBool("MeroTools.Basic.syncChildren",true);
        }

        void SaveBasicPrefs()
        {
            for(int i=0;i<basicEnabled.Length;i++)
                EditorPrefs.SetBool("MeroTools.Basic.step"+i,basicEnabled[i]);
            EditorPrefs.SetBool("MeroTools.Basic.syncChildren",basicSyncChildren);
        }

        void AutoPickBasicAvatar()
        {
            var active=SceneManager.GetActiveScene();
            if(active.IsValid() && active.isLoaded && Gate.Avatar!=null)
            {
                var roots=active.GetRootGameObjects().Where(g=>g.GetComponent(Gate.Avatar)!=null).ToArray();
                if(roots.Length==1)
                {
                    if(!basicAvatar || basicAvatar.scene!=active)basicAvatar=roots[0];
                    return;
                }
            }
            if(!basicAvatar && Selection.activeGameObject)
            {
                var found=BasicAvatarCore.FindAvatarRoot(Selection.activeGameObject);
                if(found)basicAvatar=found;
            }
        }

        GameObject EnsureActiveAvatarPicker()
        {
            EnsureBasicInit();
            AutoPickBasicAvatar();
            var root=BasicAvatarCore.FindAvatarRoot(basicAvatar);
            if(root!=basicLastRoot)
            {
                MeroTools.MeshDeleter.MeshDeleterSceneTool.StopEditing();
                basicLastRoot=root;
                basicAnchorBone=root?BasicAvatarCore.GetHips(root):null;
                pbCache=null;queuePlan=null;preCheckReport=null;
                syncCandidates=null;diagAdviceScanned=false;
                LoadMatExcludedRoots(root);unusedMatCountCache=null;
                texPickerObj=null;texPickerList=null;texPickerLastObj=null;texShowConfiguredOnly=false;
                InvalidateAvatarUiCaches();
                DisposeUiCaches();
                syncBodyRenderer=root?BlendshapeSyncAuto.FindDefaultBody(root):null;
                lightRefObj=root?root.GetComponentsInChildren<Renderer>(true)
                    .FirstOrDefault(r=>r.name.IndexOf("Body",StringComparison.OrdinalIgnoreCase)>=0)?.gameObject:null;
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    basicAvatar=(GameObject)EditorGUILayout.ObjectField("アバター",basicAvatar,typeof(GameObject),true);
                    if(GUILayout.Button("選択取得",GUILayout.Width(62)))
                    {
                        var found=BasicAvatarCore.FindAvatarRoot(Selection.activeGameObject);
                        if(found)basicAvatar=found;
                        else Notice("Hierarchyでアバターを選択してください。",MessageType.Warning);
                    }
                }
            }
            return BasicAvatarCore.FindAvatarRoot(basicAvatar);
        }

        void SetupPanel()
        {
            var root=EnsureActiveAvatarPicker();

            finishSubTab=Mathf.Clamp(finishSubTab,0,4);
            using(new EditorGUILayout.HorizontalScope())
            {
                if(TileColored("セットアップ",CompactHeight,nav,Pink,false,finishSubTab==0))finishSubTab=0;
                if(TileColored("マテリアル",CompactHeight,nav,Purple,false,finishSubTab==1))finishSubTab=1;
                if(TileColored("揺れもの",CompactHeight,nav,Emerald,false,finishSubTab==2))finishSubTab=2;
            }
            GUILayout.Space(3);
            using(new EditorGUILayout.HorizontalScope())
            {
                if(TileColored("メッシュ削除",CompactHeight,nav,Danger,false,finishSubTab==3))finishSubTab=3;
                if(TileColored("一括アップロード",CompactHeight,nav,Cyan,false,finishSubTab==4))finishSubTab=4;
            }
            Space();

            if(finishSubTab==4)
            {
                FinishBatchUploadSubTab();
                return;
            }

            if(!root)
            {
                EditorGUILayout.HelpBox("上の「アバター」欄にアバターを選ぶか、Sceneタブから専用シーンを開くと操作できます。",MessageType.Info);
                return;
            }

            if(finishSubTab==0) FinishBasicSubTab(root);
            else if(finishSubTab==1) FinishMaterialSubTab(root);
            else if(finishSubTab==2) FinishPhysBoneSubTab(root);
            else FinishMeshDeleteSubTab(root);
        }

        // ==================== 1. セットアップ ====================
        void FinishBasicSubTab(GameObject targetRoot)
        {
            EnsureStepStatusCache(targetRoot);
            var hips=BasicAvatarCore.GetHips(targetRoot);
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("基本セットアップ項目",Pink);
                using(new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if(GUILayout.Button("全選択",GUILayout.Width(52))){ for(int i=0;i<basicEnabled.Length;i++)basicEnabled[i]=true; SaveBasicPrefs(); }
                    if(GUILayout.Button("全解除",GUILayout.Width(52))){ for(int i=0;i<basicEnabled.Length;i++)basicEnabled[i]=false; SaveBasicPrefs(); }
                }
                for(int i=0;i<BasicAvatarCore.StepCount;i++)
                {
                    bool installed=stepInstalledCache[i];
                    bool present=stepPresentCache[i];
                    string badge=!installed?" [未導入]":present?" [済]":"";
                    bool next=NeonToggle(BasicStepLabels[i]+badge,basicEnabled[i],present?Emerald:Pink);
                    if(next!=basicEnabled[i]){ basicEnabled[i]=next; SaveBasicPrefs(); }
                }
                bool nextSync=NeonToggle("配下の MA MeshSettings も同期",basicSyncChildren,Cyan);
                if(nextSync!=basicSyncChildren){ basicSyncChildren=nextSync; SaveBasicPrefs(); }
                using(new EditorGUILayout.HorizontalScope())
                {
                    basicAnchorBone=(Transform)EditorGUILayout.ObjectField("アンカー基準",basicAnchorBone,typeof(Transform),true);
                    using(new EditorGUI.DisabledScope(!hips))
                        if(GUILayout.Button("Hips",GUILayout.Width(46)))basicAnchorBone=hips;
                }
            }

            using(new EditorGUI.DisabledScope(!basicEnabled.Any(x=>x)))
            {
                ColorButton("✦ まとめて導入",()=>{
                    basicLog.Clear();
                    BasicAvatarCore.Apply(targetRoot,basicEnabled,basicAnchorBone,basicSyncChildren,basicLog);
                    stepStatusCacheValid=false;
                    Notice(targetRoot.name+" へ基本設定をまとめて導入しました（Ctrl+Zで戻せます）。");
                },Pink,true);

                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("選択項目を削除",()=>{
                        basicLog.Clear();
                        BasicAvatarCore.Remove(targetRoot,basicEnabled,basicLog);
                        stepStatusCacheValid=false;
                        Notice(targetRoot.name+" から選択項目を削除しました（Ctrl+Zで戻せます）。");
                    },Danger,false);
                    ColorSmallButton("配下MeshSettings同期",()=>{
                        basicLog.Clear();
                        int n=BasicAvatarCore.SyncChildrenToRoot(targetRoot);
                        stepStatusCacheValid=false;
                        basicLog.Add(n>=0?$"✔ 配下の MA MeshSettings {n} 個を同期しました":n==-1?"⚠ Modular Avatar 未導入":"⚠ ルートに MA MeshSettings がありません");
                        Notice(basicLog[0]);
                    },Cyan,false);
                }
            }

            TextureBudgetQuickUI(targetRoot);
            BlendshapeSyncAutoUI(targetRoot);
            DrawCompanionToolsCard(compactOnlyWhenMissing:true);

            if(basicLog.Count>0)
            {
                Space();
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P("実行結果");
                    foreach(var line in basicLog)Small(line);
                }
            }
        }

        void BlendshapeSyncAutoUI(GameObject targetRoot)
        {
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("衣装シェイプキー同期（MA）",Purple);
                Small("素体（Body）と同じ名前のシェイプキーを持つ衣装を見つけ、MA Blendshape Sync を一括追加します。");
                if(!BlendshapeSyncAuto.IsInstalled())
                {
                    Small("⚠ Modular Avatar が未導入のため利用できません。");
                    return;
                }
                using(new EditorGUILayout.HorizontalScope())
                {
                    syncBodyRenderer=(SkinnedMeshRenderer)EditorGUILayout.ObjectField("素体(Body)",syncBodyRenderer,typeof(SkinnedMeshRenderer),true);
                    if(GUILayout.Button("自動",GUILayout.Width(44)))
                        syncBodyRenderer=BlendshapeSyncAuto.FindDefaultBody(targetRoot);
                }
                using(new EditorGUI.DisabledScope(!syncBodyRenderer))
                    SmallButton("一致する衣装をスキャン",()=>{
                        syncCandidates=BlendshapeSyncAuto.Scan(targetRoot,syncBodyRenderer);
                        int newTotal=syncCandidates.Sum(c=>c.newMatches.Count);
                        Notice(newTotal>0?$"未同期の一致シェイプが {syncCandidates.Count(c=>c.newMatches.Count>0)} 衣装（計 {newTotal} 件）見つかりました。":"新しく同期が必要な衣装は見つかりませんでした。");
                    },true);

                if(syncCandidates!=null)
                {
                    if(syncCandidates.Count==0) Small("素体と一致するシェイプキーを持つ衣装はありませんでした。");
                    else
                    {
                        foreach(var c in syncCandidates.Take(20))
                        {
                            string preview=c.newMatches.Count>0
                                ? string.Join(", ",c.newMatches.Take(3))+(c.newMatches.Count>3?"…":"")
                                : "すべて同期済み";
                            string label=$"{c.outfitRenderer.name}（新規 {c.newMatches.Count} / 済 {c.alreadyBoundCount}：{preview}）";
                            using(new EditorGUI.DisabledScope(c.newMatches.Count==0))
                                c.selected=NeonToggle(label,c.selected,Purple);
                        }
                        if(syncCandidates.Any(c=>c.selected && c.newMatches.Count>0))
                        {
                            ColorButton("✦ 同期を一括追加",()=>{
                                string msg=BlendshapeSyncAuto.Apply(targetRoot,syncBodyRenderer,syncCandidates);
                                syncCandidates=BlendshapeSyncAuto.Scan(targetRoot,syncBodyRenderer);
                                Notice(msg);
                            },Purple,true);
                        }
                    }
                }
            }
        }

        static readonly string[] TexModeLabels={ "自動", "圧縮しない(保護)", "2048", "1024", "512", "256" };
        static readonly int[] TexModeSizes={ 0, -1, 2048, 1024, 512, 256 };

        static List<Texture2D> CollectTexturesFromObject(GameObject root)
        {
            var result=new List<Texture2D>();
            if(!root)return result;
            var seen=new HashSet<Texture2D>();
            foreach(var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if(!r)continue;
                foreach(var mat in r.sharedMaterials)
                {
                    if(!mat)continue;
                    foreach(var prop in mat.GetTexturePropertyNames())
                    {
                        if(mat.GetTexture(prop) is Texture2D t2 && t2 && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(t2)) && seen.Add(t2))
                            result.Add(t2);
                    }
                }
            }
            result.Sort((a,b)=>string.Compare(a.name,b.name,StringComparison.OrdinalIgnoreCase));
            return result;
        }

        static int GetTexBudgetModeIndex(SerializedProperty protProp,SerializedProperty ovProp,Texture2D tex)
        {
            if(protProp!=null && protProp.isArray)
            {
                for(int i=0;i<protProp.arraySize;i++)
                    if(protProp.GetArrayElementAtIndex(i).objectReferenceValue==tex)return 1;
            }
            if(ovProp!=null && ovProp.isArray)
            {
                for(int i=0;i<ovProp.arraySize;i++)
                {
                    var elem=ovProp.GetArrayElementAtIndex(i);
                    var tProp=elem.FindPropertyRelative("texture");
                    var sProp=elem.FindPropertyRelative("maxSize");
                    if(tProp!=null && tProp.objectReferenceValue==tex && sProp!=null)
                    {
                        int sz=sProp.intValue;
                        for(int k=2;k<TexModeSizes.Length;k++)
                            if(TexModeSizes[k]==sz)return k;
                        return 3;
                    }
                }
            }
            return 0;
        }

        static void SetTexBudgetModeIndex(SerializedProperty protProp,SerializedProperty ovProp,Texture2D tex,int modeIdx)
        {
            if(protProp!=null && protProp.isArray)
            {
                for(int i=protProp.arraySize-1;i>=0;i--)
                    if(protProp.GetArrayElementAtIndex(i).objectReferenceValue==tex)
                        protProp.DeleteArrayElementAtIndex(i);
            }
            if(ovProp!=null && ovProp.isArray)
            {
                for(int i=ovProp.arraySize-1;i>=0;i--)
                {
                    var tProp=ovProp.GetArrayElementAtIndex(i).FindPropertyRelative("texture");
                    if(tProp!=null && tProp.objectReferenceValue==tex)
                        ovProp.DeleteArrayElementAtIndex(i);
                }
            }
            if(modeIdx==1 && protProp!=null && protProp.isArray)
            {
                int idx=protProp.arraySize;
                protProp.InsertArrayElementAtIndex(idx);
                protProp.GetArrayElementAtIndex(idx).objectReferenceValue=tex;
            }
            else if(modeIdx>=2 && modeIdx<TexModeSizes.Length && ovProp!=null && ovProp.isArray)
            {
                int idx=ovProp.arraySize;
                ovProp.InsertArrayElementAtIndex(idx);
                var elem=ovProp.GetArrayElementAtIndex(idx);
                elem.FindPropertyRelative("texture").objectReferenceValue=tex;
                elem.FindPropertyRelative("maxSize").intValue=TexModeSizes[modeIdx];
            }
        }

        void TextureBudgetQuickUI(GameObject targetRoot)
        {
            var budgetType=BasicAvatarCore.FindType("MeroTools.TextureBudget.AvatarTextureBudget");
            if(budgetType==null)return;
            var budgetComp=targetRoot.GetComponent(budgetType);
            if(!budgetComp)return;

            var so=GetCachedBudgetSo(budgetComp);
            if(so==null)return;

            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("テクスチャ圧縮（Texture Budget）",Cyan);
                var mbProp=so.FindProperty("targetMegabytes");
                var protProp=so.FindProperty("protectedTextures");
                var ovProp=so.FindProperty("sizeOverrides");
                if(mbProp!=null)
                {
                    EditorGUI.BeginChangeCheck();
                    int val=EditorGUILayout.IntField("目標容量 (MB)",mbProp.intValue);
                    if(EditorGUI.EndChangeCheck())
                    {
                        mbProp.intValue=Mathf.Max(1,val);
                        so.ApplyModifiedProperties();
                        EditorUtility.SetDirty(budgetComp);
                    }
                }
                int protCount=0, ovCount=0;
                if(protProp!=null && protProp.isArray)
                {
                    for(int i=0;i<protProp.arraySize;i++)
                        if(protProp.GetArrayElementAtIndex(i).objectReferenceValue)protCount++;
                }
                if(ovProp!=null && ovProp.isArray)
                {
                    for(int i=0;i<ovProp.arraySize;i++)
                        if(ovProp.GetArrayElementAtIndex(i).FindPropertyRelative("texture")?.objectReferenceValue)ovCount++;
                }
                Small($"保護（圧縮しない）：{protCount} 枚 ／ 指定解像度：{ovCount} 枚");

                Space();
                Small("オブジェクトをD&Dすると使用テクスチャ一覧が出ます。保護や指定解像度を選べます。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    var nextObj=(GameObject)EditorGUILayout.ObjectField("対象 (D&D)",texPickerObj,typeof(GameObject),true);
                    if(nextObj!=texPickerObj){ texPickerObj=nextObj; texShowConfiguredOnly=false; }
                    if(GUILayout.Button("選択中",GUILayout.Width(52)) && Selection.activeGameObject)
                    { texPickerObj=Selection.activeGameObject; texShowConfiguredOnly=false; }
                    if(GUILayout.Button("全体",GUILayout.Width(40)))
                    { texPickerObj=targetRoot; texShowConfiguredOnly=false; }
                }
                int configuredTotal=protCount+ovCount;
                if(TileColored(texShowConfiguredOnly?$"✦ 設定済みのみ表示中（{configuredTotal}枚）":$"設定済みだけ表示（{configuredTotal}枚）",
                    CompactHeight,nav,Cyan,texShowConfiguredOnly))
                {
                    texShowConfiguredOnly=!texShowConfiguredOnly;
                }
                if(texPickerObj!=texPickerLastObj)
                {
                    texPickerLastObj=texPickerObj;
                    texPickerList=CollectTexturesFromObject(texPickerObj);
                }
                List<Texture2D> displayList=null;
                if(texShowConfiguredOnly)
                {
                    displayList=new List<Texture2D>();
                    var seen=new HashSet<Texture2D>();
                    if(protProp!=null && protProp.isArray)
                    {
                        for(int i=0;i<protProp.arraySize;i++)
                            if(protProp.GetArrayElementAtIndex(i).objectReferenceValue is Texture2D t && t && seen.Add(t))
                                displayList.Add(t);
                    }
                    if(ovProp!=null && ovProp.isArray)
                    {
                        for(int i=0;i<ovProp.arraySize;i++)
                            if(ovProp.GetArrayElementAtIndex(i).FindPropertyRelative("texture")?.objectReferenceValue is Texture2D t && t && seen.Add(t))
                                displayList.Add(t);
                    }
                    displayList.Sort((a,b)=>string.Compare(a.name,b.name,StringComparison.OrdinalIgnoreCase));
                }
                else if(texPickerObj && texPickerList!=null)
                {
                    displayList=texPickerList;
                }

                if(displayList!=null)
                {
                    if(displayList.Count==0) Small(texShowConfiguredOnly?"まだ保護・指定解像度に設定されたテクスチャはありません。":"このオブジェクト配下に使用中のテクスチャはありません。");
                    else
                    {
                        Small($"{(texShowConfiguredOnly?"設定済み":"検出")}テクスチャ：{displayList.Count} 枚（クリックでProject表示）");
                        bool changed=false;
                        int shown=0;
                        foreach(var tex in displayList)
                        {
                            if(!tex)continue;
                            if(++shown>60){ Small($"ほか {displayList.Count-60} 枚…（パーツ単位でD&Dすると絞り込めます）"); break; }
                            int cur=GetTexBudgetModeIndex(protProp,ovProp,tex);
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                var r=GUILayoutUtility.GetRect(22,22,GUILayout.Width(22),GUILayout.Height(22));
                                GUI.DrawTexture(r,tex,ScaleMode.ScaleToFit);
                                if(GUILayout.Button($"{tex.name} ({tex.width}x{tex.height})",EditorStyles.label,GUILayout.ExpandWidth(true)))
                                    EditorGUIUtility.PingObject(tex);
                                int next=EditorGUILayout.Popup(cur,TexModeLabels,GUILayout.Width(116));
                                if(next!=cur)
                                {
                                    SetTexBudgetModeIndex(protProp,ovProp,tex,next);
                                    changed=true;
                                }
                            }
                        }
                        if(changed)
                        {
                            so.ApplyModifiedProperties();
                            EditorUtility.SetDirty(budgetComp);
                        }
                    }
                }
                Space();
                SmallButton("Inspectorで詳細・前後比較を開く",()=>{
                    Selection.activeGameObject=targetRoot;
                    EditorGUIUtility.PingObject(budgetComp);
                    Notice("Inspector の「Avatar Texture Budget」から保護選択・前後比較が行えます。");
                });
            }
        }
    }
}
