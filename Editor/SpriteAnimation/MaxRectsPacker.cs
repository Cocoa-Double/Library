using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 사각형들을 한 장의 텍스처에 빈틈 적게 배치하는 MaxRects 패커입니다(짧은 변 기준 최적 배치).
    /// </summary>
    /// <remarks>
    /// 남은 빈 공간을 서로 겹칠 수 있는 최대 사각형 목록으로 관리하고, 놓을 때마다 겹치는 빈 공간을 쪼갠 뒤 다른 공간에 포함된 것을 지웁니다.
    /// 같은 입력이면 항상 같은 결과를 냅니다.
    /// </remarks>
    internal sealed class MaxRectsPacker
    {
        #region Fields

        private readonly List<RectInt> _free = new List<RectInt>();
        private readonly List<RectInt> _newFree = new List<RectInt>();

        #endregion

        #region Properties

        public int Width { get; }

        public int Height { get; }

        #endregion

        #region Constructors

        public MaxRectsPacker(int width, int height)
        {
            Width = width;
            Height = height;
            _free.Add(new RectInt(0, 0, width, height));
        }

        #endregion

        #region Public API

        /// <summary>width x height 사각형을 놓을 자리를 찾아 차지합니다. 자리가 없으면 false.</summary>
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
                int shortSide = Mathf.Min(leftoverX, leftoverY);
                int longSide = Mathf.Max(leftoverX, leftoverY);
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

            Occupy(placed);
            return true;
        }

        #endregion

        #region Private Helpers

        private void Occupy(RectInt used)
        {
            _newFree.Clear();
            for (int i = _free.Count - 1; i >= 0; i--)
            {
                RectInt free = _free[i];
                if (!Overlaps(free, used))
                {
                    continue;
                }

                _free.RemoveAt(i);
                Split(free, used);
            }

            Prune();
            _free.AddRange(_newFree);
        }

        //== 겹친 빈 공간에서 놓인 사각형의 위, 아래, 왼쪽, 오른쪽에 남는 부분을 새 빈 공간으로 만듭니다.
        private void Split(RectInt free, RectInt used)
        {
            if (used.x > free.x)
            {
                _newFree.Add(new RectInt(free.x, free.y, used.x - free.x, free.height));
            }

            if (used.xMax < free.xMax)
            {
                _newFree.Add(new RectInt(used.xMax, free.y, free.xMax - used.xMax, free.height));
            }

            if (used.y > free.y)
            {
                _newFree.Add(new RectInt(free.x, free.y, free.width, used.y - free.y));
            }

            if (used.yMax < free.yMax)
            {
                _newFree.Add(new RectInt(free.x, used.yMax, free.width, free.yMax - used.yMax));
            }
        }

        //== 다른 빈 공간 안에 완전히 들어가는 빈 공간은 지웁니다. 같은 공간이 둘이면 뒤의 것을 남깁니다.
        //== 남은 빈 공간(_free)끼리는 지난 정리로 이미 서로 포함하지 않으므로, 새로 쪼갠 공간(_newFree)이 들어간 짝만 봅니다.
        //== 남는 공간과 순서는 모든 짝을 보던 예전 방식과 같아 배치 결과가 바뀌지 않습니다.
        private void Prune()
        {
            for (int k = _newFree.Count - 1; k >= 0; k--)
            {
                RectInt rect = _newFree[k];
                bool redundant = false;
                for (int m = 0; m < _newFree.Count && !redundant; m++)
                {
                    //== 다른 새 공간이 더 크게 감싸거나, 같은 공간이 뒤에 또 있으면 지웁니다.
                    redundant = m != k && Contains(_newFree[m], rect) && (m > k || !Contains(rect, _newFree[m]));
                }

                for (int i = 0; i < _free.Count && !redundant; i++)
                {
                    redundant = Contains(_free[i], rect) && !Contains(rect, _free[i]);
                }

                if (redundant)
                {
                    _newFree.RemoveAt(k);
                }
            }

            //== 새 공간에 들어가는(같은 것 포함) 남은 공간은 지웁니다. 새 공간이 목록 뒤에 붙으므로 같은 공간이면 앞의 것이 지워집니다.
            if (_newFree.Count > 0)
            {
                _free.RemoveAll(IsInsideNew);
            }
        }

        private bool IsInsideNew(RectInt rect)
        {
            for (int i = 0; i < _newFree.Count; i++)
            {
                if (Contains(_newFree[i], rect))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Overlaps(RectInt a, RectInt b)
        {
            return a.x < b.xMax && a.xMax > b.x && a.y < b.yMax && a.yMax > b.y;
        }

        private static bool Contains(RectInt outer, RectInt inner)
        {
            return inner.x >= outer.x && inner.y >= outer.y && inner.xMax <= outer.xMax && inner.yMax <= outer.yMax;
        }

        #endregion
    }
}
