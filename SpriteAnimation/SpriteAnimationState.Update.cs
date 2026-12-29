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
    //== Update 의 시간 진행, 이벤트·반복·종료 처리.
    public sealed partial class SpriteAnimationState
    {
        #region Private Helpers - Update

        private void UpdateTrack(Track track, double delta)
        {
            double remaining = delta;
            int transitions = 0;

            //== 반복 한계는 큐의 재생을 시작한 횟수로 셉니다. 한계에 닿으면 남은 시간은 버리고 다음 Update 에서 이어 갑니다.
            while (transitions < MaxTransitionsPerUpdate)
            {
                Entry entry = track.Current;
                if (entry == null)
                {
                    if (track.Queue.Count == 0)
                    {
                        return;
                    }

                    if (remaining < track.Wait)
                    {
                        track.Wait -= remaining;
                        return;
                    }

                    remaining -= track.Wait;
                    track.Wait = 0d;
                    transitions++;
                    entry = StartQueued(track);
                    if (track.Current != entry)
                    {
                        //== 시작 콜백 안에서 같은 트랙을 다시 Play 했습니다. 새 재생은 다음 Update 부터 진행합니다.
                        return;
                    }

                    continue;
                }

                if (!entry.IsStarted)
                {
                    //== Play 로 시작한 재생은 첫 Update 에서 시작과 지금 칸의 이벤트만 보내고 시간을 흘리지 않습니다.
                    entry.IsStarted = true;
                    FireStart(entry);
                    if (track.Current == entry)
                    {
                        FireStep(entry, StepAt(entry, entry.Time));
                    }

                    return;
                }

                double end = entry.Loop ? entry.StopAt : entry.Clip.Duration;
                double from = entry.Time;
                double to = from + remaining;
                bool isEnding = to >= end;
                double target = isEnding ? end : to;

                if (!FireRange(track, entry, from, target, isEnding))
                {
                    return;
                }

                entry.Time = target;
                SetFrame(track, FrameAt(entry, target));
                if (!isEnding)
                {
                    return;
                }

                remaining = to - end;
                FinishCurrent(track, entry);
                if (track.Current != null)
                {
                    //== 종료 콜백 안에서 같은 트랙을 다시 Play 했습니다.
                    return;
                }
            }
        }

        private Entry StartQueued(Track track)
        {
            Entry entry = track.Queue[0];
            track.Queue.RemoveAt(0);
            track.Current = entry;
            entry.IsStarted = true;
            entry.Time = 0d;

            //== 반복 재생 뒤에 이미 큐가 있으면 첫 바퀴가 끝나는 시점부터 다음 큐의 delay 뒤에 넘어갑니다.
            if (entry.Loop && track.Queue.Count > 0)
            {
                SetLoopStop(entry, track.Queue[0].Delay);
            }

            SetFrame(track, FrameAt(entry, 0d));
            FireStart(entry);
            if (track.Current == entry)
            {
                FireStep(entry, 0);
            }

            return entry;
        }

        private void FinishCurrent(Track track, Entry entry)
        {
            track.Current = null;
            MarkOffTrack(entry);

            if (track.Queue.Count > 0)
            {
                //== 반복 재생은 delay 를 StopAt 에 이미 넣었습니다.
                track.Wait = entry.Loop ? 0d : track.Queue[0].Delay;
            }
            else if (entry.Track != 0)
            {
                //== 위 레이어는 끝나면 비워 아래 레이어가 보이게 합니다. 트랙 0 은 마지막 프레임을 유지합니다.
                SetFrame(track, -1);
            }

            Resolve(entry, entry.Loop ? AnimationEndReason.Interrupted : AnimationEndReason.Completed);
        }

        //== (from, target] 사이에 시작하는 칸의 이벤트와 바퀴 경계를 순서대로 보냅니다. isEnding 이면 target 자체의 칸은 보내지 않습니다.
        //== 콜백 안에서 트랙이 바뀌면 false 를 돌려줍니다.
        private bool FireRange(Track track, Entry entry, double from, double target, bool isEnding)
        {
            if (!entry.Loop)
            {
                return FireSteps(track, entry, from, target, !isEnding);
            }

            double duration = entry.Clip.Duration;
            double cycleFrom = CycleOf(from, duration);
            double cycleTo = CycleOf(target, duration);
            double phaseFrom = from - cycleFrom * duration;
            double phaseTo = target - cycleTo * duration;

            int maxCatchUp = Math.Max(1, MaxCatchUpLoops);
            double crossed = cycleTo - cycleFrom;
            bool isSkipping = crossed > maxCatchUp;
            int wraps = isSkipping ? maxCatchUp : (int)crossed;
            if (isSkipping)
            {
                //== 오래된 바퀴를 건너뛰고, 남긴 첫 바퀴는 처음부터 보냅니다.
                phaseFrom = 0d;
                FireStep(entry, 0);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            for (int wrap = 0; wrap < wraps; wrap++)
            {
                if (!FireSteps(track, entry, phaseFrom, duration, false))
                {
                    return false;
                }

                FireLoop(entry);
                if (track.Current != entry)
                {
                    return false;
                }

                phaseFrom = 0d;
                if (wrap == wraps - 1 && isEnding && phaseTo <= 0d)
                {
                    //== 넘어가는 시각이 바퀴 경계와 같으면 새 바퀴의 첫 칸은 보이지 않으므로 보내지 않습니다.
                    return true;
                }

                FireStep(entry, 0);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            return FireSteps(track, entry, phaseFrom, phaseTo, !isEnding);
        }

        //== 한 바퀴 안에서 시작 시각이 (low, high] 인 칸(includeHigh 가 false 면 (low, high))의 이벤트를 보냅니다.
        private bool FireSteps(Track track, Entry entry, double low, double high, bool includeHigh)
        {
            CompiledClip clip = entry.Clip;
            for (int step = clip.FindStep(low) + 1; step < clip.StepCount; step++)
            {
                double start = clip.GetStart(step);
                if (start <= low)
                {
                    continue;
                }

                if (includeHigh ? start > high : start >= high)
                {
                    break;
                }

                FireStep(entry, step);
                if (track.Current != entry)
                {
                    return false;
                }
            }

            return true;
        }

        private void FireStep(Entry entry, int step)
        {
            SpriteEventKey[] keys = entry.Clip.GetEvents(step);
            if (keys == null)
            {
                return;
            }

            long id = entry.Id;
            for (int i = 0; i < keys.Length && IsPending(entry, id); i++)
            {
                SpriteEventKey key = keys[i];
                if (key == null || string.IsNullOrEmpty(key.name))
                {
                    continue;
                }

                SpriteEvent spriteEvent = new SpriteEvent(key.name, key.intValue, key.floatValue, key.stringValue, entry.ClipName, entry.Track);
                if (entry.EventCallbacks.TryGetValue(key.name, out List<EventCallback> subscribers))
                {
                    InvokeWhilePending(entry, id, subscribers, spriteEvent);
                }

                InvokeWhilePending(entry, id, entry.AnyEvents, spriteEvent);
            }
        }

        private void FireStart(Entry entry)
        {
            InvokeWhilePending(entry, entry.Id, entry.Starts);
            if (entry.Id != 0)
            {
                entry.Starts.Clear();
            }
        }

        private void FireLoop(Entry entry)
        {
            InvokeWhilePending(entry, entry.Id, entry.Loops);
        }

        private int StepAt(Entry entry, double time)
        {
            CompiledClip clip = entry.Clip;
            double duration = clip.Duration;
            if (!entry.Loop && time >= duration)
            {
                return clip.StepCount - 1;
            }

            return clip.FindStep(time - CycleOf(time, duration) * duration);
        }

        private int FrameAt(Entry entry, double time)
        {
            return entry.Clip.GetSheetFrame(StepAt(entry, time));
        }

        private void SetFrame(Track track, int frame)
        {
            if (track.Frame == frame)
            {
                return;
            }

            track.Frame = frame;
            _version++;
        }

        //== sharedAlive 는 공통 owner 술어의 결과입니다. 0 이면 아직 부르지 않았고, 1 이면 살아 있음, -1 이면 사라짐입니다.
        private void CheckAlive(Track track, ref int sharedAlive)
        {
            if (track.Current != null)
            {
                CheckAlive(track.Current, ref sharedAlive);
            }

            for (int i = 0; i < track.Queue.Count; i++)
            {
                CheckAlive(track.Queue[i], ref sharedAlive);
            }
        }

        private void CheckAlive(Entry entry, ref int sharedAlive)
        {
            if (entry.IsResolved)
            {
                return;
            }

            bool isAlive;
            if (entry.IsAlive != null)
            {
                isAlive = InvokeAlive(entry.IsAlive);
            }
            else
            {
                if (sharedAlive == 0)
                {
                    sharedAlive = InvokeAlive(IsOwnerAlive) ? 1 : -1;
                }

                isAlive = sharedAlive > 0;
            }

            if (!isAlive)
            {
                Resolve(entry, AnimationEndReason.OwnerInactive);

                //== 종료 콜백이 owner 상태를 바꿨을 수 있으므로 공통 술어는 다음 재생에서 다시 부릅니다.
                sharedAlive = 0;
            }
        }

        #endregion
    }
}
