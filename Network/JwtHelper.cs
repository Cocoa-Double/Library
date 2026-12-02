using System;
using System.Text;
using UnityEngine;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// JWT 의 만료 시각(exp)만 읽는 헬퍼입니다. 서명은 검증하지 않습니다. 클라이언트가 미리 갱신할지 판단하는 용도입니다.
    /// </summary>
    public static class JwtHelper
    {
        #region Nested Types

        [Serializable]
        private struct JwtPayload
        {
            public long exp;
        }

        #endregion

        #region Public API

        /// <summary>
        /// 토큰이 만료됐거나 곧 만료되는지 판정합니다. exp 를 읽지 못하면 만료로 보고 갱신을 유도합니다.
        /// </summary>
        /// <param name="token">JWT 문자열.</param>
        /// <param name="skewSeconds">여유 시간(초). 실제 만료보다 이만큼 먼저 만료로 봅니다.</param>
        public static bool IsExpired(string token, int skewSeconds = 30)
        {
            if (!TryGetExpiry(token, out long exp))
            {
                return true;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return exp <= now + skewSeconds;
        }

        /// <summary>토큰의 exp(Unix 초)를 읽습니다. 형식이 잘못됐거나 exp 가 없으면 false.</summary>
        public static bool TryGetExpiry(string token, out long exp)
        {
            exp = 0;
            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            //== header.payload.signature 중 payload 만 씁니다.
            int first = token.IndexOf('.');
            if (first < 0)
            {
                return false;
            }

            int second = token.IndexOf('.', first + 1);
            string payloadPart = second < 0
                ? token.Substring(first + 1)
                : token.Substring(first + 1, second - first - 1);

            try
            {
                JwtPayload payload = JsonUtility.FromJson<JwtPayload>(DecodeBase64Url(payloadPart));
                if (payload.exp <= 0)
                {
                    return false;
                }

                exp = payload.exp;
                return true;
            }
            catch (Exception)
            {
                //== base64 나 JSON 형식이 잘못된 토큰입니다.
                return false;
            }
        }

        #endregion

        #region Private Helpers

        private static string DecodeBase64Url(string input)
        {
            string base64 = input.Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2:
                    base64 += "==";
                    break;
                case 3:
                    base64 += "=";
                    break;
            }

            return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }

        #endregion
    }
}
