#if UNITY_EDITOR
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Cocoa.Lib.MasterTable
{
    /// <summary>
    /// Table Generator 와 String Table 동기화 도구가 함께 쓰는 에디터 전용 표식입니다. 두 도구가 서로의 어셈블리를 참조하지 않아도 되도록 코어에 둡니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 키 지문: 생성기는 데이터를 넣을 때 행의 키 이름(Key.ToString(), 행 순서)으로 지문(개수 + FNV-1a 64비트 해시)을 만들어 테이블 에셋 임포터의 userData 에 남깁니다.
    /// 동기화 도구는 지금 읽은 키로 같은 지문을 만들어 비교합니다. enum 키는 .asset 에 숫자로 저장되므로, enum 을 다시 생성해 멤버 순서가 바뀌었는데 데이터를 아직 다시 넣지 않았으면
    /// 숫자가 다른 이름으로 읽힙니다. Enum.IsDefined 로는 이 밀림을 잡을 수 없어 지문으로 막습니다.
    /// 지문은 .meta 의 userData 에만 있어 런타임 직렬화 구조는 바뀌지 않습니다.
    /// </para>
    /// <para>
    /// 리로드 대기: 생성기가 코드를 새로 쓰면 SessionState 에 AwaitReloadSessionKey 를 켭니다. 동기화 도구는 이 값이 켜져 있으면 스크립트가 다시 로드될 때까지 기다립니다.
    /// </para>
    /// </remarks>
    public static class MasterTableSyncMarker
    {
        #region Constants

        /// <summary>임포터 userData 에서 키 지문을 나타내는 접두어.</summary>
        public const string KeysPrefix = "cocoalib.keys:";

        /// <summary>코드 생성 뒤 스크립트 리로드를 기다리라는 SessionState 키.</summary>
        public const string AwaitReloadSessionKey = "Cocoa.Lib.Localization.TableSync.AwaitReload";

        private const ulong FnvOffset = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        #endregion

        #region Public API

        /// <summary>키 이름 목록(행 순서)의 지문을 userData 형식("cocoalib.keys:개수:해시")으로 만듭니다. null 키는 빈 문자열로 봅니다.</summary>
        public static string ComputeKeysMarker(IReadOnlyList<string> keys)
        {
            ulong hash = FnvOffset;
            int count = keys != null ? keys.Count : 0;
            for (int i = 0; i < count; i++)
            {
                string key = keys[i] ?? string.Empty;
                for (int c = 0; c < key.Length; c++)
                {
                    hash = (hash ^ key[c]) * FnvPrime;
                }

                //== 키 경계를 넣어 "ab","c" 와 "a","bc" 가 같은 지문이 되지 않게 합니다.
                hash = (hash ^ '\n') * FnvPrime;
            }

            return KeysPrefix + count.ToString(CultureInfo.InvariantCulture) + ":" + hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>userData 에서 키 지문을 찾습니다. 없으면 null 입니다. userData 는 여러 도구가 ';' 로 나눠 쓸 수 있습니다.</summary>
        public static string FindKeysMarker(string userData)
        {
            if (string.IsNullOrEmpty(userData))
            {
                return null;
            }

            string[] parts = userData.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith(KeysPrefix, System.StringComparison.Ordinal))
                {
                    return parts[i];
                }
            }

            return null;
        }

        /// <summary>userData 의 키 지문을 바꾸거나 더합니다. 다른 도구가 쓴 부분은 그대로 둡니다.</summary>
        public static string ReplaceKeysMarker(string userData, string marker)
        {
            if (string.IsNullOrEmpty(userData))
            {
                return marker;
            }

            string[] parts = userData.Split(';');
            StringBuilder builder = new StringBuilder(userData.Length + marker.Length);
            bool replaced = false;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.StartsWith(KeysPrefix, System.StringComparison.Ordinal))
                {
                    if (replaced)
                    {
                        continue;
                    }

                    part = marker;
                    replaced = true;
                }

                if (part.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(';');
                }

                builder.Append(part);
            }

            if (!replaced)
            {
                if (builder.Length > 0)
                {
                    builder.Append(';');
                }

                builder.Append(marker);
            }

            return builder.ToString();
        }

        #endregion
    }
}
#endif
