using System;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    //== 결과가 null 일 때의 실패 문구를 고르는 요청 종류입니다.
    internal enum AssetRequestKind
    {
        Load,
        Instantiate,
        InstantiateComponent
    }

    /// <summary>
    /// 콜백 기반 로드 API(ResourceHandler, AssetGroupManager)가 함께 쓰는 결과 대기, 실패 전달, 콜백 호출 단계입니다.
    /// </summary>
    /// <remarks>
    /// 취소는 기본으로 실패가 아니므로 콜백 없이 끝납니다. 참조는 로더가 이미 정리했습니다. AssetGroupManager 는 예전처럼 취소도 실패로 알립니다(reportCancel).
    /// 결과가 null 인 실패는 AssetLoader 가 원인을 기록했으므로, onFailed 가 없어도 다시 기록하지 않습니다.
    /// 되돌리기(참조 해제, 인스턴스 파괴) 조건은 API 마다 달라 호출한 쪽이 맡습니다.
    /// </remarks>
    internal static class AssetCallbackDispatcher
    {
        #region Public API

        /// <summary>
        /// 요청을 기다려 결과를 돌려줍니다. 취소, 예외, null 결과면 null 을 돌려주며, 예외와 null 결과는 onFailed 로 알립니다.
        /// </summary>
        /// <param name="reportCancel">true 면 취소(OperationCanceledException)도 다른 예외처럼 onFailed 로 알립니다.</param>
        public static async UniTask<T> AwaitResultAsync<T>(UniTask<T> operation, AssetRequestKind kind, string tag, string key, Action<Exception> onFailed, bool reportCancel = false)
            where T : Object
        {
            T result;
            try
            {
                result = await operation;
            }
            catch (OperationCanceledException) when (!reportCancel)
            {
                return null;
            }
            catch (Exception e)
            {
                HandleError(tag, key, e, onFailed);
                return null;
            }

            if (result == null)
            {
                HandleError(tag, key, new InvalidOperationException(GetNullResultMessage(kind, key, typeof(T))), onFailed, false);
                return null;
            }

            return result;
        }

        /// <summary>키가 비었으면 onFailed 로 알리고 true 를 돌려줍니다.</summary>
        public static bool RejectEmptyKey(string tag, string key, Action<Exception> onFailed)
        {
            if (!string.IsNullOrEmpty(key))
            {
                return false;
            }

            HandleError(tag, key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
            return true;
        }

        /// <summary>
        /// 실패를 onFailed 로 넘깁니다. onFailed 가 없으면 logWhenUnhandled 일 때만 에러 로그를 남깁니다.
        /// logWhenUnhandled 가 false 면 AssetLoader 가 이미 원인을 기록한 실패입니다.
        /// </summary>
        public static void HandleError(string tag, string key, Exception exception, Action<Exception> onFailed, bool logWhenUnhandled = true)
        {
            if (onFailed == null)
            {
                if (logWhenUnhandled)
                {
                    Log.Error($"{tag} '{key}' 요청 실패: {exception.Message}");
                }

                return;
            }

            try
            {
                onFailed(exception);
            }
            catch (Exception e)
            {
                Log.Error($"{tag} '{key}' 의 onFailed 콜백에서 예외 발생: {e}");
            }
        }

        /// <summary>성공 콜백을 부릅니다. 예외는 로그로 남기고 삼킵니다. 이미 참조를 넘긴 뒤라 로더 상태에는 영향이 없습니다.</summary>
        /// <param name="callbackName">로그에 붙일 콜백 이름. null 이면 이름 없이 남깁니다.</param>
        public static void InvokeSafe<T>(Action<T> callback, T value, string tag, string key, string callbackName)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(value);
            }
            catch (Exception e)
            {
                Log.Error(callbackName == null
                    ? $"{tag} '{key}' 콜백에서 예외 발생: {e}"
                    : $"{tag} '{key}' 의 {callbackName} 콜백에서 예외 발생: {e}");
            }
        }

        #endregion

        #region Private Helpers

        private static string GetNullResultMessage(AssetRequestKind kind, string key, Type type)
        {
            switch (kind)
            {
                case AssetRequestKind.Instantiate:
                    return $"'{key}' 인스턴스를 만들지 못했습니다.";
                case AssetRequestKind.InstantiateComponent:
                    return $"'{key}' 에서 {type.Name} 인스턴스를 만들지 못했습니다.";
                default:
                    return $"'{key}' 를 {type.Name} 로 로드하지 못했습니다.";
            }
        }

        #endregion
    }
}
