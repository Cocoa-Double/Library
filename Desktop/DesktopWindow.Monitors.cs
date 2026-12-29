using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Private Methods - Click Through

        private void TickClickThrough(float now)
        {
            _clickThrough.MinInterval = Settings.mode == DesktopWindowMode.Overlay ? Mathf.Max(_minEvaluateInterval, _overlayMinEvaluateInterval) : _minEvaluateInterval;

            bool suspended = IsDragging || AppLifecycle.IsPaused || _host.IsMinimized;
            if (!_clickThrough.Evaluate(_host, now, Settings.clickThrough, suspended))
            {
                return;
            }

            _host.SetClickThrough(IsClickThrough);
            NotifyClickThroughChanged();
        }

        private void NotifyClickThroughChanged()
        {
            bool clickThrough = IsClickThrough;
            SafeEvent.Raise(ClickThroughChanged, clickThrough, LogTag, nameof(ClickThroughChanged));
        }

        #endregion

        #region Private Methods - Monitors

        private void PollDisplayChange(float now)
        {
            int count = _host.DisplayChangeCount;
            if (count == _seenDisplayChangeCount && now < _nextMonitorPoll)
            {
                return;
            }

            _seenDisplayChangeCount = count;
            _nextMonitorPoll = now + MonitorPollInterval;

            string previous = _layoutKey;
            RefreshMonitors();
            if (previous == _layoutKey)
            {
                return;
            }

            //== 배치가 바뀌면 새 배치에서 기억한 위치로 옮기고(없으면 보이는 곳으로 밀어 넣고), Overlay 는 덮을 영역을 다시 계산합니다.
            ApplyLayout(true);
            ForceReapply();

            SafeEvent.Raise(DisplayChanged, LogTag, nameof(DisplayChanged));
        }

        private void RefreshMonitors()
        {
            _host.GetMonitors(_monitors);
            _layoutKey = DesktopPlacement.BuildLayoutKey(_monitors);
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 인스턴스가 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _current = null;
        }

        #endregion
    }
}
