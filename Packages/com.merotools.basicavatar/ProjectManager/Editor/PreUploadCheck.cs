using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace MeroTools.ProjectManager
{
    internal sealed class PreUploadReport
    {
        internal int triangles;
        internal int skinnedMeshes;
        internal int materialSlots;
        internal int activePhysBones;
        internal int disabledPhysBones;
        internal int pbAffectedTransforms;
        internal int contacts;
        internal int missingScripts;
        internal double textureMb;
        internal double? postBuildTextureMb;
        internal string postBuildSummary="";
        internal string pcRank;
        internal readonly List<string> tips=new List<string>();
    }

    internal static class PreUploadCheck
    {
        static int CountAffectedTransforms(Component pb)
        {
            Transform root=pb.transform;
            var ignores=new HashSet<Transform>();
            using(var so=new SerializedObject(pb))
            {
                var rt=so.FindProperty("rootTransform")?.objectReferenceValue as Transform;
                if(rt)root=rt;
                var ig=so.FindProperty("ignoreTransforms");
                if(ig!=null && ig.isArray)
                {
                    for(int i=0;i<ig.arraySize;i++)
                    {
                        var t=ig.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                        if(t)ignores.Add(t);
                    }
                }
            }
            int count=0;
            void Walk(Transform t)
            {
                if(!t || ignores.Contains(t))return;
                count++;
                for(int i=0;i<t.childCount;i++)Walk(t.GetChild(i));
            }
            Walk(root);
            return Math.Max(0,count-1);
        }

        static long EstimateTextureBytes(Texture tex)
        {
            if(tex is Texture2D t2)
            {
                var fmt=t2.graphicsFormat;
                int bw=Math.Max(1,(int)GraphicsFormatUtility.GetBlockWidth(fmt));
                int bh=Math.Max(1,(int)GraphicsFormatUtility.GetBlockHeight(fmt));
                long bsize=GraphicsFormatUtility.GetBlockSize(fmt);
                int w=t2.width,h=t2.height;
                long total=0;
                for(int m=0;m<Math.Max(1,t2.mipmapCount);m++)
                {
                    total+=((long)(w+bw-1)/bw)*((h+bh-1)/bh)*bsize;
                    w=Math.Max(1,w/2);h=Math.Max(1,h/2);
                }
                return total;
            }
            return UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tex);
        }

        static string PcRank(PreUploadReport r)
        {
            double tex=r.postBuildTextureMb??r.textureMb;
            if(r.triangles>70000 || r.skinnedMeshes>16 || r.materialSlots>32 || r.activePhysBones>32 || r.pbAffectedTransforms>256 || tex>150.0)
                return "Very Poor";
            if(r.triangles>70000 || r.skinnedMeshes>8 || r.materialSlots>16 || r.activePhysBones>16 || r.pbAffectedTransforms>128 || tex>110.0)
                return "Poor";
            if(r.triangles>70000 || r.skinnedMeshes>2 || r.materialSlots>8 || r.activePhysBones>8 || r.pbAffectedTransforms>64 || tex>75.0)
                return "Medium";
            if(r.triangles>32000 || r.skinnedMeshes>1 || r.materialSlots>4 || r.activePhysBones>4 || r.pbAffectedTransforms>16 || tex>40.0)
                return "Good";
            return "Excellent";
        }

        internal static PreUploadReport Measure(GameObject avatarRoot,bool runPostBuildPreview)
        {
            var r=new PreUploadReport();
            if(!avatarRoot)return r;

            // Missing scripts
            foreach(var tr in avatarRoot.GetComponentsInChildren<Transform>(true))
                r.missingScripts+=GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(tr.gameObject);

            // Meshes, triangles, materials, textures (active objects)
            var textures=new HashSet<Texture>();
            foreach(var renderer in avatarRoot.GetComponentsInChildren<Renderer>(false))
            {
                if(!renderer.enabled)continue;
                if(renderer is SkinnedMeshRenderer smr)
                {
                    r.skinnedMeshes++;
                    if(smr.sharedMesh)r.triangles+=smr.sharedMesh.triangles.Length/3;
                }
                else if(renderer is MeshRenderer)
                {
                    var mf=renderer.GetComponent<MeshFilter>();
                    if(mf && mf.sharedMesh)r.triangles+=mf.sharedMesh.triangles.Length/3;
                }
                var mats=renderer.sharedMaterials;
                r.materialSlots+=mats.Length;
                foreach(var m in mats)
                {
                    if(!m || !m.shader)continue;
                    foreach(var prop in m.GetTexturePropertyNames())
                    {
                        var t=m.GetTexture(prop);
                        if(t)textures.Add(t);
                    }
                }
            }
            r.textureMb=textures.Sum(EstimateTextureBytes)/(1024.0*1024.0);

            // PhysBones
            var pbType=BasicAvatarCore.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if(pbType!=null)
            {
                foreach(var c in avatarRoot.GetComponentsInChildren(pbType,true))
                {
                    if(c is Behaviour b)
                    {
                        if(b.enabled && b.gameObject.activeInHierarchy)
                        {
                            r.activePhysBones++;
                            r.pbAffectedTransforms+=CountAffectedTransforms(c);
                        }
                        else r.disabledPhysBones++;
                    }
                }
            }

            // Contacts
            var senderType=BasicAvatarCore.FindType("VRC.SDK3.Dynamics.Contact.Components.VRCContactSender");
            var recvType=BasicAvatarCore.FindType("VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver");
            if(senderType!=null)r.contacts+=avatarRoot.GetComponentsInChildren(senderType,false).Length;
            if(recvType!=null)r.contacts+=avatarRoot.GetComponentsInChildren(recvType,false).Length;

            // Optional NDMF / AAO / TextureBudget post-build measurement
            if(runPostBuildPreview)
            {
                try
                {
                    var budgetType=BasicAvatarCore.FindType("MeroTools.TextureBudget.AvatarTextureBudget");
                    var measType=BasicAvatarCore.FindType("MeroTools.TextureBudget.ProcessedTextureMeasurement");
                    var budgetComp=budgetType!=null?avatarRoot.GetComponent(budgetType):null;
                    if(budgetComp && measType!=null)
                    {
                        var method=measType.GetMethod("Measure",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
                        if(method!=null)
                        {
                            var res=method.Invoke(null,new object[]{budgetComp});
                            if(res!=null)
                            {
                                var f1=res.GetType().GetField("Item1");
                                var f2=res.GetType().GetField("Item2");
                                if(f1!=null)r.postBuildTextureMb=(double)f1.GetValue(res);
                                var repObj=f2?.GetValue(res);
                                var sumProp=repObj?.GetType().GetProperty("Summary",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
                                if(sumProp!=null)r.postBuildSummary=sumProp.GetValue(repObj)?.ToString()??"";
                            }
                        }
                    }
                }
                catch(Exception ex)
                {
                    r.postBuildSummary="ビルド後計測をスキップ: "+ex.GetBaseException().Message;
                }
            }

            r.pcRank=PcRank(r);

            // Plain-Japanese actionable advice (Top issues)
            if(r.missingScripts>0)r.tips.Add($"⚠ スクリプト欠損（Missing Script）が {r.missingScripts} 件あります。");
            double texVal=r.postBuildTextureMb??r.textureMb;
            if(texVal>110.0)r.tips.Add($"・テクスチャ容量が大きめ（{texVal:0.0} MB）→ 「セットアップ」のテクスチャ圧縮（Texture Budget）を有効にすると軽くなります。");
            if(r.activePhysBones>16 || r.pbAffectedTransforms>128)r.tips.Add($"・揺れものが多め（{r.activePhysBones} 個 / 影響ボーン {r.pbAffectedTransforms} 本）→ 「揺れもの」で未使用PBを止めると軽くなります。");
            if(r.triangles>70000)r.tips.Add($"・ポリゴン数が {r.triangles:N0}（PC上限目安 70,000 超）→ 「セットアップ」の AAO Trace And Optimize で不要メッシュを自動削減できます。");
            if(r.materialSlots>16)r.tips.Add($"・マテリアル枠が {r.materialSlots} 個 → AAO や不要衣装の整理で軽量化できます。");
            if(r.tips.Count==0)r.tips.Add("✔ 大きなボトルネックは見当たりません。そのままアップロードしやすい状態です！");

            return r;
        }

        internal sealed class PlayRuntimeStats
        {
            internal string overallRank="Unknown";
            internal int polyCount;
            internal int skinnedMeshCount;
            internal int meshCount;
            internal int materialCount;
            internal int boneCount;
            internal int pbComponents;
            internal int pbAffectedTransforms;
            internal int pbColliders;
            internal int contacts;
            internal int lights;
            internal int particles;
            internal int audioSources;
            internal double textureMemoryMb;
            internal double uncompressedMb;
            internal double downloadEstimateMb;
            internal bool fromVrcSdk;
            internal bool texSkipWasOn;
        }

        static int ReadIntMember(object obj,string name,int fallback=0)
        {
            if(obj==null)return fallback;
            var t=obj.GetType();
            var f=t.GetField(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if(f!=null)
            {
                var v=f.GetValue(obj);
                if(v is int iv)return iv;
                if(v is uint uv)return (int)uv;
                if(v is long lv)return (int)lv;
                if(v is ulong ulv)return (int)Math.Min(int.MaxValue,ulv);
            }
            var p=t.GetProperty(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if(p!=null)
            {
                var v=p.GetValue(obj);
                if(v is int iv)return iv;
                if(v is uint uv)return (int)uv;
                if(v is long lv)return (int)lv;
                if(v is ulong ulv)return (int)Math.Min(int.MaxValue,ulv);
            }
            return fallback;
        }

        static double ReadDoubleMember(object obj,string name,double fallback=0)
        {
            if(obj==null)return fallback;
            var t=obj.GetType();
            var f=t.GetField(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if(f!=null)
            {
                var v=f.GetValue(obj);
                if(v is double dv)return dv;
                if(v is float fv)return fv;
                if(v is ulong ulv)return ulv;
                if(v is long lv)return lv;
                if(v is int iv)return iv;
            }
            var p=t.GetProperty(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if(p!=null)
            {
                var v=p.GetValue(obj);
                if(v is double dv)return dv;
                if(v is float fv)return fv;
                if(v is ulong ulv)return ulv;
                if(v is long lv)return lv;
                if(v is int iv)return iv;
            }
            return fallback;
        }

        internal static PlayRuntimeStats MeasurePlayRuntime(GameObject avatarRoot)
        {
            var s=new PlayRuntimeStats
            {
                texSkipWasOn=EditorPrefs.GetBool("MeroTools.PM.SkipTexBudgetInPlay",false)
            };
            if(!avatarRoot)return s;

            // Estimate mesh runtime memory for uncompressed/download size
            long meshBytes=0;
            var seenMeshes=new HashSet<Mesh>();
            var uniqueBones=new HashSet<Transform>();
            foreach(var r in avatarRoot.GetComponentsInChildren<Renderer>(false))
            {
                if(!r.enabled)continue;
                if(r is SkinnedMeshRenderer smr)
                {
                    if(smr.sharedMesh && seenMeshes.Add(smr.sharedMesh))
                        meshBytes+=UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(smr.sharedMesh);
                    if(smr.bones!=null)
                        foreach(var b in smr.bones)if(b)uniqueBones.Add(b);
                }
                else if(r is MeshRenderer)
                {
                    var mf=r.GetComponent<MeshFilter>();
                    if(mf && mf.sharedMesh && seenMeshes.Add(mf.sharedMesh))
                        meshBytes+=UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mf.sharedMesh);
                }
            }

            // Try official VRChat SDK AvatarPerformance.CalculatePerformanceStats
            try
            {
                var perfType=BasicAvatarCore.FindType("VRC.SDKBase.Validation.Performance.AvatarPerformance");
                var statsType=BasicAvatarCore.FindType("VRC.SDKBase.Validation.Performance.Stats.AvatarPerformanceStats");
                var catType=BasicAvatarCore.FindType("VRC.SDKBase.Validation.Performance.AvatarPerformanceCategory");
                if(perfType!=null && statsType!=null)
                {
                    object statsObj=Activator.CreateInstance(statsType,new object[]{false});
                    var calcMethod=perfType.GetMethod("CalculatePerformanceStats",
                        BindingFlags.Public|BindingFlags.Static,null,
                        new[]{typeof(string),typeof(GameObject),statsType,typeof(bool)},null);
                    if(calcMethod!=null && statsObj!=null)
                    {
                        calcMethod.Invoke(null,new[]{avatarRoot.name,avatarRoot,statsObj,false});
                        s.polyCount=ReadIntMember(statsObj,"polyCount");
                        s.skinnedMeshCount=ReadIntMember(statsObj,"skinnedMeshCount");
                        s.meshCount=ReadIntMember(statsObj,"meshCount");
                        s.materialCount=ReadIntMember(statsObj,"materialCount");
                        s.boneCount=ReadIntMember(statsObj,"boneCount",uniqueBones.Count);
                        s.lights=ReadIntMember(statsObj,"lightCount");
                        s.particles=ReadIntMember(statsObj,"particleSystemCount");
                        s.audioSources=ReadIntMember(statsObj,"audioSourceCount");
                        s.contacts=ReadIntMember(statsObj,"contactCount");
                        var pbField=statsType.GetField("physBone",BindingFlags.Public|BindingFlags.Instance);
                        var pbObj=pbField?.GetValue(statsObj);
                        if(pbObj!=null)
                        {
                            s.pbComponents=ReadIntMember(pbObj,"componentCount");
                            s.pbAffectedTransforms=ReadIntMember(pbObj,"transformCount");
                            s.pbColliders=ReadIntMember(pbObj,"colliderCount");
                        }
                        // textureMemory in VRC SDK is in bytes (ulong?)
                        double texBytes=ReadDoubleMember(statsObj,"textureMemory",0);
                        s.textureMemoryMb=texBytes/(1024.0*1024.0);
                        if(catType!=null)
                        {
                            var ratingMethod=statsType.GetMethod("GetPerformanceRatingForCategory",new[]{catType});
                            if(ratingMethod!=null)
                            {
                                object overallEnum=Enum.Parse(catType,"Overall");
                                string rating=ratingMethod.Invoke(statsObj,new[]{overallEnum})?.ToString()??"";
                                if(rating=="VeryPoor")rating="Very Poor";
                                if(!string.IsNullOrEmpty(rating))s.overallRank=rating;
                            }
                        }
                        s.fromVrcSdk=true;
                    }
                }
            }
            catch { s.fromVrcSdk=false; }

            // Fallback / supplement if SDK stats unavailable or textureMemory came back 0
            if(!s.fromVrcSdk || s.textureMemoryMb<=0.001)
            {
                var rep=Measure(avatarRoot,false);
                if(!s.fromVrcSdk)
                {
                    s.polyCount=rep.triangles;
                    s.skinnedMeshCount=rep.skinnedMeshes;
                    s.materialCount=rep.materialSlots;
                    s.boneCount=uniqueBones.Count;
                    s.pbComponents=rep.activePhysBones;
                    s.pbAffectedTransforms=rep.pbAffectedTransforms;
                    s.contacts=rep.contacts;
                    s.lights=avatarRoot.GetComponentsInChildren<Light>(false).Count(x=>x.enabled);
                    s.particles=avatarRoot.GetComponentsInChildren<ParticleSystem>(false).Length;
                    s.audioSources=avatarRoot.GetComponentsInChildren<AudioSource>(false).Count(x=>x.enabled);
                    s.overallRank=rep.pcRank;
                }
                if(s.textureMemoryMb<=0.001) s.textureMemoryMb=rep.textureMb;
            }

            double meshMb=meshBytes/(1024.0*1024.0);
            s.uncompressedMb=s.textureMemoryMb+meshMb+2.5;
            s.downloadEstimateMb=Math.Max(1.0,s.textureMemoryMb*0.42 + meshMb*0.38 + 1.2);
            return s;
        }
    }
}
