using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;

namespace MeroTools.ProjectManager
{
    internal enum WorldLightPreset
    {
        Original,
        Daylight,
        DarkWorld,
        NeonNight,
        Backlight
    }

    internal static class LightingPreview
    {
        static bool _hasBackup;
        static WorldLightPreset _current=WorldLightPreset.Original;
        static Light _trackedLight;
        static Quaternion _origRot;
        static Color _origColor;
        static float _origIntensity;
        static bool _origEnabled;
        static LightShadows _origShadows;
        static float _origShadowStrength;
        static float _origShadowBias;
        static float _origShadowNormalBias;
        static bool _shadowOverridden;
        static bool _realTimeShadows;
        static AmbientMode _origAmbientMode;
        static Color _origAmbientLight;
        static float _origAmbientIntensity;
        static Light _tempFillLight;

        internal static WorldLightPreset Current => _current;
        internal static bool RealTimeShadows => _realTimeShadows;
        internal static bool IsModified => _hasBackup && (_current!=WorldLightPreset.Original || _shadowOverridden);

        static LightingPreview()
        {
            EditorApplication.playModeStateChanged+=state=>{
                if(state==PlayModeStateChange.ExitingPlayMode || state==PlayModeStateChange.EnteredEditMode)
                    Restore();
            };
        }

        static Light FindDirectionalLight()
        {
            var active=SceneManager.GetActiveScene();
            if(!active.IsValid() || !active.isLoaded)return null;
            return active.GetRootGameObjects()
                .SelectMany(g=>g.GetComponentsInChildren<Light>(true))
                .FirstOrDefault(l=>l && l.type==LightType.Directional && l!=_tempFillLight);
        }

        static void BackupIfNeeded()
        {
            if(_hasBackup)return;
            _trackedLight=FindDirectionalLight();
            if(_trackedLight)
            {
                _origRot=_trackedLight.transform.rotation;
                _origColor=_trackedLight.color;
                _origIntensity=_trackedLight.intensity;
                _origEnabled=_trackedLight.enabled;
                _origShadows=_trackedLight.shadows;
                _origShadowStrength=_trackedLight.shadowStrength;
                _origShadowBias=_trackedLight.shadowBias;
                _origShadowNormalBias=_trackedLight.shadowNormalBias;
            }
            _origAmbientMode=RenderSettings.ambientMode;
            _origAmbientLight=RenderSettings.ambientLight;
            _origAmbientIntensity=RenderSettings.ambientIntensity;
            _hasBackup=true;
        }

        static void ClearTempFill()
        {
            if(_tempFillLight)
            {
                UnityEngine.Object.DestroyImmediate(_tempFillLight.gameObject);
                _tempFillLight=null;
            }
        }

        static Light EnsurePreviewLight()
        {
            if(_trackedLight)return _trackedLight;
            if(!_tempFillLight)
            {
                var go=new GameObject("__MeroPM_PreviewLight"){hideFlags=HideFlags.HideAndDontSave};
                _tempFillLight=go.AddComponent<Light>();
                _tempFillLight.type=LightType.Directional;
            }
            return _tempFillLight;
        }

        internal static string SetRealTimeShadows(bool on)
        {
            BackupIfNeeded();
            var light=EnsurePreviewLight();
            light.enabled=true;
            _realTimeShadows=on;
            _shadowOverridden=true;
            if(on)
            {
                light.shadows=LightShadows.Soft;
                light.shadowStrength=0.82f;
                light.shadowBias=0.008f;
                light.shadowNormalBias=0.12f;
            }
            else
            {
                light.shadows=LightShadows.None;
            }
            SceneView.RepaintAll();
            return on
                ? "リアルタイム落ち影を ON にしました（前髪・まつげの影が顔や目に落ちないか確認できます）。"
                : "リアルタイム落ち影を OFF にしました。";
        }

        internal static string Apply(WorldLightPreset preset)
        {
            if(preset==WorldLightPreset.Original)return Restore();
            BackupIfNeeded();
            ClearTempFill();

            var light=EnsurePreviewLight();
            light.enabled=true;
            _current=preset;
            if(_shadowOverridden)
            {
                light.shadows=_realTimeShadows?LightShadows.Soft:LightShadows.None;
                if(_realTimeShadows){ light.shadowStrength=0.82f; light.shadowBias=0.008f; light.shadowNormalBias=0.12f; }
            }

            switch(preset)
            {
                case WorldLightPreset.Daylight:
                    light.transform.rotation=Quaternion.Euler(50f,-30f,0f);
                    light.color=new Color(1f,0.96f,0.88f,1f);
                    light.intensity=1.05f;
                    RenderSettings.ambientMode=AmbientMode.Flat;
                    RenderSettings.ambientLight=new Color(0.55f,0.58f,0.62f,1f);
                    SceneView.RepaintAll();
                    return "「標準（昼）」の照明プレビューに切り替えました。";

                case WorldLightPreset.DarkWorld:
                    light.transform.rotation=Quaternion.Euler(35f,-25f,0f);
                    light.color=new Color(0.75f,0.80f,0.95f,1f);
                    light.intensity=0.22f;
                    RenderSettings.ambientMode=AmbientMode.Flat;
                    RenderSettings.ambientLight=new Color(0.10f,0.11f,0.15f,1f);
                    SceneView.RepaintAll();
                    return "「暗いワールド」プレビューに切り替えました（白飛び・黒潰れを確認できます）。";

                case WorldLightPreset.NeonNight:
                    light.transform.rotation=Quaternion.Euler(25f,40f,0f);
                    light.color=new Color(0.95f,0.38f,0.78f,1f);
                    light.intensity=0.55f;
                    RenderSettings.ambientMode=AmbientMode.Flat;
                    RenderSettings.ambientLight=new Color(0.14f,0.16f,0.34f,1f);
                    SceneView.RepaintAll();
                    return "「ネオン（夜）」プレビューに切り替えました。";

                case WorldLightPreset.Backlight:
                    light.transform.rotation=Quaternion.Euler(20f,165f,0f);
                    light.color=new Color(1f,0.92f,0.82f,1f);
                    light.intensity=1.35f;
                    RenderSettings.ambientMode=AmbientMode.Flat;
                    RenderSettings.ambientLight=new Color(0.24f,0.25f,0.30f,1f);
                    SceneView.RepaintAll();
                    return "「逆光」プレビューに切り替えました（逆光・輪郭線を確認できます）。";
            }
            return "";
        }

        internal static string Restore()
        {
            ClearTempFill();
            if(_hasBackup)
            {
                if(_trackedLight)
                {
                    _trackedLight.transform.rotation=_origRot;
                    _trackedLight.color=_origColor;
                    _trackedLight.intensity=_origIntensity;
                    _trackedLight.enabled=_origEnabled;
                    _trackedLight.shadows=_origShadows;
                    _trackedLight.shadowStrength=_origShadowStrength;
                    _trackedLight.shadowBias=_origShadowBias;
                    _trackedLight.shadowNormalBias=_origShadowNormalBias;
                }
                RenderSettings.ambientMode=_origAmbientMode;
                RenderSettings.ambientLight=_origAmbientLight;
                RenderSettings.ambientIntensity=_origAmbientIntensity;
                _hasBackup=false;
                _shadowOverridden=false;
                _realTimeShadows=false;
                _trackedLight=null;
                SceneView.RepaintAll();
            }
            _current=WorldLightPreset.Original;
            return "シーン本来の照明へ戻しました。";
        }
    }
}
