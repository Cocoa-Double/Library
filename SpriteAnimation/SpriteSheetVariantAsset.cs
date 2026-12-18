using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 원본 시트에서 스킨 시트를 만드는 변형 에셋입니다. 원본의 프레임과 애니메이션을 그대로 옮기되 그림에 규칙(지금은 색 바꾸기)을 적용해 결과 시트에 넣습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 결과 시트의 프레임 이름, 피벗, 기준점, 애니메이션 이름과 길이, 이벤트는 원본과 같습니다. 그래서 재생 코드는 그대로 두고
    /// SpriteAnimatorBase.SwapSheet 로 결과 시트로 갈아입히면 같은 애니메이션이 같은 시각부터 새 그림으로 이어집니다.
    /// </para>
    /// <para>
    /// 굽기는 에디터에서 합니다(인스펙터의 굽기 버튼). 구운 텍스처는 이 에셋 옆에 "에셋이름_0.png" 로 저장되고 스프라이트는 이 에셋의 하위 에셋이 됩니다.
    /// 원본 시트를 다시 굽거나 가져오면 이 에셋도 자동으로 다시 굽습니다(한 번이라도 구운 뒤).
    /// </para>
    /// <para>
    /// 원본 시트에 타임라인 에셋이 구워 넣은 프레임과 애니메이션도 기본으로 함께 옮깁니다(IncludeTimelineOutputs). 그래서 스킨 흐름은
    /// "타임라인을 기본 시트에 굽기 → 그 시트를 원본으로 하는 변형 에셋이 색만 바꿔 스킨 시트 만들기" 이고, 타임라인을 다시 구우면 변형도 이어서 다시 굽습니다.
    /// 결과 시트에는 이 에셋이 넣은 프레임과 애니메이션 말고 다른 것도 함께 들어갈 수 있으며, 다시 구울 때 그것들은 건드리지 않습니다.
    /// </para>
    /// <para>실행 중에는 데이터만 담고 아무 일도 하지 않습니다.</para>
    /// </remarks>
    [CreateAssetMenu(fileName = "SpriteSheetVariant", menuName = "Cocoa/Lib/Sprite Sheet Variant", order = 216)]
    public sealed class SpriteSheetVariantAsset : ScriptableObject
    {
        #region Serialized Fields

        [Tooltip("그림을 가져올 원본 시트.")]
        [SerializeField] private SpriteSheetAsset _source;

        [Tooltip("결과를 넣을 시트. 원본과 달라야 합니다. 인스펙터의 '결과 시트 만들기' 로 만들 수 있습니다.")]
        [SerializeField] private SpriteSheetAsset _output;

        //== 새 에셋은 켠 상태로 만듭니다. 이미 저장된 에셋의 값(false 포함)은 그대로 읽습니다.
        [Tooltip("원본 시트에 타임라인 에셋이 구워 넣은 프레임과 애니메이션도 색을 바꿔 옮깁니다(기본 켬). 끄면 원본 시트의 타임라인 결과와, 그 결과 프레임을 쓰는 애니메이션을 옮기지 않습니다.")]
        [SerializeField] private bool _includeTimelineOutputs = true;

        [Tooltip("색 바꾸기 규칙. 위에서부터 보고, 한 픽셀에는 처음 맞는 규칙 하나만 적용합니다.")]
        [SerializeField] private List<SpriteColorSwapRule> _colorRules = new List<SpriteColorSwapRule>();

        [Tooltip("구운 텍스처. 에디터 굽기 도구가 채웁니다.")]
        [SerializeField] private List<Texture2D> _pages = new List<Texture2D>();

        //== 마지막으로 구웠을 때의 원본, 규칙, 텍스처 내용 요약. 다시 구워야 하는지 판단하는 데 씁니다.
        [SerializeField] private string _bakedSignature;

        //== 결과를 마지막으로 넣은 시트. 소유 목록은 이 시트에서만 뜻이 있습니다.
        [SerializeField] private SpriteSheetAsset _bakedSheet;

        //== 소유 목록을 기록한 에셋의 GUID. 복제한 에셋은 GUID 가 달라 물려받은 소유 목록을 버립니다.
        [SerializeField] private string _ownerGuid;

        //== 이 에셋이 결과 시트에 넣은 프레임과 애니메이션 이름. 다시 구울 때 이것만 바꿉니다.
        [SerializeField] private List<string> _ownedFrames = new List<string>();

        [SerializeField] private List<string> _ownedClips = new List<string>();

        #endregion

        #region Fields

        [NonSerialized] private HashSet<string> _ownedFrameSet;
        [NonSerialized] private HashSet<string> _ownedClipSet;

        #endregion

        #region Properties

        /// <summary>그림을 가져올 원본 시트.</summary>
        public SpriteSheetAsset Source
        {
            get { return _source; }
            set { _source = value; }
        }

        /// <summary>결과를 넣을 시트. 에디터에서 바꿀 때는 이전 결과를 정리하는 에디터 도구를 쓰세요.</summary>
        public SpriteSheetAsset Output
        {
            get { return _output; }
            set { _output = value; }
        }

        /// <summary>원본 시트의 타임라인 결과도 옮길지. 새 에셋의 기본값은 true 입니다.</summary>
        public bool IncludeTimelineOutputs
        {
            get { return _includeTimelineOutputs; }
            set { _includeTimelineOutputs = value; }
        }

        /// <summary>색 바꾸기 규칙 목록.</summary>
        public List<SpriteColorSwapRule> ColorRules
        {
            get { return _colorRules; }
        }

        /// <summary>구운 텍스처 목록. 에디터 굽기 도구가 채웁니다.</summary>
        public List<Texture2D> Pages
        {
            get { return _pages; }
        }

        /// <summary>마지막으로 구웠을 때의 요약. 에디터 굽기 도구가 씁니다.</summary>
        public string BakedSignature
        {
            get { return _bakedSignature; }
            set { _bakedSignature = value; }
        }

        /// <summary>결과를 마지막으로 넣은 시트. 없으면 null.</summary>
        public SpriteSheetAsset BakedSheet
        {
            get { return _bakedSheet; }
        }

        /// <summary>소유 목록을 기록한 에셋의 GUID. 에디터 굽기 도구가 씁니다.</summary>
        public string OwnerGuid
        {
            get { return _ownerGuid; }
            set { _ownerGuid = value; }
        }

        /// <summary>이 에셋이 결과 시트에 넣은 프레임 이름.</summary>
        public IReadOnlyList<string> OwnedFrames
        {
            get { return _ownedFrames; }
        }

        /// <summary>이 에셋이 결과 시트에 넣은 애니메이션 이름.</summary>
        public IReadOnlyList<string> OwnedClips
        {
            get { return _ownedClips; }
        }

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            InvalidateCaches();
        }

        private void OnValidate()
        {
            InvalidateCaches();
        }

        #endregion

        #region Public API

        /// <summary>지금 결과 시트에서 이 이름의 애니메이션을 이 에셋이 만들었는지. 결과를 넣은 시트와 지금 결과 시트가 다르면 false.</summary>
        public bool OwnsClip(string clipName)
        {
            if (clipName == null || _bakedSheet == null || _bakedSheet != _output)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedClipSet.Contains(clipName);
        }

        /// <summary>지금 결과 시트에서 이 이름의 프레임을 이 에셋이 만들었는지(이름 기준). 결과를 넣은 시트와 지금 결과 시트가 다르면 false.</summary>
        public bool OwnsFrame(string frameName)
        {
            if (frameName == null || _bakedSheet == null || _bakedSheet != _output)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedFrameSet.Contains(frameName);
        }

        /// <summary>굽기 결과를 기록합니다. 에디터 굽기 도구가 씁니다.</summary>
        public void SetOwnedOutput(SpriteSheetAsset bakedSheet, List<string> frames, List<string> clips)
        {
            _bakedSheet = bakedSheet;
            _ownedFrames.Clear();
            CopyInto(frames, _ownedFrames);
            _ownedClips.Clear();
            CopyInto(clips, _ownedClips);
            InvalidateCaches();
        }

        /// <summary>소유 기록(결과 시트, 소유 이름, 요약)을 지웁니다. 텍스처 목록은 지우지 않습니다.</summary>
        public void ClearOwnedOutput()
        {
            _bakedSheet = null;
            _bakedSignature = null;
            _ownedFrames.Clear();
            _ownedClips.Clear();
            InvalidateCaches();
        }

        /// <summary>소유 이름 캐시를 비웁니다. Undo 나 에디터 도구가 목록을 직접 바꾼 뒤 부릅니다.</summary>
        public void InvalidateCaches()
        {
            _ownedFrameSet = null;
            _ownedClipSet = null;
        }

        #endregion

        #region Private Helpers

        private void EnsureOwnedCache()
        {
            if (_ownedFrameSet == null)
            {
                _ownedFrameSet = new HashSet<string>(_ownedFrames, StringComparer.Ordinal);
            }

            if (_ownedClipSet == null)
            {
                _ownedClipSet = new HashSet<string>(_ownedClips, StringComparer.Ordinal);
            }
        }

        private static void CopyInto(List<string> source, List<string> destination)
        {
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                destination.Add(source[i]);
            }
        }

        #endregion
    }

    /// <summary>
    /// 색 바꾸기 규칙 하나입니다. 맞는 프레임의 맞는 영역에서 from 색 픽셀을 to 색으로 바꿉니다. 알파는 원본 그대로 둡니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 프레임 거르기: Frame Filter 에 쉼표로 나눈 이름 패턴을 적습니다. * 는 아무 글자 여러 개, ? 는 한 글자입니다. 앞에 ! 를 붙이면 그 패턴에 맞는 프레임을 뺍니다.
    /// 비우면 모든 프레임입니다. 예: "idle_*, walk_*", "*, !hang_*".
    /// </para>
    /// <para>
    /// 영역: 기준점과 같은 좌표(피벗에서 떨어진 픽셀, 오른쪽·위쪽이 양수)의 사각형입니다. 픽셀 가운데가 사각형 안이면 들어간 것으로 봅니다.
    /// 포함 영역이 하나도 없는 규칙은 프레임 전체가 대상입니다. 포함 영역이 있는 규칙은 그 프레임에 쓰이는 포함 영역 중 하나 안이어야 하며,
    /// 영역마다 준 프레임 패턴 때문에 그 프레임에 쓰이는 포함 영역이 하나도 없으면 그 프레임은 이 규칙의 대상이 아닙니다(프레임 전체로 넓어지지 않음).
    /// 제외 영역 안의 픽셀은 언제나 빠집니다(예: 머리카락). 정면 프레임과 측면 프레임의 머리 위치가 다르면 영역마다 프레임 패턴을 나눠 적습니다.
    /// </para>
    /// <para>
    /// 색 비교는 RGB 만 봅니다. 허용 오차가 0 이면 정확히 같은 색만(도트 그림의 기본), 크면 채널마다 차이가 그 이하인 색까지 바꿉니다. 완전히 투명한 픽셀은 건너뜁니다.
    /// 대응표에서 처음 맞는 줄을 씁니다. 바꾸는 판단은 언제나 원본 색으로 하므로 규칙끼리 결과가 이어지지 않습니다.
    /// </para>
    /// </remarks>
    [Serializable]
    public sealed class SpriteColorSwapRule
    {
        [Tooltip("규칙 이름. 표시용입니다.")]
        public string label;

        [Tooltip("끄면 이 규칙을 쓰지 않습니다.")]
        public bool enabled = true;

        [Tooltip("적용할 프레임 이름 패턴. 쉼표로 나누고, * ? 를 쓰고, ! 로 시작하면 뺍니다. 비우면 모든 프레임.")]
        public string frameFilter;

        [Tooltip("채널마다 이만큼까지 다른 색도 같은 색으로 봅니다. 도트 그림은 0.")]
        [Range(0, 64)]
        public int tolerance;

        [Tooltip("색 대응표. 위에서부터 처음 맞는 줄을 씁니다.")]
        public List<SpriteColorPair> colors = new List<SpriteColorPair>();

        [Tooltip("적용 영역. 포함 영역이 하나도 없으면 프레임 전체가 대상입니다. 포함 영역이 있으면 그 프레임에 쓰이는(패턴이 맞는) 포함 영역 안만 바꾸며, 그런 영역이 없는 프레임은 바꾸지 않습니다. 제외 영역은 언제나 뺍니다.")]
        public List<SpriteColorRegion> regions = new List<SpriteColorRegion>();
    }

    /// <summary>색 대응 한 줄.</summary>
    [Serializable]
    public sealed class SpriteColorPair
    {
        [Tooltip("바꿀 색. 알파는 보지 않습니다.")]
        public Color32 from = new Color32(0, 0, 0, 255);

        [Tooltip("바뀐 색. 알파는 원본 픽셀의 알파를 씁니다.")]
        public Color32 to = new Color32(0, 0, 0, 255);
    }

    /// <summary>색 바꾸기를 적용하거나 뺄 사각형 영역.</summary>
    [Serializable]
    public sealed class SpriteColorRegion
    {
        [Tooltip("켜면 이 영역을 뺍니다(예: 머리카락). 끄면 이 영역만 포함합니다.")]
        public bool exclude;

        [Tooltip("피벗에서 떨어진 픽셀(오른쪽·위쪽이 양수)로 적은 사각형. x, y 는 왼쪽 아래 모서리입니다.")]
        public RectInt rect = new RectInt(-8, 0, 16, 16);

        [Tooltip("이 영역을 쓸 프레임 이름 패턴. 비우면 규칙이 적용되는 모든 프레임. 포함 영역에 패턴을 주면, 패턴이 맞는 포함 영역이 하나도 없는 프레임은 이 규칙에서 빠집니다.")]
        public string frameFilter;
    }
}
