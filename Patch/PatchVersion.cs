using System;
using System.Globalization;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// "1.2.10" 같은 점 구분 버전 비교와 UTC 시각 파싱 도우미입니다.
    /// </summary>
    /// <remarks>
    /// 문자열 비교로는 "1.10" 이 "1.9" 보다 작게 나오므로 마디마다 숫자로 비교합니다.
    /// 마디 안의 숫자 뒤 글자("3-beta" 의 "-beta")는 무시하고, 마디 수가 다르면 빠진 마디를 0 으로 봅니다("1.2" == "1.2.0").
    /// </remarks>
    public static class PatchVersion
    {
        #region Public API

        /// <summary>a 가 b 보다 작으면 음수, 같으면 0, 크면 양수입니다.</summary>
        public static int Compare(string a, string b)
        {
            string[] left = (a ?? string.Empty).Trim().Split('.');
            string[] right = (b ?? string.Empty).Trim().Split('.');
            int count = Math.Max(left.Length, right.Length);
            for (int i = 0; i < count; i++)
            {
                long l = i < left.Length ? LeadingNumber(left[i]) : 0;
                long r = i < right.Length ? LeadingNumber(right[i]) : 0;
                if (l != r)
                {
                    return l < r ? -1 : 1;
                }
            }

            return 0;
        }

        /// <summary>UTC ISO 8601 문자열을 읽습니다. 시간대 표시가 없으면 UTC 로 봅니다.</summary>
        public static bool TryParseUtc(string text, out DateTime utc)
        {
            utc = default;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            return DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }

        /// <summary>UTC 시각을 매니페스트 형식("yyyy-MM-ddTHH:mm:ssZ")으로 씁니다.</summary>
        public static string FormatUtc(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private Helpers

        private static long LeadingNumber(string part)
        {
            long value = 0;
            for (int i = 0; i < part.Length; i++)
            {
                char c = part[i];
                if (c < '0' || c > '9')
                {
                    break;
                }

                value = value * 10 + (c - '0');
                if (value > int.MaxValue)
                {
                    return int.MaxValue;
                }
            }

            return value;
        }

        #endregion
    }
}
