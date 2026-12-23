using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    internal static class FaceSolo
    {
        internal static FacePlan[] Check(Registry registry)
        {
            Gate.Clean();
            var map=SceneMap.Preflight();
            var result=FacePlan.Find(map,registry);
            Gate.Clean();
            return result;
        }
        // An execution starts from a full re-check, not a stale window. Read the same
        // immutable scratch scene once per selected avatar. Unity rehydrates the saved
        // scene-local graph, including shared nodes and cycles, for each independent file.
        static void Stable(Scene source,int count,[System.Runtime.CompilerServices.CallerLineNumber] int line=0)
        {
            Gate.EditorReady();
            Gate.Need(source.isLoaded && !source.isDirty && SceneManager.GetActiveScene()==source &&
                Gate.UserSceneCount==count,"開いているシーンが変わりました。登録せずに止めます。検査 "+line+" ("+Gate.UserSceneCount+"/"+count+"、変更 "+source.isDirty+"、選択 "+(SceneManager.GetActiveScene()==source)+")");
        }
        static void Same(FacePlan original,FacePlan current,FaceRow row)
        {
            Gate.Need(current!=null && current.blocked=="" && current.Assignment==original.Assignment &&
                current.files.Stamp==original.files.Stamp && row.slot<current.rows.Count && current.rows[row.slot].CanCopy,
                "登録状態かFaceEmoの対象・出力が変わりました。もう一度確認してください。");
            if(original.scene.scoped)current.scene.MatchRoot(row.actor);
        }
        static FacePlan Current(SceneMap map,FacePlan original,Registry registry)
        {
            // A candidate-only copy must not consume or repair the other roots
            // retained in the original. Compare the exact picked actor in Same().
            if(!original.scene.scoped)map.Verify(original.scene.roots);
            else map.MatchRoot(original.helper);
            return FacePlan.Find(map,registry,helperOnly:original.helper.order).SingleOrDefault();
        }
        static HashSet<int> Ids(SceneMap map)
        {
            var all=map.roots.SelectMany(r=>r.root.GetComponentsInChildren<MonoBehaviour>(true))
                .Where(c=>c && c.GetType().FullName==SceneMap.LauncherType);
            var used=new HashSet<int>();
            foreach(var l in all)
            {
                using(var so=new SerializedObject(l))
                {
                    var p=so.FindProperty("InstanceId");
                    if(p==null && map.scoped)continue;
                    Gate.Need(p!=null,"設定の識別子が見つかりません。");
                    used.Add(p.intValue);
                }
                used.Add(l.gameObject.GetInstanceID());
            }
            return used;
        }
        static int Next(HashSet<int> used)
        {
            for(int i=0;i<64;i++)
            {
                int n=BitConverter.ToInt32(Guid.NewGuid().ToByteArray(),0);
                if(n!=0 && used.Add(n))return n;
            }
            throw new InvalidOperationException("新しい識別子を発行できません。");
        }
        static SceneMap Validate(Scene individual,RootRecord sourceActor,RootRecord sourceHelper,
            FaceFiles previous,FaceFiles files,string label,int id,bool ignoreDefaultTools=false)
        {
            var map=SceneMap.Read(individual);
            int coreRoots=ignoreDefaultTools?map.roots.Count(r=>!Migration.IsDefaultSceneTool(r)):map.roots.Count;
            Gate.Need(map.stops.Count==0 && coreRoots==2 && map.Avatars.Count()==1 &&
                map.Review==0 && map.Shared==0 && map.Helpers==1 && !EditorSceneManager.DetectCrossSceneReferences(individual),
                "設定と本人の参照を保証できません。"+string.Join(" / ",map.stops.Take(1)));
            var a=map.Avatars.Single();
            Gate.Need(a.Eligible && a.companions.Count==1 && a.name==sourceActor.name,"本人と専用設定が揃っていません。");
            var helper=a.companions.Single();
            var binding=FaceBinding.For(helper);
            var descriptor=a.root.GetComponent(Gate.Avatar);
            binding.Verify(descriptor,files.prefab,id,label);
            Gate.Need(binding.SettingsDigest()==FaceBinding.For(sourceHelper).SettingsDigest(),"編集設定の内容が変わりました。");
            files.Placement(a.root);
            Gate.Need(FaceFiles.Read(files.prefab).Stamp==files.Stamp,"コピーのファイル内容が変わりました。");
            // Ignore only the 3 intentionally new asset IDs on the comparison pass.
            // A separate, unaliased pass is required before AND after reopening.
            var normalized=SceneMap.Read(individual,false,previous.Aliases(files));
            var actor=normalized.Avatars.Single();
            Gate.Need(normalized.stops.Count==0 && actor.hash==sourceActor.hash &&
                actor.prefabs==sourceActor.prefabs && actor.components==sourceActor.components &&
                actor.overrides==sourceActor.overrides,"アバターの保存内容が変化しました："+Difference(sourceActor,actor));
            Gate.Need(helper.localData==sourceHelper.localData && helper.parts.Count==sourceHelper.parts.Count,
                "編集データの件数が変わりました。");
            foreach(var p in sourceHelper.parts)
            {
                // These exact objects contain the deliberately changed name, identity,
                // assignment and restoration pointer. Every *other* nested payload,
                // including actual menu, gesture and GUID records, must hash identically.
                if(p.Key=="root/go" || p.Key.EndsWith(":"+SceneMap.LauncherType,StringComparison.Ordinal) ||
                    p.Key.EndsWith(":Suzuryg.FaceEmo.Components.RestorationCheckpoint",StringComparison.Ordinal) ||
                    p.Key.EndsWith(":Suzuryg.FaceEmo.Components.Settings.AV3Setting",StringComparison.Ordinal))continue;
                Gate.Need(helper.parts.TryGetValue(p.Key,out string h) && h==p.Value,"保存メニューまたは関連設定が変化しました："+p.Key);
            }
            return map;
        }
        static string Difference(RootRecord a,RootRecord b)=>a.parts.Keys.Union(b.parts.Keys).FirstOrDefault(k=>
            !a.parts.TryGetValue(k,out string s) || !b.parts.TryGetValue(k,out string t) || s!=t)??"構成数";

        static Entry Create(Scene source,Ticket t,string workPath,FacePlan plan,FaceRow row,Registry registry,
            HashSet<int> used,HashSet<string> unique,List<FaceFiles> verified)
        {
            Stable(source,1);
            Backups.Unchanged(t);
            Gate.Need(Store.Hash(Store.Asset(workPath))==t.sceneHash,"作業コピーが変更されています。");
            string part="FaceEmo_"+(row.actor.order+1).ToString("000");
            string folder=Store.Scenes+"/"+t.id+"/"+part;
            string output=folder+"/"+part+".unity";
            string label="FaceEmo_PM_"+part.Substring(8)+"_"+t.id.Substring(0,12);
            int id=Next(used);
            Gate.Need(!plan.scene.roots.Any(r=>r.name==label) &&
                !AssetDatabase.IsValidFolder("Assets/Suzuryg/FaceEmo/AutoBackup/"+label),
                "同名の自動バックアップが存在します。");
            Scene work=default,individual=default,check=default;
            bool ownWork=false,ownNew=false;
            try
            {
                work=EditorSceneManager.OpenScene(workPath,OpenSceneMode.Additive);
                Stable(source,2);
                Gate.Need(work.path==workPath && work!=source && !work.isDirty,"作業コピーを変更せずに開けません。");
                var map=SceneMap.Read(work,scoped:plan.scene.scoped);
                var current=Current(map,plan,registry);
                Same(plan,current,row);
                var actor=current.rows[row.slot].actor;
                var helper=current.helper;
                var binding=FaceBinding.For(helper);
                var desc=actor.root.GetComponent(Gate.Avatar);
                Gate.Need(actor.root.scene==work && helper.root.scene==work &&
                    binding.Targets()[row.slot]==desc && binding.settings!=FaceBinding.For(plan.helper).settings &&
                    binding.menu!=FaceBinding.For(plan.helper).menu,"作業用の設定が独立していません。");
                var files=current.files.Copy(folder,t);
                Gate.Need(files.guids.All(g=>unique.Add(g)),"新しい資産の識別子が重複しています。");
                Stable(source,2);
                Gate.Need(!work.isDirty,"ほかのツールがコピーを変更しています。");
                ownWork=true;
                binding.Configure(desc,files.prefab);
                binding.Assign(id,label);
                current.files.Rebind(actor.root,files);
                Stable(source,2);
                individual=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
                // NewScene(Additive) can intentionally focus the just-created
                // scene. Restore our original only after confirming its identity.
                if(individual.isLoaded && individual!=work && individual!=source && individual.path=="" &&
                    individual.rootCount==0 && SceneManager.GetActiveScene()==individual && source.isLoaded &&
                    !source.isDirty && Gate.UserSceneCount==3) Registry.Activate(source);
                Stable(source,3);
                Gate.Need(individual!=source && individual!=work && individual.rootCount==0 && individual.path=="","空のシーンを作成できません。");
                ownNew=true;
                foreach(var r in new[]{actor,helper}.OrderBy(x=>x.order))
                    SceneManager.MoveGameObjectToScene(r.root,individual);
                Gate.Need((plan.scene.scoped || !EditorSceneManager.DetectCrossSceneReferences(work)) &&
                    !EditorSceneManager.DetectCrossSceneReferences(individual),"別のシーンへの参照が残っています。");
                var before=Validate(individual,row.actor,plan.helper,plan.files,files,label,id,false);
                Migration.AddDefaultSceneTools(individual);
                Stable(source,3);
                FaceFiles.NewOnly(output,t);
                t.outputs.Add(output);t.Mark("仮保存・未登録 "+part);
                Gate.Need(EditorSceneManager.SaveScene(individual,output,false) && individual.path==output &&
                    !individual.isDirty,"専用の新規シーンを保存できません。");
                Gate.Need(EditorSceneManager.CloseScene(individual,true),"確認用シーンを閉じられません。");
                ownNew=false;
                Gate.Need(EditorSceneManager.CloseScene(work,true),"作業コピーを閉じられません。");
                ownWork=false;
                Stable(source,1);
                check=EditorSceneManager.OpenScene(output,OpenSceneMode.Additive);
                Stable(source,2);
                Gate.Need(check.path==output && !check.isDirty,"新しいシーンを確認できません。");
                var reopened=Validate(check,row.actor,plan.helper,plan.files,files,label,id,true);
                reopened.Verify(before.roots,true);
                Gate.Need(!check.isDirty && EditorSceneManager.CloseScene(check,true),"再読込した内容が変わりました。");
                Stable(source,1);Backups.Unchanged(t);
                var entry=Entry.From(output,row.actor.name,plan.scene.guid,row.actor.key);
                entry.group="FaceEmo 個別 / "+Path.GetFileNameWithoutExtension(source.path);
                t.results.Add(part+" 単独設定と3資産を照合済み");
                verified.Add(files);
                return entry;
            }
            finally
            {
                // Never close the user's source or arbitrary editor scenes. The only
                // unsaved changes we discard are in our own disposable work scenes.
                if(check.IsValid() && check.isLoaded && check!=source && check.path==output && !check.isDirty)
                    EditorSceneManager.CloseScene(check,true);
                if(ownNew && individual.IsValid() && individual.isLoaded && individual!=source &&
                    (individual.path=="" || individual.path==output))EditorSceneManager.CloseScene(individual,true);
                if(work.IsValid() && work.isLoaded && work!=source && work.path==workPath && (ownWork || !work.isDirty))
                    EditorSceneManager.CloseScene(work,true);
                if(source.isLoaded && SceneManager.GetActiveScene()!=source)Registry.Activate(source);
            }
        }
        // The source is immutable. Staging files are new and inert. An interruption
        // never auto-registers partial scenes, deletes data, or rewrites an old entry.
        internal static Ticket Execute(FacePlan plan,Registry registry,Func<int,bool> cancel=null)
        {
            Gate.Clean();
            Gate.Need(!Resources.FindObjectsOfTypeAll<EditorWindow>().Any(w=>w && w.GetType().FullName=="Suzuryg.FaceEmo.AppMain.MainWindow"),
                "FaceEmoの編集を保存し、FaceEmoのウィンドウを閉じてから作成してください。");
            Gate.Need(plan!=null && plan.blocked=="" && plan.Count>0 && Gate.UserSceneCount==1 &&
                plan.rows.All(r=>!r.selected || r.CanCopy),"個別にする対象を確認してください。");
            var source=SceneManager.GetActiveScene();
            var baseline=plan.scene;
            Gate.Need(source.path==baseline.path && Backups.SceneGuid(source.path)==baseline.guid &&
                Store.Hash(Store.Asset(source.path))==baseline.fileHash && Store.Hash(Store.Asset(source.path+".meta"))==baseline.metaHash,
                "対象が変わりました。もう一度確認してください。");
            var original=SceneMap.Read(source,true,scoped:baseline.scoped);
            var selected=plan.Selection.ToArray();
            var check=Current(original,plan,registry);
            foreach(var row in selected)Same(plan,check,row);
            var used=Ids(original);
            var unique=new HashSet<string>(plan.files.guids);
            var pending=new List<Entry>();
            var verified=new List<FaceFiles>();
            var t=Backups.Begin(source.path,"FaceEmo 個別化");
            try
            {
                Gate.Need(t.sceneHash==baseline.fileHash && t.metaHash==baseline.metaHash,"退避中に変更がありました。");
                var dir=Store.Scenes+"/"+t.id;
                Gate.Need(!Directory.Exists(Store.Asset(dir)) && !File.Exists(Store.Asset(dir+".meta")),"取引IDが使用されています。");
                string scratch=Backups.NewCopy(t,t.id+"/Shared_ForReview.unity");
                string scratchGuid=Backups.SceneGuid(scratch);
                for(int i=0;i<selected.Length;i++)
                {
                    if(Gate.Progress("専用シーンを作成",$"{i+1} / {selected.Length}　{selected[i].actor.name}",i,selected.Length) ||
                        (cancel!=null && cancel(i)))throw new OperationCanceledException();
                    pending.Add(Create(source,t,scratch,plan,selected[i],registry,used,unique,verified));
                }
                Gate.Clean();Stable(source,1);
                var final=Current(SceneMap.Read(source,true,scoped:baseline.scoped),plan,registry);
                foreach(var row in selected)Same(plan,final,row);
                Gate.Need(verified.Count==pending.Count && verified.All(x=>FaceFiles.Read(x.prefab).Stamp==x.Stamp) &&
                    Store.Hash(Store.Asset(scratch))==t.sceneHash,"最終照合に失敗しました。");
                Backups.Unchanged(t);
                Gate.Clean();
                if(baseline.scoped)Backups.RemoveVerifiedScratch(t,scratch,scratchGuid);
                t.Mark("全件照合済み・登録待ち");
                registry.Replace(registry.entries.Concat(pending));
            }
            catch(Exception e)
            {
                // No edits to the shared scene, assets or registry were committed.
                // Keep everything in this transaction's isolated, unregistered folder.
                try { t.Mark("中断・全件未登録（検査用）"); }catch(Exception){}
                if(e is OperationCanceledException)throw;
                throw new InvalidOperationException(e.Message+"\n一括登録を取り止めました。未登録の検査用フォルダ："+Store.Scenes+"/"+t.id);
            }
            try{t.Mark("個別化・登録済み");}catch(Exception){Debug.LogWarning("一覧への登録は完了しましたが履歴の最終更新に失敗しました。");}
            return t;
        }
    }
}
