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
    /// 스킨 쌍(SpriteTimelineAsset.Skins)은 같은 타임라인을 다른 재료·결과 시트로 따로 굽습니다(SpriteTimelineBakeTarget). 쌍마다 소유 기록과 텍스처가 따로이고,
    /// 텍스처 표시는 "cocoalib.timeline:에셋GUID#쌍id", 스프라이트 이름은 "@쌍id:프레임이름" 이라 기본 쌍과 섞이지 않습니다.
    /// 시트·변형 에셋이 다시 구워지면 그 시트를 재료로 쓰는 쌍도 SpriteSheetRebakeChain 이 차례로 다시 굽습니다.
    /// </para>
    /// <para>
    /// 굽기는 Undo 로 되돌리지 않습니다. 성공하면 에셋과 시트의 Undo 기록을 지워, Undo 가 소유 기록만 되돌리고 시트는 바뀐 채로 남는 일을 막습니다.
    /// </para>
    /// </remarks>
    public static class SpriteTimelineBaker
    {
        #region Nested Types

        //== 굽기를 멈추는 오류. 메시지가 그대로 보고서의 실패 사유가 됩니다.
        private sealed class BakeException : Exception
        {
            public BakeException(string message) : base(message)
            {
            }
        }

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

        //== 텍스처에 들어갈 그림 하나. 픽셀과 피벗이 같은 결과 프레임은 함께 씁니다.
        private sealed class Unique
        {
            public string Name;
            public Composite Image;
            public readonly List<OutputFrame> Frames = new List<OutputFrame>();
            public int Page;
            public RectInt Cell;
            public Sprite Sprite;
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
            public double LastProgressTime;
        }

        /// <summary>
        /// 요약 중 타임라인 부분(출력 설정 JSON, 타임라인 JSON, 블록이 쓰는 애니메이션·프레임 이름). 재료 시트와 상관없어 같은 에셋의 쌍들이 함께 씁니다.
        /// 만든 순간의 내용이므로 에셋을 고친 뒤에는 새로 만드세요.
        /// </summary>
        public sealed class SignatureCache
        {
            internal readonly SpriteTimelineAsset Asset;
            internal readonly string OutputJson;
            internal readonly string TimelineText;
            internal readonly List<string> ClipNames = new List<string>();
            internal readonly List<string> FrameNames = new List<string>();

            /// <param name="asset">타임라인 에셋.</param>
            public SignatureCache(SpriteTimelineAsset asset)
            {
                Asset = asset;
                OutputJson = JsonUtility.ToJson(asset.Output);
                StringBuilder builder = new StringBuilder();
                HashSet<string> seenClips = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> seenFrames = new HashSet<string>(StringComparer.Ordinal);
                foreach (SpriteTimeline timeline in asset.Timelines)
                {
                    builder.Append("|T").Append(timeline != null ? JsonUtility.ToJson(timeline) : "null");
                    if (timeline?.layers == null)
                    {
                        continue;
                    }

                    foreach (SpriteTimelineLayer layer in timeline.layers)
                    {
                        if (layer?.blocks == null)
                        {
                            continue;
                        }

                        foreach (SpriteTimelineBlock block in layer.blocks)
                        {
                            if (block == null || string.IsNullOrEmpty(block.source))
                            {
                                continue;
                            }

                            if (block.kind == SpriteTimelineBlockKind.Clip)
                            {
                                if (seenClips.Add(block.source))
                                {
                                    ClipNames.Add(block.source);
                                }
                            }
                            else if (seenFrames.Add(block.source))
                            {
                                FrameNames.Add(block.source);
                            }
                        }
                    }
                }

                TimelineText = builder.ToString();
            }
        }

        #endregion

        #region Constants

        /// <summary>구운 텍스처 임포터의 userData 에 붙는 표시 앞부분. 뒤에 타임라인 에셋 GUID 가 붙습니다.</summary>
        internal const string PageStampPrefix = "cocoalib.timeline:";

        //== 일부 타임라인이 실패한 굽기의 요약 끝에 붙여 다시 굽기 필요로 보이게 합니다.
        private const string PartialSuffix = "|partial";

        //== 시트 하나의 자동 다시 굽기(RebakeTimelinesFor)에서, 다른 타임라인 에셋의 결과를 재료로 쓰는 경우를 위해 대상 목록을 되풀이해 훑는 최대 횟수.
        //== 연쇄 전체의 시트별 처리 횟수(SpriteSheetRebakeChain.MaxVisitsPerSheet)와는 다른 한도입니다.
        private const int MaxRebakePasses = 4;

        //== 겹친 그림 하나의 최대 넓이(픽셀). 블록 위치를 잘못 넣어 큰 메모리를 잡는 것을 막습니다.
        private const long MaxCompositeArea = 4096L * 4096L;

        #endregion

        #region Static Fields

        //== 시트 굽기 뒤의 자동 다시 굽기가 다시 시트 굽기를 부르지 않도록 막습니다.
        private static bool _isRebaking;

        //== 프로젝트의 모든 타임라인 에셋(경로 순). .asset 이 임포트·삭제·이동되면 비웁니다.
        private static List<SpriteTimelineAsset> _allAssets;
        private static int _allAssetGuidCount = -1;

        #endregion

        #region Public API

        /// <summary>에셋의 모든 타임라인을 한 번에 굽습니다. 진행 표시줄을 띄우고, 결과를 돌려줍니다.</summary>
        /// <remarks>일부 타임라인만 실패하면 Success 는 true 이고 실패 내용은 Warnings 에 들어가며, 에셋은 다시 굽기 필요 상태로 남습니다.</remarks>
        public static SpriteSheetBaker.Report Bake(SpriteTimelineAsset asset)
        {
            return Bake(new SpriteTimelineBakeTarget(asset));
        }

        /// <summary>스킨 쌍 하나를 굽습니다. 기본 쌍과 다른 쌍의 결과는 건드리지 않습니다.</summary>
        public static SpriteSheetBaker.Report BakeSkin(SpriteTimelineAsset asset, SpriteTimelineSkin skin)
        {
            if (skin == null)
            {
                return new SpriteSheetBaker.Report { Success = false, Error = "스킨 쌍이 비어 있습니다." };
            }

            return Bake(new SpriteTimelineBakeTarget(asset, skin));
        }

        /// <summary>
        /// 기본 쌍과 모든 스킨 쌍을 차례로 굽습니다. 하나가 실패해도 나머지를 굽고, 결과 보고서를 대상마다 돌려줍니다(기본 쌍이 먼저).
        /// 기본 Sheet 가 비어 있으면 기본 쌍은 건너뜁니다. 스킨 쌍은 앞 굽기의 연쇄 다시 굽기로 이미 최신이면 다시 굽지 않고, 성공 보고서에 그 사실을 경고로 남깁니다.
        /// </summary>
        public static List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>> BakeAll(SpriteTimelineAsset asset)
        {
            List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>> results = new List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>>();
            if (asset == null)
            {
                return results;
            }

            SignatureCache signatureCache = new SignatureCache(asset);
            foreach (SpriteTimelineBakeTarget target in GetTargets(asset))
            {
                if (target.IsDefault && asset.Sheet == null)
                {
                    continue;
                }

                //== 기본 쌍을 구우면 연쇄 다시 굽기(결과 시트 → 변형 → 스킨 쌍)가 스킨 쌍을 이미 구웠을 수 있으므로, 스킨 쌍은 아직 낡았을 때만 굽습니다.
                //== 설정 문제가 있는 쌍은 굽기를 불러 실패 보고서를 받습니다.
                if (!target.IsDefault && ValidateSkin(asset, target.Skin) == null && !IsStale(target, signatureCache))
                {
                    SpriteSheetBaker.Report upToDate = new SpriteSheetBaker.Report { Success = true, FrameCount = target.OwnedFrames.Count, PageCount = target.Pages.Count };
                    upToDate.Warnings.Add("이미 최신이라 다시 굽지 않았습니다(앞의 굽기에 이어 자동으로 구워졌을 수 있습니다).");
                    results.Add(new KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>(target, upToDate));
                    continue;
                }

                results.Add(new KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>(target, Bake(target)));
            }

            return results;
        }

        /// <summary>대상 하나를 굽습니다. 성공하면 결과 시트를 재료로 쓰는 변형 에셋(타임라인 결과 포함 설정)도 이어서 다시 굽습니다.</summary>
        public static SpriteSheetBaker.Report Bake(SpriteTimelineBakeTarget target)
        {
            SpriteSheetBaker.Report report = new SpriteSheetBaker.Report();
            SpriteTimelineAsset asset = target?.Asset;
            try
            {
                if (target == null)
                {
                    throw new BakeException("굽기 대상이 비어 있습니다.");
                }

                BakeCore(target, report);
            }
            catch (BakeException exception)
            {
                report.Success = false;
                report.Error = exception.Message;
            }
            catch (Exception exception)
            {
                report.Success = false;
                report.Error = exception.Message;
                Debug.LogException(exception, asset);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            //== 결과 시트가 바뀌었으므로 그 시트를 원본으로 쓰는 변형 에셋(타임라인 결과를 옮기는 설정)을 다시 굽습니다. 다른 타임라인은 건드리지 않습니다.
            if (report.Success)
            {
                SpriteSheetRebakeChain.RebakeAfter(target.Output, report, false);
            }

            return report;
        }

        /// <summary>에셋의 굽기 대상 목록. 기본 쌍이 먼저이고, 스킨 쌍은 목록 순서입니다(비어 있는 항목 제외).</summary>
        public static List<SpriteTimelineBakeTarget> GetTargets(SpriteTimelineAsset asset)
        {
            List<SpriteTimelineBakeTarget> targets = new List<SpriteTimelineBakeTarget>();
            if (asset == null)
            {
                return targets;
            }

            targets.Add(new SpriteTimelineBakeTarget(asset));
            foreach (SpriteTimelineSkin skin in asset.Skins)
            {
                if (skin != null)
                {
                    targets.Add(new SpriteTimelineBakeTarget(asset, skin));
                }
            }

            return targets;
        }

        /// <summary>
        /// 스킨 쌍 설정의 문제. 없으면 null. 결과 시트가 비었거나, 기본 Sheet 나 다른 쌍의 결과 시트와 같거나, id 가 비었거나 겹치거나,
        /// 다른 타임라인 에셋(복제한 에셋 등)이 같은 결과 시트를 쓰면(이 쌍이 이미 그 시트에 구워 둔 경우는 제외) 굽지 않습니다.
        /// </summary>
        public static string ValidateSkin(SpriteTimelineAsset asset, SpriteTimelineSkin skin)
        {
            if (skin == null)
            {
                return "스킨 쌍이 비어 있습니다.";
            }

            if (string.IsNullOrEmpty(skin.id))
            {
                return "스킨 쌍의 id 가 비어 있습니다. 인스펙터에서 쌍을 다시 만드세요.";
            }

            if (skin.outputSheet == null)
            {
                return "결과 시트를 지정하세요.";
            }

            if (skin.outputSheet == asset.Sheet)
            {
                return "결과 시트가 기본 Sheet 와 같습니다. 기본 Sheet 는 위의 기본 굽기가 맡습니다.";
            }

            //== 자기 원본(폴더·JSON 등)을 가진 시트는 다시 굽거나 가져올 때 기본 쌍의 소유만 알아보므로, 스킨 쌍 결과가 지워지거나 덮일 수 있습니다.
            if (SpriteSheetBaker.GetSourceKind(skin.outputSheet) != SpriteSheetSourceKind.None)
            {
                return $"결과 시트 '{skin.outputSheet.name}' 는 자기 원본(폴더·JSON·이미지)을 가진 시트입니다. 스킨 쌍의 결과 시트로는 변형 에셋의 결과 시트처럼 원본이 없는 시트를 쓰세요.";
            }

            foreach (SpriteTimelineSkin other in asset.Skins)
            {
                if (other == null || ReferenceEquals(other, skin))
                {
                    continue;
                }

                if (other.outputSheet == skin.outputSheet)
                {
                    return $"결과 시트 '{skin.outputSheet.name}' 를 다른 스킨 쌍 '{other.DisplayName}' 도 씁니다. 쌍마다 결과 시트가 달라야 합니다.";
                }

                if (string.Equals(other.id, skin.id, StringComparison.Ordinal))
                {
                    return "스킨 쌍의 id 가 다른 쌍과 겹칩니다. 쌍을 지우고 다시 만드세요.";
                }
            }

            //== 다른 타임라인 에셋(복제한 에셋 등)이 같은 결과 시트를 쓰면 같은 이름의 결과가 서로 충돌합니다.
            //== 이미 이 쌍이 그 시트에 구워 둔 원래 에셋은 막지 않고, 기록이 없거나 복제해 물려받은 기록뿐인 쪽만 막습니다.
            bool ownsOutput = skin.BakedSheet == skin.outputSheet && !IsDuplicatedOwner(asset, AssetDatabase.GetAssetPath(asset));
            foreach (SpriteTimelineAsset otherAsset in ownsOutput ? new List<SpriteTimelineAsset>() : GetAllAssets())
            {
                if (otherAsset == null || otherAsset == asset)
                {
                    continue;
                }

                if (otherAsset.Sheet == skin.outputSheet)
                {
                    return $"결과 시트 '{skin.outputSheet.name}' 를 다른 타임라인 에셋 '{otherAsset.name}' 이 기본 Sheet 로 씁니다. 결과 시트를 바꾸세요.";
                }

                foreach (SpriteTimelineSkin other in otherAsset.Skins)
                {
                    if (other != null && other.outputSheet == skin.outputSheet)
                    {
                        return $"결과 시트 '{skin.outputSheet.name}' 를 다른 타임라인 에셋 '{otherAsset.name}' 의 스킨 쌍 '{other.DisplayName}' 도 씁니다. 복제한 에셋이면 이 쌍의 결과 시트를 새로 만드세요.";
                    }
                }
            }

            return null;
        }

        /// <summary>새 스킨 쌍을 만들어 목록 끝에 더합니다(Undo 기록). 결과 시트를 재료로도 씁니다.</summary>
        public static SpriteTimelineSkin AddSkin(SpriteTimelineAsset asset, SpriteSheetAsset outputSheet)
        {
            Undo.RecordObject(asset, "스킨 쌍 추가");
            SpriteTimelineSkin skin = new SpriteTimelineSkin { id = Guid.NewGuid().ToString("N").Substring(0, 8), outputSheet = outputSheet };
            asset.Skins.Add(skin);
            EditorUtility.SetDirty(asset);
            return skin;
        }

        /// <summary>
        /// 스킨 쌍의 결과 시트를 바꿉니다. 이전 결과 시트에 이 쌍이 넣은 결과가 있으면 지울지 묻고, 어느 쪽이든 쌍의 소유 기록은 지웁니다(기본 쌍의 ChangeSheet 와 같은 규칙).
        /// </summary>
        public static void ChangeSkinOutput(SpriteTimelineAsset asset, SpriteTimelineSkin skin, SpriteSheetAsset newOutput)
        {
            if (asset == null || skin == null || skin.outputSheet == newOutput)
            {
                return;
            }

            Undo.RecordObject(asset, "스킨 결과 시트 바꾸기");
            EnsureOwnerGuid(asset, AssetDatabase.GetAssetPath(asset));
            SpriteTimelineBakeTarget target = new SpriteTimelineBakeTarget(asset, skin);
            SpriteSheetAsset oldSheet = skin.BakedSheet;
            if (oldSheet != null && (skin.OwnedClips.Count > 0 || skin.OwnedFrames.Count > 0)
                && EditorUtility.DisplayDialog("스킨 결과 시트 바꾸기", $"이전 결과 시트 '{oldSheet.name}' 에 이 스킨 쌍이 넣은 애니메이션 {skin.OwnedClips.Count} 개, 프레임 {skin.OwnedFrames.Count} 개가 있습니다. 지울까요?\n\n남겨 두면 더는 이 쌍이 관리하지 않으며, 그 프레임의 스프라이트는 이 타임라인 에셋의 하위 에셋이라 다음 굽기에서 다른 그림으로 바뀌거나 사라질 수 있습니다(사라지면 빈 프레임으로 남습니다).", "지우기", "남겨 두기"))
            {
                Undo.RecordObject(oldSheet, "스킨 결과 시트 바꾸기");
                RemoveOutput(target, oldSheet);
            }

            skin.ClearOwnedOutput();
            skin.outputSheet = newOutput;
            EditorUtility.SetDirty(asset);
        }

        /// <summary>
        /// 스킨 쌍을 목록에서 뺍니다. removeOutput 이면 그 쌍이 결과 시트에 넣은 프레임·애니메이션과, 표시가 있는 텍스처, 하위 스프라이트도 지웁니다.
        /// </summary>
        public static void RemoveSkin(SpriteTimelineAsset asset, SpriteTimelineSkin skin, bool removeOutput)
        {
            if (asset == null || skin == null)
            {
                return;
            }

            string assetPath = AssetDatabase.GetAssetPath(asset);
            SpriteTimelineBakeTarget target = new SpriteTimelineBakeTarget(asset, skin);
            if (removeOutput)
            {
                if (skin.BakedSheet != null)
                {
                    RemoveOutput(target, skin.BakedSheet);
                }

                string stamp = PageStampPrefix + asset.OwnerGuid + target.StampSuffix;
                foreach (Texture2D page in target.Pages)
                {
                    string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                    if (!string.IsNullOrEmpty(pagePath) && IsStamped(pagePath, stamp))
                    {
                        AssetDatabase.DeleteAsset(pagePath);
                    }
                }

                foreach (UnityEngine.Object subAsset in AssetDatabase.LoadAllAssetRepresentationsAtPath(assetPath))
                {
                    if (subAsset is Sprite sprite && target.OwnsSpriteName(sprite.name))
                    {
                        UnityEngine.Object.DestroyImmediate(sprite, true);
                    }
                }
            }

            asset.Skins.Remove(skin);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            //== 굽기 결과처럼 Undo 로 되돌릴 수 없는 변경이라 기록을 지웁니다.
            Undo.ClearUndo(asset);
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
            return asset != null && IsPartial(new SpriteTimelineBakeTarget(asset));
        }

        /// <summary>이 대상의 마지막 굽기에서 실패한 타임라인이 있었는지.</summary>
        public static bool IsPartial(SpriteTimelineBakeTarget target)
        {
            string signature = target?.BakedSignature;
            return signature != null && signature.EndsWith(PartialSuffix, StringComparison.Ordinal);
        }

        /// <summary>타임라인, 굽기 설정, 시트, 재료 프레임과 텍스처를 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteTimelineAsset asset)
        {
            return ComputeSignature(new SpriteTimelineBakeTarget(asset));
        }

        /// <summary>
        /// 대상의 요약. 기본 쌍은 예전과 글자까지 같은 값이라 기존 에셋이 다시 굽기 필요로 바뀌지 않습니다.
        /// 스킨 쌍은 재료 시트로 같은 계산을 하고 끝에 쌍 id 와 결과 시트를 덧붙입니다.
        /// </summary>
        public static string ComputeSignature(SpriteTimelineBakeTarget target)
        {
            return ComputeSignature(target, null);
        }

        /// <summary>
        /// 대상의 요약. cache 가 있으면 타임라인 부분(타임라인 JSON 과 블록이 쓰는 이름)을 다시 만들지 않고 씁니다. cache 는 같은 에셋의 것이어야 합니다.
        /// </summary>
        public static string ComputeSignature(SpriteTimelineBakeTarget target, SignatureCache cache)
        {
            SpriteTimelineAsset asset = target.Asset;
            if (cache == null || cache.Asset != asset)
            {
                cache = new SignatureCache(asset);
            }

            StringBuilder builder = new StringBuilder();
            builder.Append(cache.OutputJson);
            if (!target.IsDefault)
            {
                SpriteSheetAsset output = target.Output;
                builder.Append("|skin:").Append(target.Skin.id).Append("|out:").Append(output != null ? AssetDatabase.GetAssetPath(output) : "null");
            }

            SpriteSheetAsset sheet = target.Material;
            if (sheet == null)
            {
                builder.Append("|sheet:null");
                return Hash128.Compute(builder.ToString()).ToString();
            }

            builder.Append("|sheet:").Append(AssetDatabase.GetAssetPath(sheet));
            builder.Append('|').Append(sheet.BakedSignature);
            builder.Append('|').Append(FormatFloat(sheet.DefaultFps));
            builder.Append('|').Append(SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings));

            //== 타임라인 내용과, 블록이 쓰는 애니메이션과 프레임(꺼진 레이어 포함). 애니메이션이 쓰는 프레임은 재료 시트마다 다르므로 여기서 더합니다.
            builder.Append(cache.TimelineText);
            List<string> frameNames = new List<string>(cache.FrameNames);
            HashSet<string> seenFrames = new HashSet<string>(cache.FrameNames, StringComparer.Ordinal);
            foreach (string clipName in cache.ClipNames)
            {
                SpriteClip clip = sheet.FindClip(clipName);
                builder.Append("|C").Append(clipName).Append(':').Append(clip != null ? JsonUtility.ToJson(clip) : "null");
                if (clip?.frames == null)
                {
                    continue;
                }

                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    if (clipFrame != null && !string.IsNullOrEmpty(clipFrame.frame) && seenFrames.Add(clipFrame.frame))
                    {
                        frameNames.Add(clipFrame.frame);
                    }
                }
            }

            List<string> texturePaths = new List<string>();
            foreach (string frameName in frameNames)
            {
                AppendFrameSignature(builder, sheet, frameName, texturePaths);
            }

            foreach (string texturePath in texturePaths)
            {
                builder.Append("|X").Append(texturePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(texturePath).ToString());
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        /// <summary>타임라인이나 재료가 마지막 굽기 뒤에 바뀌었거나, 구운 결과가 시트에서 사라졌거나, 지난 굽기가 일부 실패했는지.</summary>
        public static bool IsStale(SpriteTimelineAsset asset)
        {
            return asset != null && IsStale(new SpriteTimelineBakeTarget(asset));
        }

        /// <summary>대상의 타임라인이나 재료가 마지막 굽기 뒤에 바뀌었거나, 구운 결과가 결과 시트에서 사라졌거나, 지난 굽기가 일부 실패했는지.</summary>
        public static bool IsStale(SpriteTimelineBakeTarget target)
        {
            return IsStale(target, null);
        }

        /// <summary>IsStale 과 같고, 같은 에셋의 여러 쌍을 볼 때 타임라인 부분의 요약(cache)을 함께 씁니다. 에셋을 고치지 않습니다.</summary>
        public static bool IsStale(SpriteTimelineBakeTarget target, SignatureCache cache)
        {
            SpriteTimelineAsset asset = target?.Asset;
            if (asset == null || target.Output == null || target.Material == null)
            {
                return false;
            }

            //== 에셋을 고치지 않고 확인만 합니다. 복제한 에셋(기록이 원본 것)은 기록을 버리기 전까지 언제나 다시 굽기 필요입니다.
            if (IsDuplicatedOwner(asset, AssetDatabase.GetAssetPath(asset)))
            {
                return true;
            }

            SpriteSheetAsset sheet = target.Output;
            if (string.IsNullOrEmpty(target.BakedSignature))
            {
                return asset.Timelines.Count > 0;
            }

            if (target.BakedSheet != sheet || target.BakedSignature != ComputeSignature(target, cache))
            {
                return true;
            }

            foreach (string clipName in target.OwnedClips)
            {
                if (sheet.FindClip(clipName) == null)
                {
                    return true;
                }
            }

            foreach (string frameName in target.OwnedFrames)
            {
                SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                if (frame == null || frame.sprite == null)
                {
                    return true;
                }
            }

            foreach (Texture2D page in target.Pages)
            {
                if (page == null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>이 시트를 대상으로 하는 타임라인 에셋 목록(경로 순). 프로젝트 검색 결과는 .asset 이 바뀔 때까지 캐시합니다.</summary>
        public static List<SpriteTimelineAsset> FindAssetsFor(SpriteSheetAsset sheet)
        {
            List<SpriteTimelineAsset> result = new List<SpriteTimelineAsset>();
            if (sheet == null)
            {
                return result;
            }

            foreach (SpriteTimelineAsset asset in GetAllAssets())
            {
                if (asset != null && asset.Sheet == sheet)
                {
                    result.Add(asset);
                }
            }

            return result;
        }

        /// <summary>
        /// 이 시트를 재료로 쓰는 굽기 대상(기본 쌍은 Sheet 가 이 시트, 스킨 쌍은 재료 시트가 이 시트). 에셋 경로 순, 에셋 안에서는 기본 쌍이 먼저입니다.
        /// </summary>
        public static List<SpriteTimelineBakeTarget> FindTargetsForMaterial(SpriteSheetAsset sheet)
        {
            List<SpriteTimelineBakeTarget> result = new List<SpriteTimelineBakeTarget>();
            if (sheet == null)
            {
                return result;
            }

            foreach (SpriteTimelineAsset asset in GetAllAssets())
            {
                if (asset == null)
                {
                    continue;
                }

                if (asset.Sheet == sheet)
                {
                    result.Add(new SpriteTimelineBakeTarget(asset));
                }

                foreach (SpriteTimelineSkin skin in asset.Skins)
                {
                    if (skin != null && skin.outputSheet != null && skin.MaterialSheet == sheet)
                    {
                        result.Add(new SpriteTimelineBakeTarget(asset, skin));
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// 이 시트에 결과를 넣는 굽기 대상(기본 쌍은 Sheet 가 이 시트, 스킨 쌍은 결과 시트가 이 시트).
        /// </summary>
        public static List<SpriteTimelineBakeTarget> FindTargetsForOutput(SpriteSheetAsset sheet)
        {
            List<SpriteTimelineBakeTarget> result = new List<SpriteTimelineBakeTarget>();
            if (sheet == null)
            {
                return result;
            }

            foreach (SpriteTimelineAsset asset in GetAllAssets())
            {
                if (asset == null)
                {
                    continue;
                }

                if (asset.Sheet == sheet)
                {
                    result.Add(new SpriteTimelineBakeTarget(asset));
                }

                foreach (SpriteTimelineSkin skin in asset.Skins)
                {
                    if (skin != null && skin.outputSheet == sheet)
                    {
                        result.Add(new SpriteTimelineBakeTarget(asset, skin));
                    }
                }
            }

            return result;
        }

        /// <summary>시트의 이 애니메이션을 어떤 타임라인 굽기 대상(기본·스킨 쌍)이 만들었는지. 변형 에셋이 타임라인 결과를 옮기지 않을 때 씁니다.</summary>
        public static bool IsTimelineOutputClip(List<SpriteTimelineBakeTarget> targets, string clipName)
        {
            foreach (SpriteTimelineBakeTarget target in targets)
            {
                if (target.OwnsClip(clipName))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>시트의 이 프레임을 어떤 타임라인 에셋이 만들었는지. 스프라이트가 타임라인 에셋의 하위 에셋이거나, 스프라이트가 없고 어떤 대상의 소유 목록에 있으면 그렇습니다.</summary>
        public static bool IsTimelineOutputFrame(List<SpriteTimelineBakeTarget> targets, SpriteFrame frame)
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

            foreach (SpriteTimelineBakeTarget target in targets)
            {
                if (target.OwnsFrame(frame.name))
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
                //== 포기한 대상은 (에셋, 쌍 id) 로 기억합니다. 기본 쌍의 id 는 빈 문자열입니다.
                HashSet<string> gaveUp = new HashSet<string>(StringComparer.Ordinal);
                HashSet<SpriteTimelineAsset> duplicated = new HashSet<SpriteTimelineAsset>();
                for (int pass = 0; pass < MaxRebakePasses; pass++)
                {
                    bool bakedAny = false;
                    foreach (SpriteTimelineBakeTarget target in FindTargetsForMaterial(sheet))
                    {
                        SpriteTimelineAsset asset = target.Asset;
                        string key = AssetDatabase.GetAssetPath(asset) + "#" + (target.IsDefault ? string.Empty : target.Skin.id);

                        //== 실패한 대상은 이 대상만 건너뜁니다. 같은 에셋의 다른 쌍은 계속 굽습니다.
                        if (gaveUp.Contains(key) || duplicated.Contains(asset))
                        {
                            continue;
                        }

                        //== 복제한 에셋이라 물려받은 기록을 방금 버렸으면 자동으로 굽지 않습니다(원본과 같은 결과 시트에 같은 이름으로 충돌만 남).
                        if (EnsureOwnerGuid(asset, AssetDatabase.GetAssetPath(asset)))
                        {
                            duplicated.Add(asset);
                            string message = $"타임라인 에셋 '{asset.name}' 은 복제한 에셋이라 물려받은 굽기 기록을 버렸고, 자동으로 굽지 않았습니다. 원본과 같은 결과 시트를 가리키면 이름이 충돌하니 시트나 스킨 쌍의 결과 시트를 바꾼 뒤 구우세요.";
                            Debug.LogWarning("[SpriteTimeline] " + message, asset);
                            sheetReport?.Warnings.Add(message);
                            continue;
                        }

                        if ((string.IsNullOrEmpty(target.BakedSignature) && target.BakedSheet == null) || !IsStale(target))
                        {
                            continue;
                        }

                        bakedAny = true;
                        SpriteSheetBaker.Report report = Bake(target);
                        if (!report.Success)
                        {
                            gaveUp.Add(key);
                            Debug.LogError($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{target.Label}' 을 다시 굽다 실패했습니다: {report.Error}", asset);
                            sheetReport?.Warnings.Add($"타임라인 '{target.Label}' 다시 굽기 실패: {report.Error}");
                        }
                        else if (IsPartial(target))
                        {
                            gaveUp.Add(key);
                            Debug.LogWarning($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{target.Label}' 을 다시 구웠지만 일부 타임라인이 실패했습니다.\n{string.Join("\n", report.Warnings)}", asset);
                            sheetReport?.Warnings.Add($"타임라인 '{target.Label}' 일부 실패. 타임라인 창에서 확인하세요.");
                        }
                        else
                        {
                            Debug.Log($"[SpriteTimeline] 시트 '{sheet.name}' 가 바뀌어 '{target.Label}' 을 다시 구웠습니다. 결과 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.", asset);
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

            Undo.RecordObject(asset, "시트 바꾸기");
            EnsureOwnerGuid(asset, AssetDatabase.GetAssetPath(asset));
            SpriteSheetAsset oldSheet = asset.BakedSheet;
            if (oldSheet != null && (asset.OwnedClips.Count > 0 || asset.OwnedFrames.Count > 0))
            {
                bool remove = EditorUtility.DisplayDialog(
                    "시트 바꾸기",
                    $"이전 시트 '{oldSheet.name}' 에 이 타임라인 에셋이 넣은 애니메이션 {asset.OwnedClips.Count} 개, 프레임 {asset.OwnedFrames.Count} 개가 있습니다. 지울까요?\n\n남겨 두면 더는 이 에셋이 관리하지 않으며, 다음 굽기에서 그 프레임의 스프라이트가 바뀌거나 사라질 수 있습니다.",
                    "지우기",
                    "남겨 두기");
                if (remove)
                {
                    Undo.RecordObject(oldSheet, "시트 바꾸기");
                    RemoveOutput(asset, oldSheet);
                }
            }

            asset.ClearOwnedOutput();
            asset.Sheet = newSheet;
            EditorUtility.SetDirty(asset);
        }

        #endregion

        #region Internal API

        /// <summary>타임라인 에셋이 구운 텍스처인지. 임포터 userData 의 표시로 확인합니다.</summary>
        internal static bool IsTimelinePage(string texturePath)
        {
            return AssetImporter.GetAtPath(texturePath) is TextureImporter importer
                && importer.userData != null
                && importer.userData.StartsWith(PageStampPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// 시트 가져오기가 태그를 실제로 이 이름의 애니메이션에 적용하기 직전에 부릅니다. 타임라인 에셋이 만든 애니메이션이면 그 에셋의 소유에서 빼고 true 를 돌려줍니다.
        /// 그러면 다음 타임라인 굽기는 태그의 애니메이션을 덮어쓰지 않고 이름 충돌을 알립니다.
        /// </summary>
        internal static bool ReleaseClipName(List<SpriteTimelineAsset> owners, string clipName, SpriteSheetBaker.Report report)
        {
            bool released = false;
            foreach (SpriteTimelineAsset asset in owners)
            {
                if (asset == null || !asset.OwnsClip(clipName))
                {
                    continue;
                }

                asset.ReleaseClip(clipName);
                EditorUtility.SetDirty(asset);
                released = true;
                report.Warnings.Add($"태그 '{clipName}' 가 타임라인 에셋 '{asset.name}' 이 만든 애니메이션과 이름이 같아 태그 내용으로 새로 만들었습니다. 타임라인 이름을 바꾸고 다시 구우세요.");
            }

            return released;
        }

        //== 타임라인 이름과 같은 애니메이션이 이미 있을 때 원인별 안내: JSON 태그로 만든 것, 칸이 모두 사라진 빈 애니메이션, 그 밖.
        private static string DescribeClipConflict(SpriteSheetAsset sheet, string name)
        {
            List<string> imported = sheet.BakeSettings.importedClips;
            if (imported != null && imported.Contains(name))
            {
                return $"JSON 태그 또는 이름 묶음 '{name}' 와 이름이 같습니다. 태그나 타임라인 이름을 바꾸세요.";
            }

            if (SpriteSheetImporter.HasOnlyMissingFrames(sheet, sheet.FindClip(name)))
            {
                return $"빈 애니메이션 '{name}' 가 남아 있습니다. 시트 다시 가져오기로 정리되지 않으면 시트 편집 창에서 지우세요.";
            }

            return $"시트에 이 타임라인 에셋이 만들지 않은 애니메이션 '{name}' 이 이미 있어 덮어쓰지 않습니다. 타임라인 이름을 바꾸세요.";
        }

        /// <summary>이 프레임이 이 타임라인 에셋이 만든 것인지. 스프라이트가 이 에셋의 하위 에셋이거나, 스프라이트가 사라졌고 이름이 소유 목록에 있으면(결과 시트가 지금 시트일 때) 그렇습니다.</summary>
        internal static bool IsOwnFrame(SpriteTimelineAsset asset, string assetPath, SpriteFrame frame)
        {
            return IsOwnFrame(new SpriteTimelineBakeTarget(asset), assetPath, frame);
        }

        /// <summary>이 프레임이 이 대상(기본·스킨 쌍)이 만든 것인지. 스프라이트가 에셋의 하위 에셋이고 이름이 이 쌍의 것이거나, 스프라이트가 사라졌고 이름이 소유 목록에 있으면 그렇습니다.</summary>
        internal static bool IsOwnFrame(SpriteTimelineBakeTarget target, string assetPath, SpriteFrame frame)
        {
            if (frame == null)
            {
                return false;
            }

            if (frame.sprite != null)
            {
                return AssetDatabase.GetAssetPath(frame.sprite) == assetPath && target.OwnsSpriteName(frame.sprite.name);
            }

            return target.OwnsFrame(frame.name);
        }

        /// <summary>타임라인 에셋 목록 캐시를 비웁니다. .asset 이 임포트·삭제·이동되면 부릅니다.</summary>
        internal static void InvalidateAssetCache()
        {
            _allAssets = null;
        }

        #endregion

        #region Private Helpers - Ownership

        //== 기록된 GUID 가 있고 지금 GUID 와 다른지(복제한 에셋). 에셋을 고치지 않습니다.
        private static bool IsDuplicatedOwner(SpriteTimelineAsset asset, string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || string.IsNullOrEmpty(asset.OwnerGuid))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return !string.IsNullOrEmpty(guid) && asset.OwnerGuid != guid;
        }

        //== 에셋을 복제하면 소유 기록과 텍스처 목록이 원본 것을 가리키므로, GUID 가 다르면 물려받은 기록을 버리고 true 를 돌려줍니다.
        //== GUID 가 비어 있는 예전 에셋은 확인할 수 있는 소유만 남깁니다(MigrateLegacyOwnership).
        private static bool EnsureOwnerGuid(SpriteTimelineAsset asset, string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(guid) || asset.OwnerGuid == guid)
            {
                return false;
            }

            bool cleared = false;
            if (!string.IsNullOrEmpty(asset.OwnerGuid))
            {
                asset.ClearOwnedOutput();
                asset.Pages.Clear();

                //== 스킨 쌍의 기록과 텍스처도 원본 에셋 것이므로 함께 버립니다. 쌍 설정(재료·결과 시트)은 남깁니다.
                foreach (SpriteTimelineSkin skin in asset.Skins)
                {
                    if (skin != null)
                    {
                        skin.ClearOwnedOutput();
                        skin.pages?.Clear();
                    }
                }

                cleared = true;
            }
            else if (asset.OwnedFrames.Count > 0 || asset.OwnedClips.Count > 0)
            {
                MigrateLegacyOwnership(asset, assetPath);
            }

            asset.OwnerGuid = guid;
            EditorUtility.SetDirty(asset);
            return cleared;
        }

        //== GUID 기록이 없던 때의 소유 목록을 확인합니다. 프레임은 결과 시트(없으면 대상 시트)의 그 프레임 스프라이트가 이 에셋의 하위 에셋일 때만,
        //== 애니메이션은 모든 칸이 그런 프레임일 때만 남기고 나머지는 버립니다.
        private static void MigrateLegacyOwnership(SpriteTimelineAsset asset, string assetPath)
        {
            SpriteSheetAsset sheet = asset.BakedSheet != null ? asset.BakedSheet : asset.Sheet;
            if (sheet == null)
            {
                asset.ClearOwnedOutput();
                return;
            }

            sheet.MarkDirty();
            HashSet<string> frames = new HashSet<string>(StringComparer.Ordinal);
            foreach (string frameName in asset.OwnedFrames)
            {
                SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                if (frame != null && frame.sprite != null && AssetDatabase.GetAssetPath(frame.sprite) == assetPath)
                {
                    frames.Add(frameName);
                }
            }

            List<string> clips = new List<string>();
            foreach (string clipName in asset.OwnedClips)
            {
                SpriteClip clip = sheet.FindClip(clipName);
                if (clip?.frames == null || clip.frames.Count == 0)
                {
                    continue;
                }

                bool allOwn = true;
                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    if (clipFrame == null || !frames.Contains(clipFrame.frame))
                    {
                        allOwn = false;
                        break;
                    }
                }

                if (allOwn)
                {
                    clips.Add(clipName);
                }
            }

            asset.SetOwnedOutput(sheet, new List<string>(frames), clips);
        }

        //== 이 에셋이 시트에 넣은 프레임과 애니메이션을 시트에서 뺍니다. 같은 이름의 애니메이션이 여럿이면 첫 번째만 뺍니다.
        private static void RemoveOutput(SpriteTimelineAsset asset, SpriteSheetAsset sheet)
        {
            RemoveOutput(new SpriteTimelineBakeTarget(asset), sheet);
        }

        private static void RemoveOutput(SpriteTimelineBakeTarget target, SpriteSheetAsset sheet)
        {
            string assetPath = AssetDatabase.GetAssetPath(target.Asset);
            EnsureOwnerGuid(target.Asset, assetPath);
            HashSet<string> ownedFrames = new HashSet<string>(target.OwnedFrames, StringComparer.Ordinal);
            sheet.Frames.RemoveAll(frame => frame != null
                && (frame.sprite != null ? AssetDatabase.GetAssetPath(frame.sprite) == assetPath && target.OwnsSpriteName(frame.sprite.name) : ownedFrames.Contains(frame.name)));

            foreach (string clipName in target.OwnedClips)
            {
                int index = sheet.Clips.FindIndex(clip => clip != null && string.Equals(clip.name, clipName, StringComparison.Ordinal));
                if (index >= 0)
                {
                    sheet.Clips.RemoveAt(index);
                }
            }

            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
        }

        //== 캐시는 .asset 변경 알림으로 비우지만, 알림 전(같은 갱신 안에서 방금 만든 에셋 등)에도 맞도록 검색 결과 수가 다르면 다시 만듭니다. 검색은 불러오기보다 가볍습니다.
        private static List<SpriteTimelineAsset> GetAllAssets()
        {
            string[] guids = AssetDatabase.FindAssets("t:" + nameof(SpriteTimelineAsset));
            if (_allAssets != null && _allAssetGuidCount == guids.Length && !_allAssets.Exists(a => a == null))
            {
                return _allAssets;
            }

            _allAssetGuidCount = guids.Length;
            List<KeyValuePair<string, SpriteTimelineAsset>> found = new List<KeyValuePair<string, SpriteTimelineAsset>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                SpriteTimelineAsset asset = seen.Add(path) ? AssetDatabase.LoadAssetAtPath<SpriteTimelineAsset>(path) : null;
                if (asset != null)
                {
                    found.Add(new KeyValuePair<string, SpriteTimelineAsset>(path, asset));
                }
            }

            //== 정렬 키(경로)는 찾을 때 한 번만 구합니다.
            found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _allAssets = found.ConvertAll(pair => pair.Value);
            return _allAssets;
        }

        #endregion

        #region Private Helpers - Bake

        private static void BakeCore(SpriteTimelineBakeTarget target, SpriteSheetBaker.Report report)
        {
            SpriteTimelineAsset asset = target.Asset;
            string assetPath = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            if (string.IsNullOrEmpty(assetPath))
            {
                throw new BakeException("타임라인 에셋이 에셋으로 저장돼 있지 않습니다.");
            }

            if (!target.IsDefault)
            {
                string skinError = ValidateSkin(asset, target.Skin);
                if (skinError != null)
                {
                    throw new BakeException(skinError);
                }
            }

            //== sheet 는 결과를 넣을 시트, material 은 재료를 읽을 시트입니다. 기본 쌍은 둘이 같습니다.
            SpriteSheetAsset sheet = target.Output;
            SpriteSheetAsset material = target.Material;
            if (sheet == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(sheet)))
            {
                throw new BakeException(target.IsDefault ? "대상 시트가 없습니다. Sheet 를 지정하세요." : "스킨 쌍의 결과 시트가 없습니다.");
            }

            if (material == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(material)))
            {
                throw new BakeException("재료 시트가 없습니다.");
            }

            EnsureOwnerGuid(asset, assetPath);
            string guid = asset.OwnerGuid;

            //== 다른 곳에서 시트를 고친 뒤 이름 캐시와 재생용 시간표가 남아 있을 수 있으므로 비우고 시작합니다.
            sheet.MarkDirty();
            material.MarkDirty();

            SpriteTimelineOutputSettings settings = asset.Output;
            BakeContext context = new BakeContext
            {
                Report = report,
                Trim = settings.trimTransparent,
                MaxSize = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(64, settings.maxSize) + 1) / 2, 64, 8192),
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
                ShowProgress(context, $"'{name}' 겹치는 중 {index + 1}/{asset.Timelines.Count}", (float)index / Mathf.Max(1, asset.Timelines.Count) * 0.6f);
                if (string.IsNullOrEmpty(name))
                {
                    report.Warnings.Add($"{index} 번 타임라인의 이름이 비어 있어 건너뜁니다. 이름이 결과 애니메이션 이름이 됩니다.");
                    hasFailures = true;
                    continue;
                }

                //== 결과 프레임 이름이 스프라이트 이름이 되는데, "@" 로 시작하는 스프라이트는 스킨 쌍의 것으로 가려지므로 기본 쌍이 자기 결과를 알아보지 못합니다.
                //== 예전 결과를 남기지 않고(keepNames 에 넣지 않음) 소유 목록에서 빼 이번 굽기에서 정리합니다. 남기면 알아보지 못하는 스프라이트가 계속 남습니다.
                if (name[0] == SpriteTimelineBakeTarget.SkinSpriteMark)
                {
                    report.Warnings.Add($"타임라인 이름 '{name}' 이 '{SpriteTimelineBakeTarget.SkinSpriteMark}' 로 시작해 건너뛰고 예전 결과를 지웁니다. 이 기호는 스킨 쌍의 결과 표시에 씁니다. 이름을 바꾸세요.");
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
                    if (sheet.FindClip(name) != null && !target.OwnsClip(name))
                    {
                        throw new BakeException(DescribeClipConflict(sheet, name));
                    }

                    SpriteTimelineResolver.Result resolved = SpriteTimelineResolver.Resolve(asset, timeline, material, target.MaterialOwnsFrame, target.MaterialOwnsClip);
                    if (resolved.IsEmpty)
                    {
                        report.Warnings.Add($"'{name}': {resolved.Error} 이 타임라인은 건너뛰고 예전 결과를 그대로 둡니다.");
                        keepNames.Add(name);
                        continue;
                    }

                    if (resolved.Error != null)
                    {
                        throw new BakeException(resolved.Error);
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
                        if (existing != null && !IsOwnFrame(target, assetPath, existing))
                        {
                            throw new BakeException($"시트에 이 타임라인 에셋이 만들지 않은 프레임 '{frameName}' 이 이미 있어 덮어쓰지 않습니다. 타임라인 이름을 바꾸세요.");
                        }

                        if (outputNames.Contains(frameName))
                        {
                            throw new BakeException($"결과 프레임 이름 '{frameName}' 이 다른 타임라인의 결과와 겹칩니다. 타임라인 이름을 바꾸세요.");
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
                catch (BakeException exception)
                {
                    report.Warnings.Add($"타임라인 '{name}' 실패: {exception.Message} 예전 결과를 그대로 둡니다.");
                    keepNames.Add(name);
                    hasFailures = true;
                }
            }

            //== 2. 실패하거나 건너뛴 타임라인의 예전 애니메이션과 프레임을 그대로 옮겨 실습니다. 텍스처를 다시 쓰므로 예전 그림을 읽어 함께 배치합니다.
            HashSet<string> keptClips = CarryOverKept(target, assetPath, sheet, keepNames, context, outputs, outputNames, uniqueByHash, uniques);

            //== 3. 배치와 텍스처 쓰기
            int extrude = Mathf.Clamp(settings.extrude, 0, 16);
            int padding = Mathf.Clamp(settings.padding, 0, 16);
            foreach (Unique unique in uniques)
            {
                if (unique.Image.Width + extrude * 2 + padding > context.MaxSize || unique.Image.Height + extrude * 2 + padding > context.MaxSize)
                {
                    throw new BakeException($"'{unique.Name}' ({unique.Image.Width}x{unique.Image.Height}) 가 최대 크기 {context.MaxSize} 보다 큽니다. Max Size 를 늘리세요.");
                }
            }

            ShowProgress(context, "배치 중", 0.65f);
            List<Vector2Int> pageSizes = Pack(uniques, extrude, padding, context.MaxSize, sheet.BakeSettings.powerOfTwo);
            List<Texture2D> pages = WritePages(target, assetPath, guid, uniques, pageSizes, extrude, sheet.BakeSettings, context);

            //== 4. 스프라이트, 시트의 프레임과 애니메이션
            ShowProgress(context, "스프라이트 만드는 중", 0.9f);
            UpdateSprites(target, assetPath, uniques, pages, extrude, sheet.BakeSettings);
            SpriteSheetAsset previousSheet = target.BakedSheet;
            UpdateSheet(target, assetPath, sheet, outputs, clips, keptClips, report);

            target.Pages.Clear();
            target.Pages.AddRange(pages);
            target.BakedSignature = ComputeSignature(target) + (hasFailures ? PartialSuffix : string.Empty);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            //== 굽기는 Undo 로 되돌릴 수 없으므로, Undo 가 소유 기록만 되돌려 시트와 어긋나지 않게 두 에셋의 Undo 기록을 지웁니다.
            Undo.ClearUndo(asset);
            Undo.ClearUndo(sheet);
            if (material != sheet)
            {
                Undo.ClearUndo(material);
            }

            if (previousSheet != null && previousSheet != sheet)
            {
                Undo.ClearUndo(previousSheet);
            }

            report.Success = true;
            report.FrameCount = outputs.Count;
            report.UniqueCount = uniques.Count;
            report.PageCount = pages.Count;
        }

        //== 실패하거나 건너뛴 타임라인 이름의 예전 애니메이션(이 에셋 소유)을 남기고, 그 애니메이션이 쓰는 이 에셋의 프레임을 예전 그림 그대로 결과에 넣습니다.
        private static HashSet<string> CarryOverKept(SpriteTimelineBakeTarget target, string assetPath, SpriteSheetAsset sheet, List<string> keepNames, BakeContext context,
            List<OutputFrame> outputs, HashSet<string> outputNames, Dictionary<ulong, List<Unique>> uniqueByHash, List<Unique> uniques)
        {
            HashSet<string> kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (string clipName in keepNames)
            {
                SpriteClip clip = target.OwnsClip(clipName) ? sheet.FindClip(clipName) : null;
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
                    if (frame == null || frame.sprite == null || !IsOwnFrame(target, assetPath, frame))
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

        private static void ShowProgress(BakeContext context, string info, float progress)
        {
            //== 진행 표시줄은 자주 그리면 느리므로 0.1 초에 한 번만 바꿉니다.
            double now = EditorApplication.timeSinceStartup;
            if (now - context.LastProgressTime < 0.1d)
            {
                return;
            }

            context.LastProgressTime = now;
            EditorUtility.DisplayProgressBar("타임라인 굽기", info, progress);
        }

        #endregion

        #region Private Helpers - Composite

        //== 구간의 레이어를 아래부터 겹칩니다. 좌표는 원점(맨 아래 레이어의 반올림한 피벗)이 0 인 정수 픽셀(오른쪽, 위쪽 양수)입니다.
        //== 같은 스프라이트를 같은 자리에 놓은 구간은 앞서 만든 그림을 다시 씁니다.
        private static Composite BuildComposite(SpriteTimelineResolver.Segment segment, BakeContext context)
        {
            StringBuilder key = context.KeyBuilder;
            key.Clear();
            foreach (SpriteTimelineResolver.PlacedLayer placed in segment.Layers)
            {
                key.Append(placed.Sprite.GetInstanceID()).Append(':').Append(placed.Placement.x).Append(',').Append(placed.Placement.y).Append(';');
            }

            //== 메모는 픽셀만 공유합니다. 같은 스프라이트를 쓰는 프레임이라도 기준점은 다를 수 있으므로, 기준점이 다르면 픽셀을 공유하는 얕은 복사본에 이 구간의 기준점을 붙입니다.
            string memoKey = key.ToString();
            if (context.CompositeMemo.TryGetValue(memoKey, out Composite memo))
            {
                if (SameSockets(memo.Sockets, segment.Sockets))
                {
                    return memo;
                }

                return new Composite { Pixels = memo.Pixels, Width = memo.Width, Height = memo.Height, Pivot = memo.Pivot, Hash = memo.Hash, Sockets = segment.Sockets };
            }

            RectInt bounds = new RectInt(0, 0, 1, 1);
            for (int i = 0; i < segment.Layers.Count; i++)
            {
                SpriteTimelineResolver.PlacedLayer placed = segment.Layers[i];
                RectInt rect = new RectInt(placed.Origin, placed.TextureRect.size);
                bounds = i == 0 ? rect : Union(bounds, rect);
            }

            //== 블록 위치를 크게 잘못 넣으면 그림이 커져 메모리를 많이 잡으므로 크기를 먼저 확인합니다.
            int width = Mathf.Max(1, bounds.width);
            int height = Mathf.Max(1, bounds.height);
            if (width > context.MaxSize || height > context.MaxSize || (long)width * height > MaxCompositeArea)
            {
                throw new BakeException($"{segment.StartMs} ms 구간의 겹친 그림({width}x{height})이 최대 크기 {context.MaxSize} 를 넘습니다. 블록 위치(offset)를 확인하세요.");
            }

            int area = width * height;
            if (context.Scratch.Length < area)
            {
                context.Scratch = new Color32[area];
            }
            else
            {
                Array.Clear(context.Scratch, 0, area);
            }

            Color32[] pixels = context.Scratch;
            foreach (SpriteTimelineResolver.PlacedLayer placed in segment.Layers)
            {
                TexturePixels texture = GetTexturePixels(context, placed.Sprite.texture);
                RectInt source = placed.TextureRect;
                if (source.x < 0 || source.y < 0 || source.xMax > texture.Width || source.yMax > texture.Height)
                {
                    throw new BakeException($"프레임 '{placed.Frame.name}' 의 스프라이트 영역이 텍스처 밖입니다. 시트를 다시 구워 보세요.");
                }

                int destX = placed.Origin.x - bounds.x;
                int destY = placed.Origin.y - bounds.y;
                for (int y = 0; y < source.height; y++)
                {
                    int sourceRow = (source.y + y) * texture.Width + source.x;
                    int destRow = (destY + y) * width + destX;
                    for (int x = 0; x < source.width; x++)
                    {
                        pixels[destRow + x] = Blend(pixels[destRow + x], texture.Pixels[sourceRow + x]);
                    }
                }
            }

            Composite composite = Crop(pixels, width, height, context.Trim, out int minX, out int minY);
            composite.Sockets = segment.Sockets;

            //== 실제 피벗 = 원점(0) + 첫 레이어의 피벗 소수. 그림 왼쪽 아래 기준으로 바꿉니다.
            composite.Pivot = new Vector2(-(bounds.x + minX), -(bounds.y + minY)) + segment.PivotFraction;
            if (composite.Width == 1 && composite.Height == 1 && composite.Pixels[0].a == 0)
            {
                composite.Pivot = segment.PivotFraction;
            }

            composite.Hash = Hash(composite.Pixels, composite.Width, composite.Height, composite.Pivot);
            context.CompositeMemo.Add(memoKey, composite);
            return composite;
        }

        //== 투명한 가장자리를 잘라 냅니다(trim). 모두 투명하면 1x1 로 남깁니다. 투명 픽셀의 색은 지워 번짐과 같은 그림 찾기의 흔들림을 막습니다.
        private static Composite Crop(Color32[] pixels, int width, int height, bool trim, out int minX, out int minY)
        {
            minX = 0;
            minY = 0;
            int maxX = width - 1;
            int maxY = height - 1;
            if (trim)
            {
                minX = width;
                minY = height;
                maxX = -1;
                maxY = -1;
                for (int y = 0; y < height; y++)
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        if (pixels[row + x].a == 0)
                        {
                            continue;
                        }

                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            Composite composite = new Composite();
            if (maxX < 0)
            {
                minX = 0;
                minY = 0;
                composite.Pixels = new Color32[1];
                composite.Width = 1;
                composite.Height = 1;
                return composite;
            }

            int trimmedWidth = maxX - minX + 1;
            int trimmedHeight = maxY - minY + 1;
            Color32[] trimmed = new Color32[trimmedWidth * trimmedHeight];
            for (int y = 0; y < trimmedHeight; y++)
            {
                Array.Copy(pixels, (minY + y) * width + minX, trimmed, y * trimmedWidth, trimmedWidth);
            }

            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i].a == 0)
                {
                    trimmed[i] = default;
                }
            }

            composite.Pixels = trimmed;
            composite.Width = trimmedWidth;
            composite.Height = trimmedHeight;
            return composite;
        }

        //== 예전에 구운 프레임의 그림을 지금 텍스처에서 그대로 읽어 옵니다(실패한 타임라인의 결과를 남길 때).
        private static Composite CompositeFromSprite(SpriteFrame frame, BakeContext context)
        {
            Sprite sprite = frame.sprite;
            TexturePixels texture = GetTexturePixels(context, sprite.texture);
            Rect rect = sprite.rect;
            int x0 = SpriteTimelineResolver.RoundToInt(rect.x);
            int y0 = SpriteTimelineResolver.RoundToInt(rect.y);
            int width = Mathf.Max(1, SpriteTimelineResolver.RoundToInt(rect.width));
            int height = Mathf.Max(1, SpriteTimelineResolver.RoundToInt(rect.height));
            if (x0 < 0 || y0 < 0 || x0 + width > texture.Width || y0 + height > texture.Height)
            {
                throw new BakeException($"예전 결과 프레임 '{frame.name}' 의 영역이 텍스처 밖입니다. 이 타임라인을 고쳐 다시 구우세요.");
            }

            Color32[] pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                Array.Copy(texture.Pixels, (y0 + y) * texture.Width + x0, pixels, y * width, width);
            }

            List<SpriteSocket> sockets = new List<SpriteSocket>();
            if (frame.sockets != null)
            {
                foreach (SpriteSocket socket in frame.sockets)
                {
                    if (socket != null)
                    {
                        sockets.Add(new SpriteSocket { name = socket.name, position = socket.position });
                    }
                }
            }

            Composite composite = new Composite { Pixels = pixels, Width = width, Height = height, Pivot = sprite.pivot, Sockets = sockets };
            composite.Hash = Hash(pixels, width, height, composite.Pivot);
            return composite;
        }

        //== 위 픽셀(src)을 아래 픽셀(dst) 위에 겹칩니다. 알파 255 는 바꾸고, 0 은 건너뛰고, 그 사이는 일반 알파 합성을 정수로 반올림합니다.
        //== outA255 = sa*255 + da*(255-sa), a = (outA255+127)/255, c = (sc*sa*255 + dc*da*(255-sa) + outA255/2) / outA255 (정수 나눗셈).
        private static Color32 Blend(Color32 dst, Color32 src)
        {
            if (src.a == 255)
            {
                return src;
            }

            if (src.a == 0)
            {
                return dst;
            }

            int sa = src.a;
            int dstWeight = dst.a * (255 - sa);
            int outA255 = sa * 255 + dstWeight;
            int half = outA255 / 2;
            return new Color32(
                (byte)((src.r * sa * 255 + dst.r * dstWeight + half) / outA255),
                (byte)((src.g * sa * 255 + dst.g * dstWeight + half) / outA255),
                (byte)((src.b * sa * 255 + dst.b * dstWeight + half) / outA255),
                (byte)((outA255 + 127) / 255));
        }

        //== 텍스처 파일에서 원본 픽셀을 읽어 둡니다. 임포트 크기가 원본과 다르면 스프라이트 좌표가 어긋나므로 굽지 않습니다.
        private static TexturePixels GetTexturePixels(BakeContext context, Texture2D texture)
        {
            if (context.PixelCache.TryGetValue(texture, out TexturePixels found))
            {
                return found;
            }

            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path))
            {
                throw new BakeException($"텍스처 '{texture.name}' 가 프로젝트 에셋이 아니라 읽을 수 없습니다.");
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, context.Report);
            if (pixels == null)
            {
                throw new BakeException($"텍스처 '{path}' 를 읽을 수 없습니다.");
            }

            if (width != texture.width || height != texture.height)
            {
                throw new BakeException($"텍스처 '{path}' 의 원본 크기({width}x{height})가 임포트된 크기({texture.width}x{texture.height})와 다릅니다. 임포트 최대 크기를 원본보다 크게 하세요.");
            }

            found = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            context.PixelCache.Add(texture, found);
            return found;
        }

        //== 픽셀, 크기, 피벗, 기준점이 모두 같은 결과 프레임.
        private static OutputFrame FindSameFrame(Dictionary<ulong, List<OutputFrame>> frameByHash, Composite image)
        {
            if (!frameByHash.TryGetValue(image.Hash, out List<OutputFrame> candidates))
            {
                return null;
            }

            foreach (OutputFrame candidate in candidates)
            {
                if ((ReferenceEquals(candidate.Image, image) || SameImage(candidate.Image, image)) && SameSockets(candidate.Image.Sockets, image.Sockets))
                {
                    return candidate;
                }
            }

            return null;
        }

        //== 픽셀과 피벗이 같은 그림은 텍스처에 한 번만 넣습니다(타임라인이 달라도).
        private static void AttachUnique(OutputFrame output, Dictionary<ulong, List<Unique>> uniqueByHash, List<Unique> uniques)
        {
            if (!uniqueByHash.TryGetValue(output.Image.Hash, out List<Unique> candidates))
            {
                candidates = new List<Unique>();
                uniqueByHash.Add(output.Image.Hash, candidates);
            }

            Unique match = null;
            foreach (Unique candidate in candidates)
            {
                if (ReferenceEquals(candidate.Image.Pixels, output.Image.Pixels) || SameImage(candidate.Image, output.Image))
                {
                    match = candidate;
                    break;
                }
            }

            if (match == null)
            {
                match = new Unique { Name = output.Name, Image = output.Image };
                candidates.Add(match);
                uniques.Add(match);
            }

            match.Frames.Add(output);
            output.Unique = match;
        }

        private static bool SameImage(Composite a, Composite b)
        {
            if (a.Width != b.Width || a.Height != b.Height || a.Pivot != b.Pivot || a.Pixels.Length != b.Pixels.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Pixels.Length; i++)
            {
                Color32 p = a.Pixels[i];
                Color32 q = b.Pixels[i];
                if (p.r != q.r || p.g != q.g || p.b != q.b || p.a != q.a)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool SameSockets(List<SpriteSocket> a, List<SpriteSocket> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].name, b[i].name, StringComparison.Ordinal) || a[i].position != b[i].position)
                {
                    return false;
                }
            }

            return true;
        }

        private static ulong Hash(Color32[] pixels, int width, int height, Vector2 pivot)
        {
            //== FNV-1a 64 비트. 프로젝트 설정이 checked 여도 넘침을 허용하도록 unchecked 로 감쌉니다.
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                void Mix(uint value)
                {
                    unchecked
                    {
                        hash ^= value;
                        hash *= 1099511628211UL;
                    }
                }

                Mix((uint)width);
                Mix((uint)height);
                Mix((uint)pivot.x.GetHashCode());
                Mix((uint)pivot.y.GetHashCode());
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 c = pixels[i];
                    Mix((uint)c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24));
                }

                return hash;
            }
        }

        private static RectInt Union(RectInt a, RectInt b)
        {
            int xMin = Mathf.Min(a.xMin, b.xMin);
            int yMin = Mathf.Min(a.yMin, b.yMin);
            int xMax = Mathf.Max(a.xMax, b.xMax);
            int yMax = Mathf.Max(a.yMax, b.yMax);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        #endregion

        #region Private Helpers - Pages

        //== 큰 것부터 놓습니다. 남은 것이 모두 들어가는 가장 작은 크기를 찾고, 최대 크기에도 다 안 들어가면 들어가는 만큼 한 장을 채운 뒤 다음 장으로 넘어갑니다(시트 굽기와 같은 방식).
        private static List<Vector2Int> Pack(List<Unique> uniques, int extrude, int padding, int maxSize, bool powerOfTwo)
        {
            List<Unique> remaining = new List<Unique>(uniques);
            remaining.Sort((a, b) =>
            {
                int side = Mathf.Max(b.Image.Width, b.Image.Height).CompareTo(Mathf.Max(a.Image.Width, a.Image.Height));
                if (side != 0)
                {
                    return side;
                }

                int area = (b.Image.Width * b.Image.Height).CompareTo(a.Image.Width * a.Image.Height);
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

                //== 하나도 놓지 못하면 끝없이 돌므로 멈춥니다. 위에서 크기를 확인했으므로 생기지 않아야 합니다.
                if (placed.Count == 0)
                {
                    throw new BakeException("텍스처에 그림을 배치하지 못했습니다. Max Size 를 늘리세요.");
                }

                foreach (Unique unique in placed)
                {
                    remaining.Remove(unique);
                }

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
                int cellWidth = unique.Image.Width + extrude * 2 + padding;
                int cellHeight = unique.Image.Height + extrude * 2 + padding;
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

        //== 텍스처를 "에셋이름_번호.png" 로 씁니다. 예전 텍스처(표시가 있는 것)는 같은 파일을 덮어쓰고, 에셋 이름이나 위치가 바뀌었으면 새 경로로 옮깁니다.
        //== 내용이 같으면 쓰지도 다시 임포트하지도 않습니다. 표시가 없는 파일은 덮어쓰거나 지우지 않습니다.
        private static List<Texture2D> WritePages(SpriteTimelineBakeTarget target, string assetPath, string guid, List<Unique> uniques, List<Vector2Int> pageSizes, int extrude, SpriteSheetBakeSettings sheetSettings, BakeContext context)
        {
            string directory = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            string baseName = target.GetPageBaseName(Path.GetFileNameWithoutExtension(assetPath));
            string stamp = PageStampPrefix + guid + target.StampSuffix;
            List<string> oldPaths = new List<string>();
            foreach (Texture2D old in target.Pages)
            {
                string oldPath = old != null ? AssetDatabase.GetAssetPath(old) : null;
                if (!string.IsNullOrEmpty(oldPath) && IsStamped(oldPath, stamp))
                {
                    oldPaths.Add(oldPath);
                }
                else
                {
                    oldPaths.Add(null);
                }
            }

            //== 도트 그림(Point 필터)은 압축하면 색이 번지므로 처음 만들 때 압축하지 않습니다. 이후에는 사용자가 바꾼 설정을 유지합니다.
            TextureImporterCompression compression = sheetSettings.filterMode == FilterMode.Point ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed;
            List<string> pagePaths = new List<string>();
            for (int page = 0; page < pageSizes.Count; page++)
            {
                ShowProgress(context, $"텍스처 쓰는 중 {page + 1}/{pageSizes.Count}", 0.7f + 0.2f * page / pageSizes.Count);
                Vector2Int size = pageSizes[page];
                Color32[] pixels = new Color32[size.x * size.y];
                foreach (Unique unique in uniques)
                {
                    if (unique.Page == page)
                    {
                        Blit(unique, pixels, size.x, extrude);
                    }
                }

                string expected = $"{directory}/{baseName}_{page}.png";
                string pagePath = ResolvePagePath(page < oldPaths.Count ? oldPaths[page] : null, expected, stamp, pagePaths);
                //== 내용이 같으면 쓰지도 다시 임포트하지도 않습니다(시트 굽기와 같은 코드).
                bool isNew = SpriteSheetBaker.WritePage(pagePath, pixels, size);
                SpriteSheetBaker.ConfigureImporter(pagePath, size, sheetSettings, isNew, compression, stamp);
                pagePaths.Add(pagePath);
            }

            //== 장 수가 줄었으면 이 에셋이 만든(표시가 있는) 남는 텍스처를 지웁니다.
            foreach (string oldPath in oldPaths)
            {
                if (!string.IsNullOrEmpty(oldPath) && !pagePaths.Contains(oldPath) && File.Exists(FileUtil.GetPhysicalPath(oldPath)) && IsStamped(oldPath, stamp))
                {
                    AssetDatabase.DeleteAsset(oldPath);
                }
            }

            List<Texture2D> pages = new List<Texture2D>(pagePaths.Count);
            foreach (string pagePath in pagePaths)
            {
                Texture2D page = AssetDatabase.LoadAssetAtPath<Texture2D>(pagePath);
                if (page == null)
                {
                    throw new BakeException($"구운 텍스처 '{pagePath}' 를 불러오지 못했습니다.");
                }

                pages.Add(page);
            }

            return pages;
        }

        //== 이 번호의 텍스처를 쓸 경로를 정합니다.
        //== 예전 텍스처가 있으면 그것을 쓰되 기대 경로와 다르면(에셋 이름·위치 변경) 기대 경로로 옮깁니다. 없으면 기대 경로를 쓰고, 그 자리에 남의 파일이 있으면 다른 이름을 씁니다.
        internal static string ResolvePagePath(string oldPath, string expected, string stamp, List<string> taken)
        {
            bool expectedExists = File.Exists(FileUtil.GetPhysicalPath(expected));
            bool expectedIsOurs = expectedExists && IsStamped(expected, stamp) && !taken.Contains(expected);
            if (!string.IsNullOrEmpty(oldPath) && !taken.Contains(oldPath))
            {
                if (oldPath == expected)
                {
                    return oldPath;
                }

                if (!expectedExists && string.IsNullOrEmpty(AssetDatabase.MoveAsset(oldPath, expected)))
                {
                    return expected;
                }

                if (expectedIsOurs)
                {
                    return expected;
                }

                return oldPath;
            }

            if (!expectedExists || expectedIsOurs)
            {
                return expected;
            }

            return AssetDatabase.GenerateUniqueAssetPath(expected);
        }

        internal static bool IsStamped(string path, string stamp)
        {
            return AssetImporter.GetAtPath(path) is TextureImporter importer && importer.userData == stamp;
        }

        //== 그림을 칸에 복사하고, 가장자리 픽셀을 extrude 만큼 바깥으로 늘립니다.
        private static void Blit(Unique unique, Color32[] page, int pageWidth, int extrude)
        {
            Composite image = unique.Image;
            int originX = unique.Cell.x;
            int originY = unique.Cell.y;
            for (int y = -extrude; y < image.Height + extrude; y++)
            {
                int sourceY = Mathf.Clamp(y, 0, image.Height - 1);
                int destRow = (originY + extrude + y) * pageWidth + originX + extrude;
                for (int x = -extrude; x < image.Width + extrude; x++)
                {
                    page[destRow + x] = image.Pixels[sourceY * image.Width + Mathf.Clamp(x, 0, image.Width - 1)];
                }
            }
        }

        #endregion

        #region Private Helpers - Sheet

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다.
        //== 같은 에셋에 여러 쌍의 스프라이트가 함께 들어 있으므로, 이 쌍의 이름(SpritePrefix)인 스프라이트만 재사용하고 지웁니다.
        private static void UpdateSprites(SpriteTimelineBakeTarget target, string assetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, SpriteSheetBakeSettings sheetSettings)
        {
            SpriteTimelineAsset asset = target.Asset;
            string prefix = target.SpritePrefix;
            Dictionary<string, Sprite> existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<Sprite> all = new List<Sprite>();
            foreach (UnityEngine.Object subAsset in AssetDatabase.LoadAllAssetRepresentationsAtPath(assetPath))
            {
                if (!(subAsset is Sprite sprite) || !target.OwnsSpriteName(sprite.name))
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
            float pixelsPerUnit = sheetSettings.pixelsPerUnit > 0f ? sheetSettings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                Composite image = unique.Image;
                Texture2D texture = pages[unique.Page];
                Rect rect = new Rect(unique.Cell.x + extrude, unique.Cell.y + extrude, image.Width, image.Height);
                Vector2 pivot = new Vector2(image.Pivot.x / image.Width, image.Pivot.y / image.Height);
                Sprite created = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
                string spriteName = prefix + unique.Name.Replace('/', '.');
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
                    AssetDatabase.AddObjectToAsset(created, asset);
                    unique.Sprite = created;
                }

                used.Add(unique.Sprite);
            }

            foreach (Sprite sprite in all)
            {
                if (!used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }
        }

        //== 이 에셋이 예전에 넣은 프레임과 애니메이션을 빼고 새 결과를 넣습니다. 애니메이션은 예전 자리에 다시 넣어 목록 순서를 유지합니다.
        //== 같은 이름의 애니메이션이 여럿이면 첫 번째만 이 에셋의 것으로 보고 바꾸며, 나머지는 건드리지 않고 알립니다.
        private static void UpdateSheet(SpriteTimelineBakeTarget target, string assetPath, SpriteSheetAsset sheet, List<OutputFrame> outputs, List<SpriteClip> clips, HashSet<string> keptClips, SpriteSheetBaker.Report report)
        {
            sheet.Frames.RemoveAll(frame => IsOwnFrame(target, assetPath, frame));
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
                if (clip == null || !target.OwnsClip(clip.name))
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

            target.SetOwnedOutput(sheet, frameNames, clipNames);
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
        }

        #endregion

        #region Private Helpers - Signature

        private static void AppendFrameSignature(StringBuilder builder, SpriteSheetAsset sheet, string frameName, List<string> texturePaths)
        {
            builder.Append("|F").Append(frameName).Append(':');
            SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
            if (frame == null)
            {
                builder.Append("null");
                return;
            }

            Sprite sprite = frame.sprite;
            if (sprite == null)
            {
                builder.Append("nosprite");
            }
            else
            {
                Rect rect = sprite.rect;
                builder.Append(FormatFloat(rect.x)).Append(',').Append(FormatFloat(rect.y)).Append(',')
                    .Append(FormatFloat(rect.width)).Append(',').Append(FormatFloat(rect.height)).Append(',')
                    .Append(FormatFloat(sprite.pivot.x)).Append(',').Append(FormatFloat(sprite.pivot.y));

                string texturePath = sprite.texture != null ? AssetDatabase.GetAssetPath(sprite.texture) : null;
                builder.Append('@').Append(texturePath ?? "null");
                if (!string.IsNullOrEmpty(texturePath) && !texturePaths.Contains(texturePath))
                {
                    texturePaths.Add(texturePath);
                }
            }

            if (frame.sockets != null)
            {
                foreach (SpriteSocket socket in frame.sockets)
                {
                    if (socket != null)
                    {
                        builder.Append(';').Append(socket.name).Append('=').Append(FormatFloat(socket.position.x)).Append(',').Append(FormatFloat(socket.position.y));
                    }
                }
            }
        }

        private static string FormatFloat(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion
    }

    /// <summary>
    /// .asset 이 임포트·삭제·이동되면 타임라인 에셋 목록 캐시를 비웁니다.
    /// </summary>
    internal sealed class SpriteTimelineAssetPostprocessor : AssetPostprocessor
    {
        #region Unity Messages

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (HasAsset(importedAssets) || HasAsset(deletedAssets) || HasAsset(movedAssets))
            {
                SpriteTimelineBaker.InvalidateAssetCache();
            }
        }

        #endregion

        #region Private Helpers

        private static bool HasAsset(string[] paths)
        {
            foreach (string path in paths)
            {
                if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}
