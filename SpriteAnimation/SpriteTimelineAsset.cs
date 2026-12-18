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
    /// <para>
    /// 스킨: Skins 에 "재료 시트 → 결과 시트" 쌍을 더하면 같은 타임라인 정의를 쌍마다 따로 굽습니다. 스킨 시트(SpriteSheetVariantAsset 의 결과)마다 타임라인 에셋을 복제하지 않아도 되므로
    /// 타임라인을 고치면 모든 스킨에 함께 반영됩니다. 쌍마다 소유 기록과 텍스처를 따로 가져 한쪽을 다시 구워도 다른 쪽은 그대로입니다.
    /// 위의 Sheet 와 기록은 기본 쌍(재료 = 결과 = Sheet)이며 예전과 똑같이 동작합니다. 스킨 목록이 비어 있으면 예전과 같습니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(fileName = "SpriteTimeline", menuName = "Cocoa/Lib/Sprite Timeline", order = 213)]
    public sealed class SpriteTimelineAsset : ScriptableObject
    {
        #region Serialized Fields

        [Tooltip("재료를 가져오고 결과를 넣을 시트.")]
        [SerializeField] private SpriteSheetAsset _sheet;

        [SerializeField] private List<SpriteTimeline> _timelines = new List<SpriteTimeline>();

        [SerializeField] private SpriteTimelineOutputSettings _output = new SpriteTimelineOutputSettings();

        [Tooltip("구운 텍스처. 모든 타임라인이 함께 씁니다.")]
        [SerializeField] private List<Texture2D> _pages = new List<Texture2D>();

        //== 마지막으로 구웠을 때의 타임라인, 설정, 재료 요약. 다시 구워야 하는지 판단하는 데 씁니다.
        [SerializeField] private string _bakedSignature;

        //== 결과를 마지막으로 넣은 시트. 소유 목록은 이 시트에서만 뜻이 있습니다.
        [SerializeField] private SpriteSheetAsset _bakedSheet;

        //== 소유 목록을 기록한 에셋의 GUID. 복제한 에셋은 GUID 가 달라 물려받은 소유 목록을 버립니다.
        [SerializeField] private string _ownerGuid;

        //== 이 에셋이 시트에 넣은 프레임과 애니메이션 이름. 다시 구울 때 이것만 바꿉니다.
        [SerializeField] private List<string> _ownedFrames = new List<string>();

        [SerializeField] private List<string> _ownedClips = new List<string>();

        [Tooltip("같은 타임라인을 다른 시트(스킨)에도 굽는 쌍 목록. 비우면 위의 Sheet 에만 굽습니다.")]
        [SerializeField] private List<SpriteTimelineSkin> _skins = new List<SpriteTimelineSkin>();

        #endregion

        #region Fields

        //== 소유 이름을 빨리 찾는 캐시. 목록을 바꾸는 메서드와 OnEnable, OnValidate 에서 비웁니다.
        [NonSerialized] private HashSet<string> _ownedFrameSet;
        [NonSerialized] private HashSet<string> _ownedClipSet;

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

        /// <summary>스킨 쌍 목록. 기본 쌍(Sheet)은 들어 있지 않습니다.</summary>
        public List<SpriteTimelineSkin> Skins
        {
            get
            {
                if (_skins == null)
                {
                    _skins = new List<SpriteTimelineSkin>();
                }

                return _skins;
            }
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

        /// <summary>지금 대상 시트에서 이 이름의 애니메이션을 이 에셋이 만들었는지. 결과를 넣은 시트와 대상 시트가 다르면 false.</summary>
        public bool OwnsClip(string clipName)
        {
            if (clipName == null || _bakedSheet == null || _bakedSheet != _sheet)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedClipSet.Contains(clipName);
        }

        /// <summary>지금 대상 시트에서 이 이름의 프레임을 이 에셋이 만들었는지(이름 기준). 결과를 넣은 시트와 대상 시트가 다르면 false.</summary>
        public bool OwnsFrame(string frameName)
        {
            if (frameName == null || _bakedSheet == null || _bakedSheet != _sheet)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedFrameSet.Contains(frameName);
        }

        /// <summary>굽기 결과를 기록합니다. 에디터 굽기 도구가 씁니다.</summary>
        public void SetOwnedOutput(SpriteSheetAsset bakedSheet, IEnumerable<string> frames, IEnumerable<string> clips)
        {
            _bakedSheet = bakedSheet;
            _ownedFrames.Clear();
            _ownedFrames.AddRange(frames);
            _ownedClips.Clear();
            _ownedClips.AddRange(clips);
            InvalidateOwnedCache();
        }

        /// <summary>소유 기록(결과 시트, 소유 이름, 요약)을 지웁니다. 텍스처 목록은 지우지 않습니다.</summary>
        public void ClearOwnedOutput()
        {
            _bakedSheet = null;
            _bakedSignature = null;
            _ownedFrames.Clear();
            _ownedClips.Clear();
            InvalidateOwnedCache();
        }

        /// <summary>이 이름의 애니메이션을 소유 목록에서 뺍니다. 시트 가져오기가 같은 이름의 태그로 덮어쓸 때 씁니다.</summary>
        public bool ReleaseClip(string clipName)
        {
            bool removed = _ownedClips.Remove(clipName);
            InvalidateOwnedCache();
            return removed;
        }

        /// <summary>소유 이름 캐시를 비웁니다(스킨 쌍 포함). Undo 나 에디터 도구가 목록을 직접 바꾼 뒤 부릅니다.</summary>
        public void InvalidateCaches()
        {
            InvalidateOwnedCache();
            if (_skins == null)
            {
                return;
            }

            for (int i = 0; i < _skins.Count; i++)
            {
                _skins[i]?.InvalidateCaches();
            }
        }

        /// <summary>id 가 같은 스킨 쌍. 없으면 null.</summary>
        public SpriteTimelineSkin FindSkin(string skinId)
        {
            if (string.IsNullOrEmpty(skinId) || _skins == null)
            {
                return null;
            }

            for (int i = 0; i < _skins.Count; i++)
            {
                SpriteTimelineSkin skin = _skins[i];
                if (skin != null && string.Equals(skin.id, skinId, StringComparison.Ordinal))
                {
                    return skin;
                }
            }

            return null;
        }

        #endregion

        #region Private Helpers

        private void InvalidateOwnedCache()
        {
            _ownedFrameSet = null;
            _ownedClipSet = null;
        }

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

        #endregion
    }

    /// <summary>
    /// 타임라인 에셋의 스킨 쌍 하나입니다. 재료 시트에서 블록의 애니메이션·프레임을 찾아 겹치고, 결과를 결과 시트에 넣습니다.
    /// 소유 기록(결과 시트, 소유 이름, 요약, 텍스처)은 쌍마다 따로라 다른 쌍이나 기본 쌍과 섞이지 않습니다.
    /// </summary>
    /// <remarks>
    /// 보통 재료 시트와 결과 시트는 같은 스킨 시트입니다(변형 에셋이 옮긴 원본 애니메이션을 재료로, 겹친 결과도 같은 시트에). 재료 시트를 비우면 결과 시트를 재료로 씁니다.
    /// 결과 시트는 기본 Sheet 나 다른 쌍의 결과 시트와 달라야 합니다. id 는 텍스처 표시와 스프라이트 이름에 쓰이므로 만든 뒤 바꾸지 마세요.
    /// </remarks>
    [Serializable]
    public sealed class SpriteTimelineSkin
    {
        #region Fields

        [Tooltip("쌍을 구분하는 고유 값. 에디터가 만들며 바꾸지 마세요.")]
        public string id;

        [Tooltip("표시용 이름. 구운 텍스처 파일 이름에도 쓰입니다. 비우면 결과 시트 이름.")]
        public string name;

        [Tooltip("재료 시트. 비우면 결과 시트를 재료로 씁니다.")]
        public SpriteSheetAsset materialSheet;

        [Tooltip("결과를 넣을 시트(보통 스킨 시트).")]
        public SpriteSheetAsset outputSheet;

        [Tooltip("이 쌍이 구운 텍스처. 에디터 굽기 도구가 채웁니다.")]
        public List<Texture2D> pages = new List<Texture2D>();

        //== 마지막으로 구웠을 때의 요약, 결과를 넣은 시트, 소유 이름. 기본 쌍의 같은 이름 필드와 뜻이 같습니다.
        [SerializeField] private string _bakedSignature;
        [SerializeField] private SpriteSheetAsset _bakedSheet;
        [SerializeField] private List<string> _ownedFrames = new List<string>();
        [SerializeField] private List<string> _ownedClips = new List<string>();

        [NonSerialized] private HashSet<string> _ownedFrameSet;
        [NonSerialized] private HashSet<string> _ownedClipSet;

        #endregion

        #region Properties

        /// <summary>실제로 재료를 읽을 시트. 재료 시트가 비어 있으면 결과 시트입니다.</summary>
        public SpriteSheetAsset MaterialSheet
        {
            get { return materialSheet != null ? materialSheet : outputSheet; }
        }

        /// <summary>표시 이름. 비어 있으면 결과 시트 이름, 그것도 없으면 id.</summary>
        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }

                return outputSheet != null ? outputSheet.name : id;
            }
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

        /// <summary>이 쌍이 결과 시트에 넣은 프레임 이름.</summary>
        public IReadOnlyList<string> OwnedFrames
        {
            get { return _ownedFrames; }
        }

        /// <summary>이 쌍이 결과 시트에 넣은 애니메이션 이름.</summary>
        public IReadOnlyList<string> OwnedClips
        {
            get { return _ownedClips; }
        }

        #endregion

        #region Public API

        /// <summary>지금 결과 시트에서 이 이름의 애니메이션을 이 쌍이 만들었는지. 결과를 넣은 시트와 지금 결과 시트가 다르면 false.</summary>
        public bool OwnsClip(string clipName)
        {
            if (clipName == null || _bakedSheet == null || _bakedSheet != outputSheet)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedClipSet.Contains(clipName);
        }

        /// <summary>지금 결과 시트에서 이 이름의 프레임을 이 쌍이 만들었는지(이름 기준).</summary>
        public bool OwnsFrame(string frameName)
        {
            if (frameName == null || _bakedSheet == null || _bakedSheet != outputSheet)
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedFrameSet.Contains(frameName);
        }

        /// <summary>굽기 결과를 기록합니다. 에디터 굽기 도구가 씁니다.</summary>
        public void SetOwnedOutput(SpriteSheetAsset bakedSheet, IEnumerable<string> frames, IEnumerable<string> clips)
        {
            _bakedSheet = bakedSheet;
            _ownedFrames.Clear();
            _ownedFrames.AddRange(frames);
            _ownedClips.Clear();
            _ownedClips.AddRange(clips);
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

        /// <summary>이 이름의 애니메이션을 소유 목록에서 뺍니다.</summary>
        public bool ReleaseClip(string clipName)
        {
            bool removed = _ownedClips.Remove(clipName);
            InvalidateCaches();
            return removed;
        }

        /// <summary>소유 이름 캐시를 비웁니다.</summary>
        public void InvalidateCaches()
        {
            _ownedFrameSet = null;
            _ownedClipSet = null;
        }

        #endregion

        #region Private Helpers

        private void EnsureOwnedCache()
        {
            if (_ownedFrames == null)
            {
                _ownedFrames = new List<string>();
            }

            if (_ownedClips == null)
            {
                _ownedClips = new List<string>();
            }

            if (_ownedFrameSet == null)
            {
                _ownedFrameSet = new HashSet<string>(_ownedFrames, StringComparer.Ordinal);
            }

            if (_ownedClipSet == null)
            {
                _ownedClipSet = new HashSet<string>(_ownedClips, StringComparer.Ordinal);
            }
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
