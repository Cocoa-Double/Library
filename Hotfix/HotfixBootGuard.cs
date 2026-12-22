using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 패치를 적용한 실행이 비정상 종료를 되풀이하면 다음 실행에서 그 패치를 끄는 부팅 가드입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Diagnostics 의 SessionMarker 와 같은 "실행 중 표시(running flag)" 방식입니다. 패치를 올리기 직전에 (패치 키, running=1, 연속 실패 수)를 쓰고 디스크까지 내립니다.
    /// 일정 시간(StableSeconds) 넘게 살아 있거나 정상 종료하면 running=0, 실패 수 0 으로 씁니다. 모바일에서 앱을 내리면 running=0 으로 바꿔,
    /// 백그라운드에서 OS 가 앱을 정리한 것을 크래시로 세지 않습니다. 실패 수는 "연속" 값이라, 지난 실행이 running=0 으로 끝났으면 다음 판단에서 0 부터 다시 셉니다.
    /// </para>
    /// <para>
    /// 다음 실행에서 같은 패치 키로 running=1 이 남아 있으면 그 패치를 올린 뒤 안정되기 전에 죽은 것이므로 실패 수를 하나 올립니다.
    /// 실패 수가 문턱(기본 3)에 닿으면 그 패치 키를 꺼진 목록에 넣고 코드 슬롯을 비워 원본 코드로 돌아갑니다. 꺼진 패치는 같은 내용(같은 SHA-256)으로는 다시 켜지지 않고,
    /// 서버가 고친 새 패치를 올리면 키가 달라 다시 적용됩니다.
    /// </para>
    /// <para>
    /// SessionMarker 는 Diagnostics(CocoaLib) 내부 타입이라 직접 쓰지 않고 같은 형식(줄 단위 텍스트 + Flush(true))만 따랐습니다. 판단 로직(<see cref="Decide"/>)은 파일과 떨어진 순수 함수라 단위 테스트로 확인합니다.
    /// </para>
    /// </remarks>
    internal static class HotfixBootGuard
    {
        #region Nested Types

        public struct State
        {
            public string PatchKey;
            public bool IsRunning;
            public int Failures;
            public List<string> Disabled;
        }

        public enum Decision
        {
            /// <summary>적용해도 됨.</summary>
            Apply,

            /// <summary>이미 꺼진 패치.</summary>
            AlreadyDisabled,

            /// <summary>이번에 문턱을 넘어 끔.</summary>
            DisableNow
        }

        #endregion

        #region Constants

        public const string FileName = "boot-guard.txt";
        private const int MaxDisabledKeys = 16;

        #endregion

        #region Public API

        /// <summary>
        /// 이전 상태와 이번 패치 키로 판단합니다. 돌려준 next 를 디스크에 써야 합니다(적용할 때는 running=1 상태).
        /// </summary>
        public static Decision Decide(State previous, string patchKey, int threshold, out State next)
        {
            List<string> disabled = previous.Disabled != null ? new List<string>(previous.Disabled) : new List<string>();
            next = new State { PatchKey = patchKey, IsRunning = true, Failures = 0, Disabled = disabled };

            if (disabled.Contains(patchKey))
            {
                next.IsRunning = false;
                return Decision.AlreadyDisabled;
            }

            //== "연속" 실패만 셉니다. 같은 패치로 안정되기 전에 끝난 실행(running=1 이 남음)이면 하나 올리고, 지난 실행이 정상 종료·안정·백그라운드 전환(running=0)으로
            //== 끝났거나 다른 패치였으면 0 부터 다시 셉니다. 드문 크래시가 몇 주에 걸쳐 쌓여 멀쩡한 패치가 꺼지지 않게 합니다.
            bool samePatch = string.Equals(previous.PatchKey, patchKey, StringComparison.Ordinal);
            int failures = samePatch && previous.IsRunning ? previous.Failures + 1 : 0;

            if (threshold > 0 && failures >= threshold)
            {
                disabled.Add(patchKey);
                while (disabled.Count > MaxDisabledKeys)
                {
                    disabled.RemoveAt(0);
                }

                next.IsRunning = false;
                next.Failures = failures;
                return Decision.DisableNow;
            }

            next.Failures = failures;
            return Decision.Apply;
        }

        public static State Read(string path)
        {
            State state = new State { Disabled = new List<string>() };
            try
            {
                if (!File.Exists(path))
                {
                    return state;
                }

                string[] lines = File.ReadAllText(path, Encoding.UTF8).Split('\n');
                if (lines.Length < 4 || (lines[1] != "0" && lines[1] != "1")
                    || !int.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int failures))
                {
                    return state;
                }

                state.PatchKey = lines[0];
                state.IsRunning = lines[1] == "1";
                state.Failures = failures;
                string[] disabled = lines[3].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                state.Disabled.AddRange(disabled);
                return state;
            }
            catch (Exception)
            {
                return state;
            }
        }

        public static void Write(string path, State state)
        {
            string text = string.Join("\n",
                state.PatchKey ?? string.Empty,
                state.IsRunning ? "1" : "0",
                state.Failures.ToString(CultureInfo.InvariantCulture),
                state.Disabled != null ? string.Join(",", state.Disabled) : string.Empty);

            try
            {
                //== 내용이 같으면 쓰지 않습니다(부팅마다 디스크 쓰기를 줄임).
                if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == text)
                {
                    return;
                }
            }
            catch (Exception)
            {
                //== 읽지 못하면 그냥 씁니다.
            }

            //== 임시 파일에 쓰고 디스크까지 내린 뒤 원자적으로 바꿉니다. 1 을 쓴 직후 크래시가 나도 다음 실행에서 1 이 보이고, 쓰다 꺼져도 반쯤 쓴 파일이 남지 않습니다.
            //== 쓰지 못해도 패치 적용은 막지 않습니다(이 경우 크래시 롤백이 동작하지 않음).
            Cocoa.Lib.Patch.PatchFiles.WriteAtomic(path, Encoding.UTF8.GetBytes(text));
        }

        /// <summary>running 만 바꿉니다(안정, 정상 종료, 백그라운드 전환).</summary>
        public static void SetRunning(string path, bool isRunning, bool resetFailures)
        {
            State state = Read(path);
            if (string.IsNullOrEmpty(state.PatchKey))
            {
                return;
            }

            state.IsRunning = isRunning;
            if (resetFailures)
            {
                state.Failures = 0;
            }

            Write(path, state);
        }

        #endregion
    }
}
