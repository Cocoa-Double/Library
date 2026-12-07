using System;
using System.IO;
using System.Text;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 보고서 하나입니다. 비정상 종료, 직접 보고한 문제, 메인 스레드 멈춤 중 하나이며, 그 세션의 정보와 세션 로그 사본 위치를 담습니다.
    /// </summary>
    /// <remarks>
    /// 보고서는 보낼 때까지 persistentDataPath 아래 pending 폴더에 남습니다. 보내는 데 성공하면 CrashReporter 가 지웁니다.
    /// </remarks>
    public sealed class CrashReport
    {
        #region Nested Types

        //== 보고서 폴더에 함께 저장하는 정보. 필드 이름은 이미 저장된 파일과의 호환을 위해 바꾸지 않습니다.
        [Serializable]
        internal sealed class Data
        {
            public string sessionId;
            public long startedAtUtcTicks;
            public long detectedAtUtcTicks;
            public string appVersion;
            public string unityVersion;
            public string platform;
            public string deviceModel;
            public string operatingSystem;
            public int sendAttempts;
            public string reportId;
            public int kind;
            public string reason;
            public bool userConsented;
        }

        #endregion

        #region Fields

        private readonly Data _data;
        private readonly string _directory;

        #endregion

        #region Properties

        /// <summary>보고서 ID. 비정상 종료 보고서는 세션 ID 와 같습니다.</summary>
        public string ReportId
        {
            get { return string.IsNullOrEmpty(_data.reportId) ? SessionId : _data.reportId; }
        }

        /// <summary>보고서 종류.</summary>
        public ReportKind Kind
        {
            get { return (ReportKind)_data.kind; }
        }

        /// <summary>보고한 까닭. 비정상 종료 보고서는 비어 있습니다.</summary>
        public string Reason
        {
            get { return _data.reason ?? string.Empty; }
        }

        /// <summary>플레이어가 이 보고서를 보내는 데 직접 동의했는지. true 면 HasConsent 와 상관없이 보냅니다.</summary>
        public bool IsUserConsented
        {
            get { return _data.userConsented; }
        }

        /// <summary>보고서를 만든 세션의 ID.</summary>
        public string SessionId
        {
            get { return _data.sessionId ?? string.Empty; }
        }

        /// <summary>그 세션이 시작된 시각(UTC).</summary>
        public DateTime StartedAtUtc
        {
            get { return new DateTime(_data.startedAtUtcTicks, DateTimeKind.Utc); }
        }

        /// <summary>보고서를 만든 시각(UTC). 비정상 종료는 다음 실행에서 알아챈 시각입니다.</summary>
        public DateTime DetectedAtUtc
        {
            get { return new DateTime(_data.detectedAtUtcTicks, DateTimeKind.Utc); }
        }

        /// <summary>그 세션의 앱 버전. 업데이트 직후라면 지금 버전과 다를 수 있습니다.</summary>
        public string AppVersion
        {
            get { return _data.appVersion ?? string.Empty; }
        }

        /// <summary>Unity 버전.</summary>
        public string UnityVersion
        {
            get { return _data.unityVersion ?? string.Empty; }
        }

        /// <summary>플랫폼 이름. 예: Android, WindowsPlayer</summary>
        public string Platform
        {
            get { return _data.platform ?? string.Empty; }
        }

        /// <summary>기기 모델.</summary>
        public string DeviceModel
        {
            get { return _data.deviceModel ?? string.Empty; }
        }

        /// <summary>운영체제 이름과 버전.</summary>
        public string OperatingSystem
        {
            get { return _data.operatingSystem ?? string.Empty; }
        }

        /// <summary>그 세션의 로그 파일 경로. 파일을 그대로 첨부하는 전송 구현에서 씁니다.</summary>
        public string LogPath
        {
            get { return Path.Combine(_directory, CrashReporter.SessionLogFileName); }
        }

        /// <summary>지금까지 보내기에 실패한 횟수.</summary>
        public int SendAttempts
        {
            get { return _data.sendAttempts; }
        }

        /// <summary>보고서 폴더 경로.</summary>
        internal string Directory
        {
            get { return _directory; }
        }

        #endregion

        #region Constructors

        internal CrashReport(Data data, string directory)
        {
            _data = data ?? throw new ArgumentNullException(nameof(data));
            _directory = directory;
        }

        #endregion

        #region Public API

        /// <summary>세션 로그 전체를 읽습니다. 파일이 없거나 읽지 못하면 false.</summary>
        public bool TryReadLog(out string text)
        {
            text = null;

            try
            {
                if (!File.Exists(LogPath))
                {
                    return false;
                }

                text = File.ReadAllText(LogPath, Encoding.UTF8);
                return true;
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReport] 세션 로그 읽기 실패: {exception.Message}", LogColor.Yellow);
                return false;
            }
        }

        /// <summary>
        /// 세션 로그의 끝부분을 최대 maxBytes 만큼 읽습니다. 크래시 원인은 보통 끝에 있으므로, 서버 본문 크기 제한에 걸리지 않게 보낼 때 씁니다.
        /// 잘랐다면 맨 앞에 잘렸다는 표시를 붙입니다.
        /// </summary>
        public bool TryReadLogTail(int maxBytes, out string text)
        {
            text = null;

            try
            {
                if (!File.Exists(LogPath))
                {
                    return false;
                }

                using (FileStream stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = stream.Length;
                    if (maxBytes <= 0 || length <= maxBytes)
                    {
                        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            text = reader.ReadToEnd();
                        }

                        return true;
                    }

                    stream.Seek(length - maxBytes, SeekOrigin.Begin);
                    byte[] buffer = new byte[maxBytes];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int count = stream.Read(buffer, read, buffer.Length - read);
                        if (count <= 0)
                        {
                            break;
                        }

                        read += count;
                    }

                    //== 자른 위치가 글자 중간일 수 있어, 첫 줄바꿈 뒤부터 씁니다.
                    int start = Array.IndexOf(buffer, (byte)'\n', 0, read);
                    if (start >= 0)
                    {
                        start++;
                    }
                    else
                    {
                        //== 줄바꿈이 없으면 UTF-8 이어지는 바이트(10xxxxxx)를 건너뛰어 글자 경계에서 시작합니다.
                        start = 0;
                        while (start < read && (buffer[start] & 0xC0) == 0x80)
                        {
                            start++;
                        }
                    }
                    text = $"[앞부분 {length - maxBytes + start}바이트 생략]\n" + Encoding.UTF8.GetString(buffer, start, read - start);
                    return true;
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReport] 세션 로그 읽기 실패: {exception.Message}", LogColor.Yellow);
                return false;
            }
        }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Reason)
                ? $"{Kind} {ReportId} ({AppVersion}, {Platform}, 시작 {StartedAtUtc:yyyy-MM-dd HH:mm:ss} UTC)"
                : $"{Kind} {ReportId} ({AppVersion}, {Platform}): {Reason}";
        }

        #endregion

        #region Internal API

        internal Data GetData()
        {
            return _data;
        }

        #endregion
    }
}
