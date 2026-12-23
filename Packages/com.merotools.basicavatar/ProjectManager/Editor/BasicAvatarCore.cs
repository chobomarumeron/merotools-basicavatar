using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    internal static class BasicAvatarCore
    {
        internal const string AnchorName="Anchor Object";
        internal const string FloorAdjusterName="床の位置に調整してね";
        const string LegacyAnchorName="[Anchor] Hips";
        const string LegacyFloorAdjusterName="FloorAdjuster";

        internal const int StepAnchor=0;
        internal const int StepMeshSettings=1;
        internal const int StepAAO=2;
        internal const int StepVRCFury=3;
        internal const int StepLAC=4;
        internal const int StepFloor=5;
        internal const int StepCount=6;

        const BindingFlags AllInst=BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string TMeshSettings="nadena.dev.modular_avatar.core.ModularAvatarMeshSettings";
        const string TFloorAdjuster="nadena.dev.modular_avatar.core.ModularAvatarFloorAdjuster";
        const string TAAO="Anatawa12.AvatarOptimizer.TraceAndOptimize";
        const string TFury="VF.Model.VRCFury";
        const string TFixWD="VF.Model.Feature.FixWriteDefaults";

        internal static Transform FindAnchor(GameObject root)=>
            root.transform.Find(AnchorName) ?? root.transform.Find(LegacyAnchorName);

        internal static Transform FindFloor(GameObject root)=>
            root.transform.Find(FloorAdjusterName) ?? root.transform.Find(LegacyFloorAdjusterName);

        internal static GameObject FindAvatarRoot(GameObject go)
        {
            if(!go)return null;
            var descType=FindType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if(descType!=null)
            {
                var d=go.GetComponentInParent(descType,true);
                if(d)return d.gameObject;
            }
            Transform t=go.transform;
            GameObject found=null;
            while(t)
            {
                var a=t.GetComponent<Animator>();
                if(a && a.isHuman)found=t.gameObject;
                t=t.parent;
            }
            if(found)return found;
            var child=go.GetComponentInChildren<Animator>(true);
            return child && child.isHuman?child.gameObject:null;
        }

        internal static Transform GetHips(GameObject root)
        {
            var animator=root.GetComponent<Animator>() ?? root.GetComponentInChildren<Animator>(true);
            return animator && animator.isHuman?animator.GetBoneTransform(HumanBodyBones.Hips):null;
        }

        internal static bool IsInstalled(int step)
        {
            switch(step)
            {
                case StepAnchor: return true;
                case StepMeshSettings: return FindType(TMeshSettings)!=null;
                case StepAAO: return FindType(TAAO)!=null;
                case StepVRCFury: return FindType(TFury)!=null && FindType(TFixWD)!=null;
                case StepLAC: return FindLacType()!=null || FindTextureBudgetType()!=null;
                case StepFloor: return FindType(TFloorAdjuster)!=null;
            }
            return false;
        }

        internal static bool IsPresent(GameObject root,int step)
        {
            if(!root)return false;
            switch(step)
            {
                case StepAnchor: return FindAnchor(root)!=null;
                case StepMeshSettings: { var t=FindType(TMeshSettings); return t!=null && root.GetComponent(t)!=null; }
                case StepAAO: { var t=FindType(TAAO); return t!=null && root.GetComponent(t)!=null; }
                case StepVRCFury:
                {
                    var t=FindType(TFury);
                    if(t==null)return false;
                    return root.GetComponents(t).Any(HasFixWD);
                }
                case StepLAC:
                {
                    var t=FindTextureBudgetType() ?? FindLacType();
                    return t!=null && root.GetComponent(t) is Behaviour c && c.enabled;
                }
                case StepFloor: return FindFloor(root)!=null;
            }
            return false;
        }

        internal static void Apply(GameObject root,bool[] enabled,Transform anchorBone,bool syncChildren,List<string> log)
        {
            var bone=anchorBone && anchorBone.IsChildOf(root.transform)?anchorBone:GetHips(root);
            if(!bone && (enabled[StepAnchor] || enabled[StepMeshSettings]))
            {
                log.Add("✘ アンカーの基準ボーンが見つかりません (Humanoid 設定を確認)");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools BasicAvatar Setup");
            int group=Undo.GetCurrentGroup();
            try
            {
                Transform anchor=null;
                if(enabled[StepAnchor] || enabled[StepMeshSettings])
                {
                    anchor=CreateAnchor(root,bone);
                    log.Add($"✔ {AnchorName} 作成/更新 (基準: {bone.name})");
                }
                if(enabled[StepMeshSettings])StepApplyMeshSettings(root,anchor,syncChildren,log);
                if(enabled[StepAAO])StepApplyAAO(root,log);
                if(enabled[StepVRCFury])StepApplyVRCFury(root,log);
                if(enabled[StepLAC])StepApplyLAC(root,log);
                if(enabled[StepFloor])StepApplyFloor(root,log);
            }
            catch(Exception e)
            {
                Debug.LogError("[MeroTools] BasicAvatar セットアップ中にエラー: "+e);
                log.Add("✘ 例外: "+e.Message);
            }
            finally { Undo.CollapseUndoOperations(group); }
            MarkDirty(root);
        }

        internal static void Remove(GameObject root,bool[] enabled,List<string> log)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools BasicAvatar Remove");
            int group=Undo.GetCurrentGroup();
            try
            {
                if(enabled[StepFloor])
                {
                    var t=FindFloor(root);
                    if(t)
                    {
                        var ft=FindType(TFloorAdjuster);
                        var c=ft!=null?t.GetComponent(ft):null;
                        if(t.childCount==0)Undo.DestroyObjectImmediate(t.gameObject);
                        else if(c)Undo.DestroyObjectImmediate(c);
                        log.Add("✔ FloorAdjuster 削除");
                    }
                }
                if(enabled[StepLAC])
                {
                    var budgetType=FindTextureBudgetType();
                    var lacType=FindLacType();
                    var c=budgetType!=null?root.GetComponent(budgetType):null;
                    if(!c && lacType!=null)c=root.GetComponent(lacType);
                    if(c){ Undo.DestroyObjectImmediate(c); log.Add("✔ テクスチャ圧縮コンポーネント削除"); }
                }
                if(enabled[StepVRCFury])
                {
                    int n=RemoveFixWD(root);
                    if(n>0)log.Add($"✔ VRCFury Fix Write Defaults 削除 ({n})");
                }
                if(enabled[StepAAO])
                {
                    var at=FindType(TAAO);
                    var c=at!=null?root.GetComponent(at):null;
                    if(c){ Undo.DestroyObjectImmediate(c); log.Add("✔ AAO Trace And Optimize 削除"); }
                }
                if(enabled[StepMeshSettings])
                {
                    var mt=FindType(TMeshSettings);
                    var c=mt!=null?root.GetComponent(mt):null;
                    if(c){ Undo.DestroyObjectImmediate(c); log.Add("✔ ルートの MA MeshSettings 削除"); }
                }
                if(enabled[StepAnchor])
                {
                    var a=FindAnchor(root);
                    if(a){ Undo.DestroyObjectImmediate(a.gameObject); log.Add("✔ Anchor Object 削除"); }
                }
                if(log.Count==0)log.Add("削除対象は見つかりませんでした");
            }
            catch(Exception e)
            {
                Debug.LogError("[MeroTools] BasicAvatar 削除中にエラー: "+e);
                log.Add("✘ 例外: "+e.Message);
            }
            finally { Undo.CollapseUndoOperations(group); }
            MarkDirty(root);
        }

        static void MarkDirty(GameObject root)
        {
            EditorUtility.SetDirty(root);
            if(root.scene.IsValid() && !Application.isPlaying)EditorSceneManager.MarkSceneDirty(root.scene);
        }

        static Transform CreateAnchor(GameObject root,Transform bone)
        {
            Transform anchor=FindAnchor(root);
            if(anchor && anchor.name!=AnchorName)
            {
                Undo.RecordObject(anchor.gameObject,"Rename Anchor");
                anchor.name=AnchorName;
            }
            if(!anchor)
            {
                var go=new GameObject(AnchorName);
                Undo.RegisterCreatedObjectUndo(go,"Create Hips Anchor");
                anchor=go.transform;
                anchor.SetParent(root.transform,false);
            }
            else Undo.RecordObject(anchor,"Update Hips Anchor");

            anchor.SetPositionAndRotation(bone.position,bone.rotation);
            anchor.localScale=Vector3.one;
            EditorUtility.SetDirty(anchor);
            return anchor;
        }

        static void StepApplyMeshSettings(GameObject root,Transform anchor,bool syncChildren,List<string> log)
        {
            var type=FindType(TMeshSettings);
            if(type==null){ log.Add("⚠ Modular Avatar 未導入: MeshSettings をスキップ"); return; }
            var rootComp=root.GetComponent(type) ?? Undo.AddComponent(root,type);
            ApplyMeshSettings(rootComp,root,anchor);
            log.Add($"✔ ルートの MA MeshSettings 設定 → {AnchorName}");
            if(syncChildren)
            {
                int n=SyncChildrenToRoot(root);
                log.Add(n>0?$"✔ 配下の MA MeshSettings {n} 個をルートに同期":"－ 配下に他の MA MeshSettings はありません");
            }
        }

        internal static int SyncChildrenToRoot(GameObject root)
        {
            var type=FindType(TMeshSettings);
            if(type==null)return -1;
            var rootComp=root.GetComponent(type);
            if(!rootComp)return -2;
            var children=root.GetComponentsInChildren(type,true).Where(c=>c!=rootComp).Distinct().ToList();
            if(children.Count==0)return 0;
            var src=new SerializedObject(rootComp);
            foreach(var child in children)CopyMeshSettings(src,child,root);
            MarkDirty(root);
            return children.Count;
        }

        static void CopyMeshSettings(SerializedObject src,Component dst,GameObject avatarRoot)
        {
            Undo.RecordObject(dst,"MeroTools Sync MeshSettings");
            src.Update();
            foreach(var name in new[]{"ProbeAnchor","RootBone"})
            {
                var pathProp=src.FindProperty(name+".referencePath");
                if(pathProp==null || string.IsNullOrEmpty(pathProp.stringValue))continue;
                var tr=avatarRoot.transform.Find(pathProp.stringValue);
                if(tr)CallReferenceSet(dst,name,tr.gameObject);
            }
            var so=new SerializedObject(dst);
            so.Update();
            foreach(var name in new[]{"InheritProbeAnchor","InheritBounds"})
            {
                var s=src.FindProperty(name);var d=so.FindProperty(name);
                if(s!=null && d!=null && s.propertyType==SerializedPropertyType.Enum)d.enumValueIndex=s.enumValueIndex;
            }
            foreach(var name in new[]{"ProbeAnchor","RootBone"})
            {
                var s=src.FindProperty(name);var d=so.FindProperty(name);
                if(s==null || d==null)continue;
                var sp=s.FindPropertyRelative("referencePath");var dp=d.FindPropertyRelative("referencePath");
                if(sp!=null && dp!=null)dp.stringValue=sp.stringValue;
                var so1=s.FindPropertyRelative("targetObject");var do1=d.FindPropertyRelative("targetObject");
                if(so1!=null && do1!=null)do1.objectReferenceValue=so1.objectReferenceValue;
            }
            var sb=src.FindProperty("Bounds");var db=so.FindProperty("Bounds");
            if(sb!=null && db!=null && sb.propertyType==SerializedPropertyType.Bounds)db.boundsValue=sb.boundsValue;
            so.ApplyModifiedProperties();
            if(PrefabUtility.IsPartOfPrefabInstance(dst))PrefabUtility.RecordPrefabInstancePropertyModifications(dst);
            EditorUtility.SetDirty(dst);
        }

        static void ApplyMeshSettings(Component comp,GameObject avatarRoot,Transform anchor)
        {
            Undo.RecordObject(comp,"MeroTools MeshSettings");
            string path=AnimationUtility.CalculateTransformPath(anchor,avatarRoot.transform);
            CallReferenceSet(comp,"ProbeAnchor",anchor.gameObject);
            CallReferenceSet(comp,"RootBone",anchor.gameObject);
            var bm=GetMember(comp.GetType(),"Bounds");
            if(bm!=null && GetValue(bm,comp) is Bounds b && b.size==Vector3.zero)
                SetValue(bm,comp,new Bounds(Vector3.zero,Vector3.one*2f));
            var so=new SerializedObject(comp);
            so.Update();
            SetEnumSet(so.FindProperty("InheritProbeAnchor"));
            SetEnumSet(so.FindProperty("InheritBounds"));
            SetRefProperty(so.FindProperty("ProbeAnchor"),path,anchor.gameObject);
            SetRefProperty(so.FindProperty("RootBone"),path,anchor.gameObject);
            var bp=so.FindProperty("Bounds");
            if(bp!=null && bp.propertyType==SerializedPropertyType.Bounds && bp.boundsValue.size==Vector3.zero)
                bp.boundsValue=new Bounds(Vector3.zero,Vector3.one*2f);
            so.ApplyModifiedProperties();
            if(PrefabUtility.IsPartOfPrefabInstance(comp))PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            EditorUtility.SetDirty(comp);
        }

        static void CallReferenceSet(Component comp,string memberName,GameObject target)
        {
            var member=GetMember(comp.GetType(),memberName);
            if(member==null)return;
            object refObj=GetValue(member,comp);
            if(refObj==null){ try{ refObj=Activator.CreateInstance(MemberType(member)); }catch{ return; } }
            var set=refObj.GetType().GetMethods(AllInst).FirstOrDefault(m=>
                m.Name=="Set" && m.GetParameters().Length==1 &&
                m.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(GameObject)));
            if(set!=null){ try{ set.Invoke(refObj,new object[]{target}); }catch{} }
            SetValue(member,comp,refObj);
        }

        static void SetEnumSet(SerializedProperty p)
        {
            if(p==null || p.propertyType!=SerializedPropertyType.Enum)return;
            int idx=Array.FindIndex(p.enumNames,n=>string.Equals(n,"Set",StringComparison.OrdinalIgnoreCase));
            p.enumValueIndex=idx>=0?idx:1;
        }

        static void SetRefProperty(SerializedProperty p,string path,GameObject target)
        {
            if(p==null)return;
            var pp=p.FindPropertyRelative("referencePath");
            if(pp!=null && pp.propertyType==SerializedPropertyType.String)pp.stringValue=path;
            var op=p.FindPropertyRelative("targetObject");
            if(op!=null && op.propertyType==SerializedPropertyType.ObjectReference)op.objectReferenceValue=target;
        }

        static void StepApplyAAO(GameObject root,List<string> log)
        {
            var type=FindType(TAAO);
            if(type==null){ log.Add("⚠ AAO 未導入: Trace And Optimize をスキップ"); return; }
            if(!root.GetComponent(type))Undo.AddComponent(root,type);
            log.Add("✔ AAO Trace And Optimize 追加");
        }

        static void StepApplyVRCFury(GameObject root,List<string> log)
        {
            var furyType=FindType(TFury);
            var fwdType=FindType(TFixWD);
            if(furyType==null || fwdType==null){ log.Add("⚠ VRCFury 未導入: Fix Write Defaults をスキップ"); return; }
            if(furyType.IsAbstract){ log.Add("✘ VF.Model.VRCFury が抽象クラスです"); return; }
            var comps=root.GetComponents(furyType);
            if(comps.Any(HasFixWD)){ log.Add("✔ VRCFury Fix Write Defaults は既に存在"); return; }
            Component target=comps.FirstOrDefault(IsFuryEmpty) ?? Undo.AddComponent(root,furyType);
            Undo.RecordObject(target,"MeroTools VRCFury FixWD");
            bool assigned=AssignFeatureSerialized(target,fwdType) || AssignFeatureReflection(target,furyType,fwdType);
            if(PrefabUtility.IsPartOfPrefabInstance(target))PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            EditorUtility.SetDirty(target);
            log.Add(assigned && HasFixWD(target)?"✔ VRCFury Fix Write Defaults (Auto) 追加":"✘ VRCFury Fix Write Defaults の書き込みに失敗");
        }

        static bool AssignFeatureSerialized(Component target,Type fwdType)
        {
            try
            {
                object feature=Activator.CreateInstance(fwdType);
                SetEnumByName(feature,"mode","Auto");
                var so=new SerializedObject(target);
                so.Update();
                var content=so.FindProperty("content") ?? so.FindProperty("config.features");
                if(content==null)return false;
                if(content.isArray && content.propertyType!=SerializedPropertyType.String)
                {
                    int i=content.arraySize;
                    content.InsertArrayElementAtIndex(i);
                    content.GetArrayElementAtIndex(i).managedReferenceValue=feature;
                }
                else if(content.propertyType==SerializedPropertyType.ManagedReference)
                    content.managedReferenceValue=feature;
                else return false;
                return so.ApplyModifiedProperties() || true;
            }
            catch{ return false; }
        }

        static bool AssignFeatureReflection(Component target,Type furyType,Type fwdType)
        {
            try
            {
                object feature=Activator.CreateInstance(fwdType);
                SetEnumByName(feature,"mode","Auto");
                var m=GetMember(furyType,"content");
                if(m==null)return false;
                var mt=MemberType(m);
                if(typeof(IList).IsAssignableFrom(mt))
                {
                    var cur=GetValue(m,target);
                    if(cur==null)
                    {
                        cur=Activator.CreateInstance(mt.IsInterface?typeof(List<>).MakeGenericType(mt.GetGenericArguments()[0]):mt);
                        SetValue(m,target,cur);
                    }
                    ((IList)cur).Add(feature);
                }
                else SetValue(m,target,feature);
                var so=new SerializedObject(target);so.Update();so.ApplyModifiedProperties();
                return true;
            }
            catch{ return false; }
        }

        static IEnumerable<SerializedProperty> FeatureProps(SerializedObject so)
        {
            var content=so.FindProperty("content") ?? so.FindProperty("config.features");
            if(content==null)yield break;
            if(content.isArray && content.propertyType!=SerializedPropertyType.String)
                for(int i=0;i<content.arraySize;i++)yield return content.GetArrayElementAtIndex(i);
            else yield return content;
        }

        static bool HasFixWD(Component fury)
        {
            if(!fury)return false;
            var so=new SerializedObject(fury);
            return FeatureProps(so).Any(p=>p.propertyType==SerializedPropertyType.ManagedReference && (p.managedReferenceFullTypename??"").Contains(TFixWD));
        }

        static bool IsFuryEmpty(Component fury)
        {
            var so=new SerializedObject(fury);
            var content=so.FindProperty("content") ?? so.FindProperty("config.features");
            if(content==null)return true;
            if(content.isArray && content.propertyType!=SerializedPropertyType.String)return content.arraySize==0;
            if(content.propertyType==SerializedPropertyType.ManagedReference)return string.IsNullOrEmpty(content.managedReferenceFullTypename);
            return false;
        }

        static int RemoveFixWD(GameObject root)
        {
            var furyType=FindType(TFury);
            if(furyType==null)return 0;
            int removed=0;
            foreach(var comp in root.GetComponents(furyType).ToList())
            {
                var so=new SerializedObject(comp);so.Update();
                var content=so.FindProperty("content") ?? so.FindProperty("config.features");
                if(content==null)continue;
                if(content.isArray && content.propertyType!=SerializedPropertyType.String)
                {
                    for(int i=content.arraySize-1;i>=0;i--)
                    {
                        var el=content.GetArrayElementAtIndex(i);
                        if(el.propertyType==SerializedPropertyType.ManagedReference && (el.managedReferenceFullTypename??"").Contains(TFixWD))
                        {
                            int before=content.arraySize;
                            content.DeleteArrayElementAtIndex(i);
                            if(content.arraySize==before)content.DeleteArrayElementAtIndex(i);
                            removed++;
                        }
                    }
                    so.ApplyModifiedProperties();
                }
                else if(content.propertyType==SerializedPropertyType.ManagedReference && (content.managedReferenceFullTypename??"").Contains(TFixWD))
                {
                    content.managedReferenceValue=null;so.ApplyModifiedProperties();removed++;
                }
                if(IsFuryEmpty(comp))Undo.DestroyObjectImmediate(comp);
                else EditorUtility.SetDirty(comp);
            }
            return removed;
        }

        static Type _lacType;
        static bool _lacResolved;
        static Type FindLacType(){ if(!_lacResolved){ _lacType=ResolveLacType(); _lacResolved=true; } return _lacType; }
        static Type ResolveLacType()
        {
            var t=FindType("dev.limitex.avatar.compressor.TextureCompressor");
            if(t!=null)return t;
            return AllTypes().FirstOrDefault(x=>
                x.Name=="TextureCompressor" && typeof(Component).IsAssignableFrom(x) &&
                ((x.Namespace??"").ToLowerInvariant().Contains("limitex") ||
                 (x.Assembly.GetName().Name??"").ToLowerInvariant().Contains("compressor")));
        }
        static Type FindTextureBudgetType()=>FindType("MeroTools.TextureBudget.AvatarTextureBudget");

        static void StepApplyLAC(GameObject root,List<string> log)
        {
            var budgetType=FindTextureBudgetType();
            var type=FindLacType();
            if(budgetType!=null)
            {
                var budget=root.GetComponent(budgetType) as Behaviour ?? Undo.AddComponent(root,budgetType) as Behaviour;
                if(!budget){ log.Add("⚠ Texture Budget を追加できませんでした"); return; }
                if(!budget.enabled)
                {
                    Undo.RecordObject(budget,"Enable Texture Budget");
                    budget.enabled=true;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(budget);
                }
                if(type!=null){ var old=root.GetComponent(type); if(old)Undo.DestroyObjectImmediate(old); }
                log.Add("✔ Texture Budget (LAC) を適用");
                return;
            }
            if(type==null){ log.Add("⚠ LAC 未導入: TextureCompressor をスキップ"); return; }
            var comp=root.GetComponent(type) ?? Undo.AddComponent(root,type);
            Undo.RecordObject(comp,"MeroTools LAC Preset");
            bool ok=false;
            var so=new SerializedObject(comp);so.Update();
            var p=so.FindProperty("preset") ?? so.FindProperty("Preset") ?? so.FindProperty("m_preset");
            if(p!=null && p.propertyType==SerializedPropertyType.Enum)
            {
                int idx=Array.FindIndex(p.enumNames,n=>Norm(n).Contains("high") && Norm(n).Contains("quality"));
                if(idx<0)idx=Array.FindIndex(p.enumNames,n=>Norm(n).Contains("high"));
                if(idx>=0){ p.enumValueIndex=idx;so.ApplyModifiedProperties();ok=true; }
            }
            if(!ok)ok=SetEnumByName(comp,"preset","HighQuality");
            var apply=type.GetMethods(AllInst).FirstOrDefault(m=>m.GetParameters().Length==0 && m.Name.IndexOf("ApplyPreset",StringComparison.OrdinalIgnoreCase)>=0);
            if(apply!=null){ try{ apply.Invoke(comp,null); }catch{} }
            if(PrefabUtility.IsPartOfPrefabInstance(comp))PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            EditorUtility.SetDirty(comp);
            log.Add(ok?"✔ LAC TextureCompressor (High Quality) 追加":"⚠ LAC TextureCompressor 追加（プリセット未設定）");
        }

        static void StepApplyFloor(GameObject root,List<string> log)
        {
            var type=FindType(TFloorAdjuster);
            if(type==null){ log.Add("⚠ MA Floor Adjuster が見つかりません"); return; }
            Transform t=FindFloor(root);
            if(t && t.name!=FloorAdjusterName){ Undo.RecordObject(t.gameObject,"Rename FloorAdjuster"); t.name=FloorAdjusterName; }
            if(!t)
            {
                var go=new GameObject(FloorAdjusterName);
                Undo.RegisterCreatedObjectUndo(go,"Create FloorAdjuster");
                go.transform.SetParent(root.transform,false);
                t=go.transform;
            }
            if(!t.GetComponent(type))Undo.AddComponent(t.gameObject,type);
            EditorUtility.SetDirty(t.gameObject);
            log.Add("✔ MA Floor Adjuster 追加");
        }

        static IEnumerable<Type> AllTypes()
        {
            foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try{ types=asm.GetTypes(); }
                catch(ReflectionTypeLoadException e){ types=e.Types.Where(x=>x!=null).ToArray(); }
                catch{ continue; }
                foreach(var t in types)yield return t;
            }
        }

        static readonly Dictionary<string,Type> TypeCache=new Dictionary<string,Type>();
        internal static Type FindType(string fullName)
        {
            if(TypeCache.TryGetValue(fullName,out var cached))return cached;
            Type found=null;
            foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t=null;
                try{ t=asm.GetType(fullName,false); }catch{}
                if(t!=null){ found=t; break; }
            }
            TypeCache[fullName]=found;
            return found;
        }

        static MemberInfo GetMember(Type type,string name)
        {
            for(var t=type;t!=null;t=t.BaseType)
            {
                var f=t.GetField(name,AllInst | BindingFlags.DeclaredOnly);
                if(f!=null)return f;
                var p=t.GetProperty(name,AllInst | BindingFlags.DeclaredOnly);
                if(p!=null && p.CanRead)return p;
            }
            for(var t=type;t!=null;t=t.BaseType)
            {
                var f=t.GetFields(AllInst | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
                if(f!=null)return f;
            }
            return null;
        }
        static Type MemberType(MemberInfo m)=>m is FieldInfo f?f.FieldType:((PropertyInfo)m).PropertyType;
        static object GetValue(MemberInfo m,object o)=>m is FieldInfo f?f.GetValue(o):((PropertyInfo)m).GetValue(o);
        static void SetValue(MemberInfo m,object o,object v){ if(m is FieldInfo f)f.SetValue(o,v); else if(m is PropertyInfo p && p.CanWrite)p.SetValue(o,v); }
        static string Norm(string s)=>(s??"").Replace(" ","").Replace("_","").ToLowerInvariant();
        static bool SetEnumByName(object obj,string memberName,string enumName)
        {
            var m=GetMember(obj.GetType(),memberName);
            if(m==null)return false;
            var et=MemberType(m);
            if(!et.IsEnum)return false;
            foreach(var n in Enum.GetNames(et))
                if(Norm(n)==Norm(enumName)){ SetValue(m,obj,Enum.Parse(et,n)); return true; }
            return false;
        }
    }
}
