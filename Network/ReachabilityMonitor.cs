using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// UnityWebRequest HEAD 요청으로 도달성을 확인하는 기본 모니터입니다.
    /// </summary>
    /// <remarks>
    /// 확인 순서는 다음과 같습니다.
    /// <list type="number">
    /// <item>Application.internetReachability 가 NotReachable 이면 요청 없이 바로 오프라인입니다.</item>
    /// <item>CacheSeconds 안에 확인한 결과가 있으면 그 값을 그대로 씁니다. 요청이 몰릴 때 확인 요청이 폭주하지 않게 합니다.</item>
    /// <item>ProbeUrl 에 캐시 방지 쿼리를 붙여 HEAD 요청을 보내고, 성공했고 응답 코드가 ExpectedStatusCodes 에 있으면 온라인입니다.</item>
    /// </list>
    /// <para>
    /// 확인 요청이 진행 중일 때 들어온 호출은 새로 보내지 않고 그 요청의 결과를 함께 기다립니다.
    /// 진행 중인 요청은 특정 호출자의 취소에 묶이지 않으므로, 한 호출자가 취소해도 다른 호출자는 결과를 받습니다. 요청 자체는 TimeoutSeconds 로 끝납니다.
    /// </para>
    /// <para>
    /// IReachabilityFeedback 을 구현해, NetworkClient 가 서버 응답을 받으면 확인 요청 없이 온라인으로 기록합니다.
    /// 그래서 요청이 정상으로 오가는 동안에는 확인 요청을 보내지 않고, 연결 오류가 났을 때만 확인합니다.
    /// </para>
    /// <para>모든 메서드는 메인 스레드에서 호출해야 합니다.</para>
    /// </remarks>
    public sealed class ReachabilityMonitor : IReachabilityMonitor, IReachabilityFeedback
    {
        #region Constants

        private const string DefaultProbeUrl = "https://clients3.google.com/generate_204";
        private const int FallbackTimeoutSeconds = 3;

        #endregion

        #region Fields

        private bool _isOnline = true;
        private bool _hasChecked;
        private float _lastCheckTime;

        //== 진행 중인 확인 요청. UniTaskCompletionSource 는 완료 전에도 여러 호출자가 함께 기다릴 수 있습니다.
        //== (Preserve 는 완료 전에 두 번째 await 가 붙으면 예외가 나므로 쓰지 않습니다.)
        private UniTaskCompletionSource<bool> _probeSource;

        //== 상태를 정할 때마다 올리는 값. 확인 요청 도중 오프라인 판정이 끼어들면 늦게 온 요청 결과를 버립니다.
        private int _stateVersion;

        #endregion

        #region Events

        public event Action<bool> Changed;

        #endregion

        #region Properties

        /// <summary>도달성을 확인할 URL. 기본값은 Google generate_204 입니다.</summary>
        public string ProbeUrl { get; set; } = DefaultProbeUrl;

        /// <summary>확인 요청의 타임아웃(초).</summary>
        public int TimeoutSeconds { get; set; } = FallbackTimeoutSeconds;

        /// <summary>이 시간(초) 안의 직전 결과는 다시 확인하지 않고 씁니다.</summary>
        public float CacheSeconds { get; set; } = 2.0f;

        /// <summary>온라인으로 인정할 응답 코드. null 이면 성공한 응답은 모두 온라인입니다. generate_204 는 204, 그 밖의 일반 페이지는 200 입니다.</summary>
        public long[] ExpectedStatusCodes { get; set; } = { 204, 200 };

        public bool IsOnline
        {
            get { return _isOnline; }
        }

        #endregion

        #region Public API

        public UniTask<bool> CheckAsync(CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<bool>(cancellationToken);
            }

            //== 기기 수준에서 끊겨 있으면 요청 없이 오프라인입니다.
            if (Application.internetReachability == NetworkReachability.NotReachable)
            {
                SetState(false);
                return UniTask.FromResult(false);
            }

            if (_hasChecked && Time.realtimeSinceStartup - _lastCheckTime < CacheSeconds)
            {
                return UniTask.FromResult(_isOnline);
            }

            //== 확인이 동기로 끝나면 ProbeAsync 가 필드를 이미 비웠을 수 있으므로 지역 변수로 돌려줍니다.
            UniTaskCompletionSource<bool> source = _probeSource;
            if (source == null)
            {
                source = new UniTaskCompletionSource<bool>();
                _probeSource = source;
                ProbeAsync(source, _stateVersion).Forget();
            }

            return source.Task.AttachExternalCancellation(cancellationToken);
        }

        /// <summary>서버에서 응답을 받았다는 알림. 온라인으로 기록하고 확인 시각을 새로 고칩니다. 진행 중인 확인 요청의 결과보다 이 알림이 우선합니다.</summary>
        public void ReportReachable()
        {
            SetState(true);
        }

        #endregion

        #region Private Helpers

        private async UniTaskVoid ProbeAsync(UniTaskCompletionSource<bool> source, int version)
        {
            bool online = false;

            try
            {
                using (UnityWebRequest request = UnityWebRequest.Head(AppendCacheBust(ProbeUrl)))
                {
                    request.timeout = TimeoutSeconds > 0 ? TimeoutSeconds : FallbackTimeoutSeconds;

                    try
                    {
                        await request.SendWebRequest();
                    }
                    catch (Exception)
                    {
                        //== 실패 여부는 아래에서 요청 상태로 판정합니다.
                    }

                    online = request.result == UnityWebRequest.Result.Success && IsExpectedCode(request.responseCode);
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[ReachabilityMonitor] 확인 요청을 만들지 못했습니다: {e.Message}", LogColor.Yellow);
            }

            //== 결과를 알리기 전에 비워 둡니다. 결과를 받은 쪽이 바로 다시 확인해도 새 요청을 시작할 수 있습니다.
            if (_probeSource == source)
            {
                _probeSource = null;
            }

            //== 기다리는 동안 다른 판정이 상태를 정했으면 그 판정이 더 새롭습니다.
            if (version == _stateVersion)
            {
                SetState(online);
            }
            else
            {
                online = _isOnline;
            }

            source.TrySetResult(online);
        }

        private void SetState(bool online)
        {
            _stateVersion++;
            _lastCheckTime = Time.realtimeSinceStartup;
            bool changed = !_hasChecked || _isOnline != online;
            _isOnline = online;
            _hasChecked = true;

            if (!changed)
            {
                return;
            }

            //== 구독자 하나의 예외가 나머지 구독자를 막지 않도록 개별로 호출합니다. 상태가 바뀔 때만 불리므로 배열 할당은 문제되지 않습니다.
            Action<bool> handlers = Changed;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<bool>)list[i]).Invoke(online);
                }
                catch (Exception e)
                {
                    Log.Error($"[ReachabilityMonitor] Changed 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private bool IsExpectedCode(long code)
        {
            long[] expected = ExpectedStatusCodes;
            if (expected == null)
            {
                return true;
            }

            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] == code)
                {
                    return true;
                }
            }

            return false;
        }

        //== 중간 캐시가 예전 응답을 돌려주는 것을 막기 위한 쿼리입니다.
        private static string AppendCacheBust(string url)
        {
            string separator = url.IndexOf('?') >= 0 ? "&" : "?";
            return url + separator + "t=" + DateTime.UtcNow.Ticks;
        }

        #endregion
    }
}
