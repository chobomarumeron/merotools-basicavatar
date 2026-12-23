using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MeroTools.ProjectManager
{
    [Serializable] internal sealed class MaterialSlotRecord
    {
        public string rendererPath;
        public int slotIndex;
        public string materialGuid;
        public long localFileId;
        public string materialName;
    }

    [Serializable] internal sealed class PhysBoneStateRecord
    {
        public string objectPath;
        public int componentIndex;
        public bool wasEnabled;
    }

    [Serializable] internal sealed class SetupSnapshot
    {
        public string id;
        public string utc;
        public string label;
        public string avatarName;
        public List<MaterialSlotRecord> materialSlots=new List<MaterialSlotRecord>();
        public List<PhysBoneStateRecord> physBones=new List<PhysBoneStateRecord>();
    }

    [Serializable] internal sealed class SetupSnapshotStore
    {
        public int version=1;
        public List<SetupSnapshot> snapshots=new List<SetupSnapshot>();
    }

    internal enum SetupUndoCategory
    {
        All,
        Material,
        PhysBone
    }

    internal static class SetupUndo
    {
        internal static bool MatchesCategory(SetupSnapshot s,SetupUndoCategory cat)
        {
            if(s==null)return false;
            switch(cat)
            {
                case SetupUndoCategory.Material: return s.materialSlots!=null && s.materialSlots.Count>0;
                case SetupUndoCategory.PhysBone: return s.physBones!=null && s.physBones.Count>0;
                default: return true;
            }
        }

        internal static string CategoryTag(SetupSnapshot s)
        {
            bool hasMat=s!=null && s.materialSlots!=null && s.materialSlots.Count>0;
            bool hasPb=s!=null && s.physBones!=null && s.physBones.Count>0;
            if(hasMat && hasPb)return "[マテリアル・揺れもの]";
            if(hasMat)return "[マテリアル]";
            if(hasPb)return "[揺れもの]";
            return "[その他]";
        }

        static string FileName(GameObject avatarRoot)
        {
            string scenePath=avatarRoot && avatarRoot.scene.IsValid()?avatarRoot.scene.path:"";
            string key=!string.IsNullOrEmpty(scenePath)?AssetDatabase.AssetPathToGUID(scenePath):"unsaved";
            if(string.IsNullOrEmpty(key))key="unsaved";
            return "SetupSnapshots/"+key+".json";
        }

        internal static List<SetupSnapshot> List(GameObject avatarRoot)
        {
            if(!avatarRoot)return new List<SetupSnapshot>();
            try
            {
                var store=Store.Read<SetupSnapshotStore>(FileName(avatarRoot));
                return store.snapshots.Where(s=>s!=null && s.avatarName==avatarRoot.name).ToList();
            }
            catch{ return new List<SetupSnapshot>(); }
        }

        internal static void Push(GameObject avatarRoot,SetupSnapshot snapshot)
        {
            if(!avatarRoot || snapshot==null)return;
            snapshot.id=Store.Id();
            snapshot.utc=DateTime.Now.ToString("MM/dd HH:mm:ss");
            snapshot.avatarName=avatarRoot.name;
            var file=FileName(avatarRoot);
            SetupSnapshotStore store;
            try{ store=Store.Read<SetupSnapshotStore>(file); }
            catch{ store=new SetupSnapshotStore(); }
            if(store.snapshots==null)store.snapshots=new List<SetupSnapshot>();
            store.snapshots.Add(snapshot);
            if(store.snapshots.Count>30)store.snapshots.RemoveRange(0,store.snapshots.Count-30);
            Store.Save(file,store);
        }

        internal static SetupSnapshot CaptureMaterials(GameObject avatarRoot,string label,IEnumerable<Renderer> renderers)
        {
            var snap=new SetupSnapshot{label=label};
            foreach(var r in renderers.Distinct())
            {
                if(!r)continue;
                string rel=AnimationUtility.CalculateTransformPath(r.transform,avatarRoot.transform);
                var mats=r.sharedMaterials;
                for(int i=0;i<mats.Length;i++)
                {
                    string guid="";
                    long localId=0;
                    string matName="";
                    if(mats[i])
                    {
                        matName=mats[i].name;
                        if(!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mats[i],out guid,out localId))
                            guid=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(mats[i]));
                    }
                    snap.materialSlots.Add(new MaterialSlotRecord{
                        rendererPath=rel,
                        slotIndex=i,
                        materialGuid=guid??"",
                        localFileId=localId,
                        materialName=matName??""
                    });
                }
            }
            return snap;
        }

        internal static SetupSnapshot CapturePhysBones(GameObject avatarRoot,string label,IEnumerable<Behaviour> pbs)
        {
            var snap=new SetupSnapshot{label=label};
            var pbType=BasicAvatarCore.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if(pbType==null)return snap;
            foreach(var pb in pbs.Distinct())
            {
                if(!pb)continue;
                string rel=AnimationUtility.CalculateTransformPath(pb.transform,avatarRoot.transform);
                var all=pb.GetComponents(pbType);
                int idx=Array.IndexOf(all,pb);
                snap.physBones.Add(new PhysBoneStateRecord{objectPath=rel,componentIndex=idx,wasEnabled=pb.enabled});
            }
            return snap;
        }

        static Transform FindRel(Transform root,string rel)
        {
            if(string.IsNullOrEmpty(rel))return root;
            return root.Find(rel);
        }

        internal static string RestoreLast(GameObject avatarRoot,bool all=false)
            => Restore(avatarRoot,SetupUndoCategory.All,all);

        internal static string Restore(GameObject avatarRoot,SetupUndoCategory category,bool all=false)
        {
            if(!avatarRoot)return "アバターが選択されていません。";
            var file=FileName(avatarRoot);
            SetupSnapshotStore store;
            try{ store=Store.Read<SetupSnapshotStore>(file); }
            catch{ return "戻せる履歴がありません。"; }
            var matching=store.snapshots.Where(s=>s!=null && s.avatarName==avatarRoot.name && MatchesCategory(s,category)).ToList();
            if(matching.Count==0)
            {
                return category==SetupUndoCategory.Material?"マテリアルの操作履歴はありません。"
                    : category==SetupUndoCategory.PhysBone?"揺れもの（PhysBone）の操作履歴はありません。"
                    : "このアバターの操作履歴はありません。";
            }

            var toApply=all?matching.AsEnumerable().Reverse().ToList():new List<SetupSnapshot>{matching[matching.Count-1]};
            return ApplyRestore(avatarRoot,file,store,toApply,category,all);
        }

        internal static string RestoreById(GameObject avatarRoot,string snapshotId)
        {
            if(!avatarRoot || string.IsNullOrEmpty(snapshotId))return "対象の履歴が見つかりません。";
            var file=FileName(avatarRoot);
            SetupSnapshotStore store;
            try{ store=Store.Read<SetupSnapshotStore>(file); }
            catch{ return "戻せる履歴がありません。"; }
            var target=store.snapshots.FirstOrDefault(s=>s!=null && s.avatarName==avatarRoot.name && s.id==snapshotId);
            if(target==null)return "指定された履歴はすでに戻されています。";
            return ApplyRestore(avatarRoot,file,store,new List<SetupSnapshot>{target},SetupUndoCategory.All,false);
        }

        static Material ResolveRecordedMaterial(MaterialSlotRecord rec)
        {
            if(rec==null || string.IsNullOrEmpty(rec.materialGuid))return null;
            string path=AssetDatabase.GUIDToAssetPath(rec.materialGuid);
            if(string.IsNullOrEmpty(path))return null;

            // Standalone .mat fast path
            if(path.EndsWith(".mat",StringComparison.OrdinalIgnoreCase))
                return AssetDatabase.LoadAssetAtPath<Material>(path);

            // Embedded sub-asset material inside .fbx / .glb / .prefab / .asset
            var all=AssetDatabase.LoadAllAssetsAtPath(path);
            if(all!=null && all.Length>0)
            {
                if(rec.localFileId!=0)
                {
                    foreach(var obj in all)
                    {
                        if(obj is Material m && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m,out _,out long lid) && lid==rec.localFileId)
                            return m;
                    }
                }
                if(!string.IsNullOrEmpty(rec.materialName))
                {
                    foreach(var obj in all)
                    {
                        if(obj is Material m && m.name==rec.materialName)
                            return m;
                    }
                }
            }
            return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        static string ApplyRestore(GameObject avatarRoot,string file,SetupSnapshotStore store,List<SetupSnapshot> toApply,SetupUndoCategory category,bool all)
        {
            var pbType=BasicAvatarCore.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            bool restoreMat=category==SetupUndoCategory.All || category==SetupUndoCategory.Material;
            bool restorePb=category==SetupUndoCategory.All || category==SetupUndoCategory.PhysBone;

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MeroTools Restore Snapshot");
            int group=Undo.GetCurrentGroup();
            int matRestored=0,pbRestored=0;
            try
            {
                foreach(var snap in toApply)
                {
                    if(restoreMat && snap.materialSlots!=null && snap.materialSlots.Count>0)
                    {
                        var byRenderer=snap.materialSlots.GroupBy(x=>x.rendererPath);
                        foreach(var grp in byRenderer)
                        {
                            var tr=FindRel(avatarRoot.transform,grp.Key);
                            var r=tr?tr.GetComponent<Renderer>():null;
                            if(!r)continue;
                            var mats=r.sharedMaterials;
                            bool changed=false;
                            foreach(var rec in grp)
                            {
                                if(rec.slotIndex<0 || rec.slotIndex>=mats.Length)continue;
                                var mat=ResolveRecordedMaterial(rec);
                                if(mat && mats[rec.slotIndex]!=mat)
                                {
                                    mats[rec.slotIndex]=mat;
                                    changed=true;
                                    matRestored++;
                                }
                            }
                            if(changed)
                            {
                                Undo.RecordObject(r,"Restore Materials");
                                r.sharedMaterials=mats;
                                EditorUtility.SetDirty(r);
                            }
                        }
                        snap.materialSlots.Clear();
                    }

                    if(restorePb && pbType!=null && snap.physBones!=null && snap.physBones.Count>0)
                    {
                        foreach(var rec in snap.physBones)
                        {
                            var tr=FindRel(avatarRoot.transform,rec.objectPath);
                            if(!tr)continue;
                            var comps=tr.GetComponents(pbType);
                            if(rec.componentIndex<0 || rec.componentIndex>=comps.Length)continue;
                            if(comps[rec.componentIndex] is Behaviour b && b.enabled!=rec.wasEnabled)
                            {
                                Undo.RecordObject(b,"Restore PhysBone");
                                b.enabled=rec.wasEnabled;
                                EditorUtility.SetDirty(b);
                                pbRestored++;
                            }
                        }
                        snap.physBones.Clear();
                    }

                    bool empty=(snap.materialSlots==null || snap.materialSlots.Count==0) && (snap.physBones==null || snap.physBones.Count==0);
                    if(empty)store.snapshots.Remove(snap);
                }
            }
            finally { Undo.CollapseUndoOperations(group); }

            Store.Save(file,store);
            if(avatarRoot.scene.IsValid())EditorSceneManager.MarkSceneDirty(avatarRoot.scene);

            if(category==SetupUndoCategory.Material)
                return all
                    ? $"マテリアルを最初の状態まで戻しました（{matRestored} 箇所を復元）。"
                    : $"マテリアル操作「{toApply[0].label}」を元に戻しました（{matRestored} 箇所を復元）。";
            if(category==SetupUndoCategory.PhysBone)
                return all
                    ? $"揺れもの（PhysBone）を最初の状態まで戻しました（{pbRestored} 件を復元）。"
                    : $"揺れもの操作「{toApply[0].label}」を元に戻しました（{pbRestored} 件を復元）。";
            return all
                ? $"すべて最初の状態まで戻しました（マテリアル {matRestored} 箇所・揺れもの {pbRestored} 件を復元）。"
                : $"「{toApply[0].label}」を元に戻しました（マテリアル {matRestored} 箇所・揺れもの {pbRestored} 件を復元）。";
        }
    }
}
