using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 숫자 부분을 숫자 크기로 비교하는 문자열 비교기입니다. run_2 가 run_10 보다 앞에 옵니다.
    /// </summary>
    /// <remarks>숫자가 아닌 부분은 대소문자를 가리지 않고 비교하며, 같으면 원래 문자열로 한 번 더 비교해 순서를 고정합니다.</remarks>
    internal sealed class NaturalStringComparer : IComparer<string>
    {
        #region Static

        public static readonly NaturalStringComparer Instance = new NaturalStringComparer();

        #endregion

        #region Public API

        public int Compare(string left, string right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left == null)
            {
                return -1;
            }

            if (right == null)
            {
                return 1;
            }

            int i = 0;
            int j = 0;
            while (i < left.Length && j < right.Length)
            {
                char a = left[i];
                char b = right[j];
                if (IsAsciiDigit(a) && IsAsciiDigit(b))
                {
                    int startA = i;
                    int startB = j;
                    while (i < left.Length && IsAsciiDigit(left[i]))
                    {
                        i++;
                    }

                    while (j < right.Length && IsAsciiDigit(right[j]))
                    {
                        j++;
                    }

                    int compared = CompareDigits(left, startA, i, right, startB, j);
                    if (compared != 0)
                    {
                        return compared;
                    }

                    continue;
                }

                int letter = char.ToUpperInvariant(a).CompareTo(char.ToUpperInvariant(b));
                if (letter != 0)
                {
                    return letter;
                }

                i++;
                j++;
            }

            int length = (left.Length - i).CompareTo(right.Length - j);
            return length != 0 ? length : string.CompareOrdinal(left, right);
        }

        #endregion

        #region Private Helpers

        //== 전각·아라비아 숫자까지 숫자로 보면 비교 순서가 꼬이므로 0~9 만 숫자로 봅니다.
        private static bool IsAsciiDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        //== 앞의 0 을 빼고 자릿수, 그다음 숫자 순으로 비교합니다. 아무리 긴 숫자도 넘치지 않습니다.
        private static int CompareDigits(string left, int startA, int endA, string right, int startB, int endB)
        {
            while (startA < endA - 1 && left[startA] == '0')
            {
                startA++;
            }

            while (startB < endB - 1 && right[startB] == '0')
            {
                startB++;
            }

            int digits = (endA - startA).CompareTo(endB - startB);
            if (digits != 0)
            {
                return digits;
            }

            for (; startA < endA; startA++, startB++)
            {
                int compared = left[startA].CompareTo(right[startB]);
                if (compared != 0)
                {
                    return compared;
                }
            }

            return 0;
        }

        #endregion
    }
}
