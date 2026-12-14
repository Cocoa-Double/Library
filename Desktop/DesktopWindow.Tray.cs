using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Properties - Tray

        /// <summary>트레이 아이콘을 띄우는지.</summary>
        public bool ShowTrayIcon
        {
            get { return _showTrayIcon; }
            set
            {
                if (_showTrayIcon == value)
                {
                    return;
                }

                _showTrayIcon = value;
                if (!_isInitialized)
                {
                    return;
                }

                UpdateTrayVisibility();

                //== 트레이가 사라지면 작업 표시줄 숨김을 풀어야 하므로 스타일도 다시 맞춥니다.
                ApplyStyle(false);
            }
        }

        #endregion

        #region Private Methods - Tray

        private void InitializeTray()
        {
            RebuildBuiltInTrayItems();
            DesktopTray.LeftClicked += OnTrayLeftClicked;
            DesktopTray.IconFailedChanged += OnTrayIconFailedChanged;
            DesktopTray.EnsurePump();
            _trayIconFailed = DesktopTray.IsIconFailed;
            UpdateTrayVisibility();
        }

        private void ShutdownTray()
        {
            DesktopTray.LeftClicked -= OnTrayLeftClicked;
            DesktopTray.IconFailedChanged -= OnTrayIconFailedChanged;
            DesktopTray.Hide();
            DesktopTray.SetBuiltInItems(null);
            DesktopTray.Shutdown();
        }

        private void UpdateTrayVisibility()
        {
            if (_showTrayIcon)
            {
                DesktopTray.Show(_trayTooltip, _trayIconPath);
            }
            else
            {
                DesktopTray.Hide();
            }
        }

        private void OnTrayLeftClicked()
        {
            if (_focusOnTrayClick)
            {
                Focus();
            }
        }

        //== 트레이 아이콘을 끝내 등록하지 못하면 숨긴 작업 표시줄 버튼이 유일한 길이므로 다시 보이게 합니다. 나중에 등록되면 설정대로 되돌립니다.
        private void OnTrayIconFailedChanged(bool failed)
        {
            _trayIconFailed = failed;
            if (failed)
            {
                _warnedHiddenWithoutTray = false;
            }

            ApplyStyle(false);
        }

        private void RebuildBuiltInTrayItems()
        {
            if (!_showBuiltInTrayItems || _trayLabels == null)
            {
                DesktopTray.SetBuiltInItems(null);
                return;
            }

            DesktopTrayLabels labels = _trayLabels;
            List<DesktopTrayItem> items = new List<DesktopTrayItem>();

            if (!string.IsNullOrEmpty(labels.alwaysOnTop))
            {
                items.Add(DesktopTray.CreateDetachedItem(labels.alwaysOnTop, () => SetAlwaysOnTop(!Settings.alwaysOnTop), () => Settings.alwaysOnTop));
            }

            if (!string.IsNullOrEmpty(labels.showInTaskbar))
            {
                //== 트레이가 없으면 숨길 수 없으므로(IsHiddenFromTaskbarEffective) 회색으로 둡니다.
                items.Add(DesktopTray.CreateDetachedItem(labels.showInTaskbar, () => SetHideFromTaskbar(!Settings.hideFromTaskbar), () => !Settings.hideFromTaskbar, () => _showTrayIcon));
            }

            if (!string.IsNullOrEmpty(labels.clickThrough))
            {
                items.Add(DesktopTray.CreateDetachedItem(labels.clickThrough, () => SetClickThroughEnabled(!Settings.clickThrough), () => Settings.clickThrough));
            }

            if (!string.IsNullOrEmpty(labels.opacity) && labels.opacitySteps != null && labels.opacitySteps.Length > 0)
            {
                DesktopTrayItem submenu = DesktopTray.CreateDetachedItem(labels.opacity, null, isSubmenu: true);
                for (int i = 0; i < labels.opacitySteps.Length; i++)
                {
                    int percent = Mathf.Clamp(labels.opacitySteps[i], Mathf.RoundToInt(DesktopWindowSettings.MinOpacity * 100f), 100);
                    float value = percent / 100f;
                    string format = string.IsNullOrEmpty(labels.opacityStepFormat) ? "{0}%" : labels.opacityStepFormat;
                    submenu.AddItem(string.Format(format, percent), () => SetOpacity(value), () => Mathf.Abs(Settings.opacity - value) < 0.005f);
                }

                items.Add(submenu);
            }

            if (!string.IsNullOrEmpty(labels.resetPosition))
            {
                items.Add(DesktopTray.CreateDetachedItem(labels.resetPosition, ResetPosition));
            }

            if (!string.IsNullOrEmpty(labels.launchOnStartup))
            {
                items.Add(DesktopTray.CreateDetachedItem(labels.launchOnStartup, () => SetLaunchOnStartup(!Settings.launchOnStartup), () => Settings.launchOnStartup, () => DesktopStartup.IsSupported));
            }

            if (!string.IsNullOrEmpty(labels.quit))
            {
                if (items.Count > 0)
                {
                    items.Add(DesktopTray.CreateDetachedItem(null, null, isSeparator: true));
                }

                items.Add(DesktopTray.CreateDetachedItem(labels.quit, Quit));
            }

            DesktopTray.SetBuiltInItems(items);
        }

        #endregion
    }
}
