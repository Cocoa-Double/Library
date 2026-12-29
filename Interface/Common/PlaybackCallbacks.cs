using System;
using System.Collections.Generic;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

namespace Cocoa.Lib.Common
{
    /// <summary>
    /// 재생기가 콜백 하나를 부르는 방법입니다. 예외를 삼키고 로그를 남기며, 필요하면 부르는 동안 재생 기록이 재사용되지 않게 막습니다.
    /// </summary>
    public interface IPlaybackCallbackInvoker
    {
        void Invoke(Action callback);

        void Invoke(Action<AnimationEndReason> callback, AnimationEndReason reason);
    }

    /// <summary>
    /// 재생 하나의 종료 콜백(OnEnd, OnComplete, OnInterrupt)과 결과, 기다리기(WaitAsync)를 담습니다. 재생기(SpriteAnimationState, SpineAnimator)가 재생 기록과 함께 풀에서 재사용합니다.
    /// </summary>
    /// <remarks>
    /// 콜백은 리스트로 들어 등록과 호출에 할당이 없고, 한 구독자의 예외가 나머지를 막지 않습니다.
    /// 끝난 뒤에 거는 콜백은 목록에 쌓지 않고 바로 부릅니다(OnComplete, OnInterrupt 는 결과가 맞을 때만). 게임 코드에서 직접 쓸 일은 없습니다.
    /// </remarks>
    public sealed class PlaybackCallbacks
    {
        #region Fields

        private readonly List<Action<AnimationEndReason>> _ends = new List<Action<AnimationEndReason>>();
        private readonly List<Action> _completes = new List<Action>();
        private readonly List<Action> _interrupts = new List<Action>();
        private bool _isResolved;
        private AnimationEndReason _result;
#if COCOALIB_UNITASK
        //== WaitAsync 를 처음 부를 때 만듭니다. 여러 곳에서 함께 기다릴 수 있습니다.
        private UniTaskCompletionSource<AnimationEndReason> _completion;
#endif

        #endregion

        #region Properties

        /// <summary>결과가 정해졌는지.</summary>
        public bool IsResolved
        {
            get { return _isResolved; }
        }

        /// <summary>정해진 결과. 정해지기 전에는 Completed 입니다.</summary>
        public AnimationEndReason Result
        {
            get { return _result; }
        }

        #endregion

        #region Public API

        /// <summary>끝나면 결과와 함께 한 번 부릅니다. 이미 끝났으면 바로 부릅니다.</summary>
        public void AddEnd(Action<AnimationEndReason> callback, IPlaybackCallbackInvoker invoker)
        {
            if (callback == null)
            {
                return;
            }

            if (_isResolved)
            {
                invoker.Invoke(callback, _result);
                return;
            }

            _ends.Add(callback);
        }

        /// <summary>Completed 로 끝나면 한 번 부릅니다. 이미 Completed 로 끝났으면 바로 부릅니다.</summary>
        public void AddComplete(Action callback, IPlaybackCallbackInvoker invoker)
        {
            Add(_completes, AnimationEndReason.Completed, callback, invoker);
        }

        /// <summary>Interrupted 로 끝나면 한 번 부릅니다. 이미 Interrupted 로 끝났으면 바로 부릅니다.</summary>
        public void AddInterrupt(Action callback, IPlaybackCallbackInvoker invoker)
        {
            Add(_interrupts, AnimationEndReason.Interrupted, callback, invoker);
        }

        /// <summary>결과를 정합니다. 콜백은 Notify 에서 부릅니다. 이미 정해졌으면 false.</summary>
        public bool Resolve(AnimationEndReason result)
        {
            if (_isResolved)
            {
                return false;
            }

            _isResolved = true;
            _result = result;
            return true;
        }

        /// <summary>
        /// 정해진 결과로 OnInterrupt 또는 OnComplete, 그다음 OnEnd 를 부르고 목록을 비운 뒤 기다리는 쪽을 깨웁니다.
        /// beforeWake 는 목록을 비운 뒤, 기다리는 쪽을 깨우기 전에 부릅니다(재생기의 다른 콜백 목록 정리 등).
        /// </summary>
        /// <remarks>부르기 시작할 때의 개수만 부르므로 콜백 안에서 목록이 늘어나도 섞이지 않습니다. 이미 끝난 기록이라 콜백 안에서 새로 거는 콜백은 바로 불립니다.</remarks>
        public void Notify(IPlaybackCallbackInvoker invoker, Action beforeWake = null)
        {
            AnimationEndReason result = _result;
#if COCOALIB_UNITASK
            UniTaskCompletionSource<AnimationEndReason> completion = _completion;
#endif
            if (result == AnimationEndReason.Interrupted)
            {
                InvokeAll(_interrupts, invoker);
            }
            else if (result == AnimationEndReason.Completed)
            {
                InvokeAll(_completes, invoker);
            }

            int count = _ends.Count;
            for (int i = 0; i < count && i < _ends.Count; i++)
            {
                invoker.Invoke(_ends[i], result);
            }

            ClearCallbacks();
            beforeWake?.Invoke();
#if COCOALIB_UNITASK
            completion?.TrySetResult(result);
#endif
        }

        /// <summary>종료 콜백 목록을 비웁니다. 결과와 기다리기는 그대로 둡니다.</summary>
        public void ClearCallbacks()
        {
            _ends.Clear();
            _completes.Clear();
            _interrupts.Clear();
        }

        /// <summary>풀로 돌려보낼 때 처음 상태로 되돌립니다.</summary>
        public void Reset()
        {
            ClearCallbacks();
            _isResolved = false;
            _result = AnimationEndReason.Completed;
#if COCOALIB_UNITASK
            _completion = null;
#endif
        }

#if COCOALIB_UNITASK
        /// <summary>끝날 때까지 기다립니다. 이미 끝났으면 결과를 바로 돌려줍니다. 취소할 수 있는 토큰이면 기다리기만 그만두고 OperationCanceledException 을 던집니다.</summary>
        public UniTask<AnimationEndReason> WaitAsync(CancellationToken cancellationToken)
        {
            if (_isResolved)
            {
                return UniTask.FromResult(_result);
            }

            if (_completion == null)
            {
                _completion = new UniTaskCompletionSource<AnimationEndReason>();
            }

            return cancellationToken.CanBeCanceled
                ? _completion.Task.AttachExternalCancellation(cancellationToken)
                : _completion.Task;
        }
#endif

        #endregion

        #region Private Helpers

        private void Add(List<Action> list, AnimationEndReason reason, Action callback, IPlaybackCallbackInvoker invoker)
        {
            if (callback == null)
            {
                return;
            }

            if (_isResolved)
            {
                if (_result == reason)
                {
                    invoker.Invoke(callback);
                }

                return;
            }

            list.Add(callback);
        }

        private static void InvokeAll(List<Action> list, IPlaybackCallbackInvoker invoker)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count; i++)
            {
                invoker.Invoke(list[i]);
            }
        }

        #endregion
    }
}
