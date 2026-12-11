using System;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

namespace Cocoa.Lib.Common
{
    /// <summary>
    /// IAnimationPlayer 가 돌려주는 공통 재생 핸들입니다. Spine 과 스프라이트 시트 중 무엇이 재생하든 같은 방식으로 콜백을 겁니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// IAnimationPlayer player = useSpine ? (IAnimationPlayer)_spineAnimator : _spriteAnimator;
    /// player.Play("attack")
    ///     .OnEvent("hit", ApplyDamage)
    ///     .OnComplete(() => player.Play("idle", true));
    /// </code>
    /// SpineHandle, SpriteAnimHandle 은 이 형식으로 바로 바꿔 쓸 수 있습니다. 규칙(콜백 등록 시점, 자동 해제)은 원래 핸들과 같습니다.
    /// 스프라이트 시트의 OnStart, OnLoop, 이벤트 값처럼 한쪽에만 있는 기능은 원래 핸들을 쓰세요.
    /// </remarks>
    public readonly struct AnimationHandle
    {
        #region Static

        /// <summary>아무 재생도 가리키지 않는 빈 핸들.</summary>
        public static AnimationHandle None
        {
            get { return default; }
        }

        #endregion

        #region Fields

        private readonly IAnimationHandleSource _source;
        private readonly long _id;

        #endregion

        #region Properties

        /// <summary>재생 ID. 같은 재생기 안에서만 고유합니다.</summary>
        public long Id
        {
            get { return _id; }
        }

        /// <summary>아직 끝나지 않았는지.</summary>
        public bool IsActive
        {
            get { return _source != null && _source.IsActive(_id); }
        }

        #endregion

        #region Constructors

        /// <summary>재생기가 핸들을 만들 때 씁니다.</summary>
        public AnimationHandle(IAnimationHandleSource source, long id)
        {
            _source = source;
            _id = id;
        }

        #endregion

        #region Public API

        /// <summary>어떤 사유로든 끝나면 결과와 함께 한 번 호출합니다.</summary>
        public AnimationHandle OnEnd(Action<AnimationEndReason> callback)
        {
            _source?.AddEnd(_id, callback);
            return this;
        }

        /// <summary>반복하지 않는 재생이 끝까지 재생됐을 때만 한 번 호출합니다.</summary>
        public AnimationHandle OnComplete(Action callback)
        {
            _source?.AddComplete(_id, callback);
            return this;
        }

        /// <summary>Interrupted 로 끝났을 때만 한 번 호출합니다.</summary>
        public AnimationHandle OnInterrupt(Action callback)
        {
            _source?.AddInterrupt(_id, callback);
            return this;
        }

        /// <summary>이름이 정확히 같은 이벤트가 발생할 때마다 호출합니다.</summary>
        public AnimationHandle OnEvent(string eventName, Action callback)
        {
            _source?.AddEvent(_id, eventName, callback);
            return this;
        }

        /// <summary>모든 이벤트를 이름과 함께 받습니다.</summary>
        public AnimationHandle OnAnyEvent(Action<string> callback)
        {
            _source?.AddAnyEvent(_id, callback);
            return this;
        }

        /// <summary>추적을 취소합니다. 결과는 Canceled 이고 콜백은 더 오지 않습니다. 애니메이션 자체는 멈추지 않습니다.</summary>
        public void Cancel()
        {
            _source?.Cancel(_id);
        }

#if COCOALIB_UNITASK
        /// <summary>끝날 때까지 기다리고 사유를 돌려줍니다. 빈 핸들이나 정리된 핸들은 Canceled 를 바로 돌려줍니다. 돌려받은 UniTask 는 한 번만 await 하세요.</summary>
        /// <param name="cancellationToken">기다리기만 그만두며, 취소되면 OperationCanceledException 을 던집니다.</param>
        public UniTask<AnimationEndReason> WaitAsync(CancellationToken cancellationToken = default)
        {
            return _source != null ? _source.WaitAsync(_id, cancellationToken) : UniTask.FromResult(AnimationEndReason.Canceled);
        }
#endif

        #endregion
    }
}
