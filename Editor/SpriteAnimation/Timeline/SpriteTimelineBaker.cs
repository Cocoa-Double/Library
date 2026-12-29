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
    /// <summary>
    /// 타임라인 에셋의 타임라인들을 겹친 그림으로 구워, 대상 시트에 평범한 프레임과 애니메이션으로 넣습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 구간 나누기와 배치는 SpriteTimelineResolver 가 하고(미리보기와 같은 코드), 여기서는 구간마다 픽셀을 겹쳐 텍스처에 배치하고 시트를 고칩니다.
    /// 레이어가 하나뿐이고 옮기지 않았으면 새 그림을 만들지 않고 원래 프레임을 그대로 씁니다. 같은 그림은 한 번만 넣습니다.
    /// </para>
    /// <para>
    /// 겹치기: 위 픽셀의 알파가 255 면 바꾸고, 0 이면 건너뛰고, 그 사이면 일반 알파 합성(over)을 정수로 반올림합니다. 필터링은 하지 않습니다.
    /// 구운 그림의 피벗은 원점(맨 아래 레이어의 반올림한 피벗) + 그 구간 첫 레이어의 피벗 소수라, 원래 프레임을 그대로 쓰는 구간과 0.5 픽셀 어긋나지 않습니다.
    /// </para>
    /// <para>
    /// 결과 프레임 이름은 "타임라인이름_c00" 이고, 결과 애니메이션 이름은 타임라인 이름입니다.
    /// 타임라인 하나가 실패하면(이름 충돌 등) 그 타임라인의 예전 결과를 그대로 두고 나머지를 굽습니다. 블록이 없는 타임라인은 경고와 함께 건너뜁니다.
    /// </para>
    /// <para>
    /// 소유: 프레임은 스프라이트가 이 에셋의 하위 에셋이거나, 스프라이트가 사라졌고 이름이 소유 목록에 있으며 결과 시트가 지금 시트일 때 이 에셋의 것입니다.
    /// 애니메이션은 이름이 소유 목록에 있고 결과 시트가 지금 시트일 때이며, 같은 이름이 여럿이면 첫 번째만 이 에셋의 것으로 봅니다.
    /// 텍스처는 에셋의 Pages 에 있고 임포터 userData 에 "cocoalib.timeline:에셋GUID" 표시가 있어야 이 에셋의 것이며, 표시가 없는 파일은 덮어쓰거나 지우지 않습니다.
    /// </para>
    /// <para>
    /// 굽기는 Undo 로 되돌리지 않습니다. 성공하면 에셋과 시트의 Undo 기록을 지워, Undo 가 소유 기록만 되돌리고 시트는 바뀐 채로 남는 일을 막습니다.
    /// </para>
    /// </remarks>
    public static partial class SpriteTimelineBaker
    {
        #region Nested Types

        //== 구간 하나를 겹친 그림. Pivot 은 그림 왼쪽 아래에서 실제 피벗까지의 픽셀(소수 포함)입니다.
        private sealed class Composite
        {
            public Color32[] Pixels;
            public int Width;
            public int Height;
            public Vector2 Pivot;
            public List<SpriteSocket> Sockets;
            public ulong Hash;
        }

        //== 결과 프레임 하나.
        private sealed class OutputFrame
        {
            public string Name;
            public Composite Image;
            public Unique Unique;
        }

        //== 텍스처에 들어갈 그림 하나(픽셀·크기·피벗은 Image 의 것). 픽셀과 피벗이 같은 결과 프레임은 함께 씁니다.
        private sealed class Unique : AtlasItem
        {
            public Composite Image;
            public readonly List<OutputFrame> Frames = new List<OutputFrame>();
        }

        //== 결과 애니메이션의 칸 하나. 원래 프레임을 그대로 쓰면 Output 이 null 이고 SourceName 을 씁니다.
        private sealed class Entry
        {
            public string SourceName;
            public OutputFrame Output;
            public int DurationMs;
            public List<SpriteEventKey> Events;

            public string FrameName
            {
                get { return Output != null ? Output.Name : SourceName; }
            }
        }

        private sealed class TexturePixels
        {
            public Color32[] Pixels;
            public int Width;
            public int Height;
        }

        //== 한 번 굽는 동안 함께 쓰는 캐시와 설정.
        private sealed class BakeContext
        {
            public SpriteSheetBaker.Report Report;
            public bool Trim;
            public int MaxSize;
            public readonly Dictionary<Texture2D, TexturePixels> PixelCache = new Dictionary<Texture2D, TexturePixels>();
            public readonly Dictionary<string, Composite> CompositeMemo = new Dictionary<string, Composite>(StringComparer.Ordinal);
            public readonly StringBuilder KeyBuilder = new StringBuilder();
            public Color32[] Scratch = new Color32[0];
            public readonly BakeProgress Progress = new BakeProgress("타임라인 굽기");
        }

        #endregion

        #region Constants

        //== 일부 타임라인이 실패한 굽기의 요약 끝에 붙여 다시 굽기 필요로 보이게 합니다.
        private const string PartialSuffix = "|partial";

        //== 시트 굽기 뒤 자동 다시 굽기에서, 다른 타임라인 에셋의 결과를 재료로 쓰는 경우를 위해 되풀이하는 최대 횟수.
        private const int MaxRebakePasses = 4;

        //== 겹친 그림 하나의 최대 넓이(픽셀). 블록 위치를 잘못 넣어 큰 메모리를 잡는 것을 막습니다.
        private const long MaxCompositeArea = 4096L * 4096L;

        #endregion

        #region Static Fields

        //== 시트 굽기 뒤의 자동 다시 굽기가 다시 시트 굽기를 부르지 않도록 막습니다.
        private static bool _isRebaking;

        //== 프로젝트의 모든 타임라인 에셋(경로 순). .asset 이 임포트·삭제·이동되면 비웁니다.
        private static readonly ProjectAssetCache<SpriteTimelineAsset> AllAssets = new ProjectAssetCache<SpriteTimelineAsset>();

        #endregion

        #region Public API

        /// <summary>에셋의 모든 타임라인을 한 번에 굽습니다. 진행 표시줄을 띄우고, 결과를 돌려줍니다.</summary>
        /// <remarks>
        /// 일부 타임라인만 실패하면 Success 는 true 이고 실패 내용은 Warnings 에 들어가며, 에셋은 다시 굽기 필요 상태로 남습니다.
        /// 성공하면 이 시트를 원본으로 쓰는 변형 에셋(스킨 시트)도 SpriteSheetRebakeChain 으로 이어서 다시 굽습니다.
        /// </remarks>
        public static SpriteSheetBaker.Report Bake(SpriteTimelineAsset asset)
        {
            //== 성공하면 시트에 타임라인 결과가 바뀌었으므로 이 시트를 원본으로 쓰는 변형 에셋(스킨 시트)을 다시 굽습니다. 이 시트의 다른 타임라인은 건드리지 않습니다.
            return BakeRunner.Run(asset, report => BakeCore(asset, report), report => SpriteSheetRebakeChain.RebakeAfter(asset.Sheet, report, false));
        }

        /// <summary>
        /// 켜진 레이어에 블록이 없는(모두 꺼짐 포함) 타임라인 수. 굽기는 이런 타임라인을 건너뛰고 예전 결과를 남기므로, 창과 인스펙터가 이 수로 경고를 보여 줍니다.
        /// 저장하지 않고 그때그때 세므로 다시 굽기 필요 여부와 섞이지 않습니다.
        /// </summary>
        public static int CountEmptyTimelines(SpriteTimelineAsset asset)
        {
            int count = 0;
            if (asset == null)
            {
                return count;
            }

            foreach (SpriteTimeline timeline in asset.Timelines)
            {
                if (timeline != null && SpriteTimelineResolver.GetAutoLength(timeline) <= 0)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>마지막 굽기에서 실패한 타임라인이 있었는지.</summary>
        public static bool IsPartial(SpriteTimelineAsset asset)
        {
            return asset != null && asset.BakedSignature != null && asset.BakedSignature.EndsWith(PartialSuffix, StringComparison.Ordinal);
        }

        /// <summary>타임라인이나 재료가 마지막 굽기 뒤에 바뀌었거나, 구운 결과가 시트에서 사라졌거나, 지난 굽기가 일부 실패했는지. 에셋을 고치지 않습니다.</summary>
        public static bool IsStale(SpriteTimelineAsset asset)
        {
            if (asset == null || asset.Sheet == null)
            {
                return false;
            }

            //== 에셋을 고치지 않고 확인만 합니다(인스펙터가 그릴 때 불러도 에셋이 바뀌지 않게). 복제한 에셋은 기록을 버리기 전까지 언제나 다시 굽기 필요입니다.
            if (DerivedAssetOwnership.IsDuplicatedOwner(asset, AssetDatabase.GetAssetPath(asset)))
            {
                return true;
            }

            SpriteSheetAsset sheet = asset.Sheet;
            if (string.IsNullOrEmpty(asset.BakedSignature))
            {
                return asset.Timelines.Count > 0;
            }

            if (asset.BakedSheet != sheet || asset.BakedSignature != ComputeSignature(asset))
            {
                return true;
            }

            foreach (string frameName in asset.OwnedFrames)
            {
                SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                if (frame == null || frame.sprite == null)
                {
                    return true;
                }
            }

            return DerivedAssetOwnership.HasMissingClipsOrPages(asset, sheet);
        }

        /// <summary>이 시트를 대상으로 하는 타임라인 에셋 목록(경로 순). 프로젝트 검색 결과는 .asset 이 바뀔 때까지 캐시합니다.</summary>
        public static List<SpriteTimelineAsset> FindAssetsFor(SpriteSheetAsset sheet)
        {
            List<SpriteTimelineAsset> result = new List<SpriteTimelineAsset>();
            if (sheet == null)
            {
                return result;
            }

            //== 같은 갱신 안에서 방금 만든 에셋도 보이도록 검색 결과 수를 맞춰 봅니다. 반복해서 부르는 곳은 결과를 한 번 받아 넘깁니다.
            foreach (SpriteTimelineAsset asset in AllAssets.Get(true))
            {
                if (asset != null && asset.Sheet == sheet)
                {
                    result.Add(asset);
                }
            }

            return result;
        }

        /// <summary>타임라인 에셋이 하나라도 대상으로 하는 시트들. 시트마다 FindAssetsFor 를 부르지 않고 한 번에 모읍니다.</summary>
        internal static HashSet<SpriteSheetAsset> CollectTargetSheets()
        {
            HashSet<SpriteSheetAsset> sheets = new HashSet<SpriteSheetAsset>();
            foreach (SpriteTimelineAsset asset in AllAssets.Get(true))
            {
                if (asset != null && asset.Sheet != null)
                {
                    sheets.Add(asset.Sheet);
                }
            }

            return sheets;
        }

        /// <summary>시트의 이 애니메이션을 owners(그 시트를 대상으로 하는 타임라인 에셋) 중 하나가 만들었는지. 변형 에셋이 타임라인 결과를 옮기지 않는 설정일 때 씁니다.</summary>
        public static bool IsTimelineOutputClip(List<SpriteTimelineAsset> owners, string clipName)
        {
            return FindOwner(owners, clipName, true) != null;
        }

        /// <summary>owners 중 이 이름의 애니메이션(isClip) 또는 프레임을 만든 첫 타임라인 에셋. 없으면 null.</summary>
        internal static SpriteTimelineAsset FindOwner(List<SpriteTimelineAsset> owners, string name, bool isClip)
        {
            if (owners == null)
            {
                return null;
            }

            foreach (SpriteTimelineAsset owner in owners)
            {
                if (owner != null && (isClip ? owner.OwnsClip(name) : owner.OwnsFrame(name)))
                {
                    return owner;
                }
            }

            return null;
        }

        /// <summary>시트의 이 프레임을 타임라인 에셋이 만들었는지. 스프라이트가 타임라인 에셋의 하위 에셋이거나, 스프라이트가 없고 owners 중 하나의 소유 목록에 있으면 그렇습니다.</summary>
        public static bool IsTimelineOutputFrame(List<SpriteTimelineAsset> owners, SpriteFrame frame)
        {
            if (frame == null)
            {
                return false;
            }

            if (frame.sprite != null)
            {
                string spritePath = AssetDatabase.GetAssetPath(frame.sprite);
                return !string.IsNullOrEmpty(spritePath) && AssetDatabase.GetMainAssetTypeAtPath(spritePath) == typeof(SpriteTimelineAsset);
            }

            foreach (SpriteTimelineAsset owner in owners)
            {
                if (owner != null && owner.OwnsFrame(frame.name))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 시트를 굽거나 가져온 뒤 그 시트를 대상으로 하는 타임라인 중 한 번이라도 구웠고 다시 구워야 하는 것을 굽습니다.
        /// 다른 타임라인 에셋의 결과를 재료로 쓰면 순서에 따라 다시 낡을 수 있어, 더 굽을 것이 없을 때까지 몇 번 되풀이합니다.
        /// 실패는 로그와 시트 보고서의 경고로 남기고, 시트 굽기 자체는 성공으로 둡니다.
        /// </summary>
        public static void RebakeTimelinesFor(SpriteSheetAsset sheet, SpriteSheetBaker.Report sheetReport)
        {
            if (_isRebaking || sheet == null)
            {
                return;
            }

            _isRebaking = true;
            try
            {
                HashSet<SpriteTimelineAsset> gaveUp = new HashSet<SpriteTimelineAsset>();
                for (int pass = 0; pass < MaxRebakePasses; pass++)
                {
                    bool bakedAny = false;
                    foreach (SpriteTimelineAsset asset in FindAssetsFor(sheet))
                    {
                        if (gaveUp.Contains(asset))
                        {
                            continue;
                        }

                        //== 복제한 에셋이라 물려받은 기록을 방금 버렸으면 자동으로 굽지 않습니다(원본과 같은 이름으로 충돌만 남).
                        if (EnsureOwnerGuid(asset))
                        {
                            gaveUp.Add(asset);
                            string message = $"타임라인 에셋 '{asset.name}' 은 복제한 에셋이라 물려받은 굽기 기록을 버렸고, 자동으로 굽지 않았습니다. 원본과 같은 시트를 가리키면 이름이 충돌하니 시트나 타임라인 이름을 바꾼 뒤 구우세요.";
                            Debug.LogWarning("[SpriteTimeline] " + message, asset);
                            sheetReport?.Warnings.Add(message);
                            continue;
                        }

                        if ((string.IsNullOrEmpty(asset.BakedSignature) && asset.BakedSheet == null) || !IsStale(asset))
                        {
                            continue;
                        }

                        bakedAny = true;
                        SpriteSheetBaker.Report report = Bake(asset);
                        if (!report.Success)
                        {
                            gaveUp.Add(asset);
                            Debug.LogError($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{asset.name}' 을 다시 굽다 실패했습니다: {report.Error}", asset);
                            sheetReport?.Warnings.Add($"타임라인 '{asset.name}' 다시 굽기 실패: {report.Error}");
                        }
                        else if (IsPartial(asset))
                        {
                            gaveUp.Add(asset);
                            Debug.LogWarning($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{asset.name}' 을 다시 구웠지만 일부 타임라인이 실패했습니다.\n{string.Join("\n", report.Warnings)}", asset);
                            sheetReport?.Warnings.Add($"타임라인 '{asset.name}' 일부 실패. 타임라인 창에서 확인하세요.");
                        }
                        else
                        {
                            Debug.Log($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{asset.name}' 을 다시 구웠습니다. 결과 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.", asset);
                        }
                    }

                    if (!bakedAny)
                    {
                        break;
                    }
                }
            }
            finally
            {
                _isRebaking = false;
            }
        }

        /// <summary>
        /// 대상 시트를 바꿉니다. 이전 시트에 이 에셋이 넣은 결과가 있으면 지울지 묻고, 어느 쪽이든 소유 기록은 지워 새 시트의 이름을 자기 것으로 여기지 않게 합니다.
        /// 시트 바꾸기와 결과 지우기는 한 번의 Undo 로 되돌릴 수 있습니다.
        /// </summary>
        public static void ChangeSheet(SpriteTimelineAsset asset, SpriteSheetAsset newSheet)
        {
            if (asset == null || asset.Sheet == newSheet)
            {
                return;
            }

            DerivedAssetOwnership.ChangeTarget(asset, "시트 바꾸기",
                (oldSheet, clipCount, frameCount) => $"이전 시트 '{oldSheet.name}' 에 이 타임라인 에셋이 넣은 애니메이션 {clipCount} 개, 프레임 {frameCount} 개가 있습니다. 지울까요?\n\n남겨 두면 더는 이 에셋이 관리하지 않으며, 다음 굽기에서 그 프레임의 스프라이트가 바뀌거나 사라질 수 있습니다.",
                () => asset.Sheet = newSheet,
                MigrateLegacyOwnership);
        }

        #endregion

        #region Private Helpers - Bake

        private static void BakeCore(SpriteTimelineAsset asset, SpriteSheetBaker.Report report)
        {
            string assetPath = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            if (string.IsNullOrEmpty(assetPath))
            {
                throw new SpriteBakeException("타임라인 에셋이 에셋으로 저장돼 있지 않습니다.");
            }

            SpriteSheetAsset sheet = asset.Sheet;
            if (sheet == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(sheet)))
            {
                throw new SpriteBakeException("대상 시트가 없습니다. Sheet 를 지정하세요.");
            }

            EnsureOwnerGuid(asset);
            string guid = asset.OwnerGuid;

            //== 다른 곳에서 시트를 고친 뒤 이름 캐시와 재생용 시간표가 남아 있을 수 있으므로 비우고 시작합니다.
            sheet.MarkDirty();

            SpriteTimelineOutputSettings settings = asset.Output;
            BakeContext context = new BakeContext
            {
                Report = report,
                Trim = settings.trimTransparent,
                MaxSize = AtlasPacker.ClampMaxSize(settings.maxSize),
            };

            //== 1. 타임라인마다 결과를 만듭니다. 실패한 타임라인은 이름만 모아 두고 나머지를 계속합니다.
            Dictionary<ulong, List<Unique>> uniqueByHash = new Dictionary<ulong, List<Unique>>();
            List<Unique> uniques = new List<Unique>();
            List<OutputFrame> outputs = new List<OutputFrame>();
            List<SpriteClip> clips = new List<SpriteClip>();
            HashSet<string> timelineNames = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> outputNames = new HashSet<string>(StringComparer.Ordinal);
            List<string> keepNames = new List<string>();
            bool hasFailures = false;

            for (int index = 0; index < asset.Timelines.Count; index++)
            {
                SpriteTimeline timeline = asset.Timelines[index];
                string name = timeline?.name;
                context.Progress.Show($"'{name}' 겹치는 중 {index + 1}/{asset.Timelines.Count}", (float)index / Mathf.Max(1, asset.Timelines.Count) * 0.6f);
                if (string.IsNullOrEmpty(name))
                {
                    report.Warnings.Add($"{index} 번 타임라인의 이름이 비어 있어 건너뜁니다. 이름이 결과 애니메이션 이름이 됩니다.");
                    hasFailures = true;
                    continue;
                }

                if (!timelineNames.Add(name))
                {
                    report.Warnings.Add($"타임라인 이름 '{name}' 이 겹쳐 뒤의 것을 건너뜁니다.");
                    hasFailures = true;
                    continue;
                }

                try
                {
                    if (sheet.FindClip(name) != null && !asset.OwnsClip(name))
                    {
                        throw new SpriteBakeException(DescribeClipConflict(sheet, name));
                    }

                    SpriteTimelineResolver.Result resolved = SpriteTimelineResolver.Resolve(asset, timeline);
                    if (resolved.IsEmpty)
                    {
                        report.Warnings.Add($"'{name}': {resolved.Error} 이 타임라인은 건너뛰고 예전 결과를 그대로 둡니다.");
                        keepNames.Add(name);
                        continue;
                    }

                    if (resolved.Error != null)
                    {
                        throw new SpriteBakeException(resolved.Error);
                    }

                    foreach (string warning in resolved.Warnings)
                    {
                        report.Warnings.Add($"'{name}': {warning}");
                    }

                    List<OutputFrame> timelineFrames = new List<OutputFrame>();
                    List<Entry> entries = BuildEntries(resolved, context, timelineFrames);

                    //== 결과 프레임 이름: 타임라인이름_c00. 프레임이 100 개를 넘으면 자릿수를 늘립니다.
                    int digits = Mathf.Max(2, Mathf.Max(0, timelineFrames.Count - 1).ToString(CultureInfo.InvariantCulture).Length);
                    for (int i = 0; i < timelineFrames.Count; i++)
                    {
                        string frameName = name + "_c" + i.ToString("D" + digits, CultureInfo.InvariantCulture);
                        SpriteFrame existing = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                        if (existing != null && !IsOwnFrame(asset, assetPath, existing))
                        {
                            throw new SpriteBakeException($"시트에 이 타임라인 에셋이 만들지 않은 프레임 '{frameName}' 이 이미 있어 덮어쓰지 않습니다. 타임라인 이름을 바꾸세요.");
                        }

                        if (outputNames.Contains(frameName))
                        {
                            throw new SpriteBakeException($"결과 프레임 이름 '{frameName}' 이 다른 타임라인의 결과와 겹칩니다. 타임라인 이름을 바꾸세요.");
                        }

                        timelineFrames[i].Name = frameName;
                    }

                    //== 여기까지 성공한 타임라인만 결과에 넣습니다.
                    foreach (OutputFrame output in timelineFrames)
                    {
                        outputNames.Add(output.Name);
                        AttachUnique(output, uniqueByHash, uniques);
                    }

                    outputs.AddRange(timelineFrames);
                    clips.Add(BuildClip(timeline, entries));
                }
                catch (SpriteBakeException exception)
                {
                    report.Warnings.Add($"타임라인 '{name}' 실패: {exception.Message} 예전 결과를 그대로 둡니다.");
                    keepNames.Add(name);
                    hasFailures = true;
                }
            }

            //== 2. 실패하거나 건너뛴 타임라인의 예전 애니메이션과 프레임을 그대로 옮겨 실습니다. 텍스처를 다시 쓰므로 예전 그림을 읽어 함께 배치합니다.
            HashSet<string> keptClips = CarryOverKept(asset, assetPath, sheet, keepNames, context, outputs, outputNames, uniqueByHash, uniques);

            //== 3. 배치와 텍스처 쓰기
            int extrude = Mathf.Clamp(settings.extrude, 0, 16);
            int padding = Mathf.Clamp(settings.padding, 0, 16);
            string oversize = AtlasPacker.FindOversize(uniques, extrude, padding, context.MaxSize);
            if (oversize != null)
            {
                throw new SpriteBakeException(oversize);
            }

            context.Progress.Show("배치 중", 0.65f);
            List<Vector2Int> pageSizes = AtlasPacker.Pack(uniques, extrude, padding, context.MaxSize, sheet.BakeSettings.powerOfTwo);
            List<Texture2D> pages = WritePages(asset, assetPath, guid, uniques, pageSizes, extrude, sheet.BakeSettings, context);

            //== 4. 스프라이트, 시트의 프레임과 애니메이션
            context.Progress.Show("스프라이트 만드는 중", 0.9f);
            UpdateSprites(asset, assetPath, uniques, pages, extrude, sheet.BakeSettings);
            SpriteSheetAsset previousSheet = asset.BakedSheet;
            UpdateSheet(asset, assetPath, sheet, outputs, clips, keptClips, report);

            DerivedAssetOwnership.FinishBake(asset, pages, () => ComputeSignature(asset) + (hasFailures ? PartialSuffix : string.Empty), sheet, previousSheet);

            report.Success = true;
            report.FrameCount = outputs.Count;
            report.UniqueCount = uniques.Count;
            report.PageCount = pages.Count;
        }

        //== 실패하거나 건너뛴 타임라인 이름의 예전 애니메이션(이 에셋 소유)을 남기고, 그 애니메이션이 쓰는 이 에셋의 프레임을 예전 그림 그대로 결과에 넣습니다.
        private static HashSet<string> CarryOverKept(SpriteTimelineAsset asset, string assetPath, SpriteSheetAsset sheet, List<string> keepNames, BakeContext context,
            List<OutputFrame> outputs, HashSet<string> outputNames, Dictionary<ulong, List<Unique>> uniqueByHash, List<Unique> uniques)
        {
            HashSet<string> kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (string clipName in keepNames)
            {
                SpriteClip clip = asset.OwnsClip(clipName) ? sheet.FindClip(clipName) : null;
                if (clip == null)
                {
                    continue;
                }

                kept.Add(clipName);
                if (clip.frames == null)
                {
                    continue;
                }

                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    string frameName = clipFrame?.frame;
                    if (string.IsNullOrEmpty(frameName) || outputNames.Contains(frameName))
                    {
                        continue;
                    }

                    SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                    if (frame == null || frame.sprite == null || !IsOwnFrame(asset, assetPath, frame))
                    {
                        continue;
                    }

                    OutputFrame output = new OutputFrame { Name = frameName, Image = CompositeFromSprite(frame, context) };
                    outputNames.Add(frameName);
                    outputs.Add(output);
                    AttachUnique(output, uniqueByHash, uniques);
                }
            }

            return kept;
        }

        //== 구간마다 결과 칸을 만듭니다. 레이어가 하나뿐이고 옮기지 않았으면 원래 프레임을, 아니면 겹친 그림(같은 것은 하나로)을 씁니다.
        //== 이어지는 칸이 같은 프레임이면 합치되, 뒤 칸에 이벤트가 있으면 합치지 않습니다.
        private static List<Entry> BuildEntries(SpriteTimelineResolver.Result resolved, BakeContext context, List<OutputFrame> timelineFrames)
        {
            List<Entry> entries = new List<Entry>();
            Dictionary<ulong, List<OutputFrame>> frameByHash = new Dictionary<ulong, List<OutputFrame>>();
            foreach (SpriteTimelineResolver.Segment segment in resolved.Segments)
            {
                string sourceName = null;
                OutputFrame output = null;
                if (segment.Layers.Count == 1 && segment.Layers[0].Placement == Vector2Int.zero)
                {
                    sourceName = segment.Layers[0].Frame.name;
                }
                else
                {
                    Composite image = BuildComposite(segment, context);
                    output = FindSameFrame(frameByHash, image);
                    if (output == null)
                    {
                        output = new OutputFrame { Image = image };
                        timelineFrames.Add(output);
                        if (!frameByHash.TryGetValue(image.Hash, out List<OutputFrame> list))
                        {
                            list = new List<OutputFrame>();
                            frameByHash.Add(image.Hash, list);
                        }

                        list.Add(output);
                    }
                }

                Entry last = entries.Count > 0 ? entries[entries.Count - 1] : null;
                bool hasEvents = segment.Events.Count > 0;
                if (last != null && !hasEvents && last.Output == output && (output != null || string.Equals(last.SourceName, sourceName, StringComparison.Ordinal)))
                {
                    last.DurationMs += segment.DurationMs;
                    continue;
                }

                entries.Add(new Entry
                {
                    SourceName = sourceName,
                    Output = output,
                    DurationMs = segment.DurationMs,
                    Events = hasEvents ? new List<SpriteEventKey>(segment.Events) : null,
                });
            }

            return entries;
        }

        //== 1 칸 길이(baseMs)는 가져오기의 태그 변환과 같은 규칙으로 정합니다(SpriteSheetImporter.ChooseBaseMs). FPS = 1000 / baseMs, 칸 길이 = ms / baseMs.
        private static SpriteClip BuildClip(SpriteTimeline timeline, List<Entry> entries)
        {
            List<int> durations = new List<int>(entries.Count);
            foreach (Entry entry in entries)
            {
                durations.Add(entry.DurationMs);
            }

            int baseMs = Mathf.Max(1, SpriteSheetImporter.ChooseBaseMs(durations));
            SpriteClip clip = new SpriteClip
            {
                name = timeline.name,
                fps = 1000f / baseMs,
                loop = timeline.loop,
                pingPong = false,
                frames = new List<SpriteClipFrame>(entries.Count),
            };

            foreach (Entry entry in entries)
            {
                SpriteClipFrame clipFrame = new SpriteClipFrame
                {
                    frame = entry.FrameName,
                    duration = (float)entry.DurationMs / baseMs,
                    events = new List<SpriteEventKey>(),
                };

                if (entry.Events != null)
                {
                    foreach (SpriteEventKey key in entry.Events)
                    {
                        clipFrame.events.Add(new SpriteEventKey { name = key.name, intValue = key.intValue, floatValue = key.floatValue, stringValue = key.stringValue });
                    }
                }

                clip.frames.Add(clipFrame);
            }

            return clip;
        }

        #endregion

        #region Private Helpers - Pages

        //== 텍스처를 "에셋이름_번호.png" 로 씁니다. 예전 텍스처(표시가 있는 것)는 같은 파일을 덮어쓰고, 에셋 이름이나 위치가 바뀌었으면 새 경로로 옮깁니다.
        //== 내용이 같으면 쓰지도 다시 임포트하지도 않습니다. 표시가 없는 파일은 덮어쓰거나 지우지 않습니다.
        private static List<Texture2D> WritePages(SpriteTimelineAsset asset, string assetPath, string guid, List<Unique> uniques, List<Vector2Int> pageSizes, int extrude, SpriteSheetBakeSettings sheetSettings, BakeContext context)
        {
            //== 도트 그림(Point 필터)은 압축하면 색이 번지므로 처음 만들 때 압축하지 않습니다. 이후에는 사용자가 바꾼 설정을 유지합니다.
            TextureImporterCompression compression = sheetSettings.filterMode == FilterMode.Point ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed;
            string stamp = GeneratedPages.TimelineStampPrefix + guid;
            return GeneratedPages.WriteOwned(asset.Pages, assetPath, stamp, pageSizes,
                page =>
                {
                    context.Progress.Show($"텍스처 쓰는 중 {page + 1}/{pageSizes.Count}", 0.7f + 0.2f * page / pageSizes.Count);
                    return AtlasPacker.RenderPage(uniques, page, pageSizes[page], extrude);
                },
                (page, pagePath, isNew) => SpriteSheetBaker.ConfigureImporter(pagePath, pageSizes[page], sheetSettings, isNew, compression, stamp));
        }

        #endregion

        #region Private Helpers - Sheet

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다.
        private static void UpdateSprites(SpriteTimelineAsset asset, string assetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, SpriteSheetBakeSettings sheetSettings)
        {
            SubAssetSpriteWriter writer = new SubAssetSpriteWriter(asset, assetPath);
            float pixelsPerUnit = sheetSettings.pixelsPerUnit > 0f ? sheetSettings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                unique.Sprite = writer.Place(pages[unique.Page], unique.GetSpriteRect(extrude), unique.GetNormalizedPivot(), pixelsPerUnit, unique.Name);
            }

            writer.DeleteUnused();
        }

        //== 이 에셋이 예전에 넣은 프레임과 애니메이션을 빼고 새 결과를 넣습니다. 애니메이션은 예전 자리에 다시 넣어 목록 순서를 유지합니다.
        //== 같은 이름의 애니메이션이 여럿이면 첫 번째만 이 에셋의 것으로 보고 바꾸며, 나머지는 건드리지 않고 알립니다.
        private static void UpdateSheet(SpriteTimelineAsset asset, string assetPath, SpriteSheetAsset sheet, List<OutputFrame> outputs, List<SpriteClip> clips, HashSet<string> keptClips, SpriteSheetBaker.Report report)
        {
            sheet.Frames.RemoveAll(frame => IsOwnFrame(asset, assetPath, frame));
            foreach (OutputFrame output in outputs)
            {
                List<SpriteSocket> sockets = new List<SpriteSocket>(output.Image.Sockets.Count);
                foreach (SpriteSocket socket in output.Image.Sockets)
                {
                    sockets.Add(new SpriteSocket { name = socket.name, position = socket.position });
                }

                sheet.Frames.Add(new SpriteFrame { name = output.Name, sprite = output.Unique.Sprite, sockets = sockets });
            }

            Dictionary<string, SpriteClip> pending = new Dictionary<string, SpriteClip>(StringComparer.Ordinal);
            foreach (SpriteClip clip in clips)
            {
                pending[clip.name] = clip;
            }

            HashSet<string> handled = new HashSet<string>(StringComparer.Ordinal);
            List<SpriteClip> rebuilt = new List<SpriteClip>(sheet.Clips.Count + clips.Count);
            foreach (SpriteClip clip in sheet.Clips)
            {
                if (clip == null || !asset.OwnsClip(clip.name))
                {
                    rebuilt.Add(clip);
                    continue;
                }

                if (!handled.Add(clip.name))
                {
                    report.Warnings.Add($"시트에 이름이 '{clip.name}' 인 애니메이션이 여러 개라 첫 번째만 바꾸고 나머지는 그대로 둡니다.");
                    rebuilt.Add(clip);
                    continue;
                }

                if (pending.TryGetValue(clip.name, out SpriteClip replacement))
                {
                    rebuilt.Add(replacement);
                    pending.Remove(clip.name);
                }
                else if (keptClips.Contains(clip.name))
                {
                    rebuilt.Add(clip);
                }
            }

            foreach (SpriteClip clip in clips)
            {
                if (pending.ContainsKey(clip.name))
                {
                    rebuilt.Add(clip);
                }
            }

            sheet.Clips.Clear();
            sheet.Clips.AddRange(rebuilt);

            List<string> frameNames = new List<string>(outputs.Count);
            foreach (OutputFrame output in outputs)
            {
                frameNames.Add(output.Name);
            }

            List<string> clipNames = new List<string>(clips.Count + keptClips.Count);
            foreach (SpriteClip clip in clips)
            {
                clipNames.Add(clip.name);
            }

            foreach (string kept in keptClips)
            {
                if (!clipNames.Contains(kept))
                {
                    clipNames.Add(kept);
                }
            }

            asset.SetOwnedOutput(sheet, frameNames, clipNames);
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
        }

        #endregion

    }
}
