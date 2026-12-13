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
    /// </remarks>
    public static class SpriteSheetBaker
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

        private static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL", "Server" };

        private static readonly HashSet<string> DirectReadExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };

        #endregion

        #region Public API

        /// <summary>설정의 폴더에서 프레임 이미지 경로를 찾아 프레임 이름 순서로 돌려줍니다. 이 시트가 구운 텍스처는 뺍니다.</summary>
        public static List<string> FindSourceImages(SpriteSheetAsset sheet)
        {
            List<string> result = new List<string>();
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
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
                //== 타임라인 에셋이 구운 텍스처도 원본이 아니므로 뺍니다.
                if (!seen.Add(path) || ownPages.Contains(path) || !path.StartsWith(folder + "/", StringComparison.Ordinal) || SpriteTimelineBaker.IsTimelinePage(path))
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

        /// <summary>원본 파일, 원본 임포트 설정, 굽기 설정을 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet)
        {
            if (IsImported(sheet))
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
            builder.Append(JsonUtility.ToJson(sheet.BakeSettings));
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
            //== JSON 에서 가져온 시트는 다시 가져옵니다.
            if (IsImported(sheet))
            {
                return SpriteSheetImporter.Import(sheet);
            }

            Report report = new Report();
            try
            {
                BakeCore(sheet, report);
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

            //== 이 시트에 결과를 넣는 타임라인을 다시 굽습니다. 실패해도 시트 굽기는 성공으로 둡니다.
            if (report.Success)
            {
                SpriteTimelineBaker.RebakeTimelinesFor(sheet, report);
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
            string folder = NormalizeFolder(settings.sourceFolder);
            if (folder == null || !AssetDatabase.IsValidFolder(folder))
            {
                report.Error = "원본 폴더가 없습니다. Source Folder 를 지정하세요.";
                return;
            }

            List<string> paths = FindSourceImages(sheet);
            if (paths.Count == 0)
            {
                report.Error = $"'{folder}' 에 이미지가 없습니다.";
                return;
            }

            //== 1. 원본 읽기와 잘라 내기
            List<Source> sources = new List<Source>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                EditorUtility.DisplayProgressBar("스프라이트 시트 굽기", $"이미지 읽는 중 {i + 1}/{paths.Count}", (float)i / paths.Count * 0.5f);
                Source source = ReadSource(paths[i], folder, settings, report);
                if (source != null)
                {
                    sources.Add(source);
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

            EditorUtility.DisplayProgressBar("스프라이트 시트 굽기", "배치 중", 0.6f);
            List<Vector2Int> pageSizes = Pack(uniques, extrude, padding, maxSize, settings.powerOfTwo);

            //== 4. 텍스처 쓰기
            List<Texture2D> pages = WritePages(sheet, sheetPath, uniques, pageSizes, extrude, settings, report);

            //== 5. 스프라이트와 프레임 목록
            EditorUtility.DisplayProgressBar("스프라이트 시트 굽기", "스프라이트 만드는 중", 0.9f);
            UpdateSprites(sheet, sheetPath, uniques, pages, extrude, settings);
            UpdateFrames(sheet, uniques, report);

            sheet.Pages.Clear();
            sheet.Pages.AddRange(pages);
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

        private static Source ReadSource(string path, string folder, SpriteSheetBakeSettings settings, Report report)
        {
            Color32[] pixels = ReadPixels(path, out int width, out int height, report);
            if (pixels == null)
            {
                return null;
            }

            Source source = new Source
            {
                Path = path,
                Name = GetFrameName(folder, path, settings.includeSubfolders),
                PivotPixel = Vector2.Scale(GetPivot(path, settings), new Vector2(width, height)),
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
                foreach (Vector2Int candidate in candidates)
                {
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
            string directory = Path.GetDirectoryName(sheetPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(sheetPath);
            List<string> pagePaths = new List<string>();

            for (int page = 0; page < pageSizes.Count; page++)
            {
                EditorUtility.DisplayProgressBar("스프라이트 시트 굽기", $"텍스처 쓰는 중 {page + 1}/{pageSizes.Count}", 0.7f + 0.2f * page / pageSizes.Count);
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
                //== 이 시트가 구운 텍스처(시트이름_번호)만 덮어씁니다. JSON 에서 가져온 원본 텍스처 등 다른 파일은 건드리지 않습니다.
                Texture2D existing = page < sheet.Pages.Count ? sheet.Pages[page] : null;
                if (existing != null && !IsOwnPage(AssetDatabase.GetAssetPath(existing), directory, baseName))
                {
                    existing = null;
                }

                string pagePath = existing != null ? AssetDatabase.GetAssetPath(existing) : $"{directory}/{baseName}_{page}.png";

                //== 이 시트의 텍스처가 아닌 같은 이름의 파일이 이미 있으면 덮어쓰지 않고 다른 이름을 씁니다.
                if (existing == null && File.Exists(FileUtil.GetPhysicalPath(pagePath)))
                {
                    pagePath = AssetDatabase.GenerateUniqueAssetPath(pagePath);
                }

                bool isNew = !File.Exists(FileUtil.GetPhysicalPath(pagePath));

                Texture2D texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false);
                try
                {
                    texture.SetPixels32(pixels);
                    texture.Apply();
                    File.WriteAllBytes(FileUtil.GetPhysicalPath(pagePath), texture.EncodeToPNG());
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                }

                AssetDatabase.ImportAsset(pagePath, ImportAssetOptions.ForceSynchronousImport);
                ConfigureImporter(pagePath, size, settings, isNew);
                pagePaths.Add(pagePath);
            }

            //== 장 수가 줄었으면 이 시트가 만든 남는 텍스처를 지웁니다. 이름 규칙이 맞는 파일만 지웁니다.
            for (int page = pageSizes.Count; page < sheet.Pages.Count; page++)
            {
                Texture2D old = sheet.Pages[page];
                string oldPath = old != null ? AssetDatabase.GetAssetPath(old) : null;
                if (!string.IsNullOrEmpty(oldPath) && IsOwnPage(oldPath, directory, baseName) && !pagePaths.Contains(oldPath))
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

        //== 이 시트가 구운 텍스처인지. 시트와 같은 폴더의 "시트이름_숫자" 만 해당합니다. JSON 에서 가져온 원본 텍스처 등은 덮어쓰거나 지우지 않습니다.
        private static bool IsOwnPage(string path, string directory, string baseName)
        {
            return Path.GetDirectoryName(path)?.Replace('\\', '/') == directory
                && Regex.IsMatch(Path.GetFileNameWithoutExtension(path), "^" + Regex.Escape(baseName) + @"_\d+$");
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
            if (!(AssetImporter.GetAtPath(pagePath) is TextureImporter importer))
            {
                return;
            }

            //== 바뀐 설정이 있을 때만 다시 임포트하도록 값이 다를 때만 쓰고 표시합니다.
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

            if (changed)
            {
                importer.SaveAndReimport();
            }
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

        /// <summary>스프라이트가 시트가 아닌 다른 에셋(타임라인 에셋)에 들어 있는 프레임. 시트를 다시 굽거나 가져와도 남깁니다.</summary>
        internal static List<SpriteFrame> TakeExternalFrames(SpriteSheetAsset sheet)
        {
            List<SpriteFrame> external = new List<SpriteFrame>();
            string sheetPath = AssetDatabase.GetAssetPath(sheet);
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame == null || frame.sprite == null || string.IsNullOrEmpty(frame.name))
                {
                    continue;
                }

                string spritePath = AssetDatabase.GetAssetPath(frame.sprite);
                if (!string.IsNullOrEmpty(spritePath) && spritePath != sheetPath)
                {
                    external.Add(frame);
                }
            }

            return external;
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
