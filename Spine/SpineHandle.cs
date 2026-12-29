using System;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;

namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// SpineAnimator.Play 와 Queue 가 돌려주는 재생 핸들입니다. 이어 쓰는 방식으로 콜백을 겁니다.
    /// <code>
    /// _animator.Play("attack")
    ///     .OnEvent("hit", ApplyDamage)
    ///     .OnComplete(ReturnToIdle);
    /// </code>
    /// </summary>
    /// <remarks>
    /// 콜백은 Play 바로 뒤에 이어서 등록하세요. 끝난 재생의 기록은 같은 SpineAnimator 에서 다음 재생을 시작할 때 정리되므로,
    /// 그 뒤에 거는 콜백은 호출되지 않습니다. 이미 끝난 재생이라도 정리되기 전이면 OnEnd, OnComplete, OnInterrupt 는 결과에 맞춰 바로 호출됩니다.
    /// 종료 콜백은 한 번만, 이벤트 콜백은 이벤트마다 호출되며, 재생이 끝나면 모두 자동으로 해제됩니다.
    /// </remarks>
    public readonly struct SpineHandle
    {
        #region Static

        /// <summary>아무 재생도 가리키지 않는 빈 핸들.</summary>
        public static SpineHandle None
        {
            get { return default; }
        }

        #endregion

        #region Fields

        private readonly SpineAnimator _owner;
        private readonly long _id;

        #endregion

        #region Properties

        /// <summary>재생 ID. 같은 SpineAnimator 안에서만 고유합니다.</summary>
        public long Id
        {
            get { return _id; }
        }

        /// <summary>아직 재생 중인지.</summary>
        public bool IsActive
        {
            get { return _owner != null && _owner.IsActiveEntry(_id); }
        }

        #endregion

        #region Constructors

        internal SpineHandle(SpineAnimator owner, long id)
        {
            _owner = owner;
            _id = id;
        }

        #endregion

        #region Operators

        /// <summary>공통 핸들로 바꿉니다. IAnimationPlayer 로 다루는 코드에 넘길 때 씁니다.</summary>
        public static implicit operator AnimationHandle(SpineHandle handle)
        {
            return new AnimationHandle(handle._owner, handle._id);
        }

        #endregion

        #region Public API - Callbacks

        /// <summary>어떤 사유로든 재생이 끝나면 결과와 함께 한 번 호출합니다.</summary>
        public SpineHandle OnEnd(Action<AnimationEndReason> callback)
        {
            _owner?.AddEnd(_id, callback);
            return this;
        }

        /// <summary>끝까지 재생됐을 때만 한 번 호출합니다.</summary>
        public SpineHandle OnComplete(Action callback)
        {
            _owner?.AddComplete(_id, callback);
            return this;
        }

        /// <summary>다른 애니메이션에 의해 중단됐을 때만 한 번 호출합니다.</summary>
        public SpineHandle OnInterrupt(Action callback)
        {
            _owner?.AddInterrupt(_id, callback);
            return this;
        }

        /// <summary>이름이 정확히 같은 Spine 이벤트가 발생할 때마다 호출합니다. 애니메이션에 없는 이벤트면 등록할 때 경고합니다.</summary>
        public SpineHandle OnEvent(string eventName, Action callback)
        {
            _owner?.AddEvent(_id, eventName, callback);
            return this;
        }

        /// <summary>발생하는 모든 Spine 이벤트를 이름과 함께 받습니다.</summary>
        public SpineHandle OnAnyEvent(Action<string> callback)
        {
            _owner?.AddAnyEvent(_id, callback);
            return this;
        }

        #endregion

        #region Public API - Control

        /// <summary>재생 추적을 취소합니다. 결과는 Canceled 입니다. 애니메이션 자체는 멈추지 않습니다.</summary>
        public void Cancel()
        {
            _owner?.Cancel(_id);
        }

#if COCOALIB_UNITASK
        /// <summary>
        /// 재생이 끝날 때까지 기다리고 그 사유를 돌려줍니다. 기록이 이미 정리된 핸들이나 빈 핸들은 Canceled 를 바로 돌려줍니다.
        /// </summary>
        /// <param name="cancellationToken">
        /// 기다리기만 그만두며, 취소되면 OperationCanceledException 을 던집니다. 재생과 다른 콜백에는 영향이 없습니다.
        /// 이미 끝난 재생이면 토큰과 상관없이 결과를 바로 돌려줍니다.
        /// </param>
        public UniTask<AnimationEndReason> WaitAsync(CancellationToken cancellationToken = default)
        {
            return _owner != null
                ? _owner.WaitAsync(_id, cancellationToken)
                : UniTask.FromResult(AnimationEndReason.Canceled);
        }
#endif

        #endregion
    }
}
