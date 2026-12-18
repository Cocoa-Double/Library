using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 타임라인을 시간 구간으로 나누고, 구간마다 어느 레이어의 어떤 프레임을 어디에 그릴지 정합니다. 굽기와 타임라인 창의 미리보기가 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 시간은 모두 정수 밀리초입니다. 애니메이션의 칸 시작 시각은 SpriteSheetAsset 의 재생용 시간표(초)를 1000 배 해 반올림(짝수 쪽)합니다.
    /// 구간 경계는 블록의 시작과 끝, 애니메이션 블록 안에서 보이는 칸이 바뀌는 시각이며 [0, 길이) 로 자릅니다.
    /// </para>
    /// <para>
    /// 좌표는 정수 픽셀이며 오른쪽, 위쪽이 양수입니다. 레이어의 프레임은 피벗을 반올림(가운데 값은 짝수 쪽)한 픽셀이 배치 위치에 오도록 놓이고,
    /// 반올림으로 버린 피벗의 소수(PivotFraction, −0.5~0.5)는 따로 들고 다닙니다. 원점은 맨 아래 레이어의 반올림한 피벗이며,
    /// 결과 프레임의 실제 피벗은 원점 + 그 구간 첫 레이어의 소수입니다(구운 그림의 피벗도 이 소수를 그대로 가져 원래 프레임과 0.5 픽셀 어긋나지 않습니다).
    /// </para>
    /// <para>
    /// 배치 위치는 블록의 offset 에 기준점 맞춤 거리를 더한 것입니다. 기준점 맞춤 거리는 이미 놓인 아래 레이어 중 같은 이름의 기준점을 가진 가장 위 레이어 L 에 대해
    /// round(L.소수 + L.기준점 − 내 소수 − 내 기준점) + L.배치 이며, 반올림은 floor(v + 0.5) 라 가운데 값(0.5 픽셀)은 부호와 상관없이 늘 + 쪽(오른쪽, 위쪽)으로 갑니다.
    /// </para>
    /// </remarks>
    internal static class SpriteTimelineResolver
    {
        #region Nested Types

        /// <summary>애니메이션 하나를 밀리초 시간표로 바꾼 것.</summary>
        internal sealed class ClipSchedule
        {
            /// <summary>애니메이션 이름.</summary>
            public string Name;

            /// <summary>한 바퀴의 길이(ms). 1 이상.</summary>
            public int LengthMs;

            /// <summary>애니메이션의 반복 설정.</summary>
            public bool Loop;

            /// <summary>칸마다 시작 시각(ms). 왕복이면 되돌아오는 칸까지 들어 있습니다.</summary>
            public int[] StartsMs;

            /// <summary>칸마다 보일 시트 프레임. 시트에 없으면 null.</summary>
            public SpriteFrame[] Frames;

            /// <summary>칸마다 붙은 이벤트. 없으면 null.</summary>
            public SpriteEventKey[][] Events;

            /// <summary>칸 수.</summary>
            public int StepCount
            {
                get { return StartsMs.Length; }
            }
        }

        /// <summary>구간 안에서 그려지는 레이어 하나.</summary>
        internal sealed class PlacedLayer
        {
            /// <summary>레이어 번호(0 이 맨 아래).</summary>
            public int LayerIndex;

            /// <summary>레이어 안의 블록 번호.</summary>
            public int BlockIndex;

            /// <summary>그릴 시트 프레임.</summary>
            public SpriteFrame Frame;

            /// <summary>그릴 스프라이트.</summary>
            public Sprite Sprite;

            /// <summary>텍스처 안의 스프라이트 영역(픽셀, 왼쪽 아래 원점).</summary>
            public RectInt TextureRect;

            /// <summary>스프라이트 영역 안의 피벗(픽셀, 반올림).</summary>
            public Vector2Int Pivot;

            /// <summary>반올림으로 버린 피벗의 소수(실제 피벗 − Pivot). 아주 작으면 0.</summary>
            public Vector2 PivotFraction;

            /// <summary>배치 위치. 이 프레임의 피벗이 놓이는 결과 좌표.</summary>
            public Vector2Int Placement;

            /// <summary>스프라이트 왼쪽 아래 모서리의 결과 좌표.</summary>
            public Vector2Int Origin
            {
                get { return Placement - Pivot; }
            }
        }

        /// <summary>그려지는 내용이 같은 시간 구간 하나 [StartMs, EndMs).</summary>
        internal sealed class Segment
        {
            public int StartMs;
            public int EndMs;

            /// <summary>결과 프레임의 실제 피벗이 원점에서 떨어진 소수(첫 레이어의 PivotFraction). 레이어가 없으면 0.</summary>
            public Vector2 PivotFraction;

            /// <summary>그릴 레이어. 아래 레이어부터.</summary>
            public readonly List<PlacedLayer> Layers = new List<PlacedLayer>();

            /// <summary>이 구간이 시작될 때 발생할 이벤트. 아래 레이어부터.</summary>
            public readonly List<SpriteEventKey> Events = new List<SpriteEventKey>();

            /// <summary>결과 프레임의 기준점. 아래 레이어부터 모으고, 위 레이어는 아직 없는 이름만 더합니다. 위치는 결과 프레임의 실제 피벗 기준입니다.</summary>
            public readonly List<SpriteSocket> Sockets = new List<SpriteSocket>();

            public int DurationMs
            {
                get { return EndMs - StartMs; }
            }
        }

        /// <summary>타임라인 하나를 나눈 결과.</summary>
        internal sealed class Result
        {
            /// <summary>실패 사유. 성공이면 null.</summary>
            public string Error;

            /// <summary>켜진 레이어에 길이가 있는 블록이 하나도 없어 실패했는지. 굽기는 이런 타임라인을 경고와 함께 건너뜁니다.</summary>
            public bool IsEmpty;

            /// <summary>타임라인 길이(ms).</summary>
            public int LengthMs;

            /// <summary>시간 순서의 구간.</summary>
            public readonly List<Segment> Segments = new List<Segment>();

            /// <summary>경고. 같은 내용은 한 번만 들어갑니다.</summary>
            public readonly List<string> Warnings = new List<string>();

            /// <summary>모든 구간의 그림을 감싸는 영역(결과 좌표). 그릴 것이 없으면 HasBounds 가 false.</summary>
            public RectInt Bounds;

            public bool HasBounds;

            /// <summary>그 시각의 구간. 없으면 null.</summary>
            public Segment FindSegment(int timeMs)
            {
                int low = 0;
                int high = Segments.Count - 1;
                if (high < 0 || timeMs < Segments[0].StartMs)
                {
                    return null;
                }

                while (low < high)
                {
                    int mid = (low + high + 1) >> 1;
                    if (Segments[mid].StartMs <= timeMs)
                    {
                        low = mid;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }

                Segment segment = Segments[low];
                return timeMs < segment.EndMs ? segment : null;
            }
        }

        //== 블록 하나의 재료. 길이가 0 이하인 블록은 null 입니다.
        private sealed class BlockSource
        {
            public ClipSchedule Schedule;
            public SpriteFrame Frame;
        }

        //== 한 번 나누는 동안의 캐시와 경고 모음.
        private sealed class Context
        {
            public SpriteTimelineAsset Asset;
            public SpriteSheetAsset Sheet;

            //== 재료 시트에서 이 굽기 대상이 만든 것이라 재료로 쓰면 안 되는 이름인지.
            public Func<string, bool> OwnsFrame;
            public Func<string, bool> OwnsClip;
            public Result Result;
            public readonly Dictionary<string, ClipSchedule> Schedules = new Dictionary<string, ClipSchedule>(StringComparer.Ordinal);
            public readonly HashSet<string> WarningKeys = new HashSet<string>(StringComparer.Ordinal);

            public void Warn(string key, string message)
            {
                if (WarningKeys.Add(key))
                {
                    Result.Warnings.Add(message);
                }
            }
        }

        #endregion

        #region Constants

        //== 반복 블록이 아주 짧은 애니메이션을 아주 오래 돌릴 때 경계가 끝없이 늘지 않게 막는 한도.
        private const int MaxBoundariesPerBlock = 200000;

        #endregion

        #region Public API

        /// <summary>타임라인을 구간으로 나눕니다. 실패하면 Error 가 채워집니다.</summary>
        public static Result Resolve(SpriteTimelineAsset asset, SpriteTimeline timeline)
        {
            return asset != null
                ? Resolve(asset, timeline, asset.Sheet, asset.OwnsFrame, asset.OwnsClip)
                : Resolve(null, timeline, null, null, null);
        }

        /// <summary>
        /// 재료 시트를 따로 주고 타임라인을 구간으로 나눕니다. 스킨 쌍 굽기가 씁니다.
        /// ownsFrame, ownsClip 은 재료 시트에서 굽는 대상 자신이 만든 이름이라 재료로 쓰면 안 되는지 알려 주며, null 이면 모두 쓸 수 있습니다.
        /// </summary>
        public static Result Resolve(SpriteTimelineAsset asset, SpriteTimeline timeline, SpriteSheetAsset sheet, Func<string, bool> ownsFrame, Func<string, bool> ownsClip)
        {
            Result result = new Result();
            if (sheet == null)
            {
                result.Error = "시트가 지정되지 않았습니다.";
                return result;
            }

            if (timeline == null)
            {
                result.Error = "타임라인이 비어 있습니다.";
                return result;
            }

            Context context = new Context { Asset = asset, Sheet = sheet, Result = result, OwnsFrame = ownsFrame, OwnsClip = ownsClip };
            List<SpriteTimelineLayer> layers = timeline.layers ?? new List<SpriteTimelineLayer>();

            //== 1. 블록마다 재료(애니메이션 시간표나 프레임)를 찾고, 레이어 안에서 겹치는 블록을 알립니다.
            BlockSource[][] sources = new BlockSource[layers.Count][];
            for (int layerIndex = 0; layerIndex < layers.Count; layerIndex++)
            {
                SpriteTimelineLayer layer = layers[layerIndex];
                List<SpriteTimelineBlock> blocks = layer?.blocks;
                sources[layerIndex] = new BlockSource[blocks?.Count ?? 0];
                if (layer == null || layer.muted || blocks == null)
                {
                    continue;
                }

                for (int blockIndex = 0; blockIndex < blocks.Count; blockIndex++)
                {
                    SpriteTimelineBlock block = blocks[blockIndex];
                    if (block == null || block.durationMs <= 0)
                    {
                        continue;
                    }

                    sources[layerIndex][blockIndex] = FindSource(context, block);
                }

                if (HasOverlap(blocks))
                {
                    context.Warn("overlap:" + layerIndex, $"레이어 '{GetLayerName(layer, layerIndex)}' 에 겹치는 블록이 있습니다. 겹친 구간은 목록에서 뒤에 있는 블록이 보입니다.");
                }
            }

            //== 2. 길이. 0 이하면 켜진 레이어의 마지막 블록이 끝나는 시각입니다.
            //== 켜진 레이어에 블록이 없으면(모두 꺼짐 포함) 길이를 정했어도 빈 타임라인으로 봅니다.
            int autoLength = GetAutoLength(timeline);
            int length = timeline.lengthMs > 0 ? timeline.lengthMs : autoLength;
            if (autoLength <= 0 || length <= 0)
            {
                result.IsEmpty = true;
                result.Error = "켜진 레이어에 블록이 없습니다. 레이어에 블록을 추가하세요.";
                return result;
            }

            result.LengthMs = length;

            //== 3. 경계: 0, 길이, 블록의 시작과 끝, 애니메이션 블록 안에서 칸이 바뀌는 시각.
            List<int> boundaries = new List<int> { 0, length };
            for (int layerIndex = 0; layerIndex < layers.Count; layerIndex++)
            {
                SpriteTimelineLayer layer = layers[layerIndex];
                if (layer == null || layer.muted || layer.blocks == null)
                {
                    continue;
                }

                for (int blockIndex = 0; blockIndex < layer.blocks.Count; blockIndex++)
                {
                    BlockSource source = sources[layerIndex][blockIndex];
                    if (source == null)
                    {
                        continue;
                    }

                    SpriteTimelineBlock block = layer.blocks[blockIndex];
                    boundaries.Add(block.startMs);
                    boundaries.Add(block.EndMs);
                    if (source.Schedule != null && !CollectClipBoundaries(block, source.Schedule, boundaries))
                    {
                        context.Warn("boundaries:" + layerIndex + ":" + blockIndex, $"레이어 '{GetLayerName(layer, layerIndex)}' 의 블록 '{block.source}' 이 너무 많이 반복해 뒷부분의 칸 변화를 줄였습니다.");
                    }
                }
            }

            boundaries.RemoveAll(time => time < 0 || time > length);
            boundaries.Sort();

            //== 4. 구간마다 레이어를 아래부터 놓습니다.
            for (int i = 0; i + 1 < boundaries.Count; i++)
            {
                int start = boundaries[i];
                int end = boundaries[i + 1];
                if (end <= start)
                {
                    continue;
                }

                Segment segment = BuildSegment(context, layers, sources, start, end);
                result.Segments.Add(segment);
                foreach (PlacedLayer placed in segment.Layers)
                {
                    RectInt rect = new RectInt(placed.Origin, placed.TextureRect.size);
                    if (!result.HasBounds)
                    {
                        result.Bounds = rect;
                        result.HasBounds = true;
                    }
                    else
                    {
                        result.Bounds = Union(result.Bounds, rect);
                    }
                }
            }

            return result;
        }

        /// <summary>애니메이션을 밀리초 시간표로 바꿉니다. 시트에 없거나 칸이 없으면 null.</summary>
        public static ClipSchedule BuildSchedule(SpriteSheetAsset sheet, string clipName)
        {
            CompiledClip compiled = sheet != null ? sheet.GetCompiled(clipName) : null;
            if (compiled == null || compiled.StepCount == 0)
            {
                return null;
            }

            SpriteClip clip = sheet.FindClip(clipName);
            int count = compiled.StepCount;
            ClipSchedule schedule = new ClipSchedule
            {
                Name = clipName,
                Loop = clip == null || clip.loop,
                LengthMs = Math.Max(1, SecondsToMs(compiled.Duration)),
                StartsMs = new int[count],
                Frames = new SpriteFrame[count],
                Events = new SpriteEventKey[count][],
            };

            for (int step = 0; step < count; step++)
            {
                schedule.StartsMs[step] = SecondsToMs(compiled.GetStart(step));
                schedule.Frames[step] = sheet.GetFrame(compiled.GetSheetFrame(step));
                schedule.Events[step] = compiled.GetEvents(step);
            }

            return schedule;
        }

        /// <summary>블록이 애니메이션 끝에서 처음으로 돌아가는지. FollowClip 이면 애니메이션의 반복 설정을 따릅니다.</summary>
        public static bool IsLooping(SpriteTimelineBlock block, ClipSchedule schedule)
        {
            switch (block.loopMode)
            {
                case SpriteTimelineLoopMode.Loop:
                    return true;
                case SpriteTimelineLoopMode.Hold:
                    return false;
                default:
                    return schedule.Loop;
            }
        }

        /// <summary>
        /// 애니메이션 블록에서 그 시각(타임라인 ms)에 보이는 칸.
        /// 애니메이션 안의 시각 u = 시각 − 블록 시작 + 애니 시작. 반복이면 u % 길이, 반복하지 않으면 u ≥ 길이 부터 마지막 칸이 계속 보입니다.
        /// </summary>
        public static int FindClipStep(SpriteTimelineBlock block, ClipSchedule schedule, int timeMs)
        {
            long local = GetLocalTime(block, timeMs);
            int length = schedule.LengthMs;
            if (IsLooping(block, schedule))
            {
                return FindStep(schedule.StartsMs, (int)(local % length));
            }

            return local >= length ? schedule.StepCount - 1 : FindStep(schedule.StartsMs, (int)local);
        }

        /// <summary>
        /// 그 시각에 시작되는 칸의 이벤트를 output 에 더합니다. 반올림으로 시작 시각이 같아진 칸들은 모두 넣습니다.
        /// 시작 시각이 길이와 같아진 마지막 칸(길이 0)의 이벤트는 그 바퀴가 끝나는 순간(반복이면 다음 바퀴 0 ms 앞, 아니면 끝)에 넣습니다. 블록 시작 순간에는 넣지 않습니다.
        /// </summary>
        public static void AppendClipEvents(SpriteTimelineBlock block, ClipSchedule schedule, int timeMs, List<SpriteEventKey> output)
        {
            long local = GetLocalTime(block, timeMs);
            int length = schedule.LengthMs;
            bool atBlockStart = timeMs <= block.startMs;
            if (IsLooping(block, schedule))
            {
                int phase = (int)(local % length);
                if (phase == 0 && local > 0 && !atBlockStart)
                {
                    AppendEventsAt(schedule, length, output);
                }

                AppendEventsAt(schedule, phase, output);
                return;
            }

            if (local < length)
            {
                AppendEventsAt(schedule, (int)local, output);
            }
            else if (local == length && !atBlockStart)
            {
                AppendEventsAt(schedule, length, output);
            }
        }

        /// <summary>
        /// 애니메이션 블록 안에서 보이는 칸이 바뀌는 시각(타임라인 ms)을 output 에 더합니다. 블록의 시작과 끝은 넣지 않습니다.
        /// 한도를 넘겨 줄였으면 false.
        /// </summary>
        public static bool CollectClipBoundaries(SpriteTimelineBlock block, ClipSchedule schedule, List<int> output)
        {
            return CollectClipBoundaries(block, schedule, output, int.MinValue, int.MaxValue);
        }

        /// <summary>CollectClipBoundaries 와 같되 [fromMs, toMs] 안의 시각만 구합니다. 화면에 보이는 범위만 그릴 때 씁니다.</summary>
        public static bool CollectClipBoundaries(SpriteTimelineBlock block, ClipSchedule schedule, List<int> output, int fromMs, int toMs)
        {
            if (block.durationMs <= 0)
            {
                return true;
            }

            long blockStart = block.startMs;
            long blockEnd = blockStart + block.durationMs;
            long offset = Math.Max(0, block.clipOffsetMs);
            long length = schedule.LengthMs;
            long cycleBase = blockStart - offset;

            //== 경계는 블록 안쪽(시작 초과, 끝 미만)만 넣고, 요청 범위로 한 번 더 자릅니다.
            long start = Math.Max(blockStart, (long)fromMs - 1);
            long end = Math.Min(blockEnd, (long)toMs + 1);
            if (end <= start)
            {
                return true;
            }

            int added = 0;
            if (!IsLooping(block, schedule))
            {
                AddCycle(schedule, cycleBase, start, end, output, ref added);
                return true;
            }

            //== 범위 시작이 들어 있는 바퀴부터 범위 끝까지 바퀴마다 칸 시작 시각을 넣습니다.
            long first = cycleBase + (start - cycleBase) / length * length;
            for (long cycle = first; cycle < end; cycle += length)
            {
                AddCycle(schedule, cycle, start, end, output, ref added);
                if (added > MaxBoundariesPerBlock)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>그 시각에 레이어에서 보이는 블록 번호. 겹치면 목록에서 뒤의 블록입니다. 없으면 -1.</summary>
        public static int FindActiveBlock(SpriteTimelineLayer layer, int timeMs)
        {
            if (layer?.blocks == null)
            {
                return -1;
            }

            for (int i = layer.blocks.Count - 1; i >= 0; i--)
            {
                SpriteTimelineBlock block = layer.blocks[i];
                if (block != null && block.durationMs > 0 && block.startMs <= timeMs && timeMs < block.EndMs)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>길이를 0 으로 뒀을 때의 길이: 켜진 레이어에서 길이가 있는 블록이 가장 늦게 끝나는 시각.</summary>
        public static int GetAutoLength(SpriteTimeline timeline)
        {
            int length = 0;
            if (timeline?.layers == null)
            {
                return length;
            }

            foreach (SpriteTimelineLayer layer in timeline.layers)
            {
                if (layer == null || layer.muted || layer.blocks == null)
                {
                    continue;
                }

                foreach (SpriteTimelineBlock block in layer.blocks)
                {
                    if (block != null && block.durationMs > 0)
                    {
                        length = Math.Max(length, block.EndMs);
                    }
                }
            }

            return length;
        }

        /// <summary>초를 밀리초로 바꿔 반올림합니다(가운데 값은 짝수 쪽).</summary>
        public static int SecondsToMs(double seconds)
        {
            return RoundToInt(seconds * 1000d);
        }

        /// <summary>반올림. 가운데 값은 짝수 쪽(Math.Round 기본값, Python round 와 같음).</summary>
        public static int RoundToInt(double value)
        {
            return (int)Math.Round(value, MidpointRounding.ToEven);
        }

        /// <summary>스프라이트 피벗(픽셀)을 반올림한 값.</summary>
        public static Vector2Int RoundPivot(Sprite sprite)
        {
            Vector2 pivot = sprite.pivot;
            return new Vector2Int(RoundToInt(pivot.x), RoundToInt(pivot.y));
        }

        /// <summary>반올림 floor(v + 0.5). 가운데 값은 늘 + 쪽으로 가 −0.5 와 +0.5 가 같은 방향으로 맞춰집니다. 기준점 맞춤 거리에 씁니다.</summary>
        public static int RoundHalfUp(double value)
        {
            return (int)Math.Floor(value + 0.5d);
        }

        //== 반올림으로 버린 피벗 소수. 부동소수 오차 정도로 작으면 0 으로 봅니다.
        private static float PivotFraction(float pivot, int rounded)
        {
            float fraction = pivot - rounded;
            return Math.Abs(fraction) < 1e-3f ? 0f : fraction;
        }

        #endregion

        #region Private Helpers

        private static BlockSource FindSource(Context context, SpriteTimelineBlock block)
        {
            BlockSource source = new BlockSource();
            string name = block.source;
            if (string.IsNullOrEmpty(name))
            {
                context.Warn("empty-source", "재료가 비어 있는 블록이 있습니다. 그 블록은 아무것도 그리지 않습니다.");
                return source;
            }

            if (block.kind == SpriteTimelineBlockKind.Frame)
            {
                if (context.OwnsFrame != null && context.OwnsFrame(name))
                {
                    context.Warn("own-frame:" + name, $"프레임 '{name}' 은 이 타임라인 에셋이 만든 것이라 재료로 쓸 수 없습니다.");
                    return source;
                }

                source.Frame = context.Sheet.GetFrame(context.Sheet.FindFrameIndex(name));
                if (source.Frame == null)
                {
                    context.Warn("missing-frame:" + name, $"시트에 프레임 '{name}' 이 없습니다. 그 블록은 아무것도 그리지 않습니다.");
                }

                return source;
            }

            if (context.OwnsClip != null && context.OwnsClip(name))
            {
                context.Warn("own-clip:" + name, $"애니메이션 '{name}' 은 이 타임라인 에셋이 만든 것이라 재료로 쓸 수 없습니다.");
                return source;
            }

            if (!context.Schedules.TryGetValue(name, out ClipSchedule schedule))
            {
                schedule = BuildSchedule(context.Sheet, name);
                if (schedule == null)
                {
                    context.Warn("missing-clip:" + name, $"시트에 애니메이션 '{name}' 이 없거나 칸이 없습니다. 그 블록은 아무것도 그리지 않습니다.");
                }
                else
                {
                    //== 이 에셋이 만든 프레임은 굽는 동안 바뀌므로 재료에서 뺍니다.
                    for (int step = 0; step < schedule.StepCount; step++)
                    {
                        SpriteFrame frame = schedule.Frames[step];
                        if (frame != null && context.OwnsFrame != null && context.OwnsFrame(frame.name))
                        {
                            context.Warn("own-frame:" + frame.name, $"애니메이션 '{name}' 의 프레임 '{frame.name}' 은 이 타임라인 에셋이 만든 것이라 재료로 쓸 수 없습니다.");
                            schedule.Frames[step] = null;
                        }
                    }
                }

                context.Schedules.Add(name, schedule);
            }

            source.Schedule = schedule;
            return source;
        }

        private static Segment BuildSegment(Context context, List<SpriteTimelineLayer> layers, BlockSource[][] sources, int start, int end)
        {
            Segment segment = new Segment { StartMs = start, EndMs = end };
            for (int layerIndex = 0; layerIndex < layers.Count; layerIndex++)
            {
                SpriteTimelineLayer layer = layers[layerIndex];
                if (layer == null || layer.muted)
                {
                    continue;
                }

                int blockIndex = FindActiveBlock(layer, start);
                BlockSource source = blockIndex >= 0 ? sources[layerIndex][blockIndex] : null;
                if (source == null)
                {
                    continue;
                }

                SpriteTimelineBlock block = layer.blocks[blockIndex];
                SpriteFrame frame = source.Frame;
                if (block.kind == SpriteTimelineBlockKind.Clip)
                {
                    if (source.Schedule == null)
                    {
                        continue;
                    }

                    frame = source.Schedule.Frames[FindClipStep(block, source.Schedule, start)];

                    //== 칸이 시작되는 순간이면 그 칸의 이벤트를 옮깁니다.
                    AppendClipEvents(block, source.Schedule, start, segment.Events);
                }

                if (frame == null)
                {
                    continue;
                }

                Sprite sprite = frame.sprite;
                if (sprite == null || sprite.texture == null)
                {
                    context.Warn("no-sprite:" + frame.name, $"프레임 '{frame.name}' 에 스프라이트가 없어 그리지 않습니다. 시트를 다시 구워 보세요.");
                    continue;
                }

                Rect rect = sprite.rect;
                Vector2Int pivot = RoundPivot(sprite);
                PlacedLayer placed = new PlacedLayer
                {
                    LayerIndex = layerIndex,
                    BlockIndex = blockIndex,
                    Frame = frame,
                    Sprite = sprite,
                    TextureRect = new RectInt(RoundToInt(rect.x), RoundToInt(rect.y), RoundToInt(rect.width), RoundToInt(rect.height)),
                    Pivot = pivot,
                    PivotFraction = new Vector2(PivotFraction(sprite.pivot.x, pivot.x), PivotFraction(sprite.pivot.y, pivot.y)),
                };

                placed.Placement = block.offset + GetAlignDelta(context, segment, layer, layerIndex, block, frame, placed.PivotFraction);
                if (segment.Layers.Count == 0)
                {
                    segment.PivotFraction = placed.PivotFraction;
                }

                segment.Layers.Add(placed);
                AppendSockets(segment, placed);
            }

            return segment;
        }

        //== 블록의 기준점이 아래 레이어의 같은 기준점에 겹치도록 옮길 거리.
        private static Vector2Int GetAlignDelta(Context context, Segment segment, SpriteTimelineLayer layer, int layerIndex, SpriteTimelineBlock block, SpriteFrame frame, Vector2 myFraction)
        {
            string socketName = block.alignSocket;
            if (string.IsNullOrEmpty(socketName))
            {
                return Vector2Int.zero;
            }

            SpriteSocket mine = frame.FindSocket(socketName);
            if (mine == null)
            {
                context.Warn($"no-socket:{frame.name}:{socketName}", $"프레임 '{frame.name}' 에 기준점 '{socketName}' 이 없어 맞추지 않습니다.");
                return Vector2Int.zero;
            }

            for (int i = segment.Layers.Count - 1; i >= 0; i--)
            {
                PlacedLayer lower = segment.Layers[i];
                SpriteSocket target = lower.Frame.FindSocket(socketName);
                if (target == null)
                {
                    continue;
                }

                return new Vector2Int(
                    RoundHalfUp((double)lower.PivotFraction.x + target.position.x - myFraction.x - mine.position.x),
                    RoundHalfUp((double)lower.PivotFraction.y + target.position.y - myFraction.y - mine.position.y)) + lower.Placement;
            }

            context.Warn($"no-lower-socket:{layerIndex}:{socketName}", $"레이어 '{GetLayerName(layer, layerIndex)}' 아래에 기준점 '{socketName}' 을 가진 프레임이 없는 구간이 있습니다. 그 구간은 맞추지 않습니다.");
            return Vector2Int.zero;
        }

        private static void AppendSockets(Segment segment, PlacedLayer placed)
        {
            List<SpriteSocket> sockets = placed.Frame.sockets;
            if (sockets == null)
            {
                return;
            }

            foreach (SpriteSocket socket in sockets)
            {
                if (socket == null || string.IsNullOrEmpty(socket.name) || ContainsSocket(segment.Sockets, socket.name))
                {
                    continue;
                }

                //== 레이어의 실제 피벗(배치 + 소수) 기준 위치를 결과 프레임의 실제 피벗(원점 + 구간 소수) 기준으로 바꿉니다.
                segment.Sockets.Add(new SpriteSocket { name = socket.name, position = socket.position + (Vector2)placed.Placement + placed.PivotFraction - segment.PivotFraction });
            }
        }

        private static bool ContainsSocket(List<SpriteSocket> sockets, string name)
        {
            for (int i = 0; i < sockets.Count; i++)
            {
                if (string.Equals(sockets[i].name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        //== 시작 시각이 timeMs 인 모든 칸의 이벤트를 칸 순서대로 넣습니다.
        private static void AppendEventsAt(ClipSchedule schedule, int timeMs, List<SpriteEventKey> output)
        {
            for (int step = 0; step < schedule.StepCount; step++)
            {
                if (schedule.StartsMs[step] != timeMs)
                {
                    continue;
                }

                SpriteEventKey[] events = schedule.Events[step];
                if (events != null)
                {
                    output.AddRange(events);
                }
            }
        }

        private static long GetLocalTime(SpriteTimelineBlock block, int timeMs)
        {
            return Math.Max(0L, (long)timeMs - block.startMs + Math.Max(0, block.clipOffsetMs));
        }

        private static void AddCycle(ClipSchedule schedule, long cycleStart, long blockStart, long blockEnd, List<int> output, ref int added)
        {
            for (int step = 0; step < schedule.StepCount; step++)
            {
                long time = cycleStart + schedule.StartsMs[step];
                if (time > blockStart && time < blockEnd)
                {
                    output.Add((int)time);
                    added++;
                }
            }
        }

        //== 시작 시각이 phase 이하인 마지막 칸.
        private static int FindStep(int[] starts, int phase)
        {
            int low = 0;
            int high = starts.Length - 1;
            while (low < high)
            {
                int mid = (low + high + 1) >> 1;
                if (starts[mid] <= phase)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return low;
        }

        private static bool HasOverlap(List<SpriteTimelineBlock> blocks)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                SpriteTimelineBlock a = blocks[i];
                if (a == null || a.durationMs <= 0)
                {
                    continue;
                }

                for (int j = i + 1; j < blocks.Count; j++)
                {
                    SpriteTimelineBlock b = blocks[j];
                    if (b != null && b.durationMs > 0 && a.startMs < b.EndMs && b.startMs < a.EndMs)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static string GetLayerName(SpriteTimelineLayer layer, int index)
        {
            return layer != null && !string.IsNullOrEmpty(layer.name) ? layer.name : $"레이어 {index}";
        }

        private static RectInt Union(RectInt a, RectInt b)
        {
            int xMin = Math.Min(a.xMin, b.xMin);
            int yMin = Math.Min(a.yMin, b.yMin);
            int xMax = Math.Max(a.xMax, b.xMax);
            int yMax = Math.Max(a.yMax, b.yMax);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        #endregion
    }
}
