using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Editor.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 굽기들이 함께 쓰는 배치(MaxRectsPacker, AtlasPacker)와 픽셀 처리(PixelOps)를 확인합니다. 에셋을 만들지 않습니다.
    /// 배치 결과가 바뀌면 구운 텍스처가 모두 다시 쓰이므로, 예전 방식(모든 짝 정리, 넓이로 거르지 않는 크기 시도)과 결과가 같은지 비교합니다.
    /// </summary>
    public sealed class SpriteAtlasPackingTests
    {
        #region Nested Types

        //== 예전 MaxRectsPacker(모든 짝을 보는 정리)를 그대로 옮긴 비교용 구현.
        private sealed class ReferencePacker
        {
            private readonly List<RectInt> _free = new List<RectInt>();
            private readonly List<RectInt> _newFree = new List<RectInt>();

            public ReferencePacker(int width, int height)
            {
                _free.Add(new RectInt(0, 0, width, height));
            }

            public bool TryInsert(int width, int height, out RectInt placed)
            {
                placed = default;
                int bestShort = int.MaxValue;
                int bestLong = int.MaxValue;
                bool found = false;
                for (int i = 0; i < _free.Count; i++)
                {
                    RectInt free = _free[i];
                    if (free.width < width || free.height < height)
                    {
                        continue;
                    }

                    int leftoverX = free.width - width;
                    int leftoverY = free.height - height;
                    int shortSide = Math.Min(leftoverX, leftoverY);
                    int longSide = Math.Max(leftoverX, leftoverY);
                    if (shortSide < bestShort || (shortSide == bestShort && longSide < bestLong))
                    {
                        placed = new RectInt(free.x, free.y, width, height);
                        bestShort = shortSide;
                        bestLong = longSide;
                        found = true;
                    }
                }

                if (!found)
                {
                    return false;
                }

                _newFree.Clear();
                for (int i = _free.Count - 1; i >= 0; i--)
                {
                    RectInt free = _free[i];
                    if (!(free.x < placed.xMax && free.xMax > placed.x && free.y < placed.yMax && free.yMax > placed.y))
                    {
                        continue;
                    }

                    _free.RemoveAt(i);
                    if (placed.x > free.x) _newFree.Add(new RectInt(free.x, free.y, placed.x - free.x, free.height));
                    if (placed.xMax < free.xMax) _newFree.Add(new RectInt(placed.xMax, free.y, free.xMax - placed.xMax, free.height));
                    if (placed.y > free.y) _newFree.Add(new RectInt(free.x, free.y, free.width, placed.y - free.y));
                    if (placed.yMax < free.yMax) _newFree.Add(new RectInt(free.x, placed.yMax, free.width, free.yMax - placed.yMax));
                }

                _free.AddRange(_newFree);
                for (int i = 0; i < _free.Count; i++)
                {
                    for (int j = i + 1; j < _free.Count; j++)
                    {
                        if (Contains(_free[j], _free[i]))
                        {
                            _free.RemoveAt(i);
                            i--;
                            break;
                        }

                        if (Contains(_free[i], _free[j]))
                        {
                            _free.RemoveAt(j);
                            j--;
                        }
                    }
                }

                return true;
            }

            private static bool Contains(RectInt outer, RectInt inner)
            {
                return inner.x >= outer.x && inner.y >= outer.y && inner.xMax <= outer.xMax && inner.yMax <= outer.yMax;
            }
        }

        #endregion

        #region Tests - MaxRectsPacker

        [Test]
        public void MaxRects_SameResultAsAllPairsPrune([Values(1, 2, 3, 4, 5, 6, 7, 8)] int seed)
        {
            System.Random random = new System.Random(seed);
            int size = seed % 2 == 0 ? 256 : 512;
            MaxRectsPacker packer = new MaxRectsPacker(size, size);
            ReferencePacker reference = new ReferencePacker(size, size);
            for (int i = 0; i < 300; i++)
            {
                //== 같은 크기가 자주 나오게 해 같은 빈 공간이 생기는 경우도 확인합니다.
                int width = random.Next(4) == 0 ? 16 : random.Next(1, 48);
                int height = random.Next(4) == 0 ? 16 : random.Next(1, 48);
                bool expected = reference.TryInsert(width, height, out RectInt expectedRect);
                bool actual = packer.TryInsert(width, height, out RectInt actualRect);
                Assert.AreEqual(expected, actual, $"{i} 번째 넣기 성공 여부");
                Assert.AreEqual(expectedRect, actualRect, $"{i} 번째 넣기 위치");
            }
        }

        #endregion

        #region Tests - AtlasPacker

        [Test]
        public void Pack_SameLayoutAsUnprunedCandidates([Values(11, 12, 13, 14)] int seed)
        {
            System.Random random = new System.Random(seed);
            List<AtlasItem> items = new List<AtlasItem>();
            for (int i = 0; i < 60; i++)
            {
                items.Add(new AtlasItem { Name = "f" + i, Width = random.Next(1, 90), Height = random.Next(1, 90) });
            }

            const int extrude = 1;
            const int padding = 2;
            const int maxSize = 256;
            List<Vector2Int> pages = AtlasPacker.Pack(items, extrude, padding, maxSize, seed % 2 == 0);
            List<RectInt> cells = items.ConvertAll(item => item.Cell);
            List<int> pageIndices = items.ConvertAll(item => item.Page);

            List<Vector2Int> expectedPages = PackWithoutPruning(items, extrude, padding, maxSize, seed % 2 == 0);
            CollectionAssert.AreEqual(expectedPages, pages);
            CollectionAssert.AreEqual(items.ConvertAll(item => item.Cell), cells);
            CollectionAssert.AreEqual(items.ConvertAll(item => item.Page), pageIndices);
            Assert.Greater(pages.Count, 1, "여러 장으로 나뉘는 경우를 확인해야 합니다.");
        }

        [Test]
        public void FindOversize_ReportsFirstTooLarge()
        {
            List<AtlasItem> items = new List<AtlasItem>
            {
                new AtlasItem { Name = "ok", Width = 60, Height = 60 },
                new AtlasItem { Name = "big", Width = 63, Height = 10 },
            };

            Assert.IsNull(AtlasPacker.FindOversize(items, 0, 1, 64));
            StringAssert.Contains("'big' (63x10)", AtlasPacker.FindOversize(items, 1, 0, 64));
        }

        [Test]
        public void RenderPage_ExtrudesEdges()
        {
            Color32 a = new Color32(10, 20, 30, 255);
            Color32 b = new Color32(40, 50, 60, 255);
            AtlasItem item = new AtlasItem { Width = 2, Height = 1, Pixels = new[] { a, b }, Page = 0, Cell = new RectInt(0, 0, 4, 3) };
            Color32[] page = AtlasPacker.RenderPage(new[] { item }, 0, new Vector2Int(4, 3), 1);
            Color32[] expected =
            {
                a, a, b, b,
                a, a, b, b,
                a, a, b, b,
            };

            CollectionAssert.AreEqual(expected, page);
        }

        #endregion

        #region Tests - PixelOps

        [Test]
        public void Hash_MatchesPreviousBakerHash()
        {
            Color32[] pixels = { new Color32(1, 2, 3, 4), new Color32(255, 128, 0, 200), new Color32(0, 0, 0, 0) };
            Vector2 pivot = new Vector2(-1.5f, 2.25f);
            Assert.AreEqual(PreviousHash(pixels, 3, 1, pivot), PixelOps.Hash(pixels, 3, 1, pivot));
        }

        [Test]
        public void OpaqueBounds_UsesThreshold()
        {
            Color32 clear = new Color32(9, 9, 9, 0);
            Color32 faint = new Color32(1, 1, 1, 10);
            Color32 solid = new Color32(2, 2, 2, 255);
            Color32[] pixels =
            {
                clear, faint, clear,
                clear, clear, solid,
            };

            Assert.IsTrue(PixelOps.TryFindOpaqueBounds(pixels, 3, 2, 0, out RectInt all));
            Assert.AreEqual(new RectInt(1, 0, 2, 2), all);
            Assert.IsTrue(PixelOps.TryFindOpaqueBounds(pixels, 3, 2, 10, out RectInt strong));
            Assert.AreEqual(new RectInt(2, 1, 1, 1), strong);
            Assert.IsFalse(PixelOps.TryFindOpaqueBounds(pixels, 3, 2, 255, out _));
        }

        [Test]
        public void CopyRect_ClearTransparent_SamePixels()
        {
            Color32 clear = new Color32(9, 9, 9, 0);
            Color32 solid = new Color32(2, 3, 4, 255);
            Color32[] pixels = { solid, clear, clear, solid };
            Color32[] copy = PixelOps.CopyRect(pixels, 2, new RectInt(1, 0, 1, 2));
            CollectionAssert.AreEqual(new[] { clear, solid }, copy);

            PixelOps.ClearTransparentRgb(copy);
            Assert.IsTrue(PixelOps.SamePixels(new[] { default(Color32), solid }, copy));
            Assert.IsFalse(PixelOps.SamePixels(new[] { clear, solid }, copy));
            Assert.IsFalse(PixelOps.SamePixels(new[] { solid }, copy));
            Assert.IsTrue(PixelOps.SameBytes(new byte[] { 1, 2 }, new byte[] { 1, 2 }));
            Assert.IsFalse(PixelOps.SameBytes(new byte[] { 1, 2 }, new byte[] { 1, 3 }));
        }

        [Test]
        public void Union_CoversBoth()
        {
            Assert.AreEqual(new RectInt(-2, 0, 7, 5), PixelOps.Union(new RectInt(-2, 1, 3, 1), new RectInt(0, 0, 5, 5)));
        }

        #endregion

        #region Private Helpers

        //== 예전 SpriteSheetBaker.Hash 와 같은 계산.
        private static ulong PreviousHash(Color32[] pixels, int width, int height, Vector2 pivot)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                void Mix(uint value)
                {
                    hash ^= value;
                    hash *= 1099511628211UL;
                }

                Mix((uint)width);
                Mix((uint)height);
                Mix((uint)pivot.x.GetHashCode());
                Mix((uint)pivot.y.GetHashCode());
                foreach (Color32 c in pixels)
                {
                    Mix((uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24)));
                }

                return hash;
            }
        }

        //== 예전 타임라인 굽기의 배치(넓이로 크기를 거르지 않고 예전 MaxRects 를 씀). 결과는 items 의 Page·Cell 에 씁니다.
        private static List<Vector2Int> PackWithoutPruning(List<AtlasItem> items, int extrude, int padding, int maxSize, bool powerOfTwo)
        {
            List<AtlasItem> remaining = new List<AtlasItem>(items);
            remaining.Sort((a, b) =>
            {
                int side = Math.Max(b.Width, b.Height).CompareTo(Math.Max(a.Width, a.Height));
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
            while (remaining.Count > 0)
            {
                int page = pageSizes.Count;
                List<AtlasItem> placed = null;
                Vector2Int size = new Vector2Int(maxSize, maxSize);
                foreach (Vector2Int candidate in candidates)
                {
                    if (TryPackReference(remaining, candidate, extrude, padding, page, true, out placed))
                    {
                        size = candidate;
                        break;
                    }
                }

                if (placed == null)
                {
                    TryPackReference(remaining, size, extrude, padding, page, false, out placed);
                }

                foreach (AtlasItem item in placed)
                {
                    remaining.Remove(item);
                }

                if (!powerOfTwo)
                {
                    int usedWidth = 4;
                    int usedHeight = 4;
                    foreach (AtlasItem item in placed)
                    {
                        usedWidth = Math.Max(usedWidth, item.Cell.xMax);
                        usedHeight = Math.Max(usedHeight, item.Cell.yMax);
                    }

                    size = new Vector2Int(Math.Min(size.x, (usedWidth + 3) / 4 * 4), Math.Min(size.y, (usedHeight + 3) / 4 * 4));
                }

                pageSizes.Add(size);
            }

            return pageSizes;
        }

        private static bool TryPackReference(List<AtlasItem> items, Vector2Int size, int extrude, int padding, int page, bool requireAll, out List<AtlasItem> placed)
        {
            ReferencePacker packer = new ReferencePacker(size.x, size.y);
            List<AtlasItem> result = new List<AtlasItem>();
            foreach (AtlasItem item in items)
            {
                if (packer.TryInsert(item.Width + extrude * 2 + padding, item.Height + extrude * 2 + padding, out RectInt cell))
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
