using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal sealed class PickPreview
    {
        internal SceneMap map;
        internal FacePlan[] groups;
        internal readonly List<string> notes=new List<string>();
        internal GameObject[] input;
        internal int Count=>map.Count+groups.Sum(g=>g.Count);
        internal int Shared=>groups.Sum(g=>g.Count);

        internal static GameObject Resolve(Object candidate)
        {
            // Unity retains managed wrappers after closing a scene or deleting a component.
            if(!candidate)return null;
            var go=candidate as GameObject;
            if(!go && candidate is Component c)go=c.gameObject;
            if(!go || EditorUtility.IsPersistent(go) || Gate.Avatar==null || !go.scene.IsValid() ||
               !go.scene.isLoaded || EditorSceneManager.IsPreviewScene(go.scene) ||
               go.scene!=SceneManager.GetActiveScene() || PrefabStageUtility.GetCurrentPrefabStage()!=null)return null;
            for(var t=go.transform;t;t=t.parent)
                if(t.GetComponent(Gate.Avatar))return t.gameObject;
            return null;
        }

        internal static PickPreview Read(GameObject[] picks,Registry reg)
        {
            Gate.Need(picks.Length>0 && picks.All(x=>x && x==Resolve(x)),"対象が削除されたか、開いているシーンが変わりました。候補を選び直してください。");
            var onlyOrders=new HashSet<int>(picks.Where(x=>x.transform.parent==null).Select(x=>x.transform.GetSiblingIndex()));
            var m=SceneMap.Preflight(scoped:true,onlyOrders:onlyOrders);
            Gate.Need(m.stops.Count==0,"このシーンは分割できません。"+string.Join(" / ",m.stops.Take(2)));
            var pickedRows=new HashSet<RootRecord>(m.Avatars.Where(a=>picks.Contains(a.root)));
            var p=new PickPreview{map=m,groups=FacePlan.Find(m,reg,pickedRows),input=picks.ToArray()};
            foreach(var r in m.roots)r.selected=false;
            foreach(var go in picks)
            {
                var r=m.Avatars.SingleOrDefault(a=>a.root==go);
                var prefix=go.name+"：";
                if(r==null){p.notes.Add(prefix+"保留（アバターをシーン直下に置いてください）");continue;}
                if(reg.entries.Any(e=>e.sourceSceneGuid==m.guid && e.sourceKey==r.key)){
                    p.notes.Add(prefix+"登録済み（上書きしません）");continue;
                }
                if(r.descriptors!=1 || r.root.transform.parent!=null)
                {p.notes.Add(prefix+"保留（ルートにアバターが1体だけ必要です）");continue;}
                var hits=p.groups.SelectMany(g=>g.rows.Where(s=>s.actor==r).Select(s=>new{g,s})).ToArray();
                if(hits.Length==1 && hits[0].g.blocked=="" && hits[0].s.CanCopy){
                    hits[0].s.selected=true;p.notes.Add(prefix+"共有FaceEmoを本人専用に複製");continue;
                }
                if(hits.Length!=0){
                    var reason=hits.Length>1?"複数の共有設定があります":hits[0].g.blocked!=""?hits[0].g.blocked:hits[0].s.reason;
                    p.notes.Add(prefix+"保留（"+reason+"）");continue;
                }
                if(!r.Eligible){p.notes.Add(prefix+"保留（"+string.Join(" / ",r.errors.Take(2))+"）");continue;}
                r.selected=true;
                p.notes.Add(prefix+(r.companions.Count>0?"専用FaceEmoと一緒にコピー":"アバターをコピー"));
            }
            return p;
        }
    }

    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] readonly List<GameObject> hierarchyPicks=new List<GameObject>();
        [NonSerialized] PickPreview pickPreview;
        [NonSerialized] bool pickList;
        [NonSerialized] int pickPage;
        internal int PickCount=>hierarchyPicks.Count;
        internal PickPreview SelectionPlan=>pickPreview;

        // Both controls use this identical entry point; capture drag objects during
        // DragPerform because Unity clears its global drag state on the next event.
        internal void AddHierarchyTargets(Object[] input)
        {
            var add=0;var invalid=0;var repeat=0;
            foreach(var o in input){
                var go=PickPreview.Resolve(o);
                if(!go){invalid++;continue;}
                if(hierarchyPicks.Contains(go)){repeat++;continue;}
                hierarchyPicks.Add(go);add++;
            }
            if(add>0){pickPreview=null;pickList=true;showChecks=false;plan=null;showSolo=false;sharedPlans=null;}
            Notice($"追加 {add} 体　重複 {repeat} 件　対象外 {invalid} 件"+
                (invalid>0 || input.Length==0?"。開いているシーンのアバターか、その子を選んでください。":""),
                invalid>0||input.Length==0?MessageType.Warning:MessageType.Info);
            Repaint();
        }
        internal const string HierarchyMenu="GameObject/MeroTools/個別シーンの候補に追加";
        [MenuItem(HierarchyMenu,true)]
        static bool CanAddContext()=>Selection.objects.Any(o=>PickPreview.Resolve(o));
        [MenuItem(HierarchyMenu,false,49)]
        static void ContextAdd()
        {
            ShowManager();var win=GetWindow<ProjectManagerWindow>();
            win.Tab("アバター");win.AddCurrentHierarchy();
        }

        internal void AddCurrentHierarchy()=>AddHierarchyTargets(Selection.objects);
        internal void CheckHierarchyTargets()
        {
            pickPreview=null;registry=Registry.Open();
            pickPreview=PickPreview.Read(hierarchyPicks.ToArray(),registry);
            Notice($"候補のみ：作成可能 {pickPreview.Count} / {pickPreview.input.Length} 体。確認だけで、まだ作成していません。",pickPreview.Count>0?MessageType.Info:MessageType.Warning);
        }
        internal int CommitHierarchyTargets()
        {
            var p=pickPreview;
            pickPreview=null; // An interrupted operation always needs a fresh check.
            Gate.Clean(allowAutoSave:true);
            Gate.Need(p!=null && p.Count>0 && p.input.SequenceEqual(hierarchyPicks) &&
                p.input.All(x=>x && x==PickPreview.Resolve(x)),"選択・シーンが変わりました。もう一度確認してください。");
            // Never silently retarget by a root index or an identical display name.
            var scene=SceneManager.GetActiveScene();
            Gate.Need(scene.path==p.map.path && Gate.UserSceneCount==1 &&
                p.map.Selected.All(r=>r.root && r.root.scene==scene && r.root.transform.parent==null &&
                    r.root.transform.GetSiblingIndex()==r.order),"対象が移動または置換されました。もう一度確認してください。");
            registry=Registry.Open();
            int beforeCount=registry.entries.Count;
            // The SDK's inspector initializes animation-layer arrays on selection while
            // opening/closing scenes, even when the SDK has not marked the source dirty.
            // Keep the user's selection outside of the transaction and restore it only
            // if no other editor selected anything. Never suppress a content mismatch.
            var originalSelection=Selection.objects;
            bool suspend=originalSelection.Any(o=>o && ((o is GameObject g && g.scene==scene) || (o is Component c && c.gameObject.scene==scene)));
            if(suspend)Selection.objects=Array.Empty<Object>();
            int added=0;
            try{
                if(p.map.Count>0){Migration.ExecutePicked(p.map,registry);added+=p.map.Count;}
                foreach(var g in p.groups.Where(g=>g.Count>0)){
                    FaceSolo.Execute(g,registry);added+=g.Count;
                }
            }
            catch(Exception e){
                throw new InvalidOperationException("処理を停止。先に登録済み "+added+" 体。再検査で登録済みは除外します。"+e.Message);
            }
            finally{
                if(suspend && scene.isLoaded && SceneManager.GetActiveScene()==scene && Selection.objects.Length==0 && originalSelection.All(o=>o))
                    Selection.objects=originalSelection;
                stale=true;page=0;RefreshHistory();
            }
            var created=registry.entries.Skip(beforeCount).ToList();
            hierarchyPicks.Clear();pickPage=0;filter="";favorites=false;
            if(created.Count>0)
            {
                registry.Switch(created[0].sceneGuid,false,true);
                report=null;plan=null;stale=true;
                string faceNote="";
                var switched=SceneManager.GetActiveScene();
                if(FaceDetach.CanAttachFromSource(switched,registry,out var avRoot,out var pfInst,out var srcPf,out var srcSc))
                {
                    try
                    {
                        var helper=FaceDetach.AttachIndependentFaceEmo(switched,avRoot,pfInst,srcPf,srcSc);
                        faceNote=$" FaceEmoも専用複製済み（{helper.name}）。";
                    }
                    catch(Exception ex)
                    {
                        Debug.LogWarning("[MeroTools ProjectManager] FaceEmo自動複製をスキップ: "+ex.Message);
                    }
                }
                try
                {
                    if(FacePortrait.CaptureForActiveScene(registry,out _))
                    {
                        ReleaseImages();currentSet=null;requestedPage=-1;
                    }
                }
                catch(Exception ex)
                {
                    Debug.LogWarning("[MeroTools ProjectManager] 顔写真の自動撮影をスキップ: "+ex.Message);
                }
                Notice(created.Count==1
                    ? $"{created[0].label} の専用シーンを作成して切り替えました。{faceNote}元シーンはそのまま残っています。"
                    : $"{created.Count} 体の専用シーンを作成し、{created[0].label} に切り替えました。{faceNote}一覧から他のアバターにも切り替えられます。");
            }
            else
            {
                Notice(added+" 体を個別シーンに登録しました。元シーンはそのままです。下の一覧から開けます。");
            }
            return added;
        }
        internal bool PickDrop(Rect area,EventType kind,Vector2 point,Object[] items,bool native=true)
        {
            if(!area.Contains(point) || (kind!=EventType.DragUpdated && kind!=EventType.DragPerform))return false;
            bool valid=items.Any(o=>PickPreview.Resolve(o));
            DragAndDrop.visualMode=valid?DragAndDropVisualMode.Copy:DragAndDropVisualMode.Rejected;
            if(kind==EventType.DragPerform && valid){
                var snapshot=items.ToArray();
                if(native)DragAndDrop.AcceptDrag();
                AddHierarchyTargets(snapshot);
            }
            return true;
        }
        [NonSerialized] GUIStyle dropBoxStyle;
        void HierarchySplitUI()
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                P("選んだアバターだけを個別シーンに");
                Small("別のアバターや、そのFaceEmoは検査対象外です。元シーンは残ります。");
                using(new EditorGUI.DisabledScope(Gate.Avatar==null))
                    Button("Hierarchy の選択を追加",AddCurrentHierarchy,true);
                var box=GUILayoutUtility.GetRect(1,10000,42,42,GUILayout.ExpandWidth(true));
                if(Event.current.type==EventType.Repaint)
                {
                    Rounded(box,new Color(1f,.39f,.65f,.42f));
                    Rounded(new Rect(box.x+1,box.y+1,Mathf.Max(0,box.width-2),Mathf.Max(0,box.height-2)),new Color(.12f,.105f,.145f));
                    if(dropBoxStyle==null)
                        dropBoxStyle=new GUIStyle(caption){alignment=TextAnchor.MiddleCenter};
                    GUI.Label(box,"ここにHierarchyからアバターをドロップ（子もOK）",dropBoxStyle);
                }
                if(GUI.enabled && (Event.current.type==EventType.DragUpdated || Event.current.type==EventType.DragPerform))
                    if(PickDrop(box,Event.current.type,Event.current.mousePosition,DragAndDrop.objectReferences))Event.current.Use();
                if(hierarchyPicks.Count==0){Small("元は残し、選んだ分だけ新しいシーンにします。");return;}
                pickList=EditorGUILayout.Foldout(pickList,"候補 "+hierarchyPicks.Count+" 体",true);
                if(pickList){
                    int pages=Math.Max(1,(hierarchyPicks.Count+PageSize-1)/PageSize);
                    pickPage=Mathf.Clamp(pickPage,0,pages-1);
                    foreach(var go in hierarchyPicks.Skip(pickPage*PageSize).Take(PageSize).ToArray()){
                        using(new EditorGUILayout.HorizontalScope()){
                            Small(go?go.name:"（削除・再読込済み）");
                            if(GUILayout.Button("外す",GUILayout.Width(50))){hierarchyPicks.Remove(go);pickPreview=null;}
                        }
                    }
                    if(pages>1)using(new EditorGUILayout.HorizontalScope()){
                        if(GUILayout.Button("前へ"))pickPage=Math.Max(0,pickPage-1);
                        Small((pickPage+1)+"/"+pages);
                        if(GUILayout.Button("次へ"))pickPage=Math.Min(pages-1,pickPage+1);
                    }
                }
                Button("候補をクリア",()=>{hierarchyPicks.Clear();pickPreview=null;});
                Button("選んだアバターでシーンを作成",()=>{
                    CheckHierarchyTargets();
                    var p=pickPreview;
                    if(p==null || p.Count==0)
                    {
                        Notice("作成できる候補がありません。下の保留理由を確認してください。",MessageType.Warning);
                        return;
                    }
                    if(Confirm("選んだアバターでシーンを作成",p.map.path+"\n作成 "+p.Count+" 体 ／ うち共有FaceEmo "+p.Shared+" 体"+
                        (p.Count<p.input.Length?"\n保留 "+(p.input.Length-p.Count)+" 体は作成しません。":"")+
                        (p.Shared>0?"\n共有FaceEmoのPrefab・FX・メニューだけを本人用にコピーします。":"")+
                        "\n作成後、そのまま新しい専用シーンへ切り替えます（元シーンは変更しません）。","新規作成して切替"))
                        CommitHierarchyTargets();
                },true);
                Button("候補だけを確認（作成しない）",CheckHierarchyTargets);
                if(pickPreview!=null)
                    foreach(var line in pickPreview.notes)Small(line);
            }
        }
    }
}