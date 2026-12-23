using System;
using System.Diagnostics;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    // Opt in only. No continuous hierarchy/asset scans. Session state contains
    // numeric samples, never project paths, avatar IDs or log text.
    internal static class IntervalMeter
    {
        const string Key="MeroTools.ProjectManager.Recorder.1";
        const double Limit=600;
        [Serializable] sealed class Sample
        {
            public double start,cpu,playStart=-1,playMs=-1,compileMs=-1,reloadStart=-1,reloadMs=-1;
            public int repaints;
            public long memory=-1,allocated=-1;
        }
        static Sample active;
        static double compile=-1;
        static object context;
        internal static bool Running=>active!=null;
        internal static string Last {get;private set;}="";
        static double Now=>EditorApplication.timeSinceStartup;

        [InitializeOnLoadMethod]
        static void Resume()
        {
            string s=SessionState.GetString(Key,"");
            if(string.IsNullOrEmpty(s))return;
            SessionState.EraseString(Key);
            try{active=JsonUtility.FromJson<Sample>(s);}
            catch(Exception){active=null;}
            if(active==null)return;
            if(active.start<0 || active.start>Now || Now-active.start>Limit+60){active=null;return;}
            if(active.reloadStart>=0)active.reloadMs=1000*(Now-active.reloadStart);
            Bind();
        }

        static void BeforeReload()
        {
            if(!Running)return;
            active.reloadStart=Now;
            SessionState.SetString(Key,JsonUtility.ToJson(active));
            Unbind();
        }
        static void Bind()
        {
            CompilationPipeline.compilationStarted+=OnCompile;
            CompilationPipeline.compilationFinished+=Compiled;
            EditorApplication.playModeStateChanged+=OnPlay;
            AssemblyReloadEvents.beforeAssemblyReload+=BeforeReload;
            SceneView.duringSceneGui+=OnView;
            EditorApplication.update+=Expire;
            EditorApplication.quitting+=Unbind;
        }
        static void Unbind()
        {
            CompilationPipeline.compilationStarted-=OnCompile;
            CompilationPipeline.compilationFinished-=Compiled;
            EditorApplication.playModeStateChanged-=OnPlay;
            AssemblyReloadEvents.beforeAssemblyReload-=BeforeReload;
            SceneView.duringSceneGui-=OnView;
            EditorApplication.update-=Expire;
            EditorApplication.quitting-=Unbind;
            compile=-1;context=null;active=null;
        }

        internal static void Start()
        {
            Gate.EditorReady();
            if(Running)return;
            using(var p=Process.GetCurrentProcess())
                active=new Sample {cpu=p.TotalProcessorTime.TotalSeconds,memory=Report.Physical(p),allocated=Report.Allocated(),start=Now};
            Bind();
        }
        static void Expire(){if(Running && Now-active.start>=Limit)Stop();}
        static void OnView(SceneView view){if(Running && Event.current?.type==EventType.Repaint)active.repaints++;}
        static void OnCompile(object c){compile=Now;context=c;}
        static void Compiled(object c)
        {
            if(Running && compile>=0 && ReferenceEquals(c,context))active.compileMs=1000*(Now-compile);
            compile=-1;context=null;
        }
        static void OnPlay(PlayModeStateChange state)
        {
            if(!Running)return;
            if(state==PlayModeStateChange.ExitingEditMode)active.playStart=Now;
            else if(state==PlayModeStateChange.EnteredPlayMode && active.playStart>=0)
            {active.playMs=1000*(Now-active.playStart);active.playStart=-1;}
            else if(state==PlayModeStateChange.EnteredEditMode)active.playStart=-1;
        }
        static string Ms(double ms)=>ms<0?"未取得":ms.ToString("N1")+" ms";
        internal static void Stop()
        {
            if(!Running)return;
            var s=active;Unbind();SessionState.EraseString(Key);
            try
            {
                using(var p=Process.GetCurrentProcess())
                {
                    double elapsed=Now-s.start,delta=p.TotalProcessorTime.TotalSeconds-s.cpu;
                    string load=elapsed>=1 && delta>=0 ?
                        (100.0*delta/(elapsed*Math.Max(1,Environment.ProcessorCount))).ToString("F1")+"%" : "未取得（1秒以上必要）";
                    Last=$"計測 {elapsed:F1} 秒　Editor平均CPU {load}\n"+
                        $"物理メモリ {Store.Bytes(s.memory)} → {Store.Bytes(Report.Physical(p))}\n"+
                        $"Unity内の割当量 {Store.Bytes(s.allocated)} → {Store.Bytes(Report.Allocated())}\n"+
                        $"Sceneビュー再描画 {s.repaints:N0} 回　Play移行 {Ms(s.playMs)}\n"+
                        $"コンパイル {Ms(s.compileMs)}　再読込通知間 {Ms(s.reloadMs)}";
                }
            }
            catch(Exception){Last="計測を終了しました。プロセス情報は取得できません。";}
        }
    }

    public sealed partial class ProjectManagerWindow
    {
        void MeterPanel()
        {
            H("区間を計測");
            Small("比較する操作の前に開始し、終わったら停止。アイドル時は何もせずに10秒ほど待ちます。");
            Button(IntervalMeter.Running?"停止して結果を見る":"計測を開始",()=>{
                if(IntervalMeter.Running)IntervalMeter.Stop();else IntervalMeter.Start();
            });
            if(IntervalMeter.Running)Small("計測中。ウィンドウを閉じても最長10分で終了します。");
            if(!string.IsNullOrEmpty(IntervalMeter.Last))P(IntervalMeter.Last);
            Small("このEditorプロセスのみ。CPUは論理コア数で正規化。再描画回数はGPU時間ではありません。移行・再コンパイルは最後の通知区間です。");
        }
    }
}