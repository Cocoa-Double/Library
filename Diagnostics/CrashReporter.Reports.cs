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
        #region Private Helpers - Reports

        private CrashReport MoveToPending(SessionMarker.State previous, string sessionLogPath)
        {
            string sessionId = string.IsNullOrEmpty(previous.SessionId) ? Guid.NewGuid().ToString("N") : previous.SessionId;
            string reportDirectory = Path.Combine(_directory, PendingFolderName, sessionId);

            try
            {
                Directory.CreateDirectory(reportDirectory);

                if (File.Exists(sessionLogPath))
                {
                    AtomicFile.MoveOverwrite(sessionLogPath, Path.Combine(reportDirectory, SessionLogFileName));
                }

                //== 같은 세션을 다시 감지했다면(표시를 지우지 못한 경우) 기존 실패 횟수를 이어 갑니다.
                int previousAttempts = 0;
                string existingReportPath = Path.Combine(reportDirectory, ReportFileName);
                string existingJson = AtomicFile.ReadAllTextOrNull(existingReportPath);
                if (existingJson != null)
                {
                    //== 쓰다 끊긴 임시 파일이 올라왔을 수 있어, 읽지 못하면 실패 횟수 없이 새로 씁니다.
                    try
                    {
                        CrashReport.Data existing = JsonUtility.FromJson<CrashReport.Data>(existingJson);
                        previousAttempts = existing != null ? existing.sendAttempts : 0;
                    }
                    catch (Exception exception)
                    {
                        Log.Warning($"[CrashReporter] 기존 보고서를 읽지 못해 새로 씁니다: {existingReportPath}\n{exception.Message}");
                    }
                }

                CrashReport.Data data = CreateData(ReportKind.Crash, sessionId, sessionId, previous.StartedAtUtcTicks, previous.AppVersion);
                data.sendAttempts = previousAttempts;

                AtomicFile.WriteAllText(Path.Combine(reportDirectory, ReportFileName), JsonUtility.ToJson(data));
                return new CrashReport(data, reportDirectory);
            }
            catch (Exception exception)
            {
                Log.Error($"[CrashReporter] 보고서 준비 실패.\n{exception}");
                return null;
            }
        }

        //== 지금까지의 세션 로그를 사본으로 떠 보고서를 만들고 대기열에 넣습니다. 메인 스레드에서만 부릅니다.
        private CrashReport CreateIssueReport(ReportKind kind, string reason, bool userConsented)
        {
            if (!IsActive)
            {
                Log.Warning($"[CrashReporter] 동작 중이 아니라 보고서를 만들지 않습니다: {reason}");
                return null;
            }

            string reportId = Guid.NewGuid().ToString("N");
            string reportDirectory = Path.Combine(_directory, PendingFolderName, reportId);

            try
            {
                //== 보고 사실을 로그에 먼저 남기고 내보내, 사본 끝에 어느 시점의 보고인지 보이게 합니다.
                _logWriter.WriteNotice($"[CrashReporter] {kind} 보고: {reason}");

                Directory.CreateDirectory(reportDirectory);
                CopySharedFile(Path.Combine(_directory, SessionLogFileName), Path.Combine(reportDirectory, SessionLogFileName));

                CrashReport.Data data = CreateData(kind, reportId, _sessionId, _startedAtUtcTicks, Application.version);
                data.reason = reason ?? string.Empty;
                data.userConsented = userConsented;

                AtomicFile.WriteAllText(Path.Combine(reportDirectory, ReportFileName), JsonUtility.ToJson(data));

                CrashReport report = new CrashReport(data, reportDirectory);
                _pendingReports.Add(report);
                PrunePendingReports();

                Log.Info($"[CrashReporter] 보고서를 만들었습니다: {report}");
                SendPending();
                return report;
            }
            catch (Exception exception)
            {
                Log.Error($"[CrashReporter] 보고서 만들기 실패.\n{exception}");
                AtomicFile.TryDeleteDirectory(reportDirectory, LogTag);
                return null;
            }
        }

        //== 보고서 정보의 공통 부분(종류, 세션, 감지 시각, 실행 환경)을 채웁니다. 메인 스레드에서만 부릅니다(Application, SystemInfo).
        private static CrashReport.Data CreateData(ReportKind kind, string reportId, string sessionId, long startedAtUtcTicks, string appVersion)
        {
            return new CrashReport.Data
            {
                reportId = reportId,
                kind = (int)kind,
                sessionId = sessionId,
                startedAtUtcTicks = startedAtUtcTicks,
                detectedAtUtcTicks = DateTime.UtcNow.Ticks,
                appVersion = appVersion,
                unityVersion = Application.unityVersion,
                platform = Application.platform.ToString(),
                deviceModel = SystemInfo.deviceModel,
                operatingSystem = SystemInfo.operatingSystem
            };
        }

        //== 세션 로그는 기록 중이라 쓰기 공유를 허용해 열어 복사합니다. File.Copy 는 쓰기 중인 파일을 열지 못할 수 있습니다.
        private static void CopySharedFile(string source, string destination)
        {
            using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }
        }

        private void LoadPendingReports()
        {
            _pendingReports.Clear();

            string pendingRoot = Path.Combine(_directory, PendingFolderName);
            if (!Directory.Exists(pendingRoot))
            {
                return;
            }

            string[] directories = Directory.GetDirectories(pendingRoot);
            for (int i = 0; i < directories.Length; i++)
            {
                try
                {
                    string reportPath = Path.Combine(directories[i], ReportFileName);
                    //== 정보 파일을 바꾸기 직전에 꺼졌으면 임시 파일을 되살려 읽습니다.
                    string json = AtomicFile.ReadAllTextOrNull(reportPath);
                    CrashReport.Data data = json != null ? JsonUtility.FromJson<CrashReport.Data>(json) : null;

                    if (data == null)
                    {
                        //== 정보 파일이 없는 폴더는 보고서를 만들다 꺼진 조각입니다.
                        AtomicFile.TryDeleteDirectory(directories[i], LogTag);
                        continue;
                    }

                    //== 이번에 감지한 보고서는 CrashDetected 로 넘길 객체와 같은 인스턴스를 씁니다.
                    CrashReport existing = _newReports.Find(r => string.Equals(r.Directory, directories[i], StringComparison.OrdinalIgnoreCase));
                    _pendingReports.Add(existing ?? new CrashReport(data, directories[i]));
                }
                catch (Exception exception)
                {
                    Log.Warning($"[CrashReporter] 보고서 '{directories[i]}' 를 읽지 못해 지웁니다.\n{exception}");
                    AtomicFile.TryDeleteDirectory(directories[i], LogTag);
                }
            }

            _pendingReports.Sort((a, b) => a.DetectedAtUtc.CompareTo(b.DetectedAtUtc));
        }

        //== 넘친 만큼 지웁니다. 동의 없는 직접 보고와 멈춤 보고, 비정상 종료 보고, 플레이어가 동의한 보고 순으로, 같은 등급 안에서는 오래된 것부터 지웁니다.
        private void PrunePendingReports()
        {
            int max = Math.Max(1, _maxPendingReports);
            while (_pendingReports.Count > max)
            {
                int victim = 0;
                for (int i = 1; i < _pendingReports.Count; i++)
                {
                    if (PrunePriority(_pendingReports[i]) < PrunePriority(_pendingReports[victim]))
                    {
                        victim = i;
                    }
                }

                CrashReport removed = _pendingReports[victim];
                _pendingReports.RemoveAt(victim);
                _newReports.Remove(removed);
                AtomicFile.TryDeleteDirectory(removed.Directory, LogTag);
            }
        }

        //== 작을수록 먼저 지웁니다.
        private static int PrunePriority(CrashReport report)
        {
            if (report.IsUserConsented)
            {
                return 2;
            }

            return report.Kind == ReportKind.Crash ? 1 : 0;
        }

        private void OnSendCompleted(CrashReport report, bool isSuccess)
        {
            _isSending = false;
            _sendingReportId = null;

            if (isSuccess)
            {
                _pendingReports.Remove(report);
                AtomicFile.TryDeleteDirectory(report.Directory, LogTag);
                Log.Info($"[CrashReporter] 보고서 {report.ReportId} 를 보냈습니다.");
            }
            else
            {
                RecordFailure(report);
            }

            //== 다음 보고서를 이어서 보냅니다. 실패한 보고서는 이번 실행에서 건너뜁니다.
            SendPending();
        }

        //== 실패를 실행마다 한 번만 세고, MaxSendAttempts 에 닿으면 버립니다. 너무 큰 보고서나 늘 실패하는 보고서가 뒤의 보고서를 막지 않게 하기 위해서입니다.
        private void RecordFailure(CrashReport report)
        {
            if (!_failedThisRun.Add(report.ReportId))
            {
                return;
            }

            CrashReport.Data data = report.GetData();
            data.sendAttempts++;

            if (data.sendAttempts >= Math.Max(1, _maxSendAttempts))
            {
                Log.Warning($"[CrashReporter] 보고서 {report.ReportId} 를 {data.sendAttempts}번 보내지 못해 버립니다.");
                _pendingReports.Remove(report);
                AtomicFile.TryDeleteDirectory(report.Directory, LogTag);
                return;
            }

            try
            {
                //== 제자리에 덮어쓰다 꺼지면 보고서가 깨져 다음 실행에서 버려지므로 임시 파일을 거쳐 바꿉니다.
                AtomicFile.WriteAllText(Path.Combine(report.Directory, ReportFileName), JsonUtility.ToJson(data));
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReporter] 전송 실패 횟수 기록 실패: {exception.Message}");
            }

            Log.Warning($"[CrashReporter] 보고서 {report.ReportId} 전송 실패({data.sendAttempts}번째). 다음 실행에서 다시 보냅니다.");
        }

        #endregion
    }
}
