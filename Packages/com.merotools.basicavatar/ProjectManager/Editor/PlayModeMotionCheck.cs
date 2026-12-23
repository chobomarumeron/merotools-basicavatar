using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal enum TestMotionPreset
    {
        Idle,
        Walk,
        Run,
        Crouch,
        CrouchWalk,
        Prone,
        Sit,
        JumpLoop,
        SquatLoop,
        TwistLoop,
        Afk,
        TPose
    }

    internal sealed class ExControlItem
    {
        internal string name;
        internal Texture2D icon;
        internal string typeName;
        internal string paramName;
        internal float value;
        internal Object subMenu;
        internal string[] subParams;
    }

    internal static class PlayModeMotionCheck
    {
        const string GmTypeName="BlackStartX.GestureManager.GestureManager";
        static bool _turntable;
        static float _turnSpeed=35f;
        static GameObject _turnBaseAvatar;
        static Quaternion _turnBaseRot=Quaternion.identity;
        static bool _hasTurnBaseRot;
        static TestMotionPreset _current=TestMotionPreset.Idle;
        static double _loopStart;
        static bool _loopHooked;

        // Root motion backup for jitter-free in-place Walk/Run
        static Animator _rmAnimator;
        static bool _rmOrigValue;
        static bool _rmOverridden;

        // Custom Humanoid AnimationClip injected into GestureManager's PlayableGraph (slot 0)
        // so FX / Gesture / Sitting / Action / Base layers are NEVER broken or detached.
        static PlayableGraph _gmInjectedGraph;
        static AnimationLayerMixerPlayable _gmInjectedMixer;
        static AnimationClipPlayable _customPlayable;
        static bool _hasGmInjection;
        static object _gmInjectedModule;
        static PlayableGraph _fallbackGraph;
        static bool _hasFallbackGraph;
        static MeroPM_FootLockIK _activeFootLock;
        static float _motionSpeed=1.0f;
        // Real vertical jump & fall physics so PhysBones react to gravity and landing impact
        static bool _jumpPhysicsActive;
        static GameObject _jumpAvatar;
        static float _jumpBaseY;
        static float _jumpPhase;
        static AnimationClip _walkClip;
        static AnimationClip _runClip;
        static AnimationClip _crouchWalkClip;
        static AnimationClip _squatClip;
        static AnimationClip _twistClip;
        static readonly Dictionary<AnimationClip,AnimationClip> _loopClones=new Dictionary<AnimationClip,AnimationClip>();
        static string _lastClipSource="";

        const string PrefWalkGuid="MeroPM_CustomWalkClipGuid";
        const string PrefRunGuid="MeroPM_CustomRunClipGuid";
        const string PrefCrouchWalkGuid="MeroPM_CustomCrouchWalkClipGuid";

        internal static string LastClipSource => _lastClipSource;

        internal static AnimationClip GetOverrideClip(TestMotionPreset preset)
        {
            string key=preset==TestMotionPreset.Walk?PrefWalkGuid:preset==TestMotionPreset.Run?PrefRunGuid:preset==TestMotionPreset.CrouchWalk?PrefCrouchWalkGuid:null;
            if(string.IsNullOrEmpty(key))return null;
            string guid=EditorPrefs.GetString(key,"");
            if(string.IsNullOrEmpty(guid))return null;
            string path=AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path)?null:AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        internal static void SetOverrideClip(TestMotionPreset preset,AnimationClip clip)
        {
            string key=preset==TestMotionPreset.Walk?PrefWalkGuid:preset==TestMotionPreset.Run?PrefRunGuid:preset==TestMotionPreset.CrouchWalk?PrefCrouchWalkGuid:null;
            if(string.IsNullOrEmpty(key))return;
            if(!clip){ EditorPrefs.DeleteKey(key); return; }
            string path=AssetDatabase.GetAssetPath(clip);
            string guid=string.IsNullOrEmpty(path)?"":AssetDatabase.AssetPathToGUID(path);
            if(string.IsNullOrEmpty(guid))EditorPrefs.DeleteKey(key);
            else EditorPrefs.SetString(key,guid);
        }

        internal static float MotionSpeed
        {
            get => _motionSpeed;
            set
            {
                _motionSpeed=Mathf.Clamp(value,0.2f,2.5f);
                if((_hasGmInjection || _hasFallbackGraph) && _customPlayable.IsValid())
                    _customPlayable.SetSpeed(_motionSpeed);
            }
        }

        internal static readonly string[] GestureLabels={"なし","Fist","Open","Point","Peace","Rock","Gun","Thumbs"};

        internal static bool Turntable
        {
            get => _turntable;
            set
            {
                if(value && !_turntable)
                {
                    var av=GetControlledAvatar();
                    if(av && (!_hasTurnBaseRot || _turnBaseAvatar!=av))
                    {
                        _turnBaseAvatar=av;
                        _turnBaseRot=av.transform.rotation;
                        _hasTurnBaseRot=true;
                    }
                }
                _turntable=value;
                EnsureUpdateHook();
            }
        }

        internal static float TurnSpeed
        {
            get => _turnSpeed;
            set => _turnSpeed=Mathf.Clamp(value,5f,180f);
        }

        internal static void ResetTurntableFront()
        {
            var av=GetControlledAvatar();
            if(!av)return;
            av.transform.rotation=(_hasTurnBaseRot && _turnBaseAvatar==av)?_turnBaseRot:Quaternion.identity;
        }

        internal static TestMotionPreset Current => _current;

        static void EnsureUpdateHook()
        {
            bool need=_turntable || _jumpPhysicsActive;
            if(need && !_loopHooked)
            {
                _loopHooked=true;
                EditorApplication.update+=OnUpdate;
            }
            else if(!need && _loopHooked)
            {
                _loopHooked=false;
                EditorApplication.update-=OnUpdate;
            }
        }

        static void StopJumpPhysics()
        {
            if(_jumpPhysicsActive)
            {
                if(_jumpAvatar)
                {
                    var p=_jumpAvatar.transform.position;
                    _jumpAvatar.transform.position=new Vector3(p.x,_jumpBaseY,p.z);
                }
                _jumpPhysicsActive=false;
                _jumpAvatar=null;
                _jumpPhase=0f;
            }
        }

        static void StartJumpPhysics(GameObject av)
        {
            StopJumpPhysics();
            if(!av)return;
            _jumpAvatar=av;
            _jumpBaseY=av.transform.position.y;
            _jumpPhase=0f;
            _jumpPhysicsActive=true;
            EnsureUpdateHook();
        }

        static void RestoreRootMotion()
        {
            if(_rmOverridden && _rmAnimator)
                _rmAnimator.applyRootMotion=_rmOrigValue;
            _rmOverridden=false;
            _rmAnimator=null;
        }

        static void DisableRootMotionForInPlace(GameObject avatar)
        {
            RestoreRootMotion();
            if(!avatar)return;
            var anim=avatar.GetComponent<Animator>() ?? avatar.GetComponentInChildren<Animator>();
            if(!anim)return;
            _rmAnimator=anim;
            _rmOrigValue=anim.applyRootMotion;
            _rmOverridden=true;
            anim.applyRootMotion=false;
        }

        static void SetGmLayerWeight(object module,string layerName,float weight)
        {
            if(module==null)return;
            try
            {
                var layersField=module.GetType().GetField("_layers",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance);
                if(!(layersField?.GetValue(module) is IDictionary dict))return;
                foreach(DictionaryEntry kv in dict)
                {
                    if(kv.Key!=null && kv.Key.ToString().Equals(layerName,StringComparison.OrdinalIgnoreCase))
                    {
                        var layerData=kv.Value;
                        var wObj=layerData?.GetType().GetField("Weight",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(layerData);
                        var setM=wObj?.GetType().GetMethod("Set",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance,null,new[]{typeof(float)},null);
                        setM?.Invoke(wObj,new object[]{weight});
                        break;
                    }
                }
            }
            catch { }
        }

        static bool TryGetGmGraphAndMixer(object module,out PlayableGraph graph,out AnimationLayerMixerPlayable mixer)
        {
            graph=default;
            mixer=default;
            if(module==null)return false;
            try
            {
                var f=module.GetType().GetField("_playableGraph",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance);
                if(f==null)return false;
                var val=f.GetValue(module);
                if(!(val is PlayableGraph g) || !g.IsValid() || g.GetOutputCount()<=0)return false;
                var out0=g.GetOutput(0);
                var src=out0.GetSourcePlayable();
                if(!src.IsValid() || src.GetPlayableType()!=typeof(AnimationLayerMixerPlayable))return false;
                graph=g;
                mixer=(AnimationLayerMixerPlayable)src;
                return mixer.GetInputCount()>0;
            }
            catch { return false; }
        }

        static void StopFootLock()
        {
            if(_activeFootLock)
            {
                Object.DestroyImmediate(_activeFootLock);
                _activeFootLock=null;
            }
        }

        static void AttachFootLock(GameObject avatar,float stanceMultiplier,bool enableSquatHipDrop=false)
        {
            StopFootLock();
            if(!avatar)return;
            var anim=avatar.GetComponent<Animator>() ?? avatar.GetComponentInChildren<Animator>();
            if(!anim || !anim.isHuman)return;
            // Evaluate frame 0 (upright standing pose) once so foot rest rotation & height are captured accurately
            if(_hasGmInjection && _gmInjectedGraph.IsValid())_gmInjectedGraph.Evaluate(0f);
            else if(_hasFallbackGraph && _fallbackGraph.IsValid())_fallbackGraph.Evaluate(0f);

            var lockComp=avatar.AddComponent<MeroPM_FootLockIK>();
            lockComp.hideFlags=HideFlags.HideAndDontSave;
            lockComp.Initialize(avatar.transform,anim,stanceMultiplier,enableSquatHipDrop);
            _activeFootLock=lockComp;
        }

        static void StopCustomClip()
        {
            StopFootLock();
            if(_hasGmInjection)
            {
                try
                {
                    if(_gmInjectedGraph.IsValid() && _gmInjectedMixer.IsValid())
                    {
                        _gmInjectedMixer.SetInputWeight(0,0f);
                        _gmInjectedGraph.Disconnect(_gmInjectedMixer,0);
                    }
                    if(_customPlayable.IsValid())_customPlayable.Destroy();
                }
                catch { }
                SetGmLayerWeight(_gmInjectedModule,"Base",1f);
                _hasGmInjection=false;
                _gmInjectedModule=null;
            }
            if(_hasFallbackGraph)
            {
                if(_fallbackGraph.IsValid())_fallbackGraph.Destroy();
                _hasFallbackGraph=false;
            }
        }

        static void PlayCustomClip(GameObject avatar,AnimationClip clip,bool applyFootIk=false)
        {
            StopCustomClip();
            if(!avatar || !clip)return;
            var anim=avatar.GetComponent<Animator>() ?? avatar.GetComponentInChildren<Animator>();
            if(!anim)return;

            DisableRootMotionForInPlace(avatar);

            // Preferred: inject into GestureManager's own PlayableGraph slot 0 so FX/Gesture/Base stay intact
            var module=GetModule(out _);
            if(TryGetGmGraphAndMixer(module,out var gmGraph,out var mixer))
            {
                _customPlayable=AnimationClipPlayable.Create(gmGraph,clip);
                _customPlayable.SetApplyFootIK(applyFootIk);
                _customPlayable.SetSpeed(_motionSpeed);
                if(mixer.GetInput(0).IsValid())gmGraph.Disconnect(mixer,0);
                gmGraph.Connect(_customPlayable,0,mixer,0);
                mixer.SetInputWeight(0,1f);
                SetGmLayerWeight(module,"Base",0f);
                SetGmLayerWeight(module,"Sitting",0f);
                SetGmLayerWeight(module,"Action",0f);
                _gmInjectedGraph=gmGraph;
                _gmInjectedMixer=mixer;
                _gmInjectedModule=module;
                _hasGmInjection=true;
                return;
            }

            // Fallback if GM graph wasn't accessible
            _fallbackGraph=PlayableGraph.Create("MeroPM_CustomMotion");
            _fallbackGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            var output=AnimationPlayableOutput.Create(_fallbackGraph,"MeroPM_Motion",anim);
            _customPlayable=AnimationClipPlayable.Create(_fallbackGraph,clip);
            _customPlayable.SetApplyFootIK(applyFootIk);
            _customPlayable.SetSpeed(_motionSpeed);
            output.SetSourcePlayable(_customPlayable);
            _fallbackGraph.Play();
            _hasFallbackGraph=true;
        }

        static AnimationClip MakeLoopingClone(AnimationClip src)
        {
            if(!src)return null;
            if(_loopClones.TryGetValue(src,out var cached) && cached)return cached;
            var clone=Object.Instantiate(src);
            clone.name="MeroPM_Loop_"+src.name;
            clone.wrapMode=WrapMode.Loop;
            var settings=AnimationUtility.GetAnimationClipSettings(clone);
            settings.loopTime=true;
            AnimationUtility.SetAnimationClipSettings(clone,settings);
            _loopClones[src]=clone;
            return clone;
        }

        static bool IsRealLocomotionClip(AnimationClip clip)
        {
            if(!clip)return false;
            if(clip.length<0.15f)return false;
            string path=AssetDatabase.GetAssetPath(clip) ?? "";
            if(path.IndexOf("ProxyAnim",StringComparison.OrdinalIgnoreCase)>=0)return false;
            return true;
        }

        static bool MatchesPresetName(string name,TestMotionPreset preset)
        {
            if(string.IsNullOrEmpty(name))return false;
            string n=name.ToLowerInvariant();
            if(n.Contains("back") || n.Contains("left") || n.Contains("right") || n.Contains("strafe") ||
               n.Contains("pet") || n.Contains("mochimaru") || n.Contains("turn") ||
               n.Contains("l45") || n.Contains("r45") || n.Contains("l90") || n.Contains("r90") ||
               n.Contains("l135") || n.Contains("r135") || n.Contains("_180") || n.Contains("180_") ||
               n.EndsWith("_b") || n.Contains("_b_") || n.EndsWith("_l") || n.Contains("_l_") ||
               n.EndsWith("_r") || n.Contains("_r_") || n.Contains("_bw"))
                return false;
            switch(preset)
            {
                case TestMotionPreset.Walk:
                    return (n.Contains("walk") || n.Contains("歩")) &&
                           !n.Contains("crouch") && !n.Contains("prone") && !n.Contains("crawl") &&
                           !n.Contains("vrlow") && !n.Contains("_low") && !n.Contains("low_") &&
                           !n.Contains("squat") && !n.Contains("sneak") && !n.Contains("sit");
                case TestMotionPreset.Run:
                    return (n.Contains("run") || n.Contains("sprint") || n.Contains("jog") || n.Contains("走")) &&
                           !n.Contains("crouch") && !n.Contains("prone") && !n.Contains("crawl") &&
                           !n.Contains("vrlow") && !n.Contains("_low") && !n.Contains("low_") &&
                           !n.Contains("squat") && !n.Contains("sneak") && !n.Contains("sit");
                case TestMotionPreset.CrouchWalk:
                    return (n.Contains("crouch") && n.Contains("walk")) || n.Contains("crouchwalk") || n.Contains("しゃがみ歩");
                default:
                    return false;
            }
        }

        static int ScoreLocomotionClip(AnimationClip clip,TestMotionPreset preset)
        {
            if(!clip)return int.MinValue;
            string n=clip.name.ToLowerInvariant();
            int score=0;
            if(n=="walk" || n=="run" || n=="crouchwalk")score+=80;
            if(n.Contains("forward") || n.Contains("_fwd") || n.Contains("fwd_") || n.Contains("front") ||
               n.EndsWith("_f") || n.Contains("_f_") || n.Contains("_f0") || n.Contains("straight"))
                score+=50;
            if(n.Contains("stand") || n.Contains("normal"))score+=25;
            if(n.Contains("armlock") || n.Contains("lock"))score-=35;
            if(n.Contains("half") || n.Contains("low") || n.Contains("vr") || n.Contains("start") || n.Contains("stop") || n.Contains("end"))
                score-=25;
            if(clip.length>=0.4f && clip.length<=3.5f)score+=20;
            score-=Mathf.Min(30,n.Length/2);
            return score;
        }

        static void CollectClipsFromMotion(Motion motion,List<AnimationClip> dst,HashSet<Object> visited)
        {
            if(!motion || !visited.Add(motion))return;
            if(motion is AnimationClip ac){ dst.Add(ac); return; }
            if(motion is UnityEditor.Animations.BlendTree bt)
            {
                foreach(var ch in bt.children)CollectClipsFromMotion(ch.motion,dst,visited);
            }
        }

        static AnimationClip FindAvatarBaseLocomotionClip(GameObject avatar,TestMotionPreset preset)
        {
            if(!avatar || Gate.Avatar==null)return null;
            var desc=avatar.GetComponent(Gate.Avatar);
            if(!desc)return null;
            var layersField=desc.GetType().GetField("baseAnimationLayers",BindingFlags.Public|BindingFlags.Instance);
            if(!(layersField?.GetValue(desc) is IEnumerable layers))return null;
            var clips=new List<AnimationClip>();
            var visited=new HashSet<Object>();
            foreach(var layer in layers)
            {
                if(layer==null)continue;
                var lt=layer.GetType();
                string typeStr=lt.GetField("type")?.GetValue(layer)?.ToString() ?? "";
                if(!typeStr.Equals("Base",StringComparison.OrdinalIgnoreCase) && !typeStr.Equals("Locomotion",StringComparison.OrdinalIgnoreCase))continue;
                var ctrl=lt.GetField("animatorController")?.GetValue(layer) as UnityEditor.Animations.AnimatorController;
                if(!ctrl)continue;
                foreach(var l in ctrl.layers)
                {
                    if(l?.stateMachine==null)continue;
                    foreach(var st in l.stateMachine.states)
                        CollectClipsFromMotion(st.state?.motion,clips,visited);
                }
            }
            return clips
                .Where(c=>IsRealLocomotionClip(c) && MatchesPresetName(c.name,preset))
                .OrderByDescending(c=>ScoreLocomotionClip(c,preset))
                .FirstOrDefault();
        }

        static AnimationClip FindProjectLocomotionClip(TestMotionPreset preset)
        {
            string[] guids=AssetDatabase.FindAssets("t:AnimationClip",new[]{"Assets"});
            AnimationClip best=null;
            int bestScore=int.MinValue;
            foreach(var g in guids)
            {
                string path=AssetDatabase.GUIDToAssetPath(g);
                if(string.IsNullOrEmpty(path))continue;
                string low=path.ToLowerInvariant();
                if(low.Contains("proxyanim") || low.Contains("/pet/") || low.Contains("mochimaru"))continue;
                string fn=System.IO.Path.GetFileNameWithoutExtension(path);
                if(!MatchesPresetName(fn,preset))continue;
                var clip=AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if(!clip || !clip.isHumanMotion || !IsRealLocomotionClip(clip))continue;
                int sc=ScoreLocomotionClip(clip,preset);
                if(sc>bestScore){ bestScore=sc; best=clip; }
            }
            return best;
        }

        static AnimationClip ResolveLocomotionClip(GameObject avatar,TestMotionPreset preset,out string sourceLabel,out bool applyFootIk)
        {
            applyFootIk=false;
            var custom=GetOverrideClip(preset);
            if(custom && IsRealLocomotionClip(custom))
            {
                sourceLabel="指定クリップ: "+custom.name;
                return MakeLoopingClone(custom);
            }
            var fromAvatar=FindAvatarBaseLocomotionClip(avatar,preset);
            if(fromAvatar)
            {
                sourceLabel="アバター設定: "+fromAvatar.name;
                return MakeLoopingClone(fromAvatar);
            }
            var fromProj=FindProjectLocomotionClip(preset);
            if(fromProj)
            {
                sourceLabel="プロジェクト内: "+fromProj.name;
                return MakeLoopingClone(fromProj);
            }
            sourceLabel="標準ループ（アバター側はVRChat標準プロキシのため代用）";
            if(preset==TestMotionPreset.Walk)return GetWalkClip();
            if(preset==TestMotionPreset.Run)return GetRunClip();
            return GetCrouchWalkClip();
        }

        static AnimationClip CreateLoopClip(string name)
        {
            var c=new AnimationClip{name=name,wrapMode=WrapMode.Loop};
            var settings=AnimationUtility.GetAnimationClipSettings(c);
            settings.loopTime=true;
            AnimationUtility.SetAnimationClipSettings(c,settings);
            return c;
        }

        static AnimationClip GetWalkClip()
        {
            if(_walkClip)return _walkClip;
            var c=CreateLoopClip("MeroPM_WalkLoop");
            // 1.10s forward in-place walk cycle calibrated to Unity Humanoid muscle range (smaller UpperLeg = forward swing, larger = rear push)
            float d=1.10f, q1=0.275f, h=0.55f, q3=0.825f;
            AddFlatRoot(c,d,(0f,0.95f),(q1,0.98f),(h,0.95f),(q3,0.98f),(d,0.95f));
            // Legs (opposite phase: 0.74 rear push -> q1 knee-bent swing forward -> 0.28 front strike -> q3 stance back)
            AddLoopCurve(c,"Right Upper Leg Front-Back",(0f,0.74f),(q1,0.38f),(h,0.28f),(q3,0.54f),(d,0.74f));
            AddLoopCurve(c,"Left Upper Leg Front-Back",(0f,0.28f),(q1,0.54f),(h,0.74f),(q3,0.38f),(d,0.28f));
            AddLoopCurve(c,"Right Lower Leg Stretch",(0f,0.90f),(q1,0.35f),(h,1.02f),(q3,0.96f),(d,0.90f));
            AddLoopCurve(c,"Left Lower Leg Stretch",(0f,1.02f),(q1,0.96f),(h,0.90f),(q3,0.35f),(d,1.02f));
            AddLoopCurve(c,"Right Foot Up-Down",(0f,-0.18f),(q1,0.02f),(h,0.14f),(q3,0.00f),(d,-0.18f));
            AddLoopCurve(c,"Left Foot Up-Down",(0f,0.14f),(q1,0.00f),(h,-0.18f),(q3,0.02f),(d,0.14f));
            AddLoopCurve(c,"Left Upper Leg In-Out",(0f,-0.04f),(d,-0.04f));
            AddLoopCurve(c,"Right Upper Leg In-Out",(0f,-0.04f),(d,-0.04f));
            // Arms (natural counter-swing matching forward walk)
            AddLoopCurve(c,"Left Arm Down-Up",(0f,-0.56f),(d,-0.56f));
            AddLoopCurve(c,"Right Arm Down-Up",(0f,-0.56f),(d,-0.56f));
            AddLoopCurve(c,"Left Arm Front-Back",(0f,0.34f),(q1,0.20f),(h,0.02f),(q3,0.16f),(d,0.34f));
            AddLoopCurve(c,"Right Arm Front-Back",(0f,0.02f),(q1,0.16f),(h,0.34f),(q3,0.20f),(d,0.02f));
            AddLoopCurve(c,"Left Forearm Stretch",(0f,0.72f),(q1,0.78f),(h,0.86f),(q3,0.78f),(d,0.72f));
            AddLoopCurve(c,"Right Forearm Stretch",(0f,0.86f),(q1,0.78f),(h,0.72f),(q3,0.78f),(d,0.86f));
            // Subtle torso counter-twist
            AddLoopCurve(c,"Spine Front-Back",(0f,0.02f),(d,0.02f));
            AddLoopCurve(c,"Spine Twist Left-Right",(0f,-0.08f),(q1,0f),(h,0.08f),(q3,0f),(d,-0.08f));
            AddLoopCurve(c,"Chest Twist Left-Right",(0f,-0.12f),(q1,0f),(h,0.12f),(q3,0f),(d,-0.12f));
            _walkClip=c;
            return _walkClip;
        }

        static AnimationClip GetRunClip()
        {
            if(_runClip)return _runClip;
            var c=CreateLoopClip("MeroPM_RunLoop");
            // 0.68s forward in-place run cycle calibrated to Unity Humanoid muscle range
            float d=0.68f, q1=0.17f, h=0.34f, q3=0.51f;
            AddFlatRoot(c,d,(0f,0.90f),(q1,1.02f),(h,0.90f),(q3,1.02f),(d,0.90f));
            // Legs: 0.86 rear push -> q1 high knee bend swinging forward -> 0.14 front strike -> q3 stance drive
            AddLoopCurve(c,"Right Upper Leg Front-Back",(0f,0.86f),(q1,0.34f),(h,0.14f),(q3,0.52f),(d,0.86f));
            AddLoopCurve(c,"Left Upper Leg Front-Back",(0f,0.14f),(q1,0.52f),(h,0.86f),(q3,0.34f),(d,0.14f));
            AddLoopCurve(c,"Right Lower Leg Stretch",(0f,0.62f),(q1,-0.32f),(h,0.82f),(q3,0.78f),(d,0.62f));
            AddLoopCurve(c,"Left Lower Leg Stretch",(0f,0.82f),(q1,0.78f),(h,0.62f),(q3,-0.32f),(d,0.82f));
            AddLoopCurve(c,"Right Foot Up-Down",(0f,-0.36f),(q1,0.08f),(h,0.22f),(q3,-0.05f),(d,-0.36f));
            AddLoopCurve(c,"Left Foot Up-Down",(0f,0.22f),(q1,-0.05f),(h,-0.36f),(q3,0.08f),(d,0.22f));
            AddLoopCurve(c,"Left Upper Leg In-Out",(0f,-0.05f),(d,-0.05f));
            AddLoopCurve(c,"Right Upper Leg In-Out",(0f,-0.05f),(d,-0.05f));
            // Bent arms pumping forward/back
            AddLoopCurve(c,"Left Arm Down-Up",(0f,-0.44f),(d,-0.44f));
            AddLoopCurve(c,"Right Arm Down-Up",(0f,-0.44f),(d,-0.44f));
            AddLoopCurve(c,"Left Arm Front-Back",(0f,0.56f),(q1,0.18f),(h,-0.30f),(q3,0.18f),(d,0.56f));
            AddLoopCurve(c,"Right Arm Front-Back",(0f,-0.30f),(q1,0.18f),(h,0.56f),(q3,0.18f),(d,-0.30f));
            AddLoopCurve(c,"Left Forearm Stretch",(0f,0.08f),(q1,0.20f),(h,0.30f),(q3,0.20f),(d,0.08f));
            AddLoopCurve(c,"Right Forearm Stretch",(0f,0.30f),(q1,0.20f),(h,0.08f),(q3,0.20f),(d,0.30f));
            // Forward lean + torso counter-twist
            AddLoopCurve(c,"Spine Front-Back",(0f,-0.12f),(d,-0.12f));
            AddLoopCurve(c,"Chest Front-Back",(0f,-0.08f),(d,-0.08f));
            AddLoopCurve(c,"Spine Twist Left-Right",(0f,-0.16f),(q1,0f),(h,0.16f),(q3,0f),(d,-0.16f));
            AddLoopCurve(c,"Chest Twist Left-Right",(0f,-0.22f),(q1,0f),(h,0.22f),(q3,0f),(d,-0.22f));
            _runClip=c;
            return _runClip;
        }

        static AnimationClip GetCrouchWalkClip()
        {
            if(_crouchWalkClip)return _crouchWalkClip;
            var c=CreateLoopClip("MeroPM_CrouchWalkLoop");
            // 1.20s forward crouched walk cycle
            float d=1.20f, q1=0.30f, h=0.60f, q3=0.90f;
            AddFlatRoot(c,d,(0f,0.68f),(q1,0.72f),(h,0.68f),(q3,0.72f),(d,0.68f));
            AddLoopCurve(c,"Right Upper Leg Front-Back",(0f,0.64f),(q1,0.26f),(h,0.14f),(q3,0.42f),(d,0.64f));
            AddLoopCurve(c,"Left Upper Leg Front-Back",(0f,0.14f),(q1,0.42f),(h,0.64f),(q3,0.26f),(d,0.14f));
            AddLoopCurve(c,"Right Lower Leg Stretch",(0f,-0.08f),(q1,-0.34f),(h,0.08f),(q3,-0.02f),(d,-0.08f));
            AddLoopCurve(c,"Left Lower Leg Stretch",(0f,0.08f),(q1,-0.02f),(h,-0.08f),(q3,-0.34f),(d,0.08f));
            AddLoopCurve(c,"Right Foot Up-Down",(0f,0.12f),(q1,0.26f),(h,0.36f),(q3,0.24f),(d,0.12f));
            AddLoopCurve(c,"Left Foot Up-Down",(0f,0.36f),(q1,0.24f),(h,0.12f),(q3,0.26f),(d,0.36f));
            AddLoopCurve(c,"Left Upper Leg In-Out",(0f,-0.14f),(d,-0.14f));
            AddLoopCurve(c,"Right Upper Leg In-Out",(0f,-0.14f),(d,-0.14f));
            AddLoopCurve(c,"Spine Front-Back",(0f,-0.22f),(d,-0.22f));
            AddLoopCurve(c,"Chest Front-Back",(0f,-0.10f),(d,-0.10f));
            AddLoopCurve(c,"Left Arm Down-Up",(0f,-0.42f),(d,-0.42f));
            AddLoopCurve(c,"Right Arm Down-Up",(0f,-0.42f),(d,-0.42f));
            AddLoopCurve(c,"Left Arm Front-Back",(0f,0.28f),(q1,0.12f),(h,-0.08f),(q3,0.12f),(d,0.28f));
            AddLoopCurve(c,"Right Arm Front-Back",(0f,-0.08f),(q1,0.12f),(h,0.28f),(q3,0.12f),(d,-0.08f));
            AddLoopCurve(c,"Left Forearm Stretch",(0f,0.45f),(d,0.45f));
            AddLoopCurve(c,"Right Forearm Stretch",(0f,0.45f),(d,0.45f));
            _crouchWalkClip=c;
            return _crouchWalkClip;
        }

        static void AddLoopCurve(AnimationClip clip,string prop,params (float t,float v)[] keys)
        {
            var curve=new AnimationCurve();
            foreach(var (t,v) in keys)curve.AddKey(new Keyframe(t,v));
            for(int i=0;i<curve.length;i++)
                AnimationUtility.SetKeyLeftTangentMode(curve,i,AnimationUtility.TangentMode.Auto);
            clip.SetCurve("",typeof(Animator),prop,curve);
        }

        static void AddFlatRoot(AnimationClip clip,float duration,params (float t,float y)[] rootY)
        {
            AddLoopCurve(clip,"RootT.x",(0f,0f),(duration,0f));
            AddLoopCurve(clip,"RootT.y",rootY);
            AddLoopCurve(clip,"RootT.z",(0f,0f),(duration,0f));
            AddLoopCurve(clip,"RootQ.x",(0f,0f),(duration,0f));
            AddLoopCurve(clip,"RootQ.y",(0f,0f),(duration,0f));
            AddLoopCurve(clip,"RootQ.z",(0f,0f),(duration,0f));
            AddLoopCurve(clip,"RootQ.w",(0f,1f),(duration,1f));
        }

        static AnimationClip GetSquatClip()
        {
            if(_squatClip)return _squatClip;
            var c=CreateLoopClip("MeroPM_Squat");
            // 2.80s slow smooth squat ("1, 2 down -> 3, 4 up"); feet pinned to floor by MeroPM_FootLockIK
            const float d=2.80f, b1=1.25f, b2=1.55f;
            AddLoopCurve(c,"RootT.x",(0f,0f),(d,0f));
            AddLoopCurve(c,"RootT.y",(0f,0.95f),(b1,0.54f),(b2,0.54f),(d,0.95f));
            AddLoopCurve(c,"RootT.z",(0f,0f),(b1,-0.08f),(b2,-0.08f),(d,0f));
            AddLoopCurve(c,"RootQ.x",(0f,0f),(d,0f));
            AddLoopCurve(c,"RootQ.y",(0f,0f),(d,0f));
            AddLoopCurve(c,"RootQ.z",(0f,0f),(d,0f));
            AddLoopCurve(c,"RootQ.w",(0f,1f),(d,1f));

            // Base leg pose (refined precisely to ground by 2-bone LateUpdate FootLockIK)
            AddLoopCurve(c,"Left Upper Leg Front-Back",(0f,0.46f),(b1,-0.38f),(b2,-0.38f),(d,0.46f));
            AddLoopCurve(c,"Right Upper Leg Front-Back",(0f,0.46f),(b1,-0.38f),(b2,-0.38f),(d,0.46f));
            AddLoopCurve(c,"Left Upper Leg In-Out",(0f,-0.22f),(b1,-0.28f),(b2,-0.28f),(d,-0.22f));
            AddLoopCurve(c,"Right Upper Leg In-Out",(0f,-0.22f),(b1,-0.28f),(b2,-0.28f),(d,-0.22f));
            AddLoopCurve(c,"Left Lower Leg Stretch",(0f,1.00f),(b1,-0.30f),(b2,-0.30f),(d,1.00f));
            AddLoopCurve(c,"Right Lower Leg Stretch",(0f,1.00f),(b1,-0.30f),(b2,-0.30f),(d,1.00f));
            AddLoopCurve(c,"Left Foot Up-Down",(0f,0.00f),(b1,0.45f),(b2,0.45f),(d,0.00f));
            AddLoopCurve(c,"Right Foot Up-Down",(0f,0.00f),(b1,0.45f),(b2,0.45f),(d,0.00f));

            // Torso: slight forward lean at hips while keeping upper back straight (not hunched)
            AddLoopCurve(c,"Spine Front-Back",(0f,0.02f),(b1,-0.20f),(b2,-0.20f),(d,0.02f));
            AddLoopCurve(c,"Chest Front-Back",(0f,0.02f),(b1,0.06f),(b2,0.06f),(d,0.02f));

            // Arms: relaxed at sides / lightly bent in front of chest for balance
            AddLoopCurve(c,"Left Arm Down-Up",(0f,-0.52f),(b1,-0.22f),(b2,-0.22f),(d,-0.52f));
            AddLoopCurve(c,"Right Arm Down-Up",(0f,-0.52f),(b1,-0.22f),(b2,-0.22f),(d,-0.52f));
            AddLoopCurve(c,"Left Arm Front-Back",(0f,0.08f),(b1,-0.24f),(b2,-0.24f),(d,0.08f));
            AddLoopCurve(c,"Right Arm Front-Back",(0f,0.08f),(b1,-0.24f),(b2,-0.24f),(d,0.08f));
            AddLoopCurve(c,"Left Forearm Stretch",(0f,0.75f),(b1,0.42f),(b2,0.42f),(d,0.75f));
            AddLoopCurve(c,"Right Forearm Stretch",(0f,0.75f),(b1,0.42f),(b2,0.42f),(d,0.75f));

            _squatClip=c;
            return _squatClip;
        }

        static AnimationClip GetTwistClip()
        {
            if(_twistClip)return _twistClip;
            var c=CreateLoopClip("MeroPM_TwistExercise");
            // 2.60s radio-calisthenics style upper-body twist; feet pinned to floor by MeroPM_FootLockIK
            const float d=2.60f, q1=0.65f, h=1.30f, q3=1.95f;
            AddFlatRoot(c,d,(0f,0.95f),(d,0.95f));

            // Lower body locked straight & wider shoulder stance facing forward
            AddLoopCurve(c,"Left Upper Leg Front-Back",(0f,0.46f),(d,0.46f));
            AddLoopCurve(c,"Right Upper Leg Front-Back",(0f,0.46f),(d,0.46f));
            AddLoopCurve(c,"Left Upper Leg In-Out",(0f,-0.22f),(d,-0.22f));
            AddLoopCurve(c,"Right Upper Leg In-Out",(0f,-0.22f),(d,-0.22f));
            AddLoopCurve(c,"Left Lower Leg Stretch",(0f,1.00f),(d,1.00f));
            AddLoopCurve(c,"Right Lower Leg Stretch",(0f,1.00f),(d,1.00f));
            AddLoopCurve(c,"Left Foot Up-Down",(0f,0.00f),(d,0.00f));
            AddLoopCurve(c,"Right Foot Up-Down",(0f,0.00f),(d,0.00f));

            // Upper body smooth left -> center -> right -> center twist
            AddLoopCurve(c,"Spine Front-Back",(0f,0.02f),(d,0.02f));
            AddLoopCurve(c,"Spine Twist Left-Right",(0f,0f),(q1,-0.75f),(h,0f),(q3,0.75f),(d,0f));
            AddLoopCurve(c,"Chest Twist Left-Right",(0f,0f),(q1,-0.90f),(h,0f),(q3,0.90f),(d,0f));
            AddLoopCurve(c,"UpperChest Twist Left-Right",(0f,0f),(q1,-0.75f),(h,0f),(q3,0.75f),(d,0f));
            AddLoopCurve(c,"Head Turn Left-Right",(0f,0f),(q1,-0.55f),(h,0f),(q3,0.55f),(d,0f));

            // Arms relaxed at sides / lightly bent in front of chest (follows torso naturally without flailing)
            AddLoopCurve(c,"Left Arm Down-Up",(0f,-0.50f),(d,-0.50f));
            AddLoopCurve(c,"Right Arm Down-Up",(0f,-0.50f),(d,-0.50f));
            AddLoopCurve(c,"Left Arm Front-Back",(0f,0.05f),(d,0.05f));
            AddLoopCurve(c,"Right Arm Front-Back",(0f,0.05f),(d,0.05f));
            AddLoopCurve(c,"Left Forearm Stretch",(0f,0.42f),(d,0.42f));
            AddLoopCurve(c,"Right Forearm Stretch",(0f,0.42f),(d,0.42f));

            _twistClip=c;
            return _twistClip;
        }

        static void OnUpdate()
        {
            if(!EditorApplication.isPlaying)
            {
                StopJumpPhysics();
                StopCustomClip();
                RestoreRootMotion();
                _turntable=false;
                _current=TestMotionPreset.Idle;
                _loopHooked=false;
                EditorApplication.update-=OnUpdate;
                return;
            }

            if(_jumpPhysicsActive)
            {
                var av=_jumpAvatar ? _jumpAvatar : GetControlledAvatar();
                if(av)
                {
                    const float cycle=1.80f;
                    const float prepEnd=0.20f;
                    const float airDur=0.95f;
                    const float airEnd=prepEnd+airDur;
                    const float jumpHeight=1.05f;

                    float dt=Mathf.Clamp(Time.unscaledDeltaTime,0f,0.05f)*_motionSpeed;
                    _jumpPhase=(_jumpPhase+dt)%cycle;

                    float yOffset=0f;
                    if(_jumpPhase>=prepEnd && _jumpPhase<airEnd)
                    {
                        float u=(_jumpPhase-prepEnd)/airDur; // 0..1
                        yOffset=4f*jumpHeight*u*(1f-u);
                        float vy=(4f*jumpHeight/airDur)*(1f-2f*u);
                        SetParamFloat("Grounded",0f);
                        SetParamFloat("VelocityY",vy);
                    }
                    else
                    {
                        yOffset=0f;
                        SetParamFloat("Grounded",1f);
                        SetParamFloat("VelocityY",0f);
                    }
                    var p=av.transform.position;
                    av.transform.position=new Vector3(p.x,_jumpBaseY+yOffset,p.z);
                }
            }

            if(_turntable)
            {
                var avatar=GetControlledAvatar();
                if(avatar)avatar.transform.Rotate(Vector3.up,_turnSpeed*Time.unscaledDeltaTime,Space.World);
            }
        }

        static Component FindGestureManager()
        {
            var gmType=BasicAvatarCore.FindType(GmTypeName);
            if(gmType==null)return null;
            var active=SceneManager.GetActiveScene();
            if(!active.IsValid() || !active.isLoaded)return null;
            foreach(var root in active.GetRootGameObjects())
            {
                var c=root.GetComponentInChildren(gmType,true);
                if(c)return c;
            }
            return null;
        }

        static double _lastInitAttempt;

        static object GetModule(out Component gm)
        {
            gm=FindGestureManager();
            if(!gm)return null;
            var f=gm.GetType().GetField("Module",BindingFlags.Public|BindingFlags.Instance);
            var mod=f?.GetValue(gm);
            if(mod==null && EditorApplication.isPlaying && EditorApplication.timeSinceStartup-_lastInitAttempt>0.5)
            {
                _lastInitAttempt=EditorApplication.timeSinceStartup;
                TryAutoInitModule(gm);
                mod=f?.GetValue(gm);
            }
            return mod;
        }

        static void TryAutoInitModule(Component gm)
        {
            if(!gm || Gate.Avatar==null)return;
            try
            {
                var helperType=BasicAvatarCore.FindType("BlackStartX.GestureManager.Editor.Modules.ModuleHelper");
                if(helperType==null)return;
                var active=SceneManager.GetActiveScene();
                if(!active.IsValid() || !active.isLoaded)return;
                Component desc=active.GetRootGameObjects()
                    .Where(g=>g && g.activeInHierarchy)
                    .Select(g=>g.GetComponent(Gate.Avatar))
                    .FirstOrDefault(d=>d);
                if(!desc)return;
                MethodInfo getMod=null;
                foreach(var m in helperType.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static))
                {
                    if(m.Name!="GetModuleFor")continue;
                    var ps=m.GetParameters();
                    if(ps.Length==1 && ps[0].ParameterType.IsInstanceOfType(desc)){ getMod=m; break; }
                }
                if(getMod==null)return;
                var mod=getMod.Invoke(null,new object[]{desc});
                if(mod==null)return;
                var setMod=gm.GetType().GetMethod("SetModule",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
                setMod?.Invoke(gm,new object[]{mod});
            }
            catch(Exception ex)
            {
                Debug.LogWarning("[MeroTools ProjectManager] GestureManager自動起動: "+ex.GetBaseException().Message);
            }
        }

        internal static GameObject GetControlledAvatar()
        {
            var module=GetModule(out _);
            if(module==null)return null;
            var prop=module.GetType().GetProperty("Avatar",BindingFlags.Public|BindingFlags.Instance);
            if(prop!=null)return prop.GetValue(module) as GameObject;
            var field=module.GetType().GetField("Avatar",BindingFlags.Public|BindingFlags.Instance);
            return field?.GetValue(module) as GameObject;
        }

        internal static bool HasActiveGestureManagerModule() => GetModule(out _)!=null;

        static bool InvokeParamSet(object param,object module,float value)
        {
            if(param==null || module==null)return false;
            foreach(var m in param.GetType().GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance))
            {
                if(m.Name!="Set")continue;
                var ps=m.GetParameters();
                if(ps.Length<2 || !ps[0].ParameterType.IsInstanceOfType(module))continue;
                if(ps[1].ParameterType==typeof(float))
                {
                    var args=new object[ps.Length];
                    args[0]=module;args[1]=value;
                    for(int i=2;i<ps.Length;i++)args[i]=ps[i].HasDefaultValue?ps[i].DefaultValue:null;
                    m.Invoke(param,args);
                    return true;
                }
            }
            return false;
        }

        static float ReadParamFloat(object param)
        {
            if(param==null)return 0f;
            var m=param.GetType().GetMethod("FloatValue",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance,null,Type.EmptyTypes,null);
            if(m!=null && m.ReturnType==typeof(float))return (float)m.Invoke(param,null);
            var f=param.GetType().GetField("_value",BindingFlags.NonPublic|BindingFlags.Instance);
            if(f!=null && f.FieldType==typeof(float))return (float)f.GetValue(param);
            return 0f;
        }

        internal static float GetParamFloat(string name)
        {
            if(string.IsNullOrEmpty(name))return 0f;
            var module=GetModule(out _);
            if(module==null)return 0f;
            var paramsField=module.GetType().GetField("Params",BindingFlags.Public|BindingFlags.Instance);
            if(paramsField?.GetValue(module) is IDictionary dict && dict.Contains(name))
                return ReadParamFloat(dict[name]);
            return 0f;
        }

        internal static void SetParamFloat(string name,float value)
        {
            if(string.IsNullOrEmpty(name))return;
            var module=GetModule(out _);
            if(module==null)return;
            var paramsField=module.GetType().GetField("Params",BindingFlags.Public|BindingFlags.Instance);
            if(paramsField?.GetValue(module) is IDictionary dict && dict.Contains(name))
                InvokeParamSet(dict[name],module,value);
        }

        static void SetSpecialBool(object module,string fieldName,bool value)
        {
            if(module==null)return;
            var field=module.GetType().GetField(fieldName,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            InvokeParamSet(field?.GetValue(module),module,value?1f:0f);
        }

        internal static Object GetRootExpressionsMenu()
        {
            var module=GetModule(out _);
            if(module==null)return null;
            var descField=module.GetType().GetField("AvatarDescriptor",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            var desc=descField?.GetValue(module) as Component;
            if(!desc)
            {
                var av=GetControlledAvatar();
                if(av && Gate.Avatar!=null)desc=av.GetComponent(Gate.Avatar);
            }
            if(!desc)return null;
            var menuField=desc.GetType().GetField("expressionsMenu",BindingFlags.Public|BindingFlags.Instance);
            return menuField?.GetValue(desc) as Object;
        }

        internal static List<ExControlItem> ReadControls(Object menuObj)
        {
            var list=new List<ExControlItem>();
            if(!menuObj)return list;
            var controlsField=menuObj.GetType().GetField("controls",BindingFlags.Public|BindingFlags.Instance);
            if(!(controlsField?.GetValue(menuObj) is IEnumerable controls))return list;
            foreach(var c in controls)
            {
                if(c==null)continue;
                var ct=c.GetType();
                string name=ct.GetField("name")?.GetValue(c) as string ?? "";
                var icon=ct.GetField("icon")?.GetValue(c) as Texture2D;
                string typeName=ct.GetField("type")?.GetValue(c)?.ToString() ?? "";
                var paramObj=ct.GetField("parameter")?.GetValue(c);
                string paramName=paramObj?.GetType().GetField("name")?.GetValue(paramObj) as string ?? "";
                float val=0f;
                var valObj=ct.GetField("value")?.GetValue(c);
                if(valObj is float fv)val=fv;
                var subMenu=ct.GetField("subMenu")?.GetValue(c) as Object;

                var subList=new List<string>();
                if(ct.GetField("subParameters")?.GetValue(c) is IEnumerable sp)
                {
                    foreach(var p in sp)
                    {
                        string pn=p?.GetType().GetField("name")?.GetValue(p) as string ?? "";
                        subList.Add(pn);
                    }
                }

                list.Add(new ExControlItem
                {
                    name=string.IsNullOrEmpty(name)?"(無題)":name,
                    icon=icon,
                    typeName=typeName,
                    paramName=paramName,
                    value=val,
                    subMenu=subMenu,
                    subParams=subList.ToArray()
                });
            }
            return list;
        }

        const string PlayT0Key="MeroTools.PM.PlayT0";
        const string PlayT1Key="MeroTools.PM.PlayT1";
        const string PlayT2Key="MeroTools.PM.PlayT2";

        internal static void OnPlayModeStateForTimer(PlayModeStateChange state)
        {
            long now=DateTime.UtcNow.Ticks;
            if(state==PlayModeStateChange.ExitingEditMode)
            {
                if(!TryReadTicks(PlayT0Key,out long t0) || TimeSpan.FromTicks(now-t0).TotalSeconds>3.0)
                    SessionState.SetString(PlayT0Key,now.ToString());
                SessionState.EraseString(PlayT1Key);
                SessionState.EraseString(PlayT2Key);
            }
            else if(state==PlayModeStateChange.EnteredPlayMode)
            {
                SessionState.SetString(PlayT1Key,now.ToString());
            }
            else if(state==PlayModeStateChange.EnteredEditMode)
            {
                SessionState.EraseString(PlayT0Key);
                SessionState.EraseString(PlayT1Key);
                SessionState.EraseString(PlayT2Key);
            }
        }

        internal static void MarkPlayAvatarReady()
        {
            if(string.IsNullOrEmpty(SessionState.GetString(PlayT2Key,"")))
                SessionState.SetString(PlayT2Key,DateTime.UtcNow.Ticks.ToString());
        }

        static bool TryReadTicks(string key,out long ticks)
            => long.TryParse(SessionState.GetString(key,""),out ticks) && ticks>0;

        internal static string GetPlayStartupBreakdown()
        {
            if(!TryReadTicks(PlayT0Key,out long t0))return null;
            if(!TryReadTicks(PlayT1Key,out long t1))return null;
            if(!TryReadTicks(PlayT2Key,out long t2))t2=DateTime.UtcNow.Ticks;
            double unitySec=Math.Max(0.0,TimeSpan.FromTicks(t1-t0).TotalSeconds);
            double gmSec=Math.Max(0.0,TimeSpan.FromTicks(t2-t1).TotalSeconds);
            double totalSec=Math.Max(0.0,TimeSpan.FromTicks(t2-t0).TotalSeconds);
            if(totalSec>300.0)return null;
            return $"⏱ Play起動：合計 {totalSec:0.1}秒（Unity切替・NDMF {unitySec:0.1}秒 ／ GM準備 {gmSec:0.1}秒）";
        }

        internal static void StartPlayModeWithGestureManager()
        {
            if(EditorApplication.isPlaying)return;
            var gmType=BasicAvatarCore.FindType(GmTypeName);
            Gate.Need(gmType!=null,"GestureManager がこのプロジェクトに導入されていません。");
            var active=SceneManager.GetActiveScene();
            if(FindGestureManager()==null)
            {
                var gmGo=new GameObject("GestureManager");
                SceneManager.MoveGameObjectToScene(gmGo,active);
                gmGo.AddComponent(gmType);
                Undo.RegisterCreatedObjectUndo(gmGo,"Add GestureManager for Try-On");
            }
            SessionState.SetString(PlayT0Key,DateTime.UtcNow.Ticks.ToString());
            SessionState.EraseString(PlayT1Key);
            SessionState.EraseString(PlayT2Key);
            EditorApplication.isPlaying=true;
        }

        internal static void StopPlayMode()
        {
            StopJumpPhysics();
            StopCustomClip();
            RestoreRootMotion();
            Turntable=false;
            _hasTurnBaseRot=false;
            _turnBaseAvatar=null;
            _current=TestMotionPreset.Idle;
            EnsureUpdateHook();
            if(EditorApplication.isPlaying)EditorApplication.isPlaying=false;
        }

        internal static string ApplyPreset(TestMotionPreset preset)
        {
            Gate.Need(EditorApplication.isPlaying,"Playモード中に実行してください。");
            var module=GetModule(out _);
            Gate.Need(module!=null,"GestureManager のモジュールが起動していません。");
            var av=GetControlledAvatar();

            StopJumpPhysics();
            StopCustomClip();
            RestoreRootMotion();
            SetGmLayerWeight(module,"Base",1f);
            _current=preset;
            _loopStart=EditorApplication.timeSinceStartup;

            SetSpecialBool(module,"PoseT",false);
            SetSpecialBool(module,"PoseIK",false);
            SetParamFloat("VRCEmote",0f);
            SetParamFloat("AFK",0f);
            SetParamFloat("Seated",0f);
            SetParamFloat("InStation",0f);
            SetParamFloat("Grounded",1f);
            if(preset!=TestMotionPreset.Crouch && preset!=TestMotionPreset.Prone)
                SetParamFloat("Upright",1f);
            SetParamFloat("VelocityX",0f);
            SetParamFloat("VelocityY",0f);
            SetParamFloat("VelocityZ",0f);
            SetParamFloat("VelocityMagnitude",0f);
            SetParamFloat("AngularY",0f);
            _lastClipSource="";
            EnsureUpdateHook();

            switch(preset)
            {
                case TestMotionPreset.Idle: return "アイドル（立ち）へ切り替えました。";
                case TestMotionPreset.Walk:
                {
                    var clip=ResolveLocomotionClip(av,TestMotionPreset.Walk,out _lastClipSource,out bool ik);
                    PlayCustomClip(av,clip,ik);
                    return $"歩き続けるモーションを開始しました（{_lastClipSource}）。";
                }
                case TestMotionPreset.Run:
                {
                    var clip=ResolveLocomotionClip(av,TestMotionPreset.Run,out _lastClipSource,out bool ik);
                    PlayCustomClip(av,clip,ik);
                    return $"走り続けるモーションを開始しました（{_lastClipSource}）。";
                }
                case TestMotionPreset.Crouch:
                    SetParamFloat("Upright",0.58f);
                    return "しゃがみへ切り替えました（アバター標準コントローラー）。";
                case TestMotionPreset.CrouchWalk:
                {
                    var clip=ResolveLocomotionClip(av,TestMotionPreset.CrouchWalk,out _lastClipSource,out bool ik);
                    PlayCustomClip(av,clip,ik);
                    return $"しゃがみ歩き続けるモーションを開始しました（{_lastClipSource}）。";
                }
                case TestMotionPreset.Prone:
                    SetParamFloat("Upright",0.15f);
                    return "伏せへ切り替えました（アバター標準コントローラー）。";
                case TestMotionPreset.Sit:
                    SetParamFloat("Seated",1f);
                    SetParamFloat("InStation",1f);
                    return "座りへ切り替えました（アバター標準コントローラー）。";
                case TestMotionPreset.JumpLoop:
                    StartJumpPhysics(av);
                    return "ジャンプ＆落下着地ループを開始しました（座標が上下して揺れもの挙動を確認できます）。";
                case TestMotionPreset.SquatLoop:
                    PlayCustomClip(av,GetSquatClip(),false);
                    AttachFootLock(av,1.35f,true);
                    return "独自スクワットモーションを開始しました（足元を地面に固定）。";
                case TestMotionPreset.TwistLoop:
                    PlayCustomClip(av,GetTwistClip(),false);
                    AttachFootLock(av,1.35f,false);
                    return "独自・体ひねり体操モーションを開始しました（足元を地面に固定）。";
                case TestMotionPreset.Afk:
                    SetParamFloat("AFK",1f);
                    return "AFKへ切り替えました（アバター標準コントローラー）。";
                case TestMotionPreset.TPose:
                    SetSpecialBool(module,"PoseT",true);
                    return "Tポーズへ切り替えました。";
            }
            return "";
        }
    }

    [DefaultExecutionOrder(500)]
    internal sealed class MeroPM_FootLockIK : MonoBehaviour
    {
        Transform _root,_hips;
        Transform _lUp,_lLow,_lFoot;
        Transform _rUp,_rLow,_rFoot;
        float _l1,_l2,_r1,_r2,_legLen;
        Vector3 _lTargetLocal,_rTargetLocal;
        Quaternion _lFootRelRot,_rFootRelRot;
        bool _enableSquatHipDrop;
        float _squatPhase;
        bool _ready;

        internal void Initialize(Transform avatarRoot,Animator anim,float stanceMultiplier,bool enableSquatHipDrop)
        {
            _root=avatarRoot;
            _enableSquatHipDrop=enableSquatHipDrop;
            _squatPhase=0f;
            if(!_root || !anim || !anim.isHuman)return;
            _hips=anim.GetBoneTransform(HumanBodyBones.Hips);
            _lUp=anim.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            _lLow=anim.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            _lFoot=anim.GetBoneTransform(HumanBodyBones.LeftFoot);
            _rUp=anim.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            _rLow=anim.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            _rFoot=anim.GetBoneTransform(HumanBodyBones.RightFoot);
            if(!_lUp || !_lLow || !_lFoot || !_rUp || !_rLow || !_rFoot)return;

            _l1=Vector3.Distance(_lUp.position,_lLow.position);
            _l2=Vector3.Distance(_lLow.position,_lFoot.position);
            _r1=Vector3.Distance(_rUp.position,_rLow.position);
            _r2=Vector3.Distance(_rLow.position,_rFoot.position);
            if(_l1<0.01f || _l2<0.01f || _r1<0.01f || _r2<0.01f)return;

            Vector3 lfLoc=_root.InverseTransformPoint(_lFoot.position);
            Vector3 rfLoc=_root.InverseTransformPoint(_rFoot.position);
            float footY=Mathf.Clamp((lfLoc.y+rfLoc.y)*0.5f,0.02f,0.22f);
            float footZ=(lfLoc.z+rfLoc.z)*0.5f;
            float baseHalfX=Mathf.Max(0.08f,Mathf.Abs(rfLoc.x-lfLoc.x)*0.5f);
            _legLen=(_l1+_l2+_r1+_r2)*0.5f;
            float halfX=Mathf.Clamp(Mathf.Max(baseHalfX*stanceMultiplier,_legLen*0.23f),0.12f,_legLen*0.36f);

            _lTargetLocal=new Vector3(-halfX,footY,footZ);
            _rTargetLocal=new Vector3(halfX,footY,footZ);

            Quaternion invRoot=Quaternion.Inverse(_root.rotation);
            _lFootRelRot=invRoot*_lFoot.rotation;
            _rFootRelRot=invRoot*_rFoot.rotation;
            _ready=true;
        }

        void LateUpdate()
        {
            if(!_ready || !_root || !_lUp || !_rUp)return;
            if(_enableSquatHipDrop && _hips)
            {
                // Synchronize physical hip drop with 2.80s squat tempo ("1,2 down -> hold -> 3,4 up")
                const float d=2.80f, b1=1.25f, b2=1.55f;
                _squatPhase=(_squatPhase+Mathf.Clamp(Time.unscaledDeltaTime,0f,0.05f)*PlayModeMotionCheck.MotionSpeed)%d;
                float t;
                if(_squatPhase<b1) t=Mathf.SmoothStep(0f,1f,_squatPhase/b1);
                else if(_squatPhase<b2) t=1f;
                else t=Mathf.SmoothStep(1f,0f,(_squatPhase-b2)/(d-b2));

                float dropY=_legLen*0.42f*t;
                float backZ=_legLen*0.14f*t;
                _hips.position-=_root.up*dropY+_root.forward*backZ;
            }
            SolveLeg(_lUp,_lLow,_lFoot,_l1,_l2,_root.TransformPoint(_lTargetLocal),_root.rotation*_lFootRelRot,-0.25f);
            SolveLeg(_rUp,_rLow,_rFoot,_r1,_r2,_root.TransformPoint(_rTargetLocal),_root.rotation*_rFootRelRot,0.25f);
        }

        void SolveLeg(Transform upper,Transform lower,Transform foot,float len1,float len2,Vector3 targetPos,Quaternion footWorldRot,float outwardBias)
        {
            Vector3 hipPos=upper.position;
            Vector3 toTarget=targetPos-hipPos;
            float dist=toTarget.magnitude;
            if(dist<0.001f)return;

            float minDist=Mathf.Abs(len1-len2)+0.01f;
            float maxDist=(len1+len2)*0.996f;
            float clampedDist=Mathf.Clamp(dist,minDist,maxDist);
            Vector3 dir=toTarget/dist;

            // Cosine law for upper-leg bend angle
            float cosA=Mathf.Clamp((len1*len1+clampedDist*clampedDist-len2*len2)/(2f*len1*clampedDist),-1f,1f);
            float sinA=Mathf.Sqrt(Mathf.Max(0f,1f-cosA*cosA));

            // Knee pole points forward + slightly outward in avatar space
            Vector3 pole=_root.forward+_root.right*outwardBias;
            Vector3 bendDir=Vector3.ProjectOnPlane(pole,dir);
            if(bendDir.sqrMagnitude<1e-6f)bendDir=Vector3.ProjectOnPlane(_root.forward,dir);
            bendDir.Normalize();

            Vector3 desiredKnee=hipPos+dir*(len1*cosA)+bendDir*(len1*sinA);

            // Rotate upper leg so lower leg reaches desiredKnee
            Vector3 curUpperDir=(lower.position-hipPos).normalized;
            Vector3 newUpperDir=(desiredKnee-hipPos).normalized;
            if(curUpperDir.sqrMagnitude>1e-6f && newUpperDir.sqrMagnitude>1e-6f)
                upper.rotation=Quaternion.FromToRotation(curUpperDir,newUpperDir)*upper.rotation;

            // Rotate lower leg so foot reaches targetPos
            Vector3 curLowerDir=(foot.position-lower.position).normalized;
            Vector3 newLowerDir=(targetPos-lower.position).normalized;
            if(curLowerDir.sqrMagnitude>1e-6f && newLowerDir.sqrMagnitude>1e-6f)
                lower.rotation=Quaternion.FromToRotation(curLowerDir,newLowerDir)*lower.rotation;

            // Lock foot flat on the ground facing forward
            foot.rotation=footWorldRot;
        }
    }
}
