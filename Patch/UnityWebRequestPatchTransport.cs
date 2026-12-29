using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// UnityWebRequest 로 파일을 받는 기본 전송입니다. 메인 스레드에서 불러야 합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 응답은 DownloadHandlerScript 를 상속한 받기 처리기로 받습니다. Content-Length 머리글이 상한보다 크면 표시해 두고, 받은 바이트가 상한을 넘는 순간 ReceiveData 가 false 를 돌려
    /// Unity 가 요청을 멈추게 합니다. 그래서 큰 응답을 메모리에 끝까지 쌓지 않습니다(ReceiveContentLengthHeader(ulong) 서명은 Unity 6 기준, 확인 필요).
    /// </para>
    /// <para>
    /// <b>정체 시간</b>: UnityWebRequest.timeout 은 요청 전체 시간이라 느린 회선에서 큰 파일은 영원히 실패합니다. 그래서 timeout 을 쓰지 않고,
    /// 받은 바이트가 stallTimeoutSeconds 동안 늘지 않을 때(연결이 안 되거나 멈춤) Abort 합니다. 확인은 시작할 때의 동기화 문맥(Unity 메인 스레드)에서 프레임마다 합니다.
    /// 동기화 문맥이 없는 곳(에디터 밖 도구 등)에서는 프레임 확인을 돌릴 수 없어 timeout(전체 시간)으로 대신합니다.
    /// </para>
    /// <para>
    /// UnityWebRequestAsyncOperation 의 completed 콜백을 TaskCompletionSource 로 이어 UniTask 없이도 기다립니다.
    /// 취소 콜백은 다른 스레드에서 올 수 있어 Abort 는 시작할 때의 동기화 문맥(Unity 메인 스레드)으로 보내 실행합니다.
    /// </para>
    /// <para>
    /// 서명이 내용 변조를 막으므로 http 로도 안전하게 검증되지만, 무엇을 받는지가 네트워크에 그대로 보이고 중간자가 오래된 파일을 계속 주어 갱신을 막을 수 있습니다.
    /// 그래서 https 가 아닌 주소는 한 번 경고합니다(에디터·개발 빌드 로그). Unity 2022 이후 기본값인 Player Settings 의 "Allow downloads over HTTP = Not allowed" 에서는
    /// http 요청이 시작부터 예외를 던지는데, 이 전송은 그 예외를 잡아 요청을 정리하고 실패 결과(설정 안내 포함)로 돌려줍니다.
    /// </para>
    /// </remarks>
    public sealed class UnityWebRequestPatchTransport : IPatchTransport
    {
        #region Constants

        private const int DefaultStallSeconds = 30;

        //== Content-Length 로 미리 잡는 버퍼의 최대 크기. 머리글은 검증 전이라 이보다 큰 값은 받는 만큼만 늘립니다.
        private const int MaxPresizeBytes = 16 * 1024 * 1024;

        #endregion

        #region Nested Types

        //== 상한을 넘으면 받기를 멈추는 받기 처리기. 받은 바이트 수를 정체 확인에 씁니다(메인 스레드에서만 읽고 씀).
        private sealed class LimitedDownloadHandler : DownloadHandlerScript
        {
            private readonly long _maxBytes;
            private readonly bool _hasCap;
            private readonly MemoryStream _stream = new MemoryStream();

            //== maxBytes 가 0 이하면 상한이 없습니다. 그때는 머리글을 믿고 버퍼를 미리 잡지 않습니다.
            public LimitedDownloadHandler(long maxBytes)
            {
                _hasCap = maxBytes > 0;
                _maxBytes = _hasCap ? maxBytes : long.MaxValue;
            }

            public bool Exceeded { get; private set; }

            public long ReceivedBytes
            {
                get { return _stream.Length; }
            }

            //== Content-Length 로 버퍼를 미리 잡아 꼭 맞게 받았으면 내부 버퍼를 그대로 돌려주고(큰 카탈로그의 복사·GC 를 줄임), 아니면 받은 만큼 복사합니다.
            //== 내부 버퍼를 돌려줄 수 있어 이 전송의 결과(PatchFetchResult.Data)로만 씁니다. 받는 쪽은 배열을 고치지 않습니다.
            public byte[] Bytes
            {
                get { return _stream.Length == _stream.Capacity ? _stream.GetBuffer() : _stream.ToArray(); }
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (Exceeded)
                {
                    return false;
                }

                if (data == null || dataLength <= 0)
                {
                    return true;
                }

                if (_stream.Length + dataLength > _maxBytes)
                {
                    Exceeded = true;
                    return false;
                }

                _stream.Write(data, 0, dataLength);
                return true;
            }

            protected override void ReceiveContentLengthHeader(ulong contentLength)
            {
                //== 머리글만 보고 미리 표시하면 첫 데이터 조각에서 바로 멈춥니다.
                if (contentLength > (ulong)_maxBytes)
                {
                    Exceeded = true;
                    return;
                }

                //== 상한을 준 요청만 min(머리글, 상한, MaxPresizeBytes) 만큼 미리 잡아 받는 동안 두 배씩 늘리며 복사하지 않게 합니다. 상한 확인은 ReceiveData 가 그대로 합니다.
                if (!_hasCap || contentLength == 0 || _stream.Length != 0)
                {
                    return;
                }

                long presize = Math.Min(Math.Min((long)Math.Min(contentLength, (ulong)long.MaxValue), _maxBytes), MaxPresizeBytes);
                if (presize <= _stream.Capacity)
                {
                    return;
                }

                try
                {
                    _stream.Capacity = (int)presize;
                }
                catch (Exception)
                {
                    //== 미리 잡지 못하면 받는 만큼 늘립니다.
                }
            }

            //== downloadHandler.data 는 밖에서 고칠 수 있어 늘 사본을 돌려줍니다.
            protected override byte[] GetData()
            {
                return _stream.ToArray();
            }
        }

        //== 정체 감시가 요청을 멈췄는지 completed 콜백에 알립니다(둘 다 메인 스레드).
        private sealed class StallWatch
        {
            public bool Stalled;
        }

        #endregion

        #region Fields

        private bool _warnedInsecure;

        #endregion

        #region Public API

        public Task<PatchFetchResult> FetchAsync(string url, long maxBytes, int stallTimeoutSeconds, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(url))
            {
                return Task.FromResult(PatchFetchResult.Fail("주소가 비었습니다."));
            }

            bool insecure = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            if (!_warnedInsecure && insecure)
            {
                _warnedInsecure = true;
                Log.Warning($"[Patch] https 가 아닌 주소로 패치를 받습니다: {url}. 서명이 변조는 막지만 https 를 권장합니다.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            int stallSeconds = stallTimeoutSeconds > 0 ? stallTimeoutSeconds : DefaultStallSeconds;
            TaskCompletionSource<PatchFetchResult> source = new TaskCompletionSource<PatchFetchResult>();
            LimitedDownloadHandler handler = new LimitedDownloadHandler(maxBytes);
            UnityWebRequest request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbGET)
            {
                downloadHandler = handler
            };

            SynchronizationContext context = SynchronizationContext.Current;
            if (context == null)
            {
                //== 프레임마다 정체를 볼 수 없는 곳에서는 전체 시간 제한으로 대신합니다.
                request.timeout = stallSeconds;
            }

            StallWatch watch = new StallWatch();
            CancellationTokenRegistration registration = default;
            if (cancellationToken.CanBeCanceled)
            {
                registration = cancellationToken.Register(() =>
                {
                    //== 결과보다 취소가 이기도록 먼저 걸고, Abort 는 메인 스레드에서 합니다(UnityWebRequest 는 메인 스레드 전용).
                    source.TrySetCanceled();
                    SendOrPostCallback abort = _ =>
                    {
                        try
                        {
                            request.Abort();
                        }
                        catch (Exception)
                        {
                            //== 이미 끝나 정리된 요청입니다.
                        }
                    };

                    if (context != null)
                    {
                        context.Post(abort, null);
                    }
                    else
                    {
                        abort(null);
                    }
                });
            }

            UnityWebRequestAsyncOperation operation;
            try
            {
                operation = request.SendWebRequest();
            }
            catch (Exception e)
            {
                //== http 금지 설정(Allow downloads over HTTP = Not allowed) 등으로 요청이 시작부터 실패하면 예외가 바로 나옵니다. 예외를 밖으로 내보내지 않고 정리한 뒤 실패로 돌려줍니다.
                registration.Dispose();
                request.Dispose();
                string hint = insecure
                    ? " http 주소는 Player Settings > Other Settings > Allow downloads over HTTP 가 'Not allowed'(Unity 2022 이후 기본)면 받을 수 없습니다. https 를 쓰거나 개발 중에만 'Allowed in development builds' 로 바꾸세요."
                    : string.Empty;
                return Task.FromResult(PatchFetchResult.Fail($"요청을 시작하지 못했습니다: {e.Message}.{hint}"));
            }

            operation.completed += _ =>
            {
                registration.Dispose();
                try
                {
                    if (handler.Exceeded)
                    {
                        source.TrySetResult(PatchFetchResult.Exceeded(maxBytes));
                    }
                    else if (watch.Stalled)
                    {
                        source.TrySetResult(PatchFetchResult.Fail($"{stallSeconds} 초 동안 받은 바이트가 늘지 않아 멈췄습니다(정체 시간).", request.responseCode));
                    }
                    else if (request.result == UnityWebRequest.Result.Success)
                    {
                        source.TrySetResult(PatchFetchResult.Ok(handler.Bytes, request.responseCode));
                    }
                    else
                    {
                        source.TrySetResult(PatchFetchResult.Fail($"{request.result}: {request.error}", request.responseCode));
                    }
                }
                catch (Exception e)
                {
                    source.TrySetResult(PatchFetchResult.Fail(e.Message));
                }
                finally
                {
                    request.Dispose();
                }
            };

            if (context != null)
            {
                WatchStall(request, handler, source.Task, watch, stallSeconds);
            }

            return source.Task;
        }

        #endregion

        #region Private Helpers

        //== 받은 바이트가 stallSeconds 동안 늘지 않으면 Abort 합니다. 시작할 때의 동기화 문맥(메인 스레드)에서 프레임마다 돌고, 요청이 끝나면(결과가 정해지면) 멈춥니다.
        private static async void WatchStall(UnityWebRequest request, LimitedDownloadHandler handler, Task<PatchFetchResult> result, StallWatch watch, int stallSeconds)
        {
            try
            {
                Stopwatch clock = Stopwatch.StartNew();
                TimeSpan lastProgress = TimeSpan.Zero;
                TimeSpan lastCheck = TimeSpan.Zero;
                long lastBytes = 0;
                while (!result.IsCompleted)
                {
                    await Task.Yield();
                    if (result.IsCompleted)
                    {
                        return;
                    }

                    //== 앞 확인과 1 초 넘게 벌어졌으면 앱이 멈춰 있었던 것(백그라운드, 일시정지, 긴 로딩)이라 그동안을 정체로 세지 않습니다.
                    TimeSpan now = clock.Elapsed;
                    if ((now - lastCheck).TotalSeconds > 1d)
                    {
                        lastProgress = now;
                    }

                    lastCheck = now;

                    long received = handler.ReceivedBytes;
                    if (received != lastBytes)
                    {
                        lastBytes = received;
                        lastProgress = clock.Elapsed;
                        continue;
                    }

                    if ((clock.Elapsed - lastProgress).TotalSeconds >= stallSeconds)
                    {
                        watch.Stalled = true;
                        request.Abort();
                        return;
                    }
                }
            }
            catch (Exception)
            {
                //== 요청이 이미 끝나 정리됐습니다. 결과는 completed 콜백이 정합니다.
            }
        }

        #endregion
    }
}
