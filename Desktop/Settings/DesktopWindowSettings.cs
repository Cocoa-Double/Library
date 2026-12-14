using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 모니터 배치 하나에 대해 기억한 위치.
    /// </summary>
    /// <remarks>
    /// 모니터를 바꿔 끼우거나 노트북을 외부 모니터에서 떼면 배치 키가 달라져, 배치마다 따로 기억합니다. 원래 배치로 돌아오면 그때 위치가 다시 쓰입니다.
    /// </remarks>
    [Serializable]
    public sealed class DesktopPlacementRecord
    {
        /// <summary>DesktopPlacement.BuildLayoutKey 가 만든 모니터 배치 키.</summary>
        public string layoutKey;

        /// <summary>어느 모드의 위치인지. 캐릭터 창 모드는 창 왼쪽 위, 오버레이 모드는 끌기 대상의 데스크톱 위치입니다.</summary>
        public DesktopWindowMode mode;

        /// <summary>데스크톱 픽셀 x.</summary>
        public int x;

        /// <summary>데스크톱 픽셀 y(아래로 커짐).</summary>
        public int y;

        /// <summary>저장할 때 그 위치가 있던 모니터의 DPI. 복원 때 배율이 바뀌었는지 판단합니다.</summary>
        public int dpi;
    }

    /// <summary>
    /// 사용자가 바꿀 수 있는 데스크톱 창 설정. DesktopWindow 인스펙터의 기본값이자 저장 대상입니다.
    /// </summary>
    /// <remarks>
    /// JsonUtility 로 저장하므로 필드는 공개 필드이고, 저장 형식을 바꾸지 않으려면 필드 이름을 바꾸지 마세요.
    /// 실행 중 값을 바꿀 때는 이 객체를 직접 고치지 말고 DesktopWindow 의 Set 메서드를 쓰세요. 그래야 창에 적용되고 저장되며 SettingsChanged 가 발생합니다.
    /// </remarks>
    [Serializable]
    public sealed class DesktopWindowSettings
    {
        #region Constants

        /// <summary>너무 낮으면 창이 사실상 사라져 다시 찾기 어려워 하한을 둡니다.</summary>
        public const float MinOpacity = 0.1f;

        //== 기억할 배치 수 상한. 노트북을 여러 장소에서 쓰면 배치가 계속 늘어나므로 오래된 것부터 버립니다.
        internal const int MaxPlacementRecords = 16;

        #endregion

        #region Fields

        [Tooltip("CharacterWindow: 캐릭터 크기 창이 움직입니다. Overlay: 화면을 덮는 창 안에서 캐릭터가 움직입니다.")]
        public DesktopWindowMode mode = DesktopWindowMode.CharacterWindow;

        [Tooltip("Overlay 모드에서 창이 덮을 영역.")]
        public DesktopOverlayArea overlayArea = DesktopOverlayArea.PrimaryMonitor;

        [Tooltip("overlayArea 가 MonitorByIndex 일 때 쓸 모니터 번호. 0 은 주 모니터이고, 나머지는 운영체제가 알려 준 순서입니다.")]
        [Min(0)]
        public int overlayMonitorIndex;

        [Tooltip("다른 창보다 항상 위에 둡니다.")]
        public bool alwaysOnTop = true;

        [Tooltip("작업 표시줄과 Alt+Tab 목록에서 숨깁니다. 트레이 아이콘이 없으면 앱으로 돌아갈 길이 없어 적용하지 않습니다.")]
        public bool hideFromTaskbar;

        [Tooltip("창 전체 불투명도. 캐릭터 자체의 알파와 곱해집니다.")]
        [Range(MinOpacity, 1f)]
        public float opacity = 1f;

        [Tooltip("투명한 곳의 클릭을 뒤쪽 창으로 흘려보냅니다. 끄면 창 전체가 클릭을 받습니다.")]
        public bool clickThrough = true;

        [Tooltip("Windows 로그인 때 자동으로 실행합니다. 이 기본값은 저장본이 전혀 없는 첫 실행에서 켬일 때만 레지스트리에 씁니다. 끔이거나 저장을 껐거나 저장본이 손상됐으면 레지스트리 상태를 따르고, 그 뒤로는 저장된 설정을 따릅니다.")]
        public bool launchOnStartup;

        [Tooltip("끌어 놓을 때 화면 가장자리와 작업 표시줄 위쪽에 붙입니다.")]
        public bool snapToEdges = true;

        [Tooltip("끝낼 때 위치를 기억했다가 다음 실행 때 복원합니다.")]
        public bool rememberPosition = true;

        [Tooltip("마지막으로 자동 실행을 등록한 레지스트리 값 이름. 제품 이름이 바뀌었을 때 예전 값을 지우는 데 씁니다. 직접 고칠 일은 없습니다.")]
        public string startupValueName = string.Empty;

        [Tooltip("모니터 배치별로 기억한 위치. 직접 고칠 일은 없습니다.")]
        public List<DesktopPlacementRecord> placements = new List<DesktopPlacementRecord>();

        #endregion

        #region Public Methods

        /// <summary>깊은 복사본을 만듭니다.</summary>
        public DesktopWindowSettings Clone()
        {
            DesktopWindowSettings clone = new DesktopWindowSettings();
            clone.CopyFrom(this);
            return clone;
        }

        /// <summary>다른 설정의 값을 모두 복사합니다. 위치 기록은 새 객체로 복사해 서로 공유하지 않습니다.</summary>
        public void CopyFrom(DesktopWindowSettings source)
        {
            if (source == null || ReferenceEquals(source, this))
            {
                return;
            }

            mode = source.mode;
            overlayArea = source.overlayArea;
            overlayMonitorIndex = source.overlayMonitorIndex;
            alwaysOnTop = source.alwaysOnTop;
            hideFromTaskbar = source.hideFromTaskbar;
            opacity = source.opacity;
            clickThrough = source.clickThrough;
            launchOnStartup = source.launchOnStartup;
            snapToEdges = source.snapToEdges;
            rememberPosition = source.rememberPosition;
            startupValueName = source.startupValueName;

            placements = new List<DesktopPlacementRecord>();
            if (source.placements == null)
            {
                return;
            }

            for (int i = 0; i < source.placements.Count; i++)
            {
                DesktopPlacementRecord record = source.placements[i];
                if (record != null)
                {
                    placements.Add(new DesktopPlacementRecord { layoutKey = record.layoutKey, mode = record.mode, x = record.x, y = record.y, dpi = record.dpi });
                }
            }
        }

        /// <summary>범위를 벗어난 값을 바로잡습니다. 저장본을 읽은 뒤와 인스펙터에서 바꾼 뒤 부릅니다.</summary>
        public void Sanitize()
        {
            //== 저장본은 JsonUtility 가 정수로 읽어 정의되지 않은 enum 값(손상, 이후 버전의 값)이 들어올 수 있습니다.
            if (!Enum.IsDefined(typeof(DesktopWindowMode), mode))
            {
                mode = DesktopWindowMode.CharacterWindow;
            }

            if (!Enum.IsDefined(typeof(DesktopOverlayArea), overlayArea))
            {
                overlayArea = DesktopOverlayArea.PrimaryMonitor;
            }

            opacity = Mathf.Clamp(float.IsNaN(opacity) ? 1f : opacity, MinOpacity, 1f);
            overlayMonitorIndex = Mathf.Max(0, overlayMonitorIndex);
            if (startupValueName == null)
            {
                startupValueName = string.Empty;
            }

            if (placements == null)
            {
                placements = new List<DesktopPlacementRecord>();
            }

            placements.RemoveAll(record => record == null || string.IsNullOrEmpty(record.layoutKey) || !Enum.IsDefined(typeof(DesktopWindowMode), record.mode));
        }

        /// <summary>배치 키와 모드에 맞는 기억된 위치를 찾습니다.</summary>
        public DesktopPlacementRecord FindPlacement(string layoutKey, DesktopWindowMode placementMode)
        {
            if (placements == null)
            {
                return null;
            }

            for (int i = 0; i < placements.Count; i++)
            {
                DesktopPlacementRecord record = placements[i];
                if (record != null && record.mode == placementMode && record.layoutKey == layoutKey)
                {
                    return record;
                }
            }

            return null;
        }

        /// <summary>위치를 기록합니다. 같은 배치 키와 모드가 있으면 덮어쓰고, 가장 최근 것을 맨 뒤에 둡니다.</summary>
        public void SetPlacement(string layoutKey, DesktopWindowMode placementMode, Vector2Int position, int dpi)
        {
            if (string.IsNullOrEmpty(layoutKey))
            {
                return;
            }

            if (placements == null)
            {
                placements = new List<DesktopPlacementRecord>();
            }

            DesktopPlacementRecord record = FindPlacement(layoutKey, placementMode);
            if (record != null)
            {
                placements.Remove(record);
            }
            else
            {
                record = new DesktopPlacementRecord { layoutKey = layoutKey, mode = placementMode };
            }

            record.x = position.x;
            record.y = position.y;
            record.dpi = dpi;
            placements.Add(record);

            //== 오래된 것(앞쪽)부터 버립니다.
            while (placements.Count > MaxPlacementRecords)
            {
                placements.RemoveAt(0);
            }
        }

        #endregion
    }
}
