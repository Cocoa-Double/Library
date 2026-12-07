using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 실행 중 표시(running flag) 파일을 읽고 씁니다. 실행 중이면 1, 정상 종료했거나 백그라운드에 있으면 0 입니다.
    /// </summary>
    /// <remarks>
    /// 다음 실행에서 이 값이 1 이면 직전 실행이 0 으로 바꿀 기회 없이 끝난 것, 즉 비정상 종료입니다.
    /// 플래그와 함께 프로세스 ID, 세션 ID, 시작 시각, 앱 버전을 줄 단위로 남깁니다.
    /// PlayerPrefs 는 Save 를 부르기 전까지 디스크에 기록되지 않을 수 있어 파일을 쓰고 디스크까지 내립니다.
    /// 쓰다가 꺼져 내용이 깨진 파일은 읽을 수 없는 것으로 보고 비정상 종료로 판단하지 않습니다.
    /// </remarks>
    internal static class SessionMarker
    {
        #region Nested Types

        public struct State
        {
            public bool IsValid;
            public bool IsRunning;
            public int ProcessId;
            public string SessionId;
            public long StartedAtUtcTicks;
            public string AppVersion;
        }

        #endregion

        #region Public API

        public static State Read(string path)
        {
            State state = default;

            try
            {
                if (!File.Exists(path))
                {
                    return state;
                }

                string[] lines = File.ReadAllText(path, Encoding.UTF8).Split('\n');
                if (lines.Length < 5
                    || (lines[0] != "0" && lines[0] != "1")
                    || !int.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int processId)
                    || !long.TryParse(lines[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long startedTicks))
                {
                    return state;
                }

                state.IsValid = true;
                state.IsRunning = lines[0] == "1";
                state.ProcessId = processId;
                state.SessionId = lines[2];
                state.StartedAtUtcTicks = startedTicks;
                state.AppVersion = lines[4];
                return state;
            }
            catch (Exception)
            {
                return default;
            }
        }

        public static void Write(string path, bool isRunning, int processId, string sessionId, long startedAtUtcTicks, string appVersion)
        {
            string text = string.Join("\n",
                isRunning ? "1" : "0",
                processId.ToString(CultureInfo.InvariantCulture),
                sessionId ?? string.Empty,
                startedAtUtcTicks.ToString(CultureInfo.InvariantCulture),
                (appVersion ?? string.Empty).Replace('\n', ' '));

            byte[] bytes = Encoding.UTF8.GetBytes(text);
            using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                stream.Write(bytes, 0, bytes.Length);

                //== 1 을 쓴 직후 크래시가 나도 다음 실행에서 1 이 보이도록 디스크까지 내립니다.
                stream.Flush(true);
            }
        }

        #endregion
    }
}
