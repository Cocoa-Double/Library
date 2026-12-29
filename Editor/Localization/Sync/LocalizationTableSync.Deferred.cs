using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.Localization;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Localization
{
    public static partial class LocalizationTableSync
    {
        #region Internal API - Deferred

        //== 에셋 GUID 묶음을 미뤄 둡니다. 저장(SessionState)은 묶음마다 한 번만 합니다.
        internal static void EnqueueGuids(List<string> guids, bool interactive)
        {
            bool added = false;
            for (int i = 0; i < guids.Count; i++)
            {
                if (!string.IsNullOrEmpty(guids[i]) && _pending.Add(guids[i]))
                {
                    added = true;
                }
            }

            if (interactive)
            {
                SessionState.SetBool(PendingInteractiveKey, true);
            }

            if (added)
            {
                SavePending();
            }

            if (_pending.Count > 0)
            {
                ScheduleFlush();
            }
        }

        //== 스크립트가 바뀌어 리로드를 기다려야 함을 표시합니다(임포트된 .cs 가 있을 때 후처리기가 부름).
        internal static void MarkAwaitReload()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, true);
            _settleFrames = 0;
        }

        #endregion

        #region Private Helpers - Deferred

        //== 도메인이 다시 로드됐다는 것은 스크립트가 새로 컴파일·로드됐다는 뜻이므로 리로드 대기 표시를 풉니다(afterAssemblyReload 에서도 한 번 더).
        //== 컴파일 시작·끝을 구독해 리로드 없이 끝나는 경우도 판단하고, 미뤄 둔 목록을 이어서 돌립니다.
        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
            AssemblyReloadEvents.afterAssemblyReload -= OnAfterAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload += OnAfterAssemblyReload;
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;

            string saved = SessionState.GetString(PendingKey, string.Empty);
            if (string.IsNullOrEmpty(saved))
            {
                return;
            }

            string[] guids = saved.Split(';');
            for (int i = 0; i < guids.Length; i++)
            {
                if (!string.IsNullOrEmpty(guids[i]))
                {
                    _pending.Add(guids[i]);
                }
            }

            if (_pending.Count > 0)
            {
                ScheduleFlush();
            }
        }

        private static void OnAfterAssemblyReload()
        {
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
        }

        private static void OnCompilationStarted(object context)
        {
            _compileRunning = true;
            _settleFrames = 0;
        }

        //== 컴파일이 끝났는데 어셈블리가 같아 리로드가 없을 수도 있으므로, 끝난 시점부터 다시 기다림을 셉니다(리로드가 오면 그쪽에서 풉니다).
        private static void OnCompilationFinished(object context)
        {
            _compileRunning = false;
            _settleFrames = 0;
        }

        private static void ScheduleFlush()
        {
            if (_isWaiting)
            {
                return;
            }

            _isWaiting = true;
            EditorApplication.update += FlushWhenReady;
        }

        //== 컴파일·갱신이 끝났고, 컴파일 오류가 없고, 리로드 대기가 풀린 첫 프레임에 미뤄 둔 테이블을 동기화합니다.
        private static void FlushWhenReady()
        {
            if (!CanSyncNow(true))
            {
                return;
            }

            EditorApplication.update -= FlushWhenReady;
            _isWaiting = false;
            _hasLoggedDeferred = false;
            _hasLoggedCompileFailed = false;

            List<string> paths = new List<string>(_pending.Count);
            foreach (string guid in _pending)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path))
                {
                    paths.Add(path);
                }
            }

            bool interactive = SessionState.GetBool(PendingInteractiveKey, false);
            _pending.Clear();
            SavePending();
            SessionState.EraseBool(PendingInteractiveKey);

            if (paths.Count > 0)
            {
                SyncPaths(paths, interactive);
            }
        }

        //== 지금 동기화해도 되는지. 안 되면 이유를 한 번만 알립니다. fromFlush 면 리로드 대기 표시를 스스로 풀지 판단합니다.
        private static bool CanSyncNow(bool fromFlush)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                _settleFrames = 0;
                LogDeferredOnce();
                return false;
            }

            if (EditorUtility.scriptCompilationFailed)
            {
                if (!_hasLoggedCompileFailed)
                {
                    _hasLoggedCompileFailed = true;
                    Log.Warning($"{LogTag} 스크립트 컴파일 오류가 있어 String Table 동기화를 미룹니다. 오류를 고치면 이어서 합니다.");
                }

                return false;
            }

            if (SessionState.GetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false))
            {
                if (!fromFlush || !TrySettleAwaitReload())
                {
                    LogDeferredOnce();
                    return false;
                }
            }

            return true;
        }

        //== 리로드 대기 표시가 영영 남지 않게 합니다. 컴파일이 진행 중이 아니고(시작 이벤트가 없었거나 끝남) 일정 프레임과 시간이 지나면,
        //== 코드가 실제로는 바뀌지 않아 리로드가 오지 않는 경우로 보고 표시를 풉니다. 리로드가 오면 Initialize 가 먼저 풉니다.
        private static bool TrySettleAwaitReload()
        {
            if (_compileRunning)
            {
                _settleFrames = 0;
                return false;
            }

            double now = EditorApplication.timeSinceStartup;
            if (_settleFrames == 0)
            {
                _settleStart = now;
            }

            _settleFrames++;
            if (_settleFrames < SettleFrames || now - _settleStart < SettleSeconds)
            {
                return false;
            }

            _settleFrames = 0;
            SessionState.SetBool(MasterTableSyncMarker.AwaitReloadSessionKey, false);
            return true;
        }

        private static void LogDeferredOnce()
        {
            if (!_hasLoggedDeferred)
            {
                _hasLoggedDeferred = true;
                Log.Info($"{LogTag} 컴파일/에셋 갱신/스크립트 리로드가 끝나면 String Table 동기화를 이어서 합니다.");
            }
        }

        //== 바로 돌릴 수 있으면 돌리고, 아니면 미룹니다. 미룰 때 대화형 여부도 함께 남깁니다.
        private static int RunOrDefer(List<string> paths, bool interactive)
        {
            if (!CanSyncNow(false))
            {
                List<string> guids = new List<string>(paths.Count);
                for (int i = 0; i < paths.Count; i++)
                {
                    guids.Add(AssetDatabase.AssetPathToGUID(paths[i]));
                }

                EnqueueGuids(guids, interactive);
                return 0;
            }

            return SyncPaths(paths, interactive);
        }

        private static void SavePending()
        {
            if (_pending.Count == 0)
            {
                SessionState.EraseString(PendingKey);
                return;
            }

            SessionState.SetString(PendingKey, string.Join(";", _pending));
        }

        #endregion
    }
}
