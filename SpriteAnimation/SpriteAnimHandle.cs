using System;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// SpriteAnimationState.Play 와 Queue 가 돌려주는 재생 핸들입니다. 이어 쓰는 방식으로 콜백을 겁니다. Spine 모듈의 SpineHandle 과 같은 규칙입니다.
    /// <code>
    /// _animator.Play("attack")
    ///     .OnEvent("hit", e => ApplyDamage(e.Float))
    ///     .OnComplete(ReturnToIdle);
    /// </code>
    /// </summary>
    /// <remarks>
    /// 콜백은 Play 바로 뒤에 이어서 등록하세요. Play 는 새 재생의 콜백을 그 자리에서 부르지 않고, 시작(OnStart)과 첫 칸의 이벤트는 다음 Update 에서 발생합니다.
    /// 앞 구독자가 콜백 안에서 재생을 끝내거나 취소하면 같은 이벤트의 남은 구독자는 불리지 않습니다.
    /// 끝난 재생의 기록은 같은 상태에서 다음 재생을 시작하거나 Update 가 끝날 때 정리되므로 그 뒤에 거는 콜백은 호출되지 않습니다.
    /// 이미 끝났지만 정리되기 전이면 OnEnd, OnComplete, OnInterrupt 는 결과에 맞춰 바로 호출됩니다.
    /// <para>
    /// 할당: 재생기는 콜백을 기록과 함께 풀에서 재사용하는 목록에 담아, 등록·호출·재생 종료에 할당하지 않습니다(워밍업 뒤).
    /// 남는 할당은 넘기는 델리게이트 자체입니다. 지역 변수나 this 를 잡는 람다, 메서드 이름을 그대로 넘기는 것(메서드 그룹)은 부를 때마다 델리게이트를 새로 만듭니다.
    /// 매 프레임 재생하는 곳에서는 델리게이트를 필드에 한 번 만들어 두고 넘기세요.
    /// <code>
    /// private Action _onAttackEnd;
    /// private void Awake() { _onAttackEnd = OnAttackEnd; }
    /// private void Attack() { _animator.Play("attack").OnComplete(_onAttackEnd); }
    /// </code>
    /// WaitAsync 는 처음 기다릴 때 완료 소스를 하나 만듭니다.
    /// </para>
    /// </remarks>
    public readonly struct SpriteAnimHandle
    {
        #region Static

        /// <summary>아무 재생도 가리키지 않는 빈 핸들.</summary>
        public static SpriteAnimHandle None
        {
            get { return default; }
        }

        #endregion

        #region Fields

        private readonly SpriteAnimationState _owner;
        private readonly long _id;

        #endregion

        #region Properties

        /// <summary>재생 ID. 같은 상태 안에서만 고유합니다.</summary>
        public long Id
        {
            get { return _id; }
        }

        /// <summary>아직 끝나지 않았는지(결과가 정해지지 않았는지).</summary>
        public bool IsActive
        {
            get { return _owner != null && _owner.IsActiveEntry(_id); }
        }

        #endregion

        #region Constructors

        internal SpriteAnimHandle(SpriteAnimationState owner, long id)
        {
            _owner = owner;
            _id = id;
        }

        #endregion

        #region Operators

        /// <summary>공통 핸들로 바꿉니다. IAnimationPlayer 로 다루는 코드에 넘길 때 씁니다.</summary>
        public static implicit operator AnimationHandle(SpriteAnimHandle handle)
        {
            return new AnimationHandle(handle._owner, handle._id);
        }

        #endregion

        #region Public API - Callbacks

        /// <summary>재생이 실제로 시작될 때 한 번 호출합니다. 큐에 넣은 재생은 앞 재생이 끝나고 차례가 왔을 때입니다.</summary>
        public SpriteAnimHandle OnStart(Action callback)
        {
            _owner?.AddStart(_id, callback);
            return this;
        }

        /// <summary>어떤 사유로든 재생이 끝나면 결과와 함께 한 번 호출합니다.</summary>
        public SpriteAnimHandle OnEnd(Action<AnimationEndReason> callback)
        {
            _owner?.AddEnd(_id, callback);
            return this;
        }

        /// <summary>반복하지 않는 재생이 끝까지 재생됐을 때만 한 번 호출합니다.</summary>
        public SpriteAnimHandle OnComplete(Action callback)
        {
            _owner?.AddComplete(_id, callback);
            return this;
        }

        /// <summary>Interrupted 로 끝났을 때만 한 번 호출합니다. 다른 재생, 반복 재생이 큐로 넘어감, 트랙 비우기, 시트 변경이 해당합니다.</summary>
        public SpriteAnimHandle OnInterrupt(Action callback)
        {
            _owner?.AddInterrupt(_id, callback);
            return this;
        }

        /// <summary>반복 재생이 한 바퀴 돌 때마다 호출합니다.</summary>
        public SpriteAnimHandle OnLoop(Action callback)
        {
            _owner?.AddLoop(_id, callback);
            return this;
        }

        /// <summary>이름이 정확히 같은 이벤트가 발생할 때마다 호출합니다. 애니메이션에 없는 이벤트면 등록할 때 경고합니다.</summary>
        public SpriteAnimHandle OnEvent(string eventName, Action callback)
        {
            _owner?.AddEvent(_id, eventName, callback);
            return this;
        }

        /// <summary>이름이 정확히 같은 이벤트가 발생할 때마다 값과 함께 호출합니다.</summary>
        public SpriteAnimHandle OnEvent(string eventName, Action<SpriteEvent> callback)
        {
            _owner?.AddEvent(_id, eventName, callback);
            return this;
        }

        /// <summary>발생하는 모든 이벤트를 값과 함께 받습니다.</summary>
        public SpriteAnimHandle OnAnyEvent(Action<SpriteEvent> callback)
        {
            _owner?.AddAnyEvent(_id, callback);
            return this;
        }

        #endregion

        #region Public API - Control

        /// <summary>재생 추적을 취소합니다. 결과는 Canceled 이고 콜백은 더 오지 않습니다. 애니메이션 자체는 멈추지 않습니다.</summary>
        public void Cancel()
        {
            _owner?.Cancel(_id);
        }

#if COCOALIB_UNITASK
        /// <summary>
        /// 재생이 끝날 때까지 기다리고 그 사유를 돌려줍니다. 기록이 이미 정리된 핸들이나 빈 핸들은 Canceled 를 바로 돌려줍니다.
        /// </summary>
        /// <param name="cancellationToken">
        /// 기다리기만 그만두며, 취소되면 OperationCanceledException 을 던집니다. 재생에는 영향이 없습니다.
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
