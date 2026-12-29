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

            //== 오래 쓰지 않은 순서 목록(SourceCacheOrder)에서의 자리. 찾을 때마다 목록을 훑지 않고 바로 옮깁니다.
            public LinkedListNode<string> OrderNode;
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

        //== 텍스처에 들어갈 그림 하나. Pivot 은 잘라 낸 그림 기준이고, 크기·피벗·픽셀이 같은 프레임(Names)은 함께 씁니다.
        private sealed class Unique : AtlasItem
        {
            public readonly List<string> Names = new List<string>();
        }

        #endregion

        #region Constants

        private static readonly HashSet<string> DirectReadExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };

        //== 원본 캐시가 들고 있을 최대 픽셀 수(Color32 4 바이트, 약 64 MB). 넘으면 오래 쓰지 않은 것부터 버립니다.
        private const long SourceCacheMaxPixels = 16L * 1024 * 1024;

        private static readonly Dictionary<string, CachedRead> SourceCache = new Dictionary<string, CachedRead>(StringComparer.Ordinal);
        private static readonly LinkedList<string> SourceCacheOrder = new LinkedList<string>();

        //== 경로마다 "구운 텍스처인지" 를 의존 해시와 함께 남깁니다. 해시가 같으면 임포터를 다시 열지 않습니다.
        private static readonly Dictionary<string, KeyValuePair<Hash128, bool>> GeneratedPageCache = new Dictionary<string, KeyValuePair<Hash128, bool>>(StringComparer.Ordinal);

        private static readonly BakeProgress Progress = new BakeProgress("스프라이트 시트 굽기");

        #endregion

        #region Fields

        private static long _sourceCachePixels;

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
            return GetSourceKind((ISpriteSheetSourceFields)settings);
        }

        /// <summary>원본 칸(첫 원본 또는 추가 원본)의 종류. JSON, 나눈 텍스처, 파일 목록, 폴더, GIF·격자 순서로 봅니다.</summary>
        public static SpriteSheetSourceKind GetSourceKind(ISpriteSheetSourceFields source)
        {
            if (source == null)
            {
                return SpriteSheetSourceKind.None;
            }

            if (!string.IsNullOrEmpty(source.ImportSource))
            {
                return SpriteSheetSourceKind.Json;
            }

            if (!string.IsNullOrEmpty(source.SlicedTexture))
            {
                return SpriteSheetSourceKind.Sliced;
            }

            if (source.SourceFiles != null && source.SourceFiles.Count > 0)
            {
                return SpriteSheetSourceKind.Files;
            }

            if (!string.IsNullOrEmpty(source.SourceFolder))
            {
                return SpriteSheetSourceKind.Folder;
            }

            return source.Images != null && source.Images.Count > 0 ? SpriteSheetSourceKind.Images : SpriteSheetSourceKind.None;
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
            return GeneratedPages.IsGenerated(texturePath);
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
                    if (!SpriteTimelineBaker.IsTimelineOutputClip(timelineOwners, clipName))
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
            string stamp = GeneratedPages.GetSheetStamp(sheet);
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
            TextureImporterEdit.Set(ref changed, importer.filterMode, filter, value => importer.filterMode = value);
            TextureImporterEdit.Set(ref changed, importer.textureCompression, compression, value => importer.textureCompression = value);
            TextureImporterEdit.Set(ref changed, importer.mipmapEnabled, mipmaps, value => importer.mipmapEnabled = value);
            TextureImporterEdit.SaveIfChanged(importer, changed);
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

            Progress.Reset();

            //== 이미 나눈 텍스처는 굽지 않고 그 스프라이트로 프레임 목록만 다시 만듭니다.
            //== 성공하면 이 시트에 결과를 넣는 타임라인과, 이 시트를 원본으로 쓰는 변형 에셋(스킨 시트)을 차례로 다시 굽습니다. 실패해도 시트 굽기는 성공으로 둡니다.
            return BakeRunner.Run(sheet,
                report =>
                {
                    if (GetSourceKind(sheet) == SpriteSheetSourceKind.Sliced)
                    {
                        SyncSliced(sheet, report);
                    }
                    else
                    {
                        BakeCore(sheet, report);
                    }
                },
                report => SpriteSheetRebakeChain.RebakeAfter(sheet, report, true));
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
                    Progress.Show($"GIF·이미지 읽는 중 {index + 1}/{settings.images.Count}", 0.3f + 0.2f * index / settings.images.Count);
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
            int maxSize = AtlasPacker.ClampMaxSize(settings.maxSize);
            report.Error = AtlasPacker.FindOversize(uniques, extrude, padding, maxSize);
            if (report.Error != null)
            {
                return;
            }

            Progress.Show("배치 중", 0.6f);
            List<Vector2Int> pageSizes = AtlasPacker.Pack(uniques, extrude, padding, maxSize, settings.powerOfTwo);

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

            //== 이 시트에 결과를 넣는 타임라인 에셋은 굽기마다 한 번만 찾습니다.
            List<SpriteTimelineAsset> timelineOwners = SpriteTimelineBaker.FindAssetsFor(sheet);

            //== 이름을 바꾼 GIF·격자 애니메이션은 스프라이트를 만들기 전에 이름을 바꿔 두어, 같은 스프라이트·기준점·이벤트·목록 위치를 이어 씁니다.
            foreach (ImageResult result in generated)
            {
                string previous = result.Source.generatedClipName;
                if (!string.IsNullOrEmpty(previous) && previous != result.ClipName)
                {
                    RenameGeneratedClip(sheet, sheetPath, previous, result.ClipName, timelineOwners, report);
                }
            }

            //== 4. 텍스처 쓰기
            List<Texture2D> pages = WritePages(sheet, sheetPath, uniques, pageSizes, extrude, settings, report);

            //== 5. 스프라이트와 프레임 목록
            Progress.Show("스프라이트 만드는 중", 0.9f);
            UpdateSprites(sheet, sheetPath, uniques, pages, extrude, settings);
            UpdateFrames(sheet, uniques, report);
            HashSet<string> currentGenerated = new HashSet<string>(StringComparer.Ordinal);
            foreach (ImageResult result in generated)
            {
                UpdateGeneratedClip(sheet, result, timelineOwners, report);
                result.Source.generatedClipName = result.ClipName;
                currentGenerated.Add(result.ClipName);
            }

            RemoveOrphanClips(sheet, previousGenerated, currentGenerated, timelineOwners, report);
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
