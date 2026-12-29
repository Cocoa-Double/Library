using System;
using System.Collections.Generic;
using UnityEngine;
using Spine.Unity;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

using SpineAnimation = Spine.Animation;
using SpineData = Spine.SkeletonData;
using SpineEvent = Spine.Event;
using SpineState = Spine.AnimationState;
using SpineTrackEntry = Spine.TrackEntry;

namespace Cocoa.Lib.Spine
{
    //== 대상이 꺼지거나 사라졌는지 매 프레임 확인하는 감시 루프(UniTask 가 있을 때).
    public partial class SpineAnimator
    {
        #region Private Helpers - Monitor

#if COCOALIB_UNITASK
        private void EnsureMonitoring()
        {
            if (_isMonitoring)
            {
                return;
            }

            _isMonitoring = true;
            _monitored.Add(this);
            if (!_isMonitorLoopRunning)
            {
                _isMonitorLoopRunning = true;
                MonitorLoopAsync(_monitorGeneration).Forget();
            }
        }

        //== 감시 목록의 인스턴스를 매 프레임 한 번씩 확인합니다. 진행 중인 재생이 없어진 인스턴스는 목록에서 뺍니다.
        //== 확인 도중(콜백 안의 Play)에 새로 들어온 인스턴스는 다음 프레임부터 확인합니다.
        private static async UniTaskVoid MonitorLoopAsync(int generation)
        {
            try
            {
                while (true)
                {
                    await UniTask.Yield();
                    if (generation != _monitorGeneration)
                    {
                        return;
                    }

                    int count = _monitored.Count;
                    int write = 0;
                    for (int read = 0; read < count; read++)
                    {
                        SpineAnimator animator = _monitored[read];
                        bool isKept;
                        try
                        {
                            isKept = animator.MonitorStep();
                        }
                        catch (Exception exception)
                        {
                            //== 한 인스턴스의 예외가 다른 인스턴스의 감시를 막지 않게 합니다. 예외가 난 인스턴스는 감시를 멈춥니다(다음 Play 에서 다시 시작합니다).
                            Debug.LogException(exception);
                            isKept = false;
                        }

                        if (isKept)
                        {
                            _monitored[write] = animator;
                            write++;
                        }
                        else
                        {
                            animator._isMonitoring = false;
                        }
                    }

                    //== 확인 도중 새로 들어온 인스턴스를 빈자리 뒤로 당깁니다.
                    for (int read = count; read < _monitored.Count; read++)
                    {
                        _monitored[write] = _monitored[read];
                        write++;
                    }

                    _monitored.RemoveRange(write, _monitored.Count - write);
                    if (_monitored.Count == 0)
                    {
                        return;
                    }
                }
            }
            finally
            {
                if (generation == _monitorGeneration)
                {
                    _isMonitorLoopRunning = false;
                }
            }
        }

        //== Complete 가 영영 오지 않는 경우를 확인해 끝냅니다. 진행 중인 재생이 없으면 false 를 돌려줘 감시 목록에서 빠집니다.
        //== 대상이 비활성화되거나 owner 술어가 false 가 되면 OwnerInactive, 대상이 다시 초기화되어 AnimationState 가 바뀌면 Interrupted 입니다.
        private bool MonitorStep()
        {
            //== 콜백 안에서 Play 가 불려 _entries 가 바뀔 수 있으므로 먼저 목록을 떠 둡니다.
            _monitorBuffer.Clear();
            foreach (PlayEntry entry in _entries.Values)
            {
                if (!entry.IsResolved)
                {
                    _monitorBuffer.Add(entry);
                }
            }

            if (_monitorBuffer.Count == 0)
            {
                return false;
            }

            try
            {
                //== 대상의 활성 여부는 한 번만 읽고, 콜백이 불려 바뀌었을 수 있는 재생 종료 뒤에만 다시 읽습니다.
                SpineState currentState = _target.AnimationState;
                bool isTargetActive = _target.IsActive;
                for (int i = 0; i < _monitorBuffer.Count; i++)
                {
                    PlayEntry entry = _monitorBuffer[i];
                    if (entry.IsResolved)
                    {
                        continue;
                    }

                    if (!IsOwnerAlive(entry, isTargetActive))
                    {
                        Resolve(entry, AnimationEndReason.OwnerInactive);
                        isTargetActive = _target.IsActive;
                    }
                    else if (!ReferenceEquals(entry.State, currentState))
                    {
                        Resolve(entry, AnimationEndReason.Interrupted);
                        isTargetActive = _target.IsActive;
                    }
                }
            }
            finally
            {
                _monitorBuffer.Clear();
            }

            return true;
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 감시 목록이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetMonitorStatics()
        {
            for (int i = 0; i < _monitored.Count; i++)
            {
                _monitored[i]._isMonitoring = false;
            }

            _monitored.Clear();
            _isMonitorLoopRunning = false;
            _monitorGeneration++;
        }
#endif

        #endregion
    }
}
