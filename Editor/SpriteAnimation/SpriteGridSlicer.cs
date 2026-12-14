using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 격자로 그린 시트 이미지 한 장을 칸마다 잘라 냅니다. 칸 번호는 화가가 보는 대로 왼쪽 위에서 오른쪽으로, 위 줄에서 아래 줄로 셉니다.
    /// Unity 텍스처 API 를 쓰지 않습니다(Color32 배열만 다룸).
    /// </summary>
    /// <remarks>
    /// 칸 크기를 주면 그 크기로, 0 이면 열·행 수로 나눠 칸 크기를 정합니다. 여백(offset)은 이미지 왼쪽 위에서 첫 칸까지, 간격(spacing)은 칸 사이 거리(픽셀)입니다.
    /// 이미지 밖으로 나가는 칸은 만들지 않습니다.
    /// </remarks>
    public static class SpriteGridSlicer
    {
        #region Nested Types

        /// <summary>잘라 낸 칸 하나.</summary>
        public sealed class Cell
        {
            /// <summary>왼쪽 위부터 센 칸 번호(빈 칸 포함).</summary>
            public int Index;

            /// <summary>열.</summary>
            public int Column;

            /// <summary>행(위 줄이 0).</summary>
            public int Row;

            /// <summary>칸 픽셀. Unity 순서(아래 줄부터)입니다.</summary>
            public Color32[] Pixels;

            public int Width;

            public int Height;
        }

        #endregion

        #region Public API

        /// <summary>칸 크기와 열·행 수를 정합니다. 칸이 하나도 나오지 않으면 false 와 사유를 돌려줍니다.</summary>
        public static bool TryGetLayout(int imageWidth, int imageHeight, SpriteSheetGridSettings grid, out int cellWidth, out int cellHeight, out int columns, out int rows, out string error)
        {
            int offsetX = Mathf.Max(0, grid.offsetX);
            int offsetY = Mathf.Max(0, grid.offsetY);
            int spacingX = Mathf.Max(0, grid.spacingX);
            int spacingY = Mathf.Max(0, grid.spacingY);
            int usableWidth = imageWidth - offsetX;
            int usableHeight = imageHeight - offsetY;

            cellWidth = grid.cellWidth;
            cellHeight = grid.cellHeight;
            columns = 0;
            rows = 0;
            error = null;

            if (cellWidth <= 0)
            {
                int wanted = Mathf.Max(1, grid.columns);
                cellWidth = (usableWidth - spacingX * (wanted - 1)) / wanted;
            }

            if (cellHeight <= 0)
            {
                int wanted = Mathf.Max(1, grid.rows);
                cellHeight = (usableHeight - spacingY * (wanted - 1)) / wanted;
            }

            if (cellWidth <= 0 || cellHeight <= 0)
            {
                error = $"칸 크기가 0 입니다. 이미지 {imageWidth}x{imageHeight} 에 맞게 칸 크기나 열·행 수를 고치세요.";
                return false;
            }

            //== 이미지 안에 다 들어가는 칸만 셉니다.
            columns = usableWidth >= cellWidth ? (usableWidth - cellWidth) / (cellWidth + spacingX) + 1 : 0;
            rows = usableHeight >= cellHeight ? (usableHeight - cellHeight) / (cellHeight + spacingY) + 1 : 0;
            if (grid.cellWidth > 0 && grid.columns > 0)
            {
                columns = Mathf.Min(columns, grid.columns);
            }

            if (grid.cellHeight > 0 && grid.rows > 0)
            {
                rows = Mathf.Min(rows, grid.rows);
            }

            if (columns <= 0 || rows <= 0)
            {
                error = $"칸 {cellWidth}x{cellHeight} 이 이미지 {imageWidth}x{imageHeight} 에 들어가지 않습니다.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 이미지(Unity 순서, 아래 줄부터)를 칸마다 자릅니다. skipEmpty 면 모든 픽셀의 알파가 0 인 칸을 뺍니다.
        /// 칸이 하나도 없으면 빈 목록과 사유를 돌려줍니다.
        /// </summary>
        public static List<Cell> Slice(Color32[] pixels, int imageWidth, int imageHeight, SpriteSheetGridSettings grid, out string error)
        {
            List<Cell> cells = new List<Cell>();
            if (pixels == null || pixels.Length < imageWidth * imageHeight)
            {
                error = "이미지 픽셀이 없습니다.";
                return cells;
            }

            if (!TryGetLayout(imageWidth, imageHeight, grid, out int cellWidth, out int cellHeight, out int columns, out int rows, out error))
            {
                return cells;
            }

            int offsetX = Mathf.Max(0, grid.offsetX);
            int offsetY = Mathf.Max(0, grid.offsetY);
            int spacingX = Mathf.Max(0, grid.spacingX);
            int spacingY = Mathf.Max(0, grid.spacingY);
            for (int row = 0; row < rows; row++)
            {
                //== 위에서 센 칸의 맨 위 줄. Unity 배열은 아래 줄부터라 칸의 맨 아래 줄 번호로 바꿉니다.
                int top = offsetY + row * (cellHeight + spacingY);
                int bottomInBuffer = imageHeight - top - cellHeight;
                for (int column = 0; column < columns; column++)
                {
                    int left = offsetX + column * (cellWidth + spacingX);
                    int index = row * columns + column;

                    //== 빈 칸을 건너뛸 때는 원본에서 알파를 먼저 보고, 빈 칸이면 칸 배열을 만들지 않습니다.
                    if (grid.skipEmptyCells && !HasOpaquePixel(pixels, imageWidth, left, bottomInBuffer, cellWidth, cellHeight))
                    {
                        continue;
                    }

                    Color32[] cellPixels = new Color32[cellWidth * cellHeight];
                    for (int y = 0; y < cellHeight; y++)
                    {
                        Array.Copy(pixels, (bottomInBuffer + y) * imageWidth + left, cellPixels, y * cellWidth, cellWidth);
                    }

                    cells.Add(new Cell { Index = index, Column = column, Row = row, Pixels = cellPixels, Width = cellWidth, Height = cellHeight });
                }
            }

            if (cells.Count == 0)
            {
                error = "모든 칸이 비어 있습니다.";
            }

            return cells;
        }

        #endregion

        #region Private Helpers

        //== 칸 영역(원본 버퍼 좌표, 아래 줄부터)에 알파가 0 보다 큰 픽셀이 있는지.
        private static bool HasOpaquePixel(Color32[] pixels, int imageWidth, int left, int bottom, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                int start = (bottom + y) * imageWidth + left;
                for (int i = start; i < start + width; i++)
                {
                    if (pixels[i].a > 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        #endregion
    }
}
