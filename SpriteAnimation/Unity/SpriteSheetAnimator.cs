using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// SpriteRenderer 로 스프라이트 시트 애니메이션을 그리는 컴포넌트입니다. 월드에 놓이는 캐릭터, 이펙트에 씁니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// _animator.Play("attack")
    ///     .OnEvent("hit", e => ApplyDamage(e.Float))
    ///     .OnComplete(() => _animator.Play("idle", loop: true));
    ///
    /// _animator.Play("slash_fx", track: 1);   // 몸통 위에 겹쳐 그리고, 끝나면 사라집니다
    /// </code>
    /// <para>
    /// 트랙 0 은 이 오브젝트의 SpriteRenderer 에 그립니다. 트랙 1 부터는 Track Renderers 에 넣은 렌더러를 쓰고, 없으면 처음 쓰일 때 자식 오브젝트를 만듭니다.
    /// 만든 렌더러는 이 렌더러의 정렬 레이어, 재질, 색, 뒤집기를 따라가고 정렬 순서는 트랙마다 Track Order Step 만큼 올라갑니다.
    /// </para>
    /// <para>
    /// Cull When Invisible 을 켜면 이 렌더러와 트랙 렌더러가 모두 카메라에 보이지 않는 동안 스프라이트를 바꾸지 않습니다. 시간과 이벤트는 그대로 진행하고, 다시 보이면 지금 프레임으로 맞춥니다.
    /// 에디터에서는 Scene 뷰 카메라도 보는 카메라로 치므로 Scene 뷰를 열어 두면 건너뛰지 않습니다.
    /// 렌더러를 끄면(enabled = false) 트랙 렌더러도 함께 꺼집니다(Sync Track Appearance).
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Sprite Sheet Animator")]
    [RequireComponent(typeof(SpriteRenderer))]
    [DisallowMultipleComponent]
    public sealed class SpriteSheetAnimator : SpriteAnimatorBase
    {
        #region Nested Types

        //== 트랙 렌더러가 따라가는 이 렌더러의 겉모습. 매 Tick 한 번만 읽어 지난 값과 비교합니다.
        private readonly struct Appearance
        {
            public readonly bool Enabled;
            public readonly int SortingLayerId;
            public readonly int SortingOrder;
            public readonly Color SpriteColor;
            public readonly bool FlipX;
            public readonly bool FlipY;
            public readonly SpriteMaskInteraction MaskInteraction;
            public readonly Material SharedMaterial;

            public Appearance(SpriteRenderer source)
            {
                Enabled = source.enabled;
                SortingLayerId = source.sortingLayerID;
                SortingOrder = source.sortingOrder;
                SpriteColor = source.color;
                FlipX = source.flipX;
                FlipY = source.flipY;
                MaskInteraction = source.maskInteraction;
                SharedMaterial = source.sharedMaterial;
            }

            //== 색은 근사 비교가 아니라 정확히 같은지 봅니다. 작은 변화도 대상 쪽 비교까지 가게 합니다.
            public bool IsSame(in Appearance other)
            {
                return Enabled == other.Enabled
                    && SortingLayerId == other.SortingLayerId
                    && SortingOrder == other.SortingOrder
                    && SpriteColor.Equals(other.SpriteColor)
                    && FlipX == other.FlipX
                    && FlipY == other.FlipY
                    && MaskInteraction == other.MaskInteraction
                    && ReferenceEquals(SharedMaterial, other.SharedMaterial);
            }
        }

        #endregion

        #region Serialized Fields

        [Tooltip("트랙 1 부터 쓸 렌더러. 비우면 처음 쓰일 때 자식 오브젝트로 만듭니다.")]
        [SerializeField] private List<SpriteRenderer> _trackRenderers = new List<SpriteRenderer>();

        [Tooltip("트랙마다 정렬 순서를 얼마나 올릴지. 트랙 2 는 이 렌더러보다 2 배만큼 위에 그립니다.")]
        [SerializeField] private int _trackOrderStep = 1;

        [Tooltip("트랙 렌더러의 색, 뒤집기, 정렬, 재질을 이 렌더러에 맞춥니다. 이 렌더러의 겉모습이나 그리는 프레임이 바뀔 때 맞추며, 트랙마다 다르게 꾸미려면 끄세요.")]
        [SerializeField] private bool _syncTrackAppearance = true;

        [Tooltip("카메라에 보이지 않는 동안 스프라이트를 바꾸지 않습니다. 시간과 이벤트는 그대로 진행합니다.")]
        [SerializeField] private bool _cullWhenInvisible;

        #endregion

        #region Fields

        private SpriteRenderer _renderer;

        //== 마지막으로 트랙 렌더러에 맞춘 겉모습과 그때의 State.Version. 둘 다 그대로면 트랙 렌더러를 건드리지 않습니다.
        private Appearance _syncedAppearance;
        private int _syncedVersion = -1;
        private bool _hasSyncedAppearance;

        #endregion

        #region Properties

        /// <summary>트랙 0 을 그리는 렌더러.</summary>
        public SpriteRenderer Renderer
        {
            get
            {
                if (_renderer == null)
                {
                    _renderer = GetComponent<SpriteRenderer>();
                }

                return _renderer;
            }
        }

        /// <inheritdoc/>
        protected override bool IsCulled
        {
            //== 스프라이트가 없으면 isVisible 이 늘 false 라 다시 보일 수 없으므로 그때는 건너뛰지 않습니다.
            get
            {
                if (!_cullWhenInvisible || Renderer.sprite == null || Renderer.isVisible)
                {
                    return false;
                }

                //== 몸통이 밖에 있어도 큰 이펙트 트랙이 보이면 그립니다.
                for (int i = 0; i < _trackRenderers.Count; i++)
                {
                    SpriteRenderer track = _trackRenderers[i];
                    if (track != null && track.sprite != null && track.isVisible)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        #endregion

        #region Public API

        /// <summary>트랙을 그리는 렌더러. 트랙 0 은 이 오브젝트의 렌더러입니다. 아직 만들지 않았으면 null.</summary>
        public SpriteRenderer GetTrackRenderer(int track)
        {
            if (track == 0)
            {
                return Renderer;
            }

            int index = track - 1;
            return index >= 0 && index < _trackRenderers.Count ? _trackRenderers[index] : null;
        }

        #endregion

        #region Protected API

        /// <inheritdoc/>
        protected override void SetTrackSprite(int track, Sprite sprite)
        {
            SpriteRenderer target = track == 0 ? Renderer : GetOrCreateTrackRenderer(track, sprite != null);
            if (target != null && target.sprite != sprite)
            {
                target.sprite = sprite;
            }
        }

        /// <inheritdoc/>
        protected override Vector3 SocketToWorld(int track, Sprite sprite, Vector2 pixelOffset)
        {
            SpriteRenderer target = GetTrackRenderer(track);
            if (target == null)
            {
                target = Renderer;
            }

            Vector2 local = pixelOffset / sprite.pixelsPerUnit;
            if (target.flipX)
            {
                local.x = -local.x;
            }

            if (target.flipY)
            {
                local.y = -local.y;
            }

            return target.transform.TransformPoint(local);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// 이 렌더러의 겉모습을 한 번 읽어 지난번에 맞춘 값과 비교하고, 달라졌거나 그리는 프레임이 바뀌었을 때만 트랙 렌더러에 씁니다.
        /// 프레임이 바뀔 때도 맞추므로 트랙 렌더러를 코드로 직접 바꿔도 다음 프레임 변화에서 다시 따라갑니다.
        /// </remarks>
        protected override void AfterTick()
        {
            if (!_syncTrackAppearance || _trackRenderers.Count == 0)
            {
                //== 맞추기를 다시 켜면 겉모습이 그대로여도 한 번은 맞춥니다.
                _hasSyncedAppearance = false;
                return;
            }

            Appearance appearance = new Appearance(Renderer);
            int version = State.Version;
            if (_hasSyncedAppearance && version == _syncedVersion && appearance.IsSame(_syncedAppearance))
            {
                return;
            }

            _syncedAppearance = appearance;
            _syncedVersion = version;
            _hasSyncedAppearance = true;
            for (int i = 0; i < _trackRenderers.Count; i++)
            {
                SpriteRenderer target = _trackRenderers[i];
                if (target != null)
                {
                    ApplyAppearance(appearance, target, i + 1);
                }
            }
        }

        #endregion

        #region Private Helpers

        private SpriteRenderer GetOrCreateTrackRenderer(int track, bool create)
        {
            int index = track - 1;
            while (_trackRenderers.Count <= index)
            {
                _trackRenderers.Add(null);
            }

            SpriteRenderer target = _trackRenderers[index];
            if (target != null || !create)
            {
                return target;
            }

            GameObject child = new GameObject($"Track {track}");
            child.layer = gameObject.layer;
            child.transform.SetParent(transform, false);
            target = child.AddComponent<SpriteRenderer>();
            ApplyAppearance(new Appearance(Renderer), target, track);
            _trackRenderers[index] = target;
            return target;
        }

        //== 값이 다를 때만 씁니다.
        private void ApplyAppearance(in Appearance source, SpriteRenderer target, int track)
        {
            int order = source.SortingOrder + track * _trackOrderStep;
            if (target.enabled != source.Enabled)
            {
                target.enabled = source.Enabled;
            }

            if (target.sortingLayerID != source.SortingLayerId)
            {
                target.sortingLayerID = source.SortingLayerId;
            }

            if (target.sortingOrder != order)
            {
                target.sortingOrder = order;
            }

            if (target.color != source.SpriteColor)
            {
                target.color = source.SpriteColor;
            }

            if (target.flipX != source.FlipX)
            {
                target.flipX = source.FlipX;
            }

            if (target.flipY != source.FlipY)
            {
                target.flipY = source.FlipY;
            }

            if (target.maskInteraction != source.MaskInteraction)
            {
                target.maskInteraction = source.MaskInteraction;
            }

            if (target.sharedMaterial != source.SharedMaterial)
            {
                target.sharedMaterial = source.SharedMaterial;
            }
        }

        #endregion
    }
}
