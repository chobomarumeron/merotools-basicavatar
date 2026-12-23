using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal static class LightMode
    {
        sealed class View
        {
            public SceneView window;
            public bool gizmos,refresh;
        }

        static readonly List<View> views=new List<View>();
        internal static readonly PropertyInfo Depth=Gate.Find("nadena.dev.ndmf.preview.NDMFPreview")?
            .GetProperty("DisablePreviewDepth",BindingFlags.Public|BindingFlags.Static);
        internal static bool Supported=>Depth?.PropertyType==typeof(int) && Depth.GetGetMethod()!=null && Depth.GetSetMethod()!=null;
        internal static bool Active {get;private set;}
        internal static string Result {get;private set;}="変更していません。";
        static bool acquired;
        static int Current => (int)Depth.GetValue(null);

        internal static void Start()
        {
            Gate.EditorReady();
            if(Active)return;
            string ndmf="NDMFプレビュー制御なし";
            var count=0;
            Active=true;
            try
            {
                EditorApplication.playModeStateChanged+=OnPlay;
                AssemblyReloadEvents.beforeAssemblyReload+=Stop;
                EditorApplication.quitting+=Stop;
                if(Supported)
                {
                    int start=Current;
                    Gate.Need(start>=0,"NDMFの一時停止数が不正です。セッションを確認してください。");
                    if(start==0)
                    {
                        acquired=true;
                        Depth.SetValue(null,1);
                        Gate.Need(Current>0,"NDMFプレビューを停止できません。");
                        ndmf="NDMFのプレビュー処理を一時停止";
                    }
                    else ndmf="NDMFは既に一時停止中（変更なし）";
                }
                foreach(SceneView sv in SceneView.sceneViews)
                {
                    if(!sv)continue;
                    var before=new View{window=sv,gizmos=sv.drawGizmos,refresh=sv.sceneViewState.alwaysRefresh};
                    if(!before.gizmos && !before.refresh)continue;
                    views.Add(before);
                    if(before.gizmos)sv.drawGizmos=false;
                    if(before.refresh)sv.sceneViewState.alwaysRefresh=false;
                    sv.Repaint();count++;
                }
                if(!acquired && count==0)
                {
                    Stop();
                    Result=ndmf+"。変更可能な項目がないためOFFです。";return;
                }
                Result=ndmf+"。Sceneビュー "+count+" 枚の表示を軽量化。";
            }
            catch { Stop();throw; }
        }

        internal static void OnPlay(PlayModeStateChange state)
        {
            if(state==PlayModeStateChange.ExitingEditMode || state==PlayModeStateChange.EnteredPlayMode)Stop();
        }

        internal static void Stop()
        {
            if(!Active)return;
            EditorApplication.playModeStateChanged-=OnPlay;
            AssemblyReloadEvents.beforeAssemblyReload-=Stop;
            EditorApplication.quitting-=Stop;
            Active=false;
            var warnings=new List<string>();
            if(acquired)
            {
                acquired=false;
                try
                {
                    int value=Current;
                    if(value>0)Depth.SetValue(null,value-1);
                    else warnings.Add("NDMFの停止数が外部でリセットされたため変更していません。");
                }
                catch(Exception){warnings.Add("NDMFの停止数を戻せませんでした。再コンパイルまたは再起動後に確認してください。");}
            }
            foreach(var v in views)
            {
                if(!v.window)continue;
                try
                {
                    if(v.gizmos && !v.window.drawGizmos)v.window.drawGizmos=true;
                    if(v.refresh && !v.window.sceneViewState.alwaysRefresh)v.window.sceneViewState.alwaysRefresh=true;
                    v.window.Repaint();
                }
                catch(Exception){warnings.Add("SceneビューのGizmos・常時更新設定を確認してください。");}
            }
            views.Clear();
            Result=warnings.Count==0?"このツールで変えた表示設定を戻しました。":string.Join("\n",warnings);
            if(warnings.Count>0)Debug.LogWarning("[MeroTools Project Manager] "+Result);
        }
    }

    public sealed partial class ProjectManagerWindow
    {
        internal void ToggleLight()
        {
            if(LightMode.Active)LightMode.Stop();else LightMode.Start();
            Notice(LightMode.Result);
        }
        void LightButton()
        {
            Button(LightMode.Active?"軽量モードを解除":"軽量モードにする",ToggleLight,true);
        }
        void LightPanel()
        {
            H(LightMode.Active?"軽量モード　ON":"軽量モード　OFF");
            P("Sceneビューの常時更新とGizmosを一時停止。素材は変えません。");
            P(LightMode.Supported?"NDMFのプレビューも止まります。見た目の確認前に解除してください。":
                "対応するNDMFは見つかりません。Sceneビューの表示だけを対象にします。");
            LightButton();
            P(LightMode.Result);
            Small("閉じる・再生・再コンパイルで自動解除。元からOFFの項目と新規ビューは対象外です。");
        }
    }
}
