using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>시트가 프레임을 어디서 가져오는지. 굽기 설정의 칸으로 정해집니다. 폴더·파일 목록 시트에도 GIF·격자 이미지를 더할 수 있습니다.</summary>
    public enum SpriteSheetSourceKind
    {
        /// <summary>원본이 정해지지 않았습니다.</summary>
        None,

        /// <summary>폴더의 이미지들(sourceFolder). GIF·격자 이미지가 더해질 수 있습니다.</summary>
        Folder,

        /// <summary>고른 이미지 파일들(sourceFiles). GIF·격자 이미지가 더해질 수 있습니다.</summary>
        Files,

        /// <summary>GIF·격자 시트 이미지 목록만(images). 파일마다 애니메이션 하나.</summary>
        Images,

        /// <summary>Sprite Editor 에서 이미 나눈 텍스처(slicedTexture). 굽지 않고 그 스프라이트를 그대로 씁니다.</summary>
        Sliced,

        /// <summary>Aseprite, TexturePacker JSON(importSource).</summary>
        Json
    }

    /// <summary>
    /// 폴더의 프레임 이미지들을 스프라이트 시트로 굽습니다. 투명 가장자리 잘라 내기, 중복 제거, MaxRects 배치, 가장자리 늘리기, 여러 장 나누기를 합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 프레임 이름은 원본 파일 이름(하위 폴더를 넣으면 폴더 경로 포함)이고, 숫자 크기 순(run_2 다음 run_10)으로 정렬합니다.
    /// 애니메이션은 이 이름으로 프레임을 찾으므로 이미지를 추가하거나 빼고 다시 구워도 같은 이름의 프레임은 그대로 이어집니다. 기준점도 이름으로 옮겨 갑니다.
    /// </para>
    /// <para>
    /// 스프라이트는 시트 에셋의 하위 에셋으로 만듭니다. 다시 구울 때 같은 이름의 스프라이트는 새로 만들지 않고 내용만 바꿔, 스프라이트를 직접 참조하던 곳도 끊기지 않습니다.
    /// 텍스처는 시트 에셋 옆에 "시트이름_0.png" 처럼 저장합니다. 처음 만들 때만 압축 등 기본 임포트 설정을 정하고, 이후에는 사용자가 바꾼 플랫폼 설정을 유지합니다.
    /// </para>
    /// <para>
    /// PNG, JPG 는 파일에서 원본 픽셀을 직접 읽어 임포트 설정(압축, 최대 크기)의 영향을 받지 않습니다. 그 밖의 형식은 임포트된 텍스처를 읽으므로 최대 크기 설정에 줄어들 수 있습니다.
    /// </para>
    /// <para>
    /// 원본은 폴더(sourceFolder) 또는 고른 파일 목록(sourceFiles)에, GIF·격자 시트 이미지 목록(images)을 더한 것입니다. 모두 모아 한 번에 잘라 내기·중복 제거·배치합니다.
    /// GIF·격자 이미지는 메모리에서 프레임("애니메이션이름_00")을 만들고 파일마다 애니메이션 하나를 만들거나 고칩니다(같은 위치 칸의 이벤트는 남김).
    /// 애니메이션 이름을 바꾸면 다음 굽기에서 그 애니메이션과 프레임, 스프라이트의 이름을 제자리에서 바꿔 이벤트·기준점·목록 위치를 지킵니다.
    /// 애니메이션 이름이 원본끼리 겹치거나, 프레임 이름이 폴더 프레임과 겹치거나, 다른 곳에서 만든 애니메이션과 겹치면 굽지 않고 사유를 돌려줍니다.
    /// </para>
    /// <para>
    /// 구운 텍스처 임포터의 userData 에 "cocoalib.sheet:시트GUID" 를 남깁니다. 폴더·파일 목록·이미지 원본은 이 표시(와 타임라인 표시)가 있는 텍스처를 원본으로 쓰지 않으므로,
    /// 시트를 원본 폴더 안에 저장해도 다른 시트의 결과가 원본으로 섞이지 않습니다.
    /// 새 설정 칸이 모두 기본값이면 요약 값이 예전과 같아, 예전에 구운 폴더 시트가 다시 굽기 필요로 바뀌지 않습니다.
    /// </para>
    /// </remarks>
    public static partial class SpriteSheetBaker
    {
        #region Nested Types

        /// <summary>굽기 결과.</summary>
        public sealed class Report
        {
            /// <summary>성공했는지.</summary>
            public bool Success;

            /// <summary>실패 사유. 성공이면 null.</summary>
            public string Error;

            /// <summary>프레임 수.</summary>
            public int FrameCount;

            /// <summary>중복을 빼고 텍스처에 들어간 이미지 수.</summary>
            public int UniqueCount;

            /// <summary>텍스처 장 수.</summary>
            public int PageCount;

            /// <summary>이번에 새로 생긴 프레임 이름.</summary>
            public readonly List<string> Added = new List<string>();

            /// <summary>이번에 사라진 프레임 이름. 이 이름을 쓰던 애니메이션 칸은 비어 보입니다.</summary>
            public readonly List<string> Removed = new List<string>();

            /// <summary>경고.</summary>
            public readonly List<string> Warnings = new List<string>();
        }

        //== 읽어 잘라 낸 원본을 세션 동안 남겨 두는 항목(이름 없음). "GIF·이미지 추가" 처럼 원본 하나만 바뀐 굽기에서 나머지를 다시 풀지 않습니다.
        //== 픽셀 배열은 만든 뒤 바꾸지 않으므로(중복 제거·배치·복사는 읽기만 함) 여러 굽기가 함께 씁니다.
        private sealed class CachedRead
        {
            public readonly List<Source> Frames = new List<Source>();
            public readonly List<int> Durations = new List<int>();
            public readonly List<string> Warnings = new List<string>();
            public bool SourceLoop;
            public long PixelCount;
        }

        //== 굽기 설정 요약에 쓰는 예전 설정 칸. 필드 이름, 형식, 순서가 예전 SpriteSheetBakeSettings 와 같아야 JsonUtility 결과가 글자까지 같습니다.
        [Serializable]
        private sealed class LegacySettings
        {
            public string sourceFolder;
            public string importSource;
            public bool includeSubfolders;
            public int maxSize;
            public int padding;
            public int extrude;
            public bool trim;
            public int alphaThreshold;
            public bool removeDuplicates;
            public bool powerOfTwo;
            public float pixelsPerUnit;
            public FilterMode filterMode;
            public SpritePivotMode pivotMode;
            public Vector2 customPivot;
        }

        //== 나중에 더한 설정 칸. 하나라도 기본값이 아니면 요약에 덧붙입니다.
        [Serializable]
        private sealed class ExtendedSettings
        {
            public List<string> sourceFiles;
            public List<ExtendedImage> images;
            public bool pixelArt;
        }

        //== 요약용 이미지 원본. 굽기 도구가 채우는 generatedClipName 은 넣지 않습니다.
        [Serializable]
        private sealed class ExtendedImage
        {
            public string path;
            public string clipName;
            public SpriteSheetClipLoop loop;
            public float fps;
            public SpriteSheetGridSettings grid;
        }

        //== 이미지 원본 하나를 읽은 결과. 굽기 끝에 애니메이션을 만들거나 고치는 데 씁니다.
        private sealed class ImageResult
        {
            public SpriteSheetImageSource Source;
            public string ClipName;
            public readonly List<string> FrameNames = new List<string>();
            public readonly List<int> Durations = new List<int>();
            public bool Loop;
            public float FixedFps;
        }

        private sealed class Source
        {
            public string Path;
            public string Name;
            public Color32[] Pixels;
            public int Width;
            public int Height;
            public int TrimX;
            public int TrimY;
            public Vector2 PivotPixel;
        }

        private sealed class Unique
        {
            public string Name;
            public Color32[] Pixels;
            public int Width;
            public int Height;
            public Vector2 PivotInTrim;
            public ulong Hash;
            public readonly List<string> Names = new List<string>();
            public int Page;
            public RectInt Cell;
            public Sprite Sprite;
        }

        #endregion

        #region Constants

        /// <summary>시트가 구운 텍스처 임포터의 userData 에 붙는 표시 앞부분. 뒤에 시트 에셋 GUID 가 붙습니다.</summary>
        internal const string PageStampPrefix = "cocoalib.sheet:";

        private static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL", "Server" };

        private static readonly HashSet<string> DirectReadExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };

        //== 원본 캐시가 들고 있을 최대 픽셀 수(Color32 4 바이트, 약 64 MB). 넘으면 오래 쓰지 않은 것부터 버립니다.
        private const long SourceCacheMaxPixels = 16L * 1024 * 1024;

        //== 진행 표시줄은 자주 그리면 느리므로 이 간격(초)보다 자주 바꾸지 않습니다.
        private const double ProgressInterval = 0.1d;

        private static readonly Dictionary<string, CachedRead> SourceCache = new Dictionary<string, CachedRead>(StringComparer.Ordinal);
        private static readonly LinkedList<string> SourceCacheOrder = new LinkedList<string>();

        //== 경로마다 "구운 텍스처인지" 를 의존 해시와 함께 남깁니다. 해시가 같으면 임포터를 다시 열지 않습니다.
        private static readonly Dictionary<string, KeyValuePair<Hash128, bool>> GeneratedPageCache = new Dictionary<string, KeyValuePair<Hash128, bool>>(StringComparer.Ordinal);

        #endregion

        #region Fields

        private static long _sourceCachePixels;
        private static double _lastProgressTime;

        #endregion

        #region Public API

        /// <summary>시트가 프레임을 어디서 가져오는지.</summary>
        public static SpriteSheetSourceKind GetSourceKind(SpriteSheetAsset sheet)
        {
            return sheet != null ? GetSourceKind(sheet.BakeSettings) : SpriteSheetSourceKind.None;
        }

        /// <summary>설정이 프레임을 어디서 가져오는지. JSON, 파일 목록, 폴더, 이미지 목록 순서로 봅니다(파일 목록과 폴더에는 이미지 목록이 더해질 수 있음).</summary>
        public static SpriteSheetSourceKind GetSourceKind(SpriteSheetBakeSettings settings)
        {
            if (settings == null)
            {
                return SpriteSheetSourceKind.None;
            }

            if (!string.IsNullOrEmpty(settings.importSource))
            {
                return SpriteSheetSourceKind.Json;
            }

            if (!string.IsNullOrEmpty(settings.slicedTexture))
            {
                return SpriteSheetSourceKind.Sliced;
            }

            if (settings.sourceFiles != null && settings.sourceFiles.Count > 0)
            {
                return SpriteSheetSourceKind.Files;
            }

            if (!string.IsNullOrEmpty(settings.sourceFolder))
            {
                return SpriteSheetSourceKind.Folder;
            }

            return settings.images != null && settings.images.Count > 0 ? SpriteSheetSourceKind.Images : SpriteSheetSourceKind.None;
        }

        /// <summary>확장자가 .gif 인지.</summary>
        public static bool IsGifPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Sprite Editor 에서 이미 나눈 텍스처인지(Sprite Mode = Multiple 이고 스프라이트가 하나 이상). 시트·타임라인이 구운 텍스처는 아닙니다.</summary>
        public static bool IsSlicedTexture(string texturePath)
        {
            //== 텍스처가 아닌 경로(폴더, JSON, 시트 등)는 임포터를 열지 않고 거릅니다. 스프라이트는 하나만 찾으면 되므로 모아서 정렬하지 않습니다.
            return !string.IsNullOrEmpty(texturePath)
                && AssetDatabase.GetMainAssetTypeAtPath(texturePath) == typeof(Texture2D)
                && AssetImporter.GetAtPath(texturePath) is TextureImporter importer
                && importer.textureType == TextureImporterType.Sprite
                && importer.spriteImportMode == SpriteImportMode.Multiple
                && !IsGeneratedPage(texturePath)
                && HasSprite(texturePath);
        }

        private static bool HasSprite(string texturePath)
        {
            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(texturePath))
            {
                if (asset is Sprite)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>텍스처의 스프라이트 하위 에셋을 이름 순(Neko_2 다음 Neko_10)으로 돌려줍니다.</summary>
        public static List<Sprite> LoadSlicedSprites(string texturePath)
        {
            List<Sprite> sprites = new List<Sprite>();
            if (string.IsNullOrEmpty(texturePath))
            {
                return sprites;
            }

            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(texturePath))
            {
                if (asset is Sprite sprite)
                {
                    sprites.Add(sprite);
                }
            }

            sprites.Sort((a, b) => NaturalStringComparer.Instance.Compare(a.name, b.name));
            return sprites;
        }

        /// <summary>시트, 타임라인, 변형 에셋이 구운 텍스처인지(임포터 userData 표시로 확인). 이런 텍스처는 원본으로 쓰지 않습니다.</summary>
        public static bool IsGeneratedPage(string texturePath)
        {
            return AssetImporter.GetAtPath(texturePath) is TextureImporter importer
                && importer.userData != null
                && (importer.userData.StartsWith(PageStampPrefix, StringComparison.Ordinal)
                    || importer.userData.StartsWith(SpriteTimelineBaker.PageStampPrefix, StringComparison.Ordinal)
                    || importer.userData.StartsWith(SpriteSheetVariantBaker.PageStampPrefix, StringComparison.Ordinal));
        }

        //== IsGeneratedPage 와 같지만 의존 해시(임포트 설정 포함)가 그대로면 지난 결과를 씁니다. 폴더를 훑는 곳(다시 굽기 필요 계산)에서 씁니다.
        private static bool IsGeneratedPageCached(string texturePath)
        {
            Hash128 hash = AssetDatabase.GetAssetDependencyHash(texturePath);
            if (hash.isValid && GeneratedPageCache.TryGetValue(texturePath, out KeyValuePair<Hash128, bool> cached) && cached.Key == hash)
            {
                return cached.Value;
            }

            bool isGenerated = IsGeneratedPage(texturePath);
            if (hash.isValid)
            {
                GeneratedPageCache[texturePath] = new KeyValuePair<Hash128, bool>(hash, isGenerated);
            }

            return isGenerated;
        }

        /// <summary>
        /// 원본 경로를 굽는 순서로 돌려줍니다. 폴더면 폴더의 이미지(구운 텍스처 제외), 파일 목록이면 있는 파일, 그 뒤에 있는 GIF·격자 이미지입니다. JSON 이면 빈 목록입니다.
        /// </summary>
        public static List<string> FindSourceImages(SpriteSheetAsset sheet)
        {
            SpriteSheetSourceKind kind = GetSourceKind(sheet);
            List<string> result;
            switch (kind)
            {
                case SpriteSheetSourceKind.Folder:
                    result = FindFolderImages(sheet);
                    break;
                case SpriteSheetSourceKind.Files:
                    result = FindListedImages(sheet.BakeSettings, null);
                    break;
                case SpriteSheetSourceKind.Images:
                    result = new List<string>();
                    break;
                case SpriteSheetSourceKind.Sliced:
                {
                    //== 텍스처의 의존 해시는 .meta 의 나누기 설정까지 담으므로 나누기를 바꾸면 다시 읽기 필요로 보입니다.
                    List<string> sliced = new List<string>(1);
                    if (File.Exists(FileUtil.GetPhysicalPath(sheet.BakeSettings.slicedTexture)))
                    {
                        sliced.Add(sheet.BakeSettings.slicedTexture);
                    }

                    return sliced;
                }

                default:
                    return new List<string>();
            }

            foreach (SpriteSheetImageSource image in sheet.BakeSettings.images)
            {
                if (image != null && !string.IsNullOrEmpty(image.path) && File.Exists(FileUtil.GetPhysicalPath(image.path)))
                {
                    result.Add(image.path);
                }
            }

            return result;
        }

        /// <summary>
        /// 굽기 설정의 요약 글. 예전부터 있던 칸은 예전과 같은 글이 되고, 나중에 더한 칸은 기본값이 아닐 때만 덧붙입니다.
        /// 그래서 새 칸이 생겨도 예전에 구운 시트와 그 시트를 쓰는 타임라인이 다시 굽기 필요로 바뀌지 않습니다.
        /// </summary>
        public static string GetSettingsSignature(SpriteSheetBakeSettings settings)
        {
            LegacySettings legacy = new LegacySettings
            {
                sourceFolder = settings.sourceFolder,
                importSource = settings.importSource,
                includeSubfolders = settings.includeSubfolders,
                maxSize = settings.maxSize,
                padding = settings.padding,
                extrude = settings.extrude,
                trim = settings.trim,
                alphaThreshold = settings.alphaThreshold,
                removeDuplicates = settings.removeDuplicates,
                powerOfTwo = settings.powerOfTwo,
                pixelsPerUnit = settings.pixelsPerUnit,
                filterMode = settings.filterMode,
                pivotMode = settings.pivotMode,
                customPivot = settings.customPivot,
            };

            string json = JsonUtility.ToJson(legacy);
            bool hasFiles = settings.sourceFiles != null && settings.sourceFiles.Count > 0;
            bool hasImages = settings.images != null && settings.images.Count > 0;
            if (!hasFiles && !hasImages && !settings.pixelArt)
            {
                return AppendSourcesSignature(AppendSlicedSignature(json, settings), settings);
            }

            ExtendedSettings extended = new ExtendedSettings
            {
                sourceFiles = settings.sourceFiles,
                images = new List<ExtendedImage>(),
                pixelArt = settings.pixelArt,
            };

            if (hasImages)
            {
                foreach (SpriteSheetImageSource image in settings.images)
                {
                    extended.images.Add(image == null ? new ExtendedImage() : new ExtendedImage { path = image.path, clipName = image.clipName, loop = image.loop, fps = image.fps, grid = image.grid });
                }
            }

            json += "|ext:" + JsonUtility.ToJson(extended);
            return AppendSourcesSignature(AppendSlicedSignature(json, settings), settings);
        }

        //== 나눈 텍스처 경로는 비어 있지 않을 때만 따로 덧붙여, 예전 시트와 이전 버전의 ext 글이 그대로 남게 합니다.
        private static string AppendSlicedSignature(string json, SpriteSheetBakeSettings settings)
        {
            return string.IsNullOrEmpty(settings.slicedTexture) ? json : json + "|sliced:" + settings.slicedTexture;
        }

        /// <summary>GIF·격자 이미지로 만들 애니메이션 이름. 비어 있으면 파일 이름입니다.</summary>
        public static string GetClipName(SpriteSheetImageSource image)
        {
            string name = image?.clipName != null ? image.clipName.Trim() : string.Empty;
            return name.Length > 0 ? name : Path.GetFileNameWithoutExtension(image?.path ?? string.Empty);
        }

        /// <summary>
        /// GIF·격자 이미지 원본을 굽기 전에 확인합니다. 파일이 없거나, 구운 텍스처이거나, 애니메이션 이름이 원본끼리 겹치거나,
        /// 시트에 다른 곳에서 만든 같은 이름의 애니메이션이 있으면(sheet 가 있을 때) 사유를 돌려줍니다. 문제없으면 null.
        /// </summary>
        public static string ValidateImageSources(SpriteSheetBakeSettings settings, SpriteSheetAsset sheet)
        {
            if (settings.images == null)
            {
                return null;
            }

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            List<SpriteTimelineAsset> timelineOwners = null;
            foreach (SpriteSheetImageSource image in settings.images)
            {
                if (image == null || string.IsNullOrEmpty(image.path))
                {
                    return "경로가 빈 GIF·이미지 원본이 있습니다. 지우거나 다시 넣으세요.";
                }

                if (!File.Exists(FileUtil.GetPhysicalPath(image.path)))
                {
                    return $"GIF·이미지 원본 '{image.path}' 이 없습니다. 옮기거나 지웠다면 목록에서 빼고 다시 넣으세요.";
                }

                if (IsGeneratedPage(image.path))
                {
                    return $"'{image.path}' 는 시트나 타임라인이 구운 텍스처라 원본으로 쓸 수 없습니다.";
                }

                string clipName = GetClipName(image);
                if (!names.Add(clipName))
                {
                    return $"애니메이션 이름 '{clipName}' 이 두 원본에서 겹칩니다. 시트 설정에서 한쪽 이름을 바꾸세요.";
                }

                //== 이 원본이 전에 만든 이름(또는 이름을 바꾸기 전 이름)이 아니면서 같은 이름의 애니메이션이 있으면, 다른 곳에서 만든 것을 덮어쓰지 않도록 멈춥니다.
                bool isOurs = clipName == image.generatedClipName || (settings.generatedClips != null && settings.generatedClips.Contains(clipName));
                if (sheet != null && !isOurs && sheet.FindClip(clipName) != null)
                {
                    timelineOwners = timelineOwners ?? SpriteTimelineBaker.FindAssetsFor(sheet);
                    bool isTimelineClip = false;
                    foreach (SpriteTimelineAsset owner in timelineOwners)
                    {
                        isTimelineClip |= owner != null && owner.OwnsClip(clipName);
                    }

                    if (!isTimelineClip)
                    {
                        return $"시트에 이미 애니메이션 '{clipName}' 이 있습니다(다른 곳에서 만든 것). '{Path.GetFileName(image.path)}' 의 애니메이션 이름을 바꾸세요.";
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 도트 토글을 바꾼 직후(또는 토글이 마지막 반영 뒤 바뀐 채 구운 직후)에 부릅니다. 이 시트가 구운 텍스처의 기본 압축을 도트면 끄고, 아니면 일반 압축으로 돌립니다.
        /// 표시가 있는 텍스처와, 표시가 없지만 시트 목록에 있고 이름 규칙이 맞는 예전 텍스처를 고칩니다. 굽기마다 부르지 않으므로 그 뒤 사용자가 바꾼 압축은 유지됩니다.
        /// </summary>
        public static void ApplyPixelArtCompression(SpriteSheetAsset sheet, bool pixelArt)
        {
            //== JSON 원본 텍스처는 사용자 파일이라 바꾸지 않습니다. 추가 원본이 있으면 시트가 구운 텍스처가 함께 있을 수 있어 아래로 갑니다.
            bool hasSources = sheet != null && HasExtraSources(sheet.BakeSettings);
            if (sheet == null || (IsImported(sheet) && !hasSources))
            {
                return;
            }

            //== 이미 나눈 텍스처는 그 텍스처의 필터·압축·밉맵만 바꿉니다. 나누기(스프라이트)는 건드리지 않고, 표시도 남기지 않습니다.
            //== 처음 도트를 켤 때 원래 값을 남기고, 끄면 그 값으로 되돌립니다. 남긴 값이 없으면 끌 때 아무것도 바꾸지 않습니다.
            if (GetSourceKind(sheet) == SpriteSheetSourceKind.Sliced)
            {
                SpriteSheetBakeSettings settings = sheet.BakeSettings;
                if (AssetImporter.GetAtPath(settings.slicedTexture) is TextureImporter sliced)
                {
                    if (pixelArt)
                    {
                        if (!settings.savedSlicedImport)
                        {
                            settings.savedSlicedImport = true;
                            settings.savedFilterMode = (int)sliced.filterMode;
                            settings.savedCompression = (int)sliced.textureCompression;
                            settings.savedMipmaps = sliced.mipmapEnabled;
                        }

                        SetSlicedImport(sliced, FilterMode.Point, TextureImporterCompression.Uncompressed, false);
                    }
                    else
                    {
                        RestoreSlicedImport(settings);
                    }
                }

                settings.appliedPixelArt = pixelArt;
                EditorUtility.SetDirty(sheet);
                if (!hasSources)
                {
                    return;
                }
            }

            string sheetPath = AssetDatabase.GetAssetPath(sheet);
            string stamp = PageStampPrefix + AssetDatabase.AssetPathToGUID(sheetPath);
            string directory = Path.GetDirectoryName(sheetPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(sheetPath);
            TextureImporterCompression wanted = pixelArt ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed;
            foreach (Texture2D page in sheet.Pages)
            {
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (!string.IsNullOrEmpty(pagePath)
                    && IsOwnPage(sheet, pagePath, directory, baseName, stamp)
                    && AssetImporter.GetAtPath(pagePath) is TextureImporter importer
                    && importer.textureCompression != wanted)
                {
                    importer.textureCompression = wanted;
                    importer.SaveAndReimport();
                }
            }

            sheet.BakeSettings.appliedPixelArt = pixelArt;
            EditorUtility.SetDirty(sheet);
        }

        /// <summary>도트를 적용하기 전에 남긴 원본 텍스처 임포트 설정(필터, 압축, 밉맵)으로 되돌리고 기록을 지웁니다. 남긴 값이 없으면 아무것도 하지 않습니다.</summary>
        internal static void RestoreSlicedImport(SpriteSheetBakeSettings settings)
        {
            if (!settings.savedSlicedImport)
            {
                return;
            }

            if (AssetImporter.GetAtPath(settings.slicedTexture) is TextureImporter importer)
            {
                SetSlicedImport(importer, (FilterMode)settings.savedFilterMode, (TextureImporterCompression)settings.savedCompression, settings.savedMipmaps);
            }

            settings.savedSlicedImport = false;
        }

        //== 값이 다를 때만 바꾸고 다시 임포트합니다. 스프라이트 나누기 설정은 건드리지 않습니다.
        private static void SetSlicedImport(TextureImporter importer, FilterMode filter, TextureImporterCompression compression, bool mipmaps)
        {
            bool changed = false;
            if (importer.filterMode != filter)
            {
                importer.filterMode = filter;
                changed = true;
            }

            if (importer.textureCompression != compression)
            {
                importer.textureCompression = compression;
                changed = true;
            }

            if (importer.mipmapEnabled != mipmaps)
            {
                importer.mipmapEnabled = mipmaps;
                changed = true;
            }

            if (changed)
            {
                importer.SaveAndReimport();
            }
        }

        //== 폴더의 이미지. 예전 FindSourceImages 와 같습니다.
        private static List<string> FindFolderImages(SpriteSheetAsset sheet)
        {
            return FindFolderImages(sheet, sheet.BakeSettings);
        }

        //== settings 의 폴더 칸으로 찾습니다(추가 원본은 그 원본의 설정). 시트가 구운 텍스처는 뺍니다.
        private static List<string> FindFolderImages(SpriteSheetAsset sheet, SpriteSheetBakeSettings settings)
        {
            List<string> result = new List<string>();
            string folder = NormalizeFolder(settings.sourceFolder);
            if (folder == null || !AssetDatabase.IsValidFolder(folder))
            {
                return result;
            }

            HashSet<string> ownPages = new HashSet<string>(StringComparer.Ordinal);
            foreach (Texture2D page in sheet.Pages)
            {
                if (page != null)
                {
                    ownPages.Add(AssetDatabase.GetAssetPath(page));
                }
            }

            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                //== 다른 시트나 타임라인 에셋이 구운 텍스처도 원본이 아니므로 뺍니다(임포터 표시로 확인).
                if (!seen.Add(path) || ownPages.Contains(path) || !path.StartsWith(folder + "/", StringComparison.Ordinal) || IsGeneratedPageCached(path))
                {
                    continue;
                }

                string relative = path.Substring(folder.Length + 1);
                if (!settings.includeSubfolders && relative.IndexOf('/') >= 0)
                {
                    continue;
                }

                result.Add(path);
            }

            result.Sort((a, b) => NaturalStringComparer.Instance.Compare(GetFrameName(folder, a, settings.includeSubfolders), GetFrameName(folder, b, settings.includeSubfolders)));
            return result;
        }

        //== 파일 목록에서 실제로 있는 이미지를 프레임 이름(파일 이름) 순서로. 없는 파일은 report 가 있으면 경고로 남깁니다. 같은 경로는 한 번만 씁니다.
        private static List<string> FindListedImages(SpriteSheetBakeSettings settings, Report report)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string listed in settings.sourceFiles)
            {
                if (string.IsNullOrEmpty(listed))
                {
                    continue;
                }

                string path = listed.Replace('\\', '/');
                if (!seen.Add(path))
                {
                    continue;
                }

                if (!File.Exists(FileUtil.GetPhysicalPath(path)))
                {
                    report?.Warnings.Add($"'{path}' 이 없어 건너뜁니다.");
                    continue;
                }

                if (IsGeneratedPageCached(path))
                {
                    report?.Warnings.Add($"'{path}' 는 시트나 타임라인이 구운 텍스처라 건너뜁니다.");
                    continue;
                }

                result.Add(path);
            }

            result.Sort((a, b) => NaturalStringComparer.Instance.Compare(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b)));
            return result;
        }

        /// <summary>원본 파일, 원본 임포트 설정, 굽기 설정을 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet)
        {
            //== 여러 원본(추가 원본이나 Multipack)으로 구운 시트는 원본마다의 파일을 모두 요약합니다.
            if (UsesSourcesSignature(sheet.BakeSettings))
            {
                return ComputeSourcesSignature(sheet);
            }

            if (GetSourceKind(sheet) == SpriteSheetSourceKind.Json)
            {
                return SpriteSheetImporter.ComputeSignature(sheet);
            }

            return ComputeSignature(sheet, FindSourceImages(sheet));
        }

        /// <summary>폴더 대신 Aseprite, TexturePacker JSON 에서 가져온 시트인지.</summary>
        public static bool IsImported(SpriteSheetAsset sheet)
        {
            return sheet != null && !string.IsNullOrEmpty(sheet.BakeSettings.importSource);
        }

        /// <summary>이미 찾은 원본 목록으로 요약 값을 만듭니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet, List<string> sourcePaths)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(GetSettingsSignature(sheet.BakeSettings));
            foreach (string path in sourcePaths)
            {
                builder.Append('|').Append(path).Append(':').Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        /// <summary>원본이나 설정이 마지막 굽기 뒤에 바뀌었는지.</summary>
        public static bool IsStale(SpriteSheetAsset sheet)
        {
            return string.IsNullOrEmpty(sheet.BakedSignature) || sheet.BakedSignature != ComputeSignature(sheet);
        }

        /// <summary>시트를 굽습니다. 진행 표시줄을 띄우고, 결과를 돌려줍니다.</summary>
        public static Report Bake(SpriteSheetAsset sheet)
        {
            //== 변형 에셋의 결과 시트는 자기 원본이 없으므로 그 변형 에셋을 굽습니다.
            if (GetSourceKind(sheet) == SpriteSheetSourceKind.None && SpriteSheetVariantBaker.FindProducer(sheet) is SpriteSheetVariantAsset producer)
            {
                return SpriteSheetVariantBaker.Bake(producer);
            }

            //== 추가 원본이 있으면(또는 JSON 이 Multipack 이면) 원본들을 한 시트로 합쳐 굽습니다. 없으면 아래의 예전 경로를 그대로 씁니다.
            if (ShouldBakeAsSources(sheet))
            {
                return BakeSources(sheet);
            }

            //== JSON 에서 가져온 시트는 다시 가져옵니다.
            if (IsImported(sheet))
            {
                return SpriteSheetImporter.Import(sheet);
            }

            Report report = new Report();
            _lastProgressTime = 0d;
            try
            {
                //== 이미 나눈 텍스처는 굽지 않고 그 스프라이트로 프레임 목록만 다시 만듭니다.
                if (GetSourceKind(sheet) == SpriteSheetSourceKind.Sliced)
                {
                    SyncSliced(sheet, report);
                }
                else
                {
                    BakeCore(sheet, report);
                }
            }
            catch (Exception exception)
            {
                report.Success = false;
                report.Error = exception.Message;
                Debug.LogException(exception, sheet);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            //== 이 시트에 결과를 넣는 타임라인과, 이 시트를 원본으로 쓰는 변형 에셋(스킨 시트)을 차례로 다시 굽습니다. 실패해도 시트 굽기는 성공으로 둡니다.
            if (report.Success)
            {
                SpriteSheetRebakeChain.RebakeAfter(sheet, report, true);
            }

            return report;
        }

        #endregion

        #region Private Helpers - Bake

        private static void BakeCore(SpriteSheetAsset sheet, Report report)
        {
            string sheetPath = AssetDatabase.GetAssetPath(sheet);
            if (string.IsNullOrEmpty(sheetPath))
            {
                report.Error = "시트가 에셋으로 저장돼 있지 않습니다.";
                return;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            SpriteSheetSourceKind kind = GetSourceKind(settings);
            List<string> paths = new List<string>();
            List<Source> sources = new List<Source>();
            bool hasImages = settings.images != null && settings.images.Count > 0;

            //== 여러 원본·Multipack 으로 구웠던 시트면 페이지 목록의 JSON 텍스처를 먼저 빼, 아래 텍스처 쓰기가 덮어쓰거나 지우지 않게 합니다(파일은 그대로).
            RemoveUserTexturesFromPages(sheet);

            //== 1. 원본 읽기와 잘라 내기. 폴더 또는 파일 목록을 먼저 읽고, GIF·격자 이미지를 뒤에 더합니다.
            switch (kind)
            {
                case SpriteSheetSourceKind.Folder:
                {
                    string folder = NormalizeFolder(settings.sourceFolder);
                    if (folder == null || !AssetDatabase.IsValidFolder(folder))
                    {
                        report.Error = "원본 폴더가 없습니다. 원본 폴더를 지정하세요.";
                        return;
                    }

                    List<string> folderPaths = FindFolderImages(sheet);
                    if (folderPaths.Count == 0 && !hasImages)
                    {
                        report.Error = $"'{folder}' 에 이미지가 없습니다.";
                        return;
                    }

                    paths.AddRange(folderPaths);
                    sources.AddRange(ReadFileSources(folderPaths, path => GetFrameName(folder, path, settings.includeSubfolders), settings, report));
                    break;
                }

                case SpriteSheetSourceKind.Files:
                {
                    List<string> listed = FindListedImages(settings, report);
                    if (listed.Count == 0 && !hasImages)
                    {
                        report.Error = "목록의 이미지 파일이 하나도 없습니다. 옮기거나 지웠다면 시트를 새로 만드세요.";
                        return;
                    }

                    paths.AddRange(listed);
                    sources.AddRange(ReadFileSources(listed, path => Path.GetFileNameWithoutExtension(path), settings, report));
                    break;
                }

                case SpriteSheetSourceKind.Images:
                    break;

                case SpriteSheetSourceKind.Json:
                    report.Error = "JSON 에서 가져오는 시트는 SpriteSheetImporter 로 가져옵니다.";
                    return;

                default:
                    report.Error = "원본이 없습니다. 원본 폴더를 지정하거나 GIF·이미지를 추가하세요.";
                    return;
            }

            List<ImageResult> generated = new List<ImageResult>();
            if (hasImages)
            {
                string error = ValidateImageSources(settings, sheet);
                if (error != null)
                {
                    report.Error = error;
                    return;
                }

                Vector2 pivot = GetMemoryPivot(settings);
                for (int index = 0; index < settings.images.Count; index++)
                {
                    SpriteSheetImageSource image = settings.images[index];
                    ShowProgress($"GIF·이미지 읽는 중 {index + 1}/{settings.images.Count}", 0.3f + 0.2f * index / settings.images.Count);
                    ImageResult result;
                    List<Source> frames = image.IsGif ? ReadGif(image, pivot, settings, report, out result) : ReadGrid(image, pivot, settings, report, out result);
                    if (frames == null)
                    {
                        return;
                    }

                    paths.Add(image.path);
                    generated.Add(result);
                    sources.AddRange(frames);
                }

                //== GIF·격자 프레임 이름이 폴더·파일 프레임이나 다른 원본과 겹치면 서로 덮어쓰므로 멈춥니다.
                HashSet<string> frameNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (Source source in sources)
                {
                    if (!frameNames.Add(source.Name))
                    {
                        report.Error = $"프레임 이름 '{source.Name}' 이 겹칩니다. 폴더의 이미지 이름이나 GIF·이미지의 애니메이션 이름을 바꾸세요.";
                        return;
                    }
                }
            }

            //== 하나도 읽지 못했으면 기존 시트를 지우지 않고 멈춥니다.
            if (sources.Count == 0)
            {
                report.Error = "읽을 수 있는 이미지가 없습니다.";
                return;
            }

            //== 2. 중복 제거
            List<Unique> uniques = Deduplicate(sources, settings.removeDuplicates);

            //== 3. 배치
            int extrude = Mathf.Max(0, settings.extrude);
            int padding = Mathf.Max(0, settings.padding);
            //== 적은 값보다 크지 않은 2 의 거듭제곱으로 맞춥니다(3000 → 2048).
            int maxSize = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(64, settings.maxSize) + 1) / 2, 64, 8192);
            foreach (Unique unique in uniques)
            {
                if (unique.Width + extrude * 2 + padding > maxSize || unique.Height + extrude * 2 + padding > maxSize)
                {
                    report.Error = $"'{unique.Name}' ({unique.Width}x{unique.Height}) 가 최대 크기 {maxSize} 보다 큽니다. Max Size 를 늘리세요.";
                    return;
                }
            }

            ShowProgress("배치 중", 0.6f);
            List<Vector2Int> pageSizes = Pack(uniques, extrude, padding, maxSize, settings.powerOfTwo);

            //== 이 굽기 전에 GIF·격자로 만든 애니메이션 이름(기록 목록과 지금 원본들의 예전 이름). 원본이 빠진 애니메이션을 지우는 데 씁니다.
            HashSet<string> previousGenerated = new HashSet<string>(settings.generatedClips ?? new List<string>(), StringComparer.Ordinal);
            if (settings.images != null)
            {
                foreach (SpriteSheetImageSource image in settings.images)
                {
                    if (image != null && !string.IsNullOrEmpty(image.generatedClipName))
                    {
                        previousGenerated.Add(image.generatedClipName);
                    }
                }
            }

            //== 이름을 바꾼 GIF·격자 애니메이션은 스프라이트를 만들기 전에 이름을 바꿔 두어, 같은 스프라이트·기준점·이벤트·목록 위치를 이어 씁니다.
            foreach (ImageResult result in generated)
            {
                string previous = result.Source.generatedClipName;
                if (!string.IsNullOrEmpty(previous) && previous != result.ClipName)
                {
                    RenameGeneratedClip(sheet, sheetPath, previous, result.ClipName, report);
                }
            }

            //== 4. 텍스처 쓰기
            List<Texture2D> pages = WritePages(sheet, sheetPath, uniques, pageSizes, extrude, settings, report);

            //== 5. 스프라이트와 프레임 목록
            ShowProgress("스프라이트 만드는 중", 0.9f);
            UpdateSprites(sheet, sheetPath, uniques, pages, extrude, settings);
            UpdateFrames(sheet, uniques, report);
            HashSet<string> currentGenerated = new HashSet<string>(StringComparer.Ordinal);
            foreach (ImageResult result in generated)
            {
                UpdateGeneratedClip(sheet, result, report);
                result.Source.generatedClipName = result.ClipName;
                currentGenerated.Add(result.ClipName);
            }

            RemoveOrphanClips(sheet, previousGenerated, currentGenerated, report);
            settings.generatedClips = new List<string>(currentGenerated);
            CleanupSingleSourceRecords(sheet, report);

            sheet.Pages.Clear();
            sheet.Pages.AddRange(pages);

            //== 도트 토글이 마지막으로 압축에 반영한 값과 다르면(예전 시트, 인스펙터 밖에서 바꾼 값) 지금 텍스처의 압축을 한 번 맞춥니다.
            if (settings.appliedPixelArt != settings.pixelArt)
            {
                ApplyPixelArtCompression(sheet, settings.pixelArt);
            }

            //== 이미 찾은 원본 목록으로 요약해 폴더를 다시 훑지 않습니다.
            sheet.BakedSignature = ComputeSignature(sheet, paths);
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
            AssetDatabase.SaveAssets();

            report.Success = true;
            report.FrameCount = sources.Count;
            report.UniqueCount = uniques.Count;
            report.PageCount = pages.Count;
        }

        //== 파일마다 읽어 잘라 냅니다. 이름은 nameOf 로 정합니다.
        private static List<Source> ReadFileSources(List<string> paths, Func<string, string> nameOf, SpriteSheetBakeSettings settings, Report report)
        {
            List<Source> sources = new List<Source>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                ShowProgress($"이미지 읽는 중 {i + 1}/{paths.Count}", (float)i / paths.Count * 0.5f);
                Source source = ReadSource(paths[i], nameOf(paths[i]), settings, report);
                if (source != null)
                {
                    sources.Add(source);
                }
            }

            return sources;
        }

        //== 같은 원본(경로, 의존 해시, 파일 크기·시각, 자르기 설정, 피벗)을 이미 읽었으면 다시 풀지 않습니다. 그때 남긴 경고는 다시 남깁니다.
        private static Source ReadSource(string path, string name, SpriteSheetBakeSettings settings, Report report)
        {
            Vector2 pivot = GetPivot(path, settings);
            string key = GetSourceCacheKey("file", path, settings, pivot, null);
            if (key != null && TryGetCachedRead(key, out CachedRead cached))
            {
                report.Warnings.AddRange(cached.Warnings);
                return WithName(cached.Frames[0], name);
            }

            int warningStart = report.Warnings.Count;
            Color32[] pixels = ReadPixels(path, out int width, out int height, report);
            if (pixels == null)
            {
                return null;
            }

            Source source = MakeSource(path, null, pixels, width, height, pivot, settings);
            if (key != null)
            {
                CachedRead read = new CachedRead { PixelCount = source.Pixels.Length };
                read.Frames.Add(source);
                read.Warnings.AddRange(report.Warnings.GetRange(warningStart, report.Warnings.Count - warningStart));
                AddCachedRead(key, read);
            }

            return WithName(source, name);
        }

        //== 원본 캐시 키. 임포트되지 않았거나 파일이 없으면 null(캐시하지 않음).
        private static string GetSourceCacheKey(string kind, string path, SpriteSheetBakeSettings settings, Vector2 pivot, string extra)
        {
            Hash128 hash = AssetDatabase.GetAssetDependencyHash(path);
            FileInfo file = new FileInfo(FileUtil.GetPhysicalPath(path));
            if (!hash.isValid || !file.Exists)
            {
                return null;
            }

            System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
            return string.Concat(kind, "|", path, "|", hash.ToString(), "|", file.Length.ToString(invariant), ":", file.LastWriteTimeUtc.Ticks.ToString(invariant),
                "|", settings.trim ? "t" : "f", Mathf.Clamp(settings.alphaThreshold, 0, 254).ToString(invariant),
                "|", pivot.x.ToString("R", invariant), ",", pivot.y.ToString("R", invariant), "|", extra);
        }

        private static bool TryGetCachedRead(string key, out CachedRead read)
        {
            if (!SourceCache.TryGetValue(key, out read))
            {
                return false;
            }

            //== 최근에 쓴 것을 뒤로 옮겨 오래 쓰지 않은 것부터 버리게 합니다.
            SourceCacheOrder.Remove(key);
            SourceCacheOrder.AddLast(key);
            return true;
        }

        private static void AddCachedRead(string key, CachedRead read)
        {
            if (read.PixelCount > SourceCacheMaxPixels || SourceCache.ContainsKey(key))
            {
                return;
            }

            while (_sourceCachePixels + read.PixelCount > SourceCacheMaxPixels && SourceCacheOrder.First != null)
            {
                string oldest = SourceCacheOrder.First.Value;
                SourceCacheOrder.RemoveFirst();
                _sourceCachePixels -= SourceCache[oldest].PixelCount;
                SourceCache.Remove(oldest);
            }

            SourceCache.Add(key, read);
            SourceCacheOrder.AddLast(key);
            _sourceCachePixels += read.PixelCount;
        }

        //== 캐시의 원본에 이번 굽기의 프레임 이름을 붙인 새 항목. 픽셀 배열은 함께 씁니다.
        private static Source WithName(Source source, string name)
        {
            return new Source
            {
                Path = source.Path,
                Name = name,
                Pixels = source.Pixels,
                Width = source.Width,
                Height = source.Height,
                TrimX = source.TrimX,
                TrimY = source.TrimY,
                PivotPixel = source.PivotPixel,
            };
        }

        private static void ShowProgress(string info, float progress)
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastProgressTime < ProgressInterval)
            {
                return;
            }

            _lastProgressTime = now;
            EditorUtility.DisplayProgressBar("스프라이트 시트 굽기", info, progress);
        }

        //== 픽셀(Unity 순서)로 원본 하나를 만들고 투명 가장자리를 잘라 냅니다. pivot 은 원본 이미지 기준 비율입니다.
        private static Source MakeSource(string path, string name, Color32[] pixels, int width, int height, Vector2 pivot, SpriteSheetBakeSettings settings)
        {
            Source source = new Source
            {
                Path = path,
                Name = name,
                PivotPixel = Vector2.Scale(pivot, new Vector2(width, height)),
            };

            //== 알파가 기준보다 큰 픽셀을 감싸는 가장 작은 사각형으로 자릅니다. 완전히 투명하면 1x1 로 남깁니다.
            int minX = 0;
            int minY = 0;
            int maxX = width - 1;
            int maxY = height - 1;
            if (settings.trim)
            {
                int threshold = Mathf.Clamp(settings.alphaThreshold, 0, 254);
                minX = width;
                minY = height;
                maxX = -1;
                maxY = -1;
                for (int y = 0; y < height; y++)
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        if (pixels[row + x].a <= threshold)
                        {
                            continue;
                        }

                        minX = Mathf.Min(minX, x);
                        maxX = Mathf.Max(maxX, x);
                        minY = Mathf.Min(minY, y);
                        maxY = Mathf.Max(maxY, y);
                    }
                }

                if (maxX < 0)
                {
                    minX = Mathf.Clamp(Mathf.RoundToInt(source.PivotPixel.x), 0, width - 1);
                    minY = Mathf.Clamp(Mathf.RoundToInt(source.PivotPixel.y), 0, height - 1);
                    maxX = minX;
                    maxY = minY;
                }
            }

            int trimmedWidth = maxX - minX + 1;
            int trimmedHeight = maxY - minY + 1;
            Color32[] trimmed = new Color32[trimmedWidth * trimmedHeight];
            for (int y = 0; y < trimmedHeight; y++)
            {
                Array.Copy(pixels, (minY + y) * width + minX, trimmed, y * trimmedWidth, trimmedWidth);
            }

            //== 잘라 낸 뒤 남은 투명 픽셀의 색은 지워 압축과 필터링에서 테두리 색이 번지지 않게 합니다.
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i].a == 0)
                {
                    trimmed[i] = default;
                }
            }

            source.Pixels = trimmed;
            source.Width = trimmedWidth;
            source.Height = trimmedHeight;
            source.TrimX = minX;
            source.TrimY = minY;
            return source;
        }

        //== 타임라인 굽기도 같은 방법으로 원본 픽셀을 읽습니다.
        internal static Color32[] ReadPixels(string path, out int width, out int height, Report report)
        {
            width = 0;
            height = 0;

            //== PNG, JPG 는 파일에서 원본을 읽어 압축과 최대 크기 설정의 영향을 받지 않습니다.
            if (DirectReadExtensions.Contains(Path.GetExtension(path)))
            {
                Texture2D decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    if (decoded.LoadImage(File.ReadAllBytes(FileUtil.GetPhysicalPath(path))))
                    {
                        width = decoded.width;
                        height = decoded.height;
                        return decoded.GetPixels32();
                    }
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(decoded);
                }
            }

            //== 그 밖의 형식은 임포트된 텍스처를 그려서 읽습니다. 읽기 설정을 바꾸지 않아도 됩니다.
            Texture2D imported = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (imported == null)
            {
                report.Warnings.Add($"'{path}' 를 읽을 수 없어 건너뜁니다.");
                return null;
            }

            if (!DirectReadExtensions.Contains(Path.GetExtension(path)))
            {
                report.Warnings.Add($"'{path}' 는 임포트된 텍스처에서 읽었습니다. 임포트 최대 크기보다 크면 줄어든 채로 들어갑니다.");
            }

            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(imported.width, imported.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D copy = new Texture2D(imported.width, imported.height, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(imported, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, imported.width, imported.height), 0, 0);
                copy.Apply();
                width = copy.width;
                height = copy.height;
                return copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        //== 원본 이미지 기준 피벗 비율.
        private static Vector2 GetPivot(string path, SpriteSheetBakeSettings settings)
        {
            switch (settings.pivotMode)
            {
                case SpritePivotMode.Center:
                    return new Vector2(0.5f, 0.5f);
                case SpritePivotMode.BottomCenter:
                    return new Vector2(0.5f, 0f);
                case SpritePivotMode.Custom:
                    return settings.customPivot;
            }

            if (AssetImporter.GetAtPath(path) is TextureImporter importer
                && importer.textureType == TextureImporterType.Sprite
                && importer.spriteImportMode == SpriteImportMode.Single)
            {
                TextureImporterSettings importerSettings = new TextureImporterSettings();
                importer.ReadTextureSettings(importerSettings);
                SpriteAlignment alignment = (SpriteAlignment)importerSettings.spriteAlignment;
                return alignment == SpriteAlignment.Custom ? importerSettings.spritePivot : AlignmentToPivot(alignment);
            }

            return new Vector2(0.5f, 0.5f);
        }

        private static Vector2 AlignmentToPivot(SpriteAlignment alignment)
        {
            switch (alignment)
            {
                case SpriteAlignment.TopLeft: return new Vector2(0f, 1f);
                case SpriteAlignment.TopCenter: return new Vector2(0.5f, 1f);
                case SpriteAlignment.TopRight: return new Vector2(1f, 1f);
                case SpriteAlignment.LeftCenter: return new Vector2(0f, 0.5f);
                case SpriteAlignment.RightCenter: return new Vector2(1f, 0.5f);
                case SpriteAlignment.BottomLeft: return new Vector2(0f, 0f);
                case SpriteAlignment.BottomCenter: return new Vector2(0.5f, 0f);
                case SpriteAlignment.BottomRight: return new Vector2(1f, 0f);
                default: return new Vector2(0.5f, 0.5f);
            }
        }

        //== GIF 프레임과 격자 칸의 피벗. 원본 Sprite 설정이 없으므로 "원본 따르기" 는 가운데입니다.
        private static Vector2 GetMemoryPivot(SpriteSheetBakeSettings settings)
        {
            switch (settings.pivotMode)
            {
                case SpritePivotMode.BottomCenter:
                    return new Vector2(0.5f, 0f);
                case SpritePivotMode.Custom:
                    return settings.customPivot;
                default:
                    return new Vector2(0.5f, 0.5f);
            }
        }

        #endregion

        #region Private Helpers - Memory Sources

        //== GIF 를 풀어 프레임마다 "이름_00" 원본을 만듭니다. 프레임 하나를 풀 때마다 바로 Unity 순서로 바꾸고 잘라 내, 모든 프레임의 화면 크기 그림을 한꺼번에 들고 있지 않습니다.
        //== 실패하면 report.Error 를 채우고 null.
        private static List<Source> ReadGif(SpriteSheetImageSource image, Vector2 pivot, SpriteSheetBakeSettings settings, Report report, out ImageResult result)
        {
            result = new ImageResult { Source = image, ClipName = GetClipName(image) };
            string key = GetSourceCacheKey("gif", image.path, settings, pivot, null);
            if (key == null || !TryGetCachedRead(key, out CachedRead read))
            {
                CachedRead decoded = new CachedRead();
                try
                {
                    GifImage gif = GifDecoder.Decode(File.ReadAllBytes(FileUtil.GetPhysicalPath(image.path)), (screen, frame, rgba) =>
                    {
                        Source source = MakeSource(image.path, null, GifDecoder.ToColor32BottomUp(rgba, screen.Width, screen.Height), screen.Width, screen.Height, pivot, settings);
                        decoded.Frames.Add(source);
                        decoded.Durations.Add(frame.DelayMs);
                        decoded.PixelCount += source.Pixels.Length;
                    });
                    decoded.SourceLoop = gif.Loop;
                }
                catch (FormatException exception)
                {
                    report.Error = $"GIF '{image.path}' 를 읽을 수 없습니다: {exception.Message}";
                    return null;
                }

                read = decoded;
                if (key != null)
                {
                    AddCachedRead(key, read);
                }
            }

            result.Loop = ResolveLoop(image.loop, read.SourceLoop);
            return NameFrames(read, result);
        }

        //== 격자 이미지를 칸마다 잘라 "이름_00" 원본을 만듭니다(왼쪽 위부터, 빈 칸 건너뛰기 반영). 실패하면 report.Error 를 채우고 null.
        private static List<Source> ReadGrid(SpriteSheetImageSource image, Vector2 pivot, SpriteSheetBakeSettings settings, Report report, out ImageResult result)
        {
            result = new ImageResult { Source = image, ClipName = GetClipName(image), Loop = ResolveLoop(image.loop, true), FixedFps = image.fps > 0f ? image.fps : 12f };
            SpriteSheetGridSettings grid = image.grid ?? new SpriteSheetGridSettings();
            string key = GetSourceCacheKey("grid", image.path, settings, pivot, JsonUtility.ToJson(grid));
            if (key != null && TryGetCachedRead(key, out CachedRead cached))
            {
                report.Warnings.AddRange(cached.Warnings);
                return NameFrames(cached, result);
            }

            int warningStart = report.Warnings.Count;
            Color32[] pixels = ReadPixels(image.path, out int width, out int height, report);
            if (pixels == null)
            {
                report.Error = $"이미지 '{image.path}' 를 읽을 수 없습니다.";
                return null;
            }

            //== 임포트된 텍스처에서 읽었는데 최대 크기에 줄어들었으면 칸 좌표가 어긋나므로 멈춥니다(타임라인 굽기와 같은 규칙).
            if (TryGetSourceSize(image.path, out int sourceWidth, out int sourceHeight) && (sourceWidth != width || sourceHeight != height))
            {
                report.Error = $"격자 이미지 '{image.path}' 의 원본 크기({sourceWidth}x{sourceHeight})와 읽은 크기({width}x{height})가 다릅니다. 그 이미지의 임포트 Max Size 를 원본보다 크게 하세요.";
                return null;
            }

            List<SpriteGridSlicer.Cell> cells = SpriteGridSlicer.Slice(pixels, width, height, grid, out string error);
            if (cells.Count == 0)
            {
                report.Error = $"'{Path.GetFileName(image.path)}': {error ?? "격자에서 칸을 찾지 못했습니다."}";
                return null;
            }

            CachedRead read = new CachedRead();
            foreach (SpriteGridSlicer.Cell cell in cells)
            {
                Source source = MakeSource(image.path, null, cell.Pixels, cell.Width, cell.Height, pivot, settings);
                read.Frames.Add(source);
                read.Durations.Add(1);
                read.PixelCount += source.Pixels.Length;
            }

            read.Warnings.AddRange(report.Warnings.GetRange(warningStart, report.Warnings.Count - warningStart));
            if (key != null)
            {
                AddCachedRead(key, read);
            }

            return NameFrames(read, result);
        }

        //== 읽은 프레임에 "애니메이션이름_00" 이름을 붙이고 결과의 프레임 이름·칸 길이를 채웁니다.
        private static List<Source> NameFrames(CachedRead read, ImageResult result)
        {
            List<Source> sources = new List<Source>(read.Frames.Count);
            for (int i = 0; i < read.Frames.Count; i++)
            {
                string name = MakeIndexedName(result.ClipName, i, read.Frames.Count);
                sources.Add(WithName(read.Frames[i], name));
                result.FrameNames.Add(name);
                result.Durations.Add(read.Durations[i]);
            }

            return sources;
        }

        /// <summary>원본 이미지 크기(임포터가 아는 원래 크기). 임포터가 없으면 false.</summary>
        internal static bool TryGetSourceSize(string assetPath, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (!(AssetImporter.GetAtPath(assetPath) is TextureImporter importer))
            {
                return false;
            }

            importer.GetSourceTextureWidthAndHeight(out width, out height);
            return width > 0 && height > 0;
        }

        //== "이름_00". 100 장이 넘으면 자릿수를 늘려 이름 순서가 재생 순서와 같게 합니다.
        internal static string MakeIndexedName(string baseName, int index, int count)
        {
            int digits = Mathf.Max(2, (Mathf.Max(1, count) - 1).ToString().Length);
            return (string.IsNullOrEmpty(baseName) ? "frame" : baseName) + "_" + index.ToString().PadLeft(digits, '0');
        }

        private static bool ResolveLoop(SpriteSheetClipLoop mode, bool sourceLoop)
        {
            switch (mode)
            {
                case SpriteSheetClipLoop.Loop:
                    return true;
                case SpriteSheetClipLoop.Once:
                    return false;
                default:
                    return sourceLoop;
            }
        }

        //== "이전이름_숫자" 를 "새이름_숫자" 로. 해당하지 않으면 null.
        private static string RenameIndexed(string name, string oldPrefix, string newPrefix)
        {
            if (name == null || !name.StartsWith(oldPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            string rest = name.Substring(oldPrefix.Length);
            if (rest.Length == 0)
            {
                return null;
            }

            foreach (char c in rest)
            {
                if (c < '0' || c > '9')
                {
                    return null;
                }
            }

            return newPrefix + rest;
        }

        /// <summary>
        /// GIF·격자 애니메이션 이름을 제자리에서 바꿉니다. 바꾸는 범위는 예전 애니메이션의 칸이 가리키는 프레임("예전이름_00")뿐입니다.
        /// 그 프레임, 다른 애니메이션의 칸 중 그 프레임을 가리키는 것, 그 프레임의 스프라이트 하위 에셋 이름만 바꾸고, 이름 규칙만 맞는 다른 프레임은 건드리지 않습니다.
        /// 새 이름의 애니메이션이 이미 있으면(타임라인이 만든 것 등) 바꾸지 않고, 우리가 만든 예전 애니메이션을 지운 뒤 경고합니다(프레임은 굽기가 새 이름으로 만듦).
        /// </summary>
        private static void RenameGeneratedClip(SpriteSheetAsset sheet, string sheetPath, string oldName, string newName, Report report)
        {
            SpriteClip clip = sheet.FindClip(oldName);
            if (clip == null)
            {
                return;
            }

            if (sheet.FindClip(newName) != null)
            {
                if (!IsTimelineClip(sheet, oldName))
                {
                    sheet.Clips.Remove(clip);
                    sheet.MarkDirty();
                }

                report.Warnings.Add($"애니메이션 이름 '{oldName}' → '{newName}': 새 이름이 이미 있어 예전 애니메이션 '{oldName}' 을 지우고 '{newName}' 을 새로 만들었습니다. 예전 칸의 이벤트는 옮기지 못했습니다.");
                return;
            }

            //== 예전 애니메이션의 칸이 가리키는 프레임만 새 이름으로 짝지어 둡니다.
            string oldPrefix = oldName + "_";
            string newPrefix = newName + "_";
            Dictionary<string, string> renamedFrames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (SpriteClipFrame clipFrame in clip.frames)
            {
                string renamed = clipFrame != null ? RenameIndexed(clipFrame.frame, oldPrefix, newPrefix) : null;
                if (renamed != null && !renamedFrames.ContainsKey(clipFrame.frame))
                {
                    renamedFrames.Add(clipFrame.frame, renamed);
                }
            }

            clip.name = newName;
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && frame.name != null && renamedFrames.TryGetValue(frame.name, out string renamed))
                {
                    frame.name = renamed;
                }
            }

            foreach (SpriteClip other in sheet.Clips)
            {
                if (other?.frames == null)
                {
                    continue;
                }

                foreach (SpriteClipFrame clipFrame in other.frames)
                {
                    if (clipFrame != null && clipFrame.frame != null && renamedFrames.TryGetValue(clipFrame.frame, out string renamed))
                    {
                        clipFrame.frame = renamed;
                    }
                }
            }

            //== 스프라이트 하위 에셋 이름은 프레임 이름의 / 를 . 로 바꾼 것입니다. 같은 이름으로 바꿔 두면 굽기가 그 스프라이트를 다시 씁니다.
            Dictionary<string, string> renamedSprites = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in renamedFrames)
            {
                renamedSprites[pair.Key.Replace('/', '.')] = pair.Value.Replace('/', '.');
            }

            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath))
            {
                if (asset is Sprite sprite && renamedSprites.TryGetValue(sprite.name, out string renamed))
                {
                    sprite.name = renamed;
                    EditorUtility.SetDirty(sprite);
                }
            }

            sheet.MarkDirty();
            report.Warnings.Add($"애니메이션 '{oldName}' 의 이름을 '{newName}' 로 바꿨습니다. 이 이름을 자동 재생하는 씬 오브젝트, 타임라인 블록, 코드의 이름도 고치세요.");
        }

        //== 이 이름의 애니메이션을 타임라인 에셋이 만들었는지.
        private static bool IsTimelineClip(SpriteSheetAsset sheet, string clipName)
        {
            foreach (SpriteTimelineAsset owner in SpriteTimelineBaker.FindAssetsFor(sheet))
            {
                if (owner != null && owner.OwnsClip(clipName))
                {
                    return true;
                }
            }

            return false;
        }

        //== 원본을 빼서 더는 만들지 않는 GIF·격자 애니메이션을 지웁니다. 우리가 만든 기록에 있고 타임라인이 만들지 않은 것만 지웁니다.
        private static void RemoveOrphanClips(SpriteSheetAsset sheet, HashSet<string> previous, HashSet<string> current, Report report)
        {
            foreach (string clipName in previous)
            {
                if (current.Contains(clipName) || IsTimelineClip(sheet, clipName))
                {
                    continue;
                }

                SpriteClip clip = sheet.FindClip(clipName);
                if (clip != null)
                {
                    sheet.Clips.Remove(clip);
                    report.Warnings.Add($"원본이 빠져 애니메이션 '{clipName}' 을 지웠습니다. 이 이름을 쓰는 씬 오브젝트와 코드도 고치세요.");
                }
            }

            sheet.MarkDirty();
        }

        /// <summary>
        /// GIF·격자 이미지의 애니메이션을 만들거나 고칩니다. GIF 는 지연(ms)으로 FPS 와 칸 길이를 정하고(FixedFps 가 0), 격자는 FixedFps 와 칸 길이 1 을 씁니다.
        /// 같은 위치 칸의 이벤트는 남기고, 타임라인 에셋이 만든 같은 이름의 애니메이션이면 그 소유를 풀고 새로 만듭니다(JSON 태그와 같은 규칙).
        /// </summary>
        private static void UpdateGeneratedClip(SpriteSheetAsset sheet, ImageResult result, Report report)
        {
            string clipName = result.ClipName;
            List<string> frameNames = result.FrameNames;
            List<int> durations = result.Durations;
            if (string.IsNullOrEmpty(clipName) || frameNames.Count == 0)
            {
                return;
            }

            sheet.MarkDirty();
            float fixedFps = result.FixedFps;
            int baseMs = fixedFps > 0f ? -1 : SpriteSheetImporter.ChooseBaseMs(durations);
            SpriteClip clip = sheet.FindClip(clipName);
            bool fromTimeline = clip != null && SpriteTimelineBaker.ReleaseClipName(SpriteTimelineBaker.FindAssetsFor(sheet), clipName, report);
            if (clip == null)
            {
                clip = new SpriteClip { name = clipName, loop = result.Loop };
                sheet.Clips.Add(clip);
            }

            clip.fps = fixedFps > 0f ? fixedFps : (baseMs > 0 ? 1000f / baseMs : 0f);
            clip.loop = result.Loop;

            List<SpriteClipFrame> previous = !fromTimeline && clip.frames != null ? clip.frames : new List<SpriteClipFrame>();
            List<SpriteClipFrame> rebuilt = new List<SpriteClipFrame>(frameNames.Count);
            for (int i = 0; i < frameNames.Count; i++)
            {
                int ms = i < durations.Count ? durations[i] : -1;
                SpriteClipFrame clipFrame = new SpriteClipFrame
                {
                    frame = frameNames[i],
                    duration = fixedFps <= 0f && baseMs > 0 && ms > 0 ? (float)ms / baseMs : 1f,
                };

                if (i < previous.Count && previous[i]?.events != null)
                {
                    clipFrame.events = previous[i].events;
                }

                rebuilt.Add(clipFrame);
            }

            clip.frames = rebuilt;
            if (previous.Count > frameNames.Count)
            {
                report.Warnings.Add($"애니메이션 '{clipName}' 의 칸이 {previous.Count} 개에서 {frameNames.Count} 개로 줄어 뒤쪽 칸의 이벤트가 사라졌습니다.");
            }

            sheet.MarkDirty();
        }

        #endregion

        #region Private Helpers - Pack

        //== 크기, 피벗 위치, 픽셀이 모두 같은 이미지는 하나로 합칩니다. 해시가 같아도 실제 픽셀을 비교해 확인합니다.
        private static List<Unique> Deduplicate(List<Source> sources, bool removeDuplicates)
        {
            List<Unique> uniques = new List<Unique>(sources.Count);
            Dictionary<ulong, List<Unique>> byHash = new Dictionary<ulong, List<Unique>>();
            foreach (Source source in sources)
            {
                Vector2 pivotInTrim = source.PivotPixel - new Vector2(source.TrimX, source.TrimY);
                ulong hash = Hash(source.Pixels, source.Width, source.Height, pivotInTrim);
                Unique match = null;
                if (removeDuplicates && byHash.TryGetValue(hash, out List<Unique> candidates))
                {
                    foreach (Unique candidate in candidates)
                    {
                        if (candidate.Width == source.Width && candidate.Height == source.Height && candidate.PivotInTrim == pivotInTrim && SamePixels(candidate.Pixels, source.Pixels))
                        {
                            match = candidate;
                            break;
                        }
                    }
                }

                if (match == null)
                {
                    match = new Unique
                    {
                        Name = source.Name,
                        Pixels = source.Pixels,
                        Width = source.Width,
                        Height = source.Height,
                        PivotInTrim = pivotInTrim,
                        Hash = hash,
                    };
                    uniques.Add(match);
                    if (!byHash.TryGetValue(hash, out List<Unique> list))
                    {
                        list = new List<Unique>();
                        byHash.Add(hash, list);
                    }

                    list.Add(match);
                }

                match.Names.Add(source.Name);
            }

            return uniques;
        }

        private static ulong Hash(Color32[] pixels, int width, int height, Vector2 pivot)
        {
            //== FNV-1a 64 비트.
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
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                Mix((uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24)));
            }

            return hash;
        }

        private static bool SamePixels(Color32[] a, Color32[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a)
                {
                    return false;
                }
            }

            return true;
        }

        //== 큰 것부터 놓습니다. 남은 것이 모두 들어가는 가장 작은 크기를 찾고, 최대 크기에도 다 안 들어가면 들어가는 만큼 한 장을 채운 뒤 다음 장으로 넘어갑니다.
        private static List<Vector2Int> Pack(List<Unique> uniques, int extrude, int padding, int maxSize, bool powerOfTwo)
        {
            List<Unique> remaining = new List<Unique>(uniques);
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
            while (remaining.Count > 0)
            {
                int page = pageSizes.Count;
                List<Unique> placed = null;
                Vector2Int size = new Vector2Int(maxSize, maxSize);

                //== 남은 칸 넓이의 합보다 작거나 가장 큰 칸이 들어가지 않는 크기는 모두 넣을 수 없으므로 시도하지 않습니다(결과는 같음).
                long totalArea = 0;
                int largestWidth = 0;
                int largestHeight = 0;
                foreach (Unique unique in remaining)
                {
                    int cellWidth = unique.Width + extrude * 2 + padding;
                    int cellHeight = unique.Height + extrude * 2 + padding;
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

                foreach (Unique unique in placed)
                {
                    remaining.Remove(unique);
                }

                //== 2 의 거듭제곱이 아니어도 되면 실제로 쓴 영역만큼 4 의 배수로 줄여 블록 압축이 되게 합니다.
                if (!powerOfTwo)
                {
                    int usedWidth = 4;
                    int usedHeight = 4;
                    foreach (Unique unique in placed)
                    {
                        usedWidth = Mathf.Max(usedWidth, unique.Cell.xMax);
                        usedHeight = Mathf.Max(usedHeight, unique.Cell.yMax);
                    }

                    size = new Vector2Int(Mathf.Min(size.x, (usedWidth + 3) / 4 * 4), Mathf.Min(size.y, (usedHeight + 3) / 4 * 4));
                }

                pageSizes.Add(size);
            }

            return pageSizes;
        }

        private static bool TryPack(List<Unique> items, Vector2Int size, int extrude, int padding, int page, bool requireAll, out List<Unique> placed)
        {
            MaxRectsPacker packer = new MaxRectsPacker(size.x, size.y);
            List<Unique> result = new List<Unique>(items.Count);
            foreach (Unique unique in items)
            {
                int cellWidth = unique.Width + extrude * 2 + padding;
                int cellHeight = unique.Height + extrude * 2 + padding;
                if (packer.TryInsert(cellWidth, cellHeight, out RectInt cell))
                {
                    unique.Cell = cell;
                    unique.Page = page;
                    result.Add(unique);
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

        private static List<Texture2D> WritePages(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Vector2Int> pageSizes, int extrude, SpriteSheetBakeSettings settings, Report report)
        {
            string stamp = PageStampPrefix + AssetDatabase.AssetPathToGUID(sheetPath);
            string directory = Path.GetDirectoryName(sheetPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(sheetPath);
            List<string> pagePaths = new List<string>();

            for (int page = 0; page < pageSizes.Count; page++)
            {
                ShowProgress($"텍스처 쓰는 중 {page + 1}/{pageSizes.Count}", 0.7f + 0.2f * page / pageSizes.Count);
                Vector2Int size = pageSizes[page];
                Color32[] pixels = new Color32[size.x * size.y];
                foreach (Unique unique in uniques)
                {
                    if (unique.Page == page)
                    {
                        Blit(unique, pixels, size.x, extrude);
                    }
                }

                //== 예전에 구운 텍스처가 있으면 같은 파일에 덮어써 참조와 임포트 설정을 유지합니다.
                //== 이 시트의 표시가 있는 텍스처(또는 표시가 없지만 시트 목록에 있는 예전 텍스처)만 덮어씁니다. JSON 원본 텍스처 등 다른 파일은 건드리지 않습니다.
                Texture2D existing = page < sheet.Pages.Count ? sheet.Pages[page] : null;
                if (existing != null && !IsOwnPage(sheet, AssetDatabase.GetAssetPath(existing), directory, baseName, stamp))
                {
                    existing = null;
                }

                string pagePath = existing != null ? AssetDatabase.GetAssetPath(existing) : $"{directory}/{baseName}_{page}.png";

                //== 이름 규칙이 맞아도 이 시트의 표시가 없는 파일은 덮어쓰지 않고 다른 이름에 쓴 뒤 알립니다.
                if (existing == null && File.Exists(FileUtil.GetPhysicalPath(pagePath)))
                {
                    string taken = pagePath;
                    pagePath = AssetDatabase.GenerateUniqueAssetPath(pagePath);
                    report.Warnings.Add($"'{taken}' 은 이 시트가 구운 표시가 없는 파일이라 덮어쓰지 않고 '{pagePath}' 에 썼습니다.");
                }

                //== 내용이 같으면 쓰지도 다시 임포트하지도 않습니다(타임라인 굽기와 같은 방법).
                //== 압축은 새 텍스처에만 정합니다(도트면 압축 없음). 도트 토글을 바꿀 때는 ApplyPixelArtCompression 이 맞추고, 그 밖에는 사용자의 설정을 둡니다.
                TextureImporterCompression compression = settings.pixelArt ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed;
                bool isNew = WritePage(pagePath, pixels, size);
                ConfigureImporter(pagePath, size, settings, isNew, compression, stamp);

                pagePaths.Add(pagePath);
            }

            //== 장 수가 줄었으면 이 시트가 만든 남는 텍스처를 지웁니다. 이 시트의 표시가 있는(또는 예전 텍스처로 인정되는) 파일만 지웁니다.
            for (int page = pageSizes.Count; page < sheet.Pages.Count; page++)
            {
                Texture2D old = sheet.Pages[page];
                string oldPath = old != null ? AssetDatabase.GetAssetPath(old) : null;
                if (!string.IsNullOrEmpty(oldPath) && IsOwnPage(sheet, oldPath, directory, baseName, stamp) && !pagePaths.Contains(oldPath))
                {
                    AssetDatabase.DeleteAsset(oldPath);
                }
            }

            List<Texture2D> pages = new List<Texture2D>(pagePaths.Count);
            foreach (string pagePath in pagePaths)
            {
                pages.Add(AssetDatabase.LoadAssetAtPath<Texture2D>(pagePath));
            }

            return pages;
        }

        //== 이 시트가 구운 텍스처인지(시트 목록에서 온 경로만 부름). 표시(stamp)가 같으면 그렇고, 다른 표시가 있으면 아닙니다.
        //== 표시가 없을 때는 예전에 구운 텍스처일 수 있어 시트와 같은 폴더의 "시트이름_숫자" 일 때만 인정합니다(다음 굽기에서 표시를 남김).
        //== 다만 사용자 JSON 텍스처일 수 있는 것(IsUserTexture)은 이름이 맞아도 인정하지 않아, 덮어쓰거나 지우거나 압축을 바꾸지 않습니다.
        private static bool IsOwnPage(SpriteSheetAsset sheet, string path, string directory, string baseName, string stamp)
        {
            string userData = AssetImporter.GetAtPath(path) is TextureImporter importer ? importer.userData : null;
            if (!string.IsNullOrEmpty(userData))
            {
                return userData == stamp;
            }

            return Path.GetDirectoryName(path)?.Replace('\\', '/') == directory
                && Regex.IsMatch(Path.GetFileNameWithoutExtension(path), "^" + Regex.Escape(baseName) + @"_\d+$")
                && !IsUserTexture(sheet, path);
        }

        /// <summary>
        /// 표시 없는 텍스처가 사용자 파일(JSON 텍스처)일 수 있는지. 예전 이름 규칙("시트이름_숫자")으로 시트 페이지라고 인정하면 안 되는 경우입니다.
        /// 시트가 여러 원본·Multipack 으로 구운 적이 있거나(원본별 프레임 수·Multipack 기록, 추가 원본 항목), 같은 이름의 .json 이 옆에 있거나,
        /// 시트 설정의 어떤 JSON(첫 원본, 추가 원본, Multipack)과 같은 폴더에 있으면 그렇습니다.
        /// </summary>
        internal static bool IsUserTexture(SpriteSheetAsset sheet, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            if ((settings.sourceFrameCounts != null && settings.sourceFrameCounts.Count > 0)
                || (settings.relatedJsons != null && settings.relatedJsons.Count > 0)
                || (settings.extraSources != null && settings.extraSources.Count > 0))
            {
                return true;
            }

            if (File.Exists(FileUtil.GetPhysicalPath(Path.ChangeExtension(path, ".json"))))
            {
                return true;
            }

            string directory = Path.GetDirectoryName(path)?.Replace('\\', '/');
            return IsJsonFolder(settings.importSource, directory);
        }

        //== JSON 경로가 이 폴더에 있는지.
        private static bool IsJsonFolder(string jsonPath, string directory)
        {
            return !string.IsNullOrEmpty(jsonPath) && Path.GetDirectoryName(jsonPath)?.Replace('\\', '/') == directory;
        }

        /// <summary>
        /// 시트 페이지 목록에서 표시 없는 사용자 텍스처(IsUserTexture)를 뺍니다. 파일은 건드리지 않습니다.
        /// 텍스처를 굽는 한 원본 경로(폴더·파일·GIF·격자)에 들어갈 때 불러, 여러 원본·Multipack 으로 가져왔던 JSON 텍스처를 덮어쓰거나 지우지 않게 합니다.
        /// </summary>
        internal static void RemoveUserTexturesFromPages(SpriteSheetAsset sheet)
        {
            for (int i = sheet.Pages.Count - 1; i >= 0; i--)
            {
                Texture2D page = sheet.Pages[i];
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (string.IsNullOrEmpty(pagePath))
                {
                    continue;
                }

                string userData = AssetImporter.GetAtPath(pagePath) is TextureImporter importer ? importer.userData : null;
                if (string.IsNullOrEmpty(userData) && IsUserTexture(sheet, pagePath))
                {
                    sheet.Pages.RemoveAt(i);
                }
            }
        }

        //== 프레임을 칸에 복사하고, 가장자리 픽셀을 extrude 만큼 바깥으로 늘립니다.
        private static void Blit(Unique unique, Color32[] page, int pageWidth, int extrude)
        {
            int originX = unique.Cell.x;
            int originY = unique.Cell.y;
            int width = unique.Width;
            int height = unique.Height;
            for (int y = -extrude; y < height + extrude; y++)
            {
                int sourceY = Mathf.Clamp(y, 0, height - 1);
                int destRow = (originY + extrude + y) * pageWidth + originX + extrude;
                for (int x = -extrude; x < width + extrude; x++)
                {
                    page[destRow + x] = unique.Pixels[sourceY * width + Mathf.Clamp(x, 0, width - 1)];
                }
            }
        }

        //== 타임라인 굽기도 같은 설정을 씁니다. newCompression 은 처음 만들 때만 정하는 압축이고, userData 를 주면 임포터에 그 표시를 남깁니다(타임라인 텍스처 소유 확인).
        internal static void ConfigureImporter(string pagePath, Vector2Int size, SpriteSheetBakeSettings settings, bool isNew, TextureImporterCompression newCompression = TextureImporterCompression.Compressed, string userData = null)
        {
            if (AssetImporter.GetAtPath(pagePath) is TextureImporter importer && ApplyImporterSettings(importer, size, settings, isNew, newCompression, userData))
            {
                importer.SaveAndReimport();
            }
        }

        /// <summary>
        /// 텍스처를 PNG 로 쓰고 임포트합니다. 이미 있는 파일과 내용이 같으면 쓰지도 다시 임포트하지도 않습니다. 새 파일이었으면 true(부른 쪽이 ConfigureImporter 에 넘김).
        /// </summary>
        internal static bool WritePage(string pagePath, Color32[] pixels, Vector2Int size)
        {
            byte[] bytes = EncodePng(pixels, size);
            string physicalPath = FileUtil.GetPhysicalPath(pagePath);
            bool isNew = !File.Exists(physicalPath);
            //== 파일이 같아도 아직 임포트되지 않은 파일(에셋 데이터베이스가 모름)이면 임포트합니다.
            if (!isNew && SameBytes(File.ReadAllBytes(physicalPath), bytes) && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(pagePath)))
            {
                return false;
            }

            File.WriteAllBytes(physicalPath, bytes);
            AssetDatabase.ImportAsset(pagePath, ImportAssetOptions.ForceSynchronousImport);
            return isNew;
        }

        //== 왼쪽 아래 행부터 담긴 픽셀을 PNG 로 만듭니다. EncodeToPNG 는 CPU 쪽 픽셀을 읽으므로 Apply(GPU 로 올리기)는 하지 않습니다.
        internal static byte[] EncodePng(Color32[] pixels, Vector2Int size)
        {
            Texture2D texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        internal static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        //== 값이 다를 때만 쓰고, 바뀐 것이 있으면 true(부른 쪽이 다시 임포트).
        private static bool ApplyImporterSettings(TextureImporter importer, Vector2Int size, SpriteSheetBakeSettings settings, bool isNew, TextureImporterCompression newCompression, string userData)
        {
            bool changed = false;

            //== 처음 만들 때만 기본값을 정하고, 이후에는 프레임 좌표에 필요한 설정만 맞춥니다(압축 등 사용자가 바꾼 설정 유지).
            if (isNew)
            {
                importer.textureType = TextureImporterType.Default;
                importer.alphaIsTransparency = true;
                importer.sRGBTexture = true;
                importer.textureCompression = newCompression;
                changed = true;
            }

            if (importer.mipmapEnabled)
            {
                importer.mipmapEnabled = false;
                changed = true;
            }

            if (importer.wrapMode != TextureWrapMode.Clamp)
            {
                importer.wrapMode = TextureWrapMode.Clamp;
                changed = true;
            }

            if (importer.filterMode != settings.filterMode)
            {
                importer.filterMode = settings.filterMode;
                changed = true;
            }

            if (importer.npotScale != TextureImporterNPOTScale.None)
            {
                importer.npotScale = TextureImporterNPOTScale.None;
                changed = true;
            }

            if (importer.isReadable)
            {
                importer.isReadable = false;
                changed = true;
            }

            //== 최대 크기가 텍스처보다 작으면 줄어들어 프레임 좌표가 어긋나므로 기본값과 플랫폼별 설정 모두 충분히 키웁니다.
            int required = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y));
            if (importer.maxTextureSize < required)
            {
                importer.maxTextureSize = required;
                changed = true;
            }

            foreach (string platform in PlatformNames)
            {
                TextureImporterPlatformSettings platformSettings = importer.GetPlatformTextureSettings(platform);
                if (platformSettings.overridden && platformSettings.maxTextureSize < required)
                {
                    platformSettings.maxTextureSize = required;
                    importer.SetPlatformTextureSettings(platformSettings);
                    changed = true;
                }
            }

            if (userData != null && importer.userData != userData)
            {
                importer.userData = userData;
                changed = true;
            }

            return changed;
        }

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다.
        private static void UpdateSprites(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, SpriteSheetBakeSettings settings)
        {
            Dictionary<string, Sprite> existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<Sprite> all = new List<Sprite>();
            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath))
            {
                if (!(asset is Sprite sprite))
                {
                    continue;
                }

                all.Add(sprite);
                if (!existing.ContainsKey(sprite.name))
                {
                    existing.Add(sprite.name, sprite);
                }
            }

            HashSet<Sprite> used = new HashSet<Sprite>();
            float pixelsPerUnit = settings.pixelsPerUnit > 0f ? settings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                Texture2D texture = pages[unique.Page];
                Rect rect = new Rect(unique.Cell.x + extrude, unique.Cell.y + extrude, unique.Width, unique.Height);
                Vector2 pivot = new Vector2(unique.PivotInTrim.x / unique.Width, unique.PivotInTrim.y / unique.Height);
                Sprite created = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
                string spriteName = unique.Name.Replace('/', '.');
                created.name = spriteName;

                if (existing.TryGetValue(spriteName, out Sprite reuse) && !used.Contains(reuse))
                {
                    EditorUtility.CopySerialized(created, reuse);
                    reuse.name = spriteName;
                    EditorUtility.SetDirty(reuse);
                    UnityEngine.Object.DestroyImmediate(created);
                    unique.Sprite = reuse;
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(created, sheet);
                    unique.Sprite = created;
                }

                used.Add(unique.Sprite);
            }

            //== 이름이 겹쳐 사전에 없던 스프라이트까지 모두 보고, 이번에 쓰지 않은 것은 지웁니다.
            foreach (Sprite sprite in all)
            {
                if (!used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }
        }

        //== 프레임 목록을 이름 순으로 다시 만들고, 이름이 같은 예전 프레임의 기준점을 옮깁니다. 다른 에셋(타임라인)이 넣은 프레임은 뒤에 그대로 둡니다.
        private static void UpdateFrames(SpriteSheetAsset sheet, List<Unique> uniques, Report report)
        {
            List<SpriteFrame> external = TakeExternalFrames(sheet);
            Dictionary<string, SpriteFrame> previous = new Dictionary<string, SpriteFrame>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && !string.IsNullOrEmpty(frame.name) && !previous.ContainsKey(frame.name) && !external.Contains(frame))
                {
                    previous.Add(frame.name, frame);
                }
            }

            Dictionary<string, Sprite> spriteByName = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<string> names = new List<string>();
            foreach (Unique unique in uniques)
            {
                foreach (string name in unique.Names)
                {
                    if (spriteByName.ContainsKey(name))
                    {
                        report.Warnings.Add($"프레임 이름 '{name}' 이 겹칩니다. 확장자만 다른 파일이 있는지 확인하세요.");
                        continue;
                    }

                    spriteByName.Add(name, unique.Sprite);
                    names.Add(name);
                }
            }

            names.Sort(NaturalStringComparer.Instance);
            List<SpriteFrame> frames = new List<SpriteFrame>(names.Count);
            foreach (string name in names)
            {
                SpriteFrame frame = new SpriteFrame { name = name, sprite = spriteByName[name] };
                if (previous.TryGetValue(name, out SpriteFrame old))
                {
                    frame.sockets = old.sockets ?? new List<SpriteSocket>();
                    previous.Remove(name);
                }
                else
                {
                    report.Added.Add(name);
                }

                frames.Add(frame);
            }

            report.Removed.AddRange(previous.Keys);
            AppendExternalFrames(frames, external, report);
            sheet.Frames.Clear();
            sheet.Frames.AddRange(frames);
        }

        /// <summary>
        /// 스프라이트가 다른 에셋(타임라인 에셋)에 들어 있는 프레임. 시트를 다시 굽거나 가져와도 남깁니다.
        /// 시트 자신의 스프라이트와, 이미 나눈 텍스처를 쓰는 시트면 그 원본 텍스처의 스프라이트는 시트의 프레임으로 봅니다.
        /// </summary>
        internal static List<SpriteFrame> TakeExternalFrames(SpriteSheetAsset sheet)
        {
            List<SpriteFrame> external = new List<SpriteFrame>();
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && frame.sprite != null && !string.IsNullOrEmpty(frame.name) && !IsPrimarySprite(sheet, frame.sprite))
                {
                    external.Add(frame);
                }
            }

            return external;
        }

        /// <summary>
        /// 이 시트의 원본에서 나온 스프라이트인지. 시트 에셋의 하위 에셋이면 그렇고, 이미 나눈 텍스처를 쓰는 시트는 그 원본 텍스처의 스프라이트도 그렇습니다.
        /// 그 밖의 에셋(타임라인 에셋 등)에 든 스프라이트는 바깥 프레임입니다(폴더·JSON·이미지 시트는 예전과 같음).
        /// </summary>
        internal static bool IsPrimarySprite(SpriteSheetAsset sheet, Sprite sprite)
        {
            string spritePath = AssetDatabase.GetAssetPath(sprite);
            if (string.IsNullOrEmpty(spritePath) || spritePath == AssetDatabase.GetAssetPath(sheet))
            {
                return true;
            }

            if (GetSourceKind(sheet) == SpriteSheetSourceKind.Sliced && spritePath == sheet.BakeSettings.slicedTexture)
            {
                return true;
            }

            //== 추가 원본의 나눈 텍스처 스프라이트도 이 시트의 프레임입니다.
            List<SpriteSheetSource> extras = sheet.BakeSettings.extraSources;
            if (extras != null)
            {
                foreach (SpriteSheetSource extra in extras)
                {
                    if (extra != null && !string.IsNullOrEmpty(extra.slicedTexture) && extra.slicedTexture == spritePath)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 이미 나눈 텍스처의 스프라이트로 프레임 목록을 다시 만듭니다. 새 텍스처를 쓰지 않고 스프라이트 참조를 그대로 씁니다.
        /// 프레임 이름은 스프라이트 이름(이름 순), 피벗은 Sprite Editor 의 값입니다. 같은 이름 프레임의 기준점과 애니메이션은 남기고, 타임라인 프레임은 뒤에 남깁니다.
        /// 도트 값이 마지막으로 원본 텍스처 임포트 설정에 반영한 값과 다르면 그 설정을 한 번 맞춥니다(나누기는 건드리지 않음).
        /// </summary>
        private static void SyncSliced(SpriteSheetAsset sheet, Report report)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            string texturePath = settings.slicedTexture;
            if (string.IsNullOrEmpty(AssetDatabase.GetAssetPath(sheet)))
            {
                report.Error = "시트가 에셋으로 저장돼 있지 않습니다.";
                return;
            }

            if (!(AssetImporter.GetAtPath(texturePath) is TextureImporter importer) || importer.spriteImportMode != SpriteImportMode.Multiple)
            {
                report.Error = $"'{texturePath}' 이 없거나 Sprite Mode 가 Multiple 이 아닙니다. Sprite Editor 에서 나눈 텍스처를 지정하세요.";
                return;
            }

            if (IsGeneratedPage(texturePath))
            {
                report.Error = $"'{texturePath}' 는 시트나 타임라인이 구운 텍스처라 원본으로 쓸 수 없습니다.";
                return;
            }

            //== 도트 설정은 스프라이트를 읽기 전에 맞춥니다(다시 임포트되어도 스프라이트와 나누기는 그대로).
            if (settings.appliedPixelArt != settings.pixelArt)
            {
                ApplyPixelArtCompression(sheet, settings.pixelArt);
            }

            List<Sprite> sprites = LoadSlicedSprites(texturePath);
            if (sprites.Count == 0)
            {
                report.Error = $"'{texturePath}' 에 나눈 스프라이트가 없습니다. Sprite Editor 에서 나누고 Apply 를 누르세요.";
                return;
            }

            List<SpriteFrame> external = TakeExternalFrames(sheet);
            Dictionary<string, SpriteFrame> previous = new Dictionary<string, SpriteFrame>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && !string.IsNullOrEmpty(frame.name) && !previous.ContainsKey(frame.name) && !external.Contains(frame))
                {
                    previous.Add(frame.name, frame);
                }
            }

            List<SpriteFrame> frames = new List<SpriteFrame>(sprites.Count);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Sprite sprite in sprites)
            {
                if (!names.Add(sprite.name))
                {
                    report.Warnings.Add($"스프라이트 이름 '{sprite.name}' 이 겹쳐 뒤의 것을 건너뜁니다. Sprite Editor 에서 이름을 바꾸세요.");
                    continue;
                }

                SpriteFrame frame = new SpriteFrame { name = sprite.name, sprite = sprite };
                if (previous.TryGetValue(sprite.name, out SpriteFrame old))
                {
                    frame.sockets = old.sockets ?? new List<SpriteSocket>();
                    previous.Remove(sprite.name);
                }
                else
                {
                    report.Added.Add(sprite.name);
                }

                frames.Add(frame);
            }

            report.Removed.AddRange(previous.Keys);
            AppendExternalFrames(frames, external, report);
            sheet.Frames.Clear();
            sheet.Frames.AddRange(frames);

            //== 여러 원본으로 굽던 시트면 그때 구운 이 시트의 텍스처(표시 있는 것만)를 지웁니다. 프레임이 그 텍스처를 더는 쓰지 않습니다.
            DeleteOwnPages(sheet);
            CleanupSingleSourceRecords(sheet, report);
            sheet.BakedSignature = ComputeSignature(sheet, new List<string> { texturePath });
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
            AssetDatabase.SaveAssets();

            report.Success = true;
            report.FrameCount = names.Count;
            report.UniqueCount = names.Count;
            report.PageCount = 0;
        }

        /// <summary>다시 만든 프레임 뒤에 다른 에셋의 프레임을 붙입니다. 이름이 같으면 다시 만든 프레임을 남기고 알립니다.</summary>
        internal static void AppendExternalFrames(List<SpriteFrame> frames, List<SpriteFrame> external, Report report)
        {
            if (external.Count == 0)
            {
                return;
            }

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in frames)
            {
                names.Add(frame.name);
            }

            foreach (SpriteFrame frame in external)
            {
                if (!names.Add(frame.name))
                {
                    report.Warnings.Add($"프레임 '{frame.name}' 이 다른 에셋({AssetDatabase.GetAssetPath(frame.sprite)})이 넣은 프레임과 이름이 같아 새로 만든 프레임을 씁니다. 그 에셋을 다시 구우면 이름 충돌을 알려 줍니다.");
                    continue;
                }

                frames.Add(frame);
            }
        }

        #endregion

        #region Private Helpers - Paths

        private static string NormalizeFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return null;
            }

            return folder.Replace('\\', '/').TrimEnd('/');
        }

        private static string GetFrameName(string folder, string path, bool includeSubfolders)
        {
            if (!includeSubfolders)
            {
                return Path.GetFileNameWithoutExtension(path);
            }

            string relative = path.Substring(folder.Length + 1);
            string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/');
            string file = Path.GetFileNameWithoutExtension(relative);
            return string.IsNullOrEmpty(directory) ? file : directory + "/" + file;
        }

        #endregion
    }
}
