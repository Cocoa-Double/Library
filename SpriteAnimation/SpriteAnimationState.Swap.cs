using System;
using System.Collections.Generic;
using UnityEngine;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.SpriteAnimation
{
    //== 재생 중 시트 바꾸기(SwapSheet)와 시간 옮기기 규칙.
    public sealed partial class SpriteAnimationState
    {
        #region Public API - Swap

        /// <summary>
        /// 재생을 끊지 않고 시트를 바꿉니다. 스킨(색 바꾸기, 부품 덧씌우기, 통째 다른 그림)처럼 애니메이션 이름은 같고 그림만 다른 시트로 갈아입을 때 씁니다.
        /// 끊긴(Interrupted 로 끝난) 트랙 수를 돌려줍니다. 모두 이어지면 0 이고, Update 도중(이벤트·시작·반복·종료 콜백 안)이라 교체를 미뤘으면 -1 입니다.
        /// </summary>
        /// <remarks>
        /// <para>
        /// 트랙마다 지금 재생 중인 애니메이션을 새 시트에서 같은 이름으로 찾아, 경과 시간을 유지한 채 새 시간표로 이어 그립니다.
        /// 핸들, 콜백, 반복 여부, 큐, owner 술어는 그대로입니다. 바꾼 시각까지 이미 보낸 이벤트는 다시 보내지 않습니다(다음 Update 는 바꾼 시각 이후의 칸만 보냅니다).
        /// 아직 시작하지 않은 재생(Play 직후 첫 Update 전)은 다음 Update 에서 평소처럼 시작과 지금 칸의 이벤트를 보냅니다.
        /// </para>
        /// <para>
        /// 새 시트에 지금 재생의 이름이 없으면 그 트랙만 기존 Sheet 교체처럼 재생과 큐를 Interrupted 로 끝내고 비웁니다.
        /// 지금 재생은 있는데 큐의 어떤 재생만 없으면 그 큐 항목만 Interrupted 로 뺍니다.
        /// 재생이 끝나 마지막 프레임만 보여 주는 트랙은 같은 이름의 프레임을 새 시트에서 찾아 보여 주고, 없으면 비웁니다.
        /// </para>
        /// <para>
        /// 길이가 다르면 FoldSwapTime 규칙으로 경과 시간을 새 길이 안으로 접습니다. 스킨 시트끼리는 길이가 같다는 전제이며, 다를 때는 접힌 지점 이후의 이벤트가 한 번 더 나올 수 있습니다.
        /// 같은 시트를 넘기면 아무것도 하지 않습니다. null 을 넘기면 모든 트랙이 끊깁니다.
        /// </para>
        /// <para>
        /// Update 도중(이벤트·시작·반복·종료 콜백 안)에 부르면 바로 바꾸지 않고 그 Update 가 끝날 때 바꿉니다(-1 을 돌려주고 HasPendingSwap 이 true). 그 Update 의 남은 진행과 이벤트는 이전 시간표로 마치고,
        /// 마친 시각을 기준으로 위 규칙대로 이어집니다. 여러 번 부르면 마지막 것만 적용합니다. 그 사이 Sheet 에 대입하면(지금 시트를 다시 대입해도) 미룬 교체는 취소됩니다.
        /// 미루는 동안 Sheet 는 이전 시트를 돌려주고, 실제로 바꾸면 SheetSwapped 가 옵니다. Update 밖의 콜백(Stop 등이 바로 부르는 콜백)에서는 바로 바꿉니다.
        /// </para>
        /// <para>
        /// 반복 재생 뒤 큐가 기다리는 중이면 넘어갈 시각(바퀴 경계 + delay)의 바퀴 번호를 유지한 채 새 길이로 옮깁니다. 길이가 같으면 그대로입니다.
        /// </para>
        /// <para>
        /// 할당: 기록과 큐는 그대로 쓰고 풀링한 목록만 써서 할당하지 않습니다. 새 시트의 시간표를 처음 만드는 비용은 있으니, 교체 순간의 스파이크를 피하려면 미리 SpriteSheetAsset.Prewarm 을 부르세요.
        /// </para>
        /// </remarks>
        public int SwapSheet(SpriteSheetAsset sheet)
        {
            if (_isUpdating)
            {
                _hasPendingSwap = true;
                _pendingSwap = sheet;
                return -1;
            }

            if (ReferenceEquals(_sheet, sheet))
            {
                return 0;
            }

            SpriteSheetAsset previous = _sheet;
            _sheet = sheet;
            int interrupted = 0;

            for (int i = 0; i < _tracks.Count; i++)
            {
                Track track = _tracks[i];
                Entry current = track.Current;
                if (current != null)
                {
                    CompiledClip next = sheet != null ? sheet.GetCompiled(current.ClipName) : null;
                    if (next == null)
                    {
                        //== 지금 재생을 이어 갈 수 없으면 기존 Sheet 교체처럼 그 트랙 전체를 끝냅니다.
                        DetachAll(track, _scratch);
                        track.Wait = 0d;
                        SetFrame(track, -1);
                        interrupted++;
                        continue;
                    }

                    double oldDuration = current.Clip.Duration;
                    bool hadStop = current.Loop && !double.IsPositiveInfinity(current.StopAt);
                    float oldHeadDelay = track.Queue.Count > 0 ? track.Queue[0].Delay : 0f;
                    current.Clip = next;
                    current.Time = FoldSwapTime(current.Time, oldDuration, next.Duration, current.Loop);
                    SwapQueue(track, sheet);

                    //== 반복 재생 뒤에 큐가 있으면 넘어갈 시각을 새 길이로 다시 정합니다.
                    if (current.Loop && track.Queue.Count > 0)
                    {
                        float headDelay = track.Queue[0].Delay;
                        if (!hadStop)
                        {
                            SetLoopStop(current, headDelay);
                        }
                        else if (oldDuration != next.Duration || oldHeadDelay != headDelay)
                        {
                            current.StopAt = MoveLoopStop(current.StopAt, oldDuration, oldHeadDelay, next.Duration, headDelay, current.Time);
                        }
                    }
                    else if (current.Loop)
                    {
                        current.StopAt = double.PositiveInfinity;
                    }

                    track.Frame = FrameAt(current, current.Time);
                    continue;
                }

                //== 재생이 없으면(큐 대기 중이거나 끝난 재생의 마지막 프레임을 보여 주는 중) 큐를 옮기고 보이는 프레임을 이름으로 다시 찾습니다.
                SwapQueue(track, sheet);
                SpriteFrame shown = previous != null ? previous.GetFrame(track.Frame) : null;
                track.Frame = shown != null && sheet != null ? sheet.FindFrameIndex(shown.name) : -1;
            }

            //== 같은 프레임 번호라도 시트가 달라 그림이 다르므로 렌더러가 다시 그리게 합니다.
            _version++;
            SheetSwapped?.Invoke(sheet);
            ResolveScratch(AnimationEndReason.Interrupted);
            return interrupted;
        }

        /// <summary>
        /// 반복 재생의 넘어갈 시각(바퀴 경계 k × 길이 + delay)을 새 길이로 옮기는 규칙입니다. 바퀴 번호 k 는 유지하고, 결과가 지금 시각보다 이르면 지금 시각으로 둡니다(다음 Update 에서 넘어감).
        /// 이미 바퀴가 끝나 delay 를 기다리는 중에 바꿔도 한 바퀴 더 돌지 않습니다.
        /// </summary>
        internal static double MoveLoopStop(double stopAt, double oldDuration, double oldDelay, double newDuration, double newDelay, double time)
        {
            if (!(oldDuration > 0d) || !(newDuration > 0d) || double.IsInfinity(stopAt))
            {
                return stopAt;
            }

            double boundary = Math.Round((stopAt - oldDelay) / oldDuration);
            return Math.Max(time, boundary * newDuration + newDelay);
        }

        /// <summary>
        /// SwapSheet 가 경과 시간을 새 길이에 맞추는 규칙입니다. 길이가 같으면 그대로입니다.
        /// 반복이면 지금까지 돈 바퀴 수는 유지하고 바퀴 안 위치를 새 길이로 나눈 나머지로 접습니다(바퀴 수를 지켜야 OnLoop 와 큐 전환 시각이 어긋나지 않음).
        /// 반복이 아니면 새 길이로 자릅니다(넘었으면 다음 Update 에서 끝남).
        /// </summary>
        internal static double FoldSwapTime(double time, double oldDuration, double newDuration, bool loop)
        {
            if (!(time > 0d) || double.IsInfinity(time) || !(newDuration > 0d))
            {
                return 0d;
            }

            if (oldDuration == newDuration)
            {
                return time;
            }

            if (!loop)
            {
                return Math.Min(time, newDuration);
            }

            if (!(oldDuration > 0d))
            {
                return time % newDuration;
            }

            double cycle = CycleOf(time, oldDuration);
            double phase = time - cycle * oldDuration;
            double folded = phase - CycleOf(phase, newDuration) * newDuration;
            return cycle * newDuration + folded;
        }

        #endregion

        #region Private Helpers - Swap

        //== 큐의 재생마다 새 시트의 시간표로 바꾸고, 없는 이름은 큐에서 빼 끝낼 목록(_scratch)에 넣습니다. 앞에서부터 순서를 지켜 옮깁니다.
        private void SwapQueue(Track track, SpriteSheetAsset sheet)
        {
            int write = 0;
            for (int read = 0; read < track.Queue.Count; read++)
            {
                Entry queued = track.Queue[read];
                CompiledClip next = sheet != null ? sheet.GetCompiled(queued.ClipName) : null;
                if (next == null)
                {
                    MarkOffTrack(queued);
                    _scratch.Add(queued);
                    continue;
                }

                queued.Clip = next;
                track.Queue[write++] = queued;
            }

            //== RemoveRange 는 할당하지 않습니다.
            if (write < track.Queue.Count)
            {
                track.Queue.RemoveRange(write, track.Queue.Count - write);
            }
        }

        #endregion
    }
}
