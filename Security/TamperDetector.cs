using System;
using System.Diagnostics;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// Protected 값 타입이 메모리 변조를 알리는 곳입니다. 게임은 Detected 를 구독해 서버 신고나 경고 같은 대응을 정합니다.
    /// </summary>
    /// <remarks>
    /// 한 번 감지하면 Reset 전까지 다시 알리지 않습니다. 변조된 값은 읽을 때마다 어긋나므로, 막지 않으면 매 프레임 같은 알림이 쏟아집니다.
    /// <para>
    /// Detected 는 값을 읽은 스레드에서 발생합니다. 보통 메인 스레드지만, 다른 스레드에서 Protected 값을 읽는다면 구독자가 스레드를 고려해야 합니다.
    /// 구독자 하나의 예외는 다른 구독자와 값 읽기를 막지 않습니다.
    /// </para>
    /// <para>
    /// TamperInfo.Location 은 스택에서 찾은 메서드 이름입니다. IL2CPP 빌드에서는 인라이닝 때문에 "unknown" 이나 바깥 메서드가 나올 수 있어 참고용입니다.
    /// </para>
    /// </remarks>
    public static class TamperDetector
    {
        #region Static Fields

        private static Action<TamperInfo> _detected;
        private static readonly object _gate = new object();

        #endregion

        #region Properties

        /// <summary>변조를 감지했는지. Reset 전까지 유지됩니다.</summary>
        public static bool IsDetected { get; private set; }

        /// <summary>마지막으로 감지한 정보. 감지 전에는 default 입니다.</summary>
        public static TamperInfo LastDetection { get; private set; }

        #endregion

        #region Events

        /// <summary>메모리 변조를 처음 감지하면 발생합니다.</summary>
        public static event Action<TamperInfo> Detected
        {
            add { lock (_gate) { _detected += value; } }
            remove { lock (_gate) { _detected -= value; } }
        }

        #endregion

        #region Public API

        /// <summary>감지 상태를 지웁니다. 다음 변조부터 다시 알립니다. 새 세션을 시작하거나 테스트할 때 씁니다.</summary>
        public static void Reset()
        {
            lock (_gate)
            {
                IsDetected = false;
                LastDetection = default;
            }
        }

        /// <summary>감지를 직접 일으킵니다. 대응 흐름을 시험할 때 씁니다.</summary>
        public static void Trigger(string reason)
        {
            Raise(new TamperInfo("Manual", FindCaller(), reason, DateTime.UtcNow));
        }

        #endregion

        #region Internal API

        //== Protected 값 타입이 미끼와 실제 값이 어긋난 것을 발견했을 때 부릅니다. 이미 감지했으면 문자열을 만들지 않고 돌아갑니다.
        internal static void Report<T>(string valueType, T real, T decoy)
        {
            if (IsDetected)
            {
                return;
            }

            Raise(new TamperInfo(valueType, FindCaller(), $"real:{real} decoy:{decoy}", DateTime.UtcNow));
        }

        #endregion

        #region Private Helpers

        private static void Raise(TamperInfo info)
        {
            Action<TamperInfo> handlers;
            lock (_gate)
            {
                if (IsDetected)
                {
                    return;
                }

                IsDetected = true;
                LastDetection = info;
                handlers = _detected;
            }

            Log.Warning($"[TamperDetector] 메모리 변조 감지: {info}", LogColor.Yellow);

            if (handlers == null)
            {
                return;
            }

            //== 구독자 하나의 예외가 다른 구독자와 값을 읽던 코드를 막지 않도록 개별로 호출합니다.
            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<TamperInfo>)list[i]).Invoke(info);
                }
                catch (Exception e)
                {
                    Log.Error($"[TamperDetector] Detected 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        //== 값 타입에는 이름이 없어, 그 값을 읽던 메서드를 남깁니다. 감지했을 때 한 번만 부르므로 StackTrace 비용은 문제되지 않습니다.
        private static string FindCaller()
        {
            StackFrame[] frames = new StackTrace(false).GetFrames();
            if (frames == null)
            {
                return "unknown";
            }

            for (int i = 0; i < frames.Length; i++)
            {
                Type type = frames[i].GetMethod()?.DeclaringType;
                if (type != null && type.Namespace != typeof(TamperDetector).Namespace)
                {
                    return $"{type.Name}.{frames[i].GetMethod().Name}";
                }
            }

            return "unknown";
        }

#if UNITY_EDITOR
        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 감지 상태와 구독이 남지 않게 합니다.
        //== 플레이어 빌드에서는 정적 상태가 처음부터 비어 있고, 같은 시점에 등록한 구독을 지우지 않도록 에디터에서만 돌립니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            lock (_gate)
            {
                _detected = null;
                IsDetected = false;
                LastDetection = default;
            }
        }
#endif

        #endregion
    }
}
