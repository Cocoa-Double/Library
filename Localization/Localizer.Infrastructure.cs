using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Collection;
using Cocoa.Lib.Util;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using BoolSource = Cysharp.Threading.Tasks.UniTaskCompletionSource<bool>;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
using BoolSource = System.Threading.Tasks.TaskCompletionSource<bool>;
#endif

namespace Cocoa.Lib.Localization
{
    public static partial class Localizer
    {
        #region Private Helpers - Async

        //== Addressables 핸들이 끝날 때까지 프레임마다 PercentComplete 를 진행률 [from, to] 에 옮겨 보고합니다.
        //== 실패하면 OperationException 을 경고로 남기고 false 입니다. 세대가 바뀌면 아무것도 보고하지 않고 false 입니다.
        //== 핸들은 해제하지 않습니다. 소유자(호출자 또는 StringDatabase)가 관리합니다.
        private static async BoolTask WaitHandleAsync(AsyncOperationHandle handle, LocalizationStage stage, float from, float to, string detail, int epoch)
        {
            if (!handle.IsValid())
            {
                Log.Warning($"{LogTag} 유효하지 않은 핸들입니다: {stage} {detail}");
                return false;
            }

            while (!handle.IsDone)
            {
                ReportProgress(stage, Mathf.Lerp(from, to, handle.PercentComplete), detail);
                await AsyncCompat.NextFrame();
                if (epoch != _epoch)
                {
                    return false;
                }

                //== 기다리는 사이 다른 코드가 핸들을 해제하면 IsDone 을 읽을 수 없습니다.
                if (!handle.IsValid())
                {
                    Log.Warning($"{LogTag} 기다리는 중에 핸들이 해제됐습니다: {stage} {detail}");
                    return false;
                }
            }

            if (handle.Status != AsyncOperationStatus.Succeeded)
            {
                Log.Warning($"{LogTag} 비동기 작업 실패({stage} {detail}): {handle.OperationException}");
                return false;
            }

            ReportProgress(stage, to, detail);
            return true;
        }

        #endregion

        #region Internal API - Targets

        /// <summary>UI 컴포넌트를 언어 알림 대상에 넣습니다. 이미 들어 있으면 아무것도 하지 않습니다. O(1).</summary>
        /// <remarks>
        /// 대상이 기억한 번호가 실제로 그 자리를 가리킬 때만 이미 등록된 것으로 봅니다.
        /// 도메인 리로드를 끈 에디터에서 목록이 비워졌거나 번호가 어긋난 대상이 영영 등록되지 않는 일을 막기 위해서입니다.
        /// </remarks>
        internal static void RegisterTarget(ILocalizedTarget target)
        {
            _targets.Add(target);
        }

        /// <summary>
        /// 알림 대상에서 뺍니다. 마지막 대상을 빈 자리로 옮기고(swap-remove) 그 대상의 번호를 고쳐, 목록 중간을 당기지 않습니다. O(1).
        /// </summary>
        internal static void UnregisterTarget(ILocalizedTarget target)
        {
            _targets.Remove(target);
        }

        #endregion

        #region Private Helpers - Progress & Events

        //== 등록된 UI 컴포넌트에 언어 적용을 알립니다. 대상이 알림 안에서 다른 대상을 켜고 끌 수 있으므로 복사본으로 돕니다(대상마다 예외를 따로 잡음).
        private static void NotifyTargets(bool initialized)
        {
            _targets.ForEachSnapshot(NotifyTarget, initialized, ReportTargetError);
        }

        private static void BeginOperation(IProgress<LocalizationProgress> progress)
        {
            _progressTargets.Clear();
            if (progress != null)
            {
                _progressTargets.Add(progress);
            }

            _progress = new LocalizationProgress(LocalizationStage.None, 0f, null);
        }

        private static void EndOperation()
        {
            _progressTargets.Clear();
        }

        //== 한 작업 안에서 Value 가 줄지 않게 막습니다. 준비기가 진행률을 되돌려 보고해도 로딩 막대가 뒤로 가지 않습니다.
        //== 직전 보고와 단계, 값, 대상이 모두 같으면 보내지 않습니다. 핸들을 기다리는 루프가 매 프레임 같은 값을 보내 구독자가 UI 를 헛되이 갱신하지 않게 합니다.
        private static void ReportProgress(LocalizationStage stage, float value, string detail)
        {
            if (value < _progress.Value)
            {
                value = _progress.Value;
            }

            if (value > 1f)
            {
                value = 1f;
            }

            if (stage == _progress.Stage && value == _progress.Value && string.Equals(detail ?? string.Empty, _progress.Detail, StringComparison.Ordinal))
            {
                return;
            }

            _progress = new LocalizationProgress(stage, value, detail);
            for (int i = 0; i < _progressTargets.Count; i++)
            {
                SafeReport(_progressTargets[i], _progress);
            }
        }

        private static void SafeReport(IProgress<LocalizationProgress> target, LocalizationProgress value)
        {
            try
            {
                target.Report(value);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 진행률 구독자에서 예외 발생: {e}");
            }
        }

        #endregion
    }
}
