using System;
using System.Threading;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// Protected 값 타입이 쓰는 마스크 키를 만듭니다.
    /// </summary>
    /// <remarks>
    /// 암호학적 난수가 필요한 곳이 아닙니다. 값마다, 쓸 때마다 키가 달라져 메모리에서 같은 무늬가 반복되지 않으면 충분하므로
    /// 빠른 SplitMix64 를 씁니다. 상태는 Interlocked 로 올려 여러 스레드에서 불러도 같은 키가 겹치지 않습니다.
    /// 0 은 마스크를 씌워도 원래 값이 그대로 남으므로 돌려주지 않습니다.
    /// </remarks>
    internal static class ProtectedKey
    {
        #region Constants

        private const ulong GoldenGamma = 0x9E3779B97F4A7C15UL;

        #endregion

        #region Static Fields

        //== 실행마다 다른 출발점. 시각과 GUID 를 섞어 두 실행이 같은 키 순서를 갖지 않게 합니다.
        private static long _state = unchecked((long)((ulong)DateTime.UtcNow.Ticks ^ ((ulong)Guid.NewGuid().GetHashCode() << 32) ^ (ulong)Environment.TickCount));

        #endregion

        #region Public API

        /// <summary>0 이 아닌 64비트 키.</summary>
        public static long NextLong()
        {
            ulong value = Mix(unchecked((ulong)Interlocked.Add(ref _state, unchecked((long)GoldenGamma))));
            return value == 0UL ? unchecked((long)GoldenGamma) : unchecked((long)value);
        }

        /// <summary>0 이 아닌 32비트 키.</summary>
        public static int NextInt()
        {
            long value = NextLong();
            int key = unchecked((int)(value ^ (value >> 32)));
            return key == 0 ? unchecked((int)0x9E3779B9) : key;
        }

        /// <summary>0 이 아닌 32비트 키와, 같은 64비트 난수의 나머지 절반에서 뽑은 32비트 잡음.</summary>
        /// <remarks>키와 잡음이 함께 필요한 곳에서 상태를 한 번만 올리도록 씁니다. 두 값은 SplitMix64 출력의 위아래 절반이라 서로 독립적으로 흩어져 있습니다.</remarks>
        public static int NextInt(out int noise)
        {
            long value = NextLong();
            noise = unchecked((int)value);
            int key = unchecked((int)(value >> 32));
            return key == 0 ? unchecked((int)0x9E3779B9) : key;
        }

        #endregion

        #region Private Helpers

        //== SplitMix64 의 섞기 단계. 연속된 상태값을 고르게 흩어 줍니다.
        private static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        #endregion
    }
}
