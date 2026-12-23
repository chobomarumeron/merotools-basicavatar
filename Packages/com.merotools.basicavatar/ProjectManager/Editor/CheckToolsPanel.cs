using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        [NonSerialized] PreUploadCheck.PlayRuntimeStats playStatsCache;
        [NonSerialized] GameObject playStatsAvatar;
        [NonSerialized] bool showPlayStatsDetails;

        const string SkipTexBudgetInPlayKey="MeroTools.PM.SkipTexBudgetInPlay";

        // ==================== 4. チェックツールタブ（照明・Bloom・試着/EX/動き） ====================
        void CheckToolsPanel()
        {
            PlayModeMotionUI();
            if(EditorApplication.isPlaying)
            {
                Space();
                PlayRuntimeStatsCard();
            }
            else
            {
                playStatsCache=null;
                playStatsAvatar=null;
            }
            Space();
            LightingPreviewBar();
            Space();
            PostProcessPreviewBar();
        }

        void PlayRuntimeStatsCard()
        {
            var av=PlayModeMotionCheck.GetControlledAvatar();
            if(!av)return;
            PlayModeMotionCheck.MarkPlayAvatarReady();
            if(playStatsCache==null || playStatsAvatar!=av)
            {
                playStatsAvatar=av;
                playStatsCache=PreUploadCheck.MeasurePlayRuntime(av);
            }
            var s=playStatsCache;
            Color rankCol=s.overallRank=="Excellent"||s.overallRank=="Good"?Emerald
                :s.overallRank=="Medium"||s.overallRank=="Poor"?Amber:Danger;

            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader($"VRC性能・容量（{s.overallRank}）",rankCol);
                string timing=PlayModeMotionCheck.GetPlayStartupBreakdown();
                if(!string.IsNullOrEmpty(timing))Small(timing);
                Small(s.fromVrcSdk?"Play時の実ビルド結果（VRChat SDK基準）":"Play時の実ビルド結果（推定）");
                if(s.texSkipWasOn)
                    Small("※「Play中の圧縮スキップ」ONのため、テクスチャ容量は圧縮前の数値です。");
                Space();
                P($"テクスチャ容量 (VRAM)：{s.textureMemoryMb:0.0} MB");
                Small($"ダウンロード容量目安：約 {s.downloadEstimateMb:0.0} MB ／ 非圧縮目安：約 {s.uncompressedMb:0.0} MB");
                Small($"ポリゴン数：{s.polyCount:N0}　マテリアル枠：{s.materialCount}　ボーン：{s.boneCount}");
                Small($"PhysBone：{s.pbComponents} 個（影響ボーン {s.pbAffectedTransforms} 本 / コライダー {s.pbColliders}）　Contact：{s.contacts}");

                showPlayStatsDetails=EditorGUILayout.Foldout(showPlayStatsDetails,"詳細内訳（メッシュ・ライト等）",true);
                if(showPlayStatsDetails)
                {
                    Small($"Skinned Mesh：{s.skinnedMeshCount}　Mesh：{s.meshCount}");
                    Small($"Light：{s.lights}　Particle：{s.particles}　AudioSource：{s.audioSources}");
                }
                ColorSmallButton("↺ 容量・性能を再計測",()=>{
                    playStatsCache=PreUploadCheck.MeasurePlayRuntime(av);
                    Notice($"Play実測を更新しました（{playStatsCache.overallRank} / VRAM {playStatsCache.textureMemoryMb:0.0} MB）。");
                },Cyan,false);
            }
        }

        void PlayModeMotionUI()
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("試着・EXメニュー・動きチェック（Playモード）",Emerald);
                if(!EditorApplication.isPlaying)
                {
                    exMenuStack.Clear();activePuppet=null;
                    Small("Playモードに入り、VRChatと同じ円形EXメニュー・左右ハンドジェスチャー・動き・実容量を確認できます。");
                    ColorButton("▶ 試着チェック開始（Play）",()=>PlayModeMotionCheck.StartPlayModeWithGestureManager(),Emerald,true);

                    Space();
                    Small("Play起動の高速化オプション（任意）");
                    bool curSkip=EditorPrefs.GetBool(SkipTexBudgetInPlayKey,false);
                    bool nextSkip=NeonToggle("Play中のテクスチャ圧縮をスキップ",curSkip,Cyan);
                    if(nextSkip!=curSkip)
                    {
                        EditorPrefs.SetBool(SkipTexBudgetInPlayKey,nextSkip);
                        Notice(nextSkip?"Play中のテクスチャ圧縮スキップをONにしました（アップロード時は圧縮されます）。":"Play中のテクスチャ圧縮スキップをOFFにしました。");
                    }
                    bool curFast=EditorSettings.enterPlayModeOptionsEnabled &&
                                 (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload)!=0;
                    bool nextFast=NeonToggle("高速Play（Domain Reloadスキップ）",curFast,Amber);
                    if(nextFast!=curFast)
                    {
                        if(nextFast)
                        {
                            EditorSettings.enterPlayModeOptionsEnabled=true;
                            EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.DisableDomainReload;
                            Notice("高速PlayをONにしました（Scene Reloadは維持。挙動が変な場合はOFFにしてください）。");
                        }
                        else
                        {
                            EditorSettings.enterPlayModeOptionsEnabled=false;
                            EditorSettings.enterPlayModeOptions=EnterPlayModeOptions.None;
                            Notice("高速PlayをOFF（Unity標準）へ戻しました。");
                        }
                    }
                    return;
                }

                bool ready=PlayModeMotionCheck.HasActiveGestureManagerModule();
                if(!ready)
                {
                    Small("GestureManager がアバターを読み込むのを待っています…");
                    ColorSmallButton("終了（Play解除）",()=>PlayModeMotionCheck.StopPlayMode(),Danger,false);
                    return;
                }

                using(new EditorGUILayout.HorizontalScope())
                {
                    if(TileColored("EXメニュー",CompactHeight,nav,Pink,false,playCheckTab==0))playCheckTab=0;
                    if(TileColored("動き・AFK",CompactHeight,nav,Emerald,false,playCheckTab==1))playCheckTab=1;
                    if(TileColored("手・表情",CompactHeight,nav,Cyan,false,playCheckTab==2))playCheckTab=2;
                }
                Space();

                if(playCheckTab==0) DrawCircularExMenuUI();
                else if(playCheckTab==1) PlayLocomotionUI();
                else PlayHandGestureUI();

                Space();
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton(PlayModeMotionCheck.Turntable?"回転を止める":"360°回転",()=>{
                        PlayModeMotionCheck.Turntable=!PlayModeMotionCheck.Turntable;
                    },Cyan,PlayModeMotionCheck.Turntable);
                    ColorSmallButton("正面に戻す",()=>{
                        PlayModeMotionCheck.ResetTurntableFront();
                        Notice("アバターを正面へ戻しました。");
                    },Amber,false);
                    ColorSmallButton("終了（Play解除）",()=>PlayModeMotionCheck.StopPlayMode(),Danger,false);
                }
                using(new EditorGUILayout.HorizontalScope())
                {
                    float ts=EditorGUILayout.Slider("回転速度",PlayModeMotionCheck.TurnSpeed,5f,180f);
                    if(Mathf.Abs(ts-PlayModeMotionCheck.TurnSpeed)>0.1f)PlayModeMotionCheck.TurnSpeed=ts;
                    if(GUILayout.Button("標準",GUILayout.Width(42)))PlayModeMotionCheck.TurnSpeed=35f;
                }
            }
        }

        void DrawCircularExMenuUI()
        {
            var rootMenu=PlayModeMotionCheck.GetRootExpressionsMenu();
            if(!rootMenu){ Small("EXメニューが見つかりません。"); return; }
            if(exMenuStack.Count==0 || !exMenuStack[0].menu)
            {
                exMenuStack.Clear();
                exMenuStack.Add(("トップ",rootMenu));
                activePuppet=null;
            }
            var cur=exMenuStack[exMenuStack.Count-1];
            using(new EditorGUILayout.HorizontalScope())
            {
                Small(string.Join(" ＞ ",exMenuStack.Select(x=>x.title)));
                if(exMenuStack.Count>1 && GUILayout.Button("← 戻る",GUILayout.Width(60)))
                {
                    exMenuStack.RemoveAt(exMenuStack.Count-1);
                    activePuppet=null;
                    return;
                }
            }

            var controls=PlayModeMotionCheck.ReadControls(cur.menu);
            int count=controls.Count;
            if(count==0){ Small("項目がありません。"); return; }

            var wheelRect=GUILayoutUtility.GetRect(240,260,GUILayout.ExpandWidth(true),GUILayout.Height(260));
            Vector2 center=wheelRect.center;
            float outerR=Mathf.Min(wheelRect.width,wheelRect.height)*0.47f;
            float innerR=outerR*0.33f;
            var ev=Event.current;
            Vector2 rel=ev.mousePosition-center;
            float dist=rel.magnitude;
            int hovered=-1;
            bool centerHovered=dist<=innerR;
            float stepDeg=360f/count;

            if(dist>innerR && dist<=outerR)
            {
                float ang=Mathf.Atan2(rel.y,rel.x)*Mathf.Rad2Deg;
                float fromTop=(ang+90f+stepDeg*0.5f+360f)%360f;
                hovered=Mathf.Clamp((int)(fromTop/stepDeg),0,count-1);
            }

            if(ev.type==EventType.Repaint)
            {
                Handles.BeginGUI();
                for(int i=0;i<count;i++)
                {
                    var item=controls[i];
                    bool isOn=(item.typeName=="Toggle" || item.typeName=="Button") &&
                        !string.IsNullOrEmpty(item.paramName) &&
                        Mathf.Abs(PlayModeMotionCheck.GetParamFloat(item.paramName)-item.value)<0.01f;
                    bool isActivePuppet=activePuppet!=null && activePuppet.name==item.name;

                    float startDeg=-90f-stepDeg*0.5f+i*stepDeg;
                    Vector3 fromDir=new Vector3(Mathf.Cos(startDeg*Mathf.Deg2Rad),Mathf.Sin(startDeg*Mathf.Deg2Rad),0f);
                    Color sliceCol=isOn || isActivePuppet
                        ? new Color(.55f,.18f,.36f,0.95f)
                        : hovered==i ? new Color(.30f,.26f,.36f,0.95f) : new Color(.14f,.12f,.17f,0.95f);

                    Handles.color=sliceCol;
                    Handles.DrawSolidArc(center,Vector3.forward,fromDir,stepDeg-1.2f,outerR);
                    Handles.color=isOn?Pink:new Color(.35f,.30f,.42f,0.8f);
                    Handles.DrawWireArc(center,Vector3.forward,fromDir,stepDeg-1.2f,outerR);
                }
                Handles.color=centerHovered && exMenuStack.Count>1?new Color(.38f,.18f,.30f,1f):Charcoal;
                Handles.DrawSolidDisc(center,Vector3.forward,innerR);
                Handles.color=Pink;
                Handles.DrawWireDisc(center,Vector3.forward,innerR);
                Handles.EndGUI();

                if(exWheelLabel==null)
                {
                    exWheelLabel=new GUIStyle(tiny){alignment=TextAnchor.MiddleCenter,wordWrap=true,fontSize=10};
                    exWheelLabel.normal.textColor=Color.white;
                }

                for(int i=0;i<count;i++)
                {
                    var item=controls[i];
                    float midRad=(-90f+i*stepDeg)*Mathf.Deg2Rad;
                    float labelR=Mathf.Lerp(innerR,outerR,0.56f);
                    Vector2 p=center+new Vector2(Mathf.Cos(midRad),Mathf.Sin(midRad))*labelR;

                    if(item.icon)
                    {
                        GUI.DrawTexture(new Rect(p.x-13,p.y-20,26,26),item.icon,ScaleMode.ScaleToFit);
                        GUI.Label(new Rect(p.x-34,p.y+6,68,20),item.name,exWheelLabel);
                    }
                    else
                    {
                        string prefix=item.typeName=="SubMenu"?"▸ ":"";
                        GUI.Label(new Rect(p.x-34,p.y-14,68,28),prefix+item.name,exWheelLabel);
                    }
                }
                string centerText=exMenuStack.Count>1?"← 戻る":cur.title;
                GUI.Label(new Rect(center.x-innerR,center.y-14,innerR*2,28),centerText,exWheelLabel);
            }
            else if(ev.type==EventType.MouseDown && ev.button==0)
            {
                if(centerHovered && exMenuStack.Count>1)
                {
                    exMenuStack.RemoveAt(exMenuStack.Count-1);
                    activePuppet=null;
                    ev.Use();Repaint();
                }
                else if(hovered>=0 && hovered<count)
                {
                    var item=controls[hovered];
                    if(item.typeName=="SubMenu" && item.subMenu)
                    {
                        if(!string.IsNullOrEmpty(item.paramName))
                            PlayModeMotionCheck.SetParamFloat(item.paramName,item.value);
                        exMenuStack.Add((item.name,item.subMenu));
                        activePuppet=null;
                    }
                    else if(item.typeName=="Toggle" || item.typeName=="Button")
                    {
                        if(!string.IsNullOrEmpty(item.paramName))
                        {
                            float curVal=PlayModeMotionCheck.GetParamFloat(item.paramName);
                            bool isOn=Mathf.Abs(curVal-item.value)<0.01f;
                            PlayModeMotionCheck.SetParamFloat(item.paramName,isOn?0f:item.value);
                        }
                        activePuppet=null;
                    }
                    else if(item.typeName=="RadialPuppet" || item.typeName=="TwoAxisPuppet" || item.typeName=="FourAxisPuppet")
                    {
                        activePuppet=item;
                    }
                    ev.Use();Repaint();
                }
            }

            if(activePuppet!=null)
            {
                Space();
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P("パペット調整："+activePuppet.name);
                    if(activePuppet.typeName=="RadialPuppet")
                    {
                        string sp=(activePuppet.subParams!=null && activePuppet.subParams.Length>0)?activePuppet.subParams[0]:activePuppet.paramName;
                        float curVal=PlayModeMotionCheck.GetParamFloat(sp);
                        float next=EditorGUILayout.Slider("強さ",curVal,0f,1f);
                        if(Mathf.Abs(next-curVal)>0.001f)PlayModeMotionCheck.SetParamFloat(sp,next);
                    }
                    else if(activePuppet.subParams!=null && activePuppet.subParams.Length>=2)
                    {
                        float x=PlayModeMotionCheck.GetParamFloat(activePuppet.subParams[0]);
                        float y=PlayModeMotionCheck.GetParamFloat(activePuppet.subParams[1]);
                        float nx=EditorGUILayout.Slider("X",x,-1f,1f);
                        float ny=EditorGUILayout.Slider("Y",y,-1f,1f);
                        if(Mathf.Abs(nx-x)>0.001f)PlayModeMotionCheck.SetParamFloat(activePuppet.subParams[0],nx);
                        if(Mathf.Abs(ny-y)>0.001f)PlayModeMotionCheck.SetParamFloat(activePuppet.subParams[1],ny);
                    }
                }
            }
        }

        void PlayLocomotionUI()
        {
            Small("歩き・走り・しゃがみ歩き・ジャンプ着地は押している間ずっと繰り返します。");
            using(new EditorGUILayout.HorizontalScope())
            {
                SmallButton("アイドル",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Idle)),PlayModeMotionCheck.Current==TestMotionPreset.Idle);
                SmallButton("歩き続ける",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Walk)),PlayModeMotionCheck.Current==TestMotionPreset.Walk);
                SmallButton("走り続ける",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Run)),PlayModeMotionCheck.Current==TestMotionPreset.Run);
            }
            using(new EditorGUILayout.HorizontalScope())
            {
                SmallButton("しゃがみ",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Crouch)),PlayModeMotionCheck.Current==TestMotionPreset.Crouch);
                SmallButton("しゃがみ歩き",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.CrouchWalk)),PlayModeMotionCheck.Current==TestMotionPreset.CrouchWalk);
                SmallButton("伏せ",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Prone)),PlayModeMotionCheck.Current==TestMotionPreset.Prone);
            }
            using(new EditorGUILayout.HorizontalScope())
            {
                SmallButton("座り",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Sit)),PlayModeMotionCheck.Current==TestMotionPreset.Sit);
                SmallButton("ジャンプ着地",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.JumpLoop)),PlayModeMotionCheck.Current==TestMotionPreset.JumpLoop);
                SmallButton("スクワット",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.SquatLoop)),PlayModeMotionCheck.Current==TestMotionPreset.SquatLoop);
            }
            using(new EditorGUILayout.HorizontalScope())
            {
                SmallButton("体ひねり体操",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.TwistLoop)),PlayModeMotionCheck.Current==TestMotionPreset.TwistLoop);
                SmallButton("AFK",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.Afk)),PlayModeMotionCheck.Current==TestMotionPreset.Afk);
                SmallButton("Tポーズ",()=>Notice(PlayModeMotionCheck.ApplyPreset(TestMotionPreset.TPose)),PlayModeMotionCheck.Current==TestMotionPreset.TPose);
            }
            Space();
            using(new EditorGUILayout.HorizontalScope())
            {
                float spd=EditorGUILayout.Slider("動きスピード",PlayModeMotionCheck.MotionSpeed,0.2f,2.5f);
                if(Mathf.Abs(spd-PlayModeMotionCheck.MotionSpeed)>0.001f)PlayModeMotionCheck.MotionSpeed=spd;
                if(GUILayout.Button("1.0x",GUILayout.Width(42)))PlayModeMotionCheck.MotionSpeed=1.0f;
            }
            if(!string.IsNullOrEmpty(PlayModeMotionCheck.LastClipSource))
                Small("使用中: "+PlayModeMotionCheck.LastClipSource);
            showLocomotionClipFoldout=EditorGUILayout.Foldout(showLocomotionClipFoldout,"歩行・走りクリップ差し替え（任意）",true);
            if(showLocomotionClipFoldout)
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    Small("未指定のときは「アバター設定 → プロジェクト内（Walk等） → 標準ループ」の順で自動使用します。");
                    DrawOverrideClipField("歩き",TestMotionPreset.Walk);
                    DrawOverrideClipField("走り",TestMotionPreset.Run);
                    DrawOverrideClipField("しゃがみ歩き",TestMotionPreset.CrouchWalk);
                }
            }
        }

        void DrawOverrideClipField(string label,TestMotionPreset preset)
        {
            var cur=PlayModeMotionCheck.GetOverrideClip(preset);
            var next=(AnimationClip)EditorGUILayout.ObjectField(label,cur,typeof(AnimationClip),false);
            if(next!=cur)
            {
                PlayModeMotionCheck.SetOverrideClip(preset,next);
                if(PlayModeMotionCheck.Current==preset)
                    Notice(PlayModeMotionCheck.ApplyPreset(preset));
            }
        }

        void PlayHandGestureUI()
        {
            int curL=Mathf.RoundToInt(PlayModeMotionCheck.GetParamFloat("GestureLeft"));
            int curR=Mathf.RoundToInt(PlayModeMotionCheck.GetParamFloat("GestureRight"));
            Small("左手（表情・ジェスチャー）");
            for(int row=0;row<2;row++)
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    for(int col=0;col<4;col++)
                    {
                        int idx=row*4+col;
                        SmallButton(PlayModeMotionCheck.GestureLabels[idx],()=>{
                            PlayModeMotionCheck.SetParamFloat("GestureLeft",idx);
                            PlayModeMotionCheck.SetParamFloat("GestureLeftWeight",idx==0?0f:1f);
                        },curL==idx);
                    }
                }
            }
            Space();
            Small("右手（表情・ジェスチャー）");
            for(int row=0;row<2;row++)
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    for(int col=0;col<4;col++)
                    {
                        int idx=row*4+col;
                        SmallButton(PlayModeMotionCheck.GestureLabels[idx],()=>{
                            PlayModeMotionCheck.SetParamFloat("GestureRight",idx);
                            PlayModeMotionCheck.SetParamFloat("GestureRightWeight",idx==0?0f:1f);
                        },curR==idx);
                    }
                }
            }
        }

        void LightingPreviewBar()
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("ワールド照明プレビュー",Amber);
                Small("暗いワールドや逆光・前髪の落ち影での見え方を確認できます。");
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("標準(昼)",()=>Notice(LightingPreview.Apply(WorldLightPreset.Daylight)),Amber,LightingPreview.Current==WorldLightPreset.Daylight);
                    ColorSmallButton("暗いワールド",()=>Notice(LightingPreview.Apply(WorldLightPreset.DarkWorld)),Cyan,LightingPreview.Current==WorldLightPreset.DarkWorld);
                    ColorSmallButton("ネオン(夜)",()=>Notice(LightingPreview.Apply(WorldLightPreset.NeonNight)),Pink,LightingPreview.Current==WorldLightPreset.NeonNight);
                    ColorSmallButton("逆光",()=>Notice(LightingPreview.Apply(WorldLightPreset.Backlight)),Amber,LightingPreview.Current==WorldLightPreset.Backlight);
                }
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton(LightingPreview.RealTimeShadows?"落ち影（前髪・目元）: ON":"落ち影（前髪・目元）: OFF",
                        ()=>Notice(LightingPreview.SetRealTimeShadows(!LightingPreview.RealTimeShadows)),Purple,LightingPreview.RealTimeShadows);
                }
                if(LightingPreview.IsModified)
                    ColorSmallButton("元の照明に戻す",()=>Notice(LightingPreview.Restore()),Amber,true);
            }
        }

        void PostProcessPreviewBar()
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("Bloom確認（白飛び・発光チェック）",Purple);
                Small("白飛び・発光しすぎをワールドへ行く前に確認できます。");
                if(!PostProcessPreview.IsInstalled())
                {
                    Small("⚠ Post Processing (com.unity.postprocessing) 未導入のため利用できません。");
                    return;
                }
                using(new EditorGUILayout.HorizontalScope())
                {
                    ColorSmallButton("OFF",()=>Notice(PostProcessPreview.ApplyPreset(PostProcessPreset.Off)),Amber,PostProcessPreview.Current==PostProcessPreset.Off);
                    ColorSmallButton("標準Bloom",()=>Notice(PostProcessPreview.ApplyPreset(PostProcessPreset.StandardBloom)),Purple,PostProcessPreview.Current==PostProcessPreset.StandardBloom);
                    ColorSmallButton("強Bloom",()=>Notice(PostProcessPreview.ApplyPreset(PostProcessPreset.StrongBloom)),Pink,PostProcessPreview.Current==PostProcessPreset.StrongBloom);
                }
                if(PostProcessPreview.IsActive)
                {
                    float bi=EditorGUILayout.Slider("Bloom 強さ",PostProcessPreview.BloomIntensity,0f,15f);
                    float bt=EditorGUILayout.Slider("Bloom しきい値",PostProcessPreview.BloomThreshold,0.5f,1.5f);
                    if(Mathf.Abs(bi-PostProcessPreview.BloomIntensity)>0.01f ||
                       Mathf.Abs(bt-PostProcessPreview.BloomThreshold)>0.01f)
                    {
                        PostProcessPreview.UpdateSliders(bi,bt);
                    }
                    ColorSmallButton("BloomをOFF",()=>Notice(PostProcessPreview.ApplyPreset(PostProcessPreset.Off)),Amber,true);
                }
            }
        }
    }
}
