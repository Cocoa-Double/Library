using System;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 재시도 횟수와 대기 시간을 정하는 정책입니다. 일시적인 실패만 재시도하고, 대기 시간은 지수 백오프에 jitter 를 더해 정합니다.
    /// </summary>
    /// <remarks>
    /// jitter 는 여러 클라이언트가 같은 순간에 다시 몰려 서버를 또 무너뜨리는 것(thundering herd)을 줄입니다.
    /// 서버 오류(5xx)도 재시도하므로, 결제처럼 두 번 처리되면 안 되는 요청에는 WithRetry(RetryPolicy.None) 을 지정하세요.
    /// </remarks>
    public sealed class RetryPolicy
    {
        #region Static

        /// <summary>기본 정책. 첫 시도를 포함해 최대 5 번 시도합니다. 부를 때마다 새 인스턴스를 돌려줍니다.</summary>
        public static RetryPolicy Default
        {
            get { return new RetryPolicy(); }
        }

        /// <summary>재시도하지 않는 정책. 한 번만 시도합니다.</summary>
        public static RetryPolicy None
        {
            get { return new RetryPolicy { MaxAttempts = 1 }; }
        }

        #endregion

        #region Properties

        //== 설정 객체라 auto-property 로 둡니다.

        /// <summary>첫 시도를 포함한 최대 시도 횟수. 1 보다 작으면 1 로 봅니다.</summary>
        public int MaxAttempts { get; set; } = 5;

        /// <summary>연결 오류, 타임아웃, 오프라인의 기준 대기 시간(초).</summary>
        public float BaseDelaySeconds { get; set; } = 1.0f;

        /// <summary>서버 오류(5xx)의 기준 대기 시간(초).</summary>
        public float ServerUnavailableDelaySeconds { get; set; } = 5.0f;

        /// <summary>대기 시간 상한(초).</summary>
        public float MaxDelaySeconds { get; set; } = 15.0f;

        /// <summary>재시도마다 대기 시간에 곱하는 배수.</summary>
        public float BackoffMultiplier { get; set; } = 2.0f;

        /// <summary>대기 시간에 더하거나 빼는 무작위 비율. 0.2 면 ±20% 입니다.</summary>
        public float JitterRatio { get; set; } = 0.2f;

        #endregion

        #region Public API

        /// <summary>attempt 번째 시도가 끝난 뒤 한 번 더 시도할 수 있는지 판정합니다. attempt 는 1 부터 셉니다.</summary>
        public bool CanRetry(NetworkStatus status, int attempt)
        {
            return IsRetryable(status) && attempt < Math.Max(1, MaxAttempts);
        }

        /// <summary>재시도 대상 상태인지 판정합니다.</summary>
        public bool IsRetryable(NetworkStatus status)
        {
            switch (status)
            {
                case NetworkStatus.Offline:
                case NetworkStatus.Timeout:
                case NetworkStatus.ConnectionError:
                case NetworkStatus.ServerUnavailable:
                    return true;
                default:
                    //== 성공, 인증, 정지, 4xx, 직렬화, 취소는 다시 보내도 결과가 같으므로 재시도하지 않습니다.
                    return false;
            }
        }

        /// <summary>
        /// 다음 시도까지 기다릴 시간(초)을 계산합니다. attempt 는 방금 끝난 시도의 번호로 1 부터 셉니다.
        /// </summary>
        public float GetDelaySeconds(NetworkStatus status, int attempt)
        {
            float baseDelay = status == NetworkStatus.ServerUnavailable
                ? ServerUnavailableDelaySeconds
                : BaseDelaySeconds;

            //== 지수 백오프: base * multiplier^(attempt - 1)
            float delay = baseDelay * (float)Math.Pow(BackoffMultiplier, Math.Max(0, attempt - 1));
            if (delay > MaxDelaySeconds)
            {
                delay = MaxDelaySeconds;
            }

            if (JitterRatio > 0f)
            {
                float jitter = delay * JitterRatio;
                delay += UnityEngine.Random.Range(-jitter, jitter);
            }

            return delay < 0f ? 0f : delay;
        }

        #endregion
    }
}
