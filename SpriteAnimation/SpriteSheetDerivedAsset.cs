using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 굽기 결과(텍스처, 프레임, 애니메이션)를 다른 시트에 넣는 에셋의 공통 부분입니다. 타임라인 에셋과 변형 에셋이 이어받습니다.
    /// </summary>
    /// <remarks>
    /// 소유는 이름과 함께 "결과를 넣은 시트(BakedSheet)" 와 "소유를 기록한 에셋 GUID(OwnerGuid)" 로 확인합니다.
    /// 결과를 넣은 시트가 지금 대상 시트(OwnershipSheet)와 다르면 아무 이름도 자기 것으로 보지 않습니다.
    /// 직렬화 필드 이름은 예전 두 에셋의 것과 같아, 이미 저장된 에셋을 그대로 읽습니다.
    /// </remarks>
    public abstract class SpriteSheetDerivedAsset : ScriptableObject
    {
        #region Serialized Fields

        [Tooltip("구운 텍스처. 에디터 굽기 도구가 채웁니다.")]
        [SerializeField] private List<Texture2D> _pages = new List<Texture2D>();

        //== 마지막으로 구웠을 때의 입력 요약. 다시 구워야 하는지 판단하는 데 씁니다.
        [SerializeField] private string _bakedSignature;

        //== 결과를 마지막으로 넣은 시트. 소유 목록은 이 시트에서만 뜻이 있습니다.
        [SerializeField] private SpriteSheetAsset _bakedSheet;

        //== 소유 목록을 기록한 에셋의 GUID. 복제한 에셋은 GUID 가 달라 물려받은 소유 목록을 버립니다.
        [SerializeField] private string _ownerGuid;

        //== 이 에셋이 시트에 넣은 프레임과 애니메이션 이름. 다시 구울 때 이것만 바꿉니다.
        [SerializeField] private List<string> _ownedFrames = new List<string>();

        [SerializeField] private List<string> _ownedClips = new List<string>();

        #endregion

        #region Fields

        //== 소유 이름을 빨리 찾는 캐시. 목록을 바꾸는 메서드와 OnEnable, OnValidate 에서 비웁니다.
        [NonSerialized] private HashSet<string> _ownedFrameSet;
        [NonSerialized] private HashSet<string> _ownedClipSet;

        #endregion

        #region Properties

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

        /// <summary>결과를 넣을 지금 시트(타임라인은 대상 시트, 변형은 결과 시트). 소유 확인의 기준입니다.</summary>
        public abstract SpriteSheetAsset OwnershipSheet { get; }

        #endregion

        #region Unity Messages

        protected virtual void OnEnable()
        {
            InvalidateCaches();
        }

        protected virtual void OnValidate()
        {
            InvalidateCaches();
        }

        #endregion

        #region Public API

        /// <summary>지금 시트에서 이 이름의 애니메이션을 이 에셋이 만들었는지. 결과를 넣은 시트와 지금 시트가 다르면 false.</summary>
        public bool OwnsClip(string clipName)
        {
            if (clipName == null || !IsBakedIntoCurrentSheet())
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedClipSet.Contains(clipName);
        }

        /// <summary>지금 시트에서 이 이름의 프레임을 이 에셋이 만들었는지(이름 기준). 결과를 넣은 시트와 지금 시트가 다르면 false.</summary>
        public bool OwnsFrame(string frameName)
        {
            if (frameName == null || !IsBakedIntoCurrentSheet())
            {
                return false;
            }

            EnsureOwnedCache();
            return _ownedFrameSet.Contains(frameName);
        }

        /// <summary>굽기 결과를 기록합니다. 에디터 굽기 도구가 씁니다. null 목록은 빈 목록으로 봅니다.</summary>
        public void SetOwnedOutput(SpriteSheetAsset bakedSheet, IEnumerable<string> frames, IEnumerable<string> clips)
        {
            _bakedSheet = bakedSheet;
            _ownedFrames.Clear();
            if (frames != null)
            {
                _ownedFrames.AddRange(frames);
            }

            _ownedClips.Clear();
            if (clips != null)
            {
                _ownedClips.AddRange(clips);
            }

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

        /// <summary>이 이름의 애니메이션을 소유 목록에서 뺍니다. 시트 가져오기가 같은 이름의 태그로 덮어쓸 때 씁니다.</summary>
        public bool ReleaseClip(string clipName)
        {
            bool removed = _ownedClips.Remove(clipName);
            InvalidateCaches();
            return removed;
        }

        /// <summary>소유 이름 캐시를 비웁니다. Undo 나 에디터 도구가 목록을 직접 바꾼 뒤 부릅니다.</summary>
        public void InvalidateCaches()
        {
            _ownedFrameSet = null;
            _ownedClipSet = null;
        }

        #endregion

        #region Private Helpers

        private bool IsBakedIntoCurrentSheet()
        {
            return _bakedSheet != null && _bakedSheet == OwnershipSheet;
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
}
