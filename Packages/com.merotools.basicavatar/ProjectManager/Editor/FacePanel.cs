using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] FacePlan[] sharedPlans;
        [NonSerialized] bool showSolo;
        [NonSerialized] int soloPage;
        internal FacePlan[] IndividualPlans=>sharedPlans;
        internal void StartIndividualCheck()
        {
            sharedPlans=null;
            plan=null;showChecks=false;showSolo=true;soloPage=0;
            sharedPlans=FaceSolo.Check(registry);
            if(sharedPlans.Length==1)sharedPlans[0].expanded=true;
            int groups=sharedPlans.Count(p=>p.blocked=="");
            int eligible=sharedPlans.Where(p=>p.blocked=="").Sum(p=>p.rows.Count(r=>r.CanCopy));
            Notice(eligible>0?$"共有 {groups} 組。個別にできるのは {eligible} 体です。":
                sharedPlans.Length==0?"共有中のFaceEmoはありません。":"保留の理由を確認してください。",eligible>0?MessageType.Info:MessageType.Warning);
        }
        internal Ticket RunIndividual(FacePlan selected)
        {
            Gate.Need(sharedPlans!=null && sharedPlans.Contains(selected) && selected.Count>0,"再チェックしてください。");
            var current=selected.Count;
            var ticket=FaceSolo.Execute(selected,registry);
            sharedPlans=null;plan=null;showSolo=false;showChecks=false;
            page=0;filter="";favorites=false;stale=true;
            RefreshHistory();
            Notice($"{current} 体を個別に登録しました。表示中は元のシーンです。");
            return ticket;
        }
        void IndividualUI()
        {
            if(Gate.Avatar==null || Gate.Find(SceneMap.LauncherType)==null)return;
            Button(showSolo?"個別化を閉じる":"共有FaceEmoを個別にする…",()=>{
                showSolo=!showSolo;
                if(showSolo){showChecks=false;plan=null;}
                else sharedPlans=null;
            });
            if(!showSolo)return;
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Small("1人ずつ表情を編集したいときに。元の共有設定は残します。");
                Button("対象をチェック",StartIndividualCheck,true);
                if(sharedPlans==null || sharedPlans.Length==0)return;
                Small("選んだ人だけ、別シーンと専用のPrefab・FX・メニューを作成します。");
                foreach(var p in sharedPlans)
                {
                    p.expanded=EditorGUILayout.Foldout(p.expanded,$"#{p.helper.order+1}　{p.helper.name}　"+(p.blocked==""?$"{p.rows.Count} 体":"保留"),true);
                    if(!p.expanded)continue;
                    if(p.blocked!=""){EditorGUILayout.HelpBox(p.blocked,MessageType.Warning);continue;}
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        Button("可能な人を選択",()=>{foreach(var r in p.rows)r.selected=r.CanCopy;});
                        Button("選択を解除",()=>{foreach(var r in p.rows)r.selected=false;});
                    }
                    int last=Math.Max(0,(p.rows.Count-1)/PageSize);
                    int first=Math.Min(soloPage,last);
                    foreach(var row in p.rows.Skip(first*PageSize).Take(PageSize))
                    {
                        string caption=row.Role+"　"+row.actor.name;
                        using(new EditorGUI.DisabledScope(!row.CanCopy))
                            row.selected=GUILayout.Toggle(row.selected,new GUIContent(caption,caption),GUILayout.MinHeight(34));
                        Small(row.CanCopy?$"→ 本人専用　追加対象なし　/　#{row.actor.order+1}":"保留："+row.reason);
                    }
                    if(last>0)using(new EditorGUILayout.HorizontalScope())
                    {
                        using(new EditorGUI.DisabledScope(first==0))Button("前へ",()=>soloPage=first-1);
                        GUILayout.Label((first+1)+" / "+(last+1),GUILayout.Width(54));
                        using(new EditorGUI.DisabledScope(first==last))Button("次へ",()=>soloPage=first+1);
                    }
                    string cost=Store.Bytes(p.files.bytes*p.Count);
                    Small($"選択 {p.Count} 体　生成3点の複製 約{cost}（シーン・退避分は別）");
                    Small("表情クリップは共通。復元履歴は元に残し、個別側で新しく始めます。");
                    using(new EditorGUI.DisabledScope(p.Count==0))
                        Button($"選んだ {p.Count} 体を個別にする…",()=>{
                            string names=string.Join("、",p.Selection.Take(9).Select(x=>x.actor.name));
                            if(p.Count>9)names+=" ほか";
                            if(Confirm("専用のコピーを作成",names+"\n\n対象 "+p.Count+" 体。生成資産 約"+Store.Bytes(p.files.bytes*p.Count)+
                                "＋シーン・退避分。共有の表情クリップと元の設定は変えません。"+
                                "\nコピーの復元先を本人に設定し、元のBlueprint IDは維持します。"+
                                "\n失敗時は未登録で検査用ファイルを残します。","個別コピーを作成"))
                                RunIndividual(p);
                        },true);
                }
            }
        }
    }
}
