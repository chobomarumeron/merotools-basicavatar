using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] List<ShaderCandidate> shaders;
        [NonSerialized] ShaderHistory shaderHistory;
        [NonSerialized] bool combined,showAll;
        [NonSerialized] int shaderPage;

        void ShaderPanel()
        {
            H("シェーダー事前準備");
            P("シェーダーの一部を先に準備します。");
            Small("待つタイミングを移します。全体の短縮は保証しません。");
            combined=EditorGUILayout.ToggleLeft("追加の基本系列も探す（時間がかかります）",combined);
            Button("候補を検索",()=>{
                shaders=Warmup.Find(combined);shaderPage=0;
                Notice(shaders.Count==0?"対象がありません。別のシーンを開くか、追加の基本系列を選んでください。":$"{shaders.Count} 件の候補を表示しました。");
            },true);
            if(shaders!=null && shaders.Count>0)
            {
                int total=shaders.Count(s=>s.selected);
                P($"チェック済み {total} 件 / 上限 32 件");
                Small("lilToon・ClothGrabの基本系列を推奨。全バリアントは対象外です。");
                Button("すべての選択を解除",()=>shaders.ForEach(s=>s.selected=false));
                foreach(var s in shaders.Skip(shaderPage*PageSize).Take(PageSize))
                {
                    s.selected=EditorGUILayout.ToggleLeft(new GUIContent(s.name,s.path),s.selected);
                    Small(s.reason+"　"+s.path);
                }
                int last=(shaders.Count-1)/PageSize;
                if(last>0)
                {
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        using(new EditorGUI.DisabledScope(shaderPage==0))Button("前へ",()=>shaderPage--);
                        GUILayout.Label((shaderPage+1)+" / "+(last+1),GUILayout.Width(55));
                        using(new EditorGUI.DisabledScope(shaderPage==last))Button("次へ",()=>shaderPage++);
                    }
                }
                using(new EditorGUI.DisabledScope(total<1 || total>32))
                    Button("選んだ対象を事前準備…",()=>{
                        if(!Confirm("事前コンパイル",total+" 件をWindows PC向けに準備します。\n\n数分以上かかることがあります。"+
                            "1組（最大3件）の処理中は中止できません。旧ツールやSDKのビルドとは同時に使わないでください。","準備を開始"))return;
                        try { var run=Warmup.Build(shaders);Notice(run.Summary);ShowNotification(new GUIContent(run.state)); }
                        finally{shaderHistory=ShaderHistory.Read();}
                    },true);
            }
            H("実行履歴");
            Button("履歴を読み込む",()=>shaderHistory=ShaderHistory.Read());
            if(shaderHistory==null)return;
            if(shaderHistory.runs.Count==0)Small("履歴はまだありません。");
            showAll=EditorGUILayout.ToggleLeft("シェーダー別のログ内訳",showAll);
            foreach(var row in shaderHistory.runs)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    Small(row.utc+"　Unity "+row.unity);P(row.Summary);
                    if(showAll)
                        foreach(var s in row.rows)
                            Small($"{s.name}　{s.seconds:F2} 秒　ローカル {s.local} / リモート {s.remote} / 新規 {s.compiled}　再利用 {s.Rate}");
                }
            }
        }
    }
}
