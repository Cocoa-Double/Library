using System;
using System.Runtime.InteropServices;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 굽기들이 함께 쓰는 픽셀 처리입니다. 픽셀 배열은 모두 왼쪽 아래 행부터 담긴 Unity 순서입니다.
    /// </summary>
    internal static class PixelOps
    {
        #region Public API

        /// <summary>알파가 threshold 보다 큰 픽셀을 감싸는 가장 작은 사각형. 그런 픽셀이 없으면 false.</summary>
        public static bool TryFindOpaqueBounds(Color32[] pixels, int width, int height, int threshold, out RectInt bounds)
        {
            int minX = width;
            int minY = height;
            int maxX = -1;
            int maxY = -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    if (pixels[row + x].a <= threshold)
                    {
                        continue;
                    }

                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX < 0)
            {
                bounds = default;
                return false;
            }

            bounds = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
            return true;
        }

        /// <summary>사각형 영역을 새 배열로 복사합니다. 영역은 원본 안이어야 합니다.</summary>
        public static Color32[] CopyRect(Color32[] source, int sourceWidth, RectInt rect)
        {
            Color32[] result = new Color32[rect.width * rect.height];
            for (int y = 0; y < rect.height; y++)
            {
                Array.Copy(source, (rect.y + y) * sourceWidth + rect.x, result, y * rect.width, rect.width);
            }

            return result;
        }

        /// <summary>완전히 투명한 픽셀의 색을 지웁니다. 압축과 필터링에서 테두리 색이 번지지 않고, 같은 그림 찾기가 흔들리지 않게 합니다.</summary>
        public static void ClearTransparentRgb(Color32[] pixels)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a == 0)
                {
                    pixels[i] = default;
                }
            }
        }

        /// <summary>그림을 (x, y) 에 그대로 복사합니다.</summary>
        public static void Blit(Color32[] destination, int destinationWidth, int x, int y, Color32[] source, int width, int height)
        {
            for (int row = 0; row < height; row++)
            {
                Array.Copy(source, row * width, destination, (y + row) * destinationWidth + x, width);
            }
        }

        /// <summary>그림을 칸(cellX, cellY)에 복사하고, 가장자리 픽셀을 extrude 만큼 바깥으로 늘립니다. 그림은 칸 안쪽 (extrude, extrude) 에서 시작합니다.</summary>
        public static void BlitExtruded(Color32[] destination, int destinationWidth, int cellX, int cellY, Color32[] source, int width, int height, int extrude)
        {
            for (int y = -extrude; y < height + extrude; y++)
            {
                int sourceRow = Mathf.Clamp(y, 0, height - 1) * width;
                int destRow = (cellY + extrude + y) * destinationWidth + cellX + extrude;
                for (int x = -extrude; x < width + extrude; x++)
                {
                    destination[destRow + x] = source[sourceRow + Mathf.Clamp(x, 0, width - 1)];
                }
            }
        }

        /// <summary>크기, 피벗, 픽셀의 FNV-1a 64 비트 해시. 같은 그림 찾기의 1 차 비교에 씁니다(값이 같으면 SamePixels 로 확인).</summary>
        public static ulong Hash(Color32[] pixels, int width, int height, Vector2 pivot)
        {
            ulong hash = HashUtil.Fnv1a64Offset;
            hash = HashUtil.Fnv1a64(hash, (uint)width);
            hash = HashUtil.Fnv1a64(hash, (uint)height);
            hash = HashUtil.Fnv1a64(hash, unchecked((uint)pivot.x.GetHashCode()));
            hash = HashUtil.Fnv1a64(hash, unchecked((uint)pivot.y.GetHashCode()));
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                hash = HashUtil.Fnv1a64(hash, (uint)c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24));
            }

            return hash;
        }

        /// <summary>두 픽셀 배열이 같은지.</summary>
        public static bool SamePixels(Color32[] a, Color32[] b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            return a.Length == b.Length && MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));
        }

        /// <summary>두 바이트 배열이 같은지.</summary>
        public static bool SameBytes(byte[] a, byte[] b)
        {
            return a.AsSpan().SequenceEqual(b);
        }

        /// <summary>두 사각형을 모두 감싸는 가장 작은 사각형.</summary>
        public static RectInt Union(RectInt a, RectInt b)
        {
            int xMin = Mathf.Min(a.xMin, b.xMin);
            int yMin = Mathf.Min(a.yMin, b.yMin);
            int xMax = Mathf.Max(a.xMax, b.xMax);
            int yMax = Mathf.Max(a.yMax, b.yMax);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        #endregion
    }
}
