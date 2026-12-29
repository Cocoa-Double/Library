using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Util
{
    public partial class Scheduler
    {
        #region Private Helpers - Tick

        private void AdvanceTicks(Schedule schedule)
        {
            //== interval 이 0 이하면 매 프레임 1회 발화로 해석합니다.
            //== 그대로 아래 루프에 넣으면 경과 시간이 줄지 않아 빠져나오지 못하고 그 자리에서 멈춥니다.
            if (schedule.Interval <= 0f)
            {
                //== 이번 프레임 앞선 콜백에서 취소되거나 정지됐다면 발화하지 않습니다.
                if (schedule.IsCanceled || schedule.IsPaused)
                {
                    return;
                }

                InvokeTick(schedule);
                TryComplete(schedule);
                return;
            }

            int firedCount = 0;
            while (schedule.ElapsedTime >= schedule.Interval)
            {
                schedule.ElapsedTime -= schedule.Interval;
                InvokeTick(schedule);

                if (TryComplete(schedule))
                {
                    return;
                }

                //== 콜백이 스스로를 취소하거나 정지시켰다면 이번 프레임의 나머지 발화를 중단합니다.
                if (schedule.IsCanceled || schedule.IsPaused)
                {
                    return;
                }

                firedCount++;
                if (firedCount >= MaxTicksPerFrame)
                {
                    //== 남은 누적 시간을 버려 다음 프레임에 다시 몰리지 않게 합니다.
                    schedule.ElapsedTime = 0f;
                    return;
                }
            }
        }

        //== 지정 횟수를 다 채웠으면 완료 콜백을 호출하고 취소 표시를 남깁니다.
        private bool TryComplete(Schedule schedule)
        {
            if (schedule.IsInfinite || schedule.IterationIndex < schedule.LoopCount)
            {
                return false;
            }

            InvokeCompleted(schedule);
            schedule.IsCanceled = true;

            return true;
        }

        private void InvokeTick(Schedule schedule)
        {
            int remaining;
            bool isLast;

            if (schedule.IsInfinite)
            {
                remaining = Schedule.InfiniteLoop;
                isLast = false;
            }
            else
            {
                remaining = schedule.LoopCount - schedule.IterationIndex - 1;
                isLast = remaining == 0;
            }

            TickInfo info = new TickInfo(schedule.IterationIndex, remaining, isLast, schedule.Id);

            //== 콜백보다 먼저 올려둡니다. 콜백이 예외를 던져도 횟수는 소모되어 같은 회차를 무한히 반복하지 않습니다.
            schedule.IterationIndex++;

            try
            {
                schedule.InvokeTickHandler(info);
            }
            catch (Exception e)
            {
                //== 한 스케줄의 예외가 다른 스케줄을 멈추지 않도록 여기서 삼킵니다.
                Log.Error($"[Scheduler] tick 콜백에서 예외 발생 (id: {schedule.Id}): {e}");
            }
        }

        private void InvokeCompleted(Schedule schedule)
        {
            try
            {
                schedule.InvokeCompletedHandler();
            }
            catch (Exception e)
            {
                Log.Error($"[Scheduler] 완료 콜백에서 예외 발생 (id: {schedule.Id}): {e}");
            }
        }

        //== 취소된 항목을 한 번에 걷어냅니다. 이번 프레임에 새로 등록된 것까지 포함해 전체를 훑습니다.
        //== 중간 항목을 하나씩 RemoveAt 하면 지울 때마다 뒤쪽이 밀려 O(n·k) 가 되므로, 살아 있는 항목을 앞으로 당겨 모으고 끝을 한 번에 잘라냅니다.
        private void RemoveCanceled()
        {
            int total = _schedules.Count;
            int write = 0;

            for (int read = 0; read < total; read++)
            {
                Schedule schedule = _schedules[read];
                if (schedule.IsCanceled)
                {
                    Release(schedule);
                    continue;
                }

                if (write != read)
                {
                    _schedules[write] = schedule;
                }

                write++;
            }

            if (write < total)
            {
                _schedules.RemoveRange(write, total - write);
            }
        }

        private void Release(Schedule schedule)
        {
            _scheduleById.Remove(schedule.Id);

            //== 풀에 넣기 전에 외부 참조를 끊습니다. 그대로 두면 재사용될 때까지 콜백과 owner 가 살아남습니다.
            schedule.ReleaseReferences();
            schedule.ReturnToPool(this);
        }

        #endregion
    }
}
