using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    // All heavy work is requested explicitly and runs outside the layout/repaint pass.
    public sealed partial class ProjectManagerWindow : EditorWindow
    {
        internal const string Menu="MeroTools/Project Manager";
        static readonly string[] Tabs={"Scene","アバター編集","診断","チェックツール","軽量化","事前準備","整理","バックアップ","設定"};
        const int SceneTab=0,EditTab=1,CheckTab=2,CheckToolsTab=3;
        [NonSerialized] int sceneSubTab; // 0:シーン一覧, 1:整理・軽量化
        internal const int MainHeight=42,ActionHeight=32,NavigationHeight=32,CompactHeight=28;
        [NonSerialized] bool controlsDark,showMeter,showStats;
        [NonSerialized] GUIStyle masthead,caption,action,main,nav,content;
        [NonSerialized] Color ink,secondary;
        [NonSerialized] int notesPage;
        static readonly Color Pink=new Color(1f,.39f,.65f);
        static readonly Color Cyan=new Color(.24f,.74f,.97f);
        static readonly Color Purple=new Color(.68f,.44f,.98f);
        static readonly Color Emerald=new Color(.20f,.82f,.52f);
        static readonly Color Amber=new Color(.96f,.65f,.18f);
        static readonly Color Danger=new Color(.93f,.32f,.36f);
        static readonly Color Charcoal=new Color(.096f,.082f,.116f);
        [SerializeField] int selected;
        [SerializeField] Vector2 scroll;
        [NonSerialized] Report report;
        [NonSerialized] bool stale,queued,issues,details;
        [NonSerialized] string message;
        [NonSerialized] MessageType messageType;
        [NonSerialized] GUIStyle heading,wrap,tiny;

        [InitializeOnLoadMethod]
        static void AutoDockOnFirstInstall()
        {
            if(Application.isBatchMode)return;
            string key="MeroTools.PM.FirstDock."+Hash128.Compute(Application.dataPath);
            if(EditorPrefs.GetBool(key,false))return;
            EditorApplication.delayCall+=()=>
            {
                if(Application.isBatchMode || EditorApplication.isCompiling)return;
                EditorPrefs.SetBool(key,true);
                if(Resources.FindObjectsOfTypeAll<ProjectManagerWindow>().Length==0)
                    ShowManager();
            };
        }

        [MenuItem(Menu,false,2100)]
        public static void ShowManager()
        {
            var inspectorType=typeof(Editor).Assembly.GetType("UnityEditor.InspectorWindow");
            var window=inspectorType!=null
                ? GetWindow<ProjectManagerWindow>("Project Manager",true,inspectorType)
                : GetWindow<ProjectManagerWindow>("Project Manager");
            window.titleContent=new GUIContent("Project Manager");
            window.minSize=new Vector2(295,260);
            window.Show();
        }

        void OnEnable()
        {
            minSize=new Vector2(295,260);
            wantsMouseMove=true;
            EditorApplication.playModeStateChanged-=PlayModeMotionCheck.OnPlayModeStateForTimer;
            EditorApplication.playModeStateChanged+=PlayModeMotionCheck.OnPlayModeStateForTimer;
            queued=false; stale=true;
            try{ReloadRegistry();}catch(Exception e){Notice("管理情報を読めません。"+e.Message,MessageType.Error); }
        }

        void OnHierarchyChange(){ stale=true; InvalidateAvatarUiCaches(); }
        void OnProjectChange(){ stale=true; InvalidateTransferScan(); InvalidateCompanionCache(); }
        void OnSelectionChange(){ if(selected>=0 && selected<Tabs.Length && (Tabs[selected]=="アバター編集" || Tabs[selected]=="診断"))Repaint(); }

        internal void Perform(Action work)
        {
            message=null;
            try { Gate.Run(work); }
            catch(OperationCanceledException)
            {
                Notice("中断しました。完了済みの項目は残ります。変更履歴と結果を確認してください。",MessageType.Warning);
            }
            catch(Exception e)
            {
                Notice("処理を止めました。"+e.GetBaseException().Message,MessageType.Error);
            }
            Repaint();
        }

        void Later(Action work)
        {
            if(queued || Gate.Busy) return;
            queued=true;
            EditorApplication.delayCall+=()=>
            {
                if(!this) return;
                queued=false; Perform(work);
            };
        }

        void Notice(string value,MessageType kind=MessageType.Info){message=value;messageType=kind;}
        internal void Analyze(bool deep)
        {
            report=Analyzer.Scan(deep);
            // Only the count/description rows are shown after a scan. Don't retain
            // all editor textures, meshes, materials and shaders on their behalf.
            report.Textures.Clear();report.Materials.Clear();report.Shaders.Clear();report.Triangles.Clear();
            stale=false;details=false;issues=false;notesPage=0;
            Notice(deep?"チェック完了。変更はありません。":"負荷を確認しました。参照は未チェックです。");
        }

        static void Space()=>GUILayout.Space(9);
        void H(string t){Space();GUILayout.Label(t,heading);}
        void P(string t)=>GUILayout.Label(t,wrap);
        void Small(string t)=>GUILayout.Label(t,tiny);
        static GUIStyle TextStyle(GUIStyle basis,int size,bool bold,Color color,bool center=false)
        {
            var style=new GUIStyle(basis){fontSize=size,richText=false,wordWrap=!center,
                fontStyle=bold?FontStyle.Bold:FontStyle.Normal,clipping=TextClipping.Clip,
                alignment=center?TextAnchor.MiddleCenter:TextAnchor.MiddleLeft,
                fixedHeight=0,fixedWidth=0,padding=new RectOffset(2,2,1,1)};
            style.normal.textColor=color;
            return style;
        }
        void Styles()
        {
            if(heading!=null && controlsDark==EditorGUIUtility.isProSkin)return;
            controlsDark=EditorGUIUtility.isProSkin;
            ink=controlsDark?new Color(.98f,.95f,.98f):new Color(.13f,.09f,.15f);
            secondary=controlsDark?new Color(.80f,.77f,.83f):new Color(.28f,.22f,.30f);
            heading=TextStyle(EditorStyles.boldLabel,14,true,ink);
            wrap=TextStyle(EditorStyles.label,13,false,ink);
            tiny=TextStyle(EditorStyles.label,12,false,secondary);
            masthead=TextStyle(EditorStyles.boldLabel,16,true,Color.white);
            caption=TextStyle(EditorStyles.label,12,false,new Color(.92f,.86f,.93f));
            main=TextStyle(EditorStyles.boldLabel,15,true,Charcoal,true);
            action=TextStyle(EditorStyles.label,13,true,Color.white,true);
            nav=TextStyle(EditorStyles.label,12,true,Color.white,true);
            content=new GUIStyle{padding=new RectOffset(11,11,5,16)};
        }
        static void Rounded(Rect rect,Color fill)
        {
            // A two-point clipped corner, with no GUI skins or permanent textures allocated.
            EditorGUI.DrawRect(new Rect(rect.x+2,rect.y,Mathf.Max(0,rect.width-4),rect.height),fill);
            EditorGUI.DrawRect(new Rect(rect.x,rect.y+2,rect.width,Mathf.Max(0,rect.height-4)),fill);
        }
        static void GradientRectH(Rect rect,Color left,Color right,int steps=24)
        {
            if(rect.width<=0 || rect.height<=0)return;
            float sw=rect.width/steps;
            for(int i=0;i<steps;i++)
            {
                float t=(i+0.5f)/steps;
                EditorGUI.DrawRect(new Rect(rect.x+i*sw,rect.y,sw+0.8f,rect.height),Color.Lerp(left,right,t));
            }
        }
        static void Sparkle(float x,float y,float p,Color c)
        {
            EditorGUI.DrawRect(new Rect(x-p*.5f,y-p*3.5f,p,7*p),c);
            EditorGUI.DrawRect(new Rect(x-p*3.5f,y-p*.5f,7*p,p),c);
            EditorGUI.DrawRect(new Rect(x-p*1.5f,y-p*1.5f,3*p,3*p),c);
        }
        void DrawPillBadge(ref float x,float y,string text,Color color)
        {
            var sz=tiny.CalcSize(new GUIContent(text));
            float w=sz.x+12;
            var r=new Rect(x,y,w,17);
            if(Event.current.type==EventType.Repaint)
            {
                Rounded(r,new Color(color.r,color.g,color.b,0.22f));
                EditorGUI.DrawRect(new Rect(r.x+2,r.y,Mathf.Max(0,r.width-4),1),new Color(color.r,color.g,color.b,0.55f));
            }
            var old=GUI.contentColor;
            GUI.contentColor=Color.Lerp(Color.white,color,0.25f);
            GUI.Label(new Rect(r.x+6,r.y,w-8,17),text,tiny);
            GUI.contentColor=old;
            x+=w+5;
        }
        void DrawNoticeBanner()
        {
            if(string.IsNullOrEmpty(message))return;
            Color bar=messageType==MessageType.Error?Danger:messageType==MessageType.Warning?Amber:Emerald;
            string icon=messageType==MessageType.Error?"✕ ":messageType==MessageType.Warning?"▲ ":"✦ ";
            string full=icon+message;
            float h=Mathf.Max(28f,wrap.CalcHeight(new GUIContent(full),Mathf.Max(120f,position.width-52f))+10f);
            var r=GUILayoutUtility.GetRect(1,h,GUILayout.ExpandWidth(true));
            if(Event.current.type==EventType.Repaint)
            {
                Rounded(r,Color.Lerp(Charcoal,bar,0.16f));
                EditorGUI.DrawRect(new Rect(r.x,r.y+2,4,Mathf.Max(0,r.height-4)),bar);
                EditorGUI.DrawRect(new Rect(r.x+4,r.y,Mathf.Max(0,r.width-6),1),new Color(bar.r,bar.g,bar.b,0.35f));
            }
            GUI.Label(new Rect(r.x+10,r.y+4,Mathf.Max(0,r.width-16),r.height-6),full,wrap);
            GUILayout.Space(4);
        }
        [NonSerialized] GUIStyle switchTag;
        bool NeonToggle(string label,bool value,Color accentColor)
        {
            if(switchTag==null)
            {
                switchTag=new GUIStyle(EditorStyles.boldLabel){fontSize=9,alignment=TextAnchor.MiddleCenter,
                    padding=new RectOffset(0,0,0,0),margin=new RectOffset(0,0,0,0)};
            }
            Rect row=GUILayoutUtility.GetRect(1,10000,26,26,GUILayout.ExpandWidth(true));
            int id=GUIUtility.GetControlID(FocusType.Keyboard,row);
            var ev=Event.current;
            bool hover=row.Contains(ev.mousePosition);
            switch(ev.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if(GUI.enabled && hover && ev.button==0)
                    {
                        GUIUtility.hotControl=GUIUtility.keyboardControl=id;
                        ev.Use();Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if(GUIUtility.hotControl==id && ev.button==0)
                    {
                        GUIUtility.hotControl=0;ev.Use();Repaint();
                        if(GUI.enabled && hover)return !value;
                    }
                    break;
                case EventType.KeyDown:
                    if(GUIUtility.keyboardControl==id && GUI.enabled && ActivateKey(ev.keyCode))
                    { ev.Use(); return !value; }
                    break;
                case EventType.Repaint:
                    if(GUI.enabled && hover)
                        Rounded(row,new Color(accentColor.r,accentColor.g,accentColor.b,0.11f));
                    var track=new Rect(row.x+3,row.y+3,46,20);
                    if(value)
                    {
                        Color trackCol=GUI.enabled?accentColor:Color.Lerp(accentColor,Charcoal,0.55f);
                        if(GUI.enabled)
                            Rounded(new Rect(track.x-1,track.y-1,track.width+2,track.height+2),new Color(accentColor.r,accentColor.g,accentColor.b,0.45f));
                        Rounded(track,trackCol);
                        EditorGUI.DrawRect(new Rect(track.x+3,track.y,track.width-6,1),new Color(1f,1f,1f,0.35f));
                        float lum=accentColor.r*0.299f+accentColor.g*0.587f+accentColor.b*0.114f;
                        switchTag.normal.textColor=lum>0.58f?Charcoal:Color.white;
                        GUI.Label(new Rect(track.x+3,track.y,24,track.height),"ON",switchTag);
                        var knob=new Rect(track.xMax-17,track.y+3,14,14);
                        Rounded(new Rect(knob.x,knob.y+1,knob.width,knob.height),new Color(0f,0f,0f,0.35f));
                        Rounded(knob,GUI.enabled?Color.white:new Color(0.8f,0.8f,0.85f));
                    }
                    else
                    {
                        Rounded(new Rect(track.x-1,track.y-1,track.width+2,track.height+2),new Color(0.45f,0.42f,0.52f,0.85f));
                        Rounded(track,new Color(0.14f,0.13f,0.18f));
                        switchTag.normal.textColor=new Color(0.66f,0.63f,0.74f);
                        GUI.Label(new Rect(track.x+18,track.y,26,track.height),"OFF",switchTag);
                        var knob=new Rect(track.x+3,track.y+3,14,14);
                        Rounded(knob,new Color(0.55f,0.52f,0.62f));
                    }
                    if(GUI.enabled)EditorGUIUtility.AddCursorRect(row,MouseCursor.Link);
                    GUI.Label(new Rect(track.xMax+9,row.y+3,Mathf.Max(0,row.width-60),20),label,value?wrap:tiny);
                    break;
            }
            return value;
        }
        internal static bool ActivateKey(KeyCode key)=>key==KeyCode.Return || key==KeyCode.KeypadEnter || key==KeyCode.Space;
        bool Tile(string label,int height,GUIStyle textStyle,bool accent=false,bool selectedTab=false)
            => TileColored(label,height,textStyle,Pink,accent,selectedTab);

        bool TileColored(string label,int height,GUIStyle textStyle,Color accentColor,bool solid=false,bool selectedTab=false)
        {
            Rect box=GUILayoutUtility.GetRect(1,10000,height+4,height+4,GUILayout.ExpandWidth(true));
            var r=new Rect(box.x+2,box.y+2,Mathf.Max(0,box.width-4),height);
            int id=GUIUtility.GetControlID(FocusType.Keyboard,r);
            var ev=Event.current;
            bool hover=r.Contains(ev.mousePosition);
            bool focus=GUIUtility.keyboardControl==id;
            switch(ev.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if(GUI.enabled && hover && ev.button==0 && GUIUtility.hotControl==0)
                    {
                        GUIUtility.hotControl=GUIUtility.keyboardControl=id;
                        EditorGUIUtility.editingTextField=false;ev.Use();Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if(GUIUtility.hotControl==id && ev.button==0)
                    {
                        GUIUtility.hotControl=0;ev.Use();Repaint();
                        return GUI.enabled && hover;
                    }
                    break;
                case EventType.KeyDown:
                    if(focus && GUI.enabled && ActivateKey(ev.keyCode) && ev.modifiers==EventModifiers.None)
                    {ev.Use();return true;}
                    break;
                case EventType.Repaint:
                    bool held=GUIUtility.hotControl==id;
                    Color selectedBg=Color.Lerp(Charcoal,accentColor,.36f);
                    Color bg=solid?accentColor:selectedTab?selectedBg:new Color(.205f,.185f,.245f);
                    if(GUI.enabled && hover)bg=Color.Lerp(bg,Color.white,held ? .03f : .14f);
                    if(!GUI.enabled)bg=Color.Lerp(bg,Charcoal,.58f);
                    var drawR=held?new Rect(r.x,r.y+1,r.width,r.height):r;
                    if(!held && GUI.enabled)
                        Rounded(new Rect(r.x+1,r.y+2,r.width-1,r.height),new Color(0f,0f,0f,0.38f));
                    if(GUI.enabled && (hover || (focus && hasFocus)))
                        Rounded(new Rect(drawR.x-1,drawR.y-1,drawR.width+2,drawR.height+2),
                            new Color(accentColor.r,accentColor.g,accentColor.b,solid?0.65f:0.80f));
                    Rounded(drawR,bg);
                    if(GUI.enabled)
                        EditorGUI.DrawRect(new Rect(drawR.x+3,drawR.y,Mathf.Max(0,drawR.width-6),1),
                            new Color(1f,1f,1f,solid?0.36f:0.14f));
                    if(selectedTab)
                        EditorGUI.DrawRect(new Rect(drawR.x+6,drawR.yMax-3,Mathf.Max(0,drawR.width-12),3),accentColor);
                    else if(!solid && GUI.enabled)
                        EditorGUI.DrawRect(new Rect(drawR.x+2,drawR.y+5,3,Mathf.Max(0,drawR.height-10)),new Color(accentColor.r,accentColor.g,accentColor.b,.88f));
                    if(GUI.enabled)EditorGUIUtility.AddCursorRect(r,MouseCursor.Link);
                    string visible=label;
                    var width=r.width-12;
                    if(textStyle.CalcSize(new GUIContent(label)).x>width)
                    {
                        int n=Math.Min(90,label.Length);
                        while(n>0 && textStyle.CalcSize(new GUIContent(label.Substring(0,n)+"…")).x>width)n--;
                        if(n>0 && char.IsHighSurrogate(label[n-1]))n--;
                        visible=label.Substring(0,n)+"…";
                    }
                    var drawStyle=textStyle;
                    if(solid)
                    {
                        float lum=accentColor.r*0.299f+accentColor.g*0.587f+accentColor.b*0.114f;
                        drawStyle=lum>0.58f?main:action;
                    }
                    GUI.Label(new Rect(drawR.x+5,drawR.y,Mathf.Max(0,drawR.width-8),drawR.height),
                        new GUIContent(visible,label),drawStyle);
                    break;
            }
            return false;
        }
        void Button(string title,Action work,bool primary=false)
        {
            if(Tile(title,primary?MainHeight:ActionHeight,primary?main:action,primary))Later(work);
        }
        void SmallButton(string title,Action work,bool primary=false)
        {
            if(Tile(title,CompactHeight,primary?main:nav,primary))Later(work);
        }
        void ColorButton(string title,Action work,Color color,bool solid=true)
        {
            if(TileColored(title,solid?MainHeight:ActionHeight,solid?main:action,color,solid))Later(work);
        }
        void ColorSmallButton(string title,Action work,Color color,bool solid=false)
        {
            if(TileColored(title,CompactHeight,solid?main:nav,color,solid))Later(work);
        }
        void RainbowButton(string title,Action work)
        {
            Rect box=GUILayoutUtility.GetRect(1,10000,CompactHeight+4,CompactHeight+4,GUILayout.ExpandWidth(true));
            var r=new Rect(box.x+2,box.y+2,Mathf.Max(0,box.width-4),CompactHeight);
            int id=GUIUtility.GetControlID(FocusType.Keyboard,r);
            var ev=Event.current;
            bool hover=r.Contains(ev.mousePosition);
            switch(ev.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if(GUI.enabled && hover && ev.button==0 && GUIUtility.hotControl==0)
                    { GUIUtility.hotControl=GUIUtility.keyboardControl=id; ev.Use(); Repaint(); }
                    break;
                case EventType.MouseUp:
                    if(GUIUtility.hotControl==id && ev.button==0)
                    {
                        GUIUtility.hotControl=0; ev.Use(); Repaint();
                        if(GUI.enabled && hover)Later(work);
                    }
                    break;
                case EventType.Repaint:
                    bool held=GUIUtility.hotControl==id;
                    var drawR=held?new Rect(r.x,r.y+1,r.width,r.height):r;
                    if(!held && GUI.enabled)
                        Rounded(new Rect(r.x+1,r.y+2,r.width-1,r.height),new Color(0f,0f,0f,0.45f));
                    if(GUI.enabled && hover)
                        Rounded(new Rect(drawR.x-1,drawR.y-1,drawR.width+2,drawR.height+2),Color.white);
                    const int slices=24;
                    float sw=drawR.width/slices;
                    for(int i=0;i<slices;i++)
                    {
                        Color c=Color.HSVToRGB((float)i/slices,GUI.enabled?0.95f:0.35f,GUI.enabled?(hover?1f:0.92f):0.45f);
                        EditorGUI.DrawRect(new Rect(drawR.x+i*sw,drawR.y,sw+0.9f,drawR.height),c);
                    }
                    if(GUI.enabled)
                        EditorGUI.DrawRect(new Rect(drawR.x+2,drawR.y,Mathf.Max(0,drawR.width-4),2),new Color(1f,1f,1f,0.42f));
                    if(GUI.enabled)EditorGUIUtility.AddCursorRect(r,MouseCursor.Link);
                    // Crisp dark drop-shadow + bold white label for max readability on rainbow
                    var oldCol=GUI.contentColor;
                    GUI.contentColor=new Color(0f,0f,0f,0.85f);
                    GUI.Label(new Rect(drawR.x+1,drawR.y+1,drawR.width,drawR.height),title,action);
                    GUI.contentColor=Color.white;
                    GUI.Label(drawR,title,action);
                    GUI.contentColor=oldCol;
                    break;
            }
        }
        void SectionHeader(string title,Color barColor)
        {
            var r=GUILayoutUtility.GetRect(1,22,GUILayout.ExpandWidth(true));
            if(Event.current.type==EventType.Repaint)
            {
                EditorGUI.DrawRect(new Rect(r.x,r.y+2,4,r.height-4),barColor);
                EditorGUI.DrawRect(new Rect(r.x+4,r.y+2,r.width-4,r.height-4),new Color(barColor.r,barColor.g,barColor.b,0.11f));
            }
            GUI.Label(new Rect(r.x+10,r.y+2,r.width-12,r.height-2),title,heading);
        }
        static bool Confirm(string title,string body,string go) =>
            EditorUtility.DisplayDialog(title,body,go,"キャンセル");
        void Navigation(string text,int index,bool active,Color color)
        {
            if(TileColored(text,NavigationHeight,nav,color,false,active))Later(()=>Tab(Tabs[index]));
        }
        void OnGUI()
        {
            Styles();
            selected=Mathf.Clamp(selected,0,Tabs.Length-1);
            if(Event.current.type==EventType.MouseMove)Repaint();
            var rect=GUILayoutUtility.GetRect(0,62,GUILayout.ExpandWidth(true));
            if(controlsDark && Event.current.type==EventType.Repaint)EditorGUI.DrawRect(new Rect(0,0,position.width,position.height),new Color(.135f,.122f,.160f));
            if(Event.current.type==EventType.Repaint)
            {
                GradientRectH(rect,new Color(0.46f,0.10f,0.29f),Charcoal,28);
                EditorGUI.DrawRect(new Rect(rect.x,rect.y,4,rect.height),Pink);
                GradientRectH(new Rect(rect.x,rect.yMax-3,rect.width,3),Pink,new Color(0.06f,0.05f,0.08f),28);
            }
            GUI.Label(new Rect(rect.x+12,rect.y+6,rect.width-15,23),"MeroTools  /  Project Manager",masthead);
            float bx=rect.x+12, by=rect.y+33;
            string sName=UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if(string.IsNullOrEmpty(sName))sName="未保存";
            if(EditorApplication.isPlaying)
                DrawPillBadge(ref bx,by,"▶ PLAY中",Emerald);
            DrawPillBadge(ref bx,by,sName,Pink);
            DrawPillBadge(ref bx,by,$"登録 {registry?.entries.Count.ToString()??"?"}体",Purple);
            DrawPillBadge(ref bx,by,Gate.AutoSave?"自動保存 ON":"自動保存 OFF",Gate.AutoSave?Emerald:new Color(.5f,.48f,.55f));
            if(LightMode.Active) DrawPillBadge(ref bx,by,"軽量 ON",Amber);
            if(Event.current.type==EventType.Repaint && rect.width>310)
            {
                Sparkle(rect.xMax-28,rect.y+28,3.2f,Pink);
                Sparkle(rect.xMax-14,rect.y+15,1.6f,Color.white);
            }
            using(new EditorGUI.DisabledScope(queued || Gate.Busy))
            {
                var ev=Event.current;
                if(GUI.enabled && ev.type==EventType.KeyDown && ev.modifiers==EventModifiers.Alt &&
                    (int)ev.keyCode>=(int)KeyCode.Alpha1 && (int)ev.keyCode<=(int)KeyCode.Alpha4)
                {
                    int index=new[]{SceneTab,EditTab,CheckTab,CheckToolsTab}[(int)ev.keyCode-(int)KeyCode.Alpha1];
                    ev.Use();Later(()=>Tab(Tabs[index]));
                }
                bool isPlay=EditorApplication.isPlaying;
                using(new EditorGUILayout.HorizontalScope())
                {
                    Navigation("Scene",SceneTab,!isPlay && (selected==SceneTab || selected>=4),Pink);
                    Navigation("アバター編集",EditTab,!isPlay && selected==EditTab,Purple);
                    Navigation("診断",CheckTab,!isPlay && selected==CheckTab,Cyan);
                    Navigation("チェックツール",CheckToolsTab,isPlay || selected==CheckToolsTab,Emerald);
                }
                if(isPlay)
                {
                    scroll=EditorGUILayout.BeginScrollView(scroll,false,false);
                    EditorGUILayout.BeginVertical(content);
                    DrawNoticeBanner();
                    CheckToolsPanel();
                    EditorGUILayout.EndVertical();
                    EditorGUILayout.EndScrollView();
                    return;
                }
                scroll=EditorGUILayout.BeginScrollView(scroll,false,false);
                EditorGUILayout.BeginVertical(content);
                try
                {
                    DrawNoticeBanner();
                    if(Tabs[selected]=="Scene") SceneRootPanel();
                    else if(Tabs[selected]=="アバター編集") SetupPanel();
                    else if(Tabs[selected]=="診断") DiagnosisUnifiedPanel();
                    else if(Tabs[selected]=="チェックツール") CheckToolsPanel();
                    else
                    {
                        using(new EditorGUILayout.HorizontalScope())
                            SmallButton("← Scene（整理・軽量化）へ戻る",()=>{ sceneSubTab=1; Tab("Scene"); });
                        Space();
                        if(Tabs[selected]=="バックアップ") HistoryPanel();
                        else if(Tabs[selected]=="軽量化") LightPanel();
                        else if(Tabs[selected]=="事前準備") ShaderPanel();
                        else if(Tabs[selected]=="整理") CleanerPanel();
                        else if(Tabs[selected]=="設定") Settings();
                    }
                }
                finally {EditorGUILayout.EndVertical();EditorGUILayout.EndScrollView();}
            }
        }

        void Tab(string name)
        {
            if(name=="ホーム" || name=="アバター")name="Scene";
            else if(name=="仕上げ")name="アバター編集";
            else if(name=="ツール")name="チェックツール";
            int idx=Array.IndexOf(Tabs,name);
            selected=idx>=0?idx:SceneTab;
            scroll=Vector2.zero;Repaint();
        }

        void SceneRootPanel()
        {
            using(new EditorGUILayout.HorizontalScope())
            {
                if(TileColored("シーン一覧",CompactHeight,nav,Pink,false,sceneSubTab==0))sceneSubTab=0;
                if(TileColored("整理・軽量化",CompactHeight,nav,Cyan,false,sceneSubTab==1))sceneSubTab=1;
            }
            Space();
            if(sceneSubTab==0)
                WorkspacePanel();
            else
                SceneToolsSubPanel();
        }

        void SceneToolsSubPanel()
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("作業を軽くする",Emerald);
                ColorButton(LightMode.Active?"軽量モードを解除":"一時的に軽くする（軽量モード）",ToggleLight,LightMode.Active?Amber:Emerald,LightMode.Active);
                ColorButton("軽量モードの詳細設定",()=>Tab("軽量化"),Emerald,false);
                ColorButton("シェーダーの準備",()=>Tab("事前準備"),Purple,false);
            }
            Space();
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("ファイル管理・バックアップ・設定",Cyan);
                ColorButton("アセット整理（重い・重複・未使用を隔離/削除）",()=>Tab("整理"),Cyan,false);
                ColorButton("バックアップと復旧",()=>Tab("バックアップ"),Amber,false);
                ColorButton("設定と保存先",()=>Tab("設定"),Pink,false);
            }
        }
        internal void CheckCurrent()
        {
            plan=null;sharedPlans=null;showSolo=false;
            Analyze(true);
            Tab("診断");
        }
        void DisplayNotes(SceneMap map)
        {
            if(map==null || map.Helpers==0)return;
            H("FaceEmo  "+map.Helpers+" 組");
            Small($"共有 {map.Shared}　要確認 {map.Review}　クリップ参照 {map.ClipLinks}");
            int pageCount=Math.Max(1,(map.notices.Count+3)/4);
            int pageIndex=Mathf.Clamp(notesPage,0,pageCount-1);
            foreach(var n in map.notices.Skip(pageIndex*4).Take(4))
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    P(n.title);Small(n.tip);
                    if(!string.IsNullOrEmpty(n.description))
                    {
                        n.expanded=EditorGUILayout.Foldout(n.expanded,"参照先を確認",true);
                        if(n.expanded)Small(n.description);
                    }
                    using(new EditorGUI.DisabledScope(!n.source))
                    {
                        var go=n.source;
                        Button("設定元を選ぶ"+(go?"  #"+(go.transform.GetSiblingIndex()+1):""),()=>FocusSource(go));
                    }
                }
            }
            if(pageCount>1)
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    using(new EditorGUI.DisabledScope(pageIndex==0))Button("前の設定",()=>notesPage=pageIndex-1);
                    using(new EditorGUI.DisabledScope(pageIndex==pageCount-1))Button("次の設定",()=>notesPage=pageIndex+1);
                }
            }
        }
        static void FocusSource(GameObject go)
        {
            Gate.Need(go && go.scene.IsValid() && go.scene.isLoaded,"対象が変わりました。再チェックしてください。");
            Selection.activeGameObject=go;
            EditorGUIUtility.PingObject(go);
        }
        void Diagnosis()
        {
            if(report==null)
            {
                H("シーンの状態");
                Button("シーンをチェック",CheckCurrent,true);
            }
            else
            {
                H(report.Counts);
                if(stale)EditorGUILayout.HelpBox("前回の結果です。もう一度チェックしてください。",MessageType.Warning);
                if(report.Missing+report.Broken+report.Unknown>0)
                    EditorGUILayout.HelpBox($"スクリプト不明 {report.Missing}　参照の確認 {report.Broken}　判定不可 {report.Unknown}",MessageType.Warning);
                foreach(var map in report.Maps)
                {
                    if(report.Maps.Count>1)Small(map.path);
                    DisplayNotes(map);
                    if(map.stops.Count>0)EditorGUILayout.HelpBox("分割は保留です。"+map.stops[0],MessageType.Warning);
                }
                if(report.Problems.Count>0)
                {
                    issues=EditorGUILayout.Foldout(issues,"確認する箇所（先頭200件）",true);
                    if(issues)foreach(var line in report.Problems)P(line);
                }
                if(report.Loaded>0)
                {
                    Button("Scene一覧へ戻る",()=>Tab("Scene"),true);
                    details=EditorGUILayout.Foldout(details,"分けずにアバターを選ぶ",true);
                    if(details)foreach(var d in report.Avatars)
                    {
                        if(!d){Small("再チェックしてください。");continue;}
                        var selectedGo=d.gameObject;
                        Button((selectedGo.activeInHierarchy?"ON  ":"OFF  ")+d.name,()=>FocusSource(selectedGo));
                    }
                }
                H("負荷");
                Small($"メモリ {Store.Bytes(report.Memory)}　テクスチャ推定 {Store.Bytes(report.TextureBytes)}");
                showStats=EditorGUILayout.Foldout(showStats,"負荷の内訳とログ",true);
                if(showStats)foreach(var line in report.Lines)P(line);
                Button("もう一度チェック",CheckCurrent);
            }
            Button("負荷だけ確認",()=>Analyze(false));
            showMeter=EditorGUILayout.Foldout(showMeter,"時間を測る",true);
            if(showMeter)MeterPanel();
        }

        void Settings()
        {
            H("環境");
            Small("MeroTools BasicAvatar & Project Manager  2.1.2　（Alt + 1～4 でタブ移動）");
            P("Unity "+Application.unityVersion+"　対象 "+EditorUserBuildSettings.activeBuildTarget);
            P(Gate.Avatar!=null?"VRChat Avatars SDKを検出":"SDKなし。診断の一部のみ利用可能です。");
            H("自動保存");
            bool autoSave=NeonToggle("シーン切替・作成時に自動保存する",Gate.AutoSave,Emerald);
            if(autoSave!=Gate.AutoSave)Gate.AutoSave=autoSave;
            Small("保存済みのシーンに未保存の変更がある場合、切り替え前に自動で保存します。");
            H("データの保存先");
            P("プロジェクト直下の "+Store.Folder+"/（Assetsの外）。プロジェクトの外へ送信しません。");
            Small("管理情報とバックアップを含むため、公開・共有する前に除外してください。");
            DrawCompanionToolsCard(compactOnlyWhenMissing:false);
        }
    }
}
