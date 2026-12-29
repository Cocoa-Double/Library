using System;
using Unity.Collections.LowLevel.Unsafe;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// enum 값을 0 부터 시작하는 배열 인덱스로 바꿔 주는 내부 도우미입니다.
    /// 정의된 값이 0 이상이고 촘촘한 enum 이면 사전 대신 배열로 조회할 수 있게 합니다.
    /// </summary>
    /// <remarks>
    /// 배열 경로를 쓸 수 있는 조건은 다음과 같습니다.
    /// [Flags] 가 아니고, 정의된 값이 모두 0 이상이며, 배열 길이(최대값 + 1)가 서로 다른 정의 값 개수의 2배를 넘지 않아야 합니다.
    /// 0 부터 빈틈없이 이어지는 enum 은 물론 1 부터 시작하거나 빈 번호가 조금 있는 enum 도 포함됩니다.
    /// 조건을 만족하지 않으면 <see cref="DenseLength"/> 가 0 이고, 호출부는 사전 경로를 그대로 씁니다.
    /// </remarks>
    internal static class EnumIndex<TEnum> where TEnum : struct, Enum
    {
        #region Static Fields

        /// <summary>Enum.GetValues 결과를 한 번만 만들어 둔 배열입니다. 외부에 그대로 내보내지 말고 읽기만 하세요.</summary>
        public static readonly TEnum[] Values;

        /// <summary>배열 경로에서 쓸 배열 길이. 0 이면 배열 경로를 쓸 수 없습니다.</summary>
        public static readonly int DenseLength;

        /// <summary>
        /// 열거값을 그대로 인덱스로 쓰는 배열의 길이(0 이상 정의 값의 최댓값 + 1). DenseLength 와 달리 빈 번호가 많아도 0 이 되지 않습니다.
        /// 음수 값과 int 범위를 넘는 값은 빼고 셉니다. 정의 값이 모두 음수면 0 입니다.
        /// </summary>
        public static readonly int SlotCount;

        //== 기저 타입의 바이트 수. 값을 박싱 없이 읽을 때 분기에 씁니다.
        private static readonly int _size;

        #endregion

        #region Initialization

        static EnumIndex()
        {
            Type enumType = typeof(TEnum);
            Values = (TEnum[])Enum.GetValues(enumType);
            _size = UnsafeUtility.SizeOf<TEnum>();
            DenseLength = ComputeDenseLength(enumType);
            SlotCount = ComputeSlotCount();
        }

        //== 초기화 시점에 한 번만 돈다. 부호 있는 기저 타입의 음수를 0 확장 없이 읽으려고 박싱해 변환한다.
        private static int ComputeSlotCount()
        {
            Type underlying = Enum.GetUnderlyingType(typeof(TEnum));
            bool isUnsigned = underlying == typeof(byte)
                || underlying == typeof(ushort)
                || underlying == typeof(uint)
                || underlying == typeof(ulong);

            long max = -1;
            for (int i = 0; i < Values.Length; i++)
            {
                object boxed = Values[i];
                long number;
                if (isUnsigned)
                {
                    ulong unsignedNumber = Convert.ToUInt64(boxed);
                    number = unsignedNumber >= int.MaxValue ? -1 : (long)unsignedNumber;
                }
                else
                {
                    number = Convert.ToInt64(boxed);
                }

                if (number >= 0 && number < int.MaxValue && number > max)
                {
                    max = number;
                }
            }

            return (int)(max + 1);
        }

        //== 초기화 시점에 한 번만 돈다. 박싱과 리플렉션이 있어도 괜찮다.
        private static int ComputeDenseLength(Type enumType)
        {
            if (enumType.IsDefined(typeof(FlagsAttribute), false))
            {
                return 0;
            }

            if (_size != 1 && _size != 2 && _size != 4 && _size != 8)
            {
                return 0;
            }

            if (Values.Length == 0)
            {
                return 0;
            }

            Type underlying = Enum.GetUnderlyingType(enumType);
            bool isSigned = underlying == typeof(sbyte)
                || underlying == typeof(short)
                || underlying == typeof(int)
                || underlying == typeof(long);

            long max = 0;
            for (int i = 0; i < Values.Length; i++)
            {
                object boxed = Values[i];
                long number;
                if (isSigned)
                {
                    number = Convert.ToInt64(boxed);
                }
                else
                {
                    ulong unsignedNumber = Convert.ToUInt64(boxed);
                    if (unsignedNumber > int.MaxValue)
                    {
                        return 0;
                    }
                    number = (long)unsignedNumber;
                }

                if (number < 0 || number > int.MaxValue)
                {
                    return 0;
                }

                //== 박싱 없이 읽는 경로가 실제 값과 같은지 확인한다. 어긋나면 배열 경로를 쓰지 않는다.
                if (ReadRaw(Values[i]) != (ulong)number)
                {
                    return 0;
                }

                if (number > max)
                {
                    max = number;
                }
            }

            //== 정의 개수(별칭 포함)로 먼저 걸러 큰 값 하나 때문에 큰 배열을 만들지 않는다.
            if (max + 1 > Values.Length * 2L)
            {
                return 0;
            }

            //== 별칭(같은 값의 다른 이름)은 한 번만 센다.
            bool[] seen = new bool[max + 1];
            int distinctCount = 0;
            for (int i = 0; i < Values.Length; i++)
            {
                int index = (int)ReadRaw(Values[i]);
                if (!seen[index])
                {
                    seen[index] = true;
                    distinctCount++;
                }
            }

            //== 빈 번호가 너무 많으면 배열이 낭비이므로 사전 경로로 둔다.
            if (max + 1 > distinctCount * 2L)
            {
                return 0;
            }

            return (int)(max + 1);
        }

        #endregion

        #region Public API

        /// <summary>
        /// 값을 배열 인덱스로 바꿉니다. 배열 경로를 쓸 수 없거나 값이 범위 밖이면 false 입니다.
        /// 정의되지 않은 값이라도 범위 안이면 인덱스를 돌려줍니다.
        /// </summary>
        public static bool TryGetIndex(TEnum value, out int index)
        {
            //== 음수는 0 확장으로 아주 큰 값이 되므로 아래 범위 검사에서 함께 걸러진다.
            ulong raw = ReadRaw(value);
            if (raw < (ulong)DenseLength)
            {
                index = (int)raw;
                return true;
            }

            index = -1;
            return false;
        }

        /// <summary>배열 인덱스를 enum 값으로 되돌립니다. 0 이상 <see cref="DenseLength"/> 미만의 인덱스만 넘기세요.</summary>
        public static TEnum FromIndex(int index)
        {
            TEnum value = default;
            switch (_size)
            {
                case 1:
                    {
                        UnsafeUtility.As<TEnum, byte>(ref value) = (byte)index;
                        break;
                    }
                case 2:
                    {
                        UnsafeUtility.As<TEnum, ushort>(ref value) = (ushort)index;
                        break;
                    }
                case 4:
                    {
                        UnsafeUtility.As<TEnum, uint>(ref value) = (uint)index;
                        break;
                    }
                default:
                    {
                        UnsafeUtility.As<TEnum, ulong>(ref value) = (ulong)index;
                        break;
                    }
            }

            return value;
        }

        #endregion

        #region Private Helpers

        //== 기저 타입 크기만큼 읽어 0 확장한다. 박싱이 없다.
        private static ulong ReadRaw(TEnum value)
        {
            switch (_size)
            {
                case 1:
                    {
                        return UnsafeUtility.As<TEnum, byte>(ref value);
                    }
                case 2:
                    {
                        return UnsafeUtility.As<TEnum, ushort>(ref value);
                    }
                case 4:
                    {
                        return UnsafeUtility.As<TEnum, uint>(ref value);
                    }
                default:
                    {
                        return UnsafeUtility.As<TEnum, ulong>(ref value);
                    }
            }
        }

        #endregion
    }
}
