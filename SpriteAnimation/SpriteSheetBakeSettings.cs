using System;
using System.Collections.Generic;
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

    /// <summary>GIF, 격자 이미지로 만든 애니메이션의 반복 설정.</summary>
    public enum SpriteSheetClipLoop
    {
        /// <summary>GIF 는 파일의 반복 표시(Netscape 반복 확장)를, 격자 이미지는 반복을 따릅니다.</summary>
        [InspectorName("원본 따르기")]
        FromSource,

        /// <summary>반복합니다.</summary>
        [InspectorName("반복")]
        Loop,

        /// <summary>한 번만 재생합니다.</summary>
        [InspectorName("한 번")]
        Once
    }

    /// <summary>격자 시트 이미지를 칸으로 자르는 설정입니다. 칸 번호는 왼쪽 위에서부터 셉니다.</summary>
    [Serializable]
    public sealed class SpriteSheetGridSettings
    {
        [Tooltip("칸 너비(픽셀). 0 이면 열 수로 나눠 정합니다.")]
        public int cellWidth;

        [Tooltip("칸 높이(픽셀). 0 이면 행 수로 나눠 정합니다.")]
        public int cellHeight;

        [Tooltip("열 수. 칸 너비가 0 일 때 이 수로 나눕니다. 칸 너비를 정했으면 최대 열 수입니다(0 은 제한 없음).")]
        public int columns = 1;

        [Tooltip("행 수. 칸 높이가 0 일 때 이 수로 나눕니다. 칸 높이를 정했으면 최대 행 수입니다(0 은 제한 없음).")]
        public int rows = 1;

        [Tooltip("이미지 왼쪽에서 첫 칸까지의 여백(픽셀).")]
        public int offsetX;

        [Tooltip("이미지 위쪽에서 첫 칸까지의 여백(픽셀).")]
        public int offsetY;

        [Tooltip("칸 사이 가로 간격(픽셀).")]
        public int spacingX;

        [Tooltip("칸 사이 세로 간격(픽셀).")]
        public int spacingY;

        [Tooltip("완전히 투명한 칸은 프레임으로 만들지 않습니다.")]
        public bool skipEmptyCells = true;
    }

    /// <summary>GIF 또는 격자 시트 이미지 원본 하나. 파일 하나가 애니메이션 하나가 됩니다.</summary>
    [Serializable]
    public sealed class SpriteSheetImageSource
    {
        [Tooltip("GIF 나 격자 시트 이미지 경로(Assets/ 로 시작). .gif 면 프레임마다, 그 밖의 이미지는 격자 칸마다 프레임을 만듭니다.")]
        public string path;

        [Tooltip("만들 애니메이션 이름. 비우면 파일 이름. 프레임 이름은 \"이름_00\" 처럼 붙습니다.")]
        public string clipName;

        [Tooltip("애니메이션 반복.")]
        public SpriteSheetClipLoop loop;

        [Tooltip("격자 이미지로 만든 애니메이션의 FPS. GIF 는 프레임 지연에서 정합니다.")]
        public float fps = 12f;

        [Tooltip("격자 이미지를 칸으로 자르는 설정. GIF 에는 쓰지 않습니다.")]
        public SpriteSheetGridSettings grid = new SpriteSheetGridSettings();

        [Tooltip("마지막으로 구운 애니메이션 이름. 이름을 바꾸면 다음 굽기에서 그 애니메이션의 이름을 제자리에서 바꿉니다. 굽기 도구가 채웁니다.")]
        public string generatedClipName;

        /// <summary>GIF 인지(확장자로 판단). 아니면 격자 시트 이미지입니다.</summary>
        public bool IsGif
        {
            get { return !string.IsNullOrEmpty(path) && path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>
    /// 시트의 추가 원본 하나입니다. 시트 설정의 원본 칸(폴더, 파일 목록, GIF·격자, 나눈 텍스처, JSON)과 같은 칸을 가지며, 정해지는 종류도 같은 규칙(JSON, 나눈 텍스처, 파일 목록, 폴더, GIF·격자 순)입니다.
    /// </summary>
    /// <remarks>
    /// 피벗, PPU, 배치, 도트 같은 시트 공통 설정은 시트 설정의 것을 그대로 쓰고, 원본마다 다른 것(격자 크기, 나눈 텍스처, JSON)만 이 항목에 둡니다.
    /// 아래 기록 칸은 굽기 도구가 채우며 다시 굽기 필요 판단(요약 값)에는 들어가지 않습니다.
    /// </remarks>
    [Serializable]
    public sealed class SpriteSheetSource : ISpriteSheetSourceFields
    {
        [Tooltip("프레임 이미지가 들어 있는 폴더(Assets/ 로 시작하는 경로).")]
        public string sourceFolder;

        [Tooltip("하위 폴더의 이미지도 넣을지. 켜면 프레임 이름에 하위 폴더 경로가 붙습니다.")]
        public bool includeSubfolders;

        [Tooltip("이미지 파일 목록(Assets/ 로 시작하는 경로). 비어 있지 않으면 폴더 대신 이 파일들을 씁니다. 프레임 이름은 파일 이름입니다.")]
        public List<string> sourceFiles = new List<string>();

        [Tooltip("GIF·격자 시트 이미지 목록. 파일마다 애니메이션 하나를 만듭니다.")]
        public List<SpriteSheetImageSource> images = new List<SpriteSheetImageSource>();

        [Tooltip("Sprite Editor 에서 이미 나눈(Sprite Mode = Multiple) 텍스처 경로. 그 스프라이트를 그대로 프레임으로 씁니다.")]
        public string slicedTexture;

        [Tooltip("Aseprite 나 TexturePacker 에서 내보낸 JSON 경로. TexturePacker Multipack 이면 meta.related_multi_packs 의 JSON 도 함께 가져옵니다.")]
        public string importSource;

        [Tooltip("이 원본의 GIF·격자가 만든 애니메이션 이름 기록. 굽기 도구가 채웁니다.")]
        public List<string> generatedClips = new List<string>();

        [Tooltip("이 원본의 JSON 태그(또는 이름 묶음)가 만든 애니메이션 이름 기록. JSON 에서 사라진 이름만 다음 굽기에서 지웁니다. 굽기 도구가 채웁니다.")]
        public List<string> importedClips = new List<string>();

        [Tooltip("이 원본의 JSON 과 함께 가져온 TexturePacker Multipack JSON 경로. 굽기 도구가 채웁니다.")]
        public List<string> relatedJsons = new List<string>();

        /// <summary>원본 칸이 하나도 정해지지 않았는지.</summary>
        public bool IsEmpty
        {
            get
            {
                return string.IsNullOrEmpty(sourceFolder)
                    && string.IsNullOrEmpty(importSource)
                    && string.IsNullOrEmpty(slicedTexture)
                    && (sourceFiles == null || sourceFiles.Count == 0)
                    && (images == null || images.Count == 0);
            }
        }

        #region ISpriteSheetSourceFields

        string ISpriteSheetSourceFields.SourceFolder => sourceFolder;
        bool ISpriteSheetSourceFields.IncludeSubfolders => includeSubfolders;
        List<string> ISpriteSheetSourceFields.SourceFiles => sourceFiles;
        List<SpriteSheetImageSource> ISpriteSheetSourceFields.Images => images;
        string ISpriteSheetSourceFields.SlicedTexture => slicedTexture;
        string ISpriteSheetSourceFields.ImportSource => importSource;
        List<string> ISpriteSheetSourceFields.GeneratedClips => generatedClips;
        List<string> ISpriteSheetSourceFields.ImportedClips => importedClips;

        #endregion
    }

    /// <summary>
    /// 시트를 구울 때의 설정입니다. 시트 에셋에 함께 저장되어 다시 구울 때 같은 설정을 씁니다. 실행 중에는 쓰이지 않습니다.
    /// </summary>
    /// <remarks>
    /// 원본 칸(sourceFolder, sourceFiles, images, slicedTexture, importSource)은 첫 원본이고, extraSources 에 원본을 더 둘 수 있습니다.
    /// 추가 원본이 없으면 예전과 똑같이 굽고 요약 값도 글자까지 같습니다.
    /// </remarks>
    [Serializable]
    public sealed class SpriteSheetBakeSettings : ISpriteSheetSourceFields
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

        //== 아래는 나중에 더한 설정입니다. 기본값이면 예전 시트와 똑같이 굽고, 다시 굽기 필요 판단(요약 값)에도 기본값일 때는 들어가지 않습니다.

        [Tooltip("폴더 대신 쓸 이미지 파일 목록(Assets/ 로 시작하는 경로). 비어 있지 않으면 Source Folder 대신 이 파일들로 굽고, 프레임 이름은 파일 이름(확장자 제외)입니다.")]
        public List<string> sourceFiles = new List<string>();

        [Tooltip("GIF·격자 시트 이미지 목록. 파일마다 애니메이션 하나를 만들며, 폴더나 파일 목록의 프레임과 함께 한 시트에 들어갑니다.")]
        public List<SpriteSheetImageSource> images = new List<SpriteSheetImageSource>();

        [Tooltip("Sprite Editor 에서 이미 나눈(Sprite Mode = Multiple) 텍스처 경로. 있으면 굽지 않고 그 텍스처의 스프라이트를 그대로 프레임으로 씁니다.")]
        public string slicedTexture;

        [Tooltip("도트(픽셀 아트) 시트. 켜면 Point 필터로 두고, 새로 만드는 텍스처(와 이 칸을 켤 때 지금 텍스처)를 압축하지 않습니다.")]
        public bool pixelArt;

        [Tooltip("추가 원본 목록. 첫 원본(위의 원본 칸) 뒤에 이 순서로 프레임을 이어 붙여 한 시트에 합칩니다. 프레임·애니메이션 이름이 원본끼리 겹치면 굽지 않습니다.")]
        public List<SpriteSheetSource> extraSources = new List<SpriteSheetSource>();

        //== 아래는 굽기 도구가 채우는 기록입니다. 다시 굽기 필요 판단(요약 값)에는 들어가지 않습니다.

        [Tooltip("GIF·격자 원본으로 만든 애니메이션 이름 기록. 원본을 빼면 다음 굽기에서 이 목록의 애니메이션만 지웁니다. 굽기 도구가 채웁니다.")]
        public List<string> generatedClips = new List<string>();

        [Tooltip("JSON 가져오기가 태그(또는 이름 묶음)로 만든 애니메이션 이름 기록. JSON 에서 사라진 이름의 애니메이션만 다음 가져오기에서 지웁니다. 직접 만든 애니메이션과 타임라인 결과는 들어가지 않습니다. 가져오기 도구가 채웁니다.")]
        public List<string> importedClips = new List<string>();

        [Tooltip("importedClips 기록을 쓰기 시작했는지. 처음 성공한 가져오기에서 켜며(목록이 비어도), 꺼져 있고 전에 가져온 적이 있는 예전 시트만 한 번 빈 애니메이션을 정리합니다. 가져오기 도구가 채웁니다.")]
        public bool importedClipsTracked;

        [Tooltip("구운 텍스처 압축에 마지막으로 반영한 도트 값. 도트 값이 이와 다르면 다음 굽기에서 압축을 다시 맞춥니다. 굽기 도구가 채웁니다.")]
        public bool appliedPixelArt;

        [Tooltip("이미 나눈 원본 텍스처에 도트를 처음 적용하기 전의 임포트 설정을 남겼는지. 도트를 끄면 그 값으로 되돌립니다. 굽기 도구가 채웁니다.")]
        public bool savedSlicedImport;

        [Tooltip("도트를 적용하기 전 원본 텍스처의 필터(FilterMode 값). 굽기 도구가 채웁니다.")]
        public int savedFilterMode;

        [Tooltip("도트를 적용하기 전 원본 텍스처의 압축(TextureImporterCompression 값). 굽기 도구가 채웁니다.")]
        public int savedCompression;

        [Tooltip("도트를 적용하기 전 원본 텍스처의 밉맵 사용 여부. 굽기 도구가 채웁니다.")]
        public bool savedMipmaps;

        [Tooltip("첫 원본 JSON 과 함께 가져온 TexturePacker Multipack JSON 경로. 굽기 도구가 채웁니다.")]
        public List<string> relatedJsons = new List<string>();

        [Tooltip("마지막 굽기에서 원본마다 만든 프레임 수(첫 원본부터). 시트 설정 화면이 보여 줍니다. 굽기 도구가 채웁니다.")]
        public List<int> sourceFrameCounts = new List<int>();

        #region ISpriteSheetSourceFields

        string ISpriteSheetSourceFields.SourceFolder => sourceFolder;
        bool ISpriteSheetSourceFields.IncludeSubfolders => includeSubfolders;
        List<string> ISpriteSheetSourceFields.SourceFiles => sourceFiles;
        List<SpriteSheetImageSource> ISpriteSheetSourceFields.Images => images;
        string ISpriteSheetSourceFields.SlicedTexture => slicedTexture;
        string ISpriteSheetSourceFields.ImportSource => importSource;
        List<string> ISpriteSheetSourceFields.GeneratedClips => generatedClips;
        List<string> ISpriteSheetSourceFields.ImportedClips => importedClips;

        #endregion
    }
}
