using System;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 결과를 성공, 실패, 에러 세 갈래로 이어서 처리하는 확장입니다. UniTask 결과에도 바로 이어 붙일 수 있습니다.
    /// <code>
    /// await client.GetAsync&lt;Profile&gt;("/profile")
    ///     .OnSuccess(profile =&gt; Apply(profile))
    ///     .OnFailure(error =&gt; ShowRejected(error))
    ///     .OnError(error =&gt; ShowRetry(error));
    /// </code>
    /// </summary>
    /// <remarks>
    /// 세 분류는 서로 겹치지 않으므로 한 결과에서 핸들러는 많아야 하나만 실행됩니다.
    /// 핸들러에서 던진 예외는 삼키지 않고 그대로 전파합니다. 호출하는 쪽의 버그를 숨기지 않기 위해서입니다.
    /// </remarks>
    public static class NetworkResultExtensions
    {
        #region Public API - Sync

        /// <summary>성공이면 값을 넘겨 실행합니다.</summary>
        public static NetworkResult<T> OnSuccess<T>(this NetworkResult<T> result, Action<T> action)
        {
            if (result.Outcome == NetworkOutcome.Success)
            {
                action?.Invoke(result.Value);
            }

            return result;
        }

        /// <summary>서버가 거부한 실패면 에러를 넘겨 실행합니다.</summary>
        public static NetworkResult<T> OnFailure<T>(this NetworkResult<T> result, Action<NetworkError> action)
        {
            if (result.Outcome == NetworkOutcome.Failure)
            {
                action?.Invoke(result.Error);
            }

            return result;
        }

        /// <summary>통신이나 시스템 에러면 에러를 넘겨 실행합니다.</summary>
        public static NetworkResult<T> OnError<T>(this NetworkResult<T> result, Action<NetworkError> action)
        {
            if (result.Outcome == NetworkOutcome.Error)
            {
                action?.Invoke(result.Error);
            }

            return result;
        }

        #endregion

        #region Public API - UniTask

        /// <summary>UniTask 결과에 이어 붙입니다. 성공이면 값을 넘겨 실행합니다.</summary>
        public static async UniTask<NetworkResult<T>> OnSuccess<T>(this UniTask<NetworkResult<T>> task, Action<T> action)
        {
            NetworkResult<T> result = await task;
            return result.OnSuccess(action);
        }

        /// <summary>UniTask 결과에 이어 붙입니다. 서버가 거부한 실패면 에러를 넘겨 실행합니다.</summary>
        public static async UniTask<NetworkResult<T>> OnFailure<T>(this UniTask<NetworkResult<T>> task, Action<NetworkError> action)
        {
            NetworkResult<T> result = await task;
            return result.OnFailure(action);
        }

        /// <summary>UniTask 결과에 이어 붙입니다. 통신이나 시스템 에러면 에러를 넘겨 실행합니다.</summary>
        public static async UniTask<NetworkResult<T>> OnError<T>(this UniTask<NetworkResult<T>> task, Action<NetworkError> action)
        {
            NetworkResult<T> result = await task;
            return result.OnError(action);
        }

        #endregion
    }
}
