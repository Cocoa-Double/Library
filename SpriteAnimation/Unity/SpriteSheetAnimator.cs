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
        #region Serialized Fields

        [Tooltip("트랙 1 부터 쓸 렌더러. 비우면 처음 쓰일 때 자식 오브젝트로 만듭니다.")]
        [SerializeField] private List<SpriteRenderer> _trackRenderers = new List<SpriteRenderer>();

        [Tooltip("트랙마다 정렬 순서를 얼마나 올릴지. 트랙 2 는 이 렌더러보다 2 배만큼 위에 그립니다.")]
        [SerializeField] private int _trackOrderStep = 1;

        [Tooltip("트랙 렌더러의 색, 뒤집기, 정렬, 재질을 매 프레임 이 렌더러에 맞춥니다. 트랙마다 다르게 꾸미려면 끄세요.")]
        [SerializeField] private bool _syncTrackAppearance = true;

        [Tooltip("카메라에 보이지 않는 동안 스프라이트를 바꾸지 않습니다. 시간과 이벤트는 그대로 진행합니다.")]
        [SerializeField] private bool _cullWhenInvisible;

        #endregion

        #region Fields

        private SpriteRenderer _renderer;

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
        protected override void AfterTick()
        {
            if (!_syncTrackAppearance)
            {
                return;
            }

            SpriteRenderer source = Renderer;
            for (int i = 0; i < _trackRenderers.Count; i++)
            {
                SpriteRenderer target = _trackRenderers[i];
                if (target != null)
                {
                    CopyAppearance(source, target, i + 1);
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
            CopyAppearance(Renderer, target, track);
            _trackRenderers[index] = target;
            return target;
        }

        //== 매 프레임 불리므로 값이 다를 때만 씁니다.
        private void CopyAppearance(SpriteRenderer source, SpriteRenderer target, int track)
        {
            int order = source.sortingOrder + track * _trackOrderStep;
            if (target.enabled != source.enabled)
            {
                target.enabled = source.enabled;
            }

            if (target.sortingLayerID != source.sortingLayerID)
            {
                target.sortingLayerID = source.sortingLayerID;
            }

            if (target.sortingOrder != order)
            {
                target.sortingOrder = order;
            }

            if (target.color != source.color)
            {
                target.color = source.color;
            }

            if (target.flipX != source.flipX)
            {
                target.flipX = source.flipX;
            }

            if (target.flipY != source.flipY)
            {
                target.flipY = source.flipY;
            }

            if (target.maskInteraction != source.maskInteraction)
            {
                target.maskInteraction = source.maskInteraction;
            }

            if (target.sharedMaterial != source.sharedMaterial)
            {
                target.sharedMaterial = source.sharedMaterial;
            }
        }

        #endregion
    }
}
