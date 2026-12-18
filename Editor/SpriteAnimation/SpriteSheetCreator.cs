using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>새 시트를 만들 때 정하는 값입니다. Sprite Animation 창의 만들기 패널과 우클릭 메뉴가 씁니다.</summary>
    public sealed class SpriteSheetCreateRequest
    {
        /// <summary>원본 종류.</summary>
        public SpriteSheetSourceKind Kind;

        /// <summary>끌어다 놓은 원본 경로(Assets/ 로 시작). 폴더 하나, 이미지 여러 장, GIF·이미지 여러 장, JSON 하나.</summary>
        public readonly List<string> Paths = new List<string>();

        /// <summary>종류가 Images 일 때 파일마다의 설정(애니메이션 이름, 반복, FPS, 격자).</summary>
        public readonly List<SpriteSheetImageSource> Images = new List<SpriteSheetImageSource>();

        /// <summary>시트 이름(파일 이름).</summary>
        public string Name;

        /// <summary>사용자가 시트 이름을 직접 고쳤는지. 고쳤으면 종류를 바꿔도 이름을 덮어쓰지 않습니다.</summary>
        public bool IsNameEdited;

        /// <summary>시트와 구운 텍스처를 저장할 폴더(Assets/ 로 시작).</summary>
        public string SaveFolder;

        /// <summary>도트(픽셀 아트) 기본값을 쓸지.</summary>
        public bool PixelArt;

        /// <summary>피벗.</summary>
        public SpritePivotMode PivotMode = SpritePivotMode.BottomCenter;

        /// <summary>1 유닛에 들어가는 픽셀 수.</summary>
        public float PixelsPerUnit = 100f;

        /// <summary>첫 그림(격자는 칸)의 높이(픽셀). "키 1 유닛" PPU 제안에 씁니다. 모르면 0.</summary>
        public int FirstImageHeight;

        /// <summary>이미 나눈 텍스처의 스프라이트(이름 순). 종류가 Sliced 일 때 개수와 미리보기에 씁니다.</summary>
        public readonly List<Sprite> SlicedSprites = new List<Sprite>();

        /// <summary>이미 나눈 텍스처로 만드는 기본 애니메이션의 FPS.</summary>
        public float SlicedFps = 10f;

        /// <summary>이미 나눈 텍스처로 만드는 기본 애니메이션을 반복할지.</summary>
        public bool SlicedLoop = true;
    }

    /// <summary>이번 만들기 시도에서 새로 만든 경로. 실패하거나 취소하면 지웁니다.</summary>
    public sealed class SpriteSheetCreatedPaths
    {
        /// <summary>새로 만든 빈 폴더(지울 때 비어 있을 때만 지움).</summary>
        public readonly List<string> Folders = new List<string>();

        /// <summary>새로 만든 파일과 통째로 복사한 폴더(그대로 지움).</summary>
        public readonly List<string> Assets = new List<string>();

        public bool IsEmpty
        {
            get { return Folders.Count == 0 && Assets.Count == 0; }
        }

        /// <summary>만든 순서의 반대로 지웁니다. 폴더는 비어 있을 때만 지웁니다.</summary>
        public void DeleteAll()
        {
            for (int i = Assets.Count - 1; i >= 0; i--)
            {
                AssetDatabase.DeleteAsset(Assets[i]);
            }

            for (int i = Folders.Count - 1; i >= 0; i--)
            {
                string physical = FileUtil.GetPhysicalPath(Folders[i]);
                if (Directory.Exists(physical) && Directory.GetFileSystemEntries(physical).Length == 0)
                {
                    AssetDatabase.DeleteAsset(Folders[i]);
                }
            }

            Assets.Clear();
            Folders.Clear();
        }

        /// <summary>화면에 보일 목록 글.</summary>
        public string Describe()
        {
            List<string> all = new List<string>(Assets);
            all.AddRange(Folders);
            return string.Join(", ", all);
        }
    }

    /// <summary>GIF 를 한 번 풀어 요약한 값. 만들기 패널이 경로와 수정 시각별로 캐시합니다.</summary>
    public sealed class SpriteGifInfo
    {
        public int Width;
        public int Height;
        public int FrameCount;
        public int TotalMs;
        public bool Loop;

        /// <summary>지연이 20 ms 보다 짧아 100 ms 로 늘린 프레임 수.</summary>
        public int ClampedFrames;
    }

    /// <summary>
    /// 끌어다 놓은 파일로 원본 종류를 알아내고, 시트 에셋을 만들어 굽습니다. 프로젝트 밖 파일을 Assets 안으로 복사하고, 열린 시트에 GIF·이미지를 더하는 일도 합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 판단 규칙: 폴더 하나는 폴더, JSON 이 있으면 JSON(같이 놓은 텍스처는 JSON 이 찾음), GIF 가 있으면 GIF·이미지 목록(파일마다 애니메이션 하나),
    /// 이미지 한 장은 격자 시트(이미지 목록), 이미지 여러 장은 파일 목록(한 장이 한 프레임)입니다. 이미지만 놓았으면 두 종류 중에서 바꿀 수 있습니다.
    /// </para>
    /// <para>
    /// 도트 기본값: 첫 그림(격자는 칸)의 긴 변이 256 픽셀 이하면 도트로 봅니다. PPU 는 100 으로 둡니다. 시트마다 PPU 가 다르면 캐릭터끼리 크기와 픽셀 격자가 어긋나므로,
    /// 프로젝트 전체에 한 값을 쓰는 것이 안전합니다. 대신 패널에서 "키 1 유닛"(PPU = 그림 높이)을 한 번에 고를 수 있게 합니다.
    /// </para>
    /// <para>
    /// 만들기에 실패하면 이번에 만든 시트, 텍스처, 폴더를 지우고 사유를 돌려줍니다. 프로젝트 밖에서 복사한 파일은 다시 시도할 수 있도록 남기며, 만들기를 취소하면 지웁니다.
    /// </para>
    /// </remarks>
    public static class SpriteSheetCreator
    {
        #region Constants

        /// <summary>프로젝트 밖 파일을 복사할 기본 폴더. 뒤에 시트 이름 폴더가 붙습니다.</summary>
        public const string DefaultImportRoot = "Assets/Art/SpriteSheets";

        //== 긴 변이 이 크기(픽셀) 이하인 그림은 도트로 봅니다.
        private const int PixelArtMaxSide = 256;

        //== 이름 끝의 숫자(앞의 구분 기호 포함)를 떼어 애니메이션 묶음 이름을 만듭니다. JSON 가져오기와 같은 규칙입니다.
        private static readonly Regex TrailingNumber = new Regex(@"[ _\-.]*\d+$");

        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".psd", ".tga", ".bmp", ".tif", ".tiff"
        };

        #endregion

        #region Static Fields

        //== GIF 요약 캐시. 키는 경로, 값은 (수정 시각과 크기, 요약). 글자를 칠 때마다 GIF 를 다시 풀지 않게 합니다.
        private static readonly Dictionary<string, KeyValuePair<string, SpriteGifInfo>> GifInfoCache = new Dictionary<string, KeyValuePair<string, SpriteGifInfo>>(StringComparer.Ordinal);

        //== 프로젝트 폴더(Assets 의 부모) 절대 경로. 끌기 중 경로마다 다시 구하지 않도록 한 번만 만듭니다.
        private static string _projectRoot;

        #endregion

        #region Public API - Detect

        /// <summary>Unity 가 텍스처로 읽는 이미지(GIF 제외)인지.</summary>
        public static bool IsImagePath(string path)
        {
            return !string.IsNullOrEmpty(path) && ImageExtensions.Contains(Path.GetExtension(path));
        }

        /// <summary>시트 원본으로 쓸 수 있는 경로인지(폴더, 이미지, GIF, JSON).</summary>
        public static bool IsSupportedPath(string path, bool isDirectory)
        {
            return isDirectory || IsImagePath(path) || SpriteSheetBaker.IsGifPath(path) || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>열린 시트에 GIF·이미지 원본으로 더할 수 있는 경로인지(GIF 또는 이미지 파일).</summary>
        public static bool IsAddablePath(string path)
        {
            return SpriteSheetBaker.IsGifPath(path) || IsImagePath(path);
        }

        /// <summary>프로젝트 경로들(Assets/ 로 시작)로 원본 종류를 알아냅니다. 쓸 수 없으면 None 과 사유를 돌려줍니다.</summary>
        public static SpriteSheetSourceKind DetectKind(IList<string> assetPaths, out string error)
        {
            error = null;
            if (assetPaths == null || assetPaths.Count == 0)
            {
                error = "끌어다 놓은 파일이 없습니다.";
                return SpriteSheetSourceKind.None;
            }

            int folders = 0;
            int gifs = 0;
            int jsons = 0;
            int images = 0;
            foreach (string path in assetPaths)
            {
                if (AssetDatabase.IsValidFolder(path))
                {
                    if (path == "Assets" || path.StartsWith("Packages", StringComparison.Ordinal))
                    {
                        error = "Assets 폴더 전체나 패키지 폴더는 쓸 수 없습니다. 프레임 이미지가 든 폴더를 놓아 주세요.";
                        return SpriteSheetSourceKind.None;
                    }

                    folders++;
                }
                else if (!File.Exists(FileUtil.GetPhysicalPath(path)))
                {
                    error = $"'{path}' 을 찾을 수 없습니다.";
                    return SpriteSheetSourceKind.None;
                }
                else if (SpriteSheetBaker.IsGifPath(path))
                {
                    gifs++;
                }
                else if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    jsons++;
                }
                else if (IsImagePath(path))
                {
                    if (SpriteSheetBaker.IsGeneratedPage(path))
                    {
                        error = $"'{Path.GetFileName(path)}' 는 시트나 타임라인이 구운 텍스처라 원본으로 쓸 수 없습니다.";
                        return SpriteSheetSourceKind.None;
                    }

                    images++;
                }
                else
                {
                    error = $"'{Path.GetFileName(path)}' 은 시트로 만들 수 없는 파일입니다. 이미지 폴더, PNG, GIF, JSON 을 놓아 주세요.";
                    return SpriteSheetSourceKind.None;
                }
            }

            if (folders > 0)
            {
                if (assetPaths.Count > 1)
                {
                    error = "폴더는 하나만 놓아 주세요. 여러 폴더의 이미지를 섞으려면 이미지를 직접 골라 놓으세요.";
                    return SpriteSheetSourceKind.None;
                }

                return SpriteSheetSourceKind.Folder;
            }

            if (jsons > 0)
            {
                if (jsons > 1 || gifs > 0)
                {
                    error = "JSON 은 하나만(텍스처와 함께) 놓아 주세요.";
                    return SpriteSheetSourceKind.None;
                }

                return SpriteSheetSourceKind.Json;
            }

            if (gifs > 0)
            {
                return SpriteSheetSourceKind.Images;
            }

            //== 나눈 텍스처 둘 이상(그 스프라이트들을 함께 끈 경우 포함)은 파일 목록으로 섞지 않고 한 장씩 만들게 합니다.
            if (images > 1)
            {
                int sliced = 0;
                foreach (string path in assetPaths)
                {
                    if (SpriteSheetBaker.IsSlicedTexture(path))
                    {
                        sliced++;
                    }
                }

                if (sliced >= 2)
                {
                    error = "나눈 텍스처는 한 번에 하나씩 시트로 만들 수 있습니다.";
                    return SpriteSheetSourceKind.None;
                }
            }

            return images == 1 ? SpriteSheetSourceKind.Images : SpriteSheetSourceKind.Files;
        }

        /// <summary>같은 경로들로 고를 수 있는 원본 종류. 이미지만 놓았으면 파일 목록(한 장이 한 프레임)과 격자 시트(한 장이 애니메이션 하나) 중에서 고릅니다.</summary>
        public static List<SpriteSheetSourceKind> GetCompatibleKinds(SpriteSheetCreateRequest request)
        {
            List<SpriteSheetSourceKind> kinds = new List<SpriteSheetSourceKind>();
            bool onlyImages = request.Paths.Count > 0 && request.Paths.TrueForAll(IsImagePath);
            if (request.Paths.Count == 1 && SpriteSheetBaker.IsSlicedTexture(request.Paths[0]))
            {
                kinds.Add(SpriteSheetSourceKind.Sliced);
            }

            if (onlyImages)
            {
                kinds.Add(request.Paths.Count == 1 ? SpriteSheetSourceKind.Images : SpriteSheetSourceKind.Files);
                kinds.Add(request.Paths.Count == 1 ? SpriteSheetSourceKind.Files : SpriteSheetSourceKind.Images);
            }

            if (!kinds.Contains(request.Kind))
            {
                kinds.Insert(0, request.Kind);
            }

            return kinds;
        }

        /// <summary>종류 이름(화면 표시용).</summary>
        public static string GetKindLabel(SpriteSheetSourceKind kind)
        {
            switch (kind)
            {
                case SpriteSheetSourceKind.Folder: return "이미지 폴더";
                case SpriteSheetSourceKind.Files: return "이미지 여러 장 (한 장이 한 프레임)";
                case SpriteSheetSourceKind.Images: return "GIF · 격자 시트 (파일마다 애니메이션 하나)";
                case SpriteSheetSourceKind.Sliced: return "이미 나눈 스프라이트 그대로 쓰기 (Sprite Editor)";
                case SpriteSheetSourceKind.Json: return "Aseprite / TexturePacker JSON";
                default: return "(없음)";
            }
        }

        /// <summary>경로로 기본값을 채운 요청을 만듭니다. 종류를 알 수 없으면 null 과 사유를 돌려줍니다.</summary>
        public static SpriteSheetCreateRequest CreateRequest(IList<string> assetPaths, out string error)
        {
            SpriteSheetSourceKind kind = DetectKind(assetPaths, out error);
            if (kind == SpriteSheetSourceKind.None)
            {
                return null;
            }

            SpriteSheetCreateRequest request = new SpriteSheetCreateRequest { Kind = kind };
            foreach (string path in assetPaths)
            {
                string normalized = path.Replace('\\', '/').TrimEnd('/');
                if (!request.Paths.Contains(normalized))
                {
                    request.Paths.Add(normalized);
                }
            }

            //== Sprite Editor 에서 이미 나눈 텍스처 한 장(또는 그 스프라이트들을 끈 것)은 나눈 그대로 쓰는 것이 기본입니다. 격자로 바꿀 수도 있습니다.
            if (request.Paths.Count == 1 && SpriteSheetBaker.IsSlicedTexture(request.Paths[0]))
            {
                request.Kind = SpriteSheetSourceKind.Sliced;
            }

            //== JSON 과 함께 놓은 텍스처는 JSON 이 찾으므로 JSON 만 남깁니다.
            if (kind == SpriteSheetSourceKind.Json)
            {
                request.Paths.RemoveAll(path => !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            }

            request.Paths.Sort(NaturalStringComparer.Instance);
            ApplyKindDefaults(request);
            return request;
        }

        /// <summary>종류에 맞게 기본값을 다시 채웁니다. 종류를 바꿨을 때 부릅니다. 사용자가 고친 시트 이름은 그대로 둡니다.</summary>
        public static void ApplyKindDefaults(SpriteSheetCreateRequest request)
        {
            string first = request.Paths.Count > 0 ? request.Paths[0] : string.Empty;
            string directory = Path.GetDirectoryName(first)?.Replace('\\', '/');
            string name;
            switch (request.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                    name = Path.GetFileName(first);
                    break;

                case SpriteSheetSourceKind.Files:
                case SpriteSheetSourceKind.Images:
                {
                    List<string> names = request.Paths.ConvertAll(path => Path.GetFileNameWithoutExtension(path));
                    string suggested = names.Count == 1 ? names[0] : SpriteEditorGui.SuggestClipName(names);
                    name = suggested != "new" ? suggested : Path.GetFileName(directory);
                    break;
                }

                default:
                    name = Path.GetFileNameWithoutExtension(first);
                    break;
            }

            if (!request.IsNameEdited)
            {
                request.Name = name;
            }

            //== 저장 폴더는 원본 옆입니다(폴더는 그 폴더의 부모). 구운 텍스처에는 표시가 남아 원본 폴더 안에 있어도 원본으로 섞이지 않습니다.
            request.SaveFolder = directory;
            if (string.IsNullOrEmpty(request.SaveFolder) || !request.SaveFolder.StartsWith("Assets", StringComparison.Ordinal))
            {
                request.SaveFolder = "Assets";
            }

            request.Images.Clear();
            if (request.Kind == SpriteSheetSourceKind.Images)
            {
                HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
                foreach (string path in request.Paths)
                {
                    request.Images.Add(CreateImageSource(path, used));
                }
            }

            request.SlicedSprites.Clear();
            if (request.Kind == SpriteSheetSourceKind.Sliced)
            {
                request.SlicedSprites.AddRange(SpriteSheetBaker.LoadSlicedSprites(first));
                Rect rect = request.SlicedSprites.Count > 0 ? request.SlicedSprites[0].rect : new Rect();
                request.PixelArt = rect.width > 0f && Mathf.Max(rect.width, rect.height) <= PixelArtMaxSide;
                request.FirstImageHeight = Mathf.RoundToInt(rect.height);
                return;
            }

            //== 작은 그림은 도트로 봅니다. 폴더는 안의 첫 이미지, 격자는 칸 크기를 봅니다.
            int width = 0;
            int height = 0;
            string sample = request.Kind == SpriteSheetSourceKind.Folder ? FindFirstImage(first) : first;
            if (sample != null && SpriteSheetBaker.IsGifPath(sample))
            {
                SpriteGifInfo info = GetGifInfo(sample);
                width = info?.Width ?? 0;
                height = info?.Height ?? 0;
            }
            else if (sample != null && request.Kind != SpriteSheetSourceKind.Json && SpriteSheetBaker.TryGetSourceSize(sample, out width, out height)
                && request.Kind == SpriteSheetSourceKind.Images && request.Images.Count > 0
                && SpriteGridSlicer.TryGetLayout(width, height, request.Images[0].grid, out int cellWidth, out int cellHeight, out _, out _, out _))
            {
                width = cellWidth;
                height = cellHeight;
            }

            request.PixelArt = width > 0 && Mathf.Max(width, height) <= PixelArtMaxSide;
            request.FirstImageHeight = height;
        }

        /// <summary>GIF·이미지 원본 항목 하나를 기본값으로 만듭니다. 애니메이션 이름은 파일 이름이며 used 와 겹치면 번호를 붙입니다.</summary>
        public static SpriteSheetImageSource CreateImageSource(string path, ICollection<string> used)
        {
            string clipName = SpriteEditorGui.MakeUnique(Path.GetFileNameWithoutExtension(path), used);
            used.Add(clipName);
            SpriteSheetImageSource image = new SpriteSheetImageSource
            {
                path = path,
                clipName = clipName,
                loop = SpriteSheetClipLoop.FromSource,
                fps = 12f,
            };

            if (!image.IsGif)
            {
                image.grid = GuessGrid(path);
            }

            return image;
        }

        /// <summary>GIF 요약. 경로와 수정 시각, 크기가 같으면 다시 풀지 않습니다. 읽을 수 없으면 null.</summary>
        public static SpriteGifInfo GetGifInfo(string assetPath)
        {
            string physical = FileUtil.GetPhysicalPath(assetPath);
            if (!File.Exists(physical))
            {
                return null;
            }

            FileInfo file = new FileInfo(physical);
            string stamp = file.LastWriteTimeUtc.Ticks + ":" + file.Length;
            if (GifInfoCache.TryGetValue(assetPath, out KeyValuePair<string, SpriteGifInfo> cached) && cached.Key == stamp)
            {
                return cached.Value;
            }

            SpriteGifInfo info;
            try
            {
                //== 요약에는 픽셀이 필요 없으므로 이미지 데이터는 풀지 않고 건너뜁니다(프레임 수·지연·반복은 Decode 와 같음).
                GifImage gif = GifDecoder.ReadInfo(File.ReadAllBytes(physical));
                info = new SpriteGifInfo { Width = gif.Width, Height = gif.Height, FrameCount = gif.Frames.Count, Loop = gif.Loop };
                foreach (GifFrame frame in gif.Frames)
                {
                    info.TotalMs += frame.DelayMs;
                    if (GifDecoder.IsDelayClamped(frame.RawDelay))
                    {
                        info.ClampedFrames++;
                    }
                }
            }
            catch (Exception)
            {
                info = null;
            }

            GifInfoCache[assetPath] = new KeyValuePair<string, SpriteGifInfo>(stamp, info);
            return info;
        }

        /// <summary>원본 이미지 크기. 임포터가 없으면 false.</summary>
        public static bool TryGetImageSize(string assetPath, out int width, out int height)
        {
            return SpriteSheetBaker.TryGetSourceSize(assetPath, out width, out height);
        }

        #endregion

        #region Public API - Create

        /// <summary>도트(픽셀 아트) 기본값을 켜거나 끕니다. 켜면 Point 필터, 투명 가장자리 자르기, 여백 2, 늘리기 1(압축 없음은 새 텍스처를 만들 때 정함), 끄면 Bilinear 로 돌립니다.</summary>
        public static void ApplyPixelArtPreset(SpriteSheetBakeSettings settings, bool pixelArt)
        {
            settings.pixelArt = pixelArt;
            settings.filterMode = pixelArt ? FilterMode.Point : FilterMode.Bilinear;
            if (pixelArt)
            {
                settings.trim = true;
                settings.padding = 2;
                settings.extrude = 1;
                settings.alphaThreshold = 0;
            }
        }

        /// <summary>
        /// 요청대로 시트를 만들고 굽습니다(JSON 은 가져옵니다). 실패하면 이번에 만든 시트, 텍스처, 폴더를 지우고 null 과 사유를 돌려줍니다.
        /// 굽기 보고서는 성공해도 돌려줍니다(경고 확인용).
        /// </summary>
        public static SpriteSheetAsset Create(SpriteSheetCreateRequest request, out SpriteSheetBaker.Report report, out string error)
        {
            report = null;
            error = Validate(request);
            if (error != null)
            {
                return null;
            }

            SpriteSheetCreatedPaths created = new SpriteSheetCreatedPaths();
            string folder = EnsureFolder(request.SaveFolder, created);
            if (folder == null)
            {
                error = $"저장 폴더 '{request.SaveFolder}' 를 만들 수 없습니다.";
                return null;
            }

            //== 실패했을 때 이번에 생긴 텍스처만 지우도록 굽기 전의 파일 목록을 남깁니다.
            HashSet<string> before = new HashSet<string>(Directory.GetFiles(FileUtil.GetPhysicalPath(folder)), StringComparer.OrdinalIgnoreCase);
            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{request.Name.Trim()}.asset");
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            ApplyPixelArtPreset(settings, request.PixelArt);
            settings.pivotMode = request.PivotMode;
            settings.pixelsPerUnit = request.PixelsPerUnit > 0f ? request.PixelsPerUnit : 100f;
            switch (request.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                    settings.sourceFolder = request.Paths[0];
                    break;

                case SpriteSheetSourceKind.Files:
                    settings.sourceFiles = new List<string>(request.Paths);
                    break;

                case SpriteSheetSourceKind.Json:
                    settings.importSource = request.Paths[0];
                    break;

                case SpriteSheetSourceKind.Images:
                    foreach (SpriteSheetImageSource image in request.Images)
                    {
                        settings.images.Add(CopyImageSource(image));
                    }

                    break;

                case SpriteSheetSourceKind.Sliced:
                    //== 굽지 않으므로 피벗·PPU 는 Sprite Editor 의 값을 씁니다. 도트면 첫 다시 읽기에서 원본 텍스처 임포트 설정을 한 번 바꿉니다.
                    settings.slicedTexture = request.Paths[0];
                    break;
            }

            AssetDatabase.CreateAsset(sheet, path);
            created.Assets.Add(path);
            report = SpriteSheetBaker.Bake(sheet);
            if (!report.Success)
            {
                error = report.Error;

                //== 나눈 텍스처의 임포트 설정을 이미 바꿨다면 시트를 지우기 전에 원래 값으로 되돌립니다.
                SpriteSheetBaker.RestoreSlicedImport(settings);
                foreach (string file in Directory.GetFiles(FileUtil.GetPhysicalPath(folder)))
                {
                    if (!before.Contains(file) && file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        created.Assets.Add($"{folder}/{Path.GetFileName(file)}");
                    }
                }

                created.DeleteAll();
                return null;
            }

            //== 폴더와 파일 목록은 애니메이션을 만들지 않으므로, 바로 재생해 볼 수 있게 이름 묶음으로 기본 애니메이션을 만듭니다.
            if (sheet.Clips.Count == 0 && (request.Kind == SpriteSheetSourceKind.Folder || request.Kind == SpriteSheetSourceKind.Files))
            {
                CreateDefaultClips(sheet);
            }
            else if (sheet.Clips.Count == 0 && request.Kind == SpriteSheetSourceKind.Sliced)
            {
                CreateDefaultClips(sheet, request.SlicedFps > 0f ? request.SlicedFps : 10f, request.SlicedLoop);
            }

            return sheet;
        }

        /// <summary>이미 나눈 텍스처로 시트를 만듭니다(우클릭 메뉴용). 텍스처 옆에 만들고 기본 애니메이션은 FPS 10, 반복입니다. 실패하면 창을 띄우고 null.</summary>
        public static SpriteSheetAsset CreateFromSlicedTexture(string texturePath)
        {
            SpriteSheetCreateRequest request = CreateRequest(new List<string> { texturePath }, out string error);
            if (request != null)
            {
                //== 메뉴로 만들 때는 "원본 텍스처 임포트 설정을 바꿉니다" 안내를 보지 못하므로 도트를 끄고 만듭니다.
                request.PixelArt = false;
            }

            SpriteSheetAsset sheet = request != null && request.Kind == SpriteSheetSourceKind.Sliced ? Create(request, out _, out error) : null;
            if (sheet == null)
            {
                EditorUtility.DisplayDialog("시트 만들기 실패", error ?? "Sprite Mode 가 Multiple 이고 나눈 스프라이트가 있는 텍스처를 골라 주세요.", "확인");
            }

            return sheet;
        }

        /// <summary>GIF 들로 시트 하나를 만들고 굽습니다(우클릭 메뉴용). 첫 GIF 옆에 만들고, 반복은 GIF 의 반복 표시를 따릅니다. 실패하면 창을 띄우고 null.</summary>
        public static SpriteSheetAsset CreateFromGifs(List<string> gifPaths)
        {
            SpriteSheetCreateRequest request = CreateRequest(gifPaths, out string error);
            SpriteSheetAsset sheet = request != null ? Create(request, out _, out error) : null;
            if (sheet == null)
            {
                EditorUtility.DisplayDialog("GIF 가져오기 실패", error, "확인");
            }

            return sheet;
        }

        /// <summary>
        /// 열린 시트에 GIF·격자 이미지 원본을 더합니다(Undo 가능). 애니메이션 이름은 파일 이름이며 시트의 애니메이션·다른 원본과 겹치면 번호를 붙입니다.
        /// 굽지는 않습니다. 더한 수를 돌려주고, 더할 수 없는 파일이 있으면 아무것도 더하지 않고 사유를 돌려줍니다.
        /// </summary>
        public static int AddImageSources(SpriteSheetAsset sheet, IList<string> assetPaths, out string error)
        {
            error = null;
            if (sheet == null || SpriteSheetBaker.IsImported(sheet))
            {
                error = "JSON 에서 가져온 시트에는 GIF·이미지를 더할 수 없습니다. 새 시트를 만드세요.";
                return 0;
            }

            if (SpriteSheetBaker.GetSourceKind(sheet) == SpriteSheetSourceKind.Sliced)
            {
                error = "이미 나눈 스프라이트를 그대로 쓰는 시트는 굽지 않으므로 GIF·이미지를 더할 수 없습니다. 새 시트를 만드세요.";
                return 0;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            HashSet<string> existing = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> used = new HashSet<string>(SpriteEditorGui.GetClipNames(sheet), StringComparer.Ordinal);
            foreach (SpriteSheetImageSource image in settings.images)
            {
                if (image != null)
                {
                    existing.Add(image.path);
                    used.Add(SpriteSheetBaker.GetClipName(image));
                }
            }

            List<string> toAdd = new List<string>();
            foreach (string path in assetPaths)
            {
                if (!IsAddablePath(path) || !File.Exists(FileUtil.GetPhysicalPath(path)))
                {
                    error = $"'{Path.GetFileName(path)}' 은 GIF 나 이미지 파일이 아닙니다. 폴더나 JSON 은 새 시트로 만드세요.";
                    return 0;
                }

                if (SpriteSheetBaker.IsGeneratedPage(path))
                {
                    error = $"'{Path.GetFileName(path)}' 는 시트나 타임라인이 구운 텍스처라 원본으로 쓸 수 없습니다.";
                    return 0;
                }

                if (existing.Add(path))
                {
                    toAdd.Add(path);
                }
            }

            if (toAdd.Count == 0)
            {
                error = "이미 이 시트에 있는 파일입니다.";
                return 0;
            }

            Undo.RecordObject(sheet, "GIF·이미지 추가");
            foreach (string path in toAdd)
            {
                settings.images.Add(CreateImageSource(path, used));
            }

            EditorUtility.SetDirty(sheet);
            return toAdd.Count;
        }

        /// <summary>
        /// 열린 시트에 추가 원본 하나를 더합니다(Undo 가능). 경로로 종류를 알아내며(새 시트 만들기와 같은 규칙), GIF·격자 애니메이션 이름은 시트의 애니메이션·다른 원본과 겹치면 번호를 붙입니다.
        /// 굽지는 않습니다. 더한 원본의 목록 위치를 돌려주고, 더할 수 없으면 -1 과 사유를 돌려줍니다.
        /// </summary>
        public static int AddSource(SpriteSheetAsset sheet, IList<string> assetPaths, out string error)
        {
            error = null;
            if (sheet == null)
            {
                error = "시트가 없습니다.";
                return -1;
            }

            if (SpriteSheetBaker.GetSourceKind(sheet) == SpriteSheetSourceKind.None)
            {
                error = "시트에 첫 원본이 없습니다. 먼저 시트 설정에서 첫 원본을 정하세요.";
                return -1;
            }

            SpriteSheetCreateRequest request = CreateRequest(assetPaths, out error);
            if (request == null)
            {
                return -1;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            SpriteSheetSource source = new SpriteSheetSource();
            switch (request.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                    source.sourceFolder = request.Paths[0];
                    break;

                case SpriteSheetSourceKind.Files:
                    source.sourceFiles = new List<string>(request.Paths);
                    break;

                case SpriteSheetSourceKind.Json:
                    source.importSource = request.Paths[0];
                    break;

                case SpriteSheetSourceKind.Sliced:
                    source.slicedTexture = request.Paths[0];
                    break;

                case SpriteSheetSourceKind.Images:
                {
                    HashSet<string> used = new HashSet<string>(SpriteEditorGui.GetClipNames(sheet), StringComparer.Ordinal);
                    foreach (SpriteSheetImageSource image in settings.images)
                    {
                        if (image != null)
                        {
                            used.Add(SpriteSheetBaker.GetClipName(image));
                        }
                    }

                    foreach (SpriteSheetSource other in settings.extraSources)
                    {
                        foreach (SpriteSheetImageSource image in other?.images ?? new List<SpriteSheetImageSource>())
                        {
                            if (image != null)
                            {
                                used.Add(SpriteSheetBaker.GetClipName(image));
                            }
                        }
                    }

                    foreach (string path in request.Paths)
                    {
                        source.images.Add(CreateImageSource(path, used));
                    }

                    break;
                }

                default:
                    error = "이 원본은 시트에 더할 수 없습니다.";
                    return -1;
            }

            //== 같은 원본을 두 번 더하면 프레임 이름이 모두 겹치므로 미리 막습니다.
            string described = SpriteSheetBaker.DescribeSource(source);
            foreach (SpriteSheetSource other in settings.extraSources)
            {
                if (other != null && SameSource(other, source))
                {
                    error = $"이미 이 시트의 원본입니다({described}).";
                    return -1;
                }
            }

            Undo.RecordObject(sheet, "원본 추가");
            settings.extraSources.Add(source);
            EditorUtility.SetDirty(sheet);
            return settings.extraSources.Count - 1;
        }

        /// <summary>
        /// 이름 끝의 숫자를 뗀 앞부분이 같은 프레임끼리 애니메이션으로 묶습니다(run_01, run_02 → run). 두 장 이상인 묶음만 만들고,
        /// 그런 묶음이 없으면 모든 프레임으로 시트 이름의 애니메이션 하나를 만듭니다. 이미 같은 이름의 애니메이션이 있으면 건너뜁니다. 만든 수를 돌려줍니다.
        /// </summary>
        public static int CreateDefaultClips(SpriteSheetAsset sheet)
        {
            return CreateDefaultClips(sheet, 0f, true);
        }

        /// <summary>CreateDefaultClips 와 같고, 만든 애니메이션의 FPS(0 이하면 시트 기본값)와 반복을 정합니다.</summary>
        public static int CreateDefaultClips(SpriteSheetAsset sheet, float fps, bool loop)
        {
            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            List<string> all = new List<string>();
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame == null || string.IsNullOrEmpty(frame.name))
                {
                    continue;
                }

                all.Add(frame.name);
                string key = TrailingNumber.Replace(frame.name, string.Empty).Replace('/', '_');
                if (key.Length == 0)
                {
                    key = sheet.name;
                }

                if (!groups.TryGetValue(key, out List<string> names))
                {
                    names = new List<string>();
                    groups.Add(key, names);
                    order.Add(key);
                }

                names.Add(frame.name);
            }

            int created = 0;
            foreach (string key in order)
            {
                if (groups[key].Count >= 2 && sheet.FindClip(key) == null)
                {
                    sheet.Clips.Add(MakeClip(key, groups[key], fps, loop));
                    created++;
                }
            }

            if (created == 0 && all.Count > 0 && sheet.FindClip(sheet.name) == null)
            {
                sheet.Clips.Add(MakeClip(sheet.name, all, fps, loop));
                created++;
            }

            if (created > 0)
            {
                sheet.MarkDirty();
                EditorUtility.SetDirty(sheet);
                AssetDatabase.SaveAssets();
            }

            return created;
        }

        #endregion

        #region Public API - Folders

        /// <summary>Assets 아래 폴더를 (중간 폴더까지) 만들고 경로를 돌려줍니다. 새로 만든 폴더는 created 에 남깁니다. Assets 밖이면 null.</summary>
        public static string EnsureFolder(string folder, SpriteSheetCreatedPaths created = null)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return null;
            }

            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (folder != "Assets" && !folder.StartsWith("Assets/", StringComparison.Ordinal))
            {
                return null;
            }

            if (AssetDatabase.IsValidFolder(folder))
            {
                return folder;
            }

            string current = "Assets";
            foreach (string part in folder.Substring("Assets".Length).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string next = current + "/" + part;
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, part);
                    created?.Folders.Add(next);
                }

                current = next;
            }

            return AssetDatabase.IsValidFolder(current) ? current : null;
        }

        /// <summary>폴더 선택 창을 띄워 Assets 안의 폴더를 고릅니다. 취소하면 null, Assets 밖이면 null 과 사유.</summary>
        public static string PickAssetsFolder(string title, string current, out string error)
        {
            error = null;
            string start = !string.IsNullOrEmpty(current) && AssetDatabase.IsValidFolder(current) ? Path.GetFullPath(current) : Application.dataPath;
            string absolute = EditorUtility.OpenFolderPanel(title, start, string.Empty);
            if (string.IsNullOrEmpty(absolute))
            {
                return null;
            }

            if (!TryToAssetPath(absolute, out string assetPath) || (assetPath != "Assets" && !assetPath.StartsWith("Assets/", StringComparison.Ordinal)))
            {
                error = "프로젝트의 Assets 안에 있는 폴더를 골라 주세요.";
                return null;
            }

            return assetPath;
        }

        /// <summary>절대 경로나 프로젝트 경로를 프로젝트 경로(Assets/...)로 바꿉니다. 프로젝트 밖이면 false.</summary>
        public static bool TryToAssetPath(string path, out string assetPath)
        {
            assetPath = null;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (normalized == "Assets" || normalized.StartsWith("Assets/", StringComparison.Ordinal) || normalized.StartsWith("Packages/", StringComparison.Ordinal))
            {
                assetPath = normalized;
                return true;
            }

            if (!Path.IsPathRooted(normalized))
            {
                return false;
            }

            string projectRoot = _projectRoot ?? (_projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/').TrimEnd('/'));
            string full = Path.GetFullPath(normalized).Replace('\\', '/');
            if (full.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                assetPath = full.Substring(projectRoot.Length + 1);
                return assetPath == "Assets" || assetPath.StartsWith("Assets/", StringComparison.Ordinal) || assetPath.StartsWith("Packages/", StringComparison.Ordinal);
            }

            return false;
        }

        /// <summary>
        /// 프로젝트 밖의 파일과 폴더를 targetFolder(Assets 안) 로 복사하고 프로젝트 경로 목록을 돌려줍니다. 같은 이름이 있으면 번호를 붙입니다. 만든 경로는 created 에 남깁니다.
        /// JSON 은 언제나 새 하위 폴더를 만들어 JSON 과 텍스처를 함께 넣습니다. 그래야 그 폴더에 원래 있던 같은 이름의 텍스처를 가져오거나 설정을 바꾸지 않습니다.
        /// 텍스처를 찾지 못하면 이번에 복사한 것을 모두 지우고 사유를 돌려줍니다. 폴더는 .meta 를 뺀 파일을 통째로 복사합니다.
        /// </summary>
        public static List<string> ImportExternal(IList<string> absolutePaths, string targetFolder, SpriteSheetCreatedPaths created, out string error)
        {
            error = null;
            List<string> result = new List<string>();
            SpriteSheetCreatedPaths attempt = new SpriteSheetCreatedPaths();
            string folder = EnsureFolder(targetFolder, attempt);
            if (folder == null)
            {
                error = "복사할 폴더는 Assets 안이어야 합니다.";
                return result;
            }

            HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string source in absolutePaths)
                {
                    if (Directory.Exists(source))
                    {
                        string target = MakeUniqueChild(folder, Path.GetFileName(source.TrimEnd('/', '\\')), reserved);
                        attempt.Assets.Add(target);
                        CopyDirectory(source, FileUtil.GetPhysicalPath(target));
                        result.Add(target);
                    }
                    else if (File.Exists(source) && source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        string subfolder = MakeUniqueChild(folder, Path.GetFileNameWithoutExtension(source), reserved);
                        attempt.Assets.Add(subfolder);
                        Directory.CreateDirectory(FileUtil.GetPhysicalPath(subfolder));
                        string target = $"{subfolder}/{Path.GetFileName(source)}";
                        File.Copy(source, FileUtil.GetPhysicalPath(target));
                        string textureName = CopyJsonTexture(source, subfolder);
                        if (textureName == null)
                        {
                            error = $"JSON '{Path.GetFileName(source)}' 의 텍스처를 찾지 못했습니다. 텍스처(meta.image 또는 같은 이름의 PNG)를 함께 두고 다시 놓아 주세요.";
                            break;
                        }

                        //== 복사한 JSON 의 meta.image 를 같은 하위 폴더의 텍스처 이름으로 고쳐, 상대 경로("../tex.png")가 바깥의 같은 이름 텍스처를 가리키지 않게 합니다.
                        PointJsonToTexture(FileUtil.GetPhysicalPath(target), textureName);

                        result.Add(target);
                    }
                    else if (File.Exists(source))
                    {
                        string target = MakeUniqueChild(folder, Path.GetFileName(source), reserved);
                        attempt.Assets.Add(target);
                        File.Copy(source, FileUtil.GetPhysicalPath(target));
                        result.Add(target);
                    }
                }
            }
            catch (Exception exception)
            {
                error = "복사하지 못했습니다: " + exception.Message;
            }

            //== 프로젝트 전체를 새로 고치지 않고 이번에 복사한 파일과 폴더(하위 포함)만 임포트합니다. 실패했을 때 지우는 데도 임포트가 필요합니다.
            foreach (string copied in attempt.Assets)
            {
                AssetDatabase.ImportAsset(copied, ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceSynchronousImport);
            }

            if (error != null)
            {
                attempt.DeleteAll();
                result.Clear();
                return result;
            }

            created.Assets.AddRange(attempt.Assets);
            created.Folders.AddRange(attempt.Folders);
            return result;
        }

        #endregion

        #region Private Helpers

        private static string Validate(SpriteSheetCreateRequest request)
        {
            if (request == null || request.Kind == SpriteSheetSourceKind.None || request.Paths.Count == 0)
            {
                return "원본이 없습니다. 파일을 끌어다 놓으세요.";
            }

            string name = request.Name != null ? request.Name.Trim() : string.Empty;
            if (name.Length == 0)
            {
                return "시트 이름을 적어 주세요.";
            }

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOf('/') >= 0)
            {
                return $"시트 이름 '{name}' 에 파일 이름으로 쓸 수 없는 글자가 있습니다.";
            }

            if (string.IsNullOrEmpty(request.SaveFolder) || (request.SaveFolder != "Assets" && !request.SaveFolder.StartsWith("Assets/", StringComparison.Ordinal)))
            {
                return "저장 폴더는 Assets 안이어야 합니다.";
            }

            foreach (string path in request.Paths)
            {
                bool exists = request.Kind == SpriteSheetSourceKind.Folder ? AssetDatabase.IsValidFolder(path) : File.Exists(FileUtil.GetPhysicalPath(path));
                if (!exists)
                {
                    return $"원본 '{path}' 이 없습니다.";
                }
            }

            if (request.Kind == SpriteSheetSourceKind.Sliced && !SpriteSheetBaker.IsSlicedTexture(request.Paths[0]))
            {
                return $"'{Path.GetFileName(request.Paths[0])}' 은 Sprite Mode 가 Multiple 이 아니거나 나눈 스프라이트가 없습니다. 격자 시트로 바꾸거나 Sprite Editor 에서 나누세요.";
            }

            if (request.Kind == SpriteSheetSourceKind.Images)
            {
                SpriteSheetBakeSettings settings = new SpriteSheetBakeSettings();
                settings.images.AddRange(request.Images);
                string error = SpriteSheetBaker.ValidateImageSources(settings, null);
                if (error != null)
                {
                    return error;
                }

                foreach (SpriteSheetImageSource image in request.Images)
                {
                    if (image.IsGif)
                    {
                        continue;
                    }

                    if (!TryGetImageSize(image.path, out int width, out int height))
                    {
                        return $"'{image.path}' 의 크기를 알 수 없습니다.";
                    }

                    if (!SpriteGridSlicer.TryGetLayout(width, height, image.grid, out _, out _, out _, out _, out string gridError))
                    {
                        return $"'{Path.GetFileName(image.path)}': {gridError}";
                    }
                }
            }

            return null;
        }

        //== 두 원본 칸이 같은 원본을 가리키는지(폴더·JSON·나눈 텍스처 경로, 파일 목록, GIF·격자 경로 목록).
        private static bool SameSource(SpriteSheetSource a, SpriteSheetSource b)
        {
            if (a.sourceFolder != b.sourceFolder || a.importSource != b.importSource || a.slicedTexture != b.slicedTexture)
            {
                return false;
            }

            List<string> filesA = a.sourceFiles ?? new List<string>();
            List<string> filesB = b.sourceFiles ?? new List<string>();
            List<SpriteSheetImageSource> imagesA = a.images ?? new List<SpriteSheetImageSource>();
            List<SpriteSheetImageSource> imagesB = b.images ?? new List<SpriteSheetImageSource>();
            if (filesA.Count != filesB.Count || imagesA.Count != imagesB.Count)
            {
                return false;
            }

            for (int i = 0; i < filesA.Count; i++)
            {
                if (filesA[i] != filesB[i])
                {
                    return false;
                }
            }

            for (int i = 0; i < imagesA.Count; i++)
            {
                if (imagesA[i]?.path != imagesB[i]?.path)
                {
                    return false;
                }
            }

            return true;
        }

        private static SpriteSheetImageSource CopyImageSource(SpriteSheetImageSource image)
        {
            return JsonUtility.FromJson<SpriteSheetImageSource>(JsonUtility.ToJson(image));
        }

        //== 폴더 안 첫 이미지(이름 순). 도트 판단에 씁니다. 없으면 null.
        private static string FindFirstImage(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder))
            {
                return null;
            }

            List<string> paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { folder }))
            {
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            }

            paths.Sort(NaturalStringComparer.Instance);
            return paths.Count > 0 ? paths[0] : null;
        }

        //== 가로로 긴 줄이면 높이 크기의 정사각 칸, 세로로 긴 줄이면 너비 크기의 정사각 칸, 아니면 이미지 전체 한 칸으로 시작합니다.
        private static SpriteSheetGridSettings GuessGrid(string assetPath)
        {
            SpriteSheetGridSettings grid = new SpriteSheetGridSettings { columns = 1, rows = 1, skipEmptyCells = true };
            if (!TryGetImageSize(assetPath, out int width, out int height))
            {
                return grid;
            }

            if (width > height && width % height == 0)
            {
                grid.cellWidth = height;
                grid.cellHeight = height;
                grid.columns = 0;
                grid.rows = 0;
            }
            else if (height > width && height % width == 0)
            {
                grid.cellWidth = width;
                grid.cellHeight = width;
                grid.columns = 0;
                grid.rows = 0;
            }

            return grid;
        }

        private static SpriteClip MakeClip(string name, List<string> frameNames, float fps, bool loop)
        {
            frameNames.Sort(NaturalStringComparer.Instance);
            SpriteClip clip = new SpriteClip { name = name, fps = Mathf.Max(0f, fps), loop = loop };
            foreach (string frameName in frameNames)
            {
                clip.frames.Add(new SpriteClipFrame { frame = frameName, duration = 1f });
            }

            return clip;
        }

        //== 폴더 안에서 겹치지 않는 이름. 이번에 이미 쓴 이름(reserved)과 디스크에 있는 이름을 피합니다.
        private static string MakeUniqueChild(string folder, string fileName, HashSet<string> reserved)
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            string candidate = $"{folder}/{fileName}";
            for (int i = 1; reserved.Contains(candidate) || File.Exists(FileUtil.GetPhysicalPath(candidate)) || Directory.Exists(FileUtil.GetPhysicalPath(candidate)); i++)
            {
                candidate = $"{folder}/{stem} {i}{extension}";
            }

            reserved.Add(candidate);
            return candidate;
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(file, Path.Combine(target, name));
            }

            foreach (string directory in Directory.GetDirectories(source))
            {
                string name = Path.GetFileName(directory);
                if (!name.StartsWith(".", StringComparison.Ordinal))
                {
                    CopyDirectory(directory, Path.Combine(target, name));
                }
            }
        }

        //== JSON 이 가리키는 텍스처(meta.image, JSON 기준 상대 경로 또는 JSON 옆 같은 파일 이름)나 JSON 이름과 같은 PNG 를 찾아 새 하위 폴더에 복사합니다.
        //== 처음 찾은 텍스처의 파일 이름을 돌려주고, 하나도 못 찾으면 null.
        private static string CopyJsonTexture(string jsonPath, string subfolder)
        {
            string directory = Path.GetDirectoryName(jsonPath) ?? string.Empty;
            List<string> candidates = new List<string>();
            try
            {
                if (MiniJson.Parse(File.ReadAllText(jsonPath)) is MiniJson.JsonObject root)
                {
                    string image = root.GetObject("meta")?.GetString("image");
                    if (!string.IsNullOrEmpty(image))
                    {
                        string normalized = image.Replace('\\', '/');
                        candidates.Add(Path.GetFullPath(Path.Combine(directory, normalized)));
                        candidates.Add(Path.Combine(directory, Path.GetFileName(normalized)));
                    }
                }
            }
            catch (Exception)
            {
                //== JSON 을 못 읽어도 같은 이름 PNG 는 찾아 봅니다. 가져오기 단계가 자세한 오류를 알립니다.
            }

            candidates.Add(Path.Combine(directory, Path.GetFileNameWithoutExtension(jsonPath) + ".png"));
            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                string fileName = Path.GetFileName(candidate);
                File.Copy(candidate, FileUtil.GetPhysicalPath($"{subfolder}/{fileName}"), true);
                return fileName;
            }

            return null;
        }

        //== JSON 글의 meta 안 "image" 값을 파일 이름으로 바꿉니다. meta 나 image 가 없으면 그대로 둡니다(가져오기는 JSON 이름과 같은 PNG 도 찾음).
        private static void PointJsonToTexture(string physicalJsonPath, string textureName)
        {
            string text = File.ReadAllText(physicalJsonPath);
            int meta = text.IndexOf("\"meta\"", StringComparison.Ordinal);
            if (meta < 0)
            {
                return;
            }

            Match match = new Regex("\"image\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"").Match(text, meta);
            if (!match.Success)
            {
                return;
            }

            string replaced = text.Substring(0, match.Index) + "\"image\": \"" + textureName.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" + text.Substring(match.Index + match.Length);
            File.WriteAllText(physicalJsonPath, replaced, new System.Text.UTF8Encoding(false));
        }

        #endregion
    }
}
