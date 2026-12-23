using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] SceneMap plan;
        [NonSerialized] int splitPage;
        [NonSerialized] bool showChecks,showSplitDetails;

        internal SceneMap SplitPlan=>plan;
        internal Report CurrentReport=>report;
        internal void StartSplitCheck()
        {
            plan=null;
            plan=SceneMap.Preflight();
            notesPage=splitPage=0;
            foreach(var row in plan.Avatars)
            {
                if(registry!=null && registry.entries.Any(e=>e.sourceSceneGuid==plan.guid && e.sourceKey==row.key))
                    row.Error("すでに登録済みです。一覧から開いてください。");
                // A check must never silently opt the user in to splitting every avatar.
                row.selected=false;
            }
            int count=plan.stops.Count==0?plan.Avatars.Count(x=>x.Eligible):0;
            Notice(count>0?$"分けられるのは {count} 体。対象を選んでください。":"分割は保留です。シーンをそのまま使えます。",
                count>0?MessageType.Info:MessageType.Warning);
        }

        void SplitUI()
        {
            Button(showChecks?"シーン全体の分割を閉じる":"シーン全体の分割…",()=>{
                showChecks=!showChecks;if(showChecks){showSolo=false;sharedPlans=null;}
                if(!showChecks)plan=null;
            });
            if(!showChecks)return;
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Small("元のシーンは残します。分割するのは選んだコピーだけ。");
                using(new EditorGUI.DisabledScope(Gate.Avatar==null))
                    Button("シーン全体を確認",StartSplitCheck,true);
                if(Gate.Avatar==null)Small("VRChat Avatars SDKが必要です。");
                if(plan==null)return;
                Small(plan.path);
                DisplayNotes(plan);
                if(plan.stops.Count>0)
                {
                    EditorGUILayout.HelpBox(plan.stops[0],MessageType.Warning);
                    if(plan.stops.Count>1 && (showSplitDetails=EditorGUILayout.Foldout(showSplitDetails,"ほかの保留理由",true)))
                        foreach(var problem in plan.stops.Skip(1))Small(problem);
                    Small("設定元を確認し、保存後に再チェックしてください。");
                    return;
                }
                var rows=plan.Avatars.ToArray();
                Small("共有中の設定・保留中のアバターは共通シーンに残します。");
                showSplitDetails=EditorGUILayout.Foldout(showSplitDetails,"Prefabと参照数の詳細",true);
                using(new EditorGUILayout.HorizontalScope())
                {
                    using(new EditorGUI.DisabledScope(!rows.Any(x=>x.Eligible)))
                        Button("対象を全選択",()=>{foreach(var r in rows)r.selected=r.Eligible;});
                    Button("すべて解除",()=>{foreach(var r in rows)r.selected=false;});
                }
                foreach(var r in rows.Skip(splitPage*PageSize).Take(PageSize))
                {
                    using(new EditorGUI.DisabledScope(!r.Eligible || plan.stops.Count>0))
                        r.selected=GUILayout.Toggle(r.selected,new GUIContent("#"+(r.order+1)+"  "+r.name,r.name),GUILayout.MinHeight(28));
                    if(r.companions.Count>0)Small($"FaceEmo {r.companions.Count} 組も一緒に保持");
                    if(showSplitDetails)Small($"Prefab {r.prefabs}　変更 {r.overrides}　他ルートとの参照 {r.external}");
                    foreach(var reason in r.errors.Take(showSplitDetails?10:1))Small("保留: "+reason);
                }
                int last=Math.Max(0,(rows.Length-1)/PageSize);
                if(last>0)
                {
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        using(new EditorGUI.DisabledScope(splitPage==0))Button("前へ",()=>splitPage--);
                        GUILayout.Label((splitPage+1)+" / "+(last+1),GUILayout.Width(55));
                        using(new EditorGUI.DisabledScope(last==splitPage))Button("次へ",()=>splitPage++);
                    }
                }
                Small("分割後は表情と着替えを確認してください。動的な参照は判定できません。");
                using(new EditorGUI.DisabledScope(plan.stops.Count>0||plan.Count==0))
                    Button("選んだ "+plan.Count+" 体を分ける…",()=>{
                        if(!Confirm("分割前の最終確認",plan.path+"\n\n対象 "+plan.Count+" 件。同じBlueprint IDとON/OFF状態を引き継ぎます。"+
                            "\n元はそのまま残し、別シーンを作成します。共通側には保留分も残ります。"+
                            "\n処理中は編集しないでください。キャンセルは1体ごとです。","分割を開始"))return;
                        var result=Migration.Execute(plan,registry);
                        Notice($"{plan.Count} 体を登録しました。表示中は元のシーンです。共通側: {result.outputs[0]}");
                        plan=null;showChecks=false;page=0;filter="";favorites=false;stale=true;
                        RefreshHistory();
                    },true);
            }
        }
    }
}
