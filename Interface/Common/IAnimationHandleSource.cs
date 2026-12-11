using System;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

namespace Cocoa.Lib.Common
{
    /// <summary>
    /// AnimationHandle 이 콜백을 걸 곳입니다. 재생기(SpineAnimator, SpriteAnimationState)가 구현합니다. 게임 코드에서 직접 부를 일은 없습니다.
    /// </summary>
    public interface IAnimationHandleSource
    {
        /// <summary>재생이 아직 끝나지 않았는지.</summary>
        bool IsActive(long id);

        /// <summary>끝나면 결과와 함께 한 번. 이미 끝났으면 바로 부릅니다.</summary>
        void AddEnd(long id, Action<AnimationEndReason> callback);

        /// <summary>Completed 로 끝나면 한 번.</summary>
        void AddComplete(long id, Action callback);

        /// <summary>Interrupted 로 끝나면 한 번.</summary>
        void AddInterrupt(long id, Action callback);

        /// <summary>이름이 같은 이벤트마다.</summary>
        void AddEvent(long id, string eventName, Action callback);

        /// <summary>모든 이벤트마다 이름과 함께.</summary>
        void AddAnyEvent(long id, Action<string> callback);

        /// <summary>추적을 취소합니다(Canceled).</summary>
        void Cancel(long id);

#if COCOALIB_UNITASK
        /// <summary>끝날 때까지 기다립니다.</summary>
        UniTask<AnimationEndReason> WaitAsync(long id, CancellationToken cancellationToken);
#endif
    }
}
