using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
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

            public bool CanSelect => go && IsValidBlueprintId(blueprintId) && !duplicateId;
        }

        const string PendingRestoreKey = "MeroTools.BatchUpload.PendingRestore";

        // C-04, CR-04 & #8: Process-wide shared state including item list so reopening the window never throws ArgumentNullException.
        static bool s_batchUploadBusy;
        static bool s_batchCancelRequested;
        static CancellationTokenSource s_batchCts;
        static string s_batchProgressText = "";
        static List<BatchUploadItem> s_batchUploadItems;
        static int s_batchScannedSceneHandle = -1;
        static BuildTarget s_batchScannedPlatform;

        [InitializeOnLoadMethod]
        static void RegisterBatchUploadRecovery()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= RestorePendingActiveStates;
            AssemblyReloadEvents.beforeAssemblyReload += RestorePendingActiveStates;
            EditorApplication.delayCall += RestorePendingActiveStates;
        }

        static bool IsValidBlueprintId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            string trimmed = id.Trim();
            return trimmed.StartsWith("avtr_", StringComparison.Ordinal) && trimmed.Length >= 10;
        }

        // W-01: Merge new pending restore IDs with any existing unresolved IDs instead of overwriting.
        static List<string> MergePendingRestore(List<GameObject> deactivatedChain)
        {
            var added = new List<string>();
            if (deactivatedChain == null || deactivatedChain.Count == 0)
                return added;

            var existing = new List<string>(
                SessionState.GetString(PendingRestoreKey, "")
                    .Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
            );
            var set = new HashSet<string>(existing, StringComparer.Ordinal);
            foreach (var go in deactivatedChain)
            {
                if (!go) continue;
                string gid = GlobalObjectId.GetGlobalObjectIdSlow(go).ToString();
                added.Add(gid);
                if (set.Add(gid))
                    existing.Add(gid);
            }
            if (existing.Count > 0)
                SessionState.SetString(PendingRestoreKey, string.Join("|", existing));
            return added;
        }

        // W-01: Remove only the IDs that were successfully restored, preserving any unresolved records.
        static void RemoveRestoredIds(HashSet<string> restoredIds)
        {
            if (restoredIds == null || restoredIds.Count == 0) return;
            var remaining = SessionState.GetString(PendingRestoreKey, "")
                .Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(id => !restoredIds.Contains(id))
                .ToList();
            if (remaining.Count > 0)
                SessionState.SetString(PendingRestoreKey, string.Join("|", remaining));
            else
                SessionState.EraseString(PendingRestoreKey);
        }

        // #7: Keep unresolved GlobalObjectIds instead of erasing them prematurely.
        static void RestorePendingActiveStates()
        {
            string raw = SessionState.GetString(PendingRestoreKey, "");
            if (string.IsNullOrEmpty(raw)) return;

            var parts = raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            var unresolved = new List<string>();
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (GlobalObjectId.TryParse(parts[i], out var gid))
                {
                    var obj = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(gid) as GameObject;
                    if (obj)
                    {
                        if (obj.activeSelf) obj.SetActive(false);
                    }
                    else
                    {
                        unresolved.Add(parts[i]);
                    }
                }
            }

            if (unresolved.Count > 0)
            {
                unresolved.Reverse();
                SessionState.SetString(PendingRestoreKey, string.Join("|", unresolved));
            }
            else
            {
                SessionState.EraseString(PendingRestoreKey);
            }
        }

        // ==================== 5. 一括アップロード ====================
        void FinishBatchUploadSubTab()
        {
            var activeScene = SceneManager.GetActiveScene();
            // CR-04 & #10: Auto-rescan when idle; if busy and list is somehow null, still render progress/cancel UI safely.
            if (!s_batchUploadBusy && (s_batchUploadItems == null || s_batchScannedSceneHandle != activeScene.handle))
                RefreshBatchUploadList();

            var items = s_batchUploadItems ?? new List<BatchUploadItem>();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader("シーン内アバター 一括アップロード（既存ID更新）", Pink);
                Small("現在のHierarchyにある既存Blueprint ID付きアバター（非表示を含む）を1体ずつ順番にビルド＆上書きアップロードします。");
                Small("※事前にVRChat SDK Control Panelでログインしてください。非表示アバターはビルド時のみ一時表示し、終了後に元へ戻します。");
                GUILayout.Space(4);

                using (new EditorGUI.DisabledScope(s_batchUploadBusy))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("一覧を再スキャン", GUILayout.Height(CompactHeight)))
                        RefreshBatchUploadList();
                    if (GUILayout.Button("対象を全選択", GUILayout.Width(96), GUILayout.Height(CompactHeight)))
                    {
                        foreach (var it in items)
                            it.selected = it.CanSelect;
                    }
                    if (GUILayout.Button("全解除", GUILayout.Width(58), GUILayout.Height(CompactHeight)))
                    {
                        foreach (var it in items) it.selected = false;
                    }
                }
            }

            Space();

            int selectedCount = items.Count(x => x.selected && x.CanSelect);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                SectionHeader($"対象アバター一覧（{selectedCount} / {items.Count} 体選択中）", Cyan);
                if (items.Count == 0)
                {
                    Small("現在のシーンにVRCAvatarDescriptor付きのアバターが見つかりません。");
                }
                else
                {
                    foreach (var it in items)
                    {
                        if (!it.go) continue;
                        DrawBatchUploadRow(it);
                    }
                }
            }

            Space();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (s_batchUploadBusy)
                {
                    SectionHeader("実行中…", Amber);
                    P(s_batchProgressText);
                    GUILayout.Space(4);
                    ColorButton(
                        s_batchCancelRequested ? "中断待機中…" : "■ 中断する",
                        () =>
                        {
                            s_batchCancelRequested = true;
                            try { s_batchCts?.Cancel(); } catch { }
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
                    if (!string.IsNullOrEmpty(s_batchProgressText))
                    {
                        GUILayout.Space(4);
                        Small(s_batchProgressText);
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
                    // C-03: Disable selection for avatars without valid Blueprint ID or with duplicate IDs.
                    using (new EditorGUI.DisabledScope(s_batchUploadBusy || !it.CanSelect))
                    {
                        bool next = EditorGUILayout.Toggle(it.CanSelect && it.selected, GUILayout.Width(18));
                        it.selected = it.CanSelect && next;
                    }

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

                if (!IsValidBlueprintId(it.blueprintId))
                {
                    Small("⚠ 有効な Blueprint ID 未設定のため対象外（新規作成はVRChat SDKから実行してください）");
                }
                else if (it.duplicateId)
                {
                    Small($"⚠ Blueprint ID 重複のため対象外: {it.blueprintId}");
                }
                else
                {
                    Small($"ID: {it.blueprintId}");
                }
            }
        }

        void RefreshBatchUploadList()
        {
            s_batchUploadItems = new List<BatchUploadItem>();
            s_batchScannedPlatform = EditorUserBuildSettings.activeBuildTarget;
            var descType = Gate.Avatar;
            if (descType == null) return;

            var activeScene = SceneManager.GetActiveScene();
            s_batchScannedSceneHandle = activeScene.handle;
            if (!activeScene.IsValid() || !activeScene.isLoaded || EditorSceneManager.IsPreviewScene(activeScene)) return;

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
                if (IsValidBlueprintId(id))
                {
                    idCounts.TryGetValue(id, out int c);
                    idCounts[id] = c + 1;
                }
            }

            foreach (var go in found)
            {
                string id = ids[go];
                bool valid = IsValidBlueprintId(id);
                bool dup = valid && idCounts.TryGetValue(id, out int c) && c > 1;
                s_batchUploadItems.Add(new BatchUploadItem
                {
                    go = go,
                    name = go.name,
                    blueprintId = id,
                    originallyActive = go.activeSelf,
                    duplicateId = dup,
                    selected = valid && !dup,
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
            return (field?.GetValue(pm) as string ?? "").Trim();
        }

        void SafeRepaint()
        {
            if (this) Repaint();
        }

        void SafeNotice(string msg, MessageType type = MessageType.Info)
        {
            if (this) Notice(msg, type);
        }

        async void StartBatchUpload()
        {
            // C-04: Acquire process-wide lock BEFORE any await or dialog.
            if (s_batchUploadBusy || s_batchUploadItems == null) return;
            s_batchUploadBusy = true;
            s_batchCancelRequested = false;

            CancellationTokenSource localCts = new CancellationTokenSource();
            s_batchCts = localCts;
            int okCount = 0, failCount = 0, skipCount = 0;
            bool started = false;
            bool fatalError = false;
            int totalQueued = 0;

            try
            {
                var currentScene = SceneManager.GetActiveScene();
                var currentPlatform = EditorUserBuildSettings.activeBuildTarget;
                if (currentScene.handle != s_batchScannedSceneHandle || currentPlatform != s_batchScannedPlatform)
                {
                    SafeNotice("スキャン後にシーンまたはビルドターゲットが変更されたため中止しました。一覧を再スキャンしてください。", MessageType.Warning);
                    return;
                }

                var queue = s_batchUploadItems.Where(x => x.selected && x.CanSelect).ToList();
                totalQueued = queue.Count;
                if (queue.Count == 0) return;

                // CR-01 / #10: Re-validate all Blueprint IDs & scene ownership right before confirmation.
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var it in queue)
                {
                    if (!it.go || it.go.scene.handle != s_batchScannedSceneHandle)
                    {
                        SafeNotice($"「{it.name}」が対象シーンに存在しないため中止しました。一覧を再スキャンしてください。", MessageType.Warning);
                        return;
                    }
                    string liveId = GetBlueprintId(it.go);
                    if (!IsValidBlueprintId(liveId) || !string.Equals(liveId, it.blueprintId, StringComparison.Ordinal))
                    {
                        SafeNotice($"「{it.name}」の Blueprint ID が変更または無効なため中止しました。一覧を再スキャンしてください。", MessageType.Warning);
                        return;
                    }
                    if (!seenIds.Add(liveId))
                    {
                        SafeNotice($"選択対象内で Blueprint ID ({liveId}) が重複しているため中止しました。", MessageType.Warning);
                        return;
                    }
                }

                string summaryLines = string.Join("\n", queue.Take(8).Select(q => $"・{q.name} ({q.blueprintId})"));
                if (queue.Count > 8) summaryLines += $"\n…ほか {queue.Count - 8} 体";

                if (!EditorUtility.DisplayDialog(
                    "一括アップロードの確認",
                    $"対象プラットフォーム: {currentPlatform}\n" +
                    $"対象シーン: {currentScene.name}\n" +
                    $"選択した {queue.Count} 体の既存アバターを順番にビルド＆上書きアップロードします。\n\n" +
                    $"{summaryLines}\n\n開始してよろしいですか？",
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
                    SafeNotice("VRChat Avatars SDK API が見つかりません。SDKが正しく導入されているか確認してください。", MessageType.Error);
                    return;
                }

                s_batchProgressText = "VRChat SDK のログイン状態を確認中…";
                SafeRepaint();

                EditorWindow.GetWindow(panelType, false, "VRChat SDK", false);
                string currentUserId = await WaitForSdkLoginUserIdAsync(5000, localCts.Token);
                if (s_batchCancelRequested || localCts.IsCancellationRequested)
                    return;
                if (string.IsNullOrEmpty(currentUserId))
                {
                    SafeNotice("VRChat SDK Control Panel でログインが完了していません。SDKパネルでログインしてから再度実行してください。", MessageType.Warning);
                    return;
                }

                object builder = TryGetAvatarBuilder(panelType, builderApiType);
                if (builder == null)
                {
                    SafeNotice("VRChat SDK Control Panel のビルダーを取得できませんでした。SDKパネルでログイン状態を確認してください。", MessageType.Error);
                    return;
                }

                var getAvatarMethod = vrcApiType.GetMethod(
                    "GetAvatar",
                    BindingFlags.Static | BindingFlags.Public,
                    null,
                    new[] { typeof(string), typeof(bool), typeof(CancellationToken) },
                    null
                );
                var buildAndUploadMethod = builderApiType.GetMethod(
                    "BuildAndUpload",
                    new[] { typeof(GameObject), vrcAvatarType, typeof(string), typeof(CancellationToken) }
                );
                if (getAvatarMethod == null || buildAndUploadMethod == null)
                {
                    SafeNotice("VRChat SDK の BuildAndUpload / GetAvatar API の取得に失敗しました。", MessageType.Error);
                    return;
                }

                started = true;
                foreach (var it in queue)
                {
                    it.status = "未処理";
                    it.isError = false;
                    it.isDone = false;
                }

                for (int i = 0; i < queue.Count; i++)
                {
                    if (s_batchCancelRequested || localCts.IsCancellationRequested)
                        break;

                    if (EditorUserBuildSettings.activeBuildTarget != currentPlatform ||
                        SceneManager.GetActiveScene().handle != s_batchScannedSceneHandle)
                    {
                        s_batchCancelRequested = true;
                        break;
                    }

                    var item = queue[i];
                    if (!item.go || item.go.scene.handle != s_batchScannedSceneHandle)
                    {
                        item.status = "スキップ: 対象消失";
                        skipCount++;
                        continue;
                    }

                    string currentId = GetBlueprintId(item.go);
                    if (!IsValidBlueprintId(currentId) || !string.Equals(currentId, item.blueprintId, StringComparison.Ordinal))
                    {
                        item.status = "スキップ: ID不一致";
                        skipCount++;
                        continue;
                    }

                    item.status = "ビルド＆アップロード中…";
                    s_batchProgressText = $"[{i + 1}/{queue.Count}] {item.name} を処理中…";
                    SafeRepaint();

                    var deactivatedChain = new List<GameObject>();
                    var addedRestoreIds = new List<string>();
                    try
                    {
                        // W-02: Fetch existing VRCAvatar BEFORE temporarily activating hidden avatars to minimize dirty window.
                        object vrcAvatar = await FetchExistingVrcAvatarAsync(getAvatarMethod, currentId, localCts.Token);
                        if (s_batchCancelRequested || localCts.IsCancellationRequested)
                        {
                            item.status = "中断";
                            break;
                        }

                        if (!ValidateFetchedVrcAvatar(vrcAvatar, currentId, currentUserId, out string vrcErr))
                            throw new InvalidOperationException(vrcErr);

                        // W-03 & CR-01: Re-verify object liveness, scene, active scene, platform, and Blueprint ID right before BuildAndUpload.
                        if (!item.go || item.go.scene.handle != s_batchScannedSceneHandle ||
                            SceneManager.GetActiveScene().handle != s_batchScannedSceneHandle ||
                            EditorUserBuildSettings.activeBuildTarget != currentPlatform)
                        {
                            throw new InvalidOperationException("API取得中にシーンまたはビルドターゲットが変更されたため中止しました。");
                        }

                        string postFetchId = GetBlueprintId(item.go);
                        if (!IsValidBlueprintId(postFetchId) || !string.Equals(postFetchId, currentId, StringComparison.Ordinal))
                            throw new InvalidOperationException("API取得中に Blueprint ID が変更・解除されたため中止しました。");

                        // #7 & W-01: Record inactive chain (merged with existing unresolved IDs) BEFORE SetActive(true).
                        for (var t = item.go.transform; t != null; t = t.parent)
                        {
                            if (!t.gameObject.activeSelf)
                                deactivatedChain.Add(t.gameObject);
                        }
                        addedRestoreIds = MergePendingRestore(deactivatedChain);
                        for (int k = 0; k < deactivatedChain.Count; k++)
                            deactivatedChain[k].SetActive(true);

                        var uploadTask = (Task)buildAndUploadMethod.Invoke(
                            builder, new object[] { item.go, vrcAvatar, null, localCts.Token });
                        await uploadTask;

                        item.status = "✦ 完了";
                        item.isDone = true;
                        okCount++;
                    }
                    catch (OperationCanceledException)
                    {
                        item.status = "中断";
                        s_batchCancelRequested = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        var rootEx = UnwrapException(ex);
                        if (rootEx is OperationCanceledException)
                        {
                            item.status = "中断";
                            s_batchCancelRequested = true;
                            break;
                        }
                        item.status = "✕ 失敗: " + ShortError(rootEx.Message);
                        item.isError = true;
                        failCount++;
                        Debug.LogError($"[MeroTools BatchUpload] {item.name} のアップロードに失敗: {rootEx}");
                    }
                    finally
                    {
                        var restoredIds = new HashSet<string>(StringComparer.Ordinal);
                        for (int k = deactivatedChain.Count - 1; k >= 0; k--)
                        {
                            if (deactivatedChain[k])
                            {
                                deactivatedChain[k].SetActive(false);
                                if (k < addedRestoreIds.Count)
                                    restoredIds.Add(addedRestoreIds[k]);
                            }
                        }
                        RemoveRestoredIds(restoredIds);
                        SafeRepaint();
                    }

                    await Task.Delay(300);
                }
            }
            catch (OperationCanceledException)
            {
                s_batchCancelRequested = true;
            }
            catch (Exception ex)
            {
                fatalError = true;
                var rootEx = UnwrapException(ex);
                Debug.LogError($"[MeroTools BatchUpload] 初期化または処理中にエラー: {rootEx}");
                s_batchProgressText = "エラーにより停止: " + ShortError(rootEx.Message);
                SafeNotice("一括アップロード中にエラーが発生しました: " + ShortError(rootEx.Message), MessageType.Error);
            }
            finally
            {
                if (ReferenceEquals(s_batchCts, localCts))
                    s_batchCts = null;
                localCts?.Dispose();
                s_batchUploadBusy = false;

                if (!fatalError)
                {
                    if (started)
                    {
                        int unprocessed = Math.Max(0, totalQueued - okCount - failCount - skipCount);
                        s_batchProgressText = s_batchCancelRequested
                            ? $"中断（成功 {okCount} / 失敗 {failCount} / スキップ {skipCount} / 未処理 {unprocessed}）"
                            : $"一括アップロード終了（成功 {okCount} / 失敗 {failCount} / スキップ {skipCount}）";
                        SafeNotice(s_batchProgressText, (failCount > 0 || s_batchCancelRequested) ? MessageType.Warning : MessageType.Info);
                    }
                    else if (s_batchCancelRequested)
                    {
                        s_batchProgressText = "アップロード開始前に中断しました。";
                    }
                    else
                    {
                        s_batchProgressText = "";
                    }
                }
                SafeRepaint();
            }
        }

        static async Task<string> WaitForSdkLoginUserIdAsync(int timeoutMs, CancellationToken ct)
        {
            var apiUserType = BasicAvatarCore.FindType("VRC.Core.APIUser");
            if (apiUserType == null)
                return null;

            var isLoggedInProp = apiUserType.GetProperty("IsLoggedIn", BindingFlags.Static | BindingFlags.Public);
            var currentUserProp = apiUserType.GetProperty("CurrentUser", BindingFlags.Static | BindingFlags.Public);
            if (isLoggedInProp == null || currentUserProp == null)
                return null;

            int elapsed = 0;
            while (elapsed < timeoutMs && !ct.IsCancellationRequested)
            {
                try
                {
                    bool logged = isLoggedInProp.GetValue(null) is bool b && b;
                    object user = currentUserProp.GetValue(null);
                    if (logged && user != null)
                    {
                        var idProp = user.GetType().GetProperty("id", BindingFlags.Instance | BindingFlags.Public);
                        string uid = idProp?.GetValue(user) as string;
                        if (!string.IsNullOrWhiteSpace(uid))
                        {
                            await Task.Delay(300, ct);
                            return uid.Trim();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                catch
                {
                    return null;
                }
                try { await Task.Delay(250, ct); } catch (OperationCanceledException) { return null; }
                elapsed += 250;
            }
            return null;
        }

        static bool ValidateFetchedVrcAvatar(object vrcAvatar, string expectedId, string currentUserId, out string error)
        {
            error = "";
            if (vrcAvatar == null)
            {
                error = $"既存アバター情報（{expectedId}）を取得できませんでした。";
                return false;
            }

            var type = vrcAvatar.GetType();
            string fetchedId = GetMemberString(type, vrcAvatar, "ID") ?? GetMemberString(type, vrcAvatar, "id");
            if (!IsValidBlueprintId(fetchedId) || !string.Equals(fetchedId.Trim(), expectedId, StringComparison.Ordinal))
            {
                error = $"取得したアバターID（{fetchedId ?? "空"}）が対象ID（{expectedId}）と一致しません。";
                return false;
            }

            // W-04: Fail safely if authorId cannot be resolved or does not match currentUserId.
            string authorId = GetMemberString(type, vrcAvatar, "AuthorId") ?? GetMemberString(type, vrcAvatar, "authorId");
            if (string.IsNullOrWhiteSpace(authorId) || string.IsNullOrWhiteSpace(currentUserId) ||
                !string.Equals(authorId.Trim(), currentUserId, StringComparison.Ordinal))
            {
                error = $"アバター所有者（{authorId ?? "取得不可"}）が現在のログインユーザーと一致しないため中止しました。";
                return false;
            }

            return true;
        }

        static string GetMemberString(Type t, object obj, string name)
        {
            var prop = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop != null) return prop.GetValue(obj) as string;
            var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null) return field.GetValue(obj) as string;
            return null;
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

        static async Task<object> FetchExistingVrcAvatarAsync(
            MethodInfo getAvatarMethod,
            string blueprintId,
            CancellationToken ct)
        {
            var task = (Task)getAvatarMethod.Invoke(null, new object[] { blueprintId, true, ct });
            await task;
            var resultProp = task.GetType().GetProperty("Result");
            return resultProp?.GetValue(task);
        }

        static Exception UnwrapException(Exception ex)
        {
            while (ex is TargetInvocationException tie && tie.InnerException != null)
                ex = tie.InnerException;
            return ex.GetBaseException();
        }

        static string ShortError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "エラー";
            msg = msg.Replace("\r", " ").Replace("\n", " ").Trim();
            return msg.Length > 42 ? msg.Substring(0, 42) + "…" : msg;
        }
    }
}
