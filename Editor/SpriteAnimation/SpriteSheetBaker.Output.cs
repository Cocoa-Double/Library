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
    //== 굽기 결과 쓰기: 중복 제거, 페이지, 스프라이트, 프레임 목록, 나눈 텍스처 동기화.
    public static partial class SpriteSheetBaker
    {
        #region Private Helpers - Pack

        //== 크기, 피벗 위치, 픽셀이 모두 같은 이미지는 하나로 합칩니다. 해시가 같아도 실제 픽셀을 비교해 확인합니다.
        private static List<Unique> Deduplicate(List<Source> sources, bool removeDuplicates)
        {
            List<Unique> uniques = new List<Unique>(sources.Count);
            Dictionary<ulong, List<Unique>> byHash = new Dictionary<ulong, List<Unique>>();
            foreach (Source source in sources)
            {
                Vector2 pivotInTrim = source.PivotPixel - new Vector2(source.TrimX, source.TrimY);
                ulong hash = PixelOps.Hash(source.Pixels, source.Width, source.Height, pivotInTrim);
                Unique match = null;
                if (removeDuplicates && byHash.TryGetValue(hash, out List<Unique> candidates))
                {
                    foreach (Unique candidate in candidates)
                    {
                        if (candidate.Width == source.Width && candidate.Height == source.Height && candidate.Pivot == pivotInTrim && PixelOps.SamePixels(candidate.Pixels, source.Pixels))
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
                        Pivot = pivotInTrim,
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

        private static List<Texture2D> WritePages(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Vector2Int> pageSizes, int extrude, SpriteSheetBakeSettings settings, Report report)
        {
            string stamp = GeneratedPages.GetSheetStamp(sheet);
            string directory = Path.GetDirectoryName(sheetPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(sheetPath);
            List<string> pagePaths = new List<string>();

            for (int page = 0; page < pageSizes.Count; page++)
            {
                Progress.Show($"텍스처 쓰는 중 {page + 1}/{pageSizes.Count}", 0.7f + 0.2f * page / pageSizes.Count);
                Vector2Int size = pageSizes[page];
                Color32[] pixels = AtlasPacker.RenderPage(uniques, page, size, extrude);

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
                bool isNew = GeneratedPages.WritePng(pagePath, pixels, size);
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
            string userData = GeneratedPages.GetStamp(path);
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
        private static bool IsUserTexture(SpriteSheetAsset sheet, string path)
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
        private static void RemoveUserTexturesFromPages(SpriteSheetAsset sheet)
        {
            for (int i = sheet.Pages.Count - 1; i >= 0; i--)
            {
                Texture2D page = sheet.Pages[i];
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (string.IsNullOrEmpty(pagePath))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(GeneratedPages.GetStamp(pagePath)) && IsUserTexture(sheet, pagePath))
                {
                    sheet.Pages.RemoveAt(i);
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

            TextureImporterEdit.EnsureNoResample(importer, ref changed);
            TextureImporterEdit.Set(ref changed, importer.filterMode, settings.filterMode, value => importer.filterMode = value);
            TextureImporterEdit.Set(ref changed, importer.isReadable, false, value => importer.isReadable = value);

            //== 최대 크기가 텍스처보다 작으면 줄어들어 프레임 좌표가 어긋나므로 기본값과 플랫폼별 설정 모두 충분히 키웁니다.
            TextureImporterEdit.EnsureMaxSize(importer, Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y)), ref changed);
            if (userData != null)
            {
                TextureImporterEdit.Set(ref changed, importer.userData, userData, value => importer.userData = value);
            }

            return changed;
        }

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다.
        private static void UpdateSprites(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, SpriteSheetBakeSettings settings)
        {
            SubAssetSpriteWriter writer = new SubAssetSpriteWriter(sheet, sheetPath);
            float pixelsPerUnit = settings.pixelsPerUnit > 0f ? settings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                unique.Sprite = writer.Place(pages[unique.Page], unique.GetSpriteRect(extrude), unique.GetNormalizedPivot(), pixelsPerUnit, unique.Name);
            }

            writer.DeleteUnused();
        }

        //== 프레임 목록을 이름 순으로 다시 만들고, 이름이 같은 예전 프레임의 기준점을 옮깁니다. 다른 에셋(타임라인)이 넣은 프레임은 뒤에 그대로 둡니다.
        private static void UpdateFrames(SpriteSheetAsset sheet, List<Unique> uniques, Report report)
        {
            List<SpriteFrame> external = TakeExternalFrames(sheet);
            Dictionary<string, SpriteFrame> previous = CollectPreviousFrames(sheet, external);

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

        /// <summary>다시 만들기 전 프레임을 이름으로 모읍니다(같은 이름이면 앞의 것, 바깥 프레임 제외). 같은 이름의 새 프레임이 기준점을 이어받는 데 씁니다.</summary>
        internal static Dictionary<string, SpriteFrame> CollectPreviousFrames(SpriteSheetAsset sheet, List<SpriteFrame> external)
        {
            HashSet<SpriteFrame> externalSet = new HashSet<SpriteFrame>(external);
            Dictionary<string, SpriteFrame> previous = new Dictionary<string, SpriteFrame>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && !string.IsNullOrEmpty(frame.name) && !previous.ContainsKey(frame.name) && !externalSet.Contains(frame))
                {
                    previous.Add(frame.name, frame);
                }
            }

            return previous;
        }

        /// <summary>
        /// 이 시트의 원본에서 나온 스프라이트인지. 시트 에셋의 하위 에셋이면 그렇고, 이미 나눈 텍스처를 쓰는 시트는 그 원본 텍스처의 스프라이트도 그렇습니다.
        /// 그 밖의 에셋(타임라인 에셋 등)에 든 스프라이트는 바깥 프레임입니다(폴더·JSON·이미지 시트는 예전과 같음).
        /// </summary>
        private static bool IsPrimarySprite(SpriteSheetAsset sheet, Sprite sprite)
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
            Dictionary<string, SpriteFrame> previous = CollectPreviousFrames(sheet, external);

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
    }
}
