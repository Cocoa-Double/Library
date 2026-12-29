using System.Collections.Generic;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 시트 원본 칸(폴더, 파일 목록, GIF·격자, 나눈 텍스처, JSON)과 그 기록. 첫 원본(SpriteSheetBakeSettings)과 추가 원본(SpriteSheetSource)이 함께 구현해,
    /// 에디터 도구가 원본 종류 판단·설명·확인을 한 번만 적게 합니다. 직렬화에는 영향이 없습니다.
    /// </summary>
    public interface ISpriteSheetSourceFields
    {
        /// <summary>프레임 이미지가 들어 있는 폴더.</summary>
        string SourceFolder { get; }

        /// <summary>하위 폴더의 이미지도 넣을지.</summary>
        bool IncludeSubfolders { get; }

        /// <summary>이미지 파일 목록.</summary>
        List<string> SourceFiles { get; }

        /// <summary>GIF·격자 시트 이미지 목록.</summary>
        List<SpriteSheetImageSource> Images { get; }

        /// <summary>Sprite Editor 에서 이미 나눈 텍스처 경로.</summary>
        string SlicedTexture { get; }

        /// <summary>Aseprite, TexturePacker JSON 경로.</summary>
        string ImportSource { get; }

        /// <summary>GIF·격자가 만든 애니메이션 이름 기록.</summary>
        List<string> GeneratedClips { get; }

        /// <summary>JSON 태그(또는 이름 묶음)가 만든 애니메이션 이름 기록.</summary>
        List<string> ImportedClips { get; }
    }
}
