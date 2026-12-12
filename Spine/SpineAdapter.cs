using System;
using UnityEngine;
using Spine.Unity;

using SpineData = Spine.SkeletonData;
using SpineState = Spine.AnimationState;

namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// SkeletonAnimation 이나 SkeletonGraphic 을 감싸 ISpineAnimator 로 노출하는 어댑터입니다. Spine 4.2 이하와 4.3 이상을 모두 지원합니다.
    /// </summary>
    /// <remarks>
    /// Spine 4.3 부터 SkeletonGraphic 은 렌더링만 맡고 애니메이션은 같은 GameObject 의 SkeletonAnimation 이 맡습니다.
    /// 그래서 4.3 이상에서 SkeletonGraphic 을 받으면 같은 GameObject 의 SkeletonAnimation 에서 AnimationState 를 얻습니다.
    /// 어느 컴포넌트를 넘겨도 같은 계약으로 다룰 수 있습니다.
    /// </remarks>
    public sealed class SpineAdapter : ISpineAnimator
    {
        #region Fields

        //== 애니메이션 상태를 얻는 컴포넌트. 4.3 이상에서 SkeletonGraphic 을 받았다면 처음 접근할 때 찾습니다.
        private SkeletonAnimation _animation;

        //== SkeletonGraphic 을 받은 경우. 4.2 이하에서는 여기서 바로 상태를 얻습니다.
        private readonly SkeletonGraphic _graphic;

        //== 활성 여부와 이름을 판정할 원래 컴포넌트.
        private readonly Behaviour _source;

        #endregion

        #region Constructors

        /// <summary>SkeletonAnimation 을 감쌉니다.</summary>
        public SpineAdapter(SkeletonAnimation component)
        {
            if (component == null)
            {
                throw new ArgumentNullException(nameof(component));
            }

            _animation = component;
            _source = component;
        }

        /// <summary>SkeletonGraphic 을 감쌉니다. 4.3 이상에서는 같은 GameObject 의 SkeletonAnimation 을 함께 씁니다.</summary>
        public SpineAdapter(SkeletonGraphic component)
        {
            if (component == null)
            {
                throw new ArgumentNullException(nameof(component));
            }

            _graphic = component;
            _source = component;
        }

        #endregion

        #region Properties

        public SpineState AnimationState
        {
            get
            {
#if COCOALIB_SPINE_4_3_OR_NEWER
                //== 4.3 이상은 항상 SkeletonAnimation 을 거칩니다. 런타임에 나중에 붙는 경우를 위해 없으면 다시 찾습니다.
                //== 없을 때 할당이 없는 TryGetComponent 로 찾습니다.
                if (_animation == null && _graphic != null)
                {
                    _graphic.TryGetComponent(out _animation);
                }

                return _animation != null ? _animation.AnimationState : null;
#else
                if (_animation != null)
                {
                    return _animation.AnimationState;
                }

                return _graphic != null ? _graphic.AnimationState : null;
#endif
            }
        }

        public SpineData SkeletonData
        {
            get
            {
                if (_animation != null && _animation.Skeleton != null)
                {
                    return _animation.Skeleton.Data;
                }

                if (_graphic != null && _graphic.Skeleton != null)
                {
                    return _graphic.Skeleton.Data;
                }

                return null;
            }
        }

        public bool IsActive
        {
            get
            {
                if (_source == null || !_source.isActiveAndEnabled)
                {
                    return false;
                }

#if COCOALIB_SPINE_4_3_OR_NEWER
                //== 4.3 이상에서 SkeletonGraphic 을 받았다면 애니메이션을 돌리는 SkeletonAnimation 도 활성이어야 합니다.
                if (_graphic != null && _animation != null && !_animation.isActiveAndEnabled)
                {
                    return false;
                }
#endif
                return true;
            }
        }

        public string Name
        {
            get { return _source != null ? _source.gameObject.name : "<destroyed>"; }
        }

        #endregion
    }
}
