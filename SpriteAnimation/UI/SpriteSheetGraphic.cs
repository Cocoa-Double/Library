using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// UI Image 로 스프라이트 시트 애니메이션을 그리는 컴포넌트입니다. 캔버스 안의 캐릭터, 아이콘 연출에 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Match Sprite Pivot 을 켜면(기본) 프레임마다 RectTransform 의 크기를 스프라이트 원래 크기로, 피벗을 스프라이트 피벗으로 맞춥니다.
    /// 시트를 구울 때 투명한 가장자리를 잘라 내 프레임마다 크기가 달라도 캐릭터의 발 위치가 흔들리지 않습니다. 이 오브젝트의 위치가 곧 피벗 위치입니다.
    /// 크기는 캔버스의 Reference Pixels Per Unit 과 스프라이트의 Pixels Per Unit 으로 정하며, Pixel Scale 로 키우거나 줄입니다.
    /// 끄면 일반 Image 처럼 지금 RectTransform 크기에 맞춰 그립니다(가장자리를 자르지 않은 시트에 맞습니다).
    /// </para>
    /// <para>
    /// 트랙 1 부터는 Track Images 에 넣은 Image(이 오브젝트의 바로 아래 자식)를 쓰고, 없으면 처음 쓰일 때 자식 오브젝트를 만들어 위에 겹칩니다. 트랙 Image 는 클릭을 받지 않습니다.
    /// </para>
    /// <para>
    /// 비어 있는 트랙은 흰 사각형이 보이지 않게 Image 를 끕니다. 그래서 트랙 0 이 비어 있는 동안은 클릭도 받지 않고, Match Sprite Pivot 이면 클릭 영역이 프레임마다 바뀝니다.
    /// 클릭이 필요하면 크기가 고정된 다른 Graphic 에서 받으세요. LayoutGroup 아래나 ContentSizeFitter 와 함께 쓰려면 빈 RectTransform 으로 한 번 감싸세요.
    /// </para>
    /// <para>
    /// 성능: 프레임이 바뀔 때마다 Image 의 스프라이트가 바뀌어 메시를 다시 만들고, 가장자리를 잘라 낸 시트(또는 Match Sprite Pivot)는 크기도 바뀌어 레이아웃까지 다시 계산합니다.
    /// 그 캔버스 전체의 배칭도 다시 하므로, 애니메이션이 많으면 이 컴포넌트들만 담은 하위 Canvas 를 따로 두어 정적인 UI 가 함께 다시 배칭되지 않게 하세요.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Sprite Sheet Graphic")]
    [RequireComponent(typeof(Image))]
    [DisallowMultipleComponent]
    public sealed class SpriteSheetGraphic : SpriteAnimatorBase
    {
        #region Serialized Fields

        [Tooltip("프레임마다 크기와 피벗을 스프라이트에 맞춥니다. 가장자리를 잘라 낸 시트에서 위치가 흔들리지 않게 합니다.")]
        [SerializeField] private bool _matchSpritePivot = true;

        [Tooltip("스프라이트 원래 크기에 곱할 배율.")]
        [SerializeField] private float _pixelScale = 1f;

        [Tooltip("트랙 1 부터 쓸 Image. 비우면 처음 쓰일 때 자식 오브젝트로 만듭니다.")]
        [SerializeField] private List<Image> _trackImages = new List<Image>();

        [Tooltip("트랙 Image 의 색과 재질을 이 Image 에 맞춥니다. 이 Image 의 색, 재질이나 그리는 프레임이 바뀔 때 맞춥니다.")]
        [SerializeField] private bool _syncTrackAppearance = true;

        #endregion

        #region Fields

        private Image _image;
        private bool _isLayoutWarned;

        //== 마지막으로 트랙 Image 에 맞춘 색, 재질과 그때의 State.Version. 모두 그대로면 트랙 Image 를 건드리지 않습니다.
        private Color _syncedColor;
        private Material _syncedMaterial;
        private int _syncedVersion = -1;
        private bool _hasSyncedAppearance;

        #endregion

        #region Properties

        /// <summary>트랙 0 을 그리는 Image.</summary>
        public Image Image
        {
            get
            {
                if (_image == null)
                {
                    _image = GetComponent<Image>();
                }

                return _image;
            }
        }

        /// <summary>프레임마다 크기와 피벗을 스프라이트에 맞출지. 바꾸면 바로 다시 그립니다.</summary>
        public bool MatchSpritePivot
        {
            get { return _matchSpritePivot; }
            set
            {
                _matchSpritePivot = value;
                RefreshFrames();
            }
        }

        /// <summary>스프라이트 원래 크기에 곱할 배율. 바꾸면 바로 다시 그립니다.</summary>
        public float PixelScale
        {
            get { return _pixelScale; }
            set
            {
                _pixelScale = value;
                RefreshFrames();
            }
        }

        #endregion

        #region Unity Messages

        protected override void OnEnable()
        {
            //== 스프라이트가 없는 Image 는 흰 사각형으로 보이므로 그리기를 끕니다.
            if (Image.sprite == null)
            {
                Image.enabled = false;
            }

            WarnIfUnderLayout();
            base.OnEnable();
        }

        #endregion

        #region Public API

        /// <summary>트랙을 그리는 Image. 트랙 0 은 이 오브젝트의 Image 입니다. 아직 만들지 않았으면 null.</summary>
        public Image GetTrackImage(int track)
        {
            if (track == 0)
            {
                return Image;
            }

            int index = track - 1;
            return index >= 0 && index < _trackImages.Count ? _trackImages[index] : null;
        }

        #endregion

        #region Protected API

        /// <inheritdoc/>
        protected override void SetTrackSprite(int track, Sprite sprite)
        {
            Image target = track == 0 ? Image : GetOrCreateTrackImage(track, sprite != null);
            if (target == null)
            {
                return;
            }

            if (target.sprite != sprite)
            {
                target.sprite = sprite;
            }

            //== 빈 트랙은 흰 사각형이 보이지 않게 그리기를 끕니다.
            bool hasSprite = sprite != null;
            if (target.enabled != hasSprite)
            {
                target.enabled = hasSprite;
            }

            if (hasSprite && _matchSpritePivot)
            {
                FitToSprite(target, sprite, track);
            }
        }

        /// <inheritdoc/>
        protected override Vector3 SocketToWorld(int track, Sprite sprite, Vector2 pixelOffset)
        {
            Image target = GetTrackImage(track);
            if (target == null)
            {
                target = Image;
            }

            //== 스프라이트 안의 픽셀 위치를 RectTransform 안의 위치로 옮깁니다. 크기를 맞추지 않은 경우에도 늘어난 비율대로 따라갑니다.
            RectTransform rectTransform = target.rectTransform;
            Rect rect = rectTransform.rect;
            Vector2 spriteSize = sprite.rect.size;
            Vector2 normalized = new Vector2(
                spriteSize.x > 0f ? (sprite.pivot.x + pixelOffset.x) / spriteSize.x : 0.5f,
                spriteSize.y > 0f ? (sprite.pivot.y + pixelOffset.y) / spriteSize.y : 0.5f);
            Vector2 local = rect.min + Vector2.Scale(normalized, rect.size);
            return rectTransform.TransformPoint(local);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// 이 Image 의 색과 재질을 한 번 읽어 지난번에 맞춘 값과 비교하고, 달라졌거나 그리는 프레임이 바뀌었을 때만 트랙 Image 에 씁니다.
        /// </remarks>
        protected override void AfterTick()
        {
            if (!_syncTrackAppearance || _trackImages.Count == 0)
            {
                //== 맞추기를 다시 켜면 값이 그대로여도 한 번은 맞춥니다.
                _hasSyncedAppearance = false;
                return;
            }

            Image source = Image;
            Color color = source.color;
            Material material = source.material;
            int version = State.Version;
            if (_hasSyncedAppearance && version == _syncedVersion && color.Equals(_syncedColor) && ReferenceEquals(material, _syncedMaterial))
            {
                return;
            }

            _syncedColor = color;
            _syncedMaterial = material;
            _syncedVersion = version;
            _hasSyncedAppearance = true;
            for (int i = 0; i < _trackImages.Count; i++)
            {
                Image target = _trackImages[i];
                if (target == null)
                {
                    continue;
                }

                if (target.color != color)
                {
                    target.color = color;
                }

                if (target.material != material)
                {
                    target.material = material;
                }
            }
        }

        #endregion

        #region Private Helpers

        private Image GetOrCreateTrackImage(int track, bool create)
        {
            int index = track - 1;
            while (_trackImages.Count <= index)
            {
                _trackImages.Add(null);
            }

            Image target = _trackImages[index];
            if (target != null || !create)
            {
                return target;
            }

            GameObject child = new GameObject($"Track {track}", typeof(RectTransform));
            child.layer = gameObject.layer;
            RectTransform childRect = (RectTransform)child.transform;
            childRect.SetParent(transform, false);

            //== 크기를 맞추지 않을 때는 부모를 꽉 채웁니다.
            childRect.anchorMin = Vector2.zero;
            childRect.anchorMax = Vector2.one;
            childRect.offsetMin = Vector2.zero;
            childRect.offsetMax = Vector2.zero;

            //== uGUI 는 형제 순서대로 그리므로, 이미 만든 더 높은 트랙보다 앞에 둬 트랙 번호 순서로 겹치게 합니다.
            int sibling = -1;
            for (int i = index + 1; i < _trackImages.Count; i++)
            {
                Image higher = _trackImages[i];
                if (higher != null && higher.transform.parent == transform)
                {
                    int higherIndex = higher.transform.GetSiblingIndex();
                    sibling = sibling < 0 ? higherIndex : Mathf.Min(sibling, higherIndex);
                }
            }

            if (sibling >= 0)
            {
                childRect.SetSiblingIndex(sibling);
            }

            target = child.AddComponent<Image>();
            target.raycastTarget = false;
            target.preserveAspect = Image.preserveAspect;
            target.color = Image.color;
            target.material = Image.material;
            _trackImages[index] = target;
            return target;
        }

        //== 크기를 스프라이트 원래 크기로, 피벗을 스프라이트 피벗으로 맞춥니다. 위 트랙은 부모의 피벗 위치에 자기 피벗을 둡니다.
        private void FitToSprite(Image target, Sprite sprite, int track)
        {
            //== 스프라이트와 Image 의 값은 엔진에서 읽어 오므로 한 번씩만 읽습니다.
            RectTransform rectTransform = target.rectTransform;
            Rect spriteRect = sprite.rect;
            Vector2 spritePivot = sprite.pivot;
            float imagePixelsPerUnit = target.pixelsPerUnit;
            float pixelsPerUnit = imagePixelsPerUnit > 0f ? imagePixelsPerUnit : 1f;
            Vector2 size = spriteRect.size / pixelsPerUnit * _pixelScale;
            Vector2 pivot = new Vector2(
                spriteRect.width > 0f ? spritePivot.x / spriteRect.width : 0.5f,
                spriteRect.height > 0f ? spritePivot.y / spriteRect.height : 0.5f);

            if (track != 0)
            {
                RectTransform parentRect = Image.rectTransform;
                Vector2 parentPivot = parentRect.pivot;
                if (rectTransform.anchorMin != parentPivot || rectTransform.anchorMax != parentPivot)
                {
                    rectTransform.anchorMin = parentPivot;
                    rectTransform.anchorMax = parentPivot;
                }

                if (rectTransform.anchoredPosition != Vector2.zero)
                {
                    rectTransform.anchoredPosition = Vector2.zero;
                }
            }
            else
            {
                Vector2 anchorMin = rectTransform.anchorMin;
                Vector2 anchorMax = rectTransform.anchorMax;
                if (anchorMin != anchorMax)
                {
                    //== 늘어나는 앵커면 sizeDelta 가 크기가 아니므로, 화면 위치를 지키며 가운데 한 점 앵커로 바꿉니다.
                    Vector3 pivotWorld = rectTransform.position;
                    Vector2 center = (anchorMin + anchorMax) * 0.5f;
                    rectTransform.anchorMin = center;
                    rectTransform.anchorMax = center;
                    rectTransform.sizeDelta = size;
                    rectTransform.position = pivotWorld;
                }
            }

            if (rectTransform.pivot != pivot)
            {
                //== 한 점 앵커에서는 피벗을 바꿔도 anchoredPosition 이 피벗 위치를 가리키므로 피벗 위치가 그대로 유지됩니다.
                rectTransform.pivot = pivot;
            }

            if (rectTransform.sizeDelta != size)
            {
                rectTransform.sizeDelta = size;
            }
        }

        //== 크기를 맞추는 동안 레이아웃이 크기를 다시 바꾸면 매 프레임 서로 덮어씁니다. 감싸는 빈 RectTransform 아래에 두도록 알립니다.
        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void WarnIfUnderLayout()
        {
            //== 풀에서 다시 켤 때마다 반복하지 않게 한 번만 알립니다.
            if (!_matchSpritePivot || _isLayoutWarned)
            {
                return;
            }

            bool hasFitter = GetComponent<ContentSizeFitter>() != null;
            LayoutGroup group = transform.parent != null ? transform.parent.GetComponent<LayoutGroup>() : null;
            if (hasFitter || group != null)
            {
                _isLayoutWarned = true;
                Debug.LogWarning($"[SpriteSheetGraphic] '{name}' 은 Match Sprite Pivot 으로 크기를 바꾸는데 {(hasFitter ? "ContentSizeFitter" : "부모 LayoutGroup")} 이 크기를 함께 정합니다. 빈 RectTransform 으로 한 번 감싸세요.", this);
            }
        }

        #endregion
    }
}
