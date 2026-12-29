using System;
using System.Runtime.CompilerServices;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 이벤트 구독자를 하나씩 따로 호출해, 한 구독자의 예외가 나머지 구독자와 호출한 코드를 막지 않게 하는 도우미입니다.
    /// </summary>
    /// <remarks>
    /// 예외는 "{tag} {eventName} 구독자에서 예외 발생: {예외}" 형식으로 Log.Error 에 남깁니다. tag 는 대괄호까지 포함한 로그 머리("[SoundManager]")입니다.
    /// 일반 Raise 는 호출마다 GetInvocationList 배열을 만듭니다(구독자가 없으면 할당 없음). 프레임마다 불리는 이벤트는 구독이 바뀔 때만 배열을 다시 만드는
    /// <see cref="GetCachedInvocationList"/> + Delegate[] 를 받는 Raise 오버로드를 쓰세요. 그쪽은 첫 호출 뒤로 할당이 없습니다.
    /// </remarks>
    public static class SafeEvent
    {
        #region Static Fields

        //== 테스트가 Log.Error(네이티브 호출) 대신 메시지를 받아 보게 합니다. null 이면 Log.Error 로 남깁니다.
        internal static Action<string> ErrorSink;

        #endregion

        #region Public API - Raise

        /// <summary>구독자를 하나씩 호출합니다. handlers 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise(Action handlers, string tag, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Raise(handlers.GetInvocationList(), tag, eventName);
        }

        /// <summary>구독자를 하나씩 호출합니다. handlers 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise<T>(Action<T> handlers, T arg, string tag, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Raise(handlers.GetInvocationList(), arg, tag, eventName);
        }

        /// <summary>구독자를 하나씩 호출합니다. handlers 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise<T1, T2>(Action<T1, T2> handlers, T1 arg1, T2 arg2, string tag, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Raise(handlers.GetInvocationList(), arg1, arg2, tag, eventName);
        }

        /// <summary>구독자를 하나씩 호출합니다. handlers 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise<T1, T2, T3>(Action<T1, T2, T3> handlers, T1 arg1, T2 arg2, T3 arg3, string tag, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T1, T2, T3>)list[i]).Invoke(arg1, arg2, arg3);
                }
                catch (Exception e)
                {
                    ReportSubscriber(tag, eventName, e);
                }
            }
        }

        #endregion

        #region Public API - Cached List

        /// <summary>
        /// 구독자 배열을 캐시에서 꺼냅니다. 캐시가 비어 있으면 지금 구독자로 만들어 둡니다. 구독자가 없으면 null.
        /// 구독을 더하거나 뺄 때 cache 를 null 로 비워야 합니다. 캐시한 배열은 고치지 않으므로, 순회 도중 구독이 바뀌어도 이번 순회는 지금 배열로 끝납니다.
        /// </summary>
        public static Delegate[] GetCachedInvocationList(Delegate handlers, ref Delegate[] cache)
        {
            if (handlers == null)
            {
                return null;
            }

            if (cache == null)
            {
                cache = handlers.GetInvocationList();
            }

            return cache;
        }

        /// <summary>구독자 배열(Action)을 하나씩 호출합니다. list 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise(Delegate[] list, string tag, string eventName)
        {
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action)list[i]).Invoke();
                }
                catch (Exception e)
                {
                    ReportSubscriber(tag, eventName, e);
                }
            }
        }

        /// <summary>구독자 배열(Action&lt;T&gt;)을 하나씩 호출합니다. list 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise<T>(Delegate[] list, T arg, string tag, string eventName)
        {
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T>)list[i]).Invoke(arg);
                }
                catch (Exception e)
                {
                    ReportSubscriber(tag, eventName, e);
                }
            }
        }

        /// <summary>구독자 배열(Action&lt;T1, T2&gt;)을 하나씩 호출합니다. list 가 null 이면 아무것도 하지 않습니다.</summary>
        public static void Raise<T1, T2>(Delegate[] list, T1 arg1, T2 arg2, string tag, string eventName)
        {
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T1, T2>)list[i]).Invoke(arg1, arg2);
                }
                catch (Exception e)
                {
                    ReportSubscriber(tag, eventName, e);
                }
            }
        }

        #endregion

        #region Public API - Single Callback

        /// <summary>
        /// 콜백 하나를 예외를 잡아 호출합니다(완료 콜백처럼 구독자가 하나인 경우). 할당이 없습니다.
        /// 예외는 "{tag} {what} 콜백에서 예외 발생" 으로 남깁니다. what 이 null 이면 "{tag} 콜백에서 예외 발생" 입니다.
        /// 여러 구독자가 붙는 이벤트에는 Raise 를 쓰세요. 여기서는 앞 구독자가 던지면 뒤 구독자가 불리지 않습니다.
        /// </summary>
        public static void Invoke(Action callback, string tag, string what = null)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback();
            }
            catch (Exception e)
            {
                ReportCallback(tag, what, e);
            }
        }

        /// <inheritdoc cref="Invoke(Action, string, string)"/>
        public static void Invoke<T>(Action<T> callback, T arg, string tag, string what = null)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(arg);
            }
            catch (Exception e)
            {
                ReportCallback(tag, what, e);
            }
        }

        /// <inheritdoc cref="Invoke(Action, string, string)"/>
        public static void Invoke<T1, T2>(Action<T1, T2> callback, T1 arg1, T2 arg2, string tag, string what = null)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(arg1, arg2);
            }
            catch (Exception e)
            {
                ReportCallback(tag, what, e);
            }
        }

        #endregion

        #region Private Helpers

        //== 예외 경로에서만 문자열을 만듭니다. 인라인되지 않게 두어 정상 경로를 가볍게 유지합니다.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReportSubscriber(string tag, string eventName, Exception exception)
        {
            Report($"{tag} {eventName} 구독자에서 예외 발생: {exception}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReportCallback(string tag, string what, Exception exception)
        {
            Report(what == null ? $"{tag} 콜백에서 예외 발생: {exception}" : $"{tag} {what} 콜백에서 예외 발생: {exception}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Report(string message)
        {
            Action<string> sink = ErrorSink;
            if (sink != null)
            {
                sink(message);
                return;
            }

            Log.Error(message);
        }

        #endregion
    }
}
