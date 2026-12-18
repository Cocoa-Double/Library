using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트 하나에 여러 원본을 합쳐 굽는 부분입니다. 첫 원본(굽기 설정의 원본 칸)과 추가 원본(extraSources)을 차례로 읽어 한 시트로 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 원본 종류마다: 폴더·파일 목록·GIF·격자는 예전처럼 잘라 내기·중복 제거 뒤 모두 함께 이 시트의 텍스처에 배치합니다(원본끼리 텍스처를 함께 씀).
    /// JSON 은 다시 배치하지 않고 JSON 마다의 텍스처를 그대로 시트의 페이지로 더하며(Multipack 이면 함께 내보낸 JSON 의 텍스처도), 이미 나눈 텍스처는 그 스프라이트를 그대로 씁니다.
    /// 시트의 페이지는 이 시트가 구운 텍스처가 앞, JSON 텍스처가 뒤입니다. 피벗·PPU·배치·도트 같은 공통 설정은 시트 설정 하나를 모든 원본에 씁니다.
    /// </para>
    /// <para>
    /// 프레임 순서는 원본 순서이고, 원본 안에서는 그 종류의 예전 순서(폴더·파일은 이름 순, JSON 은 문서 순, 나눈 텍스처는 스프라이트 이름 순)입니다.
    /// 프레임 이름이나 원본이 만드는 애니메이션 이름(JSON 태그, GIF·격자)이 원본끼리 겹치면 굽지 않고 어느 원본끼리 겹치는지 알립니다.
    /// </para>
    /// <para>
    /// 애니메이션 기록은 원본마다 따로 둡니다(첫 원본은 굽기 설정의 generatedClips·importedClips, 추가 원본은 그 항목의 기록).
    /// JSON 태그는 그 JSON 의 프레임 번호 기준이고, 사라진 애니메이션은 "전에 어느 원본이 만들었고 이번에는 아무 원본도 만들지 않은" 이름만 지웁니다.
    /// 그래서 한 원본의 태그가 사라져도 다른 원본의 애니메이션은 지우지 않습니다. 타임라인이 소유한 애니메이션과 직접 만든 애니메이션은 지우지 않습니다.
    /// </para>
    /// <para>
    /// 요약 값은 설정 요약(추가 원본 칸 포함) 뒤에 원본마다의 파일과 의존 해시, JSON 텍스처의 의존 해시를 붙인 것입니다. 추가 원본이 없으면 예전 요약을 그대로 씁니다.
    /// </para>
    /// </remarks>
    public static partial class SpriteSheetBaker
    {
        #region Nested Types

        //== 원본 하나를 굽기 쪽에서 보는 모습. 원본 칸이 그 원본의 것인 설정을 들고 있어, 예전 한 원본용 함수들을 그대로 씁니다.
        private sealed class SourceView
        {
            public int Index;
            public string Label;
            public SpriteSheetSourceKind Kind;

            //== 첫 원본이면 시트 설정 그대로, 추가 원본이면 시트 설정을 복사해 원본 칸과 기록만 그 원본의 것으로 바꾼 설정.
            public SpriteSheetBakeSettings Settings;

            //== 추가 원본이면 그 항목, 첫 원본이면 null.
            public SpriteSheetSource Entry;

            public readonly List<string> Paths = new List<string>();
            public readonly List<Source> Packed = new List<Source>();
            public readonly List<ImageResult> Generated = new List<ImageResult>();
            public SpriteSheetImporter.JsonSource Json;
            public List<Sprite> Sliced;
            public readonly List<string> FrameNames = new List<string>();
            public readonly List<string> ClipNames = new List<string>();
            public List<string> Imported = new List<string>();
        }

        //== 요약용 추가 원본. 굽기 도구가 채우는 기록 칸은 넣지 않습니다.
        [Serializable]
        private sealed class SourceSignature
        {
            public string sourceFolder;
            public bool includeSubfolders;
            public List<string> sourceFiles;
            public List<ExtendedImage> images;
            public string slicedTexture;
            public string importSource;
        }

        [Serializable]
        private sealed class SourcesSignature
        {
            public List<SourceSignature> items = new List<SourceSignature>();
        }

        #endregion

        #region Public API - Sources

        /// <summary>비어 있지 않은 추가 원본이 있는지.</summary>
        public static bool HasExtraSources(SpriteSheetBakeSettings settings)
        {
            if (settings?.extraSources == null)
            {
                return false;
            }

            foreach (SpriteSheetSource source in settings.extraSources)
            {
                if (source != null && !source.IsEmpty)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 이 시트를 여러 원본 굽기로 구워야 하는지. 비어 있지 않은 추가 원본이 있거나, 첫 원본이 TexturePacker Multipack JSON 이면 그렇습니다(JSON 을 읽어 확인).
        /// </summary>
        public static bool ShouldBakeAsSources(SpriteSheetAsset sheet)
        {
            if (sheet == null)
            {
                return false;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            return HasExtraSources(settings) || (GetSourceKind(settings) == SpriteSheetSourceKind.Json && SpriteSheetImporter.HasRelatedPacks(settings.importSource));
        }

        /// <summary>
        /// 원본들(첫 원본과 추가 원본)을 한 시트로 합쳐 굽습니다. 진행 표시줄을 띄우고, 성공하면 이 시트에 기대는 타임라인과 변형 에셋을 이어서 다시 굽습니다.
        /// 보통은 Bake(또는 Import)가 알아서 부릅니다.
        /// </summary>
        public static Report BakeSources(SpriteSheetAsset sheet)
        {
            Report report = new Report();
            _lastProgressTime = 0d;
            try
            {
                BakeSourcesCore(sheet, report);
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

            if (report.Success)
            {
                SpriteSheetRebakeChain.RebakeAfter(sheet, report, true);
            }

            return report;
        }

        /// <summary>
        /// 원본 칸(첫 원본 또는 추가 원본)의 종류. 시트 설정의 GetSourceKind 와 같은 순서(JSON, 나눈 텍스처, 파일 목록, 폴더, GIF·격자)로 봅니다.
        /// </summary>
        public static SpriteSheetSourceKind GetSourceKind(SpriteSheetSource source)
        {
            if (source == null)
            {
                return SpriteSheetSourceKind.None;
            }

            if (!string.IsNullOrEmpty(source.importSource))
            {
                return SpriteSheetSourceKind.Json;
            }

            if (!string.IsNullOrEmpty(source.slicedTexture))
            {
                return SpriteSheetSourceKind.Sliced;
            }

            if (source.sourceFiles != null && source.sourceFiles.Count > 0)
            {
                return SpriteSheetSourceKind.Files;
            }

            if (!string.IsNullOrEmpty(source.sourceFolder))
            {
                return SpriteSheetSourceKind.Folder;
            }

            return source.images != null && source.images.Count > 0 ? SpriteSheetSourceKind.Images : SpriteSheetSourceKind.None;
        }

        /// <summary>원본 칸의 짧은 설명(종류와 대표 경로). 화면과 오류 안내에 씁니다.</summary>
        public static string DescribeSource(SpriteSheetSource source)
        {
            switch (GetSourceKind(source))
            {
                case SpriteSheetSourceKind.Json:
                    return $"JSON '{Path.GetFileName(source.importSource)}'";
                case SpriteSheetSourceKind.Sliced:
                    return $"나눈 텍스처 '{Path.GetFileName(source.slicedTexture)}'";
                case SpriteSheetSourceKind.Files:
                    return $"이미지 {source.sourceFiles.Count} 장";
                case SpriteSheetSourceKind.Folder:
                    return $"폴더 '{source.sourceFolder}'";
                case SpriteSheetSourceKind.Images:
                    return $"GIF·격자 {source.images.Count} 개";
                default:
                    return "(비어 있음)";
            }
        }

        /// <summary>
        /// 추가 원본 가운데 찾을 수 없는 파일·폴더가 있으면 그 이유, 없으면 null. 굽기가 같은 이유로 멈추는 경우만 봅니다(파일 목록은 하나라도 있으면 괜찮음).
        /// </summary>
        public static string FindMissingExtraSource(SpriteSheetAsset sheet)
        {
            List<SpriteSheetSource> extras = sheet != null ? sheet.BakeSettings.extraSources : null;
            if (extras == null)
            {
                return null;
            }

            for (int i = 0; i < extras.Count; i++)
            {
                SpriteSheetSource source = extras[i];
                string label = $"원본 {i + 2}";
                switch (GetSourceKind(source))
                {
                    case SpriteSheetSourceKind.Json:
                        if (!File.Exists(FileUtil.GetPhysicalPath(source.importSource)))
                        {
                            return $"{label}: JSON '{source.importSource}' 이 없습니다.";
                        }

                        break;

                    case SpriteSheetSourceKind.Sliced:
                        if (!File.Exists(FileUtil.GetPhysicalPath(source.slicedTexture)))
                        {
                            return $"{label}: 원본 텍스처 '{source.slicedTexture}' 이 없습니다.";
                        }

                        break;

                    case SpriteSheetSourceKind.Folder:
                    {
                        string folder = NormalizeFolder(source.sourceFolder);
                        if (!AssetDatabase.IsValidFolder(folder))
                        {
                            return $"{label}: 원본 폴더 '{folder}' 이 없습니다.";
                        }

                        break;
                    }

                    case SpriteSheetSourceKind.Files:
                    {
                        bool any = false;
                        foreach (string path in source.sourceFiles)
                        {
                            any |= !string.IsNullOrEmpty(path) && File.Exists(FileUtil.GetPhysicalPath(path.Replace('\\', '/')));
                        }

                        if (!any)
                        {
                            return $"{label}: 목록의 이미지 파일이 하나도 없습니다.";
                        }

                        break;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 추가 원본을 목록에서 뺍니다(Undo 기록). removeClips 면 그 원본이 만든 애니메이션(GIF·격자, JSON 태그·이름 묶음 기록)을 지금 지웁니다.
        /// 다른 원본도 같은 이름을 만들거나 타임라인이 소유한 애니메이션은 남깁니다. 프레임은 다음 굽기에서 빠집니다. 지운 애니메이션 수를 돌려줍니다.
        /// </summary>
        public static int RemoveExtraSource(SpriteSheetAsset sheet, int index, bool removeClips)
        {
            List<SpriteSheetSource> extras = sheet != null ? sheet.BakeSettings.extraSources : null;
            if (extras == null || index < 0 || index >= extras.Count)
            {
                return 0;
            }

            Undo.RecordObject(sheet, "원본 빼기");
            SpriteSheetSource removed = extras[index];
            List<int> counts = sheet.BakeSettings.sourceFrameCounts;
            if (counts != null && counts.Count == extras.Count + 1)
            {
                counts.RemoveAt(index + 1);
            }

            extras.RemoveAt(index);
            int count = 0;

            //== 뺀 JSON 원본의 텍스처는 페이지 목록에서 뺍니다(파일은 그대로). 남겨 두면 다음 굽기가 예전 이름 규칙으로 시트 텍스처라 여길 수 있습니다.
            if (removed != null && !string.IsNullOrEmpty(removed.importSource))
            {
                List<string> folders = new List<string> { Path.GetDirectoryName(removed.importSource)?.Replace('\\', '/') };
                foreach (string related in removed.relatedJsons ?? new List<string>())
                {
                    folders.Add(Path.GetDirectoryName(related)?.Replace('\\', '/'));
                }

                string stamp = PageStampPrefix + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(sheet));
                sheet.Pages.RemoveAll(page =>
                {
                    string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                    return !string.IsNullOrEmpty(pagePath)
                        && folders.Contains(Path.GetDirectoryName(pagePath)?.Replace('\\', '/'))
                        && !(AssetImporter.GetAtPath(pagePath) is TextureImporter importer && importer.userData == stamp);
                });
            }

            //== 나눈 텍스처의 스프라이트는 시트의 하위 에셋이 아니라, 원본을 빼면 다음 굽기에서 다른 에셋의 프레임으로 남습니다. 그 프레임은 지금 뺍니다.
            if (removed != null && !string.IsNullOrEmpty(removed.slicedTexture))
            {
                sheet.Frames.RemoveAll(frame => frame?.sprite != null && AssetDatabase.GetAssetPath(frame.sprite) == removed.slicedTexture);
                sheet.MarkDirty();
            }
            if (removeClips && removed != null)
            {
                HashSet<string> others = CollectRecordedClips(sheet.BakeSettings);
                List<SpriteTimelineAsset> owners = SpriteTimelineBaker.FindAssetsFor(sheet);
                foreach (string clipName in CollectRecordedClips(removed))
                {
                    if (others.Contains(clipName) || SpriteTimelineBaker.IsTimelineOutputClip(owners, clipName))
                    {
                        continue;
                    }

                    SpriteClip clip = sheet.FindClip(clipName);
                    if (clip != null)
                    {
                        sheet.Clips.Remove(clip);
                        count++;
                    }
                }

                sheet.MarkDirty();
            }

            EditorUtility.SetDirty(sheet);
            return count;
        }

        /// <summary>이 원본이 만든 것으로 기록된 애니메이션 이름(GIF·격자 기록, 각 이미지의 마지막 이름, JSON 기록).</summary>
        public static HashSet<string> CollectRecordedClips(SpriteSheetSource source)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            if (source == null)
            {
                return names;
            }

            AddAll(names, source.generatedClips);
            AddAll(names, source.importedClips);
            if (source.images != null)
            {
                foreach (SpriteSheetImageSource image in source.images)
                {
                    if (image != null && !string.IsNullOrEmpty(image.generatedClipName))
                    {
                        names.Add(image.generatedClipName);
                    }
                }
            }

            return names;
        }

        #endregion

        #region Private Helpers - Sources

        //== 요약을 원본들 규칙으로 계산해야 하는지. 추가 원본이 있거나, 첫 원본 JSON 을 Multipack 으로 가져온 기록이 있으면 그렇습니다(JSON 을 읽지 않음).
        private static bool UsesSourcesSignature(SpriteSheetBakeSettings settings)
        {
            return HasExtraSources(settings)
                || (GetSourceKind(settings) == SpriteSheetSourceKind.Json && settings.relatedJsons != null && settings.relatedJsons.Count > 0);
        }

        //== 비어 있지 않은 추가 원본이 있을 때만 그 원본 칸들을 덧붙여, 추가 원본이 없는 시트의 요약이 예전과 글자까지 같게 합니다.
        private static string AppendSourcesSignature(string json, SpriteSheetBakeSettings settings)
        {
            if (!HasExtraSources(settings))
            {
                return json;
            }

            SourcesSignature signature = new SourcesSignature();
            foreach (SpriteSheetSource source in settings.extraSources)
            {
                if (source == null || source.IsEmpty)
                {
                    continue;
                }

                SourceSignature item = new SourceSignature
                {
                    sourceFolder = source.sourceFolder,
                    includeSubfolders = source.includeSubfolders,
                    sourceFiles = source.sourceFiles,
                    images = new List<ExtendedImage>(),
                    slicedTexture = source.slicedTexture,
                    importSource = source.importSource,
                };

                if (source.images != null)
                {
                    foreach (SpriteSheetImageSource image in source.images)
                    {
                        item.images.Add(image == null ? new ExtendedImage() : new ExtendedImage { path = image.path, clipName = image.clipName, loop = image.loop, fps = image.fps, grid = image.grid });
                    }
                }

                signature.items.Add(item);
            }

            return json + "|sources:" + JsonUtility.ToJson(signature);
        }

        //== 원본마다의 설정(원본 칸이 그 원본의 것). 첫 원본은 시트 설정 그대로이고, 빈 추가 원본은 넣지 않습니다.
        private static List<SourceView> BuildViews(SpriteSheetAsset sheet)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            List<SourceView> views = new List<SourceView>();
            SpriteSheetSourceKind firstKind = GetSourceKind(settings);
            views.Add(new SourceView { Index = 0, Settings = settings, Kind = firstKind, Label = $"원본 1 ({DescribeFirstSource(settings, firstKind)})" });
            if (settings.extraSources == null)
            {
                return views;
            }

            for (int i = 0; i < settings.extraSources.Count; i++)
            {
                SpriteSheetSource entry = settings.extraSources[i];
                if (entry == null || entry.IsEmpty)
                {
                    continue;
                }

                views.Add(new SourceView
                {
                    Index = i + 1,
                    Entry = entry,
                    Kind = GetSourceKind(entry),
                    Settings = MakeSourceSettings(settings, entry),
                    Label = $"원본 {i + 2} ({DescribeSource(entry)})",
                });
            }

            return views;
        }

        private static string DescribeFirstSource(SpriteSheetBakeSettings settings, SpriteSheetSourceKind kind)
        {
            SpriteSheetSource first = new SpriteSheetSource
            {
                sourceFolder = kind == SpriteSheetSourceKind.Folder ? settings.sourceFolder : null,
                sourceFiles = kind == SpriteSheetSourceKind.Files ? settings.sourceFiles : null,
                images = settings.images,
                slicedTexture = kind == SpriteSheetSourceKind.Sliced ? settings.slicedTexture : null,
                importSource = kind == SpriteSheetSourceKind.Json ? settings.importSource : null,
            };

            return DescribeSource(first);
        }

        //== 시트 설정을 복사하고 원본 칸과 기록을 추가 원본의 것으로 바꿉니다. 목록은 원본 항목의 것을 그대로 가리켜, 굽기가 고친 기록(이미지의 마지막 이름 등)이 항목에 남습니다.
        private static SpriteSheetBakeSettings MakeSourceSettings(SpriteSheetBakeSettings settings, SpriteSheetSource entry)
        {
            SpriteSheetBakeSettings copy = JsonUtility.FromJson<SpriteSheetBakeSettings>(JsonUtility.ToJson(settings));
            copy.extraSources = new List<SpriteSheetSource>();
            copy.sourceFolder = entry.sourceFolder;
            copy.includeSubfolders = entry.includeSubfolders;
            copy.sourceFiles = entry.sourceFiles ?? (entry.sourceFiles = new List<string>());
            copy.images = entry.images ?? (entry.images = new List<SpriteSheetImageSource>());
            copy.slicedTexture = entry.slicedTexture;
            copy.importSource = entry.importSource;
            copy.generatedClips = entry.generatedClips ?? (entry.generatedClips = new List<string>());
            copy.importedClips = entry.importedClips ?? (entry.importedClips = new List<string>());
            copy.importedClipsTracked = true;
            copy.relatedJsons = entry.relatedJsons ?? (entry.relatedJsons = new List<string>());
            return copy;
        }

        private static void BakeSourcesCore(SpriteSheetAsset sheet, Report report)
        {
            string sheetPath = AssetDatabase.GetAssetPath(sheet);
            if (string.IsNullOrEmpty(sheetPath))
            {
                report.Error = "시트가 에셋으로 저장돼 있지 않습니다.";
                return;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            List<SourceView> views = BuildViews(sheet);
            if (views[0].Kind == SpriteSheetSourceKind.None)
            {
                report.Error = "첫 원본이 비어 있습니다. 추가 원본을 쓰려면 먼저 시트 설정의 첫 원본(폴더·JSON·나눈 텍스처·GIF·이미지)을 정하세요.";
                return;
            }

            //== 1. 원본마다 읽기. 실패하면 어느 원본인지 붙여 멈춥니다.
            for (int i = 0; i < views.Count; i++)
            {
                SourceView view = views[i];
                ShowProgress($"{view.Label} 읽는 중 {i + 1}/{views.Count}", 0.5f * i / views.Count);
                if (!ReadView(sheet, view, report))
                {
                    report.Error = $"{view.Label}: {report.Error}";
                    return;
                }
            }

            //== 2. 원본끼리 이름이 겹치면 서로 덮어쓰므로 멈춥니다.
            List<string> labels = views.ConvertAll(view => view.Label);
            string conflict = SpriteSheetSourceRules.FindFrameConflict(labels, views.ConvertAll(view => (IList<string>)view.FrameNames))
                ?? SpriteSheetSourceRules.FindClipConflict(labels, views.ConvertAll(view => (IList<string>)view.ClipNames));
            if (conflict != null)
            {
                report.Error = conflict;
                return;
            }

            int frameTotal = 0;
            foreach (SourceView view in views)
            {
                frameTotal += view.FrameNames.Count;
            }

            if (frameTotal == 0)
            {
                report.Error = "읽을 수 있는 프레임이 없습니다.";
                return;
            }

            //== 3. 배치할 원본(폴더·파일·GIF·격자)은 모두 함께 중복 제거·배치합니다.
            List<Source> packed = new List<Source>();
            foreach (SourceView view in views)
            {
                packed.AddRange(view.Packed);
            }

            List<Unique> uniques = Deduplicate(packed, settings.removeDuplicates);
            int extrude = Mathf.Max(0, settings.extrude);
            int padding = Mathf.Max(0, settings.padding);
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

            //== 이름을 바꾼 GIF·격자 애니메이션은 스프라이트를 만들기 전에 이름을 바꿔 둡니다(한 원본 굽기와 같음).
            foreach (SourceView view in views)
            {
                foreach (ImageResult result in view.Generated)
                {
                    string previous = result.Source.generatedClipName;
                    if (!string.IsNullOrEmpty(previous) && previous != result.ClipName)
                    {
                        RenameGeneratedClip(sheet, sheetPath, previous, result.ClipName, report);
                    }
                }
            }

            //== 기록이 없던 예전 JSON 시트(첫 원본)는 이번에 한 번 빈 애니메이션을 정리합니다. 정리 대상은 프레임 목록을 바꾸기 전에 이미 비어 있던 것뿐입니다(한 장 가져오기와 같음).
            bool isLegacySheet = views[0].Json != null && !settings.importedClipsTracked && !string.IsNullOrEmpty(sheet.BakedSignature);
            HashSet<SpriteClip> emptyBefore = isLegacySheet ? SpriteSheetImporter.CollectEmptyClipsBefore(sheet) : null;

            //== 4. 이 시트가 구운 텍스처. 시트 페이지 앞쪽이 이 시트의 텍스처라야 같은 파일에 덮어씁니다(배치할 원본이 없으면 남는 텍스처를 지움).
            //== JSON 텍스처는 페이지 목록에서 먼저 빼, 표시가 없는 예전 텍스처의 이름 규칙("시트이름_숫자")에 우연히 맞아도 덮어쓰거나 지우지 않게 합니다.
            HashSet<Texture2D> jsonTextures = new HashSet<Texture2D>();
            foreach (SourceView view in views)
            {
                if (view.Json != null)
                {
                    jsonTextures.UnionWith(view.Json.Textures);
                }
            }

            sheet.Pages.RemoveAll(page => page != null && jsonTextures.Contains(page));
            List<Texture2D> ownPages = WritePages(sheet, sheetPath, uniques, pageSizes, extrude, settings, report);

            //== 5. 스프라이트: 배치한 그림과 JSON 프레임을 이 시트의 하위 에셋으로 한 번에 맞추고, 쓰지 않는 스프라이트는 지웁니다.
            ShowProgress("스프라이트 만드는 중", 0.9f);
            Dictionary<string, Sprite> jsonSprites = UpdateSourceSprites(sheet, sheetPath, uniques, ownPages, extrude, views, settings);

            //== 6. 프레임 목록(원본 순서).
            UpdateSourceFrames(sheet, views, uniques, jsonSprites, report);

            //== 7. 애니메이션: GIF·격자, JSON 태그·이름 묶음, 사라진 이름 정리.
            UpdateSourceClips(sheet, views, emptyBefore, report);

            //== 8. 페이지와 기록, 요약.
            List<Texture2D> pages = new List<Texture2D>(ownPages);
            foreach (SourceView view in views)
            {
                if (view.Json == null)
                {
                    continue;
                }

                foreach (Texture2D texture in view.Json.Textures)
                {
                    if (texture != null && !pages.Contains(texture))
                    {
                        pages.Add(texture);
                    }
                }
            }

            sheet.Pages.Clear();
            sheet.Pages.AddRange(pages);
            settings.sourceFrameCounts = new List<int>();
            for (int i = 0; i <= (settings.extraSources?.Count ?? 0); i++)
            {
                SourceView view = views.Find(candidate => candidate.Index == i);
                settings.sourceFrameCounts.Add(view != null ? view.FrameNames.Count : 0);
            }

            if (settings.appliedPixelArt != settings.pixelArt)
            {
                ApplyPixelArtCompression(sheet, settings.pixelArt);
            }

            sheet.BakedSignature = ComputeSourcesSignature(sheet, views);
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
            AssetDatabase.SaveAssets();

            report.Success = true;
            report.FrameCount = frameTotal;
            report.UniqueCount = uniques.Count + jsonSprites.Count;
            report.PageCount = pages.Count;
        }

        //== 원본 하나를 읽습니다. 실패하면 report.Error 를 채우고 false.
        private static bool ReadView(SpriteSheetAsset sheet, SourceView view, Report report)
        {
            SpriteSheetBakeSettings settings = view.Settings;
            bool hasImages = settings.images != null && settings.images.Count > 0;
            switch (view.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                {
                    string folder = NormalizeFolder(settings.sourceFolder);
                    if (folder == null || !AssetDatabase.IsValidFolder(folder))
                    {
                        report.Error = "원본 폴더가 없습니다.";
                        return false;
                    }

                    List<string> folderPaths = FindFolderImages(sheet, settings);
                    if (folderPaths.Count == 0 && !hasImages)
                    {
                        report.Error = $"'{folder}' 에 이미지가 없습니다.";
                        return false;
                    }

                    view.Paths.AddRange(folderPaths);
                    view.Packed.AddRange(ReadFileSources(folderPaths, path => GetFrameName(folder, path, settings.includeSubfolders), settings, report));
                    break;
                }

                case SpriteSheetSourceKind.Files:
                {
                    List<string> listed = FindListedImages(settings, report);
                    if (listed.Count == 0 && !hasImages)
                    {
                        report.Error = "목록의 이미지 파일이 하나도 없습니다.";
                        return false;
                    }

                    view.Paths.AddRange(listed);
                    view.Packed.AddRange(ReadFileSources(listed, path => Path.GetFileNameWithoutExtension(path), settings, report));
                    break;
                }

                case SpriteSheetSourceKind.Images:
                    break;

                case SpriteSheetSourceKind.Json:
                {
                    view.Json = SpriteSheetImporter.ReadJsonSource(settings.importSource, settings, report);
                    if (view.Json == null)
                    {
                        return false;
                    }

                    view.Paths.Add(settings.importSource);
                    view.Paths.AddRange(view.Json.RelatedJsons);
                    foreach (SpriteSheetImporter.JsonSprite sprite in view.Json.Sprites)
                    {
                        view.FrameNames.Add(sprite.FrameName);
                    }

                    view.ClipNames.AddRange(SpriteSheetImporter.GetTagNames(view.Json));

                    //== 태그가 없으면 이름 묶음으로 만들 애니메이션 이름도 원본끼리 겹치는지 봅니다.
                    view.ClipNames.AddRange(SpriteSheetImporter.GetGroupNames(view.Json));
                    return true;
                }

                case SpriteSheetSourceKind.Sliced:
                {
                    string texturePath = settings.slicedTexture;
                    if (!(AssetImporter.GetAtPath(texturePath) is TextureImporter importer) || importer.spriteImportMode != SpriteImportMode.Multiple)
                    {
                        report.Error = $"'{texturePath}' 이 없거나 Sprite Mode 가 Multiple 이 아닙니다. Sprite Editor 에서 나눈 텍스처를 지정하세요.";
                        return false;
                    }

                    if (IsGeneratedPage(texturePath))
                    {
                        report.Error = $"'{texturePath}' 는 시트나 타임라인이 구운 텍스처라 원본으로 쓸 수 없습니다.";
                        return false;
                    }

                    view.Sliced = new List<Sprite>();
                    HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (Sprite sprite in LoadSlicedSprites(texturePath))
                    {
                        if (!names.Add(sprite.name))
                        {
                            report.Warnings.Add($"스프라이트 이름 '{sprite.name}' 이 겹쳐 뒤의 것을 건너뜁니다. Sprite Editor 에서 이름을 바꾸세요.");
                            continue;
                        }

                        view.Sliced.Add(sprite);
                        view.FrameNames.Add(sprite.name);
                    }

                    if (view.Sliced.Count == 0)
                    {
                        report.Error = $"'{texturePath}' 에 나눈 스프라이트가 없습니다. Sprite Editor 에서 나누고 Apply 를 누르세요.";
                        return false;
                    }

                    view.Paths.Add(texturePath);
                    return true;
                }

                default:
                    report.Error = "원본이 비어 있습니다.";
                    return false;
            }

            //== 폴더·파일·GIF·격자: GIF·격자 이미지를 뒤에 더합니다(한 원본 굽기와 같은 확인).
            if (hasImages)
            {
                string error = ValidateImageSources(settings, sheet);
                if (error != null)
                {
                    report.Error = error;
                    return false;
                }

                Vector2 pivot = GetMemoryPivot(settings);
                foreach (SpriteSheetImageSource image in settings.images)
                {
                    ImageResult result;
                    List<Source> frames = image.IsGif ? ReadGif(image, pivot, settings, report, out result) : ReadGrid(image, pivot, settings, report, out result);
                    if (frames == null)
                    {
                        return false;
                    }

                    view.Paths.Add(image.path);
                    view.Generated.Add(result);
                    view.Packed.AddRange(frames);
                    view.ClipNames.Add(result.ClipName);
                }
            }

            //== 한 원본 안에서 프레임 이름이 겹치면(GIF·격자와 폴더 프레임) 한 원본 굽기처럼 멈춥니다.
            HashSet<string> frameNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Source source in view.Packed)
            {
                if (!frameNames.Add(source.Name))
                {
                    if (hasImages)
                    {
                        report.Error = $"프레임 이름 '{source.Name}' 이 겹칩니다. 폴더의 이미지 이름이나 GIF·이미지의 애니메이션 이름을 바꾸세요.";
                        return false;
                    }

                    report.Warnings.Add($"프레임 이름 '{source.Name}' 이 겹칩니다. 확장자만 다른 파일이 있는지 확인하세요.");
                    continue;
                }

                view.FrameNames.Add(source.Name);
            }

            return true;
        }

        //== 배치한 그림과 JSON 프레임의 스프라이트를 하위 에셋으로 맞춥니다. 같은 이름은 내용만 덮어써 참조를 지키고, 이번에 쓰지 않은 스프라이트는 지웁니다.
        //== JSON 프레임의 스프라이트를 "프레임 이름 → 스프라이트" 로 돌려줍니다(배치한 그림은 Unique.Sprite 에 넣음).
        private static Dictionary<string, Sprite> UpdateSourceSprites(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, List<SourceView> views, SpriteSheetBakeSettings settings)
        {
            Dictionary<string, Sprite> existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<Sprite> all = new List<Sprite>();
            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath))
            {
                if (asset is Sprite sprite)
                {
                    all.Add(sprite);
                    if (!existing.ContainsKey(sprite.name))
                    {
                        existing.Add(sprite.name, sprite);
                    }
                }
            }

            HashSet<Sprite> used = new HashSet<Sprite>();
            float pixelsPerUnit = settings.pixelsPerUnit > 0f ? settings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                Rect rect = new Rect(unique.Cell.x + extrude, unique.Cell.y + extrude, unique.Width, unique.Height);
                Vector2 pivot = new Vector2(unique.PivotInTrim.x / unique.Width, unique.PivotInTrim.y / unique.Height);
                unique.Sprite = PlaceSprite(sheet, existing, used, pages[unique.Page], rect, pivot, pixelsPerUnit, unique.Name);
            }

            Dictionary<string, Sprite> jsonSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (SourceView view in views)
            {
                if (view.Json == null)
                {
                    continue;
                }

                foreach (SpriteSheetImporter.JsonSprite plan in view.Json.Sprites)
                {
                    jsonSprites[plan.FrameName] = PlaceSprite(sheet, existing, used, plan.Texture, plan.Rect, plan.Pivot, pixelsPerUnit, plan.FrameName);
                }
            }

            foreach (Sprite sprite in all)
            {
                if (!used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }

            return jsonSprites;
        }

        //== 스프라이트 하나를 만들거나, 같은 이름의 하위 에셋 스프라이트에 내용만 덮어씁니다(참조 유지).
        private static Sprite PlaceSprite(SpriteSheetAsset sheet, Dictionary<string, Sprite> existing, HashSet<Sprite> used, Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, string frameName)
        {
            Sprite created = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
            string spriteName = frameName.Replace('/', '.');
            created.name = spriteName;
            if (existing.TryGetValue(spriteName, out Sprite reuse) && !used.Contains(reuse))
            {
                EditorUtility.CopySerialized(created, reuse);
                reuse.name = spriteName;
                EditorUtility.SetDirty(reuse);
                UnityEngine.Object.DestroyImmediate(created);
                used.Add(reuse);
                return reuse;
            }

            AssetDatabase.AddObjectToAsset(created, sheet);
            used.Add(created);
            return created;
        }

        //== 원본 순서로 프레임 목록을 다시 만듭니다. 같은 이름 프레임의 기준점을 옮기고(JSON 슬라이스는 새 값), 다른 에셋(타임라인)의 프레임은 뒤에 둡니다.
        private static void UpdateSourceFrames(SpriteSheetAsset sheet, List<SourceView> views, List<Unique> uniques, Dictionary<string, Sprite> jsonSprites, Report report)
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

            Dictionary<string, Sprite> packedSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (Unique unique in uniques)
            {
                foreach (string name in unique.Names)
                {
                    if (!packedSprites.ContainsKey(name))
                    {
                        packedSprites.Add(name, unique.Sprite);
                    }
                }
            }

            List<SpriteFrame> frames = new List<SpriteFrame>();

            foreach (SourceView view in views)
            {
                if (view.Json != null)
                {
                    foreach (SpriteSheetImporter.JsonSprite plan in view.Json.Sprites)
                    {
                        SpriteFrame frame = AddFrame(frames, previous, report, plan.FrameName, jsonSprites[plan.FrameName]);
                        SpriteSheetImporter.ApplySlices(frame, view.Json, plan.Index, view.Settings);
                    }

                    continue;
                }

                if (view.Sliced != null)
                {
                    foreach (Sprite sprite in view.Sliced)
                    {
                        AddFrame(frames, previous, report, sprite.name, sprite);
                    }

                    continue;
                }

                //== 배치한 원본은 한 원본 굽기처럼 이름 순(run_2 다음 run_10)입니다.
                List<string> names = new List<string>(view.FrameNames);
                names.Sort(NaturalStringComparer.Instance);
                foreach (string name in names)
                {
                    if (packedSprites.TryGetValue(name, out Sprite sprite))
                    {
                        AddFrame(frames, previous, report, name, sprite);
                    }
                }
            }

            report.Removed.AddRange(previous.Keys);
            AppendExternalFrames(frames, external, report);
            sheet.Frames.Clear();
            sheet.Frames.AddRange(frames);
            sheet.MarkDirty();
        }

        //== 프레임 하나를 목록 끝에 더합니다. 같은 이름의 예전 프레임이 있으면 기준점을 옮기고, 없으면 새 프레임으로 알립니다.
        private static SpriteFrame AddFrame(List<SpriteFrame> frames, Dictionary<string, SpriteFrame> previous, Report report, string name, Sprite sprite)
        {
            SpriteFrame frame = new SpriteFrame { name = name, sprite = sprite };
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
            return frame;
        }

        //== 원본들의 애니메이션을 만들거나 고치고, 전에 원본들이 만들었는데 이번에는 아무 원본도 만들지 않은 이름을 지웁니다. 기록은 원본마다 남깁니다.
        //== emptyBefore 가 있으면(기록이 없던 예전 JSON 시트) 그 가운데 이번에도 아무 원본이 만들지 않은 빈 애니메이션을 한 번 정리합니다.
        private static void UpdateSourceClips(SpriteSheetAsset sheet, List<SourceView> views, HashSet<SpriteClip> emptyBefore, Report report)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            List<SpriteTimelineAsset> owners = SpriteTimelineBaker.FindAssetsFor(sheet);

            //== 이전 기록: 모든 원본의 기록(빈 원본과 기록만 남은 항목 포함)과 각 이미지의 마지막 이름.
            //== 아래에서 기록 목록을 고치므로 지금 값을 복사해 둡니다.
            List<IEnumerable<string>> previous = new List<IEnumerable<string>>
            {
                new List<string>(settings.generatedClips ?? new List<string>()),
                new List<string>(settings.importedClips ?? new List<string>()),
            };
            foreach (SpriteSheetImageSource image in settings.images ?? new List<SpriteSheetImageSource>())
            {
                previous.Add(new[] { image?.generatedClipName });
            }

            foreach (SpriteSheetSource extra in settings.extraSources ?? new List<SpriteSheetSource>())
            {
                previous.Add(CollectRecordedClips(extra));
            }

            HashSet<string> produced = new HashSet<string>(StringComparer.Ordinal);
            foreach (SourceView view in views)
            {
                List<string> generated = new List<string>();
                foreach (ImageResult result in view.Generated)
                {
                    UpdateGeneratedClip(sheet, result, report);
                    result.Source.generatedClipName = result.ClipName;
                    generated.Add(result.ClipName);
                    produced.Add(result.ClipName);
                }

                view.Settings.generatedClips.Clear();
                view.Settings.generatedClips.AddRange(generated);
            }

            foreach (SourceView view in views)
            {
                if (view.Json == null)
                {
                    view.Settings.importedClips.Clear();
                    continue;
                }

                HashSet<string> previousImported = new HashSet<string>(view.Settings.importedClips ?? new List<string>(), StringComparer.Ordinal);
                view.Imported = SpriteSheetImporter.UpdateSourceClips(sheet, view.Json, owners, previousImported, report);
                produced.UnionWith(view.Imported);

                //== JSON 에 아직 있는 태그(프레임을 못 만들어 건너뛴 것 포함)는 지우지 않습니다.
                produced.UnionWith(view.ClipNames);
            }

            foreach (string name in SpriteSheetSourceRules.FindVanished(previous, produced))
            {
                if (SpriteTimelineBaker.IsTimelineOutputClip(owners, name))
                {
                    continue;
                }

                List<SpriteClip> matches = sheet.Clips.FindAll(clip => clip != null && clip.name == name);
                if (matches.Count == 0)
                {
                    continue;
                }

                if (matches.Count > 1)
                {
                    report.Warnings.Add($"'{name}' 을 만들던 원본에서 사라졌지만 같은 이름의 애니메이션이 여러 개라 지우지 않았습니다. 시트 편집 창에서 정리하세요.");
                    continue;
                }

                sheet.Clips.Remove(matches[0]);
                report.Warnings.Add($"애니메이션 '{name}' 을 만들던 원본(태그·이름 묶음·GIF·격자)이 사라져 지웠습니다. 씬·코드에서 이 이름을 쓰고 있으면 고치세요.");
            }

            if (emptyBefore != null && views[0].Json != null)
            {
                SpriteSheetImporter.RemoveLegacyEmptyClips(sheet, views[0].Json, new List<string>(produced), emptyBefore, owners, report);
            }

            //== 기록은 끝까지 성공한 뒤에 씁니다(JSON 원본의 기록과 Multipack 기록).
            foreach (SourceView view in views)
            {
                if (view.Json != null)
                {
                    view.Settings.importedClips.Clear();
                    view.Settings.importedClips.AddRange(view.Imported);
                    view.Settings.relatedJsons.Clear();
                    view.Settings.relatedJsons.AddRange(view.Json.RelatedJsons);
                }
                else
                {
                    view.Settings.relatedJsons?.Clear();
                }
            }

            //== 빈 채로 남은 추가 원본의 기록은 위에서 정리했으므로 비웁니다.
            foreach (SpriteSheetSource extra in settings.extraSources ?? new List<SpriteSheetSource>())
            {
                if (extra != null && extra.IsEmpty)
                {
                    extra.generatedClips?.Clear();
                    extra.importedClips?.Clear();
                    extra.relatedJsons?.Clear();
                }
            }

            settings.importedClipsTracked = true;
            sheet.MarkDirty();
        }

        //== 원본들 규칙의 요약. 원본을 다시 찾습니다(다시 굽기 필요 계산).
        private static string ComputeSourcesSignature(SpriteSheetAsset sheet)
        {
            List<SourceView> views = BuildViews(sheet);
            foreach (SourceView view in views)
            {
                CollectViewPaths(sheet, view);
            }

            return ComputeSourcesSignature(sheet, views);
        }

        //== 설정 요약 뒤에 원본마다 "|#번호" 와 파일·의존 해시를, 끝에 이 시트가 굽지 않은 페이지(JSON 텍스처)의 의존 해시를 붙입니다.
        private static string ComputeSourcesSignature(SpriteSheetAsset sheet, List<SourceView> views)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(GetSettingsSignature(sheet.BakeSettings));
            foreach (SourceView view in views)
            {
                builder.Append("|#").Append(view.Index);
                foreach (string path in view.Paths)
                {
                    builder.Append('|').Append(path).Append(':').Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
                }
            }

            string stamp = PageStampPrefix + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(sheet));
            foreach (Texture2D page in sheet.Pages)
            {
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (!string.IsNullOrEmpty(pagePath) && !(AssetImporter.GetAtPath(pagePath) is TextureImporter importer && importer.userData == stamp))
                {
                    builder.Append("|P").Append(pagePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(pagePath).ToString());
                }
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        //== 굽지 않고 원본마다의 파일 목록만 찾습니다(요약용). 굽기의 ReadView 와 같은 순서입니다.
        private static void CollectViewPaths(SpriteSheetAsset sheet, SourceView view)
        {
            SpriteSheetBakeSettings settings = view.Settings;
            switch (view.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                    view.Paths.AddRange(FindFolderImages(sheet, settings));
                    break;
                case SpriteSheetSourceKind.Files:
                    view.Paths.AddRange(FindListedImages(settings, null));
                    break;
                case SpriteSheetSourceKind.Json:
                    view.Paths.Add(settings.importSource);
                    view.Paths.AddRange(settings.relatedJsons ?? new List<string>());
                    return;
                case SpriteSheetSourceKind.Sliced:
                    if (File.Exists(FileUtil.GetPhysicalPath(settings.slicedTexture)))
                    {
                        view.Paths.Add(settings.slicedTexture);
                    }

                    return;
                case SpriteSheetSourceKind.Images:
                    break;
                default:
                    return;
            }

            foreach (SpriteSheetImageSource image in settings.images)
            {
                if (image != null && !string.IsNullOrEmpty(image.path) && File.Exists(FileUtil.GetPhysicalPath(image.path)))
                {
                    view.Paths.Add(image.path);
                }
            }
        }

        /// <summary>
        /// 한 원본 경로(예전 굽기·가져오기·다시 읽기)가 끝날 때 여러 원본 기록을 정리합니다. Multipack 기록과 원본별 프레임 수를 비우고,
        /// 비어 있는 추가 원본에 남은 애니메이션 기록은 경고와 함께 비웁니다(애니메이션 자체는 지우지 않음).
        /// </summary>
        internal static void CleanupSingleSourceRecords(SpriteSheetAsset sheet, Report report)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            settings.relatedJsons?.Clear();
            settings.sourceFrameCounts?.Clear();
            if (settings.extraSources == null)
            {
                return;
            }

            for (int i = 0; i < settings.extraSources.Count; i++)
            {
                SpriteSheetSource extra = settings.extraSources[i];
                if (extra == null || !extra.IsEmpty)
                {
                    continue;
                }

                HashSet<string> recorded = CollectRecordedClips(extra);
                if (recorded.Count > 0)
                {
                    report?.Warnings.Add($"비어 있는 원본 {i + 2} 에 애니메이션 기록({string.Join(", ", recorded)})이 남아 있어 기록만 지웠습니다. 그 애니메이션이 필요 없으면 시트 편집 창에서 지우세요.");
                }

                extra.generatedClips?.Clear();
                extra.importedClips?.Clear();
                extra.relatedJsons?.Clear();
            }
        }

        /// <summary>
        /// 이 시트의 표시("cocoalib.sheet:시트GUID")가 있는 페이지 텍스처를 지우고 페이지 목록에서 뺍니다. 텍스처를 굽지 않는 한 원본 가져오기(JSON, 나눈 텍스처)로 돌아갈 때,
        /// 여러 원본 굽기가 남긴 텍스처를 정리하는 데 씁니다. 표시가 없는 파일(JSON 텍스처, 예전 텍스처)은 건드리지 않습니다.
        /// </summary>
        internal static void DeleteOwnPages(SpriteSheetAsset sheet)
        {
            string stamp = PageStampPrefix + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(sheet));
            for (int i = sheet.Pages.Count - 1; i >= 0; i--)
            {
                Texture2D page = sheet.Pages[i];
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (!string.IsNullOrEmpty(pagePath) && AssetImporter.GetAtPath(pagePath) is TextureImporter importer && importer.userData == stamp)
                {
                    sheet.Pages.RemoveAt(i);
                    AssetDatabase.DeleteAsset(pagePath);
                }
            }
        }

        //== 시트 설정의 첫 원본과 모든 추가 원본의 애니메이션 기록.
        private static HashSet<string> CollectRecordedClips(SpriteSheetBakeSettings settings)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            AddAll(names, settings.generatedClips);
            AddAll(names, settings.importedClips);
            foreach (SpriteSheetImageSource image in settings.images ?? new List<SpriteSheetImageSource>())
            {
                if (image != null && !string.IsNullOrEmpty(image.generatedClipName))
                {
                    names.Add(image.generatedClipName);
                }
            }

            foreach (SpriteSheetSource extra in settings.extraSources ?? new List<SpriteSheetSource>())
            {
                names.UnionWith(CollectRecordedClips(extra));
            }

            return names;
        }

        private static void AddAll(HashSet<string> names, List<string> values)
        {
            if (values == null)
            {
                return;
            }

            foreach (string value in values)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    names.Add(value);
                }
            }
        }

        #endregion
    }
}
