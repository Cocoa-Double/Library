using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 변형 굽기의 픽셀 읽기, 덧붙임 텍스처 배치, 텍스처·스프라이트 쓰기.
    public static partial class SpriteSheetVariantBaker
    {
        #region Private Helpers - Pixels

        //== 원본 텍스처 파일의 픽셀(왼쪽 아래 행부터). 임포트 크기와 다르면 스프라이트 좌표가 어긋나므로 굽지 않습니다.
        private static TexturePixels GetTexturePixels(Dictionary<string, TexturePixels> cache, string path, Texture2D texture, SpriteSheetBaker.Report report)
        {
            if (cache.TryGetValue(path, out TexturePixels found))
            {
                return found;
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, report);
            if (pixels == null)
            {
                throw new SpriteBakeException($"텍스처 '{path}' 를 읽을 수 없습니다.");
            }

            if (width != texture.width || height != texture.height)
            {
                throw new SpriteBakeException($"텍스처 '{path}' 의 원본 크기({width}x{height})가 임포트된 크기({texture.width}x{texture.height})와 다릅니다. 임포트 최대 크기를 원본보다 크게 하세요.");
            }

            found = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            cache.Add(path, found);
            return found;
        }

        //== 미리보기용. 같은 텍스처를 계속 읽지 않도록 의존 해시가 같으면 지난 결과를 씁니다.
        //== 들고 있는 픽셀이 PreviewCacheMaxPixels(Color32 4 바이트, 약 192 MB)를 넘으면 가장 오래 쓰지 않은 텍스처부터 버립니다. 여러 장짜리 큰 시트도 장을 오갈 때마다 다시 읽지 않게 합니다.
        private sealed class PreviewEntry
        {
            public string Path;
            public Hash128 Hash;
            public TexturePixels Pixels;
        }

        private static readonly Dictionary<string, LinkedListNode<PreviewEntry>> PreviewCache = new Dictionary<string, LinkedListNode<PreviewEntry>>(StringComparer.Ordinal);
        private static readonly LinkedList<PreviewEntry> PreviewCacheOrder = new LinkedList<PreviewEntry>();
        private const long PreviewCacheMaxPixels = 48L * 1024 * 1024;
        private static long _previewCachePixels;

        private static TexturePixels ReadPreviewTexture(string path, Texture2D texture)
        {
            Hash128 hash = AssetDatabase.GetAssetDependencyHash(path);
            if (PreviewCache.TryGetValue(path, out LinkedListNode<PreviewEntry> cached) && cached.Value.Hash == hash)
            {
                //== 가장 최근에 쓴 것으로 앞에 둡니다.
                PreviewCacheOrder.Remove(cached);
                PreviewCacheOrder.AddFirst(cached);
                return cached.Value.Pixels;
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, new SpriteSheetBaker.Report());
            if (pixels == null || width != texture.width || height != texture.height)
            {
                return null;
            }

            TexturePixels result = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            if (cached != null)
            {
                RemovePreviewEntry(cached);
            }

            //== 새 텍스처 하나가 상한보다 커도 그것만은 들고 있습니다.
            while (PreviewCacheOrder.Last != null && _previewCachePixels + pixels.Length > PreviewCacheMaxPixels)
            {
                RemovePreviewEntry(PreviewCacheOrder.Last);
            }

            LinkedListNode<PreviewEntry> node = PreviewCacheOrder.AddFirst(new PreviewEntry { Path = path, Hash = hash, Pixels = result });
            PreviewCache[path] = node;
            _previewCachePixels += pixels.Length;
            return result;
        }

        private static void RemovePreviewEntry(LinkedListNode<PreviewEntry> node)
        {
            PreviewCacheOrder.Remove(node);
            PreviewCache.Remove(node.Value.Path);
            _previewCachePixels -= node.Value.Pixels.Pixels.Length;
        }

        private static bool TryGetRect(Sprite sprite, TexturePixels texture, out RectInt rect)
        {
            Rect source = sprite.rect;
            rect = new RectInt(Mathf.RoundToInt(source.x), Mathf.RoundToInt(source.y), Mathf.Max(1, Mathf.RoundToInt(source.width)), Mathf.Max(1, Mathf.RoundToInt(source.height)));
            return rect.x >= 0 && rect.y >= 0 && rect.xMax <= texture.Width && rect.yMax <= texture.Height;
        }

        //== 덧붙임 그림을 높이 순으로 줄 쌓기(shelf)로 놓습니다. 그림 사이에 1 픽셀 띄웁니다. 한 장에 넘치면 다음 장을 씁니다.
        private static void PackOverflows(List<Overflow> overflows, List<PageBuild> builds)
        {
            overflows.Sort((a, b) => b.Height.CompareTo(a.Height));
            int index = 0;
            while (index < overflows.Count)
            {
                int width = 0;
                long area = 0;
                for (int i = index; i < overflows.Count; i++)
                {
                    width = Mathf.Max(width, overflows[i].Width + 1);
                    area += (long)(overflows[i].Width + 1) * (overflows[i].Height + 1);
                }

                width = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(width, (int)Math.Ceiling(Math.Sqrt(area)))), 64, MaxOverflowSize);
                int x = 0;
                int y = 0;
                int rowHeight = 0;
                int start = index;
                List<RectInt> cells = new List<RectInt>();
                while (index < overflows.Count)
                {
                    Overflow item = overflows[index];
                    if (item.Width > width || item.Height > MaxOverflowSize)
                    {
                        throw new SpriteBakeException($"덧붙임 그림 '{item.Slot.SpriteName}' ({item.Width}x{item.Height}) 가 너무 큽니다.");
                    }

                    if (x + item.Width > width)
                    {
                        x = 0;
                        y += rowHeight + 1;
                        rowHeight = 0;
                    }

                    if (y + item.Height > MaxOverflowSize)
                    {
                        break;
                    }

                    cells.Add(new RectInt(x, y, item.Width, item.Height));
                    x += item.Width + 1;
                    rowHeight = Mathf.Max(rowHeight, item.Height);
                    index++;
                }

                int height = Mathf.Clamp(Mathf.NextPowerOfTwo(y + rowHeight), 64, MaxOverflowSize);
                PageBuild page = new PageBuild { Source = builds[overflows[start].Slot.Page].Source, SourcePath = builds[overflows[start].Slot.Page].SourcePath, Width = width, Height = height, Pixels = new Color32[width * height] };
                int pageIndex = builds.Count;
                builds.Add(page);
                for (int i = 0; i < cells.Count; i++)
                {
                    Slot slot = overflows[start + i].Slot;
                    slot.Page = pageIndex;
                    slot.Rect = cells[i];
                    PixelOps.Blit(page.Pixels, width, cells[i].x, cells[i].y, slot.Pixels, cells[i].width, cells[i].height);
                }
            }
        }

        //== 하위 에셋 스프라이트는 이름으로 재사용하므로 이 굽기 안에서 이름이 겹치지 않게 "#번호" 를 붙입니다. 순서가 같으면 다음 굽기도 같은 이름이 나옵니다.
        private static string MakeSpriteName(string spriteName, HashSet<string> taken)
        {
            string name = string.IsNullOrEmpty(spriteName) ? "frame" : spriteName.Replace('/', '.');
            string candidate = name;
            for (int index = 1; !taken.Add(candidate); index++)
            {
                candidate = name + "#" + index.ToString(CultureInfo.InvariantCulture);
            }

            return candidate;
        }

        #endregion

        #region Private Helpers - Assets

        private static List<Texture2D> WritePages(SpriteSheetVariantAsset variant, string variantPath, string guid, List<PageBuild> builds)
        {
            string stamp = GeneratedPages.VariantStampPrefix + guid;
            List<Vector2Int> sizes = builds.ConvertAll(build => new Vector2Int(build.Width, build.Height));
            return GeneratedPages.WriteOwned(variant.Pages, variantPath, stamp, sizes,
                page => builds[page].Pixels,
                (page, pagePath, isNew) => ConfigureLikeSource(pagePath, builds[page].SourcePath, sizes[page], stamp, isNew));
        }

        //== 결과 텍스처의 임포트 설정을 원본 텍스처와 같게 맞춥니다. 프레임 좌표에 필요한 것(밉맵 끔, 크기 줄이지 않음, 늘이지 않음)은 언제나 강제합니다.
        private static void ConfigureLikeSource(string pagePath, string sourcePath, Vector2Int size, string stamp, bool isNew)
        {
            if (!(AssetImporter.GetAtPath(pagePath) is TextureImporter importer))
            {
                return;
            }

            TextureImporter source = AssetImporter.GetAtPath(sourcePath) as TextureImporter;
            bool changed = isNew;
            if (isNew)
            {
                importer.textureType = TextureImporterType.Default;
            }

            if (source != null)
            {
                TextureImporterEdit.Set(ref changed, importer.filterMode, source.filterMode, value => importer.filterMode = value);
                TextureImporterEdit.Set(ref changed, importer.textureCompression, source.textureCompression, value => importer.textureCompression = value);
                TextureImporterEdit.Set(ref changed, importer.crunchedCompression, source.crunchedCompression, value => importer.crunchedCompression = value);
                TextureImporterEdit.Set(ref changed, importer.compressionQuality, source.compressionQuality, value => importer.compressionQuality = value);
                TextureImporterEdit.Set(ref changed, importer.sRGBTexture, source.sRGBTexture, value => importer.sRGBTexture = value);
                TextureImporterEdit.Set(ref changed, importer.alphaIsTransparency, source.alphaIsTransparency, value => importer.alphaIsTransparency = value);
            }
            else if (isNew)
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.alphaIsTransparency = true;
            }

            TextureImporterEdit.EnsureNoResample(importer, ref changed);
            TextureImporterEdit.Set(ref changed, importer.isReadable, false, value => importer.isReadable = value);

            int required = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y));
            TextureImporterEdit.Set(ref changed, importer.maxTextureSize, Mathf.Max(required, source != null ? source.maxTextureSize : required), value => importer.maxTextureSize = value);

            //== 플랫폼별 덮어쓰기(형식, 압축)도 원본과 같게 하되, 최대 크기는 줄어들지 않게 키웁니다.
            foreach (string platform in TextureImporterEdit.PlatformNames)
            {
                TextureImporterPlatformSettings current = importer.GetPlatformTextureSettings(platform);
                TextureImporterPlatformSettings wanted = source != null ? source.GetPlatformTextureSettings(platform) : current;
                if (!wanted.overridden && !current.overridden)
                {
                    continue;
                }

                if (current.overridden != wanted.overridden || current.format != wanted.format || current.textureCompression != wanted.textureCompression
                    || current.compressionQuality != wanted.compressionQuality || current.crunchedCompression != wanted.crunchedCompression || current.maxTextureSize < required)
                {
                    current.overridden = wanted.overridden;
                    current.format = wanted.format;
                    current.textureCompression = wanted.textureCompression;
                    current.compressionQuality = wanted.compressionQuality;
                    current.crunchedCompression = wanted.crunchedCompression;
                    current.maxTextureSize = Mathf.Max(required, wanted.maxTextureSize);
                    importer.SetPlatformTextureSettings(current);
                    changed = true;
                }
            }

            TextureImporterEdit.Set(ref changed, importer.userData, stamp, value => importer.userData = value);
            TextureImporterEdit.SaveIfChanged(importer, changed);
        }

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다. 이번에 쓰지 않은 것은 지웁니다.
        private static void UpdateSprites(SpriteSheetVariantAsset variant, string variantPath, List<Slot> slots, List<Texture2D> pages)
        {
            //== 스프라이트 이름(SpriteName)은 MakeSpriteName 이 이미 '/' 를 바꾼 것이라 그대로 씁니다.
            SubAssetSpriteWriter writer = new SubAssetSpriteWriter(variant, variantPath);
            foreach (Slot slot in slots)
            {
                Rect rect = new Rect(slot.Rect.x, slot.Rect.y, slot.Rect.width, slot.Rect.height);
                Vector2 pivot = new Vector2(slot.Pivot.x / slot.Rect.width, slot.Pivot.y / slot.Rect.height);
                slot.Sprite = writer.Place(pages[slot.Page], rect, pivot, slot.PixelsPerUnit > 0f ? slot.PixelsPerUnit : 100f, slot.SpriteName, slot.Border);
            }

            writer.DeleteUnused();
        }

        private static string FormatFloat(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
