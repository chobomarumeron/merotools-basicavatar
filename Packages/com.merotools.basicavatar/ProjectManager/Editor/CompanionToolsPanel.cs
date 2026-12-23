using System;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        struct CompanionToolInfo
        {
            public string displayName;
            public string packageId;
            public string featureHint;
            public string vpmRepoUrl; // null = Unity UPM or VCC Curated
            public bool isUnityUpm;
        }

        static readonly CompanionToolInfo[] CompanionTools={
            new CompanionToolInfo{
                displayName="Modular Avatar",
                packageId="nadena.dev.modular-avatar",
                featureHint="MeshSettings / Floor Adjuster / シェイプキー同期",
                vpmRepoUrl="https://vpm.nadena.dev/vpm.json"
            },
            new CompanionToolInfo{
                displayName="AAO: Avatar Optimizer",
                packageId="com.anatawa12.avatar-optimizer",
                featureHint="ポリゴン・ボーン自動最適化",
                vpmRepoUrl="https://vpm.anatawa12.com/vpm.json"
            },
            new CompanionToolInfo{
                displayName="VRCFury",
                packageId="com.vrcfury.vrcfury",
                featureHint="Fix Write Defaults 自動設定",
                vpmRepoUrl="https://vcc.vrcfury.com/"
            },
            new CompanionToolInfo{
                displayName="Gesture Manager",
                packageId="vrchat.blackstartx.gesture-manager",
                featureHint="Play試着・EXメニュー・動きチェック（VCC標準一覧から追加）",
                vpmRepoUrl=null
            },
            new CompanionToolInfo{
                displayName="lilToon",
                packageId="jp.lilxyzw.liltoon",
                featureHint="明るさ統一・アウトライン統一",
                vpmRepoUrl="https://lilxyzw.github.io/vpm-repos/vpm.json"
            },
            new CompanionToolInfo{
                displayName="FaceEmo",
                packageId="jp.suzuryg.face-emo",
                featureHint="複製アバターのFaceEmo独立編集",
                vpmRepoUrl="https://suzuryg.github.io/vpm-repos/vpm.json"
            },
            new CompanionToolInfo{
                displayName="Post Processing",
                packageId="com.unity.postprocessing",
                featureHint="Bloom確認（白飛び・発光チェック）",
                vpmRepoUrl=null,
                isUnityUpm=true
            }
        };

        [NonSerialized] bool[] companionInstalledCache;
        [NonSerialized] bool companionCacheValid;
        [NonSerialized] bool showCompanionFoldout;
        [NonSerialized] AddRequest upmAddRequest;

        void InvalidateCompanionCache(){ companionCacheValid=false; }

        void EnsureCompanionCache()
        {
            if(companionCacheValid && companionInstalledCache!=null && companionInstalledCache.Length==CompanionTools.Length)
                return;
            companionInstalledCache=new bool[CompanionTools.Length];
            string projectRoot=Path.GetDirectoryName(Application.dataPath) ?? ".";
            string packagesDir=Path.Combine(projectRoot,"Packages");
            for(int i=0;i<CompanionTools.Length;i++)
            {
                string id=CompanionTools[i].packageId;
                bool exists=Directory.Exists(Path.Combine(packagesDir,id));
                if(!exists && id=="com.unity.postprocessing")
                    exists=PostProcessPreview.IsInstalled();
                else if(!exists && id=="jp.lilxyzw.liltoon")
                    exists=Shader.Find("lilToon")!=null;
                companionInstalledCache[i]=exists;
            }
            companionCacheValid=true;
        }

        int CountMissingCompanions()
        {
            EnsureCompanionCache();
            int missing=0;
            for(int i=0;i<companionInstalledCache.Length;i++)
                if(!companionInstalledCache[i])missing++;
            return missing;
        }

        void PollUpmAddRequest()
        {
            if(upmAddRequest==null || !upmAddRequest.IsCompleted)return;
            if(upmAddRequest.Status==StatusCode.Success)
            {
                InvalidateCompanionCache();
                Notice($"導入完了：{upmAddRequest.Result.displayName} ({upmAddRequest.Result.version})");
            }
            else if(upmAddRequest.Status>=StatusCode.Failure)
            {
                Notice("パッケージ導入に失敗しました："+(upmAddRequest.Error?.message ?? "不明なエラー"),MessageType.Error);
            }
            upmAddRequest=null;
        }

        void DrawCompanionToolsCard(bool compactOnlyWhenMissing)
        {
            PollUpmAddRequest();
            EnsureCompanionCache();
            int missing=CountMissingCompanions();
            if(compactOnlyWhenMissing && missing==0)return;

            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if(compactOnlyWhenMissing)
                {
                    showCompanionFoldout=EditorGUILayout.Foldout(showCompanionFoldout,$"未導入の連携ツールがあります（{missing} 件）— VCCからワンクリック追加",true);
                    if(!showCompanionFoldout)return;
                }
                else
                {
                    SectionHeader(missing==0?"連携ツール導入状況（すべて導入済み）":$"連携ツール導入状況（未導入 {missing} 件）",missing==0?Emerald:Amber);
                    Small("未導入のツールは「VCCへ追加」から公式リポジトリをVCCへ登録して導入できます。");
                }

                for(int i=0;i<CompanionTools.Length;i++)
                {
                    var tool=CompanionTools[i];
                    bool ok=companionInstalledCache[i];
                    if(compactOnlyWhenMissing && ok)continue;

                    using(new EditorGUILayout.HorizontalScope())
                    {
                        string mark=ok?"✔ [済] ":"・[未] ";
                        Small($"{mark}{tool.displayName} — {tool.featureHint}");
                        GUILayout.FlexibleSpace();
                        if(!ok)
                        {
                            if(tool.isUnityUpm)
                            {
                                using(new EditorGUI.DisabledScope(upmAddRequest!=null))
                                {
                                    if(GUILayout.Button(upmAddRequest!=null?"導入中…":"Unityへ導入",GUILayout.Width(86)))
                                    {
                                        upmAddRequest=Client.Add(tool.packageId);
                                        Notice($"{tool.displayName} のインストールを開始しました…");
                                    }
                                }
                            }
                            else if(!string.IsNullOrEmpty(tool.vpmRepoUrl))
                            {
                                if(GUILayout.Button("VCCへ追加",GUILayout.Width(86)))
                                {
                                    string uri="vcc://vpm/addRepo?url="+Uri.EscapeDataString(tool.vpmRepoUrl);
                                    Application.OpenURL(uri);
                                    Notice($"VCCで {tool.displayName} の公式リポジトリ追加を開きました。追加後、Manage Projectから導入してください。");
                                }
                            }
                            else
                            {
                                if(GUILayout.Button("VCCを開く",GUILayout.Width(86)))
                                {
                                    Application.OpenURL("vcc://");
                                    Notice("VCCを開きました。Manage Project の標準一覧から Gesture Manager を追加してください。");
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
