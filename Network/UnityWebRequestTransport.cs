using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine.Networking;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// UnityWebRequest 로 한 번 송수신하는 기본 전송입니다. WebGL 을 포함한 모든 플랫폼에서 동작합니다.
    /// </summary>
    /// <remarks>
    /// UniTask 는 HTTP 오류나 연결 오류에서 예외를 던지므로, 예외 여부와 상관없이 요청의 result 와 응답 코드로 결과를 분류합니다.
    /// 취소되면 요청을 중단하고 OperationCanceledException 을 그대로 던집니다.
    /// </remarks>
    public sealed class UnityWebRequestTransport : ITransport
    {
        #region Constants

        /// <summary>TransportRequest.TimeoutSeconds 가 0 일 때 쓰는 타임아웃(초).</summary>
        public const int DefaultTimeoutSeconds = 15;

        #endregion

        #region Public API

        public async UniTask<TransportResponse> SendAsync(TransportRequest request, CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            using (UnityWebRequest unityRequest = Build(request))
            {
                try
                {
                    await unityRequest.SendWebRequest().WithCancellation(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    //== 실패 종류는 아래에서 요청 상태로 판정합니다.
                }

                return Classify(unityRequest);
            }
        }

        #endregion

        #region Private Helpers

        private static UnityWebRequest Build(TransportRequest request)
        {
            UnityWebRequest unityRequest = new UnityWebRequest(request.Url, ToMethod(request.Verb))
            {
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = request.TimeoutSeconds > 0 ? request.TimeoutSeconds : DefaultTimeoutSeconds
            };

            if (request.Body != null && request.Body.Length > 0)
            {
                unityRequest.uploadHandler = new UploadHandlerRaw(request.Body);
            }

            IReadOnlyList<KeyValuePair<string, string>> headers = request.Headers;
            if (headers != null)
            {
                for (int i = 0; i < headers.Count; i++)
                {
                    unityRequest.SetRequestHeader(headers[i].Key, headers[i].Value);
                }
            }

            return unityRequest;
        }

        private static TransportResponse Classify(UnityWebRequest unityRequest)
        {
            long code = unityRequest.responseCode;
            string body = unityRequest.downloadHandler != null ? unityRequest.downloadHandler.text : null;
            string error = unityRequest.error;

            switch (unityRequest.result)
            {
                case UnityWebRequest.Result.Success:
                    return new TransportResponse(TransportResult.Success, code, body, null);

                case UnityWebRequest.Result.ProtocolError:
                    return new TransportResponse(TransportResult.HttpError, code, body, error);

                case UnityWebRequest.Result.DataProcessingError:
                    return new TransportResponse(TransportResult.DataError, code, body, error);

                case UnityWebRequest.Result.ConnectionError:
                    //== UnityWebRequest 는 타임아웃도 ConnectionError 로 보고하므로 메시지로 구분합니다.
                    bool isTimeout = !string.IsNullOrEmpty(error)
                        && error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                    return new TransportResponse(isTimeout ? TransportResult.Timeout : TransportResult.ConnectionError, code, body, error);

                default:
                    return new TransportResponse(TransportResult.ConnectionError, code, body, error);
            }
        }

        private static string ToMethod(HttpVerb verb)
        {
            switch (verb)
            {
                case HttpVerb.Post:
                    return UnityWebRequest.kHttpVerbPOST;
                case HttpVerb.Put:
                    return UnityWebRequest.kHttpVerbPUT;
                case HttpVerb.Delete:
                    return UnityWebRequest.kHttpVerbDELETE;
                default:
                    return UnityWebRequest.kHttpVerbGET;
            }
        }

        #endregion
    }
}
