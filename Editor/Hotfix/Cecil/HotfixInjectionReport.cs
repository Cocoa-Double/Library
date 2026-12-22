using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 주입 결과를 사람이 읽는 보고서(injection-report.txt)로 만듭니다. 어셈블리별 주입 함수 수, 늘어난 IL 바이트, 생성물 개수(빌드 크기 가늠용), 제외 이유별 수와 목록입니다.
    /// </summary>
    /// <remarks>
    /// IL 바이트는 Mono 빌드 크기의 하한 추정입니다. IL2CPP 는 메서드마다 C++ 함수와 메타데이터를 만들고, 값 타입 인자 Func/Action 은 인스턴스화마다 코드가 따로 생기므로
    /// 실제 크기는 IL2CPP 빌드 전후의 Build Report(또는 빌드 폴더 크기)를 비교해 재야 합니다(README "빌드 크기 측정" 참고).
    /// </remarks>
    public static class HotfixInjectionReport
    {
        #region Constants

        public const string FileName = "injection-report.txt";
        private const int MaxListedExclusions = 300;

        #endregion

        #region Public API

        /// <summary>주입한 함수 총수.</summary>
        public static int CountInjected(IList<HotfixInjectionResult> results)
        {
            int count = 0;
            for (int i = 0; i < results.Count; i++)
            {
                if (!results[i].Skipped)
                {
                    count += results[i].Map.slots.Count;
                }
            }

            return count;
        }

        public static string Build(IList<HotfixInjectionResult> results, string buildId, string note)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("CocoaLib Hotfix Injection Report\n");
            builder.Append("buildId: ").Append(buildId ?? "(없음)").Append('\n');
            if (!string.IsNullOrEmpty(note))
            {
                builder.Append(note).Append('\n');
            }

            int totalBytes = 0;
            for (int i = 0; i < results.Count; i++)
            {
                totalBytes += results[i].Skipped ? 0 : results[i].AddedIlBytes;
            }

            builder.Append("주입 함수: ").Append(CountInjected(results)).Append(", 늘어난 IL(추정): ").Append(FormatBytes(totalBytes))
                .Append(" — IL2CPP 는 C++ 로 바뀌며 이보다 몇 배 커질 수 있습니다\n\n");

            for (int i = 0; i < results.Count; i++)
            {
                HotfixInjectionResult result = results[i];
                builder.Append("[").Append(result.AssemblyName).Append("] ");
                if (result.Skipped)
                {
                    builder.Append("건너뜀: ").Append(result.SkipReason).Append('\n');
                }
                else if (result.Reused)
                {
                    builder.Append("이미 주입됨(증분 빌드, 기록 일치) — 주입 ").Append(result.Map.slots.Count).Append(", 접근 통로 ").Append(result.Map.accessors.Count).Append('\n');
                }
                else
                {
                    HotfixInjectionStats stats = result.Stats;
                    builder.Append("주입 ").Append(result.Map.slots.Count).Append(", 접근 통로 ").Append(result.Map.accessors.Count)
                        .Append(", IL +").Append(FormatBytes(result.AddedIlBytes)).Append('\n');
                    builder.Append("  생성물: Func/Action ").Append(stats.FuncActionTypes).Append("(값 타입 포함 ").Append(stats.ValueTypeFuncActionTypes).Append(")")
                        .Append(", Sig_N ").Append(stats.SignatureTypes)
                        .Append(", 통로 메서드 ").Append(stats.Accessors).Append(", 전달 메서드 ").Append(stats.Forwarders)
                        .Append(", 추가 타입 ").Append(stats.AddedTypes).Append(", [Preserve] ").Append(stats.PreservedMembers).Append('\n');
                    builder.Append("  자동 제외(단순 메서드·자동 프로퍼티) ").Append(stats.AutoExcluded)
                        .Append(", 통로 생략(범위 밖·[NoHotfix]·금지 이름) ").Append(stats.AccessorsSkipped).Append('\n');
                }

                for (int k = 0; result.Warnings != null && k < result.Warnings.Count; k++)
                {
                    builder.Append("  경고: ").Append(result.Warnings[k]).Append('\n');
                }

                Dictionary<string, int> byReason = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int k = 0; k < result.Map.excluded.Count; k++)
                {
                    string reason = result.Map.excluded[k].reason;
                    byReason.TryGetValue(reason, out int count);
                    byReason[reason] = count + 1;
                }

                List<string> reasons = new List<string>(byReason.Keys);
                reasons.Sort(StringComparer.Ordinal);
                for (int k = 0; k < reasons.Count; k++)
                {
                    builder.Append("  제외 ").Append(byReason[reasons[k]]).Append(": ").Append(reasons[k]).Append('\n');
                }

                int listed = Math.Min(result.Map.excluded.Count, MaxListedExclusions);
                for (int k = 0; k < listed; k++)
                {
                    builder.Append("    - ").Append(result.Map.excluded[k].method).Append(" — ").Append(result.Map.excluded[k].reason).Append('\n');
                }

                if (result.Map.excluded.Count > listed)
                {
                    builder.Append("    … ").Append(result.Map.excluded.Count - listed).Append(" 개 더\n");
                }
            }

            return builder.ToString();
        }

        #endregion

        #region Private Helpers

        private static string FormatBytes(int bytes)
        {
            return bytes < 1024 ? bytes.ToString(CultureInfo.InvariantCulture) + " B" : (bytes / 1024f).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        }

        #endregion
    }
}
