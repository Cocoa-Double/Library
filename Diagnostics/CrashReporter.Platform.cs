using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Diagnostics
{
    public sealed partial class CrashReporter
    {
        #region Private Helpers - Hang Watchdog

        //== 메인 스레드에서 부릅니다. 감시 스레드가 멈춤을 기록했다면 회복한 것으로 보고 멈춘 시간을 재어 보고서를 만듭니다.
        private void ResolveHang(long timestamp)
        {
            if (Interlocked.CompareExchange(ref _hangState, 0, 1) != 1)
            {
                return;
            }

            double stalledSeconds = (timestamp - Interlocked.Read(ref _hangStartHeartbeat)) / (double)System.Diagnostics.Stopwatch.Frequency;

            //== 멈춤이 잦은 기기에서 보고서가 쏟아지지 않게 간격 제한을 둡니다. 직접 보고와 따로 셉니다. 로그 기록은 감시 스레드가 이미 남겼습니다.
            if (Time.realtimeSinceStartup - _lastHangReportTime < _minIssueIntervalSeconds)
            {
                return;
            }

            _lastHangReportTime = Time.realtimeSinceStartup;
            CreateIssueReport(ReportKind.Hang, $"메인 스레드가 {stalledSeconds:F1}초 멈췄다가 회복", false);
        }

        private void StartWatchdog()
        {
            if (_hangThresholdSeconds <= 0f || _watchdog != null)
            {
                return;
            }

            Interlocked.Exchange(ref _heartbeat, System.Diagnostics.Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _hangState, 0);
            _isWatchdogArmed = false;
            _watchdogStop = new ManualResetEventSlim(false);

            try
            {
                _watchdog = new Thread(RunWatchdog)
                {
                    IsBackground = true,
                    Name = "CocoaLib.CrashReporter.Watchdog"
                };
                _watchdog.Start();
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReporter] 멈춤 감시 스레드를 시작하지 못했습니다: {exception.Message}");
                _watchdog = null;
            }
        }

        private void StopWatchdog()
        {
            if (_watchdog == null)
            {
                return;
            }

            //== 기다리던 감시 스레드를 바로 깨웁니다. 끝나지 않아도 백그라운드 스레드라 종료를 막지 않습니다.
            _watchdogStop.Set();
            if (_watchdog.Join(WatchdogIntervalMilliseconds * 2))
            {
                //== 스레드가 끝났을 때만 해제합니다. 아직 기다리는 중에 해제하면 그 스레드에서 예외가 납니다.
                _watchdogStop.Dispose();
            }

            _watchdog = null;
            _watchdogStop = null;
        }

        //== 감시 스레드에서 돕니다. 유니티 API 를 쓰지 않고, 세션 로그 기록과 상태 표시만 합니다.
        private void RunWatchdog()
        {
            long thresholdTicks = (long)(_hangThresholdSeconds * System.Diagnostics.Stopwatch.Frequency);
            ManualResetEventSlim stop = _watchdogStop;

            //== Wait 가 true 면 멈추라는 신호입니다.
            while (!stop.Wait(WatchdogIntervalMilliseconds))
            {
                if (!_isWatchdogArmed || _isAppPaused || _isHangSuspended || Volatile.Read(ref _hangState) == 1)
                {
                    continue;
                }

                long last = Interlocked.Read(ref _heartbeat);
                long stalled = System.Diagnostics.Stopwatch.GetTimestamp() - last;
                if (stalled < thresholdTicks)
                {
                    continue;
                }

                Interlocked.Exchange(ref _hangStartHeartbeat, last);
                Interlocked.Exchange(ref _hangState, 1);

                try
                {
                    double seconds = stalled / (double)System.Diagnostics.Stopwatch.Frequency;
                    _logWriter?.WriteNotice($"[CrashReporter] 메인 스레드가 {seconds:F1}초째 응답하지 않습니다.");
                }
                catch (Exception)
                {
                    //== 감시 스레드의 예외가 앱을 종료시키지 않게 삼킵니다.
                }
            }
        }

        #endregion

        #region Private Helpers - Platform

        private static int GetCurrentProcessId()
        {
            try
            {
                using (System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess())
                {
                    return process.Id;
                }
            }
            catch (Exception)
            {
                //== 프로세스 정보를 주지 않는 플랫폼에서는 0 으로 두고 다른 실행 확인을 건너뜁니다.
                return 0;
            }
        }

        //== 데스크톱에서만 게임을 둘 띄울 수 있습니다. 재부팅 뒤 같은 번호를 다른 프로그램이 받았을 수 있어 프로세스 이름까지 비교합니다.
        private bool IsOtherInstanceAlive(int processId)
        {
#if UNITY_STANDALONE
            if (processId <= 0 || processId == _processId)
            {
                return false;
            }

            try
            {
                using (System.Diagnostics.Process other = System.Diagnostics.Process.GetProcessById(processId))
                using (System.Diagnostics.Process current = System.Diagnostics.Process.GetCurrentProcess())
                {
                    try
                    {
                        return !other.HasExited && string.Equals(other.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        //== 프로세스는 있는데 이름을 읽지 못하는 플랫폼에서는 살아 있는 것으로 봅니다. 살아 있는 실행을 크래시로 보고하는 것보다 낫습니다.
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                //== 해당 번호의 프로세스가 없으면 예외가 납니다.
                return false;
            }
#else
            return false;
#endif
        }

        private static void TryReplaceFile(string source, string destination)
        {
            try
            {
                AtomicFile.MoveOverwrite(source, destination);
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReporter] '{source}' 보존 실패: {exception.Message}");
            }
        }

        #endregion
    }
}
