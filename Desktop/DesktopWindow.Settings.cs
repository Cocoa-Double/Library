using System;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Public Methods - Settings

        /// <summary>창 모드를 바꿉니다. 창 크기와 위치를 새 모드에 맞게 다시 잡습니다.</summary>
        public void SetMode(DesktopWindowMode mode)
        {
            if (!EnsureInitialized(nameof(SetMode)))
            {
                return;
            }

            if (Settings.mode == mode)
            {
                return;
            }

            //== 떠나는 모드의 위치를 먼저 기억해 두어야 나중에 돌아왔을 때 복원됩니다.
            RecordPlacement();
            EndDrag();
            Settings.mode = mode;
            CommitSettings(false, true);
        }

        /// <summary>Overlay 모드에서 덮을 영역을 바꿉니다.</summary>
        public void SetOverlayArea(DesktopOverlayArea area, int monitorIndex = 0)
        {
            if (!EnsureInitialized(nameof(SetOverlayArea)))
            {
                return;
            }

            monitorIndex = Mathf.Max(0, monitorIndex);
            if (Settings.overlayArea == area && Settings.overlayMonitorIndex == monitorIndex)
            {
                return;
            }

            Settings.overlayArea = area;
            Settings.overlayMonitorIndex = monitorIndex;
            CommitSettings(false, Settings.mode == DesktopWindowMode.Overlay);
        }

        /// <summary>항상 위를 켜거나 끕니다.</summary>
        public void SetAlwaysOnTop(bool alwaysOnTop)
        {
            if (!EnsureInitialized(nameof(SetAlwaysOnTop)))
            {
                return;
            }

            if (Settings.alwaysOnTop == alwaysOnTop)
            {
                return;
            }

            Settings.alwaysOnTop = alwaysOnTop;
            CommitSettings(true, false);
        }

        /// <summary>작업 표시줄과 Alt+Tab 에서 숨길지. 트레이 아이콘이 꺼져 있으면 저장만 하고 적용하지 않습니다.</summary>
        public void SetHideFromTaskbar(bool hide)
        {
            if (!EnsureInitialized(nameof(SetHideFromTaskbar)))
            {
                return;
            }

            if (Settings.hideFromTaskbar == hide)
            {
                return;
            }

            Settings.hideFromTaskbar = hide;
            CommitSettings(true, false);
        }

        /// <summary>창 불투명도(0.1~1).</summary>
        public void SetOpacity(float opacity)
        {
            if (!EnsureInitialized(nameof(SetOpacity)))
            {
                return;
            }

            opacity = Mathf.Clamp(opacity, DesktopWindowSettings.MinOpacity, 1f);
            if (Mathf.Approximately(Settings.opacity, opacity))
            {
                return;
            }

            Settings.opacity = opacity;
            CommitSettings(true, false);
        }

        /// <summary>클릭 통과를 쓸지. 끄면 창 전체가 클릭을 받습니다.</summary>
        public void SetClickThroughEnabled(bool enabled)
        {
            if (!EnsureInitialized(nameof(SetClickThroughEnabled)))
            {
                return;
            }

            if (Settings.clickThrough == enabled)
            {
                return;
            }

            Settings.clickThrough = enabled;
            _clickThrough.Invalidate();
            CommitSettings(false, false);
        }

        /// <summary>Windows 로그인 때 자동 실행할지. 레지스트리에 바로 씁니다.</summary>
        public void SetLaunchOnStartup(bool enabled)
        {
            if (!EnsureInitialized(nameof(SetLaunchOnStartup)))
            {
                return;
            }

            if (Settings.launchOnStartup == enabled && DesktopStartup.IsEnabled == enabled)
            {
                return;
            }

            //== 레지스트리에 쓰지 못하면 설정을 바꾸지 않습니다. 설정과 실제 상태가 어긋나면 트레이 체크 표시가 거짓이 됩니다.
            if (DesktopStartup.IsSupported && !DesktopStartup.SetEnabled(enabled))
            {
                Log.Warning("[DesktopWindow] 자동 실행 설정을 레지스트리에 쓰지 못해 설정을 그대로 둡니다.", LogColor.Yellow);
                return;
            }

            Settings.launchOnStartup = enabled;
            Settings.startupValueName = DesktopStartup.ValueName;
            CommitSettings(false, false);
        }

        /// <summary>끌어 놓을 때 가장자리에 붙일지.</summary>
        public void SetSnapToEdges(bool snap)
        {
            if (!EnsureInitialized(nameof(SetSnapToEdges)))
            {
                return;
            }

            if (Settings.snapToEdges == snap)
            {
                return;
            }

            Settings.snapToEdges = snap;
            CommitSettings(false, false);
        }

        /// <summary>위치를 기억할지. 끄면 기억한 위치도 지웁니다.</summary>
        public void SetRememberPosition(bool remember)
        {
            if (!EnsureInitialized(nameof(SetRememberPosition)))
            {
                return;
            }

            if (Settings.rememberPosition == remember)
            {
                return;
            }

            Settings.rememberPosition = remember;
            if (!remember)
            {
                Settings.placements.Clear();
            }

            CommitSettings(false, false);
        }

        /// <summary>
        /// 설정을 통째로 적용합니다. 넘긴 객체는 복사하므로 나중에 고쳐도 영향이 없습니다. Settings 를 직접 고친 뒤 ApplySettings(Settings) 로 반영해도 됩니다.
        /// </summary>
        public void ApplySettings(DesktopWindowSettings settings)
        {
            if (!EnsureInitialized(nameof(ApplySettings)))
            {
                return;
            }

            if (settings == null)
            {
                return;
            }

            DesktopWindowMode previousMode = Settings.mode;
            bool previousStartup = DesktopStartup.IsEnabled;
            if (!ReferenceEquals(settings, _runtime))
            {
                _runtime.CopyFrom(settings);
            }

            _runtime.Sanitize();
            _runtime.startupValueName = DesktopStartup.ValueName;
            if (DesktopStartup.IsSupported && previousStartup != _runtime.launchOnStartup && !DesktopStartup.Reapply(_runtime.launchOnStartup))
            {
                Log.Warning("[DesktopWindow] 자동 실행 설정을 레지스트리에 쓰지 못해 레지스트리 상태를 따릅니다.", LogColor.Yellow);
                _runtime.launchOnStartup = DesktopStartup.IsEnabled;
            }

            if (previousMode != _runtime.mode)
            {
                EndDrag();
            }

            _clickThrough.Invalidate();
            CommitSettings(true, true);
        }

        /// <summary>인스펙터 기본값으로 되돌리고 저장본을 지웁니다(위치 기록 포함).</summary>
        public void ResetSettings()
        {
            if (!EnsureInitialized(nameof(ResetSettings)))
            {
                return;
            }

            _store?.Delete();
            ApplySettings(_settings);
        }

        /// <summary>트레이 내장 항목 문구를 바꿉니다. 현지화에 씁니다.</summary>
        public void SetTrayLabels(DesktopTrayLabels labels)
        {
            if (labels == null)
            {
                return;
            }

            _trayLabels = labels.Clone();
            RebuildBuiltInTrayItems();
        }

        /// <summary>보류 중인 설정을 바로 기록합니다. 보통은 자동으로 기록되므로 부를 일이 없습니다.</summary>
        public void SaveNow()
        {
            if (_runtime == null)
            {
                return;
            }

            RecordPlacement();
            _store?.Save(_runtime);
        }

        #endregion

        #region Private Methods - Settings

        //== 초기화 전에는 _runtime 이 없어 Settings 가 인스펙터 기본값(직렬화된 값)을 가리킵니다. 그대로 바꾸면 기본값이 바뀌거나 Awake 에서 덮이므로 막습니다.
        private bool EnsureInitialized(string api)
        {
            if (_isInitialized && _runtime != null)
            {
                return true;
            }

            Log.Warning($"[DesktopWindow] {api} 는 DesktopWindow 가 초기화(Awake)된 뒤에 부르세요. 지금 호출은 무시합니다. 기본값은 인스펙터에서 바꾸세요.", LogColor.Yellow);
            return false;
        }

        //== 설정 변경의 공통 마무리. 창에 적용하고, 저장을 예약하고, 알립니다.
        private void CommitSettings(bool styleChanged, bool layoutChanged)
        {
            if (styleChanged)
            {
                ApplyStyle(false);
            }

            if (layoutChanged)
            {
                ApplyLayout(true);
            }

            _store?.MarkDirty(_runtime);

            try
            {
                SettingsChanged?.Invoke(Settings);
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] SettingsChanged 처리 중 예외.\n{exception}");
            }
        }

        #endregion
    }
}
