using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 끌어 놓은 경로에서 만들 수 있는 시트 종류 알아보기.
    public static partial class SpriteSheetCreator
    {
        #region Public API - Detect

        /// <summary>Unity 가 텍스처로 읽는 이미지(GIF 제외)인지.</summary>
        private static bool IsImagePath(string path)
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
        private static SpriteSheetImageSource CreateImageSource(string path, ICollection<string> used)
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
    }
}
