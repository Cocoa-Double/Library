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
    //== 원본 읽기: 파일·GIF·격자 픽셀, 읽기 캐시, 잘라 내기, 피벗.
    public static partial class SpriteSheetBaker
    {
        #region Private Helpers - Read Files

        //== 파일마다 읽어 잘라 냅니다. 이름은 nameOf 로 정합니다.
        private static List<Source> ReadFileSources(List<string> paths, Func<string, string> nameOf, SpriteSheetBakeSettings settings, Report report)
        {
            List<Source> sources = new List<Source>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                Progress.Show($"이미지 읽는 중 {i + 1}/{paths.Count}", (float)i / paths.Count * 0.5f);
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
            SourceCacheOrder.Remove(read.OrderNode);
            SourceCacheOrder.AddLast(read.OrderNode);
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
            read.OrderNode = SourceCacheOrder.AddLast(key);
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

        //== 픽셀(Unity 순서)로 원본 하나를 만들고 투명 가장자리를 잘라 냅니다. pivot 은 원본 이미지 기준 비율입니다.
        private static Source MakeSource(string path, string name, Color32[] pixels, int width, int height, Vector2 pivot, SpriteSheetBakeSettings settings)
        {
            Source source = new Source
            {
                Path = path,
                Name = name,
                PivotPixel = Vector2.Scale(pivot, new Vector2(width, height)),
            };

            //== 알파가 기준보다 큰 픽셀을 감싸는 가장 작은 사각형으로 자릅니다. 완전히 투명하면 피벗 자리의 1x1 로 남깁니다.
            RectInt bounds = new RectInt(0, 0, width, height);
            if (settings.trim && !PixelOps.TryFindOpaqueBounds(pixels, width, height, Mathf.Clamp(settings.alphaThreshold, 0, 254), out bounds))
            {
                bounds = new RectInt(Mathf.Clamp(Mathf.RoundToInt(source.PivotPixel.x), 0, width - 1), Mathf.Clamp(Mathf.RoundToInt(source.PivotPixel.y), 0, height - 1), 1, 1);
            }

            //== 잘라 낸 뒤 남은 투명 픽셀의 색은 지워 압축과 필터링에서 테두리 색이 번지지 않게 합니다.
            Color32[] trimmed = PixelOps.CopyRect(pixels, width, bounds);
            PixelOps.ClearTransparentRgb(trimmed);

            source.Pixels = trimmed;
            source.Width = bounds.width;
            source.Height = bounds.height;
            source.TrimX = bounds.x;
            source.TrimY = bounds.y;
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

        #region Private Helpers - Read GIF And Grid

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

        #endregion
    }
}
