using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 그림들을 MaxRects 로 여러 장의 텍스처에 배치하고, 장마다 픽셀을 그립니다. 시트 굽기와 타임라인 굽기가 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// 큰 것부터 놓습니다. 남은 것이 모두 들어가는 가장 작은 크기를 찾고, 최대 크기에도 다 안 들어가면 들어가는 만큼 한 장을 채운 뒤 다음 장으로 넘어갑니다.
    /// 같은 입력이면 항상 같은 배치가 나옵니다.
    /// </remarks>
    internal static class AtlasPacker
    {
        #region Constants

        private const int MinSize = 64;
        private const int MaxSize = 8192;

        #endregion

        #region Public API

        /// <summary>적은 최대 크기를 그보다 크지 않은 2 의 거듭제곱(64~8192)으로 맞춥니다(3000 → 2048).</summary>
        public static int ClampMaxSize(int requested)
        {
            return Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(MinSize, requested) + 1) / 2, MinSize, MaxSize);
        }

        /// <summary>칸(가장자리 늘리기와 간격 포함)이 최대 크기보다 큰 첫 그림의 안내 문구. 모두 들어가면 null.</summary>
        public static string FindOversize(IReadOnlyList<AtlasItem> items, int extrude, int padding, int maxSize)
        {
            for (int i = 0; i < items.Count; i++)
            {
                AtlasItem item = items[i];
                if (item.Width + extrude * 2 + padding > maxSize || item.Height + extrude * 2 + padding > maxSize)
                {
                    return $"'{item.Name}' ({item.Width}x{item.Height}) 가 최대 크기 {maxSize} 보다 큽니다. Max Size 를 늘리세요.";
                }
            }

            return null;
        }

        /// <summary>그림마다 Page 와 Cell 을 정하고 장마다의 크기를 돌려줍니다. 하나도 놓지 못하는 장이 생기면 SpriteBakeException 을 던집니다.</summary>
        public static List<Vector2Int> Pack(IReadOnlyList<AtlasItem> items, int extrude, int padding, int maxSize, bool powerOfTwo)
        {
            List<AtlasItem> remaining = new List<AtlasItem>(items);
            remaining.Sort((a, b) =>
            {
                int side = Mathf.Max(b.Width, b.Height).CompareTo(Mathf.Max(a.Width, a.Height));
                if (side != 0)
                {
                    return side;
                }

                int area = (b.Width * b.Height).CompareTo(a.Width * a.Height);
                return area != 0 ? area : NaturalStringComparer.Instance.Compare(a.Name, b.Name);
            });

            List<Vector2Int> candidates = new List<Vector2Int>();
            for (int w = 32; w <= maxSize; w *= 2)
            {
                for (int h = 32; h <= maxSize; h *= 2)
                {
                    if (h <= w * 2 && w <= h * 2)
                    {
                        candidates.Add(new Vector2Int(w, h));
                    }
                }
            }

            candidates.Sort((a, b) =>
            {
                int area = (a.x * a.y).CompareTo(b.x * b.y);
                return area != 0 ? area : b.x.CompareTo(a.x);
            });

            List<Vector2Int> pageSizes = new List<Vector2Int>();
            HashSet<AtlasItem> placedSet = new HashSet<AtlasItem>();
            while (remaining.Count > 0)
            {
                int page = pageSizes.Count;
                List<AtlasItem> placed = null;
                Vector2Int size = new Vector2Int(maxSize, maxSize);

                //== 남은 칸 넓이의 합보다 작거나 가장 큰 칸이 들어가지 않는 크기는 모두 넣을 수 없으므로 시도하지 않습니다(결과는 같음).
                long totalArea = 0;
                int largestWidth = 0;
                int largestHeight = 0;
                foreach (AtlasItem item in remaining)
                {
                    int cellWidth = item.Width + extrude * 2 + padding;
                    int cellHeight = item.Height + extrude * 2 + padding;
                    totalArea += (long)cellWidth * cellHeight;
                    largestWidth = Mathf.Max(largestWidth, cellWidth);
                    largestHeight = Mathf.Max(largestHeight, cellHeight);
                }

                foreach (Vector2Int candidate in candidates)
                {
                    if ((long)candidate.x * candidate.y < totalArea || candidate.x < largestWidth || candidate.y < largestHeight)
                    {
                        continue;
                    }

                    if (TryPack(remaining, candidate, extrude, padding, page, true, out placed))
                    {
                        size = candidate;
                        break;
                    }
                }

                if (placed == null)
                {
                    TryPack(remaining, size, extrude, padding, page, false, out placed);
                }

                //== 하나도 놓지 못하면 끝없이 돌므로 멈춥니다. 부른 쪽이 FindOversize 로 크기를 확인했으면 생기지 않아야 합니다.
                if (placed.Count == 0)
                {
                    throw new SpriteBakeException("텍스처에 그림을 배치하지 못했습니다. Max Size 를 늘리세요.");
                }

                placedSet.Clear();
                placedSet.UnionWith(placed);
                remaining.RemoveAll(placedSet.Contains);

                //== 2 의 거듭제곱이 아니어도 되면 실제로 쓴 영역만큼 4 의 배수로 줄여 블록 압축이 되게 합니다.
                if (!powerOfTwo)
                {
                    int usedWidth = 4;
                    int usedHeight = 4;
                    foreach (AtlasItem item in placed)
                    {
                        usedWidth = Mathf.Max(usedWidth, item.Cell.xMax);
                        usedHeight = Mathf.Max(usedHeight, item.Cell.yMax);
                    }

                    size = new Vector2Int(Mathf.Min(size.x, (usedWidth + 3) / 4 * 4), Mathf.Min(size.y, (usedHeight + 3) / 4 * 4));
                }

                pageSizes.Add(size);
            }

            return pageSizes;
        }

        /// <summary>한 장의 픽셀을 그립니다. 이 장에 놓인 그림을 칸에 복사하고 가장자리 픽셀을 extrude 만큼 바깥으로 늘립니다.</summary>
        public static Color32[] RenderPage(IReadOnlyList<AtlasItem> items, int page, Vector2Int size, int extrude)
        {
            Color32[] pixels = new Color32[size.x * size.y];
            for (int i = 0; i < items.Count; i++)
            {
                AtlasItem item = items[i];
                if (item.Page == page)
                {
                    PixelOps.BlitExtruded(pixels, size.x, item.Cell.x, item.Cell.y, item.Pixels, item.Width, item.Height, extrude);
                }
            }

            return pixels;
        }

        #endregion

        #region Private Helpers

        private static bool TryPack(List<AtlasItem> items, Vector2Int size, int extrude, int padding, int page, bool requireAll, out List<AtlasItem> placed)
        {
            MaxRectsPacker packer = new MaxRectsPacker(size.x, size.y);
            List<AtlasItem> result = new List<AtlasItem>(items.Count);
            foreach (AtlasItem item in items)
            {
                int cellWidth = item.Width + extrude * 2 + padding;
                int cellHeight = item.Height + extrude * 2 + padding;
                if (packer.TryInsert(cellWidth, cellHeight, out RectInt cell))
                {
                    item.Cell = cell;
                    item.Page = page;
                    result.Add(item);
                }
                else if (requireAll)
                {
                    placed = null;
                    return false;
                }
            }

            placed = result;
            return true;
        }

        #endregion
    }
}
