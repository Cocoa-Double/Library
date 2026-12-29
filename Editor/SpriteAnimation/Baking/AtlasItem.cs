using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 텍스처에 배치할 그림 하나입니다. 시트 굽기와 타임라인 굽기가 같은 배치(AtlasPacker)와 그리기를 씁니다.
    /// </summary>
    /// <remarks>Pixels 는 왼쪽 아래 행부터 담긴 Width x Height 픽셀이고, Pivot 은 그림 왼쪽 아래에서 피벗까지의 픽셀(소수 포함)입니다.</remarks>
    internal class AtlasItem
    {
        #region Fields

        public string Name;
        public Color32[] Pixels;
        public int Width;
        public int Height;
        public Vector2 Pivot;
        public ulong Hash;

        //== 배치 결과. Cell 은 가장자리 늘리기와 간격을 포함한 칸입니다.
        public int Page;
        public RectInt Cell;
        public Sprite Sprite;

        #endregion

        #region Public API

        /// <summary>텍스처 안에서 그림이 놓인 영역(가장자리 늘리기를 뺀 칸 안쪽).</summary>
        public Rect GetSpriteRect(int extrude)
        {
            return new Rect(Cell.x + extrude, Cell.y + extrude, Width, Height);
        }

        /// <summary>스프라이트 피벗(0~1 비율).</summary>
        public Vector2 GetNormalizedPivot()
        {
            return new Vector2(Pivot.x / Width, Pivot.y / Height);
        }

        #endregion
    }
}
