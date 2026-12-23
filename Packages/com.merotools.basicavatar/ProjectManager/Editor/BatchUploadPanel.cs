using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    public sealed partial class ProjectManagerWindow
    {
        sealed class BatchUploadItem
        {
            public GameObject go;
            public string name;
            public string blueprintId;
            public bool originallyActive;
            public bool selected;
            public bool duplicateId;
            public string status = "待機";
            public bool isError;
            public bool isDone;
        }

        [NonSerialized] List<BatchUploadItem> batchUploadItems;
        [NonSerialized] bool batchUploading;
        [NonSerialized] bool batchCancelRequested;
        [NonSerialized] CancellationTokenSource batchCts;
        [NonSerialized] int batchCurrentIndex = -1;
        [NonSerialized] string batchProgressText = "";

        // ==================== 5. 一括アップロード ====================
        void FinishBatchUploadSubTab()
        {
            if (batchUploadItems == null)
                RefreshBatchUploadList();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("シーン内アバター 一括アップロード", Pink);
                Small("現在のHierarchyにあるアバター（非表示を含む）を1体ずつ順番にビルド＆アップロードします。");
                Small("※事前にVRChat SDK Control Panelでログインしておいてください。非表示アバターはビルド時のみ一時表示し、終了後に元へ戻します。");
                GUILayout.Space(4);

                using (new EditorGUI.DisabledScope(batchUploading))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("一覧を再スキャン", GUILayout.Height(CompactHeight)))
                        RefreshBatchUploadList();
                    if (GUILayout.Button("IDあり全選択", GUILayout.Width(96), GUILayout.Height(CompactHeight)))
                    {
                        foreach (var it in batchUploadItems)
                            it.selected = !string.IsNullOrEmpty(it.blueprintId) && !it.duplicateId;
                    }
                    if (GUILayout.Button("全解除", GUILayout.Width(58), GUILayout.Height(CompactHeight)))
                    {
                        foreach (var it in batchUploadItems) it.selected = false;
                    }
                }
            }

            Space();

            int selectedCount = batchUploadItems.Count(x => x.selected && x.go);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader($"対象アバター一覧（{selectedCount} / {batchUploadItems.Count} 体選択中）", Cyan);
                if (batchUploadItems.Count == 0)
                {
                    Small("現在のシーンにVRCAvatarDescriptor付きのアバターが見つかりません。");
                }
                else
                {
                    foreach (var it in batchUploadItems)
                    {
                        if (!it.go) continue;
                        DrawBatchUploadRow(it);
                    }
                }
            }

            Space();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (batchUploading)
                {
                    SectionHeader("実行中…", Amber);
                    P(batchProgressText);
                    GUILayout.Space(4);
                    ColorButton(
                        batchCancelRequested ? "中断待機中…" : "■ 中断する",
                        () =>
                        {
                            batchCancelRequested = true;
                            try { batchCts?.Cancel(); } catch { }
                            Repaint();
                        },
                        Danger,
                        true
                    );
                }
                else
                {
                    using (new EditorGUI.DisabledScope(selectedCount == 0 || EditorApplication.isPlayingOrWillChangePlaymode))
                    {
                        ColorButton(
                            $"✦ 選択した {selectedCount} 体を順番にアップロード",
                            () => StartBatchUpload(),
                            Pink,
                            true
                        );
                    }
                    if (!string.IsNullOrEmpty(batchProgressText))
                    {
                        GUILayout.Space(4);
                        Small(batchProgressText);
                    }
                }
            }
        }

        void DrawBatchUploadRow(BatchUploadItem it)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(batchUploading))
                        it.selected = EditorGUILayout.Toggle(it.selected, GUILayout.Width(18));

                    string visTag = it.go.activeInHierarchy ? "[表示]" : "[非表示]";
                    if (GUILayout.Button($"{visTag} {it.name}", EditorStyles.boldLabel))
                    {
                        Selection.activeGameObject = it.go;
                        EditorGUIUtility.PingObject(it.go);
                    }

                    GUILayout.FlexibleSpace();
                    var prevColor = GUI.contentColor;
                    GUI.contentColor = it.isError ? Danger : it.isDone ? Emerald : secondary;
                    GUILayout.Label(it.status, tiny);
                    GUI.contentColor = prevColor;
                }

                if (string.IsNullOrEmpty(it.blueprintId))
                {
                    Small("⚠ Blueprint ID 未設定（新規アップロードになるためデフォルト除外）");
                }
                else if (it.duplicateId)
                {
                    Small($"⚠ Blueprint ID 重複: {it.blueprintId}（上書き事故防止のためデフォルト除外）");
                }
                else
                {
                    Small($"ID: {it.blueprintId}");
                }
            }
        }

        void RefreshBatchUploadList()
        {
            batchUploadItems = new List<BatchUploadItem>();
            var descType = Gate.Avatar;
            if (descType == null) return;

            var activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded) return;

            var found = new List<GameObject>();
            foreach (var root in activeScene.GetRootGameObjects())
            {
                if (!root) continue;
                foreach (var comp in root.GetComponentsInChildren(descType, true))
                {
                    if (comp && comp.gameObject && !found.Contains(comp.gameObject))
                        found.Add(comp.gameObject);
                }
            }

            var idCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var ids = new Dictionary<GameObject, string>();
            foreach (var go in found)
            {
                string id = GetBlueprintId(go);
                ids[go] = id;
                if (!string.IsNullOrEmpty(id))
                {
                    idCounts.TryGetValue(id, out int c);
                    idCounts[id] = c + 1;
                }
            }

            foreach (var go in found)
            {
                string id = ids[go];
                bool dup = !string.IsNullOrEmpty(id) && idCounts.TryGetValue(id, out int c) && c > 1;
                batchUploadItems.Add(new BatchUploadItem
                {
                    go = go,
                    name = go.name,
                    blueprintId = id,
                    originallyActive = go.activeSelf,
                    duplicateId = dup,
                    selected = !string.IsNullOrEmpty(id) && !dup,
                    status = "待機"
                });
            }
        }

        static string GetBlueprintId(GameObject go)
        {
            if (!go) return "";
            var pmType = BasicAvatarCore.FindType("VRC.Core.PipelineManager");
            if (pmType == null) return "";
            var pm = go.GetComponent(pmType);
            if (!pm) return "";
            var field = pmType.GetField("blueprintId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return field?.GetValue(pm) as string ?? "";
        }

        async void StartBatchUpload()
        {
            if (batchUploading || batchUploadItems == null) return;

            var queue = batchUploadItems.Where(x => x.selected && x.go).ToList();
            if (queue.Count == 0) return;

            if (!EditorUtility.DisplayDialog(
                "一括アップロードの確認",
                $"選択した {queue.Count} 体のアバターを順番にビルド＆アップロードします。\n" +
                "（既存 Blueprint ID のアバターは上書き更新されます）\n\n開始してよろしいですか？",
                "開始する", "キャンセル"))
            {
                return;
            }

            var panelType = BasicAvatarCore.FindType("VRCSdkControlPanel");
            var builderApiType = BasicAvatarCore.FindType("VRC.SDK3A.Editor.IVRCSdkAvatarBuilderApi");
            var vrcApiType = BasicAvatarCore.FindType("VRC.SDKBase.Editor.Api.VRCApi");
            var vrcAvatarType = BasicAvatarCore.FindType("VRC.SDKBase.Editor.Api.VRCAvatar");
            if (panelType == null || builderApiType == null || vrcApiType == null || vrcAvatarType == null)
            {
                Notice("VRChat Avatars SDK API が見つかりません。SDKが正しく導入されているか確認してください。", MessageType.Error);
                return;
            }

            // Ensure VRCSdkControlPanel is open and wait for SDK login/user permissions to finish loading.
            EditorWindow.GetWindow(panelType, false, "VRChat SDK", false);
            bool loggedIn = await WaitForSdkLoginAsync(5000);
            if (!loggedIn)
            {
                Notice("VRChat SDK Control Panel でログインが完了していません。SDKパネルでログインしてから再度実行してください。", MessageType.Warning);
                return;
            }

            object builder = TryGetAvatarBuilder(panelType, builderApiType);
            if (builder == null)
            {
                Notice("VRChat SDK Control Panel のビルダーを取得できませんでした。SDKパネルでログイン状態を確認してください。", MessageType.Error);
                return;
            }

            var getAvatarMethod = vrcApiType.GetMethod("GetAvatar", BindingFlags.Static | BindingFlags.Public);
            var buildAndUploadMethod = builderApiType.GetMethod(
                "BuildAndUpload",
                new[] { typeof(GameObject), vrcAvatarType, typeof(string), typeof(CancellationToken) }
            );
            if (getAvatarMethod == null || buildAndUploadMethod == null)
            {
                Notice("VRChat SDK の BuildAndUpload API の取得に失敗しました。", MessageType.Error);
                return;
            }

            batchUploading = true;
            batchCancelRequested = false;
            batchCts = new CancellationTokenSource();
            int okCount = 0, failCount = 0;

            foreach (var it in queue)
            {
                it.status = "待機中";
                it.isError = false;
                it.isDone = false;
            }

            try
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    if (batchCancelRequested)
                        break;

                    var item = queue[i];
                    batchCurrentIndex = i;
                    if (!item.go)
                    {
                        item.status = "✕ オブジェクト消失";
                        item.isError = true;
                        failCount++;
                        continue;
                    }

                    item.status = "ビルド＆アップロード中…";
                    batchProgressText = $"[{i + 1}/{queue.Count}] {item.name} を処理中…";
                    Repaint();

                    // Temporarily activate the avatar (and any inactive parent chain) for build,
                    // then restore exact original activeSelf states in finally.
                    var deactivatedChain = new List<GameObject>();
                    try
                    {
                        for (var t = item.go.transform; t != null; t = t.parent)
                        {
                            if (!t.gameObject.activeSelf)
                            {
                                deactivatedChain.Add(t.gameObject);
                                t.gameObject.SetActive(true);
                            }
                        }

                        object vrcAvatar = await ResolveVrcAvatarAsync(
                            getAvatarMethod, vrcAvatarType, item.blueprintId, item.name, batchCts.Token);

                        var uploadTask = (Task)buildAndUploadMethod.Invoke(
                            builder, new object[] { item.go, vrcAvatar, null, batchCts.Token });
                        await uploadTask;

                        item.status = "✦ 完了";
                        item.isDone = true;
                        okCount++;
                    }
                    catch (OperationCanceledException)
                    {
                        item.status = "中断";
                        break;
                    }
                    catch (Exception ex)
                    {
                        var rootEx = ex.GetBaseException();
                        item.status = "✕ 失敗: " + ShortError(rootEx.Message);
                        item.isError = true;
                        failCount++;
                        Debug.LogError($"[MeroTools BatchUpload] {item.name} のアップロードに失敗: {rootEx}");
                    }
                    finally
                    {
                        for (int k = deactivatedChain.Count - 1; k >= 0; k--)
                        {
                            if (deactivatedChain[k])
                                deactivatedChain[k].SetActive(false);
                        }
                        Repaint();
                    }

                    await Task.Delay(300);
                }
            }
            finally
            {
                batchUploading = false;
                batchCurrentIndex = -1;
                batchCts?.Dispose();
                batchCts = null;
                batchProgressText = batchCancelRequested
                    ? $"中断しました（完了 {okCount} 体 / 失敗 {failCount} 体）"
                    : $"一括アップロード完了（成功 {okCount} 体 / 失敗 {failCount} 体）";
                Notice(batchProgressText, failCount > 0 ? MessageType.Warning : MessageType.Info);
                Repaint();
            }
        }

        static async Task<bool> WaitForSdkLoginAsync(int timeoutMs)
        {
            var apiUserType = BasicAvatarCore.FindType("VRC.Core.APIUser");
            if (apiUserType == null)
            {
                await Task.Delay(300);
                return true;
            }
            var isLoggedInProp = apiUserType.GetProperty("IsLoggedIn", BindingFlags.Static | BindingFlags.Public);
            var currentUserProp = apiUserType.GetProperty("CurrentUser", BindingFlags.Static | BindingFlags.Public);

            int elapsed = 0;
            while (elapsed < timeoutMs)
            {
                bool logged = isLoggedInProp != null && isLoggedInProp.GetValue(null) is bool b && b;
                object user = currentUserProp?.GetValue(null);
                if (logged && user != null)
                {
                    await Task.Delay(300);
                    return true;
                }
                await Task.Delay(250);
                elapsed += 250;
            }
            return false;
        }

        static object TryGetAvatarBuilder(Type panelType, Type builderApiType)
        {
            var tryGet = panelType.GetMethods(BindingFlags.Static | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "TryGetBuilder" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            if (tryGet == null) return null;
            var closed = tryGet.MakeGenericMethod(builderApiType);
            var args = new object[] { null };
            bool ok = (bool)closed.Invoke(null, args);
            return ok ? args[0] : null;
        }

        static async Task<object> ResolveVrcAvatarAsync(
            MethodInfo getAvatarMethod,
            Type vrcAvatarType,
            string blueprintId,
            string fallbackName,
            CancellationToken ct)
        {
            if (!string.IsNullOrEmpty(blueprintId))
            {
                var task = (Task)getAvatarMethod.Invoke(null, new object[] { blueprintId, true, ct });
                await task;
                var resultProp = task.GetType().GetProperty("Result");
                var existing = resultProp?.GetValue(task);
                if (existing != null)
                    return existing;
            }

            // New avatar fallback (only used if user explicitly checked an avatar without Blueprint ID)
            var created = Activator.CreateInstance(vrcAvatarType);
            var nameProp = vrcAvatarType.GetProperty("Name");
            nameProp?.SetValue(created, fallbackName);
            return created;
        }

        static string ShortError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "エラー";
            msg = msg.Replace("\r", " ").Replace("\n", " ").Trim();
            return msg.Length > 42 ? msg.Substring(0, 42) + "…" : msg;
        }
    }
}
