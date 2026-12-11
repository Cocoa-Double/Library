using System;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>프레임 피벗을 정하는 방법.</summary>
    public enum SpritePivotMode
    {
        /// <summary>원본 이미지가 Sprite(Single) 로 임포트돼 있으면 그 피벗을, 아니면 가운데를 씁니다. JSON 가져오기에서는 JSON 의 피벗(또는 pivot 슬라이스)을 씁니다.</summary>
        [InspectorName("원본 Sprite 설정 따르기")]
        Source,

        /// <summary>원본 이미지의 가운데.</summary>
        [InspectorName("가운데")]
        Center,

        /// <summary>원본 이미지의 아래 가운데. 발이 바닥에 닿는 캐릭터에 맞습니다.</summary>
        [InspectorName("아래 가운데 (발 기준)")]
        BottomCenter,

        /// <summary>Custom Pivot 에 적은 비율.</summary>
        [InspectorName("직접 지정")]
        Custom
    }

    /// <summary>
    /// 시트를 구울 때의 설정입니다. 시트 에셋에 함께 저장되어 다시 구울 때 같은 설정을 씁니다. 실행 중에는 쓰이지 않습니다.
    /// </summary>
    [Serializable]
    public sealed class SpriteSheetBakeSettings
    {
        [Tooltip("프레임 이미지가 들어 있는 폴더(Assets/ 로 시작하는 경로).")]
        public string sourceFolder;

        [Tooltip("Aseprite 나 TexturePacker 에서 내보낸 JSON 경로. 있으면 폴더 대신 이 JSON 과 텍스처에서 가져옵니다.")]
        public string importSource;

        [Tooltip("하위 폴더의 이미지도 넣을지. 켜면 프레임 이름에 하위 폴더 경로가 붙습니다(예: run/run_01).")]
        public bool includeSubfolders;

        [Tooltip("텍스처 한 장의 최대 크기. 넘치면 여러 장으로 나눕니다.")]
        public int maxSize = 2048;

        [Tooltip("프레임 사이 여백(픽셀). 인접 프레임이 번져 보이는 것을 막습니다.")]
        public int padding = 2;

        [Tooltip("프레임 가장자리 픽셀을 바깥으로 늘려 채울 두께(픽셀). 확대·필터링 때 테두리에 틈이 보이는 것을 막습니다.")]
        public int extrude = 1;

        [Tooltip("투명한 가장자리를 잘라 내 텍스처를 아낍니다. 피벗은 원본 기준으로 유지됩니다.")]
        public bool trim = true;

        [Tooltip("이 알파 값(0~255) 이하인 픽셀은 투명으로 보고 잘라 냅니다.")]
        public int alphaThreshold;

        [Tooltip("픽셀까지 완전히 같은 프레임은 텍스처에 한 번만 넣습니다.")]
        public bool removeDuplicates = true;

        [Tooltip("텍스처 크기를 2 의 거듭제곱으로 맞춥니다. 일부 압축 형식에 필요합니다.")]
        public bool powerOfTwo;

        [Tooltip("1 유닛에 들어가는 픽셀 수.")]
        public float pixelsPerUnit = 100f;

        [Tooltip("픽셀 아트면 Point, 아니면 Bilinear.")]
        public FilterMode filterMode = FilterMode.Bilinear;

        [Tooltip("프레임 피벗을 정하는 방법.")]
        public SpritePivotMode pivotMode = SpritePivotMode.Source;

        [Tooltip("직접 지정 피벗. 원본 이미지 기준 비율이며 (0,0) 이 왼쪽 아래입니다.")]
        public Vector2 customPivot = new Vector2(0.5f, 0f);
    }
}
