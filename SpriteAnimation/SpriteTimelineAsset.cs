using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 하나에 딸린 타임라인 모음입니다. 시트의 애니메이션과 프레임을 레이어로 겹친 타임라인을 여러 개 담고,
    /// 구우면 겹친 결과를 텍스처로 만들어 같은 시트에 평범한 프레임과 애니메이션으로 넣습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 편집과 굽기는 에디터의 타임라인 창(메뉴 Cocoa > Lib > Sprite Timeline, 또는 이 에셋 더블클릭)에서 합니다.
    /// 구운 텍스처는 이 에셋 옆에 "에셋이름_0.png" 처럼 저장되고, 스프라이트는 이 에셋의 하위 에셋이 됩니다.
    /// 시트가 그 스프라이트를 참조하므로 이 에셋은 빌드에도 들어갑니다. 실행 중에는 데이터만 담고 아무 일도 하지 않습니다.
    /// </para>
    /// <para>
    /// 다시 구우면 이 에셋이 만든 프레임과 애니메이션만 바꾸고, 직접 만든 같은 이름의 애니메이션이나 프레임은 덮어쓰지 않습니다.
    /// 소유는 이름과 함께 "결과를 넣은 시트(Baked Sheet)" 와 "이 에셋의 GUID" 로 확인하므로, 에셋을 복제하거나 대상 시트를 바꿔도 다른 시트의 이름을 자기 것으로 여기지 않습니다.
    /// 시트를 다시 굽거나 가져오면 이 에셋이 만든 프레임은 그대로 남고, 타임라인도 자동으로 다시 굽습니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(fileName = "SpriteTimeline", menuName = "Cocoa/Lib/Sprite Timeline", order = 213)]
    public sealed class SpriteTimelineAsset : SpriteSheetDerivedAsset
    {
        #region Serialized Fields

        [Tooltip("재료를 가져오고 결과를 넣을 시트.")]
        [SerializeField] private SpriteSheetAsset _sheet;

        [SerializeField] private List<SpriteTimeline> _timelines = new List<SpriteTimeline>();

        [SerializeField] private SpriteTimelineOutputSettings _output = new SpriteTimelineOutputSettings();

        #endregion

        #region Properties

        /// <summary>재료를 가져오고 결과를 넣을 시트. 에디터에서 바꿀 때는 이전 시트의 결과를 정리하는 에디터 도구를 쓰세요.</summary>
        public SpriteSheetAsset Sheet
        {
            get { return _sheet; }
            set { _sheet = value; }
        }

        /// <summary>타임라인 목록.</summary>
        public List<SpriteTimeline> Timelines
        {
            get { return _timelines; }
        }

        /// <summary>굽기 설정.</summary>
        public SpriteTimelineOutputSettings Output
        {
            get
            {
                if (_output == null)
                {
                    _output = new SpriteTimelineOutputSettings();
                }

                return _output;
            }
        }

        /// <summary>결과를 넣는 대상 시트(Sheet). 소유 확인의 기준입니다.</summary>
        public override SpriteSheetAsset OwnershipSheet
        {
            get { return _sheet; }
        }

        #endregion

        #region Public API

        /// <summary>이름이 같은 타임라인. 없으면 null.</summary>
        public SpriteTimeline FindTimeline(string timelineName)
        {
            if (string.IsNullOrEmpty(timelineName))
            {
                return null;
            }

            for (int i = 0; i < _timelines.Count; i++)
            {
                SpriteTimeline timeline = _timelines[i];
                if (timeline != null && string.Equals(timeline.name, timelineName, StringComparison.Ordinal))
                {
                    return timeline;
                }
            }

            return null;
        }

        #endregion
    }

    /// <summary>타임라인을 구울 때의 텍스처 설정입니다. 필터, 1 유닛당 픽셀 수는 시트의 굽기 설정을 따릅니다.</summary>
    [Serializable]
    public sealed class SpriteTimelineOutputSettings
    {
        [Tooltip("프레임 사이 여백(픽셀).")]
        public int padding = 1;

        [Tooltip("프레임 가장자리 픽셀을 바깥으로 늘려 채울 두께(픽셀). 확대·필터링·압축 때 테두리에 틈이 보이는 것을 막습니다.")]
        public int extrude = 1;

        [Tooltip("텍스처 한 장의 최대 크기. 넘치면 여러 장으로 나눕니다. 겹친 그림 하나도 이 크기를 넘을 수 없습니다.")]
        public int maxSize = 2048;

        [Tooltip("겹친 결과의 투명한 가장자리를 잘라 내 텍스처를 아낍니다. 피벗은 그대로 유지됩니다.")]
        public bool trimTransparent = true;
    }
}
