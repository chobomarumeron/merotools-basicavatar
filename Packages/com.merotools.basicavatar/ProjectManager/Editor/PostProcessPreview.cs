using System;
using System.Collections;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace MeroTools.ProjectManager
{
    internal enum PostProcessPreset
    {
        Off,
        StandardBloom,
        StrongBloom
    }

    /// <summary>
    /// Non-destructive Post Processing Stack v2 Bloom preview for checking
    /// white-out / emission blowup in Scene & Game views.
    /// Uses reflection only so projects without com.unity.postprocessing still compile cleanly.
    /// </summary>
    internal static class PostProcessPreview
    {
        const string LayerTypeName="UnityEngine.Rendering.PostProcessing.PostProcessLayer";
        const string VolumeTypeName="UnityEngine.Rendering.PostProcessing.PostProcessVolume";
        const string ProfileTypeName="UnityEngine.Rendering.PostProcessing.PostProcessProfile";
        const string ResourcesTypeName="UnityEngine.Rendering.PostProcessing.PostProcessResources";
        const string BloomTypeName="UnityEngine.Rendering.PostProcessing.Bloom";

        static PostProcessPreset _current=PostProcessPreset.Off;
        static float _bloomIntensity=3.5f;
        static float _bloomThreshold=1.0f;

        static GameObject _previewVolumeGo;
        static ScriptableObject _previewProfile;
        static GameObject _tempCamGo;
        static Component _addedLayer;
        static Component _existingLayer;
        static int _origLayerMask;
        static bool _origLayerEnabled;
        static bool _hasOrigLayerState;
        static bool _hookedCleanup;

        internal static PostProcessPreset Current => _current;
        internal static bool IsActive => _current!=PostProcessPreset.Off || _previewVolumeGo!=null;
        internal static float BloomIntensity => _bloomIntensity;
        internal static float BloomThreshold => _bloomThreshold;

        internal static bool IsInstalled()
        {
            return BasicAvatarCore.FindType(VolumeTypeName)!=null && BasicAvatarCore.FindType(LayerTypeName)!=null;
        }

        static void EnsureCleanupHooks()
        {
            if(_hookedCleanup)return;
            _hookedCleanup=true;
            AssemblyReloadEvents.beforeAssemblyReload+=Restore;
            EditorApplication.playModeStateChanged+=OnPlayModeChanged;
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if(state==PlayModeStateChange.ExitingEditMode || state==PlayModeStateChange.ExitingPlayMode)
                Restore();
        }

        internal static string ApplyPreset(PostProcessPreset preset)
        {
            if(preset==PostProcessPreset.Off)
            {
                Restore();
                return "Bloom確認をOFFにして元に戻しました。";
            }
            if(!IsInstalled())
                return "Post Processing パッケージ (com.unity.postprocessing) が未導入のため利用できません。";

            _current=preset;
            switch(preset)
            {
                case PostProcessPreset.StandardBloom:
                    _bloomIntensity=3.5f;
                    _bloomThreshold=1.0f;
                    break;
                case PostProcessPreset.StrongBloom:
                    _bloomIntensity=10.0f;
                    _bloomThreshold=0.85f;
                    break;
            }
            ApplyCurrentValues();
            return preset==PostProcessPreset.StrongBloom
                ? "強Bloomプレビューを適用しました（白飛び・発光しすぎを確認できます）。"
                : "標準Bloomプレビューを適用しました。";
        }

        internal static void UpdateSliders(float bloomIntensity,float bloomThreshold)
        {
            _bloomIntensity=Mathf.Clamp(bloomIntensity,0f,15f);
            _bloomThreshold=Mathf.Clamp(bloomThreshold,0.5f,1.5f);
            if(_current==PostProcessPreset.Off && _bloomIntensity>0.01f)
                _current=PostProcessPreset.StandardBloom;
            ApplyCurrentValues();
        }

        static void ApplyCurrentValues()
        {
            if(!IsInstalled())return;
            EnsureCleanupHooks();

            try
            {
                EnsurePreviewProfile();
                ConfigureProfile(_previewProfile);
                EnsurePreviewVolume();
                EnsurePreviewCameraAndLayer();
                EnableSceneViewPostProcessing();
                SceneView.RepaintAll();
            }
            catch(Exception ex)
            {
                Debug.LogWarning("[MeroTools ProjectManager] Bloomプレビュー適用失敗: "+ex.GetBaseException().Message);
            }
        }

        static void EnableSceneViewPostProcessing()
        {
            foreach(SceneView sv in SceneView.sceneViews)
            {
                if(!sv)continue;
                sv.sceneViewState.fxEnabled=true;
                sv.sceneViewState.showImageEffects=true;
                sv.sceneViewState.alwaysRefresh=true;
                if(sv.camera)sv.camera.allowHDR=true;
            }
        }

        static Object FindPostProcessResources()
        {
            var resType=BasicAvatarCore.FindType(ResourcesTypeName);
            if(resType==null)return null;
            var direct=AssetDatabase.LoadAssetAtPath("Packages/com.unity.postprocessing/PostProcessing/PostProcessResources.asset",resType);
            if(direct)return direct;
            var guids=AssetDatabase.FindAssets("t:PostProcessResources");
            foreach(var g in guids)
            {
                string path=AssetDatabase.GUIDToAssetPath(g);
                var obj=AssetDatabase.LoadAssetAtPath(path,resType);
                if(obj)return obj;
            }
            return null;
        }

        static void EnsurePreviewCameraAndLayer()
        {
            var layerType=BasicAvatarCore.FindType(LayerTypeName);
            if(layerType==null)return;
            var res=FindPostProcessResources();

            Camera cam=Camera.main;
            if(!cam)
            {
                foreach(var c in Object.FindObjectsOfType<Camera>())
                {
                    if(c && c.gameObject.activeInHierarchy && c.enabled){ cam=c; break; }
                }
            }
            if(!cam)
            {
                if(!_tempCamGo)
                {
                    _tempCamGo=new GameObject("MeroPM_PostProcessPreviewCamera");
                    _tempCamGo.hideFlags=HideFlags.HideAndDontSave;
                    _tempCamGo.tag="MainCamera";
                    cam=_tempCamGo.AddComponent<Camera>();
                    cam.enabled=true;
                    cam.allowHDR=true;
                    cam.clearFlags=CameraClearFlags.SolidColor;
                    cam.backgroundColor=new Color(0.14f,0.12f,0.18f,1f);
                    cam.transform.position=new Vector3(0f,1.05f,2.2f);
                    cam.transform.rotation=Quaternion.Euler(0f,180f,0f);
                }
                else cam=_tempCamGo.GetComponent<Camera>();
            }

            if(!cam)return;
            cam.allowHDR=true;

            var layer=cam.GetComponent(layerType);
            if(!layer)
            {
                layer=cam.gameObject.AddComponent(layerType);
                _addedLayer=layer;
            }
            else if(layer!=_addedLayer && !_hasOrigLayerState)
            {
                _existingLayer=layer;
                _hasOrigLayerState=true;
                var maskF=layerType.GetField("volumeLayer",BindingFlags.Public|BindingFlags.Instance);
                if(maskF?.GetValue(layer) is LayerMask lm)_origLayerMask=lm.value;
                if(layer is Behaviour b)_origLayerEnabled=b.enabled;
            }

            var initM=layerType.GetMethod("Init",BindingFlags.Public|BindingFlags.Instance);
            if(res!=null)initM?.Invoke(layer,new object[]{res});

            var volLayerField=layerType.GetField("volumeLayer",BindingFlags.Public|BindingFlags.Instance);
            if(volLayerField!=null)
            {
                LayerMask all=~0;
                volLayerField.SetValue(layer,all);
            }
            var triggerField=layerType.GetField("volumeTrigger",BindingFlags.Public|BindingFlags.Instance);
            if(triggerField!=null && triggerField.GetValue(layer)==null)
                triggerField.SetValue(layer,cam.transform);

            if(layer is Behaviour lb)
            {
                lb.enabled=false;
                lb.enabled=true;
            }
        }

        static void EnsurePreviewProfile()
        {
            var profType=BasicAvatarCore.FindType(ProfileTypeName);
            if(profType==null)return;
            if(!_previewProfile)
            {
                _previewProfile=ScriptableObject.CreateInstance(profType);
                _previewProfile.hideFlags=HideFlags.HideAndDontSave;
            }
        }

        static void EnsurePreviewVolume()
        {
            var volType=BasicAvatarCore.FindType(VolumeTypeName);
            if(volType==null || !_previewProfile)return;

            if(!_previewVolumeGo)
            {
                _previewVolumeGo=new GameObject("MeroPM_PostProcessPreviewVolume");
                _previewVolumeGo.hideFlags=HideFlags.HideAndDontSave;
                _previewVolumeGo.layer=0;
            }
            var vol=_previewVolumeGo.GetComponent(volType) ?? _previewVolumeGo.AddComponent(volType);

            volType.GetField("isGlobal",BindingFlags.Public|BindingFlags.Instance)?.SetValue(vol,true);
            volType.GetField("priority",BindingFlags.Public|BindingFlags.Instance)?.SetValue(vol,9999f);
            volType.GetField("weight",BindingFlags.Public|BindingFlags.Instance)?.SetValue(vol,1f);
            volType.GetField("sharedProfile",BindingFlags.Public|BindingFlags.Instance)?.SetValue(vol,_previewProfile);

            if(vol is Behaviour vb)
            {
                vb.enabled=false;
                vb.enabled=true;
            }
        }

        static void ConfigureProfile(ScriptableObject profile)
        {
            if(!profile)return;
            var bloomType=BasicAvatarCore.FindType(BloomTypeName);
            if(bloomType!=null)
            {
                var bloom=GetOrAddSetting(profile,bloomType);
                if(bloom!=null)
                {
                    bool on=_bloomIntensity>0.01f;
                    bloomType.GetField("active",BindingFlags.Public|BindingFlags.Instance)?.SetValue(bloom,on);
                    SetParam(bloom,"enabled",on);
                    SetParam(bloom,"intensity",_bloomIntensity);
                    SetParam(bloom,"threshold",_bloomThreshold);
                    SetParam(bloom,"softKnee",0.5f);
                    SetParam(bloom,"diffusion",7.0f);
                }
            }
            profile.GetType().GetField("isDirty",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.SetValue(profile,true);
        }

        static object GetOrAddSetting(ScriptableObject profile,Type settingType)
        {
            var pt=profile.GetType();
            var settingsField=pt.GetField("settings",BindingFlags.Public|BindingFlags.Instance);
            if(settingsField?.GetValue(profile) is IList list)
            {
                foreach(var s in list)
                    if(s!=null && settingType.IsInstanceOfType(s))return s;
            }
            var addM=pt.GetMethod("AddSettings",BindingFlags.Public|BindingFlags.Instance,null,new[]{typeof(Type)},null);
            return addM?.Invoke(profile,new object[]{settingType});
        }

        static void SetParam(object setting,string fieldName,object value)
        {
            if(setting==null)return;
            var f=setting.GetType().GetField(fieldName,BindingFlags.Public|BindingFlags.Instance);
            var param=f?.GetValue(setting);
            if(param==null)return;
            var pt=param.GetType();
            pt.GetField("overrideState",BindingFlags.Public|BindingFlags.Instance)?.SetValue(param,true);
            var valF=pt.GetField("value",BindingFlags.Public|BindingFlags.Instance);
            if(valF!=null && valF.FieldType.IsInstanceOfType(value))
                valF.SetValue(param,value);
        }

        internal static void Restore()
        {
            _current=PostProcessPreset.Off;
            if(_previewVolumeGo){ Object.DestroyImmediate(_previewVolumeGo); _previewVolumeGo=null; }
            if(_previewProfile){ Object.DestroyImmediate(_previewProfile); _previewProfile=null; }
            if(_addedLayer){ Object.DestroyImmediate(_addedLayer); _addedLayer=null; }
            if(_tempCamGo){ Object.DestroyImmediate(_tempCamGo); _tempCamGo=null; }
            if(_hasOrigLayerState && _existingLayer)
            {
                try
                {
                    var maskF=_existingLayer.GetType().GetField("volumeLayer",BindingFlags.Public|BindingFlags.Instance);
                    if(maskF!=null){ LayerMask lm=_origLayerMask; maskF.SetValue(_existingLayer,lm); }
                    if(_existingLayer is Behaviour b)b.enabled=_origLayerEnabled;
                }
                catch { }
            }
            _existingLayer=null;
            _hasOrigLayerState=false;
            SceneView.RepaintAll();
        }
    }
}
