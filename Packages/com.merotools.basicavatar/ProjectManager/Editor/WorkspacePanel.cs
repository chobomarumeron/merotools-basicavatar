using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] Registry registry;
        [NonSerialized] Entry draft;
        [NonSerialized] Texture2D thumbnail;
        readonly Dictionary<string,Texture2D> images=new Dictionary<string,Texture2D>();
        [NonSerialized] List<Ticket> history;
        [NonSerialized] Ticket chosen;
        [NonSerialized] string difference;
        [NonSerialized] int incompletes;
        [SerializeField] string filter="";
        [SerializeField] bool favorites;
        [SerializeField] int page;
        const int PageSize=12;
        [NonSerialized] List<Entry> currentSet,filtered;
        [NonSerialized] Entry[] recent;
        [NonSerialized] bool priorFavorites,advancedSplit,createFoldout,createFoldoutInit;
        [NonSerialized] string priorFilter;
        [NonSerialized] int requestedPage=-1;
        [NonSerialized] bool thumbsQueued;

        // Registry.Replace swaps the whole list. Keep the tiny sorted result between
        // UI events, and only prepare this page's thumbnails outside of OnGUI.
        void FilteredIndex()
        {
            if(ReferenceEquals(registry.entries,currentSet) && priorFilter==filter && priorFavorites==favorites)return;
            currentSet=registry.entries;priorFilter=filter;priorFavorites=favorites;
            filtered=registry.Find(filter,favorites).ToList();
            recent=currentSet.Where(x=>!string.IsNullOrEmpty(x.lastUsedUtc))
                .OrderByDescending(x=>x.lastUsedUtc,StringComparer.Ordinal).Take(4).ToArray();
            requestedPage=-1;
        }
        void LoadPageLater()
        {
            if(requestedPage==page || thumbsQueued)return;
            thumbsQueued=true;
            EditorApplication.delayCall+=ReadPage;
        }
        void ReadPage()
        {
            thumbsQueued=false;
            if(!this || registry==null)return;
            FilteredIndex();
            var keys=new HashSet<string>(filtered.Skip(page*PageSize).Take(PageSize)
                .Select(e=>e.thumbnailKey).Where(Store.IsGuid));
            foreach(string key in images.Keys.Where(k=>!keys.Contains(k)).ToList())
            {
                if(images[key])DestroyImmediate(images[key]);
                images.Remove(key);
            }
            foreach(string key in keys)
            {
                if(images.ContainsKey(key))continue;
                try{images[key]=Thumbs.Load(key);}
                catch(Exception){images[key]=null;}
            }
            requestedPage=page;
            Repaint();
        }

        void ReloadRegistry()
        {
            var fresh=Registry.Open();
            registry=fresh;draft=null;thumbnail=null;page=0;
            ReleaseImages();
            currentSet=null;requestedPage=-1;
        }
        void ReleaseImages()
        {
            foreach(var t in images.Values)if(t)DestroyImmediate(t);
            images.Clear();
        }
        void OnDisable()
        {
            EditorApplication.delayCall-=ReadPage;thumbsQueued=false;requestedPage=-1;
            LightMode.Stop();ReleaseImages();DisposeUiCaches();report=null;plan=null;thumbnail=null;
        }

        void Recent()
        {
            if(registry==null || registry.entries.Count==0)
            {
                Button("アバター管理を開く",()=>Tab("アバター"),true);
                return;
            }
            FilteredIndex();
            LoadPageLater();
            string activePath=SceneManager.GetActiveScene().path;
            if(recent.Length>0)H("最近開いたアバター");
            foreach(var e in recent)
            {
                bool isCurrent=!string.IsNullOrEmpty(activePath) && e.displayPath==activePath;
                using(new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    if(!string.IsNullOrEmpty(e.thumbnailKey) && images.TryGetValue(e.thumbnailKey,out var icon) && icon)
                        GUILayout.Label(icon,GUILayout.Width(42),GUILayout.Height(42));
                    else
                        GUILayout.Label(System.Globalization.StringInfo.GetNextTextElement(e.label),heading,GUILayout.Width(28),GUILayout.Height(42));
                    using(new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Space(4);
                        using(new EditorGUI.DisabledScope(isCurrent))
                            SmallButton((e.favorite?"★  ":"")+e.label+(isCurrent?"（表示中）":""),()=>OpenScene(e.sceneGuid,false),!isCurrent);
                    }
                }
            }
            Button("すべての登録を見る",()=>Tab("アバター"));
        }

        void OpenScene(string guid,bool additive)
        {
            var autoSaved=Gate.AutoSave?Gate.SaveDirtyScenes():Array.Empty<string>();
            Gate.Clean();
            var paths=registry.Closing(guid);
            bool confirm=true;
            if(!additive && paths.Length>0 && Gate.UserSceneCount>1)
            {
                confirm=Confirm("切り替えますか？","次の保存済みシーンを閉じます。ファイルの削除はありません。\n\n"+
                    string.Join("\n",paths.Take(10))+(paths.Length>10?"\nほか "+(paths.Length-10)+" 件":""),"切り替える");
                if(!confirm)return;
            }
            report=null;plan=null;stale=true;
            hierarchyPicks.Clear();pickPreview=null;pickPage=0;
            registry.Switch(guid,additive,confirm);
            string savedNote=autoSaved.Length>0?"（変更を自動保存済み）":"";
            Notice($"開きました　{SceneManager.GetActiveScene().path} （{registry.lastSwitchMs:N0} ms）{savedNote}");
        }

        void SoloFaceEmoUI()
        {
            var active=SceneManager.GetActiveScene();
            if(Gate.Avatar==null || !active.IsValid() || !active.isLoaded)return;
            if(active.GetRootGameObjects().Count(g=>g.GetComponent(Gate.Avatar)!=null)!=1)return;
            var existingHelper=FaceDetach.FindFaceEmoHelper(active);
            if(existingHelper!=null)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P("このシーンのFaceEmoを編集");
                    Small("このアバター専用のFaceEmo設定があります。選択してInspectorから起動できます。");
                    Button("FaceEmoを選択（"+existingHelper.name+"）",()=>{
                        Selection.activeGameObject=existingHelper;
                        EditorGUIUtility.PingObject(existingHelper);
                        Notice("Inspectorの「Launch FaceEmo」ボタンから表情を編集できます。");
                    },true);
                }
                return;
            }
            if(FaceDetach.CanAttachFromSource(active,registry,out var avatarRoot,out var prefabInst,out var srcPrefab,out var srcScene))
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P("複製アバターのFaceEmoを編集可能に");
                    Small(avatarRoot.name+" に適用中のFaceEmoPrefabを元シーンから独立複製します（元の共有設定は変更しません）。");
                    Button("このアバター専用のFaceEmoを複製して編集可能にする",()=>{
                        if(!Confirm("FaceEmoを専用複製",
                            "元シーン（"+srcScene+"）のFaceEmo設定と生成ファイル（Prefab・FX・EXメニュー）を\n"+
                            avatarRoot.name+" 専用に独立コピーします。\n\n"+
                            "・元のシーンや他のアバターのFaceEmoは一切変更しません。\n"+
                            "・コピー後、このシーン内で自由に表情を編集できます。","専用複製する"))return;
                        var helper=FaceDetach.AttachIndependentFaceEmo(active,avatarRoot,prefabInst,srcPrefab,srcScene);
                        Notice("FaceEmoを "+avatarRoot.name+" 専用に複製しました（"+helper.name+"）。InspectorからFaceEmoを起動して編集できます。");
                    },true);
                }
            }
        }

        void ExportAvatarPackage(Entry entry)
        {
            var autoSaved=Gate.AutoSave?Gate.SaveDirtyScenes():Array.Empty<string>();
            var p=PackageExport.Inspect(entry);
            string vpmText=p.vpmPackages.Length>0
                ? string.Join(", ",p.vpmPackages.Take(10))+(p.vpmPackages.Length>10?" ほか":"")
                : "（Assets内のみ）";
            string body=$"対象：{entry.label}\nシーン：{p.scenePath}\nAssets内アセット：{p.assets.Length} 件（合計約 {Store.Bytes(p.totalBytes)}）\n\n"+
                $"移行先プロジェクトに必要なVPMパッケージ：\n{vpmText}\n\n"+
                "※個人プロジェクト間の非破壊移行用です。購入アバター・衣装素材を含むため第三者へ配布しないでください。";
            if(!Confirm("UnityPackage 書き出し",body,"保存先を選ぶ"))return;
            string defaultName=PackageExport.SafeName(entry.label)+"_"+DateTime.Now.ToString("yyyyMMdd")+".unitypackage";
            string dest=EditorUtility.SaveFilePanel("UnityPackageを保存","",defaultName,"unitypackage");
            if(string.IsNullOrEmpty(dest))return;
            string savedPath=PackageExport.Export(entry,dest,out var done);
            string savedNote=autoSaved.Length>0?"（事前に自動保存済み）":"";
            Notice($"UnityPackageを書き出しました（{done.assets.Length} 件）：{savedPath}{savedNote}");
        }

        void SceneToolsUI()
        {
            var active=SceneManager.GetActiveScene();
            if(!active.IsValid() || !active.isLoaded)return;
            var roots=active.GetRootGameObjects();
            var dirLights=roots.Where(g=>{
                var l=g.GetComponent<Light>();
                return l && l.type==LightType.Directional && g.transform.childCount==0;
            }).ToArray();
            var gmType=Gate.Find("BlackStartX.GestureManager.GestureManager");
            var gmObjs=gmType!=null
                ? roots.Where(g=>g.GetComponent(gmType)!=null && g.transform.childCount==0).ToArray()
                : Array.Empty<GameObject>();
            string activeGuid=!string.IsNullOrEmpty(active.path)?AssetDatabase.AssetPathToGUID(active.path):"";
            bool isRegistered=registry!=null && !string.IsNullOrEmpty(activeGuid) &&
                registry.entries.Any(e=>e.sceneGuid==activeGuid);
            bool singleAvatar=Gate.Avatar!=null && roots.Count(g=>g.GetComponent(Gate.Avatar)!=null)==1;

            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Small("現在のシーン："+(string.IsNullOrEmpty(active.name)?"無題":active.name));
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(dirLights.Length==0)
                    {
                        SmallButton("＋ ライト",()=>{
                            var lightGo=new GameObject("Directional Light");
                            SceneManager.MoveGameObjectToScene(lightGo,active);
                            lightGo.transform.position=new Vector3(0f,3f,0f);
                            lightGo.transform.rotation=Quaternion.Euler(50f,-30f,0f);
                            var light=lightGo.AddComponent<Light>();
                            light.type=LightType.Directional;
                            light.color=new Color(1f,0.95686275f,0.8392157f,1f);
                            light.intensity=1f;
                            light.shadows=LightShadows.Soft;
                            Undo.RegisterCreatedObjectUndo(lightGo,"Add Directional Light");
                            Notice("Directional Light を追加しました。");
                        });
                    }
                    else
                    {
                        SmallButton("－ ライト",()=>{
                            foreach(var g in dirLights)if(g)Undo.DestroyObjectImmediate(g);
                            Notice("Directional Light をHierarchyから削除しました。");
                        });
                    }

                    using(new EditorGUI.DisabledScope(gmType==null))
                    {
                        if(gmObjs.Length==0)
                        {
                            SmallButton("＋ GestureManager",()=>{
                                var gmGo=new GameObject("GestureManager");
                                SceneManager.MoveGameObjectToScene(gmGo,active);
                                gmGo.AddComponent(gmType);
                                Undo.RegisterCreatedObjectUndo(gmGo,"Add GestureManager");
                                Notice("GestureManager を追加しました。");
                            });
                        }
                        else
                        {
                            SmallButton("－ GestureManager",()=>{
                                foreach(var g in gmObjs)if(g)Undo.DestroyObjectImmediate(g);
                                Notice("GestureManager をHierarchyから削除しました。");
                            });
                        }
                    }

                    if(isRegistered && singleAvatar)
                    {
                        SmallButton("顔写真を撮影",()=>{
                            if(FacePortrait.CaptureForActiveScene(registry,out string lbl))
                            {
                                ReloadRegistry();
                                Notice(lbl+" の顔写真を撮影して一覧へ反映しました。");
                            }
                        });
                    }
                }
            }
        }

        void WorkspacePanel()
        {
            if(registry==null){H("アバター管理");Button("一覧を読み直す",ReloadRegistry);return;}

            var active=SceneManager.GetActiveScene();
            string activePath=active.path??"";
            int avatarCount=Gate.Avatar!=null && active.IsValid() && active.isLoaded
                ? active.GetRootGameObjects().Count(g=>g.GetComponent(Gate.Avatar)!=null) : 0;

            if(!createFoldoutInit)
            {
                createFoldout=registry.entries.Count==0 || avatarCount>1;
                createFoldoutInit=true;
            }
            if(hierarchyPicks.Count>0)createFoldout=true;

            SceneToolsUI();
            SoloFaceEmoUI();

            H("登録済みアバター");
            using(new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("検索",GUILayout.Width(32));
                string q=GUILayout.TextField(filter??"",EditorStyles.toolbarSearchField);
                bool star=GUILayout.Toggle(favorites,"★",GUILayout.Width(36));
                if(GUILayout.Button("更新",GUILayout.Width(42)))Later(ReloadRegistry);
                if(q!=filter||favorites!=star){filter=q;favorites=star;page=0;}
            }
            FilteredIndex();
            var result=filtered;
            int last=Math.Max(0,(result.Count-1)/PageSize);
            page=Mathf.Clamp(page,0,last);
            LoadPageLater();
            Small($"{result.Count} 体　［開く］で切替（未保存は自動保存）・［書き出し］で他プロジェクト移行");
            if(draft!=null)DetailsPanel();
            if(result.Count==0)
            {
                Small("まだ登録がありません。下の「シーンからアバターを切り出す」から作成できます。");
            }
            foreach(var item in result.Skip(page*PageSize).Take(PageSize))
            {
                bool isCurrent=!string.IsNullOrEmpty(activePath) && item.displayPath==activePath;
                var cardRect=EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if(isCurrent && Event.current.type==EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(cardRect.x,cardRect.y+2,3,Mathf.Max(0,cardRect.height-4)),Pink);
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(!string.IsNullOrEmpty(item.thumbnailKey) && images.TryGetValue(item.thumbnailKey,out var icon) && icon)
                    {
                        GUILayout.Label(icon,GUILayout.Width(54),GUILayout.Height(54));
                    }
                    else
                    {
                        var r=GUILayoutUtility.GetRect(54,54,GUILayout.Width(54),GUILayout.Height(54));
                        if(Event.current.type==EventType.Repaint)
                        {
                            Rounded(r,new Color(.24f,.18f,.26f));
                            GUI.Label(r,System.Globalization.StringInfo.GetNextTextElement(item.label),
                                new GUIStyle(heading){alignment=TextAnchor.MiddleCenter,fontSize=18});
                        }
                    }
                    GUILayout.Space(4);
                    using(new EditorGUILayout.VerticalScope())
                    {
                        P(item.label+(isCurrent?"  ● 表示中":""));
                        if(!string.IsNullOrEmpty(item.group+item.tags))Small(item.group+"   "+item.tags);
                        GUILayout.Space(2);
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            using(new EditorGUI.DisabledScope(isCurrent))
                                SmallButton(isCurrent?"表示中":"開く",()=>OpenScene(item.sceneGuid,false),!isCurrent);
                            SmallButton("追加",()=>OpenScene(item.sceneGuid,true));
                            SmallButton("書き出し",()=>ExportAvatarPackage(item));
                            SmallButton("詳細",()=>{draft=item.Copy();thumbnail=null;scroll=Vector2.zero;});
                        }
                    }
                    if(GUILayout.Button(item.favorite?"★":"☆",GUILayout.Width(30),GUILayout.Height(28)))
                        Later(()=>{var next=item.Copy();next.favorite=!next.favorite;registry.Put(next);
                            if(draft!=null&&draft.sceneGuid==next.sceneGuid)draft.favorite=next.favorite;});
                }
                EditorGUILayout.EndVertical();
            }
            if(last>0)
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    using(new EditorGUI.DisabledScope(page==0))SmallButton("前へ",()=>{page--;scroll=Vector2.zero;});
                    GUILayout.Label((page+1)+" / "+(last+1),GUILayout.Width(55));
                    using(new EditorGUI.DisabledScope(page==last))SmallButton("次へ",()=>{page++;scroll=Vector2.zero;});
                }
            }

            Space();
            createFoldout=EditorGUILayout.Foldout(createFoldout,"＋ シーンからアバターを切り出す（新規作成）",true);
            if(createFoldout)
            {
                HierarchySplitUI();
                SmallButton("このシーンをそのまま登録（1体用）",()=>{
                    var e=registry.Register();Notice("登録しました: "+e.label);
                });
                advancedSplit=EditorGUILayout.Foldout(advancedSplit,"詳細：シーン全体・FaceEmo共有グループ",true);
                if(advancedSplit){IndividualUI();SplitUI();}
            }
        }

        void DetailsPanel()
        {
            var e=draft;
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                P("登録の詳細　"+e.path);
                Small("表示名（元のファイル名は変わりません）");
                e.label=EditorGUILayout.TextField(e.label);
                Small("グループ / フォルダ");
                e.group=EditorGUILayout.TextField(e.group);
                Small("タグ（カンマ区切り）");
                e.tags=EditorGUILayout.TextField(e.tags);
                Small("画像（任意・中央を正方形で保存）");
                thumbnail=(Texture2D)EditorGUILayout.ObjectField(thumbnail,typeof(Texture2D),false);
                using(new EditorGUILayout.HorizontalScope())
                {
                    Button("保存",()=>{
                        if(thumbnail)e.thumbnailKey=Thumbs.Capture(thumbnail);
                        e.label=e.label.Trim();registry.Put(e);
                        ReloadRegistry();Notice("管理情報だけを保存しました。");
                    });
                    Button("閉じる",()=>{draft=null;thumbnail=null;});
                }
                Button("UnityPackage書き出し（他プロジェクト移行用）",()=>ExportAvatarPackage(e),true);
                Button("このシーンをアンロード",()=>{Registry.Unload(e);report=null;plan=null;stale=true;Notice("アンロードしました。");});
                Button("バックアップを作成",()=>BackupScene(Registry.Resolve(e.sceneGuid)));
                Button("別のシーンとして複製",()=>{
                    if(Confirm("別名で複製","元のBlueprint IDを持った複製です。アップロード先の上書きにご注意ください。","複製する"))
                    {
                        var copy=registry.Duplicate(registry.entries.Single(r=>r.sceneGuid==e.sceneGuid));
                        Notice("複製しました: "+copy.path);draft=null;
                    }
                });
                if(e.sourceSceneGuid!=e.sceneGuid)Button("分割前のシーンへ戻る",()=>OpenScene(e.sourceSceneGuid,false));
                Button("登録のみ解除",()=>{
                    if(!Confirm("一覧から外しますか？",e.label+"\nシーンや素材ファイルは削除しません。","登録解除"))return;
                    registry.Remove(e);draft=null;Notice("登録のみ解除しました。");
                });
            }
        }

        void BackupScene(string p)
        {
            var t=Backups.Begin(p,"手動バックアップ");
            Notice("バックアップを照合しました: "+Store.Folder+"/"+t.Dir);
            RefreshHistory();
        }
        void RefreshHistory()
        {
            history=Backups.List(out incompletes);
            chosen=null;difference=null;
        }
        void HistoryPanel()
        {
            H("シーンのバックアップ");
            P("シーンと.metaのみ。素材は含めません。復旧は別名で保存します。");
            Button("今のシーンをバックアップ",()=>BackupScene(SceneManager.GetActiveScene().path),true);
            Button("バックアップを確認",RefreshHistory);
            if(history==null)return;
            if(incompletes>0)EditorGUILayout.HelpBox($"読めない記録 {incompletes} 件。元シーンは変更せず、管理フォルダをご確認ください。",MessageType.Warning);
            if(history.Count==0)Small("バックアップはまだありません。");
            foreach(var t in history)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P(t.kind+"　"+t.state);Small(t.utc+"  "+t.path);
                    if(!string.IsNullOrEmpty(t.sceneHash))Small(t.id);
                    Button("差分と処理記録",()=>{difference=Backups.Compare(t);chosen=t;});
                    if(t!=chosen)continue;
                    P(difference);
                    foreach(var info in t.results.Take(25))Small(info);
                    if(t.outputs.Count>0){Small("出力先:");foreach(var p in t.outputs.Take(25))Small(p);}
                    Button("別名で復旧",()=>{
                        if(!Confirm("別名で復旧",Backups.Compare(t)+"\n\n同じBlueprint IDを持つ別シーンを作成します。元への書き込みはありません。","復旧する"))return;
                        var result=Backups.Rescue(t);
                        RefreshHistory();Notice("新しいシーンに復旧しました。"+result);
                    });
                }
            }
        }
    }
}
