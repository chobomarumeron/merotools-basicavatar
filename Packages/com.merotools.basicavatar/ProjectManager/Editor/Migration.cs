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
    internal static class Migration
    {
        internal static void AddDefaultSceneTools(Scene individual)
        {
            var lightGo=new GameObject("Directional Light");
            SceneManager.MoveGameObjectToScene(lightGo,individual);
            lightGo.transform.position=new Vector3(0f,3f,0f);
            lightGo.transform.rotation=Quaternion.Euler(50f,-30f,0f);
            var light=lightGo.AddComponent<Light>();
            light.type=LightType.Directional;
            light.color=new Color(1f,0.95686275f,0.8392157f,1f);
            light.intensity=1f;
            light.shadows=LightShadows.Soft;

            var gmType=Gate.Find("BlackStartX.GestureManager.GestureManager");
            if(gmType!=null && typeof(Component).IsAssignableFrom(gmType))
            {
                var gmGo=new GameObject("GestureManager");
                SceneManager.MoveGameObjectToScene(gmGo,individual);
                gmGo.AddComponent(gmType);
            }
        }

        internal static bool IsDefaultSceneTool(RootRecord r)
        {
            if(r==null || r.descriptors!=0 || r.prefabs!=0 || !r.root || r.root.transform.childCount!=0)return false;
            var comps=r.root.GetComponents<Component>().Where(c=>c && !(c is Transform)).ToArray();
            if(comps.Length!=1)return false;
            if(r.name=="Directional Light" && comps[0] is Light)return true;
            if(r.name=="GestureManager" && comps[0].GetType().FullName=="BlackStartX.GestureManager.GestureManager")return true;
            return false;
        }

        static void VerifyGroup(SceneMap map,RootRecord[] bundle,bool ignoreDefaultTools=false)
        {
            map.Verify(bundle,ignoreDefaultTools);
            var avatar=map.Avatars.Single();
            Gate.Need(map.Review==0 && map.Shared==0 && avatar.Eligible && avatar.Bundle.Length==bundle.Length,
                "保存後の設定を確認できません。登録しません。");
        }

        static void Protect(Scene original,Scene stage,int count)
        {
            Gate.EditorReady();
            Gate.Need(original.isLoaded && !original.isDirty && stage.isLoaded && Gate.UserSceneCount==count,
                "処理中に別の変更が入りました。シーンを保存・破棄せず停止します。");
        }

        // This is a copy-only transaction. Unselected scene objects remain
        // unexamined for eligibility and their disposable copy is never saved.
        static void VerifyPicked(Scene individual,RootRecord[] bundle,bool ignoreDefaultTools=false)
        {
            Gate.Need(!EditorSceneManager.DetectCrossSceneReferences(individual),
                "候補から別のシーンへ参照が残っています: "+bundle.Last(r=>r.descriptors==1).name);
            var map=SceneMap.Read(individual,scoped:true);
            VerifyGroup(map,bundle,ignoreDefaultTools);
            Gate.Need(map.roots.All(r=>r.errors.Count==0),"候補か専用設定に未解決の参照があります。");
        }
        internal static Ticket ExecutePicked(SceneMap plan,Registry registry)
        {
            Gate.Clean();
            Gate.Need(plan!=null && plan.scoped && plan.stops.Count==0 && plan.Count>0,"候補だけを確認してください。");
            var source=SceneManager.GetActiveScene();
            Gate.Need(Gate.UserSceneCount==1 && source.path==plan.path && Backups.SceneGuid(source.path)==plan.guid &&
                Store.Hash(Store.Asset(source.path))==plan.fileHash && Store.Hash(Store.Asset(source.path+".meta"))==plan.metaHash,
                "元シーンが変わりました。もう一度候補を確認してください。");
            var chosen=plan.Selected.ToArray();
            Gate.Need(!chosen.Any(t=>registry.entries.Any(e=>e.sourceSceneGuid==plan.guid && e.sourceKey==t.key)),
                "登録済みの候補があります。もう一度確認してください。");
            var onlyOrders=new HashSet<int>(chosen.SelectMany(a=>a.Bundle.Select(b=>b.order)));
            var current=SceneMap.Read(source,true,scoped:true,onlyOrders:onlyOrders);
            foreach(var actor in chosen)current.MatchBundle(actor);
            var ticket=Backups.Begin(source.path,"選んだアバターだけをコピー");
            try
            {
                Gate.Need(ticket.sceneHash==plan.fileHash && ticket.metaHash==plan.metaHash,"退避中に元シーンが変更されました。");
                string scratch=Backups.NewCopy(ticket,ticket.id+"/Picked_ForReview.unity");
                string scratchGuid=Backups.SceneGuid(scratch);
                var entries=new List<Entry>();
                for(int i=0;i<chosen.Length;i++)
                {
                    var actor=chosen[i];
                    if(Gate.Progress("選んだアバターだけをコピー",$"{i+1} / {chosen.Length}　{actor.name}",i,chosen.Length))
                        throw new OperationCanceledException();
                    var bundle=actor.Bundle;
                    var output=Store.Scenes+"/"+ticket.id+"/Avatar_"+(actor.order+1).ToString("000")+".unity";
                    Scene stage=default,individual=default,check=default;
                    bool moveStarted=false, ownNew=false;
                    try
                    {
                        stage=EditorSceneManager.OpenScene(scratch,OpenSceneMode.Additive);
                        Protect(source,stage,2);
                        Gate.Need(stage!=source && stage.path==scratch && !stage.isDirty,
                            "検証用コピーを変更せずに開けませんでした。");
                        var actorOrders=new HashSet<int>(bundle.Select(b=>b.order));
                        var baseline=SceneMap.Read(stage,true,scoped:true,onlyOrders:actorOrders);
                        baseline.MatchBundle(actor);
                        var objects=bundle.Select(r=>baseline.At(r.order).root).ToArray();
                        Gate.Need(objects.All(o=>o && o.scene==stage && o.transform.parent==null),"候補の配置を確認できません。");
                        individual=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
                        Protect(source,stage,3);
                        Gate.Need(individual!=source && individual!=stage && individual.path=="" &&
                            individual.rootCount==0,"新しい空のシーンを作成できません。");
                        ownNew=true;
                        if(SceneManager.GetActiveScene()==individual)Registry.Activate(source);
                        moveStarted=true;
                        foreach(var o in objects)SceneManager.MoveGameObjectToScene(o,individual);
                        Gate.Need(objects.All(o=>o && o.scene==individual) && individual.rootCount==objects.Length,
                            "新しいシーンの中身を確認できません。");
                        VerifyPicked(individual,bundle,false);
                        AddDefaultSceneTools(individual);
                        Protect(source,stage,3);
                        FaceFiles.NewOnly(output,ticket);
                        ticket.outputs.Add(output);ticket.Mark("仮保存・未登録");
                        Gate.Need(EditorSceneManager.SaveScene(individual,output,false) &&
                            individual.path==output && !individual.isDirty,"個別シーンを保存できません。");
                        Gate.Need(EditorSceneManager.CloseScene(individual,true),"検査対象を閉じられません。");
                        ownNew=false;
                        // Drop only the scratch modifications made by our moves.
                        Gate.Need(stage.path==scratch && EditorSceneManager.CloseScene(stage,true),"検証用コピーを閉じられません。");
                        check=EditorSceneManager.OpenScene(output,OpenSceneMode.Additive);
                        Protect(source,check,2);
                        Gate.Need(check.path==output && !check.isDirty,"保存した内容を確認できません。");
                        VerifyPicked(check,bundle,true);
                        Gate.Need(!check.isDirty && EditorSceneManager.CloseScene(check,true),"再確認中に変更されました。");
                        var entry=Entry.From(output,actor.name,plan.guid,actor.key);
                        entry.group="選択分割 / "+Path.GetFileNameWithoutExtension(plan.path);
                        entries.Add(entry);
                        ticket.results.Add(actor.key+" 保存・再読込で照合済み "+actor.hash);
                    }
                    catch(InvalidOperationException e)
                    {throw new InvalidOperationException(actor.name+"："+e.Message);}
                    finally
                    {
                        if(check.IsValid() && check.isLoaded && check!=source && check.path==output && !check.isDirty)
                            EditorSceneManager.CloseScene(check,true);
                        if(ownNew && individual.IsValid() && individual.isLoaded && individual!=source && (individual.path=="" || individual.path==output))
                            EditorSceneManager.CloseScene(individual,true);
                        if(stage.IsValid() && stage.isLoaded && stage!=source && stage.path==scratch && (moveStarted || !stage.isDirty))
                            EditorSceneManager.CloseScene(stage,true);
                        if(source.isLoaded && SceneManager.GetActiveScene()!=source)Registry.Activate(source);
                    }
                }
                Gate.Clean();Backups.Unchanged(ticket);
                var final=SceneMap.Read(source,true,scoped:true,onlyOrders:onlyOrders);
                foreach(var actor in chosen)final.MatchBundle(actor);
                Gate.Clean();Backups.Unchanged(ticket);
                Backups.RemoveVerifiedScratch(ticket,scratch,scratchGuid);
                Gate.Clean();Backups.Unchanged(ticket);
                ticket.Mark("全件照合済み・登録待ち");
                registry.Replace(registry.entries.Concat(entries));
            }
            catch(Exception e)
            {
                try{ticket.Mark("中断・未登録（検査用）");}catch(Exception){}
                if(e is OperationCanceledException)throw;
                throw new InvalidOperationException(e.Message+"\n元シーンは保存せず中止しました。未登録物: "+Store.Scenes+"/"+ticket.id);
            }
            try{ticket.Mark("選択分割・登録済み");}catch(Exception){Debug.LogWarning("一覧への登録は完了しましたが履歴の最終更新に失敗しました。");}
            return ticket;
        }

        internal static Ticket Execute(SceneMap plan,Registry registry,Func<int,bool> cancel=null)
        {
            Gate.Clean();
            Gate.Need(plan!=null && plan.stops.Count==0 && plan.Count>0,"診断結果を確認してください。");
            var source=SceneManager.GetActiveScene();
            Gate.Need(Gate.UserSceneCount==1 && source.path==plan.path && Backups.SceneGuid(source.path)==plan.guid &&
                Store.Hash(Store.Asset(source.path))==plan.fileHash && Store.Hash(Store.Asset(source.path+".meta"))==plan.metaHash,
                "対象が変わりました。改めて分割前チェックをしてください。");
            var current=SceneMap.Read(source,true);
            current.Verify(plan.roots);
            var chosen=plan.Selected.ToArray();
            foreach(var avatar in chosen)
            {
                var next=current.roots[avatar.order];
                Gate.Need(avatar.Bundle.Select(x=>x.order).SequenceEqual(next.Bundle.Select(x=>x.order)),
                    "一緒に移す設定が変わりました。再チェックしてください。");
            }
            Gate.Need(chosen.All(t=>current.roots[t.order].Eligible),"分割可否が変わりました。改めて診断してください。");
            Gate.Need(!chosen.Any(t=>registry.entries.Any(e=>e.sourceSceneGuid==plan.guid && e.sourceKey==t.key)),
                "登録済みの対象があります。選択を外してから実行してください。");
            var ticket=Backups.Begin(source.path,"シーン分割");
            Gate.Need(ticket.sceneHash==plan.fileHash && ticket.metaHash==plan.metaHash,"退避時点で変更がありました。");
            string common=Backups.NewCopy(ticket,ticket.id+"/CommonAndReview.unity");
            ticket.Mark("コピーを検査中");
            Scene work=default;
            var entries=new List<Entry>();
            var keep=plan.roots.ToList();
            bool stopped=false;
            try
            {
                work=EditorSceneManager.OpenScene(common,OpenSceneMode.Additive);
                Protect(source,work,2);
                Gate.Need(work.path==common && !work.isDirty && work.handle!=source.handle,
                    "別のツールがシーンを編集したか、作業コピーを確認できません。");
                var baseline=SceneMap.Read(work,true);
                baseline.Verify(plan.roots);
                Gate.Need(chosen.All(t=>baseline.roots[t.order].Eligible),"コピー側の依存関係が変化しました。");
                ticket.Mark("分割中");
                for(int i=0;i<chosen.Length;i++)
                {
                    var t=chosen[i];
                    if(Gate.Progress("個別シーンを作成",$"{i+1} / {chosen.Length}　{t.name}",i,chosen.Length) ||
                        (cancel!=null && cancel(i))){stopped=true;break;}
                    Protect(source,work,2);
                    var bundle=t.Bundle;
                    Gate.Need(bundle.Select(x=>x.order).SequenceEqual(baseline.roots[t.order].Bundle.Select(x=>x.order)),
                        "コピー側の設定が一致しません。処理を中止します。");
                    var objects=bundle.Select(x=>baseline.roots[x.order].root).ToArray();
                    for(int j=0;j<objects.Length;j++)
                        Gate.Need(objects[j] && objects[j].scene==work && !objects[j].transform.parent &&
                            objects[j].name==bundle[j].name,"コピー側のルートに変更がありました。");
                    string output=Store.Scenes+"/"+ticket.id+"/Avatar_"+(t.order+1).ToString("000")+".unity";
                    Gate.Need(!File.Exists(Store.PathIn(output,Store.Scenes)) && !File.Exists(Store.PathIn(output+".meta",Store.Scenes)) &&
                        string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(output)),"既存ファイルへの上書きを拒否しました。");
                    ticket.outputs.Add(output); ticket.Mark("移動前 "+(i+1));
                    var individual=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
                    Protect(source,work,3);
                    Gate.Need(individual.rootCount==0 && individual.path=="" && individual!=work && individual!=source,
                        "新規シーンの内容が空ではありません。");
                    // Never edit source objects. Move each exclusive companion on the same
                    // QA-checked working copy, and do not save any partial reference closure.
                    foreach(var obj in objects)SceneManager.MoveGameObjectToScene(obj,individual);
                    Protect(source,work,3);
                    Gate.Need(objects.All(o=>o && o.scene==individual) && individual.rootCount==objects.Length &&
                        !EditorSceneManager.DetectCrossSceneReferences(work) && !EditorSceneManager.DetectCrossSceneReferences(individual),
                        "移動後の参照を保証できません。");
                    VerifyGroup(SceneMap.Read(individual),bundle);
                    Gate.Need(EditorSceneManager.SaveScene(individual,output,false) && !individual.isDirty &&
                        individual.path==output,"新規の個別シーンを保存できません。");
                    Gate.Need(EditorSceneManager.CloseScene(individual,true),"保存した個別シーンを閉じられません。");
                    var check=EditorSceneManager.OpenScene(output,OpenSceneMode.Additive);
                    Protect(source,work,3);
                    Gate.Need(check.path==output && !check.isDirty,"読み直したシーンが変更されました。");
                    VerifyGroup(SceneMap.Read(check),bundle);
                    Gate.Need(!check.isDirty && EditorSceneManager.CloseScene(check,true),"照合後に変更が入りました。");
                    var entry=Entry.From(output,t.name,plan.guid,t.key);
                    entry.group="分割 / "+Path.GetFileNameWithoutExtension(plan.path);
                    entries.Add(entry);
                    foreach(var part in bundle)keep.Remove(part);
                    ticket.results.Add(t.key+" 照合済み "+t.hash);
                    ticket.Mark("照合済 "+entries.Count);
                }
                Protect(source,work,2);
                SceneMap.Read(work).Verify(keep);
                Gate.Need(work.path==common && Store.Hash(Store.Asset(common))==ticket.sceneHash,
                    "共通側のコピーが変更されました。自動保存しません。");
                if(work.isDirty || entries.Count>0)
                    Gate.Need(EditorSceneManager.SaveScene(work,common,false),"共通側のコピーを保存できません。");
                Gate.Need(!work.isDirty && EditorSceneManager.CloseScene(work,true),"共通側を閉じられません。");
                work=EditorSceneManager.OpenScene(common,OpenSceneMode.Additive);
                Protect(source,work,2);
                SceneMap.Read(work).Verify(keep);
                Gate.Need(!work.isDirty && EditorSceneManager.CloseScene(work,true),"共通シーン再検査後に変更がありました。");
                Registry.Activate(source);
                int count=Gate.UserSceneCount;
                Gate.Need(count==1,"元のシーン復帰後の通常シーン数が1ではありません: "+count);
                Gate.Clean();Backups.Unchanged(ticket);
                SceneMap.Read(source).Verify(plan.roots);
                Gate.Clean();
                if(stopped){ticket.Mark("中断・未登録");throw new OperationCanceledException();}
                ticket.Mark("登録準備済み");
                registry.Replace(registry.entries.Concat(entries));
                ticket.Mark("分割・登録済み");
                return ticket;
            }
            catch(OperationCanceledException)
            {
                if(work.isLoaded && !work.isDirty && work.path==common && work!=source)EditorSceneManager.CloseScene(work,true);
                if(source.isLoaded)Registry.Activate(source);
                ticket.Mark("中断・未登録");
                throw;
            }
            catch(Exception e)
            {
                try {ticket.Mark("確認必要・自動再試行なし");}catch(Exception){}
                throw new InvalidOperationException(e.Message+"\n退避先 "+Store.Folder+"/"+ticket.Dir+
                    "。生成物は残しました。未保存シーンは確認してから閉じてください。");
            }
        }
    }
}
